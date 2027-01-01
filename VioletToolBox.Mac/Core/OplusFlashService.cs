using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Payload_Dumper_C_.Core;
using VioletToolBox.Mac.Tools;

namespace VioletToolBox.Mac.Core;

/// <summary>
/// 欧加（OPPO / OnePlus / realme）线刷核心服务。
/// 移植自上游 oujiaflash.cs：镜像目录解析、Payload 解包、FastbootD 准备、
/// 平台/槽位/目标分区判定、fastboot flash 进度解析、FRP 擦除与收尾、xbl_config ARB 检测。
/// </summary>
public sealed class OplusFlashService
{
    public enum FlashMode { Normal, PureFastbootd, Force, Ab }
    public enum Platform { Unknown, Qualcomm, MediaTek }

    public sealed record ImageItem(string Name, string SizeText, string Path, bool Selected = true)
    {
        public long SizeBytes => File.Exists(Path) ? new FileInfo(Path).Length : 0;
    }

    public sealed record FlashOptions(
        IReadOnlyList<ImageItem> Images,
        FlashMode Mode = FlashMode.Normal,
        string PreferredSerial = "",
        bool EraseFrp = true,
        bool ClearData = false,
        bool AutoReboot = false,
        string TargetSlot = "");

    public sealed record ArbInfo(uint MajorVersion, uint MinorVersion, uint ArbIndex)
    {
        public bool Fused => ArbIndex > 0;
        public override string ToString() =>
            $"Major {MajorVersion} / Minor {MinorVersion} / ARB {ArbIndex}（{(Fused ? "已熔断" : "未熔断")}）";
    }

    private readonly Action<string> _log;
    public OplusFlashService(Action<string> log) => _log = log;

    private static readonly HashSet<string> LogicalPartitions = new(StringComparer.OrdinalIgnoreCase)
    {
        "system", "odm", "vendor", "product", "system_ext", "system_dlkm",
        "vendor_dlkm", "odm_dlkm", "my_bigball", "my_carrier", "my_company",
        "my_heytap", "my_manifest", "my_preload", "my_product", "my_region", "my_stock"
    };

    /// <summary>上游「修复 FastbootD 关键分区」预设（高通 / 联发科）。</summary>
    public static readonly Dictionary<string, string[]> RepairFbdCriticalPartitions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["高通"] = new[] { "boot", "recovery", "dtbo", "modem", "vbmeta", "vendor_boot", "init_boot", "vbmeta_system", "vbmeta_vendor" },
        ["联发科"] = new[] { "boot", "init_boot", "dtbo", "lk", "vbmeta", "vendor_boot", "vbmeta_system", "vbmeta_vendor" }
    };

    private static string FormatSize(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double v = bytes; int i = 0;
        while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
        return $"{v:0.##} {units[i]}";
    }

    private async Task<(bool Success, string Output, int ExitCode)> RunFastbootAsync(
        string serial, string args, Action<string>? onLine = null, CancellationToken ct = default)
    {
        var fastboot = ToolResolver.FindInPath("fastboot")
                       ?? throw new FileNotFoundException("未找到 fastboot，请执行 brew install android-platform-tools");
        var fullArgs = (string.IsNullOrWhiteSpace(serial) ? "" : $"-s {serial} ") + args;
        await DeviceInfoService.FastbootGate.WaitAsync(ct);
        try
        {
            var psi = new ProcessStartInfo(fastboot, fullArgs)
            {
                UseShellExecute = false, RedirectStandardOutput = true,
                RedirectStandardError = true, CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            using var proc = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 fastboot");
            try
            {
                var output = new StringBuilder();
                object gate = new();
                void Feed(string? line)
                {
                    if (line is null) return;
                    lock (gate) output.AppendLine(line);
                    onLine?.Invoke(line);
                }
                var t1 = Task.Run(async () => { while (await proc.StandardOutput.ReadLineAsync(ct) is { } l) Feed(l); }, ct);
                var t2 = Task.Run(async () => { while (await proc.StandardError.ReadLineAsync(ct) is { } l) Feed(l); }, ct);
                await proc.WaitForExitAsync(ct);
                await Task.WhenAll(t1, t2);
                var text = output.ToString();
                var ok = proc.ExitCode == 0 &&
                         !text.Contains("FAILED", StringComparison.OrdinalIgnoreCase) &&
                         !text.Contains("error:", StringComparison.OrdinalIgnoreCase);
                return (ok, text, proc.ExitCode);
            }
            catch
            {
                // 取消或异常时必须终止 fastboot，否则残留进程占用 USB 并锁死 FastbootGate
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { /* 已退出 */ }
                throw;
            }
        }
        finally { DeviceInfoService.FastbootGate.Release(); }
    }

    // ── 镜像加载 ──────────────────────────────────────────────────────────

    public static List<ImageItem> LoadImagesFromDirectory(string rootPath, bool afterSalesMode)
    {
        var result = new List<ImageItem>();
        if (string.IsNullOrWhiteSpace(rootPath) || !Directory.Exists(rootPath)) return result;

        if (afterSalesMode)
        {
            // 移植自 ParseAfterSalesImages
            string[] prioritySubFolders =
            {
                "my_bigball", "my_carrier", "my_company", "my_heytap",
                "my_manifest", "my_preload", "my_region", "my_stock"
            };
            var priority = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string imagesDir = Path.Combine(rootPath, "IMAGES");
            if (Directory.Exists(imagesDir))
            {
                foreach (var sub in prioritySubFolders)
                {
                    var subDir = Path.Combine(imagesDir, sub);
                    if (!Directory.Exists(subDir)) continue;
                    var img = Directory.GetFiles(subDir, "*.img").FirstOrDefault();
                    if (img is null) continue;
                    result.Add(new ImageItem(sub, FormatSize(new FileInfo(img).Length), img));
                    priority.Add(sub);
                }
            }
            foreach (var folder in new[] { "IMAGES", "RADIO" })
            {
                var dir = Path.Combine(rootPath, folder);
                if (!Directory.Exists(dir)) continue;
                foreach (var file in Directory.GetFiles(dir))
                {
                    var lower = Path.GetFileName(file).ToLowerInvariant();
                    if (!lower.EndsWith(".img") && !lower.EndsWith(".iso")) continue;
                    var name = Path.GetFileNameWithoutExtension(lower);
                    if (name is "userdata" or "metadata") continue;
                    if (folder == "IMAGES" && priority.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase))) continue;
                    result.Add(new ImageItem(name, FormatSize(new FileInfo(file).Length), file));
                }
            }
        }
        else
        {
            foreach (var file in Directory.EnumerateFiles(rootPath, "*", SearchOption.TopDirectoryOnly))
            {
                var ext = Path.GetExtension(file).ToLowerInvariant();
                if (ext is not (".img" or ".bin" or ".iso")) continue;
                var name = Path.GetFileNameWithoutExtension(file);
                if (name.Equals("payload", StringComparison.OrdinalIgnoreCase)) continue;
                result.Add(new ImageItem(name, FormatSize(new FileInfo(file).Length), file));
            }
        }
        return result.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<List<ImageItem>> ExtractPayloadAsync(string sourcePath, string outputDirectory,
        IReadOnlySet<string>? partitionNames = null, CancellationToken ct = default)
    {
        if (!File.Exists(sourcePath)) throw new FileNotFoundException("源文件不存在", sourcePath);
        Directory.CreateDirectory(outputDirectory);
        var reader = await PayloadProcessing.OpenSourceAsync(sourcePath, ct);
        var ctx = await PayloadProcessing.ReadManifestAsync(reader, ct);
        var parts = PayloadProcessing.GetPartitions(ctx);
        var selected = partitionNames is { Count: > 0 }
            ? parts.Where(p => partitionNames.Contains(p.Name)).ToList() : parts;
        var names = new HashSet<string>(selected.Select(p => p.Name), StringComparer.Ordinal);
        _log($"解包 Payload：{selected.Count}/{parts.Count} 个分区 → {outputDirectory}");
        await PayloadProcessing.ExtractPartitionsAsync(ctx, names, outputDirectory, 4, s => _log(s), null, ct);
        return Directory.EnumerateFiles(outputDirectory, "*.img")
            .Select(f => new ImageItem(Path.GetFileNameWithoutExtension(f), FormatSize(new FileInfo(f).Length), f))
            .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>云端或本地 URL 快捷提取镜像（上游 ResolveOugaPayloadSourceInput 支持 http(s) URL）。</summary>
    public async Task<List<ImageItem>> ExtractPayloadFromUrlAsync(string url, string outputDirectory,
        IReadOnlySet<string>? partitionNames = null, CancellationToken ct = default)
    {
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return await ExtractPayloadAsync(url, outputDirectory, partitionNames, ct);
        Directory.CreateDirectory(outputDirectory);
        var reader = await PayloadProcessing.OpenSourceAsync(url, ct);
        var ctx = await PayloadProcessing.ReadManifestAsync(reader, ct);
        var parts = PayloadProcessing.GetPartitions(ctx);
        var selected = partitionNames is { Count: > 0 }
            ? parts.Where(p => partitionNames.Contains(p.Name)).ToList() : parts;
        var names = new HashSet<string>(selected.Select(p => p.Name), StringComparer.Ordinal);
        _log($"云提取 Payload：{selected.Count}/{parts.Count} 个分区 → {outputDirectory}");
        await PayloadProcessing.ExtractPartitionsAsync(ctx, names, outputDirectory, 4, s => _log(s), null, ct);
        return Directory.EnumerateFiles(outputDirectory, "*.img")
            .Select(f => new ImageItem(Path.GetFileNameWithoutExtension(f), FormatSize(new FileInfo(f).Length), f))
            .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>解析 fastboot getvar all 输出中的设备可用分区名（上游 ParseOujiaAvailablePartitionNames）。</summary>
    public static HashSet<string> ParseAvailablePartitionNames(string getvarAllOutput)
        => ParseAvailablePartitions(getvarAllOutput);

    /// <summary>上游 ValidateOujiaPartitionTableCompatibility：刷写前比对固件包非逻辑分区与设备分区表，防止刷错包。</summary>
    public static (bool Ok, List<string> Missing) ValidatePartitionTableCompatibility(
        IEnumerable<ImageItem> images, IReadOnlySet<string> devicePartitions)
    {
        var required = images
            .Where(i => !string.IsNullOrWhiteSpace(i.Path) && File.Exists(i.Path))
            .Select(i => NormalizeBaseName(Path.GetFileNameWithoutExtension(i.Name).Trim()))
            .Where(n => !string.IsNullOrWhiteSpace(n) && !LogicalPartitions.Contains(n) &&
                        !n.Equals("modem", StringComparison.OrdinalIgnoreCase))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = required
            .Where(n => !devicePartitions.Contains(n) && !devicePartitions.Contains(n + "_a") && !devicePartitions.Contains(n + "_b"))
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        return (missing.Count == 0, missing);
    }

    private static string NormalizeBaseName(string name)
    {
        if (name.EndsWith("_a", StringComparison.OrdinalIgnoreCase) || name.EndsWith("_b", StringComparison.OrdinalIgnoreCase))
            return name[..^2];
        return name;
    }

    /// <summary>读取 bootloader fastboot 的 getvar all 输出，用于分区表校验与处理器判定。</summary>
    public static async Task<string> ReadFastbootPartitionTableAsync(CancellationToken ct = default)
    {
        var exe = DeviceInfoService.ResolveFastboot()
                  ?? throw new FileNotFoundException("未找到 fastboot，请安装 android-platform-tools");
        var r = await DeviceInfoService.RunAsync(exe, new[] { "getvar", "all" }, ct, 30);
        if (r.ExitCode != 0 && string.IsNullOrWhiteSpace(r.Output))
            throw new InvalidOperationException($"fastboot getvar all 失败：{r.Output}");
        return r.Output;
    }

    // ── xbl_config ARB 熔断检测（移植自 ParseXblConfigArb） ─────────────────

    public static ArbInfo ParseXblConfigArb(string filePath)
    {
        using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.SequentialScan);
        using var reader = new BinaryReader(stream);
        if (stream.Length < 64) throw new InvalidDataException("文件过小，不是有效的 xbl_config 镜像");
        var elf = reader.ReadBytes(64);
        if (elf[0] != 0x7F || elf[1] != (byte)'E' || elf[2] != (byte)'L' || elf[3] != (byte)'F')
            throw new InvalidDataException("文件不是有效的 ELF 镜像");
        if (elf[4] != 2 || elf[5] != 1) throw new InvalidDataException("仅支持小端 ELF64 格式的 xbl_config");
        ulong phOff = BinaryPrimitives.ReadUInt64LittleEndian(elf.AsSpan(0x20, 8));
        ushort phEntSize = BinaryPrimitives.ReadUInt16LittleEndian(elf.AsSpan(0x36, 2));
        ushort phCount = BinaryPrimitives.ReadUInt16LittleEndian(elf.AsSpan(0x38, 2));
        if (phEntSize < 56 || phCount == 0) throw new InvalidDataException("ELF 程序头信息无效");

        ulong hashOffset = 0, hashSize = 0;
        for (int i = phCount - 1; i >= 0; i--)
        {
            ulong off = checked(phOff + (ulong)i * phEntSize);
            if (off > (ulong)stream.Length || 56UL > (ulong)stream.Length - off)
                throw new InvalidDataException("ELF 程序头超出文件范围");
            stream.Position = (long)off;
            var ph = reader.ReadBytes(56);
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(ph.AsSpan(0, 4));
            ulong segOff = BinaryPrimitives.ReadUInt64LittleEndian(ph.AsSpan(0x08, 8));
            ulong segSize = BinaryPrimitives.ReadUInt64LittleEndian(ph.AsSpan(0x20, 8));
            if (type == 0 && segSize > 0) { hashOffset = segOff; hashSize = segSize; break; }
        }
        if (hashSize == 0) throw new InvalidDataException("未找到 xbl_config 的 HASH 段");
        if (hashOffset > (ulong)stream.Length || hashSize > (ulong)stream.Length - hashOffset || hashSize > int.MaxValue)
            throw new InvalidDataException("HASH 段超出文件范围");

        stream.Position = (long)hashOffset;
        var hash = reader.ReadBytes((int)hashSize);
        int headerOffset = -1;
        uint commonSize = 0, qtiSize = 0, oemSize = 0;
        for (int off = 0; off < 0x1000 && off + 36 <= hash.Length; off += 4)
        {
            uint version = BinaryPrimitives.ReadUInt32LittleEndian(hash.AsSpan(off, 4));
            uint c = BinaryPrimitives.ReadUInt32LittleEndian(hash.AsSpan(off + 4, 4));
            uint q = BinaryPrimitives.ReadUInt32LittleEndian(hash.AsSpan(off + 8, 4));
            uint o = BinaryPrimitives.ReadUInt32LittleEndian(hash.AsSpan(off + 12, 4));
            uint h = BinaryPrimitives.ReadUInt32LittleEndian(hash.AsSpan(off + 16, 4));
            if (version < 1 || version > 10 || c > 0x1000 || o < 12 || o > 0x4000 || h > 0x4000) continue;
            if ((ulong)off + 36UL + c + q + o > (ulong)hash.Length) continue;
            headerOffset = off; commonSize = c; qtiSize = q; oemSize = o;
            break;
        }
        if (headerOffset < 0) throw new InvalidDataException("未找到 HASH Table Segment Header");
        int oemOff = checked(headerOffset + 36 + (int)commonSize + (int)qtiSize);
        if (oemOff + 12 > hash.Length) throw new InvalidDataException("OEM Metadata 范围无效");
        uint major = BinaryPrimitives.ReadUInt32LittleEndian(hash.AsSpan(oemOff, 4));
        uint minor = BinaryPrimitives.ReadUInt32LittleEndian(hash.AsSpan(oemOff + 4, 4));
        uint arb = BinaryPrimitives.ReadUInt32LittleEndian(hash.AsSpan(oemOff + 8, 4));
        return new ArbInfo(major, minor, arb);
    }

    /// <summary>移植自 oujiaflash.cs ParseArbDeviceSlot：从 getprop / bootctl 输出中提取 a / b 槽位。</summary>
    public static string? ParseArbDeviceSlot(string? output)
    {
        if (string.IsNullOrWhiteSpace(output)) return null;
        var m = System.Text.RegularExpressions.Regex.Match(output, @"[_-]?(a|b)\s*$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value.ToLowerInvariant() : null;
    }

    public sealed record DeviceArbResult(Platform Platform, string Serial, string? Slot, ArbInfo? Arb, string Message)
    {
        public override string ToString() => Arb is not null
            ? $"高通 {Slot} 槽 / {Arb}"
            : Message;
    }

    /// <summary>
    /// 移植自 oujiaflash.cs DetectCurrentDeviceArbAsync：
    /// 通过 ADB Shell ROOT 回读设备当前槽的 xbl_config 分区并解析 ARB 熔断索引。
    /// 使用 adb exec-out 流式读取，不经 /sdcard 中转。
    /// </summary>
    public async Task<DeviceArbResult> DetectDeviceArbAsync(string? preferredSerial = null,
        CancellationToken ct = default)
    {
        var adb = ToolResolver.FindInPath("adb")
            ?? throw new InvalidOperationException("未找到 adb，无法读取设备 xbl_config");

        var (_, devicesOutput, _) = await RunAdbAsync(adb, "", "devices", ct);
        var devices = devicesOutput.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => System.Text.RegularExpressions.Regex.Match(l.Trim(),
                @"^(?<serial>\S+)\s+(?<state>device|recovery|unauthorized|offline|no permissions)(?:\s.*)?$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            .Where(m => m.Success)
            .Select(m => (Serial: m.Groups["serial"].Value, State: m.Groups["state"].Value.ToLowerInvariant()))
            .ToList();

        if (devices.Count == 0)
            throw new InvalidOperationException("未检测到 ADB 设备；Fastboot 模式无法可靠回读 xbl_config，请进入系统 ROOT 或 Recovery 后重试");
        var target = !string.IsNullOrWhiteSpace(preferredSerial)
            ? devices.FirstOrDefault(d => d.Serial.Equals(preferredSerial.Trim(), StringComparison.OrdinalIgnoreCase))
            : devices.Count == 1 ? devices[0] : default;
        if (target.Serial is null)
            throw new InvalidOperationException("检测到多台设备或所选设备不在 ADB 模式，请先指定序列号");
        if (target.State is not ("device" or "recovery"))
            throw new InvalidOperationException($"ADB 设备当前状态为 {target.State}，请授权 USB 调试并重试");

        string serial = target.Serial;
        string prefix = $"-s \"{serial}\"";
        var (_, idOut, _) = await RunAdbAsync(adb, prefix, "shell id", ct);
        bool useSu = !System.Text.RegularExpressions.Regex.IsMatch(idOut, @"\buid=0\b");
        if (useSu)
        {
            var (_, suId, _) = await RunAdbAsync(adb, prefix, "shell \"su -c 'id'\"", ct);
            if (!System.Text.RegularExpressions.Regex.IsMatch(suId, @"\buid=0\b"))
                return new DeviceArbResult(Platform.Unknown, serial, null, null,
                    "未授予 Shell ROOT 权限，无法回读 xbl_config；请在 ROOT 管理器中授权 shell 后重试");
        }
        _log($"[设备ARB] {serial} 已获取 Shell ROOT 权限");

        string shellWrap(string cmd) => useSu
            ? $"shell \"su -c '{cmd.Replace("'", "'\\''")}'\""
            : $"shell \"{cmd}\"";

        var (_, partOut, _) = await RunAdbAsync(adb, prefix,
            shellWrap("for p in /dev/block/by-name /dev/block/bootdevice/by-name; do if [ -d $p ]; then ls -1 $p; break; fi; done"), ct);
        var partitions = partOut.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim()).Where(l => System.Text.RegularExpressions.Regex.IsMatch(l, @"^[A-Za-z0-9._-]+$")).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (partitions.Count == 0) throw new InvalidOperationException("无法读取设备分区表，不能判断处理器平台");

        if (partitions.Contains("lk") || partitions.Contains("lk_a") || partitions.Contains("lk_b"))
            return new DeviceArbResult(Platform.MediaTek, serial, null, null, "联发科（天玑）处理器无熔断机制");

        string? slot = null;
        foreach (var prop in new[] { "ro.boot.slot_suffix", "ro.boot.slot" })
        {
            var (_, o, _) = await RunAdbAsync(adb, prefix, $"shell getprop {prop}", ct);
            slot = ParseArbDeviceSlot(o);
            if (slot is not null) break;
        }
        if (slot is null)
        {
            var (_, o, _) = await RunAdbAsync(adb, prefix, "shell bootctl get-current-slot", ct);
            slot = ParseArbDeviceSlot(o) is { } s ? (s == "0" ? "a" : s == "1" ? "b" : s) : null;
        }
        if (slot is null) throw new InvalidOperationException("无法读取设备当前启动槽位");

        string partitionName = $"xbl_config_{slot}";
        string? devicePath = null;
        foreach (var root in new[] { "/dev/block/by-name", "/dev/block/bootdevice/by-name" })
        {
            var candidate = $"{root}/{partitionName}";
            var (_, o, _) = await RunAdbAsync(adb, prefix, shellWrap($"test -r {candidate} && echo VIOLET_ARB_XBL_FOUND"), ct);
            if (o.Contains("VIOLET_ARB_XBL_FOUND", StringComparison.Ordinal)) { devicePath = candidate; break; }
        }
        if (devicePath is null)
            throw new InvalidOperationException($"未找到当前 {slot} 槽对应的 {partitionName} 分区");

        var tmp = Path.Combine(Path.GetTempPath(), "violet-device-arb", Guid.NewGuid().ToString("N") + ".img");
        Directory.CreateDirectory(Path.GetDirectoryName(tmp)!);
        try
        {
            // 与上游 ReadAdbPartitionImageAsync 等价：dd 原始输出直接写本地文件
            string ddCommand = useSu ? $"su -c 'toybox dd if={devicePath} 2>/dev/null'" : $"toybox dd if={devicePath} 2>/dev/null";
            var psi = new ProcessStartInfo(adb, $"{prefix} exec-out \"{ddCommand}\"")
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
            };
            using var proc = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 adb exec-out");
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 65536))
                await proc.StandardOutput.BaseStream.CopyToAsync(fs, ct);
            await proc.WaitForExitAsync(ct);
            if (new FileInfo(tmp).Length < 64)
                throw new InvalidDataException("设备返回的 xbl_config 镜像为空或不完整");
            var info = ParseXblConfigArb(tmp);
            return new DeviceArbResult(Platform.Qualcomm, serial, slot, info,
                $"高通 {slot} 槽 / {info}");
        }
        finally
        {
            try { File.Delete(tmp); } catch { /* ignore */ }
        }
    }

    private static async Task<(bool Success, string Output, int ExitCode)> RunAdbAsync(
        string adb, string prefix, string args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(adb, string.IsNullOrEmpty(prefix) ? args : $"{prefix} {args}")
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
        };
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 adb");
        var outTask = proc.StandardOutput.ReadToEndAsync(ct);
        var errTask = proc.StandardError.ReadToEndAsync(ct);
        await Task.WhenAll(outTask, errTask);
        await proc.WaitForExitAsync(ct);
        var o = outTask.Result;
        var e = errTask.Result;
        return (proc.ExitCode == 0, o + e, proc.ExitCode);
    }

    // ── 设备与分区判定 ────────────────────────────────────────────────────

    public async Task<List<string>> WaitForFastbootDevicesAsync(TimeSpan timeout, CancellationToken ct = default)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            var (_, output, _) = await RunFastbootAsync("", "devices", ct: ct);
            var serials = output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(l => Regex.Match(l.Trim(), @"^(\S+)\s+fastboot", RegexOptions.IgnoreCase))
                .Where(m => m.Success).Select(m => m.Groups[1].Value).ToList();
            if (serials.Count > 0) return serials;
            try { await Task.Delay(1000, ct); } catch (OperationCanceledException) { break; }
        }
        return new List<string>();
    }

    public async Task<string> PrepareFastbootdAsync(string preferredSerial,
        bool requireExistingFastbootd, CancellationToken ct = default)
    {
        var serials = await WaitForFastbootDevicesAsync(TimeSpan.FromSeconds(20), ct);
        if (serials.Count == 0) throw new InvalidOperationException("未检测到 Fastboot 设备");
        var serial = !string.IsNullOrWhiteSpace(preferredSerial) && serials.Contains(preferredSerial)
            ? preferredSerial : serials[0];
        var isFbd = await IsFastbootdAsync(serial, ct);
        if (isFbd) { _log($"设备 [{serial}] 已进入 FastbootD"); return serial; }
        if (requireExistingFastbootd) throw new InvalidOperationException("仅 FastbootD 模式要求设备已处于 FastbootD");
        _log($"设备 [{serial}] 当前为 Bootloader Fastboot，正在切换至 FastbootD…");
        var r = await RunFastbootAsync(serial, "reboot-fastboot", ct: ct);
        _log($"reboot-fastboot：{r.Output.Trim()}");
        var fbdSerials = await WaitForFastbootDevicesAsync(TimeSpan.FromSeconds(60), ct);
        if (fbdSerials.Count == 0) throw new InvalidOperationException("等待 FastbootD 设备超时");
        serial = fbdSerials.Contains(serial) ? serial : fbdSerials[0];
        if (!await IsFastbootdAsync(serial, ct)) throw new InvalidOperationException("设备重启后未进入 FastbootD");
        return serial;
    }

    public async Task<bool> IsFastbootdAsync(string serial, CancellationToken ct = default)
    {
        var r = await RunFastbootAsync(serial, "getvar is-userspace", ct: ct);
        return r.Output.Contains("is-userspace: yes", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<string> GetCurrentSlotAsync(string serial, CancellationToken ct = default)
    {
        var r = await RunFastbootAsync(serial, "getvar current-slot", ct: ct);
        var m = Regex.Match(r.Output, @"current-slot:\s*([ab])\b", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value.ToLowerInvariant() : "";
    }

    public static HashSet<string> ParseAvailablePartitions(string getvarAll)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in Regex.Matches(getvarAll ?? "", @"partition-(?:size|type):([^:\s]+)\s*:", RegexOptions.IgnoreCase))
            set.Add(m.Groups[1].Value.Trim());
        return set;
    }

    public static string NormalizePartitionBaseName(string name)
    {
        var s = (name ?? "").Trim();
        if (s.EndsWith("_a", StringComparison.OrdinalIgnoreCase) || s.EndsWith("_b", StringComparison.OrdinalIgnoreCase))
            return s[..^2];
        return s;
    }

    public static string? ResolveTargetPartition(string name, string slot, HashSet<string> available)
    {
        var baseName = NormalizePartitionBaseName(name);
        var s = (slot ?? "").Trim().TrimStart('_').ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(baseName) || s is not ("a" or "b")) return null;
        var slotted = $"{baseName}_{s}";
        if (available.Contains(slotted)) return slotted;
        if (available.Contains(baseName)) return baseName;
        return null;
    }

    public async Task<(Platform Platform, HashSet<string> Partitions)> DetectPlatformAsync(
        string serial, IReadOnlyList<ImageItem> images, CancellationToken ct = default)
    {
        var vars = await AutumnBoxToolsService.GetFastbootVarsAsync(serial, ct);
        if (string.IsNullOrWhiteSpace(vars.Raw))
            throw new InvalidOperationException("无法读取 FastbootD 分区表，请检查数据线与连接稳定性");
        var parts = ParseAvailablePartitions(vars.Raw);
        bool isMtk = Regex.IsMatch(vars.Raw, @"partition-(?:size|type):(?:lk|lk_a|lk_b)\s*:", RegexOptions.IgnoreCase);
        bool hasLk = images.Any(i => NormalizePartitionBaseName(i.Name).Equals("lk", StringComparison.OrdinalIgnoreCase));
        bool hasXbl = images.Any(i => NormalizePartitionBaseName(i.Name) is "xbl" or "xbl_config");
        if (hasLk && hasXbl) throw new InvalidOperationException("刷写文件同时包含联发科 lk 与高通 xbl 特征文件");
        if (isMtk && hasXbl) throw new InvalidOperationException("设备为联发科，但刷写文件仅含高通 xbl 特征文件");
        if (!isMtk && hasLk) throw new InvalidOperationException("设备为高通，但刷写文件仅含联发科 lk 特征文件");
        var platform = isMtk ? Platform.MediaTek : Platform.Qualcomm;
        _log($"设备处理器：{(isMtk ? "联发科" : "高通骁龙")}，分区表共 {parts.Count} 个分区");
        return (platform, parts);
    }

    // ── 主刷写流程 ────────────────────────────────────────────────────────

    public async Task FlashAsync(FlashOptions options, CancellationToken ct = default)
    {
        var selected = options.Images.Where(i => i.Selected && !string.IsNullOrWhiteSpace(i.Path) && File.Exists(i.Path)).ToList();
        if (selected.Count == 0) throw new InvalidOperationException("没有已勾选且有效的镜像文件");
        if (selected.Any(i => i.Path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
                              i.Name.Equals("payload", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("检测到未解包的 Payload.bin 或全量包 ZIP，请先解包");
        string serial = await PrepareFastbootdAsync(options.PreferredSerial,
            options.Mode == FlashMode.PureFastbootd, ct);
        var (platform, available) = await DetectPlatformAsync(serial, selected, ct);
        if (options.Mode == FlashMode.PureFastbootd && platform == Platform.MediaTek)
            throw new InvalidOperationException("仅 FastbootD 线刷不适用于联发科设备");

        string slot = await GetCurrentSlotAsync(serial, ct);
        if (string.IsNullOrEmpty(slot)) throw new InvalidOperationException("无法读取当前槽位 current-slot");

        // 强力线刷 / AB 通刷：按上游 ExecutePowerFlashProcess / ExecuteABFlashProcess
        // 先做 Super 逻辑分区重构（切 A 槽 → 删除双槽逻辑分区 → 40 扇区占位重建）。
        if (options.Mode is FlashMode.Force or FlashMode.Ab)
        {
            var extra = FindRequiredAdditionalImages(AppContext.BaseDirectory);
            if (options.Mode == FlashMode.Ab && extra.Count < 2)
                throw new InvalidOperationException("AB 通刷需要 tmp/my_company.img 与 tmp/my_preload.img，缺少：" +
                    string.Join("、", new[] { "my_company", "my_preload" }
                        .Where(n => !extra.ContainsKey(n)).Select(n => $"tmp/{n}.img")));
            if (extra.Count > 0)
            {
                foreach (var kv in extra)
                {
                    _log($"额外镜像就绪：{kv.Key} <= {kv.Value}");
                    if (!selected.Any(i => i.Name.Equals(kv.Key, StringComparison.OrdinalIgnoreCase)))
                        selected.Add(new ImageItem(kv.Key, "", kv.Value));
                }
            }

            var logicalBases = selected
                .Select(i => NormalizePartitionBaseName(i.Name))
                .Where(n => LogicalPartitions.Contains(n))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var logicalTargets = BuildLogicalTargetNames(logicalBases).ToList();
            if (logicalBases.Count == 0)
                throw new InvalidOperationException("强力线刷 / AB 通刷未检测到任何逻辑分区镜像，无法重构 Super");
            _log($"开始 Super 重构（{options.Mode}）：{logicalBases.Count} 个逻辑分区基名，{logicalTargets.Count} 个目标分区");
            var rebuilt = await RebuildSuperAsync(slot, logicalBases, logicalTargets, serial, ct);
            if (!rebuilt) throw new InvalidOperationException("Super 重构失败（修复 Super / Super 真死），已终止刷写");
        }

        // 仅 FBD 模式刷到非活动槽，普通模式刷到当前槽；强力/AB 遵循上游切 A 槽或用户指定槽
        string targetSlot = options.Mode switch
        {
            FlashMode.PureFastbootd => slot == "a" ? "b" : "a",
            FlashMode.Force => "a",
            FlashMode.Ab => string.IsNullOrWhiteSpace(options.TargetSlot)
                ? "a"
                : options.TargetSlot.Trim().TrimStart('_').ToLowerInvariant(),
            _ => slot
        };
        var order = selected.OrderBy(i => i.SizeBytes).ToList();
        _log($"开始线刷：{order.Count} 个镜像，模式 {options.Mode}，目标槽 {targetSlot.ToUpperInvariant()}");

        int ok = 0, fail = 0;
        foreach (var img in order)
        {
            ct.ThrowIfCancellationRequested();
            var target = ResolveTargetPartition(img.Name, targetSlot, available);
            if (target is null)
            {
                _log($"跳过 {img.Name}：设备分区表中不存在 {NormalizePartitionBaseName(img.Name)}_{targetSlot} 或无槽分区");
                fail++;
                continue;
            }
            var success = await FlashOneAsync(serial, target, img.Path, ct);
            if (success) ok++; else fail++;
        }
        _log($"分区刷写结束：成功 {ok} / 失败 {fail}");

        // 高通普通模式：modem 需在 Bootloader Fastboot 下分半写入 modem_a / modem_b
        if (options.Mode == FlashMode.Normal && platform == Platform.Qualcomm)
        {
            var modem = order.FirstOrDefault(i =>
                NormalizePartitionBaseName(i.Name).Equals("modem", StringComparison.OrdinalIgnoreCase));
            if (modem is not null && available.Contains("modem_a") && available.Contains("modem_b"))
            {
                await RunFastbootAsync(serial, "reboot bootloader", ct: ct);
                var bl = await WaitForFastbootDevicesAsync(TimeSpan.FromSeconds(60), ct);
                if (bl.Count > 0)
                {
                    serial = bl.Contains(serial) ? serial : bl[0];
                    _ = await FlashOneAsync(serial, "modem_a", modem.Path, ct);
                    _ = await FlashOneAsync(serial, "modem_b", modem.Path, ct);
                }
            }
        }

        if (fail > 0 && options.Mode == FlashMode.PureFastbootd)
        {
            _log("仅 FBD 模式存在分区失败，已取消自动重启并保留 FastbootD");
            return;
        }

        if (!await IsFastbootdAsync(serial, ct))
        {
            try { await PrepareFastbootdAsync(serial, false, ct); } catch (Exception ex) { _log($"切回 FastbootD 失败：{ex.Message}"); }
        }
        if (options.EraseFrp)
        {
            var frp = await RunFastbootAsync(serial, "erase frp", ct: ct);
            _log($"擦除 FRP：{(frp.Success ? "OK" : frp.Output.Trim())}");
        }
        if (options.ClearData)
        {
            var w = await RunFastbootAsync(serial, "erase userdata", ct: ct);
            var m = await RunFastbootAsync(serial, "erase metadata", ct: ct);
            _log($"清除数据：userdata={(w.Success ? "OK" : "失败")}，metadata={(m.Success ? "OK" : "失败")}");
        }
        if (options.AutoReboot)
        {
            var r = await RunFastbootAsync(serial, "reboot", ct: ct);
            _log($"自动重启：{r.Output.Trim()}");
        }
    }

    private async Task<bool> FlashOneAsync(string serial, string target, string imagePath, CancellationToken ct)
    {
        var command = $"flash {target} \"{imagePath}\"";
        _log($"[FLASH] {target} <= {Path.GetFileName(imagePath)}");
        string? lastProgress = null;
        var r = await RunFastbootAsync(serial, command, line =>
        {
            var m = Regex.Match(line, @"^\s*\S+:\s+(?<cur>\d+(?:\.\d+)?)\s*(?<unit>KB|MB|GB|B)\/", RegexOptions.IgnoreCase);
            if (!m.Success) return;
            var p = $"{m.Groups["cur"].Value} {m.Groups["unit"].Value}";
            if (p != lastProgress) { lastProgress = p; _log($"  传输 {p}"); }
        }, ct);
        if (r.Success) _log($"  {target} ... OK");
        else _log($"  {target} ... 失败：{r.Output.Trim()}");
        return r.Success;
    }

    // ── Super 重构（强力线刷 / AB 通刷 / 仅 FastbootD 共用） ─────────────

    /// <summary>与上游一致的「逻辑分区不存在」判定：此类失败不视为错误。</summary>
    public static bool IsLogicalPartitionMissingOutput(string output)
        => output.Contains("not found", StringComparison.OrdinalIgnoreCase) ||
           output.Contains("does not exist", StringComparison.OrdinalIgnoreCase) ||
           output.Contains("no such partition", StringComparison.OrdinalIgnoreCase) ||
           output.Contains("unknown partition", StringComparison.OrdinalIgnoreCase);

    /// <summary>查找 AB 通刷必需的 tmp/my_company.img 与 tmp/my_preload.img。</summary>
    public static Dictionary<string, string> FindRequiredAdditionalImages(string baseDirectory)
    {
        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var tmp = Path.Combine(baseDirectory, "tmp");
        foreach (var name in new[] { "my_company", "my_preload" })
        {
            var path = Path.Combine(tmp, name + ".img");
            if (File.Exists(path)) found[name] = path;
        }
        return found;
    }

    /// <summary>由逻辑分区基名生成 a/b 双槽目标名（已带槽后缀的保持不变）。</summary>
    public static IEnumerable<string> BuildLogicalTargetNames(IEnumerable<string> baseNames)
    {
        foreach (var name in baseNames.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var baseName = NormalizePartitionBaseName(name);
            if (string.IsNullOrWhiteSpace(baseName)) continue;
            var suffix = name.EndsWith("_a", StringComparison.OrdinalIgnoreCase) ? "_a"
                       : name.EndsWith("_b", StringComparison.OrdinalIgnoreCase) ? "_b" : null;
            if (suffix is not null)
                yield return baseName + suffix;
            else
            {
                yield return baseName + "_a";
                yield return baseName + "_b";
            }
        }
    }

    /// <summary>
    /// 移植自上游 ExecutePowerFlashProcess / SetActiveSlot /
    /// DeleteLogicalPartitionsForBothSlots / CreateLogicalPartitionTargets。
    /// </summary>
    public async Task<bool> RebuildSuperAsync(string currentSlot,
        IReadOnlyCollection<string> logicalBaseNames,
        IReadOnlyCollection<string> logicalTargetNames,
        string serial, CancellationToken ct = default)
    {
        currentSlot = (currentSlot ?? "").Trim().TrimStart('_').ToLowerInvariant();
        if (currentSlot is not ("a" or "b"))
            throw new InvalidOperationException("无法检测当前槽位，无法安全重构 Super");

        if (currentSlot != "a")
        {
            _log($"安全切换设备槽位 {currentSlot.ToUpperInvariant()} → A");
            var setActive = await RunFastbootAsync(serial, "set_active a", ct: ct);
            if (setActive.ExitCode != 0 || !setActive.Success)
            {
                _log($"切换槽位失败：{setActive.Output.Trim()}");
                return false;
            }
        }

        _log("删除 A/B 双槽逻辑分区…");
        foreach (var slot in new[] { "a", "b" })
        {
            foreach (var rawName in logicalBaseNames.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                ct.ThrowIfCancellationRequested();
                var baseName = NormalizePartitionBaseName(rawName);
                var full = baseName + "_" + slot;
                var del = await RunFastbootAsync(serial, $"delete-logical-partition {full}", ct: ct);
                if (del.ExitCode == 0 && (del.Success || IsLogicalPartitionMissingOutput(del.Output)))
                    _log($"  删除 {full} ... OK");
                else
                {
                    _log($"  删除 {full} 失败：{del.Output.Trim()}");
                    _log("修复 Super 失败：Super 真死，已终止刷写");
                    return false;
                }
            }
        }

        _log("重新创建逻辑分区（40 扇区占位）…");
        foreach (var target in logicalTargetNames.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            var create = await RunFastbootAsync(serial, $"create-logical-partition {target} 40", ct: ct);
            if (create.ExitCode == 0 && create.Success)
                _log($"  创建 {target} ... OK");
            else
            {
                _log($"  创建 {target} 失败：{create.Output.Trim()}");
                _log("修复 Super 失败：Super 真死，已终止刷写");
                return false;
            }
        }
        _log("修复 Super 完成");
        return true;
    }

    /// <summary>自测：分区表判定、槽位解析、售后散包优先级、xbl_config ARB 解析、Super 重构规则。</summary>
    public static string SelfTest()
    {
        // 1. 高通分区表与目标槽解析
        const string getvar = "(bootloader) partition-size:boot_a: 0x100000\n" +
                              "(bootloader) partition-size:modem_a: 0x200000\n" +
                              "(bootloader) partition-size:modem_b: 0x200000\n";
        var qc = ParseAvailablePartitions(getvar);
        if (qc.Count != 3 || ResolveTargetPartition("boot", "a", qc) != "boot_a" ||
            ResolveTargetPartition("boot_a", "b", qc) is not null ||
            ResolveTargetPartition("modem", "b", qc) != "modem_b" ||
            ResolveTargetPartition("missing", "a", qc) is not null)
            throw new InvalidOperationException("分区表/槽位自测失败");

        // 2. 联发科判定
        const string mtk = "(bootloader) partition-size:lk_a: 0x100000\n(bootloader) partition-size:boot_a: 0x100000\n";
        if (!Regex.IsMatch(mtk, @"partition-(?:size|type):(?:lk|lk_a|lk_b)\s*:", RegexOptions.IgnoreCase))
            throw new InvalidOperationException("联发科特征判定自测失败");

        // 3. 售后散包目录解析（含 my_bigball 优先级与 userdata 过滤）
        var tmp = Path.Combine(Path.GetTempPath(), "violet_ouga_selftest_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(tmp, "IMAGES", "my_bigball"));
            Directory.CreateDirectory(Path.Combine(tmp, "RADIO"));
            File.WriteAllBytes(Path.Combine(tmp, "IMAGES", "my_bigball", "my_bigball.img"), new byte[16]);
            File.WriteAllBytes(Path.Combine(tmp, "IMAGES", "my_bigball_1.img"), new byte[16]);
            File.WriteAllBytes(Path.Combine(tmp, "IMAGES", "boot.img"), new byte[32]);
            File.WriteAllBytes(Path.Combine(tmp, "IMAGES", "userdata.img"), new byte[16]);
            File.WriteAllBytes(Path.Combine(tmp, "RADIO", "modem.img"), new byte[64]);
            var items = LoadImagesFromDirectory(tmp, afterSalesMode: true);
            var names = items.Select(i => i.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (!names.Contains("my_bigball") || !names.Contains("boot") || !names.Contains("modem") ||
                names.Contains("userdata") || names.Contains("my_bigball_1"))
                throw new InvalidOperationException("售后散包解析自测失败");

            // 4. 合成 xbl_config ELF64 验证 ARB 索引
            var elf = new byte[120 + 48];
            elf[0] = 0x7F; elf[1] = (byte)'E'; elf[2] = (byte)'L'; elf[3] = (byte)'F';
            elf[4] = 2; elf[5] = 1;
            BinaryPrimitives.WriteUInt64LittleEndian(elf.AsSpan(0x20, 8), 64);   // e_phoff
            BinaryPrimitives.WriteUInt16LittleEndian(elf.AsSpan(0x36, 2), 56);   // e_phentsize
            BinaryPrimitives.WriteUInt16LittleEndian(elf.AsSpan(0x38, 2), 1);    // e_phnum
            BinaryPrimitives.WriteUInt32LittleEndian(elf.AsSpan(64, 4), 0);      // PT_NULL
            BinaryPrimitives.WriteUInt64LittleEndian(elf.AsSpan(64 + 0x08, 8), 120);
            BinaryPrimitives.WriteUInt64LittleEndian(elf.AsSpan(64 + 0x20, 8), 48);
            BinaryPrimitives.WriteUInt32LittleEndian(elf.AsSpan(120, 4), 1);     // version
            BinaryPrimitives.WriteUInt32LittleEndian(elf.AsSpan(120 + 12, 4), 12); // oemSize
            BinaryPrimitives.WriteUInt32LittleEndian(elf.AsSpan(120 + 36, 4), 7);  // major
            BinaryPrimitives.WriteUInt32LittleEndian(elf.AsSpan(120 + 40, 4), 1);  // minor
            BinaryPrimitives.WriteUInt32LittleEndian(elf.AsSpan(120 + 44, 4), 3);  // arb
            var arbFile = Path.Combine(tmp, "xbl_config.elf");
            File.WriteAllBytes(arbFile, elf);
            var arb = ParseXblConfigArb(arbFile);
            if (arb.MajorVersion != 7 || arb.MinorVersion != 1 || arb.ArbIndex != 3 || !arb.Fused)
                throw new InvalidOperationException("ARB 解析自测失败");

            // 5. Super 重构规则：缺失分区判定、双槽目标名、AB 额外镜像
            if (!IsLogicalPartitionMissingOutput("FAILED (remote: 'No such partition')") ||
                IsLogicalPartitionMissingOutput("FAILED (remote: 'Too large')"))
                throw new InvalidOperationException("逻辑分区缺失判定自测失败");
            var targets = BuildLogicalTargetNames(new[] { "system", "vendor_a" }).ToList();
            if (targets.Count != 3 || !targets.Contains("system_a") || !targets.Contains("system_b") || !targets.Contains("vendor_a"))
                throw new InvalidOperationException("双槽逻辑目标名自测失败");
            Directory.CreateDirectory(Path.Combine(tmp, "tmp"));
            File.WriteAllBytes(Path.Combine(tmp, "tmp", "my_company.img"), new byte[8]);
            File.WriteAllBytes(Path.Combine(tmp, "tmp", "my_preload.img"), new byte[8]);
            if (FindRequiredAdditionalImages(tmp).Count != 2)
                throw new InvalidOperationException("AB 额外镜像查找自测失败");
            // 6. 设备侧 ARB 槽位解析
            if (ParseArbDeviceSlot("_a") != "a" || ParseArbDeviceSlot("b\n") != "b" ||
                ParseArbDeviceSlot("0") is not null)
                throw new InvalidOperationException("设备侧槽位解析自测失败");
            // 7. 分区表校验与修复 FBD 关键分区预设
            var okTable = ValidatePartitionTableCompatibility(
                new[] { new ImageItem("boot_a", "", Path.Combine(tmp, "IMAGES", "boot.img")),
                        new ImageItem("system_a", "", Path.Combine(tmp, "IMAGES", "my_bigball_1.img")) },
                qc);
            if (!okTable.Ok || okTable.Missing.Count != 0)
                throw new InvalidOperationException("分区表校验通过路径自测失败");
            var badTable = ValidatePartitionTableCompatibility(
                new[] { new ImageItem("preloader_a", "", Path.Combine(tmp, "IMAGES", "boot.img")) }, qc);
            if (badTable.Ok || !badTable.Missing.Contains("preloader"))
                throw new InvalidOperationException("分区表校验拦截路径自测失败");
            if (RepairFbdCriticalPartitions["高通"].Length != 9 || RepairFbdCriticalPartitions["联发科"].Length != 8)
                throw new InvalidOperationException("修复 FBD 关键分区预设自测失败");

            return $"欧加线刷自测通过：高通/联发科分区判定、售后散包 {items.Count} 项、ARB {arb}、Super 重构、分区表校验、修复 FBD 预设、设备侧槽位";
        }
        finally
        {
            try { Directory.Delete(tmp, recursive: true); } catch { }
        }
    }
}

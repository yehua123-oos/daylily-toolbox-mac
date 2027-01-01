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
using System.Xml.Linq;
using VioletToolBox.Mac.Tools;

namespace VioletToolBox.Mac.Core;

/// <summary>
/// 可视刷写核心服务：从上游 MainWindow.FastbootGpt.cs 与 MainWindow.xaml.cs 移植。
/// 去除 WPF 依赖，统一使用 macOS arm64 原生 adb / fastboot，GPT 解析与 CRC 校验逻辑与上游一致。
/// </summary>
public sealed class FastbootVisualService
{
    public sealed record PartitionRow(string Name, string Size, string Type, string DevicePath);
    public sealed record AdbDevice(bool Success, string Serial, string Error);

    public sealed record AdbGptPartition(
        string Name, int Lun, int SectorSize, ulong FirstLba, ulong LastLba)
    {
        public ulong SectorCount => LastLba >= FirstLba ? LastLba - FirstLba + 1 : 0;
    }

    public sealed record AdbGptDisk(
        string BlockName, int Lun, int SectorSize, ulong TotalLogicalSectors,
        ulong MainSectorCount, ulong BackupStartLba, ulong BackupSectorCount,
        byte[] MainBytes, byte[] BackupBytes, List<AdbGptPartition> Partitions);

    private sealed record RawProgramEntry(
        string FileName, string Label, int Lun, int SectorSize,
        ulong StartSector, ulong SectorCount);

    private readonly Action<string> _log;

    public FastbootVisualService(Action<string> log) => _log = log;

    private static string RequireTool(string name)
        => ToolResolver.FindInPath(name)
           ?? throw new FileNotFoundException($"未找到 {name}，请先通过 Homebrew 安装 android-platform-tools");

    private async Task<string> RunShellAsync(string exe, string arguments, CancellationToken ct)
        => (await RunShellWithResultAsync(exe, arguments, ct)).Output;

    /// <summary>统一执行外部工具；fastboot 直连 USB 必须串行，取消时终止子进程避免占用 USB。</summary>
    private async Task<(int ExitCode, string Output)> RunShellWithResultAsync(string exe, string arguments, CancellationToken ct)
    {
        var resolved = RequireTool(exe);
        var isFastboot = exe.Equals("fastboot", StringComparison.OrdinalIgnoreCase);
        if (isFastboot) await DeviceInfoService.FastbootGate.WaitAsync(ct);
        try
        {
            var psi = new ProcessStartInfo(resolved, arguments)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"无法启动 {exe}");
            try
            {
                var outTask = proc.StandardOutput.ReadToEndAsync(ct);
                var errTask = proc.StandardError.ReadToEndAsync(ct);
                await Task.WhenAll(outTask, errTask);
                await proc.WaitForExitAsync(ct);
                var stdout = outTask.Result;
                var stderr = errTask.Result;
                return (proc.ExitCode, string.IsNullOrWhiteSpace(stderr) ? stdout : stdout + "\n" + stderr);
            }
            catch
            {
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { /* 已退出 */ }
                throw;
            }
        }
        finally { if (isFastboot) DeviceInfoService.FastbootGate.Release(); }
    }

    public static bool LooksLikeFailure(string output)
        => output.Contains("FAILED", StringComparison.OrdinalIgnoreCase) ||
           output.Contains("error:", StringComparison.OrdinalIgnoreCase);

    private readonly Dictionary<string, bool> _nativeRootCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>恢复模式 / TWRP / 已 root 系统上 adb shell 本身即为 root，无需 su -c。</summary>
    private async Task<bool> HasNativeRootAsync(string serial, CancellationToken ct)
    {
        if (_nativeRootCache.TryGetValue(serial, out var cached)) return cached;
        var output = await RunShellAsync("adb", $"-s {serial} shell id", ct);
        bool root = Regex.IsMatch(output ?? "", @"\buid=0\b", RegexOptions.IgnoreCase);
        _nativeRootCache[serial] = root;
        return root;
    }

    private async Task<string> RootShellArgsAsync(string serial, string inner, CancellationToken ct)
        => (await HasNativeRootAsync(serial, ct))
            ? $"shell \"{inner.Replace("\"", "\\\"")}\""
            : $"shell \"su -c '{inner}'\"";

    // ── 设备发现与 ROOT 校验 ──────────────────────────────────────────────

    public async Task<AdbDevice> ResolveRootAdbDeviceAsync(string preferredSerial = "", CancellationToken ct = default)
    {
        var adb = RequireTool("adb");
        var devicesOutput = await RunShellAsync("adb", "devices", ct);
        var devices = devicesOutput
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(line => Regex.Match(line.Trim(), @"^(\S+)\s+(device|recovery|sideload|unauthorized|offline)$", RegexOptions.IgnoreCase))
            .Where(m => m.Success)
            .Select(m => (Serial: m.Groups[1].Value, State: m.Groups[2].Value.ToLowerInvariant()))
            .ToList();

        var target = !string.IsNullOrWhiteSpace(preferredSerial)
            ? devices.FirstOrDefault(d => d.Serial.Equals(preferredSerial, StringComparison.OrdinalIgnoreCase))
            : devices.Count == 1 ? devices[0] : default;

        if (string.IsNullOrWhiteSpace(target.Serial))
            return new AdbDevice(false, "", devices.Count > 1 ? "检测到多个 ADB 设备，请指定序列号" : "连接设备...未检测到设备");
        if (target.State is not ("device" or "recovery" or "sideload"))
            return new AdbDevice(false, target.Serial, "ADB 设备未授权或处于离线状态");

        bool hasRoot = await HasNativeRootAsync(target.Serial, ct);
        if (!hasRoot)
        {
            var rootOutput = await RunShellAsync("adb", $"-s {target.Serial} shell \"su -c 'id'\"", ct);
            hasRoot = Regex.IsMatch(rootOutput ?? "", @"\buid=0\b", RegexOptions.IgnoreCase);
        }
        if (!hasRoot)
            return new AdbDevice(false, target.Serial, "未授予 Shell ROOT 权限");

        _log($"已连接 [{target.Serial} · {target.State}] · Shell ROOT 已授权");
        return new AdbDevice(true, target.Serial, "");
    }

    public async Task<List<string>> ListAdbSerialsAsync(CancellationToken ct = default)
    {
        var output = await RunShellAsync("adb", "devices", ct);
        return output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => Regex.Match(l.Trim(), @"^(\S+)\s+(device|recovery|sideload)\b", RegexOptions.IgnoreCase))
            .Where(m => m.Success)
            .Select(m => m.Groups[1].Value)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<List<string>> ListFastbootSerialsAsync(CancellationToken ct = default)
    {
        var output = await RunShellAsync("fastboot", "devices", ct);
        return output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => Regex.Match(l.Trim(), @"^(\S+)\s+fastboot", RegexOptions.IgnoreCase))
            .Where(m => m.Success)
            .Select(m => m.Groups[1].Value)
            .ToList();
    }

    // ── 分区表读取 ────────────────────────────────────────────────────────

    public async Task<List<PartitionRow>> ReadAdbPartitionsAsync(string serial, CancellationToken ct = default)
    {
        var targetSerial = string.IsNullOrWhiteSpace(serial)
            ? (await ListAdbSerialsAsync(ct)).FirstOrDefault() ?? "" : serial;
        var prefix = string.IsNullOrWhiteSpace(targetSerial) ? "" : $"-s {targetSerial} ";
        var roots = new[] { "/dev/block/by-name", "/dev/block/bootdevice/by-name" };

        async Task<List<PartitionRow>> TryRoot(string root)
        {
            // 优先带容量与真实块设备信息（recovery / root shell 下的 blockdev 可用）
            var detailed = await RunShellAsync("adb",
                $"{prefix}{await RootShellArgsAsync(targetSerial, $"for f in {root}/*; do echo ${{f##*/}} $(blockdev --getsize64 $f 2>/dev/null) $(readlink $f); done", ct)}", ct);
            var parsed = ParseAdbPartitionInfo(detailed);
            if (parsed.Count > 0 && parsed.Any(p => p.Size != "--")) return parsed;
            var output = await RunShellAsync("adb", $"{prefix}{await RootShellArgsAsync(targetSerial, $"ls -l {root}", ct)}", ct);
            return ParseAdbPartitionInfo(output);
        }

        foreach (var root in roots)
        {
            ct.ThrowIfCancellationRequested();
            var list = await TryRoot(root);
            if (list.Count > 0) return FilterPartitions(list);
        }

        var found = await RunShellAsync("adb", $"{prefix}{await RootShellArgsAsync(targetSerial, "find /dev/block/platform -name by-name 2>/dev/null", ct)}", ct);
        foreach (var root in Regex.Matches(found ?? "", @"(?m)^(/dev/block/platform/[^\r\n]*/by-name)\s*$", RegexOptions.IgnoreCase)
                     .Cast<Match>().Select(m => m.Groups[1].Value.Trim()).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            var list = await TryRoot(root);
            if (list.Count > 0) return FilterPartitions(list);
        }
        return new List<PartitionRow>();
    }

    public async Task<List<PartitionRow>> ReadFastbootPartitionsAsync(string serial = "", CancellationToken ct = default)
    {
        // 高通 bootloader 的 getvar all 末尾可能不返回 EOF，必须使用带空闲超时的流式读取
        var vars = await AutumnBoxToolsService.GetFastbootVarsAsync(
            string.IsNullOrWhiteSpace(serial) ? null : serial.Trim(), ct);
        return ParseFastbootPartitionInfo(vars.Raw);
    }

    private static List<PartitionRow> FilterPartitions(List<PartitionRow> rows) => rows
        .Where(p => !p.Name.ToLowerInvariant().Contains("slot") &&
                    !new[] { "sda", "sdb", "sdc", "sdd", "sde", "sdf" }.Contains(p.Name.ToLowerInvariant()))
        .ToList();

    public static List<PartitionRow> ParseAdbPartitionInfo(string adbOutput)
    {
        var partitions = new Dictionary<string, PartitionRow>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in (adbOutput ?? "").Split('\n'))
        {
            var line = raw.Trim();
            if (string.IsNullOrEmpty(line) || line.StartsWith("total", StringComparison.OrdinalIgnoreCase)) continue;

            var stable = line.Split('|', 3, StringSplitOptions.None);
            if (stable.Length == 3)
            {
                var name = stable[0].Trim();
                if (!Regex.IsMatch(name, @"^[A-Za-z0-9._-]+$")) continue;
                long.TryParse(stable[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long size);
                partitions[name] = new PartitionRow(name, size > 0 ? FormatByteSize(size) : "--", "Block", stable[2].Trim());
                continue;
            }

            // "name size target" 形式（blockdev 容量 + readlink 目标）
            var detailed = Regex.Match(line, @"^(?<name>[A-Za-z0-9._-]+)\s+(?<size>\d+)\s+(?<target>/dev/\S+)$");
            if (detailed.Success)
            {
                long.TryParse(detailed.Groups["size"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long dsize);
                var dname = detailed.Groups["name"].Value;
                partitions[dname] = new PartitionRow(dname, dsize > 0 ? FormatByteSize(dsize) : "--", "Block", detailed.Groups["target"].Value);
                continue;
            }

            var symlink = Regex.Match(line, @"^(?<left>.+?)\s+->\s+(?<target>\S+)\s*$");
            if (!symlink.Success) continue;
            var left = symlink.Groups["left"].Value.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (left.Length == 0) continue;
            var fallback = left[^1];
            if (!Regex.IsMatch(fallback, @"^[A-Za-z0-9._-]+$")) continue;
            partitions[fallback] = new PartitionRow(fallback, "--", "Block", symlink.Groups["target"].Value);
        }
        return partitions.Values.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static List<PartitionRow> ParseFastbootPartitionInfo(string output)
    {
        var partitions = new Dictionary<string, PartitionRow>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in (output ?? "").Split('\n'))
        {
            var m = Regex.Match(line, @"(partition-size|partition-type):([^:\s]+):\s*(.+)");
            if (!m.Success) continue;
            var name = m.Groups[2].Value.Trim();
            var kind = m.Groups[1].Value;
            var value = m.Groups[3].Value.Trim();
            partitions.TryGetValue(name, out var row);
            row ??= new PartitionRow(name, "--", "", "");
            row = kind == "partition-size"
                ? row with { Size = FormatSize(value) }
                : row with { Type = value };
            partitions[name] = row;
        }
        return partitions.Values.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string FormatSize(string s)
    {
        var normalized = s.Trim();
        var style = normalized.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? NumberStyles.HexNumber : NumberStyles.Integer;
        if (style == NumberStyles.HexNumber) normalized = normalized[2..];
        return long.TryParse(normalized, style, CultureInfo.InvariantCulture, out long size)
            ? FormatByteSize(size) : s;
    }

    private static string FormatByteSize(long size)
    {
        if (size >= 1024L * 1024 * 1024) return $"{size / (1024.0 * 1024 * 1024):F2} GB";
        if (size >= 1024L * 1024) return $"{size / (1024.0 * 1024):F2} MB";
        if (size >= 1024) return $"{size / 1024.0:F2} KB";
        return $"{size} B";
    }

    // ── GPT 物理读取与校验（移植自 MainWindow.FastbootGpt.cs） ───────────────

    public async Task<List<AdbGptDisk>> ReadDeviceGptDisksAsync(
        string serial,
        Func<AdbGptDisk, Task>? onDiskCompleted = null,
        Action<int, int>? onProbeProgress = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var result = new List<AdbGptDisk>();
        var blocksOutput = await RunShellAsync("adb",
            $"-s {serial} {await RootShellArgsAsync(serial, "ls -1 /sys/class/block", ct)}", ct);
        var candidates = (blocksOutput ?? "")
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim())
            .Where(n => Regex.IsMatch(n, @"^sd[a-z]$", RegexOptions.IgnoreCase) ||
                        n.Equals("mmcblk0", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        int processed = 0;
        foreach (var block in candidates)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var probe = await RunShellAsync("adb",
                    $"-s {serial} {await RootShellArgsAsync(serial, $"test -b /dev/block/{block} && cat /sys/class/block/{block}/queue/logical_block_size && cat /sys/class/block/{block}/size && readlink -f /sys/class/block/{block}/device", ct)}", ct);
                var lines = (probe ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(s => s.Trim()).ToArray();
                if (lines.Length < 2 ||
                    !int.TryParse(lines[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int sectorSize) ||
                    !ulong.TryParse(lines[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong linux512Sectors) ||
                    sectorSize < 512 || sectorSize > 65536 || (sectorSize & (sectorSize - 1)) != 0)
                    continue;

                ulong logicalSectors = checked(linux512Sectors * 512UL) / (ulong)sectorSize;
                if (logicalSectors < 6) continue;

                int lun = ResolveLunNumber(block, lines.Skip(2).FirstOrDefault() ?? "");
                AdbGptDisk? disk;
                try
                {
                    disk = await ReadAndValidateGptDiskAsync(serial, block, lun, sectorSize, logicalSectors, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _log($"跳过 {block}：{ex.Message}");
                    continue;
                }

                if (disk is not null && result.All(d => d.Lun != disk.Lun))
                {
                    result.Add(disk);
                    if (onDiskCompleted is not null)
                    {
                        await onDiskCompleted(disk);
                        ct.ThrowIfCancellationRequested();
                    }
                }
            }
            finally
            {
                processed++;
                onProbeProgress?.Invoke(processed, candidates.Length);
            }
        }
        return result.GroupBy(d => d.Lun).Select(g => g.First()).OrderBy(d => d.Lun).ToList();
    }

    private static int ResolveLunNumber(string blockName, string devicePath)
    {
        var matches = Regex.Matches(devicePath ?? "", @":(\d+)(?:/|$)");
        if (matches.Count > 0 && int.TryParse(matches[^1].Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int lun))
            return lun;
        return Regex.IsMatch(blockName, @"^sd[a-z]$", RegexOptions.IgnoreCase)
            ? char.ToLowerInvariant(blockName[2]) - 'a' : 0;
    }

    private async Task<AdbGptDisk?> ReadAndValidateGptDiskAsync(
        string serial, string blockName, int lun, int sectorSize, ulong totalLogicalSectors, CancellationToken ct)
    {
        var initial = await ReadAdbBlockRangeAsync(serial, blockName, sectorSize, 0, 2, ct);
        if (initial.Length < sectorSize * 2 || Encoding.ASCII.GetString(initial, sectorSize, 8) != "EFI PART")
            return null;

        var primaryHeader = initial.Skip(sectorSize).Take(sectorSize).ToArray();
        ulong backupHeaderLba = BinaryPrimitives.ReadUInt64LittleEndian(primaryHeader.AsSpan(32, 8));
        ulong entryLba = BinaryPrimitives.ReadUInt64LittleEndian(primaryHeader.AsSpan(72, 8));
        uint entryCount = BinaryPrimitives.ReadUInt32LittleEndian(primaryHeader.AsSpan(80, 4));
        uint entrySize = BinaryPrimitives.ReadUInt32LittleEndian(primaryHeader.AsSpan(84, 4));
        ValidateGptGeometry(entryLba, entryCount, entrySize, backupHeaderLba, totalLogicalSectors, sectorSize);

        ulong entryBytes = checked((ulong)entryCount * entrySize);
        ulong mainSectorCount = DivideRoundUp(checked(entryLba * (ulong)sectorSize + entryBytes), (ulong)sectorSize);
        var mainBytes = await ReadAdbBlockRangeAsync(serial, blockName, sectorSize, 0, mainSectorCount, ct);
        ValidateGptHeaderAndEntries(mainBytes, checked((int)(entryLba * (ulong)sectorSize)), sectorSize, entryCount, entrySize);

        var backupHeaderBytes = await ReadAdbBlockRangeAsync(serial, blockName, sectorSize, backupHeaderLba, 1, ct);
        if (backupHeaderBytes.Length < sectorSize || Encoding.ASCII.GetString(backupHeaderBytes, 0, 8) != "EFI PART")
            throw new InvalidDataException("备份 GPT Header 签名无效");
        ulong backupEntryLba = BinaryPrimitives.ReadUInt64LittleEndian(backupHeaderBytes.AsSpan(72, 8));
        if (backupEntryLba >= backupHeaderLba) throw new InvalidDataException("备份 GPT 条目位置无效");
        ulong backupSectorCount = backupHeaderLba - backupEntryLba + 1;
        var backupBytes = await ReadAdbBlockRangeAsync(serial, blockName, sectorSize, backupEntryLba, backupSectorCount, ct);
        int backupHeaderOffset = checked((int)((backupHeaderLba - backupEntryLba) * (ulong)sectorSize));
        ValidateGptHeaderAndEntries(backupBytes, 0, sectorSize, entryCount, entrySize, backupHeaderOffset);

        var primaryEntries = mainBytes.Skip(checked((int)(entryLba * (ulong)sectorSize))).Take(checked((int)entryBytes)).ToArray();
        var backupEntries = backupBytes.Take(checked((int)entryBytes)).ToArray();
        if (!primaryEntries.SequenceEqual(backupEntries))
            throw new InvalidDataException("主、备 GPT 分区条目不一致");

        return new AdbGptDisk(blockName, lun, sectorSize, totalLogicalSectors, mainSectorCount,
            backupEntryLba, backupSectorCount, mainBytes, backupBytes,
            ParseGptPartitions(primaryEntries, entryCount, entrySize, lun, sectorSize));
    }

    private static void ValidateGptGeometry(ulong entryLba, uint entryCount, uint entrySize,
        ulong backupHeaderLba, ulong totalLogicalSectors, int sectorSize)
    {
        if (entryLba < 2 || entryCount == 0 || entryCount > 16384 ||
            entrySize < 128 || entrySize > 4096 || entrySize % 8 != 0 ||
            backupHeaderLba <= entryLba || backupHeaderLba >= totalLogicalSectors)
            throw new InvalidDataException("GPT 几何信息无效");
        ulong bytes = checked((ulong)entryCount * entrySize);
        if (bytes > 64UL * 1024 * 1024 || entryLba + DivideRoundUp(bytes, (ulong)sectorSize) >= backupHeaderLba)
            throw new InvalidDataException("GPT 条目区域超出安全范围");
    }

    private static void ValidateGptHeaderAndEntries(byte[] region, int entriesOffset, int sectorSize,
        uint expectedCount, uint expectedSize, int? headerOffsetOverride = null)
    {
        int headerOffset = headerOffsetOverride ?? sectorSize;
        if (headerOffset < 0 || headerOffset + sectorSize > region.Length ||
            Encoding.ASCII.GetString(region, headerOffset, 8) != "EFI PART")
            throw new InvalidDataException("GPT Header 签名无效");

        var header = region.AsSpan(headerOffset, sectorSize);
        uint headerSize = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(12, 4));
        uint storedHeaderCrc = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(16, 4));
        uint entryCount = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(80, 4));
        uint entrySize = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(84, 4));
        uint storedEntriesCrc = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(88, 4));
        if (headerSize < 92 || headerSize > sectorSize || entryCount != expectedCount || entrySize != expectedSize)
            throw new InvalidDataException("GPT Header 字段无效");

        var headerForCrc = header.Slice(0, checked((int)headerSize)).ToArray();
        Array.Clear(headerForCrc, 16, 4);
        if (ComputeCrc32(headerForCrc) != storedHeaderCrc)
            throw new InvalidDataException("GPT Header CRC 校验失败");

        int entryBytes = checked((int)((ulong)entryCount * entrySize));
        if (entriesOffset < 0 || entriesOffset + entryBytes > region.Length ||
            ComputeCrc32(region.AsSpan(entriesOffset, entryBytes)) != storedEntriesCrc)
            throw new InvalidDataException("GPT 分区条目 CRC 校验失败");
    }

    private static List<AdbGptPartition> ParseGptPartitions(ReadOnlySpan<byte> entries,
        uint entryCount, uint entrySize, int lun, int sectorSize)
    {
        var result = new List<AdbGptPartition>();
        for (int i = 0; i < entryCount; i++)
        {
            var entry = entries.Slice(checked(i * (int)entrySize), checked((int)entrySize));
            bool empty = true;
            for (int j = 0; j < 16; j++) if (entry[j] != 0) { empty = false; break; }
            if (empty) continue;

            ulong firstLba = BinaryPrimitives.ReadUInt64LittleEndian(entry.Slice(32, 8));
            ulong lastLba = BinaryPrimitives.ReadUInt64LittleEndian(entry.Slice(40, 8));
            int nameLength = Math.Min(72, entry.Length - 56);
            var name = Encoding.Unicode.GetString(entry.Slice(56, nameLength)).TrimEnd('\0').Trim();
            if (string.IsNullOrWhiteSpace(name) || lastLba < firstLba) continue;
            result.Add(new AdbGptPartition(name, lun, sectorSize, firstLba, lastLba));
        }
        return result;
    }

    private static uint ComputeCrc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFFu;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }
        return ~crc;
    }

    private static ulong DivideRoundUp(ulong value, ulong divisor) =>
        value / divisor + (value % divisor == 0 ? 0UL : 1UL);

    /// <summary>通过 adb exec-out su dd 流式读取块设备扇区范围。</summary>
    public async Task<byte[]> ReadAdbBlockRangeAsync(string serial, string blockName, int sectorSize,
        ulong startSector, ulong sectorCount, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (sectorCount == 0 || sectorCount > int.MaxValue) throw new ArgumentOutOfRangeException(nameof(sectorCount));

        var adb = RequireTool("adb");
        var tmp = Path.Combine(Path.GetTempPath(), $"violet_gpt_{Guid.NewGuid():N}.bin");
        try
        {
            var psi = new ProcessStartInfo(adb)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("-s"); psi.ArgumentList.Add(serial);
            psi.ArgumentList.Add("exec-out");
            if (!await HasNativeRootAsync(serial, ct))
            {
                psi.ArgumentList.Add("su"); psi.ArgumentList.Add("-c");
            }
            psi.ArgumentList.Add($"toybox dd if=/dev/block/{blockName} bs={sectorSize} skip={startSector} count={sectorCount} 2>/dev/null");
            using var proc = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 adb");
            try
            {
                var err = proc.StandardError.ReadToEndAsync(ct);
                await using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, true))
                    await proc.StandardOutput.BaseStream.CopyToAsync(fs, ct);
                await proc.WaitForExitAsync(ct);
                if (proc.ExitCode != 0)
                    throw new IOException($"ADB 读取块设备失败：{(await err).Trim()}");
                var bytes = await File.ReadAllBytesAsync(tmp, ct);
                ulong expected = checked((ulong)sectorSize * sectorCount);
                if ((ulong)bytes.LongLength != expected)
                    throw new EndOfStreamException($"块设备读取长度异常：期望 {expected}，实际 {bytes.LongLength}");
                return bytes;
            }
            catch (OperationCanceledException)
            {
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
                throw;
            }
        }
        finally { try { File.Delete(tmp); } catch { } }
    }

    // ── GPT 备份与 rawprogram XML 生成 ────────────────────────────────────

    public async Task<List<string>> BackupGptAsync(string saveDirectory, bool generateXml,
        Action<int, int>? onProgress = null, CancellationToken ct = default)
    {
        var device = await ResolveRootAdbDeviceAsync(ct: ct);
        if (!device.Success) throw new InvalidOperationException(device.Error);

        var saveDir = Path.Combine(saveDirectory, $"GPT_Backup_{DateTime.Now:yyyyMMdd_HHmmss}");
        Directory.CreateDirectory(saveDir);
        var disks = await ReadDeviceGptDisksAsync(device.Serial, async disk =>
        {
            await File.WriteAllBytesAsync(Path.Combine(saveDir, $"gpt_main{disk.Lun}.bin"), disk.MainBytes, ct);
            await File.WriteAllBytesAsync(Path.Combine(saveDir, $"gpt_backup{disk.Lun}.bin"), disk.BackupBytes, ct);
            _log($"LUN{disk.Lun} GPT ... OK");
        }, onProgress, ct);

        if (disks.Count == 0) throw new InvalidOperationException("未检测到有效 GPT，请确认设备存储类型和 ROOT 权限");

        var files = new List<string> { saveDir };
        if (generateXml) files.AddRange(GenerateRawProgramXmlFiles(saveDir, disks, new Dictionary<string, string>()));
        _log($"GPT 备份完成，共 {disks.Count} 个物理 LUN → {saveDir}");
        return files;
    }

    public List<string> GenerateRawProgramXmlFiles(string saveDirectory,
        IReadOnlyCollection<AdbGptDisk> disks, IReadOnlyDictionary<string, string> imageFiles)
    {
        var byLun = new Dictionary<int, List<RawProgramEntry>>();
        var byName = disks.SelectMany(d => d.Partitions)
            .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        foreach (var (name, path) in imageFiles)
        {
            if (!File.Exists(path)) continue;
            if (!byName.TryGetValue(name, out var matches) || matches.Count != 1)
            {
                _log($"生成 XML 时跳过 {name}：未在物理 GPT 中唯一匹配");
                continue;
            }
            var part = matches[0];
            ulong expected = checked(part.SectorCount * (ulong)part.SectorSize);
            ulong actual = (ulong)new FileInfo(path).Length;
            if (actual != expected)
            {
                _log($"生成 XML 时跳过 {name}：镜像大小与 GPT 记录不一致");
                continue;
            }
            AddEntry(byLun, new RawProgramEntry(Path.GetFileName(path), part.Name, part.Lun,
                part.SectorSize, part.FirstLba, part.SectorCount));
        }

        foreach (var disk in disks)
        {
            var dir = saveDirectory;
            if (File.Exists(Path.Combine(dir, $"gpt_main{disk.Lun}.bin")))
                AddEntry(byLun, new RawProgramEntry($"gpt_main{disk.Lun}.bin", "PrimaryGPT", disk.Lun,
                    disk.SectorSize, 0, disk.MainSectorCount));
            if (File.Exists(Path.Combine(dir, $"gpt_backup{disk.Lun}.bin")))
                AddEntry(byLun, new RawProgramEntry($"gpt_backup{disk.Lun}.bin", "BackupGPT", disk.Lun,
                    disk.SectorSize, disk.BackupStartLba, disk.BackupSectorCount));
        }

        var generated = new List<string>();
        foreach (var (lun, entries) in byLun.OrderBy(x => x.Key))
        {
            if (entries.Count == 0) continue;
            var data = new XElement("data", entries.OrderBy(e => e.StartSector).Select(e => new XElement("program",
                new XAttribute("SECTOR_SIZE_IN_BYTES", e.SectorSize),
                new XAttribute("file_sector_offset", "0"),
                new XAttribute("filename", e.FileName),
                new XAttribute("label", e.Label),
                new XAttribute("num_partition_sectors", e.SectorCount.ToString(CultureInfo.InvariantCulture)),
                new XAttribute("physical_partition_number", e.Lun),
                new XAttribute("size_in_KB", ((decimal)e.SectorCount * e.SectorSize / 1024m).ToString("0.###", CultureInfo.InvariantCulture)),
                new XAttribute("sparse", "false"),
                new XAttribute("start_byte_hex", $"0x{e.StartSector * (ulong)e.SectorSize:X}"),
                new XAttribute("start_sector", e.StartSector.ToString(CultureInfo.InvariantCulture)))));
            var name = $"rawprogram{lun}.xml";
            new XDocument(new XDeclaration("1.0", "utf-8", null), data).Save(Path.Combine(saveDirectory, name));
            generated.Add(name);
        }
        return generated;
    }

    private static void AddEntry(IDictionary<int, List<RawProgramEntry>> map, RawProgramEntry entry)
    {
        if (!map.TryGetValue(entry.Lun, out var list)) map[entry.Lun] = list = new List<RawProgramEntry>();
        list.Add(entry);
    }

    // ── 分区读 / 写 / 擦 ──────────────────────────────────────────────────

    public async Task ReadPartitionAsync(string partitionName, string saveDirectory,
        string extension = ".img", CancellationToken ct = default)
    {
        var device = await ResolveRootAdbDeviceAsync(ct: ct);
        if (!device.Success) throw new InvalidOperationException(device.Error);
        Directory.CreateDirectory(saveDirectory);
        var outPath = Path.Combine(saveDirectory, $"{partitionName}{extension}");
        var adb = RequireTool("adb");
        var psi = new ProcessStartInfo(adb)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
        };
        psi.ArgumentList.Add("-s"); psi.ArgumentList.Add(device.Serial);
        psi.ArgumentList.Add("exec-out");
        if (!await HasNativeRootAsync(device.Serial, ct))
        {
            psi.ArgumentList.Add("su"); psi.ArgumentList.Add("-c");
        }
        psi.ArgumentList.Add($"toybox dd if=/dev/block/by-name/{partitionName} bs=1048576 2>/dev/null");
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 adb");
        var errTask = proc.StandardError.ReadToEndAsync(ct);
        await using (var fs = new FileStream(outPath, FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 1024, true))
            await proc.StandardOutput.BaseStream.CopyToAsync(fs, ct);
        await proc.WaitForExitAsync(ct);
        if (proc.ExitCode != 0) throw new IOException($"回读 {partitionName} 失败：{(await errTask).Trim()}");
        _log($"回读 {partitionName} → {outPath}（{FormatByteSize(new FileInfo(outPath).Length)}）");
    }

    public async Task WritePartitionAsync(string partitionName, string imagePath,
        bool useFastboot, string serial = "", CancellationToken ct = default)
    {
        if (!File.Exists(imagePath)) throw new FileNotFoundException("镜像文件不存在", imagePath);
        if (useFastboot)
        {
            var prefix = string.IsNullOrWhiteSpace(serial) ? "" : $"-s {serial} ";
            var (code, output) = await RunShellWithResultAsync("fastboot", $"{prefix}flash {partitionName} \"{imagePath}\"", ct);
            if (code != 0 || LooksLikeFailure(output))
                throw new InvalidOperationException($"fastboot flash {partitionName} 失败（exit={code}）：{output.Trim()}");
            _log($"fastboot flash {partitionName}：{output.Trim()}");
            return;
        }

        var device = await ResolveRootAdbDeviceAsync(ct: ct);
        if (!device.Success) throw new InvalidOperationException(device.Error);
        var tmpRemote = $"/data/local/tmp/violet_{partitionName}.img";
        var (pushCode, pushOut) = await RunShellWithResultAsync("adb", $"-s {device.Serial} push \"{imagePath}\" {tmpRemote}", ct);
        if (pushCode != 0 || LooksLikeFailure(pushOut))
            throw new InvalidOperationException($"推送镜像到设备失败：{pushOut.Trim()}");
        try
        {
            var (ddCode, dd) = await RunShellWithResultAsync("adb",
                $"-s {device.Serial} {await RootShellArgsAsync(device.Serial, $"toybox dd if={tmpRemote} of=/dev/block/by-name/{partitionName} bs=1048576 && sync", ct)}", ct);
            if (ddCode != 0 || LooksLikeFailure(dd))
                throw new InvalidOperationException($"ADB 写入 {partitionName} 失败（exit={ddCode}）：{dd.Trim()}");
            _log($"ADB 写入 {partitionName}：{dd.Trim()}");
        }
        finally
        {
            await RunShellAsync("adb",
                $"-s {device.Serial} {await RootShellArgsAsync(device.Serial, $"rm -f {tmpRemote}", ct)}", ct);
        }
    }

    public async Task ErasePartitionAsync(IReadOnlyList<string> names, bool useFastboot,
        string serial = "", CancellationToken ct = default)
    {
        if (useFastboot)
        {
            var prefix = string.IsNullOrWhiteSpace(serial) ? "" : $"-s {serial} ";
            foreach (var name in names)
            {
                ct.ThrowIfCancellationRequested();
                var (code, output) = await RunShellWithResultAsync("fastboot", $"{prefix}erase {name}", ct);
                if (code != 0 || LooksLikeFailure(output))
                    throw new InvalidOperationException($"fastboot erase {name} 失败（exit={code}）：{output.Trim()}");
                _log($"fastboot erase {name}：{output.Trim()}");
            }
            return;
        }

        var device = await ResolveRootAdbDeviceAsync(ct: ct);
        if (!device.Success) throw new InvalidOperationException(device.Error);
        foreach (var name in names)
        {
            ct.ThrowIfCancellationRequested();
            var (code, output) = await RunShellWithResultAsync("adb",
                $"-s {device.Serial} {await RootShellArgsAsync(device.Serial, $"toybox dd if=/dev/zero of=/dev/block/by-name/{name} bs=1048576", ct)}", ct);
            if (code != 0 || LooksLikeFailure(output))
                throw new InvalidOperationException($"ADB 擦除 {name} 失败（exit={code}）：{output.Trim()}");
            _log($"ADB 擦除 {name}：{output.Trim()}");
        }
    }

    public static void OpenDirectory(string path)
    {
        try
        {
            if (!Directory.Exists(path)) return;
            Process.Start(new ProcessStartInfo("/usr/bin/open", $"\"{path}\"") { UseShellExecute = false });
        }
        catch { /* ignore */ }
    }

    /// <summary>合成 GPT 镜像自测：校验 Header/Entries CRC 与分区解析逻辑。</summary>
    public static string SelfTest()
    {
        const int sector = 512;
        const uint entryCount = 128, entrySize = 128;
        ulong entryLba = 2;
        var entryOffset = (int)(entryLba * sector);
        var region = new byte[entryOffset + (int)(entryCount * entrySize)];
        var header = region.AsSpan(sector, sector);
        Encoding.ASCII.GetBytes("EFI PART").CopyTo(header);
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(12, 4), 92);
        BinaryPrimitives.WriteUInt64LittleEndian(header.Slice(24, 8), 1);          // MyLBA
        BinaryPrimitives.WriteUInt64LittleEndian(header.Slice(32, 8), 1000);       // AlternateLBA
        BinaryPrimitives.WriteUInt64LittleEndian(header.Slice(40, 8), 34);         // FirstUsableLBA
        BinaryPrimitives.WriteUInt64LittleEndian(header.Slice(48, 8), 966);        // LastUsableLBA
        BinaryPrimitives.WriteUInt64LittleEndian(header.Slice(72, 8), entryLba);
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(80, 4), entryCount);
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(84, 4), entrySize);
        // 构造一个 boot_a 分区条目
        var entry = region.AsSpan(entryOffset, (int)entrySize);
        entry[0] = 0x1; // 非空 TypeGuid
        BinaryPrimitives.WriteUInt64LittleEndian(entry.Slice(32, 8), 100);
        BinaryPrimitives.WriteUInt64LittleEndian(entry.Slice(40, 8), 299);
        Encoding.Unicode.GetBytes("boot_a").CopyTo(entry.Slice(56, 72));

        uint entriesCrc = ComputeCrc32(region.AsSpan(entryOffset, (int)(entryCount * entrySize)));
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(88, 4), entriesCrc);
        var headerCrc = ComputeCrc32(header.Slice(0, 92));
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(16, 4), headerCrc);

        ValidateGptHeaderAndEntries(region, entryOffset, sector, entryCount, entrySize);
        var parts = ParseGptPartitions(region.AsSpan(entryOffset, (int)(entryCount * entrySize)), entryCount, entrySize, 0, sector);
        if (parts.Count != 1 || parts[0].Name != "boot_a" || parts[0].SectorCount != 200)
            throw new InvalidOperationException("GPT 分区解析自测失败");
        var detailRows = ParseAdbPartitionInfo("boot_a 100663296 /dev/block/sde11\nabl_a 8388608 /dev/block/sde8\n");
        if (detailRows.Count != 2 || detailRows.First(p => p.Name == "boot_a").Size != "96.00 MB")
            throw new InvalidOperationException("ADB 分区容量解析自测失败");
        if (!LooksLikeFailure("FAILED (remote: 'not allowed')") ||
            !LooksLikeFailure("error: no devices/emulators found") ||
            LooksLikeFailure("Sending 'boot_a' (65536 KB); OKAY [ 0.123s]"))
            throw new InvalidOperationException("刷写输出成败判定自测失败");
        return $"GPT CRC/解析自测通过：{parts[0].Name} LBA {parts[0].FirstLba}-{parts[0].LastLba} ({parts[0].SectorCount} 扇区)；ADB 分区容量 {detailRows.First(p => p.Name == "boot_a").Size}";
    }
}

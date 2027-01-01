using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using VioletToolBox.Mac.Tools;

namespace VioletToolBox.Mac.Core;

/// <summary>
/// EDL 9008 后端服务：采用 Python bkerler/edl（libusb）替代上游 Windows 的
/// QSaharaServer.exe / fh_loader.exe，保留上游 EDL 页面全部主要操作的命令映射：
/// 分区表读取、分区读写擦、GPT 备份、全量备份/写入、QFIL XML 刷写、强开 OEM、
/// 读取 secureboot 熔丝与存储信息。
/// </summary>
public sealed class EdlBackendService
{
    public sealed record EdlOptions(string MemoryType = "emmc", int? Lun = null, string? LoaderPath = null, bool SkipResponse = false)
    {
        public bool IsUfs => MemoryType.Equals("ufs", StringComparison.OrdinalIgnoreCase);
    }

    public sealed record EdlPartition(string Name, long OffsetBytes, long LengthBytes, ulong Flags, int Lun, int SectorSize)
    {
        public string SizeText => FileTransferService.FormatSize(LengthBytes);
        public string OffsetText => $"0x{OffsetBytes:X}";
        /// <summary>与 bkerler/edl gpt.py 一致：AB_FLAG_OFFSET=6 字节，AB_PARTITION_ATTR_SLOT_ACTIVE=1&lt;&lt;2（bit 50）。</summary>
        public string ActiveText => ((Flags >> (6 * 8)) & (0x1 << 2)) != 0 ? "A" : "-";
    }

    private static readonly Regex PartitionRegex = new(
        @"^(?<name>[^\s:]+):\s+Offset\s+0x(?<off>[0-9a-fA-F]+),\s+Length\s+0x(?<len>[0-9a-fA-F]+),\s+Flags\s+0x(?<flags>[0-9a-fA-F]+)",
        RegexOptions.Compiled);
    private static readonly Regex LunRegex = new(@"LUN\s*(?<lun>\d+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex SectorSizeRegex = new(@"Sector\s*size\s*[:=]\s*(?<size>\d+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly HashSet<string> ProtectedPartitions = new(StringComparer.OrdinalIgnoreCase)
    {
        "userdata", "metadata", "frp", "persist", "modemst1", "modemst2", "fsg", "fsc", "ddr", "xbl", "xbl_config", "sbl1", "aboot", "tz", "hyp", "devcfg"
    };

    private readonly Action<string> _log;
    public EdlBackendService(Action<string> log) => _log = log;

    public static string? ResolveExecutable() => ToolResolver.FindInPath("edl");

    public static bool IsProtectedPartition(string name)
    {
        var baseName = name;
        if (baseName.EndsWith("_a", StringComparison.OrdinalIgnoreCase) || baseName.EndsWith("_b", StringComparison.OrdinalIgnoreCase))
            baseName = baseName[..^2];
        return ProtectedPartitions.Contains(baseName);
    }

    /// <summary>构造 edl 命令行参数（纯函数，供自测与日志展示）。</summary>
    public static string BuildArguments(string command, EdlOptions options)
    {
        var sb = new StringBuilder();
        sb.Append(command.Trim());
        if (options.IsUfs) sb.Append(" --memory=ufs");
        if (options.Lun is int lun) sb.Append($" --lun={lun}");
        if (!string.IsNullOrWhiteSpace(options.LoaderPath)) sb.Append($" --loader=\"{options.LoaderPath.Trim()}\"");
        if (options.SkipResponse) sb.Append(" --skipresponse");
        return sb.ToString();
    }

    /// <summary>解析 edl printgpt 输出；同时兼容 LUN 段落与 Sector size 行。</summary>
    public static List<EdlPartition> ParsePrintGptOutput(string output)
    {
        var result = new List<EdlPartition>();
        int currentLun = 0;
        int sectorSize = 512;
        foreach (var raw in (output ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.Trim();
            var lm = LunRegex.Match(line);
            if (lm.Success && line.Length < 60) { currentLun = int.Parse(lm.Groups["lun"].Value, CultureInfo.InvariantCulture); continue; }
            var sm = SectorSizeRegex.Match(line);
            if (sm.Success) { sectorSize = int.Parse(sm.Groups["size"].Value, CultureInfo.InvariantCulture); continue; }
            var m = PartitionRegex.Match(line);
            if (!m.Success) continue;
            var off = long.Parse(m.Groups["off"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            var len = long.Parse(m.Groups["len"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            var flags = ulong.Parse(m.Groups["flags"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            result.Add(new EdlPartition(m.Groups["name"].Value, off, len, flags, currentLun, sectorSize));
        }
        return result;
    }

    public async Task<(int ExitCode, string Output)> RunAsync(string args, CancellationToken ct = default)
    {
        var edl = ResolveExecutable()
                  ?? throw new FileNotFoundException("未找到 bkerler/edl（edl），请安装：python3 -m venv ~/.edl-venv && ~/.edl-venv/bin/pip install git+https://github.com/bkerler/edl.git");
        var psi = new ProcessStartInfo(edl, args)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 edl");
        var sb = new StringBuilder();
        var sync = new object();
        void OnData(object? sender, DataReceivedEventArgs e)
        {
            if (e.Data is null) return;
            lock (sync) sb.AppendLine(e.Data);
            _log(e.Data);
        }
        proc.OutputDataReceived += OnData;
        proc.ErrorDataReceived += OnData;
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
        try { await proc.WaitForExitAsync(ct); }
        catch (OperationCanceledException)
        {
            // edl 在无 9008 设备时会持续等待，取消时必须终止子进程树，避免残留 libusb 进程
            try { proc.Kill(entireProcessTree: true); } catch { /* 已退出 */ }
            throw;
        }
        lock (sync) return (proc.ExitCode, sb.ToString().Trim());
    }

    private Task<(int ExitCode, string Output)> RunCommandAsync(string command, EdlOptions o, CancellationToken ct)
        => RunAsync(BuildArguments(command, o), ct);

    public async Task<List<EdlPartition>> PrintGptAsync(EdlOptions o, CancellationToken ct = default)
    {
        var r = await RunCommandAsync("printgpt", o, ct);
        return ParsePrintGptOutput(r.Output);
    }

    public Task<(int ExitCode, string Output)> ReadPartitionAsync(string partition, string localFile,
        EdlOptions o, CancellationToken ct = default)
        => RunCommandAsync($"r {partition} \"{localFile}\"", o, ct);

    public Task<(int ExitCode, string Output)> WritePartitionAsync(string partition, string localImage,
        EdlOptions o, CancellationToken ct = default)
    {
        if (!File.Exists(localImage)) throw new FileNotFoundException("镜像不存在", localImage);
        return RunCommandAsync($"w {partition} \"{localImage}\"", o, ct);
    }

    public Task<(int ExitCode, string Output)> ErasePartitionAsync(string partition,
        EdlOptions o, CancellationToken ct = default)
    {
        if (IsProtectedPartition(partition))
            throw new InvalidOperationException($"分区 {partition} 属于受保护分区，已拒绝擦除。如确需操作请确认设备与风险后使用 edl 命令行。");
        return RunCommandAsync($"e {partition}", o, ct);
    }

    public Task<(int ExitCode, string Output)> BackupGptAsync(string directory,
        EdlOptions o, CancellationToken ct = default)
    {
        Directory.CreateDirectory(directory);
        return RunCommandAsync($"gpt \"{directory}\" --genxml", o, ct);
    }

    public Task<(int ExitCode, string Output)> DumpAllAsync(string directory, string skip,
        EdlOptions o, CancellationToken ct = default)
    {
        Directory.CreateDirectory(directory);
        var skipArg = string.IsNullOrWhiteSpace(skip) ? "" : $" --skip={skip.Trim()}";
        return RunCommandAsync($"rl \"{directory}\"{skipArg} --genxml", o, ct);
    }

    public Task<(int ExitCode, string Output)> FlashAllAsync(string directory,
        EdlOptions o, CancellationToken ct = default)
        => RunCommandAsync($"wl \"{directory}\"", o, ct);

    public Task<(int ExitCode, string Output)> QfilFlashAsync(string rawprogramXml, string patchXml,
        string imageDirectory, EdlOptions o, CancellationToken ct = default)
        => RunCommandAsync($"qfil \"{rawprogramXml}\" \"{patchXml}\" \"{imageDirectory}\"", o, ct);

    public Task<(int ExitCode, string Output)> ReadSectorsAsync(long start, long count, string localFile,
        EdlOptions o, CancellationToken ct = default)
        => RunCommandAsync($"rs {start} {count} \"{localFile}\"", o, ct);

    public Task<(int ExitCode, string Output)> WriteRawImageAsync(string localImage,
        EdlOptions o, CancellationToken ct = default)
        => RunCommandAsync($"wf \"{localImage}\"", o, ct);

    public Task<(int ExitCode, string Output)> OemUnlockAsync(EdlOptions o, CancellationToken ct = default)
        => RunCommandAsync("modules oemunlock enable", o, ct);

    public Task<(int ExitCode, string Output)> SecureBootAsync(EdlOptions o, CancellationToken ct = default)
        => RunCommandAsync("secureboot", o, ct);

    public Task<(int ExitCode, string Output)> GetStorageInfoAsync(EdlOptions o, CancellationToken ct = default)
        => RunCommandAsync("getstorageinfo", o, ct);

    // ── 对齐上游 MainWindow.EdlFlash.cs 的扩展操作 ─────────────────────────

    /// <summary>按起始扇区写入镜像（edl ws），用于动态 Super 免合并直写与 GPT 回写。</summary>
    public Task<(int ExitCode, string Output)> WriteSectorsAsync(long startSector, string localFile,
        EdlOptions o, CancellationToken ct = default)
    {
        if (!File.Exists(localFile)) throw new FileNotFoundException("扇区镜像不存在", localFile);
        return RunCommandAsync($"ws {startSector} \"{localFile}\"", o, ct);
    }

    /// <summary>按起始扇区与数量擦除（edl es），用于格式化 LUN 分区头部。</summary>
    public Task<(int ExitCode, string Output)> EraseSectorsAsync(long startSector, long count,
        EdlOptions o, CancellationToken ct = default)
        => RunCommandAsync($"es {startSector} {count}", o, ct);

    /// <summary>读取加密 footer（edl footer），对应上游「备份基带指纹」。</summary>
    public Task<(int ExitCode, string Output)> BackupCryptoFooterAsync(string localFile,
        EdlOptions o, CancellationToken ct = default)
        => RunCommandAsync($"footer \"{localFile}\"", o, ct);

    public Task<(int ExitCode, string Output)> GetActiveSlotAsync(EdlOptions o, CancellationToken ct = default)
        => RunCommandAsync("getactiveslot", o, ct);

    public Task<(int ExitCode, string Output)> SetActiveSlotAsync(string slot, EdlOptions o, CancellationToken ct = default)
    {
        if (slot != "a" && slot != "b" && slot != "_a" && slot != "_b")
            throw new ArgumentException("槽位只支持 a / b", nameof(slot));
        return RunCommandAsync($"setactiveslot {slot}", o, ct);
    }

    public Task<(int ExitCode, string Output)> SetBootableStorageDriveAsync(int lun,
        EdlOptions o, CancellationToken ct = default)
        => RunCommandAsync($"setbootablestoragedrive {lun}", o, ct);

    public Task<(int ExitCode, string Output)> ResetAsync(string mode,
        EdlOptions o, CancellationToken ct = default)
        => RunCommandAsync($"reset --resetmode={mode}", o, ct);

    public Task<(int ExitCode, string Output)> RawXmlAsync(string xml,
        EdlOptions o, CancellationToken ct = default)
        => RunCommandAsync($"rawxml \"{xml.Replace("\"", "\\\"")}\"", o, ct);

    public Task<(int ExitCode, string Output)> ApplyXmlAsync(string xmlFile,
        EdlOptions o, CancellationToken ct = default)
    {
        if (!File.Exists(xmlFile)) throw new FileNotFoundException("XML 不存在", xmlFile);
        return RunCommandAsync($"xml \"{xmlFile}\"", o, ct);
    }

    /// <summary>解析上游 rawprogram/patch XML，返回需写入的分区文件清单与 LUN 集合（只读分析）。</summary>
    public static (int ProgramCount, int PatchCount, List<string> FileNames, List<int> Luns) AnalyzeProgramXmls(
        params string[] xmlPaths)
    {
        int programCount = 0, patchCount = 0;
        var files = new List<string>();
        var luns = new HashSet<int>();
        foreach (var path in xmlPaths.Where(File.Exists))
        {
            var text = File.ReadAllText(path);
            var name = Path.GetFileName(path);
            bool isPatch = name.StartsWith("patch", StringComparison.OrdinalIgnoreCase);
            foreach (System.Text.RegularExpressions.Match m in
                     System.Text.RegularExpressions.Regex.Matches(text, @"<program\b([^>]*?)/?>",
                         System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            {
                if (isPatch) patchCount++; else programCount++;
                var attrs = m.Groups[1].Value;
                var fn = System.Text.RegularExpressions.Regex.Match(attrs, @"filename\s*=\s*""([^""]+)""",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (fn.Success && !string.IsNullOrWhiteSpace(fn.Groups[1].Value))
                    files.Add(fn.Groups[1].Value.Trim());
                var lun = System.Text.RegularExpressions.Regex.Match(attrs, @"lun\s*=\s*""(\d+)""",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (lun.Success && int.TryParse(lun.Groups[1].Value, out var l)) luns.Add(l);
            }
            if (isPatch)
                patchCount += System.Text.RegularExpressions.Regex.Matches(text, @"<patch\b",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase).Count;
        }
        return (programCount, patchCount, files.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            luns.OrderBy(x => x).ToList());
    }

    /// <summary>读取 GPT 分区表并按上游方式选择基带指纹备份分区。</summary>
    public static List<EdlPartition> SelectBasebandFingerprintPartitions(IEnumerable<EdlPartition> partitions)
    {
        string[] names = { "persist", "modemst1", "modemst2", "fsg", "fsc", "modem", "bluetooth", "dsp", "mcfg" };
        return partitions.Where(p =>
        {
            var baseName = p.Name;
            if (baseName.EndsWith("_a", StringComparison.OrdinalIgnoreCase) || baseName.EndsWith("_b", StringComparison.OrdinalIgnoreCase))
                baseName = baseName[..^2];
            return names.Contains(baseName, StringComparer.OrdinalIgnoreCase);
        }).GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
    }

    public static string SelfTest()
    {
        var ufs = BuildArguments("r boot_a boot.img", new EdlOptions("ufs", 4, "/tmp/prog.mbn"));
        if (!ufs.Contains("--memory=ufs") || !ufs.Contains("--lun=4") || !ufs.Contains("--loader=\"/tmp/prog.mbn\""))
            throw new InvalidOperationException("EDL 参数构造自测失败");
        var sample = "LUN 0\nGPT Table:\n-------------\n" +
                     "boot_a:           Offset 0x0000000000001000, Length 0x0000000000038000, Flags 0x0000000000000000, UUID x, Type y, Active True\n" +
                     "modemst1:         Offset 0x0000000000009000, Length 0x0000000000010000, Flags 0x0000000000000000, UUID x, Type y, Active False\n" +
                     "userdata:         Offset 0x0000000000100000, Length 0x0000000004000000, Flags 0x0000000000000000, UUID x, Type y, Active False\n" +
                     "LUN 4\n" +
                     "system_a:         Offset 0x0000000000002000, Length 0x0000000000200000, Flags 0x0000000000000000, UUID x, Type y, Active True\n";
        var parts = ParsePrintGptOutput(sample);
        if (parts.Count != 4 || parts[0].Name != "boot_a" || parts[0].OffsetBytes != 0x1000 ||
            parts[0].LengthBytes != 0x38000 || parts[0].Lun != 0 || parts[3].Lun != 4)
            throw new InvalidOperationException("EDL GPT 解析自测失败");
        if (!IsProtectedPartition("userdata") || !IsProtectedPartition("modemst1_a") || IsProtectedPartition("boot_a"))
            throw new InvalidOperationException("EDL 受保护分区判定自测失败");
        if (parts[0].ActiveText != "-" ||
            new EdlPartition("boot_b", 0, 0, 1UL << 50, 0, 512).ActiveText != "A")
            throw new InvalidOperationException("EDL A/B 槽位标志解析自测失败");
        var tmp = Path.Combine(Path.GetTempPath(), $"edl_selftest_{Guid.NewGuid():N}.xml");
        try
        {
            File.WriteAllText(tmp, "<rawprogram><program filename=\"boot_a.img\" lun=\"0\" start_sector=\"1\"/>" +
                                   "<program filename=\"system_a.img\" lun=\"4\" start_sector=\"100\"/></rawprogram>");
            var analysis = AnalyzeProgramXmls(tmp);
            if (analysis.ProgramCount != 2 || analysis.FileNames.Count != 2 || analysis.Luns.SequenceEqual(new[] { 0, 4 }) != true)
                throw new InvalidOperationException("EDL rawprogram XML 分析自测失败");
        }
        finally { try { File.Delete(tmp); } catch { /* 忽略 */ } }
        var fingerprint = SelectBasebandFingerprintPartitions(parts);
        if (fingerprint.Count != 1 || fingerprint[0].Name != "modemst1")
            throw new InvalidOperationException("EDL 基带指纹分区筛选自测失败");
        return $"EDL 后端自测通过：参数构造/GPT 解析/受保护分区/rawprogram 分析/指纹分区（后端 {(ResolveExecutable() is null ? "未安装" : "已就绪")}）";
    }
}

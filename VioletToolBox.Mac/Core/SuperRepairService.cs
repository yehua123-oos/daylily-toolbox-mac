using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using SuperFix.Core;
using SuperFix.Services;
using WpfApp1.SuperRepair;
using VioletToolBox.Mac.Tools;

namespace VioletToolBox.Mac.Core;

/// <summary>
/// 上游「Super 真死修复」(MainWindow.SuperRepair.cs + RepairSuperWindow.xaml.cs) 的 macOS 移植。
/// 复用上游 SuperRepairCloudCatalog / CloudSuperPackageService / SuperPackageAnalyzer /
/// EmptySuperImageBuilder / EmptySuperImageVerifier，仅将 fastboot.exe 与 WPF 窗口替换为原生实现。
/// </summary>
public sealed class SuperRepairService
{
    private const string AfterSales = "afterSales";

    private readonly Action<string> _log;
    public SuperRepairService(Action<string> log) => _log = log;

    public SuperRepairCloudCatalog BuildCatalog()
        => new(
            async (brand, ct) => (IReadOnlyList<string>)await new RomZoneService(_log).FetchSeriesAsync(AfterSales, brand, ct),
            async (brand, series, ct) => (IReadOnlyList<string>)await new RomZoneService(_log).FetchDevicesAsync(AfterSales, brand, series, ct),
            ResolveLatestPackageAsync);

    public static async Task<SuperRepairCloudPackage> ResolveLatestPackageAsync(
        string brand, string series, string device, CancellationToken ct)
    {
        var rom = new RomZoneService(_ => { });
        var versions = await rom.FetchVersionsAsync(AfterSales, brand, series, device, ct);
        if (versions.Count == 0)
            throw new InvalidOperationException("云端没有该机型的售后包版本");

        var latest = versions
            .Select((v, i) => new { Version = v, Index = i, HasSemantic = RomZoneService.ExtractSemanticVersion(v) != null })
            .Where(x => x.HasSemantic)
            .OrderBy(x => x.Version, Comparer<string>.Create((a, b) => RomZoneService.CompareVersions(a, b)))
            .ThenBy(x => GetTrackRank(x.Version))
            .ThenBy(x => x.Index)
            .Select(x => x.Version)
            .LastOrDefault() ?? versions[^1];

        var links = await rom.FetchLinksAsync(AfterSales, brand, series, device, latest, ct);
        var preferred = links.Links
            .Where(u => !string.IsNullOrWhiteSpace(u))
            .OrderByDescending(u => u.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
                                    u.EndsWith(".ofp", StringComparison.OrdinalIgnoreCase) ||
                                    u.EndsWith(".ops", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (!preferred.Any())
            throw new InvalidOperationException("云端未返回该售后包的下载链接");
        return new SuperRepairCloudPackage(brand, series, device, latest, preferred, links.RequestHeaders);
    }

    private static int GetTrackRank(string version)
    {
        if (version.Contains("稳定版", StringComparison.OrdinalIgnoreCase) ||
            version.Contains("stable", StringComparison.OrdinalIgnoreCase)) return 2;
        if (version.Contains("企业版", StringComparison.OrdinalIgnoreCase) ||
            version.Contains("company", StringComparison.OrdinalIgnoreCase) ||
            version.Contains("enterprise", StringComparison.OrdinalIgnoreCase)) return 0;
        return 1;
    }

    /// <summary>完整修复流程：云端售后包 → nv_id 校验 → 空 Super 生成校验 → 可选 Fastboot 刷入。</summary>
    public async Task<EmptySuperVerification> RepairAsync(
        string brand, string series, string device, string outputPath,
        bool flashToDevice, CancellationToken ct = default)
    {
        var catalog = BuildCatalog();
        _log($"查询最新售后包：{brand} / {series} / {device}");
        var package = await catalog.ResolveLatestPackageAsync(brand, series, device, ct);
        _log($"选中版本：{package.Version}（{package.DownloadUrls.Count} 个下载节点）");

        var cloudService = new CloudSuperPackageService();
        var content = await cloudService.ExtractAsync(package, _log, ct);
        ValidateVersionInfo(content.VersionInfo);
        _log($"version_info.txt：nv_id={content.VersionInfo.NvId}，download_type={content.VersionInfo.DownloadType}，platform={content.VersionInfo.Platform}");

        var analysis = AnalyzeDefinitionForNv(content.DefinitionPaths, content.VersionInfo.NvId);
        _log($"super_def 匹配：{Path.GetFileName(analysis.Definition.DefinitionPath)}，Super 容量=0x{analysis.SuperBlockDevice.Size:X}，metadata={analysis.EmptyImageSize:N0} B");

        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        var verification = await Task.Run(() => EmptySuperImageBuilder.Generate(analysis, outputPath), ct);
        _log($"空 Super 已生成并回读校验：{verification.ImageSize:N0} B，SHA-256 {verification.Sha256}");
        _log($"已保存：{outputPath}");

        if (flashToDevice)
        {
            var fb = new MacFastbootService(_log);
            var preflight = await fb.PreflightAsync(verification.SuperSize, ct, enforceSuperSize: false);
            if (preflight.SuperSize != 0 && preflight.SuperSize != verification.SuperSize)
                _log($"⚠️ 设备 Super=0x{preflight.SuperSize:X}，云端定义=0x{verification.SuperSize:X}，请确认机型无误");
            await fb.FlashSuperAsync(preflight, outputPath, ct);
            _log("重置 Super 完成，请务必搭配欧加线刷「强力线刷」功能使用！");
        }
        return verification;
    }

    public static void ValidateVersionInfo(CloudSuperVersionInfo info)
    {
        if (string.IsNullOrWhiteSpace(info.NvId))
            throw new InvalidDataException("version_info.txt 缺少 nv_id");
        var match = Regex.Match(info.DownloadType ?? "", @"^nv[_-]?(?<id>[0-9a-f]{8})$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (match.Success && !match.Groups["id"].Value.Equals(info.NvId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"version_info.txt 的 download_type={info.DownloadType} 与 nv_id={info.NvId} 不一致");
    }

    public static SuperPackageAnalysis AnalyzeDefinitionForNv(IReadOnlyList<string> definitionPaths, string nvId)
    {
        var matches = new List<string>();
        var discovered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in definitionPaths)
        {
            var def = SuperDefinitionParser.ParseFile(path);
            if (!string.IsNullOrWhiteSpace(def.NvId)) discovered.Add(def.NvId);
            if (def.NvId.Equals(nvId, StringComparison.OrdinalIgnoreCase)) matches.Add(path);
        }
        if (matches.Count == 0)
            throw new InvalidDataException($"version_info.txt 指定 nv_id={nvId}，但 META 中没有对应 super_def（可用：{(discovered.Count == 0 ? "未声明" : string.Join(", ", discovered))}）");
        if (matches.Count > 1)
            throw new InvalidDataException($"META 中存在多份 nv_id={nvId} 的 super_def，已阻止模糊选择");
        var analysis = SuperPackageAnalyzer.Analyze(matches[0]);
        if (!analysis.Definition.NvId.Equals(nvId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("super_def 内部 nv_id 与 version_info.txt 不一致");
        return analysis;
    }

    public static string SelfTest()
    {
        var info = new CloudSuperVersionInfo("1a2b3c4d", "nv_1a2b3c4d", "PJD110", "PJD110", "OnePlus 13", "15.0.0.700", "taro");
        ValidateVersionInfo(info);
        bool threw = false;
        try { ValidateVersionInfo(info with { DownloadType = "nv_deadbeef" }); }
        catch (InvalidDataException) { threw = true; }
        if (!threw) throw new InvalidOperationException("nv_id 与 download_type 不一致未被拦截");
        if (GetTrackRank("ColorOS 15.0 稳定版") != 2 ||
            GetTrackRank("ColorOS 15.0 企业版") != 0)
            throw new InvalidOperationException("版本轨道排序自测失败");
        return "Super 真死修复自测通过：version_info nv_id 校验 / 下载类型一致性 / 版本轨道排序";
    }
}

/// <summary>macOS 原生 fastboot 实现，替代上游 SuperRepair/Services/FastbootService.cs 中的 fastboot.exe 调用。</summary>
public sealed class MacFastbootService
{
    private readonly Action<string> _log;
    public MacFastbootService(Action<string> log) => _log = log;

    public static string ResolveExecutable()
        => ToolResolver.FindInPath("fastboot")
           ?? throw new FileNotFoundException("未找到 fastboot，请安装 android-platform-tools（brew install android-platform-tools）");

    private static async Task<(int ExitCode, string Output)> RunAsync(string exe, string[] args,
        CancellationToken ct, int timeoutSeconds = 120)
    {
        await DeviceInfoService.FastbootGate.WaitAsync(ct);
        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var proc = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 fastboot");
            var sb = new StringBuilder();
            var gate = new object();
            proc.OutputDataReceived += (_, e) => { if (e.Data != null) lock (gate) sb.AppendLine(e.Data); };
            proc.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (gate) sb.AppendLine(e.Data); };
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            using var timer = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timer.Token);
            try { await proc.WaitForExitAsync(linked.Token); }
            catch (OperationCanceledException)
            {
                try { proc.Kill(entireProcessTree: true); } catch { /* 已退出 */ }
                if (ct.IsCancellationRequested) throw;
                throw new TimeoutException($"fastboot {string.Join(" ", args)} 超时");
            }
            lock (gate) return (proc.ExitCode, sb.ToString().Trim());
        }
        finally { DeviceInfoService.FastbootGate.Release(); }
    }

    /// <summary>解析 fastboot getvar all 输出；兼容 (bootloader) 前缀与含冒号的 partition-size:xxx 键。</summary>
    public static string? ParseGetvar(string output, string key)
    {
        var prefix = key + ":";
        foreach (var line in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var body = Regex.Replace(line.Trim(), @"^\((?:bootloader|getvar)\)\s*", "", RegexOptions.IgnoreCase);
            if (body.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return body[prefix.Length..].Trim();
        }
        return null;
    }

    public static string SelfTest()
    {
        const string sample =
            "(bootloader) product: PJD110\n" +
            "(bootloader) current-slot: _a\n" +
            "(bootloader) unlocked: yes\n" +
            "(bootloader) partition-size:super: 0x600000000\n" +
            "(bootloader) is-userspace: no\n" +
            "Finished\n";
        if (ParseGetvar(sample, "product") != "PJD110" ||
            ParseGetvar(sample, "current-slot") != "_a" ||
            ParseGetvar(sample, "unlocked") != "yes" ||
            ParseGetvar(sample, "partition-size:super") != "0x600000000" ||
            ParseGetvar(sample, "is-userspace") != "no" ||
            ParseGetvar(sample, "missing") is not null)
            throw new InvalidOperationException("getvar all 前缀与含冒号键解析自测失败");
        return "Super 修复 fastboot 变量解析自测通过：(bootloader) 前缀 / partition-size:super / 缺失键";
    }

    public async Task<FastbootPreflight> PreflightAsync(ulong expectedSuperSize, CancellationToken ct, bool enforceSuperSize = true)
    {
        var exe = ResolveExecutable();
        var devices = await RunAsync(exe, new[] { "devices", "-l" }, ct, 20);
        var lines = devices.Output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => Regex.Match(l.Trim(), @"^(\S+)\s+fastboot\b", RegexOptions.IgnoreCase))
            .Where(m => m.Success).ToList();
        if (lines.Count != 1)
            throw new InvalidOperationException($"需要恰好 1 台 bootloader fastboot 设备，当前检测到 {lines.Count} 台");
        var serial = lines[0].Groups[1].Value;

        var all = await RunAsync(exe, new[] { "-s", serial, "getvar", "all" }, ct, 30);
        string product = ParseGetvar(all.Output, "product") ?? "";
        string slot = ParseGetvar(all.Output, "current-slot") ?? "";
        string unlocked = ParseGetvar(all.Output, "unlocked") ?? "";
        string userspace = ParseGetvar(all.Output, "is-userspace") ?? "";
        if (!string.IsNullOrWhiteSpace(userspace) && !userspace.Equals("no", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"当前是 fastbootd（is-userspace={userspace}），请重启到 bootloader fastboot");
        ulong superSize = 0;
        var sizeText = ParseGetvar(all.Output, "partition-size:super");
        if (sizeText != null && sizeText.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
            ulong.TryParse(sizeText[2..], System.Globalization.NumberStyles.HexNumber, null, out var parsed))
            superSize = parsed;
        _log($"Fastboot 设备：{serial}  product={product}  slot={slot}  unlocked={unlocked}  super={(superSize == 0 ? "未提供" : $"0x{superSize:X}")}");
        if (enforceSuperSize)
        {
            if (superSize == 0)
                throw new InvalidOperationException("fastboot getvar all 未返回 partition-size:super，无法校验 Super 容量，已中止");
            if (superSize != expectedSuperSize)
                throw new InvalidOperationException($"设备 Super 容量与镜像不一致：0x{superSize:X} != 0x{expectedSuperSize:X}");
        }
        return new FastbootPreflight(exe, serial, product, slot, unlocked, superSize, userspace);
    }

    public async Task<FastbootCommandResult> FlashSuperAsync(FastbootPreflight preflight, string imagePath, CancellationToken ct)
    {
        if (!File.Exists(imagePath)) throw new FileNotFoundException("空 Super 镜像不存在", imagePath);
        var sw = Stopwatch.StartNew();
        var r = await RunAsync(preflight.ExecutablePath,
            new[] { "-s", preflight.Serial, "flash", "super", imagePath }, ct, 600);
        if (r.ExitCode != 0 || !r.Output.Contains("OKAY", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"fastboot flash super 失败：{r.Output}");
        _log($"fastboot flash super 成功（{sw.Elapsed.TotalSeconds:0.00}s）");
        return new FastbootCommandResult(r.ExitCode, r.Output, "", sw.Elapsed);
    }
}

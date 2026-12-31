using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using VioletToolBox.Mac.Tools;

namespace VioletToolBox.Mac.Core;

/// <summary>
/// 一加全自动 ROOT 链：移植自 MainWindow.OnePlusAutoRoot.cs（2,136 行）。
/// 设备识别 → 云端 ROM 匹配与分区提取 → 管理器下载 → 镜像修补 → Fastboot 刷入 → 重启安装管理器。
/// </summary>
public sealed class AutoRootService
{
    private const string BaseUrl = "https://violettool.top/autoroot";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    public sealed record KernelInfo(int Major, int Minor, string Partition, bool OnlyAlphaSupported)
    {
        public string Kmi => $"android{Major}-{Major}.{Minor}"; // 仅占位，实际由 uname -r 解析
    }

    public sealed record ManagerInfo(string DisplayName, string FileName, string DownloadUrl);

    public sealed record RomMatch(string Series, string Device, string Version, string DownloadUrl,
        Dictionary<string, string> Headers, string ResolveRoute);

    public sealed record AutoRootOptions(
        string PatchScheme = "Alpha",
        bool UseFastbootD = false,
        string? ManagerApkOverride = null,
        string? BootImageOverride = null,
        string? WorkDirectory = null);

    public sealed record AutoRootResult(string PatchedImage, string ManagerApk, string ManagerName,
        string Serial, string Partition);

    private readonly Action<string> _log;
    private readonly Action<double, string>? _progress;

    public AutoRootService(Action<string> log, Action<double, string>? progress = null)
    {
        _log = log;
        _progress = progress;
    }

    // ── 上游解析规则 ─────────────────────────────────────────────────────

    public static KernelInfo ParseKernel(string? kernelVersion)
    {
        var m = Regex.Match(kernelVersion ?? string.Empty, @"(?<major>\d+)\.(?<minor>\d+)");
        if (!m.Success || !int.TryParse(m.Groups["major"].Value, out int major) ||
            !int.TryParse(m.Groups["minor"].Value, out int minor))
            throw new InvalidOperationException($"无法解析内核版本: {kernelVersion}");
        string partition;
        if (major < 5 || (major == 5 && minor <= 10)) partition = "boot";
        else if (major > 5 || (major == 5 && minor >= 15)) partition = "init_boot";
        else throw new NotSupportedException($"内核 {major}.{minor} 介于 5.10 与 5.15 之间，无法安全判断修补分区");
        return new KernelInfo(major, minor, partition, major < 5 || (major == 5 && minor <= 4));
    }

    public static string ParseKmi(string? kernelVersion)
    {
        var version = Regex.Match(kernelVersion ?? string.Empty, @"(?<major>\d+)\.(?<minor>\d+)");
        var android = Regex.Match(kernelVersion ?? string.Empty, @"android(?<version>\d+)", RegexOptions.IgnoreCase);
        if (!version.Success || !android.Success)
            throw new InvalidOperationException($"无法从内核版本识别 LKM KMI: {kernelVersion}");
        return $"android{android.Groups["version"].Value}-{version.Groups["major"].Value}.{version.Groups["minor"].Value}";
    }

    public static bool IsKernelPatchScheme(string scheme) =>
        scheme.Equals("APatch", StringComparison.OrdinalIgnoreCase) ||
        scheme.Equals("FolkPatch", StringComparison.OrdinalIgnoreCase);

    public static bool IsLkmPatchScheme(string scheme) =>
        scheme.Equals("KernelSU LKM", StringComparison.OrdinalIgnoreCase) ||
        scheme.Equals("SukiSU LKM", StringComparison.OrdinalIgnoreCase) ||
        scheme.Equals("ReSukiSU LKM", StringComparison.OrdinalIgnoreCase);

    public static ManagerInfo GetManagerInfo(string scheme)
    {
        if (scheme.Equals("KernelSU LKM", StringComparison.OrdinalIgnoreCase))
            return new("KernelSU Manager 3.3.0", "KernelSU_v3.3.0.apk", $"{BaseUrl}/KernelSU_v3.3.0.apk");
        if (scheme.Equals("SukiSU LKM", StringComparison.OrdinalIgnoreCase))
            return new("SukiSU Ultra 4.2.0", "SukiSU_v4.2.0.apk", $"{BaseUrl}/SukiSU_v4.2.0.apk");
        if (scheme.Equals("ReSukiSU LKM", StringComparison.OrdinalIgnoreCase))
            return new("ReSukiSU Manager 4.1.0", "ReSukiSU.apk", $"{BaseUrl}/ReSukiSU.apk");
        if (scheme.Equals("APatch", StringComparison.OrdinalIgnoreCase))
            return new("APatch 11219", "APatch.apk", $"{BaseUrl}/APatch.apk");
        if (scheme.Equals("FolkPatch", StringComparison.OrdinalIgnoreCase))
            return new("FolkPatch 5.0", "FolkPatch.apk", $"{BaseUrl}/FolkPatch.apk");
        return new("Magisk Alpha 28103", "Alpha28103.apk", $"{BaseUrl}/Alpha28103.apk");
    }

    public static string ExtractBuildId(string? value)
    {
        var cleaned = RomZoneService.CleanLink(value);
        var m = Regex.Match(cleaned, @"[A-Z0-9]+_\d+(?:\.\d+)+\([A-Z0-9]+\)", RegexOptions.IgnoreCase);
        return m.Success ? m.Value : cleaned;
    }

    public static bool TryGetSafeVersionDistance(string currentVersion, string cloudVersion, out int distance)
    {
        distance = int.MaxValue;
        const string pattern = @"^(?<device>[A-Z0-9]+)_(?<track>\d+(?:\.\d+)*?)\.(?<build>\d+)(?<region>\([A-Z0-9]+\))$";
        var cur = Regex.Match(ExtractBuildId(currentVersion), pattern, RegexOptions.IgnoreCase);
        var cloud = Regex.Match(ExtractBuildId(cloudVersion), pattern, RegexOptions.IgnoreCase);
        if (!cur.Success || !cloud.Success) return false;
        if (!cur.Groups["device"].Value.Equals(cloud.Groups["device"].Value, StringComparison.OrdinalIgnoreCase) ||
            !cur.Groups["track"].Value.Equals(cloud.Groups["track"].Value, StringComparison.OrdinalIgnoreCase) ||
            !cur.Groups["region"].Value.Equals(cloud.Groups["region"].Value, StringComparison.OrdinalIgnoreCase) ||
            !int.TryParse(cur.Groups["build"].Value, out int cb) ||
            !int.TryParse(cloud.Groups["build"].Value, out int nb)) return false;
        distance = Math.Abs(cb - nb);
        return distance is > 0 and <= 3;
    }

    public static bool DeviceNameMatches(string apiDeviceName, string deviceCode, string? mappedName = null)
    {
        if (apiDeviceName.Contains(deviceCode, StringComparison.OrdinalIgnoreCase)) return true;
        if (string.IsNullOrWhiteSpace(mappedName)) return false;
        string api = NormalizeDeviceName(apiDeviceName), mapped = NormalizeDeviceName(mappedName);
        return !string.IsNullOrWhiteSpace(api) &&
               (api.Equals(mapped, StringComparison.OrdinalIgnoreCase) ||
                api.EndsWith(mapped, StringComparison.OrdinalIgnoreCase));
    }

    private static string NormalizeDeviceName(string value)
    {
        var s = Regex.Replace(value ?? string.Empty, @"^\[[^\]]+\]", string.Empty);
        s = s.Replace("OnePlus", "", StringComparison.OrdinalIgnoreCase)
             .Replace("一加", "", StringComparison.OrdinalIgnoreCase);
        return new string(s.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());
    }

    public static bool IsLikelyArchiveLink(string url)
    {
        var cleaned = RomZoneService.CleanLink(url);
        if (string.IsNullOrWhiteSpace(cleaned)) return false;
        var path = Uri.TryCreate(cleaned, UriKind.Absolute, out var uri)
            ? uri.AbsolutePath
            : cleaned.Split(new[] { '?', '#' })[0];
        path = Uri.UnescapeDataString(path).TrimEnd();
        return new[] { ".zip", ".ozip", ".tgz", ".tar.gz", ".7z", ".rar" }
            .Any(ext => path.EndsWith(ext, StringComparison.OrdinalIgnoreCase));
    }

    public static List<string> PreferArchiveLinks(IEnumerable<string> links)
    {
        var cleaned = links.Select(RomZoneService.CleanLink)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var archives = cleaned.Where(IsLikelyArchiveLink).ToList();
        return archives.Count > 0 ? archives : cleaned;
    }

    // ── 云端 ROM 匹配与分区提取 ───────────────────────────────────────────

    private readonly RomZoneService _rom = new(_ => { });
    private readonly ResumableDownloadService _download = new(_ => { });

    public async Task<RomMatch> FindRomAsync(string deviceCode, string? mappedName,
        string systemVersion, CancellationToken ct = default)
    {
        (string Series, string Device, string Version, int Distance)? nearest = null;
        var seriesList = await _rom.FetchSeriesAsync("full", "OnePlus", ct);
        foreach (var series in seriesList)
        {
            List<string> devices;
            try { devices = await _rom.FetchDevicesAsync("full", "OnePlus", series, ct); }
            catch (Exception ex) { _log($"跳过 ROM 系列 {series}：{ex.Message}"); continue; }

            foreach (var device in devices.Where(d => DeviceNameMatches(d, deviceCode, mappedName))
                         .OrderByDescending(d => d.Contains("C16", StringComparison.OrdinalIgnoreCase)))
            {
                List<string> versions;
                try { versions = await _rom.FetchVersionsAsync("full", "OnePlus", series, device, ct); }
                catch { continue; }

                var buildId = ExtractBuildId(systemVersion);
                var exact = versions.FirstOrDefault(v =>
                    ExtractBuildId(v).Equals(buildId, StringComparison.OrdinalIgnoreCase));
                if (!string.IsNullOrWhiteSpace(exact))
                    return await CreateRomMatchAsync(series, device, exact, deviceCode, systemVersion, ct);

                foreach (var cloud in versions)
                {
                    if (!TryGetSafeVersionDistance(systemVersion, cloud, out int d)) continue;
                    if (nearest is null || d < nearest.Value.Distance)
                        nearest = (series, device, cloud, d);
                }
            }
        }
        if (nearest is { } cand)
        {
            _log($"云端无精确版本，使用安全波动范围内 ROM：{cand.Version}（末级版本差 {cand.Distance}）");
            return await CreateRomMatchAsync(cand.Series, cand.Device, cand.Version, deviceCode, systemVersion, ct);
        }
        throw new InvalidOperationException("云端未找到匹配的一加全量 ROM 版本");
    }

    private async Task<RomMatch> CreateRomMatchAsync(string series, string device, string version,
        string deviceCode, string otaVersion, CancellationToken ct)
    {
        var r = await _download.FetchRomLinksAsync("full", "OnePlus", series, device, version, ct);
        var links = PreferArchiveLinks(r.Links);
        var headers = new Dictionary<string, string>(r.RequestHeaders, StringComparer.OrdinalIgnoreCase);
        string? url = null;
        foreach (var candidate in links)
        {
            var resolved = await _download.ResolveC16DirectUrlAsync(candidate, deviceCode, otaVersion, ct);
            if (!string.IsNullOrWhiteSpace(resolved)) { url = resolved; break; }
        }
        if (string.IsNullOrWhiteSpace(url))
            throw new InvalidOperationException("ROM 直链解析失败");
        return new RomMatch(series, device, version, url!, headers, r.ResolveRoute);
    }

    public async Task<string> ExtractPartitionAsync(string url, IReadOnlyDictionary<string, string> headers,
        string partitionName, string outputDir, CancellationToken ct = default)
    {
        Directory.CreateDirectory(outputDir);
        var headersDict = headers.Count > 0
            ? new Dictionary<string, string>(headers, StringComparer.OrdinalIgnoreCase) : null;
        _log($"连接 ROM 并提取 {partitionName}.img…");
        await using var reader = await Payload_Dumper_C_.Core.PayloadProcessing.OpenSourceAsync(url, ct, headersDict);
        var ctx = await Payload_Dumper_C_.Core.PayloadProcessing.ReadManifestAsync(reader, ct);
        if (!ctx.Manifest.Partitions.Any(p =>
                p.PartitionName.Equals(partitionName, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"内核推测应修补 {partitionName}.img，但 ROM payload 中不存在该分区");
        await Payload_Dumper_C_.Core.PayloadProcessing.ExtractPartitionsAsync(
            ctx, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { partitionName },
            outputDir, Environment.ProcessorCount, _log, null, ct);
        var found = Directory.GetFiles(outputDir, $"{partitionName}.img", SearchOption.AllDirectories).FirstOrDefault()
            ?? throw new FileNotFoundException($"提取完成后未找到 {partitionName}.img");
        return found;
    }

    // ── 管理器下载与镜像修补 ──────────────────────────────────────────────

    public async Task<string> DownloadManagerAsync(ManagerInfo manager, string workDir, CancellationToken ct = default)
    {
        var path = Path.Combine(workDir, manager.FileName);
        if (File.Exists(path) && new FileInfo(path).Length > 1024) return path;
        _log($"下载 {manager.DisplayName}…");
        using var resp = await Http.GetAsync(manager.DownloadUrl, ct);
        resp.EnsureSuccessStatusCode();
        await using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        await resp.Content.CopyToAsync(fs, ct);
        _log($"已下载 {manager.DisplayName}（{new FileInfo(path).Length / 1024} KB）");
        return path;
    }

    public async Task<string> PatchImageAsync(string sourceImage, string outputImage, string scheme,
        string? kmi, string managerApk, CancellationToken ct = default)
    {
        if (scheme.Equals("Alpha", StringComparison.OrdinalIgnoreCase))
        {
            var patcher = new OfflinePatchService(_log);
            await patcher.PatchBootWithMagiskAsync(sourceImage, managerApk, outputImage,
                false, false, false, ct: ct);
            return outputImage;
        }
        if (IsKernelPatchScheme(scheme)) { await ExecuteKernelPatchAsync(sourceImage, outputImage, scheme, ct); return outputImage; }
        if (IsLkmPatchScheme(scheme)) { await ExecuteLkmPatchAsync(sourceImage, outputImage, scheme, kmi!, ct); return outputImage; }
        throw new NotSupportedException($"未知修补方案：{scheme}");
    }

    private static string? ResolveResourceTool(string name)
    {
        var local = Path.Combine(AppContext.BaseDirectory, name);
        return File.Exists(local) ? local : ToolResolver.FindInPath(name);
    }

    private static async Task<(int Code, string Output)> RunToolAsync(string tool, string args,
        string cwd, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(tool, args)
        {
            WorkingDirectory = cwd, RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true
        };
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"无法启动 {tool}");
        var outTask = proc.StandardOutput.ReadToEndAsync(ct);
        var errTask = proc.StandardError.ReadToEndAsync(ct);
        await Task.WhenAll(outTask, errTask);
        await proc.WaitForExitAsync(ct);
        var o = outTask.Result;
        var e = errTask.Result;
        return (proc.ExitCode, o + Environment.NewLine + e);
    }

    /// <summary>移植自 ExecuteKernelPatchAsync：kptools unpack/-f/-l/-p/repack + akpimg/fkpimg。</summary>
    private async Task ExecuteKernelPatchAsync(string sourceImage, string outputImage,
        string scheme, CancellationToken ct)
    {
        if (Path.GetFileName(sourceImage).Contains("init_boot", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"{scheme} 只能修补 boot.img，不能使用 init_boot.img");
        var kptools = ResolveResourceTool("kptools")
            ?? throw new FileNotFoundException("未找到 macOS arm64 版 kptools（应位于 .app/Contents/MacOS/kptools）");
        var kpimgName = scheme.Equals("FolkPatch", StringComparison.OrdinalIgnoreCase) ? "fkpimg" : "akpimg";
        var kpimg = Path.Combine(AppContext.BaseDirectory, kpimgName);
        if (!File.Exists(kpimg)) throw new FileNotFoundException($"未找到 {scheme} 内核补丁文件：{kpimg}");

        var work = Path.Combine(Path.GetTempPath(), "daylily-kp", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            File.Copy(sourceImage, Path.Combine(work, "boot.img"), true);
            File.Copy(kpimg, Path.Combine(work, "kpimg"), true);
            _log($"开始 {scheme} 内核修补…");
            var r = await RunToolAsync(kptools, "unpack \"boot.img\"", work, ct);
            if (r.Code != 0 || !File.Exists(Path.Combine(work, "kernel")))
                throw new InvalidOperationException($"boot.img 解包失败：{r.Output.Trim()}");

            r = await RunToolAsync(kptools, "-i \"kernel\" -f", work, ct);
            if (r.Code != 0 || !r.Output.Contains("CONFIG_KALLSYMS=y", StringComparison.OrdinalIgnoreCase))
                throw new NotSupportedException("当前内核未启用 CONFIG_KALLSYMS=y，无法使用 KernelPatch 方案");

            r = await RunToolAsync(kptools, "-i \"kernel\" -l", work, ct);
            if (r.Code != 0) throw new InvalidOperationException($"读取内核修补状态失败：{r.Output.Trim()}");
            if (r.Output.Contains("patched=true", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("所选 boot.img 已包含 KernelPatch，请使用原厂 boot.img");

            File.Move(Path.Combine(work, "kernel"), Path.Combine(work, "kernel_original"), true);
            var patchArgs = scheme.Equals("FolkPatch", StringComparison.OrdinalIgnoreCase)
                ? "-p -i \"kernel_original\" -S \"su\" -k \"kpimg\" -o \"kernel\""
                : "-p -i \"kernel_original\" -k \"kpimg\" -o \"kernel\"";
            r = await RunToolAsync(kptools, patchArgs, work, ct);
            if (r.Code != 0 || !File.Exists(Path.Combine(work, "kernel")))
                throw new InvalidOperationException($"{scheme} 内核修补失败：{r.Output.Trim()}");

            r = await RunToolAsync(kptools, "-i \"kernel\" -l", work, ct);
            if (r.Code != 0 || !r.Output.Contains("patched=true", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"{scheme} 修补结果校验失败");

            r = await RunToolAsync(kptools, "repack \"boot.img\"", work, ct);
            var patched = Path.Combine(work, "new-boot.img");
            if (r.Code != 0 || !File.Exists(patched) || new FileInfo(patched).Length == 0)
                throw new InvalidOperationException($"boot.img 重新打包失败：{r.Output.Trim()}");
            File.Copy(patched, outputImage, true);
            _log($"{scheme} 修补完成：{outputImage}");
        }
        finally
        {
            try { Directory.Delete(work, true); } catch { /* ignore */ }
        }
    }

    /// <summary>移植自 ExecuteLkmPatchAsync：ksud boot-patch + 对应 KMI 的 kernelsu.ko。</summary>
    private async Task ExecuteLkmPatchAsync(string sourceImage, string outputImage,
        string scheme, string kmi, CancellationToken ct)
    {
        if (!Regex.IsMatch(kmi ?? string.Empty, @"^android\d+-\d+\.\d+$", RegexOptions.IgnoreCase))
            throw new InvalidOperationException($"无效的 LKM KMI：{kmi}");
        var ksud = ResolveResourceTool("ksud")
            ?? throw new FileNotFoundException("未找到 macOS arm64 版 ksud（应位于 .app/Contents/MacOS/ksud）");
        var folder = scheme switch
        {
            "ReSukiSU LKM" => "ReSukiSU",
            "SukiSU LKM" => "SukiSU_Ultra",
            _ => "KernelSU"
        };
        var module = Path.Combine(AppContext.BaseDirectory, "LKM_Patch", folder, kmi + "_kernelsu.ko");
        if (!File.Exists(module)) throw new FileNotFoundException($"{scheme} 不支持当前 KMI {kmi}");

        var outDir = Path.GetDirectoryName(outputImage)!;
        Directory.CreateDirectory(outDir);
        _log($"开始 {scheme} 修补（{kmi}）…");
        var r = await RunToolAsync(ksud,
            $"boot-patch -b \"{sourceImage}\" -m \"{module}\" --kmi \"{kmi}\" --out \"{outDir}\" --out-name \"{Path.GetFileName(outputImage)}\"",
            outDir, ct);
        if (r.Code != 0 || !File.Exists(outputImage))
            throw new InvalidOperationException($"{scheme} 修补失败：{r.Output.Trim()}");
        _log($"{scheme} 修补完成：{outputImage}");
    }

    // ── 主流程 ───────────────────────────────────────────────────────────

    private static async Task<(int Code, string Output)> RunAdbAsync(string adb, string args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(adb, args)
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
        return (proc.ExitCode, o + e);
    }

    public async Task<AutoRootResult> RunAsync(AutoRootOptions options, CancellationToken ct = default)
    {
        var adb = ToolResolver.FindInPath("adb") ?? throw new InvalidOperationException("未找到 adb");
        var fastboot = ToolResolver.FindInPath("fastboot") ?? throw new InvalidOperationException("未找到 fastboot");
        var workDir = options.WorkDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "DaylilyTmp",
            "AutoRoot_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
        Directory.CreateDirectory(workDir);

        _progress?.Invoke(2, "检测 ADB 设备");
        var (_, devOut) = await RunAdbAsync(adb, "devices", ct);
        var serials = devOut.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => Regex.Match(l.Trim(), @"^(\S+)\s+device\b"))
            .Where(m => m.Success).Select(m => m.Groups[1].Value).ToList();
        if (serials.Count != 1) throw new InvalidOperationException($"需要且仅需要一台已授权 ADB 系统设备，当前 {serials.Count} 台");
        string serial = serials[0];
        string prefix = $"-s \"{serial}\"";
        _log($"设备已连接：{serial}");

        string brand = (await RunAdbAsync(adb, $"{prefix} shell getprop ro.product.brand", ct)).Output.Trim();
        if (!brand.Contains("OnePlus", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"当前设备品牌为 {brand}，不是 OnePlus 设备");
        string model = (await RunAdbAsync(adb, $"{prefix} shell getprop ro.product.model", ct)).Output.Trim();
        string systemVersion = (await RunAdbAsync(adb, $"{prefix} shell getprop ro.build.display.id", ct)).Output.Trim();
        string uname = (await RunAdbAsync(adb, $"{prefix} shell uname -r", ct)).Output.Trim();
        _log($"机型 {model} / 系统 {systemVersion} / 内核 {uname}");

        var kernel = ParseKernel(uname);
        var scheme = options.PatchScheme;
        if (kernel.OnlyAlphaSupported && IsLkmPatchScheme(scheme))
        {
            _log("内核版本 ≤ 5.4，仅支持 Alpha，已自动切换");
            scheme = "Alpha";
        }
        if (IsKernelPatchScheme(scheme) && kernel.Partition == "init_boot")
            throw new InvalidOperationException($"{scheme} 只能修补 boot.img，当前内核需要修补 init_boot");
        string partition = IsKernelPatchScheme(scheme) ? "boot" : kernel.Partition;
        string? kmi = IsLkmPatchScheme(scheme) ? ParseKmi(uname) : null;
        if (kmi is not null) _log($"LKM KMI：{kmi}");

        _progress?.Invoke(10, "查询云端 ROM");
        var rom = await FindRomAsync(model, null, systemVersion, ct);
        _log($"已匹配 ROM：{rom.Series} / {rom.Device} / {rom.Version}");

        string sourceImage = options.BootImageOverride is not null && File.Exists(options.BootImageOverride)
            ? options.BootImageOverride
            : await ExtractPartitionAsync(rom.DownloadUrl, rom.Headers, partition, Path.Combine(workDir, "images"), ct);
        _log($"分区镜像就绪：{sourceImage}");

        _progress?.Invoke(55, "下载 ROOT 管理器");
        var manager = GetManagerInfo(scheme);
        string managerApk = options.ManagerApkOverride is not null && File.Exists(options.ManagerApkOverride)
            ? options.ManagerApkOverride
            : await DownloadManagerAsync(manager, workDir, ct);

        _progress?.Invoke(68, "脱机修补镜像");
        string patchedImage = Path.Combine(workDir, partition + "_patched.img");
        await PatchImageAsync(sourceImage, patchedImage, scheme, kmi, managerApk, ct);

        _progress?.Invoke(80, "重启到刷写模式");
        string rebootTarget = options.UseFastbootD ? "fastboot" : "bootloader";
        var rb = await RunAdbAsync(adb, $"{prefix} reboot {rebootTarget}", ct);
        if (rb.Code != 0) throw new InvalidOperationException($"重启到 {rebootTarget} 失败：{rb.Output.Trim()}");

        string? fastbootSerial = null;
        for (int i = 0; i < 40 && !ct.IsCancellationRequested; i++)
        {
            var (_, fo) = await RunAdbAsync(fastboot, "devices", ct);
            fastbootSerial = fo.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(l => Regex.Match(l.Trim(), @"^(\S+)\s+fastboot"))
                .Where(m => m.Success).Select(m => m.Groups[1].Value).FirstOrDefault();
            if (fastbootSerial is not null) break;
            await Task.Delay(1500, ct);
        }
        if (fastbootSerial is null) throw new TimeoutException("等待 Fastboot 设备超时");
        _log($"已连接 Fastboot：{fastbootSerial}");

        var (_, unlockOut) = await RunAdbAsync(fastboot, $"-s \"{fastbootSerial}\" getvar unlocked", ct);
        if (!unlockOut.Contains("unlocked: yes", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Bootloader 未解锁，无法刷入修补镜像");

        _progress?.Invoke(88, $"刷入 {partition}");
        var flash = await RunAdbAsync(fastboot,
            $"-s \"{fastbootSerial}\" flash {partition} \"{patchedImage}\"", ct);
        if (flash.Code != 0) throw new InvalidOperationException($"刷入 {partition} 失败：{flash.Output.Trim()}");
        _log($"Flashing {partition}... OK");

        var freboot = await RunAdbAsync(fastboot, $"-s \"{fastbootSerial}\" reboot", ct);
        if (freboot.Code != 0) throw new InvalidOperationException($"重启手机失败：{freboot.Output.Trim()}");

        _progress?.Invoke(95, "等待开机并安装管理器");
        for (int i = 0; i < 160 && !ct.IsCancellationRequested; i++)
        {
            var (_, bo) = await RunAdbAsync(adb, $"{prefix} shell getprop sys.boot_completed", ct);
            if (bo.Trim() == "1") break;
            await Task.Delay(3000, ct);
        }
        var install = await RunAdbAsync(adb, $"{prefix} install -r \"{managerApk}\"", ct);
        if (install.Output.Contains("Success", StringComparison.OrdinalIgnoreCase))
            _log($"{manager.DisplayName} 安装完成");
        else
            _log($"管理器自动安装未完成（不影响 ROOT 结果），可手动安装：{managerApk}");

        _progress?.Invoke(100, "完成");
        return new AutoRootResult(patchedImage, managerApk, manager.DisplayName, serial, partition);
    }

    /// <summary>自测：内核/分区/KMI 解析、管理器映射、版本安全距离、归档链接优先级。</summary>
    public static string SelfTest()
    {
        var k1 = ParseKernel("5.4.210-android12-9-00001-gabcdef");
        if (k1.Partition != "boot" || !k1.OnlyAlphaSupported) throw new InvalidOperationException("5.4 内核解析失败");
        var k2 = ParseKernel("6.6.30-android15-8-00001-gabcdef");
        if (k2.Partition != "init_boot" || k2.OnlyAlphaSupported) throw new InvalidOperationException("6.6 内核解析失败");
        if (ParseKmi("6.6.30-android15-8-00001") != "android15-6.6")
            throw new InvalidOperationException("LKM KMI 解析失败");
        if (GetManagerInfo("APatch").FileName != "APatch.apk" || !IsKernelPatchScheme("FolkPatch") ||
            !IsLkmPatchScheme("SukiSU LKM"))
            throw new InvalidOperationException("方案映射自测失败");
        if (!TryGetSafeVersionDistance("PEHM00_15.0.0.800(CN01)", "PEHM00_15.0.0.802(CN01)", out var d) || d != 2)
            throw new InvalidOperationException("版本安全距离自测失败");
        if (TryGetSafeVersionDistance("PEHM00_15.0.0.800(CN01)", "PEHM00_15.0.0.805(CN01)", out _))
            throw new InvalidOperationException("超范围版本应被拒绝");
        if (!DeviceNameMatches("[普通]一加 13 (PGFM10)", "PGFM10") ||
            !DeviceNameMatches("[普通]一加 13 (PGFM10)", "OTHER", "一加 13 (PGFM10)"))
            throw new InvalidOperationException("机型匹配自测失败");
        var links = PreferArchiveLinks(new[] { "https://a/full.ota", "https://a/full.zip", "https://b/full.ozip" });
        if (links.Count != 2 || !IsLikelyArchiveLink(links[0])) throw new InvalidOperationException("归档链接优先级自测失败");
        return "一加全自动 ROOT 自测通过：内核/分区/KMI/方案映射/版本距离/机型匹配/归档链接";
    }
}

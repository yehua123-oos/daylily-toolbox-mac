using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using VioletToolBox.Mac.Tools;

namespace VioletToolBox.Mac.Core;

/// <summary>
/// 断点续传下载服务：移植自上游 Aria2DownloadService.cs 与 RomDownload.cs 的下载部分。
/// 使用 macOS 原生 aria2c（brew install aria2），支持多线程、自定义请求头、
/// 链接过期后替换新链接续传，以及 ROM 专区 API 直链解析。
/// </summary>
public sealed class ResumableDownloadService
{
    public sealed record Progress(double Percentage, string Speed, string Eta, int Connections);

    public sealed record DownloadOptions(
        string Url,
        string OutputDirectory,
        string? FileName = null,
        int SplitCount = 16,
        IReadOnlyDictionary<string, string>? Headers = null,
        bool ReplaceExpiredLink = true);

    public sealed record DownloadResult(bool Succeeded, int? ExitCode, string Message);

    public sealed record RomLinkResponse(
        List<string> Links,
        Dictionary<string, string> RequestHeaders,
        string ResolveRoute);

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };
    private static string RomBackendBaseUrl =>
        string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("VIOLET_ROM_API_BASE"))
            ? "https://violettool.top/rom-api"
            : Environment.GetEnvironmentVariable("VIOLET_ROM_API_BASE")!.Trim().TrimEnd('/');
    private const string C16ServerBaseUrl = "http://127.0.0.1";

    private static readonly Regex PercentRegex = new(@"\((?<value>\d{1,3})%\)", RegexOptions.Compiled);
    private static readonly Regex SpeedRegex = new(@"DL:(?<value>[^\s\]]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex EtaRegex = new(@"ETA:(?<value>[^\s\]]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex ConnectionRegex = new(@"CN:(?<value>\d+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private readonly Action<string> _log;
    public ResumableDownloadService(Action<string> log) => _log = log;

    // ── ROM 专区 API 直链解析 ─────────────────────────────────────────────

    public async Task<RomLinkResponse> FetchRomLinksAsync(
        string packageType, string brand, string series, string device, string version,
        CancellationToken ct = default)
    {
        var payload = new
        {
            PackageType = packageType,
            Brand = brand,
            Series = series,
            Device = device,
            Version = version
        };
        using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        using var response = await Http.PostAsync(RomBackendBaseUrl + "/download-link", content, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"ROM API HTTP {(int)response.StatusCode}：{Truncate(body, 200)}");
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        var links = new List<string>();
        if (root.TryGetProperty("links", out var arr) && arr.ValueKind == JsonValueKind.Array)
            links.AddRange(arr.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!));
        if (root.TryGetProperty("linkOptions", out var opts) && opts.ValueKind == JsonValueKind.Array)
        {
            foreach (var opt in opts.EnumerateArray())
                if (opt.TryGetProperty("url", out var u) && u.ValueKind == JsonValueKind.String)
                {
                    var s = u.GetString();
                    if (!string.IsNullOrWhiteSpace(s) && !links.Contains(s)) links.Add(s);
                }
        }
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (root.TryGetProperty("requestHeaders", out var h) && h.ValueKind == JsonValueKind.Object)
            foreach (var prop in h.EnumerateObject())
                if (prop.Value.ValueKind == JsonValueKind.String)
                    headers[prop.Name] = prop.Value.GetString()!;
        var route = root.TryGetProperty("resolveRoute", out var r) && r.ValueKind == JsonValueKind.String
            ? r.GetString() ?? "" : "";
        return new RomLinkResponse(links, headers, route);
    }

    public async Task<string?> ResolveC16DirectUrlAsync(string url, string deviceCode = "", string otaVersion = "",
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(url) || !url.Contains("downloadCheck", StringComparison.OrdinalIgnoreCase))
            return url;
        var payload = new { Url = url, DeviceCode = deviceCode, OtaVersion = otaVersion, SaveToStore = true };
        using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        using var response = await Http.PostAsync(C16ServerBaseUrl + "/api/downloadcheck/resolve", content, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"C16 直链解析失败：HTTP {(int)response.StatusCode} {Truncate(body, 160)}");
        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.TryGetProperty("url", out var u) && u.ValueKind == JsonValueKind.String)
            return u.GetString();
        return null;
    }

    // ── aria2c 多线程断点续传 ─────────────────────────────────────────────

    public async Task<DownloadResult> DownloadAsync(DownloadOptions options,
        Action<Progress>? onProgress = null, CancellationToken ct = default)
    {
        var aria2c = ToolResolver.FindInPath("aria2c")
                     ?? throw new FileNotFoundException("未找到 aria2c，请执行 brew install aria2");
        if (string.IsNullOrWhiteSpace(options.Url)) throw new ArgumentException("下载链接不能为空");
        Directory.CreateDirectory(options.OutputDirectory);

        var fileName = string.IsNullOrWhiteSpace(options.FileName)
            ? ResolveFileNameFromUrl(options.Url) : options.FileName!;
        var fullPath = Path.Combine(options.OutputDirectory, fileName);
        var controlFile = fullPath + ".aria2";

        if (File.Exists(controlFile))
            _log($"检测到未完成的分片记录 {Path.GetFileName(controlFile)}，将续传已有数据");
        else if (File.Exists(fullPath))
            _log($"目标文件已存在：{Path.GetFileName(fullPath)}（aria2 将校验并完成剩余分片）");

        var psi = new ProcessStartInfo(aria2c)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = options.OutputDirectory
        };
        int split = Math.Clamp(options.SplitCount, 1, 32);
        string[] baseArgs =
        {
            "--continue=true", "--allow-overwrite=false", "--auto-file-renaming=false",
            "--file-allocation=none", "--check-certificate=false", "--summary-interval=1",
            "--console-log-level=notice", "--max-tries=5", "--retry-wait=2",
            "--connect-timeout=15", "--timeout=30",
            $"--split={split}", $"--max-connection-per-server={Math.Min(split, 16)}",
            "--min-split-size=1M", $"--dir={options.OutputDirectory}", $"--out={fileName}"
        };
        foreach (var a in baseArgs) psi.ArgumentList.Add(a);
        if (options.Headers is not null)
            foreach (var (k, v) in options.Headers.Where(x => !string.IsNullOrWhiteSpace(x.Value)))
            {
                psi.ArgumentList.Add("--header");
                psi.ArgumentList.Add($"{k}: {v}");
            }
        psi.ArgumentList.Add(options.Url);

        _log($"aria2c 启动：{fileName} · 分片 {split} · 链接 {Truncate(options.Url, 100)}");
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 aria2c");
        var tail = new Queue<string>();
        object gate = new();
        void Feed(string? line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            var s = line.Trim();
            lock (gate) { tail.Enqueue(s); while (tail.Count > 12) tail.Dequeue(); }
            var p = TryParseProgress(s);
            if (p is not null) onProgress?.Invoke(p);
            if (s.Contains("error", StringComparison.OrdinalIgnoreCase) ||
                s.Contains("Download aborted", StringComparison.OrdinalIgnoreCase))
                _log(s);
        }
        using var reg = ct.Register(() => { try { if (!proc.HasExited) proc.Kill(true); } catch { } });
        var t1 = Task.Run(async () => { while (await proc.StandardOutput.ReadLineAsync(ct) is { } l) Feed(l); }, ct);
        var t2 = Task.Run(async () => { while (await proc.StandardError.ReadLineAsync(ct) is { } l) Feed(l); }, ct);
        try
        {
            await proc.WaitForExitAsync(ct);
            await Task.WhenAll(t1, t2);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        var ok = proc.ExitCode == 0 && File.Exists(fullPath);
        string msg = ok ? $"下载完成 → {fullPath}" :
            $"下载未完成（退出码 {proc.ExitCode}）：{string.Join(" | ", tail.ToArray())}";
        _log(msg);
        return new DownloadResult(ok, proc.ExitCode, msg);
    }

    public static Progress? TryParseProgress(string line)
    {
        var pm = PercentRegex.Match(line);
        var sm = SpeedRegex.Match(line);
        var em = EtaRegex.Match(line);
        var cm = ConnectionRegex.Match(line);
        if (!pm.Success && !sm.Success && !em.Success && !cm.Success) return null;
        double percent = pm.Success && double.TryParse(pm.Groups["value"].Value, NumberStyles.Float,
            CultureInfo.InvariantCulture, out var v) ? Math.Clamp(v, 0, 100) : 0;
        return new Progress(percent,
            sm.Success ? sm.Groups["value"].Value : "",
            em.Success ? em.Groups["value"].Value : "",
            cm.Success && int.TryParse(cm.Groups["value"].Value, out var c) ? c : 0);
    }

    private static string ResolveFileNameFromUrl(string url)
    {
        try
        {
            var uri = new Uri(url);
            var name = Path.GetFileName(uri.LocalPath);
            if (!string.IsNullOrWhiteSpace(name)) return name;
        }
        catch { }
        return "download.bin";
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    public static string SelfTest()
    {
        var p = TryParseProgress("[#1 128MiB/1.2GiB(11%) CN:16 DL:18.4MiB ETA:1m2s]");
        if (p is null || Math.Abs(p.Percentage - 11) > 0.01 || p.Connections != 16 || p.Speed != "18.4MiB")
            throw new InvalidOperationException("aria2 进度解析自测失败");
        var name = ResolveFileNameFromUrl("https://example.com/ota/full_package.zip?token=abc");
        if (name != "full_package.zip") throw new InvalidOperationException("URL 文件名解析自测失败");
        return $"断点续传自测通过：进度 {p.Percentage}% / {p.Speed} / CN:{p.Connections}，文件名 {name}";
    }
}

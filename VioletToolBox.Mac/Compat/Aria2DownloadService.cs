using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using VioletToolBox.Mac.Core;
using VioletToolBox.Mac.Tools;

namespace SmartTool;

/// <summary>
/// macOS 兼容层：保持上游 SmartTool.Aria2DownloadService 的类型与签名，
/// 内部转发到 ToolResolver（PATH 中的原生 aria2c）与 ResumableDownloadService。
/// 使上游 DowngradeTool 无需修改即可在 Apple Silicon 上使用多线程断点续传。
/// </summary>
internal sealed class Aria2DownloadProgress
{
    public double Percentage { get; init; }
    public double SpeedMegabytesPerSecond { get; init; }
    public string SpeedText { get; init; } = string.Empty;
    public string EtaText { get; init; } = string.Empty;
    public int ConnectionCount { get; init; }
}

internal sealed class Aria2DownloadResult
{
    public bool Succeeded { get; init; }
    public int? ExitCode { get; init; }
    public string ErrorMessage { get; init; } = string.Empty;
}

internal static class Aria2DownloadService
{
    private static readonly Regex SpeedNumberRegex = new(@"([\d.]+)\s*(KiB|MiB|GiB|KB|MB|GB|B)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static string? ResolveExecutablePath() => ToolResolver.FindInPath("aria2c");

    public static string BuildArguments(
        string url,
        string outputDirectory,
        string outputFileName,
        int splitCount = 16,
        IEnumerable<string>? headers = null)
    {
        int split = Math.Clamp(splitCount, 1, 32);
        var sb = new System.Text.StringBuilder();
        sb.Append($"--dir=\"{outputDirectory}\" --out=\"{outputFileName}\" -x {split} -s {split} -k 1M --continue=true --min-split-size=1M ");
        if (headers != null)
            foreach (var h in headers) sb.Append($"--header=\"{h}\" ");
        sb.Append($"\"{url}\"");
        return sb.ToString();
    }

    public static async Task<Aria2DownloadResult> DownloadAsync(
        string url,
        string outputPath,
        int splitCount,
        Action<Aria2DownloadProgress>? progressCallback = null,
        CancellationToken cancellationToken = default)
    {
        if (ResolveExecutablePath() is null)
            return new Aria2DownloadResult { ErrorMessage = "未找到原生 aria2c，请执行 brew install aria2" };

        var dir = Path.GetDirectoryName(Path.GetFullPath(outputPath)) ?? ".";
        var name = Path.GetFileName(outputPath);
        var svc = new ResumableDownloadService(_ => { });
        var result = await svc.DownloadAsync(
            new ResumableDownloadService.DownloadOptions(url, dir, name, splitCount),
            p =>
            {
                double mbps = 0;
                var m = SpeedNumberRegex.Match(p.Speed ?? "");
                if (m.Success && double.TryParse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture, out var num))
                {
                    mbps = m.Groups[2].Value.ToUpperInvariant() switch
                    {
                        "GIB" or "GB" => num * 1024,
                        "MIB" or "MB" => num,
                        "KIB" or "KB" => num / 1024,
                        _ => num / (1024 * 1024)
                    };
                }
                progressCallback?.Invoke(new Aria2DownloadProgress
                {
                    Percentage = p.Percentage,
                    SpeedMegabytesPerSecond = mbps,
                    SpeedText = p.Speed,
                    EtaText = p.Eta,
                    ConnectionCount = p.Connections
                });
            }, cancellationToken);
        return new Aria2DownloadResult
        {
            Succeeded = result.Succeeded,
            ExitCode = result.ExitCode,
            ErrorMessage = result.Message
        };
    }
}

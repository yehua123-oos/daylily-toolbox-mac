using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace VioletToolBox.Mac.Core;

/// <summary>
/// ROM 专区服务：移植自上游 RomDownload.cs 的 ROM API 查询链
/// （品牌 -> 系列 -> 机型 -> 版本 -> 直链），并复用 ResumableDownloadService 执行 aria2c 下载。
/// 上游默认后端为 https://violettool.top/rom-api，可通过 VIOLET_ROM_API_BASE 覆盖。
/// </summary>
public sealed class RomZoneService
{
    private const string DefaultBaseUrl = "https://violettool.top/rom-api";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private static readonly Regex SemanticVersionRegex = new(@"(?<!\d)\d+(?:\.\d+){1,5}(?!\d)", RegexOptions.Compiled);

    private readonly Action<string> _log;
    public RomZoneService(Action<string> log) => _log = log;

    public static string BaseUrl
    {
        get
        {
            var configured = Environment.GetEnvironmentVariable("VIOLET_ROM_API_BASE");
            return string.IsNullOrWhiteSpace(configured) ? DefaultBaseUrl : configured.Trim().TrimEnd('/');
        }
    }

    public static string ToPackageType(bool afterSales) => afterSales ? "afterSales" : "full";

    public static List<string> GetBrands(bool afterSales)
    {
        var brands = new List<string> { "OPPO", "OnePlus", "Realme", "Xiaomi", "Redmi" };
        if (!afterSales) brands.Add("魅族");
        return brands;
    }

    public static string CleanLink(string? value)
        => string.IsNullOrWhiteSpace(value) ? "" : value.Trim().Trim('`', '"', '\'', ' ').Trim();

    public static bool IsValidVersionDisplayName(string? value)
        => !string.IsNullOrWhiteSpace(value) && !Regex.IsMatch(value.Trim(), @"^\d+$");

    public static int[]? ExtractSemanticVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        int[]? best = null;
        foreach (Match m in SemanticVersionRegex.Matches(text))
        {
            var parts = m.Value.Split('.').Select(p => int.TryParse(p, out var v) ? v : 0).ToArray();
            if (best == null || parts.Length > best.Length) best = parts;
        }
        return best;
    }

    public static int CompareVersions(string? left, string? right)
    {
        var a = ExtractSemanticVersion(left);
        var b = ExtractSemanticVersion(right);
        if (a != null && b != null)
        {
            var count = Math.Max(a.Length, b.Length);
            for (int i = 0; i < count; i++)
            {
                var av = i < a.Length ? a[i] : 0;
                var bv = i < b.Length ? b[i] : 0;
                if (av != bv) return av.CompareTo(bv);
            }
        }
        return string.Compare(left ?? "", right ?? "", StringComparison.OrdinalIgnoreCase);
    }

    public static string SanitizeErrorMessage(string? message, string body)
    {
        var extracted = ExtractErrorMessage(body);
        if (string.IsNullOrWhiteSpace(extracted)) extracted = CleanLink(message);
        if (string.IsNullOrWhiteSpace(extracted)) return "";
        if (extracted.Length > 300 ||
            extracted.Contains("downloadCheck", StringComparison.OrdinalIgnoreCase) ||
            extracted.Contains("http://", StringComparison.OrdinalIgnoreCase) ||
            extracted.Contains("https://", StringComparison.OrdinalIgnoreCase) ||
            extracted.Contains("<html", StringComparison.OrdinalIgnoreCase) ||
            extracted.Contains("nginx", StringComparison.OrdinalIgnoreCase))
            return "C16直链解析失败，主线路和备用线路暂时均未返回可用链接。";
        return extracted;
    }

    private static string ExtractErrorMessage(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return "";
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String)
                return CleanLink(m.GetString());
        }
        catch { /* 非 JSON 响应 */ }
        return "";
    }

    private static string Esc(string value) => Uri.EscapeDataString(value ?? "");

    private async Task<List<string>> GetListAsync(string path, CancellationToken ct)
    {
        var json = await Http.GetStringAsync(BaseUrl + path, ct);
        using var doc = JsonDocument.Parse(json);
        var items = new List<string>();
        if (doc.RootElement.ValueKind == JsonValueKind.Object &&
            doc.RootElement.TryGetProperty("items", out var arr) && arr.ValueKind == JsonValueKind.Array)
            foreach (var el in arr.EnumerateArray())
                if (el.ValueKind == JsonValueKind.String)
                {
                    var s = CleanLink(el.GetString());
                    if (!string.IsNullOrWhiteSpace(s)) items.Add(s);
                }
        return items.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public Task<List<string>> FetchSeriesAsync(string packageType, string brand, CancellationToken ct = default)
    {
        _log($"查询系列：{packageType} / {brand}");
        return GetListAsync($"/series?packageType={Esc(packageType)}&brand={Esc(brand)}", ct);
    }

    public Task<List<string>> FetchDevicesAsync(string packageType, string brand, string series, CancellationToken ct = default)
    {
        _log($"查询机型：{packageType} / {brand} / {series}");
        return GetListAsync($"/devices?packageType={Esc(packageType)}&brand={Esc(brand)}&series={Esc(series)}", ct);
    }

    public async Task<List<string>> FetchVersionsAsync(string packageType, string brand, string series,
        string device, CancellationToken ct = default)
    {
        _log($"查询版本：{packageType} / {brand} / {series} / {device}");
        var json = await Http.GetStringAsync(
            $"{BaseUrl}/versions?packageType={Esc(packageType)}&brand={Esc(brand)}&series={Esc(series)}&device={Esc(device)}", ct);
        using var doc = JsonDocument.Parse(json);
        var versions = new List<string>();
        if (doc.RootElement.ValueKind == JsonValueKind.Object &&
            doc.RootElement.TryGetProperty("items", out var arr) && arr.ValueKind == JsonValueKind.Array)
            foreach (var el in arr.EnumerateArray())
            {
                var name = el.ValueKind == JsonValueKind.String ? el.GetString()
                         : el.ValueKind == JsonValueKind.Object && el.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String
                             ? n.GetString() : null;
                var clean = CleanLink(name);
                if (IsValidVersionDisplayName(clean)) versions.Add(clean);
            }
        versions = versions.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        versions.Sort(CompareVersions);
        return versions;
    }

    public Task<ResumableDownloadService.RomLinkResponse> FetchLinksAsync(
        string packageType, string brand, string series, string device, string version, CancellationToken ct = default)
    {
        _log($"查询下载直链：{brand} / {device} / {version}");
        return new ResumableDownloadService(_log).FetchRomLinksAsync(packageType, brand, series, device, version, ct);
    }

    public static string SelfTest()
    {
        var brands = GetBrands(false);
        var afterSales = GetBrands(true);
        if (ToPackageType(false) != "full" || ToPackageType(true) != "afterSales" ||
            brands.Count != 6 || afterSales.Count != 5 || afterSales.Contains("魅族"))
            throw new InvalidOperationException("品牌/包类型映射自测失败");
        if (CleanLink("  `\"15.0.0.705\"  ") != "15.0.0.705" ||
            IsValidVersionDisplayName("1234567") || !IsValidVersionDisplayName("ColorOS 15.0"))
            throw new InvalidOperationException("版本清洗自测失败");
        if (CompareVersions("15.0.0.705", "15.0.0.700") <= 0 ||
            CompareVersions("14.0.0.200", "15.0.0.100") >= 0)
            throw new InvalidOperationException("版本排序自测失败");
        var sanitized = SanitizeErrorMessage(null, "{\"message\":\"C16 https://internal/downloadCheck failed\"}");
        if (sanitized != "C16直链解析失败，主线路和备用线路暂时均未返回可用链接。")
            throw new InvalidOperationException("API 错误清洗自测失败");
        return "ROM 专区自测通过：品牌/包类型/版本清洗与排序/API 错误脱敏";
    }
}

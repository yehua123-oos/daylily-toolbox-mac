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
/// 上游「下载专区 / 刷机资源」云更新清单的 macOS 移植。
/// 清单来自 Gitee smart-tool/download/*.json 与 violettool.top/public.json，
/// 解析逻辑与上游 MainWindow.xaml.cs 的 ParseDriverFileItems 一致（JSON / 松散 JSON / 键值文本）。
/// </summary>
public sealed class DownloadZoneService
{
    public sealed record Category(string Name, string SourceUrl);
    public sealed record FileItem(string Name, string Url, bool IsGroupHeader)
    {
        public bool IsDownloadable => !IsGroupHeader && (Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                                                         Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase));
    }

    public static readonly Category[] Categories =
    {
        new("刷机驱动", "https://gitee.com/smartpaocai/smart-tool/blob/master/download/qudong.json"),
        new("ROOT 管理器", "https://gitee.com/smartpaocai/smart-tool/blob/master/download/rootmanager.json"),
        new("Kernel4 文件", "https://gitee.com/smartpaocai/smart-tool/blob/master/download/kernel4.json"),
        new("一加 AK3", "https://gitee.com/smartpaocai/smart-tool/blob/master/download/oneplusak3"),
        new("欧加 AK3", "https://gitee.com/smartpaocai/smart-tool/blob/master/download/oujia.json"),
        new("安卓 AK3", "https://gitee.com/smartpaocai/smart-tool/blob/master/download/android.json"),
        new("实用软件", "https://gitee.com/smartpaocai/smart-tool/blob/master/download/apk.json"),
        new("用户上传", "https://violettool.top/public.json")
    };

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(25) };
    private readonly Action<string> _log;
    public DownloadZoneService(Action<string> log) => _log = log;

    public static string ToRawUrl(string url)
    {
        int i = url.IndexOf("/blob/", StringComparison.OrdinalIgnoreCase);
        return i < 0 ? url : url[..i] + "/raw/" + url[(i + "/blob/".Length)..];
    }

    public async Task<List<FileItem>> FetchAsync(Category category, CancellationToken ct = default)
    {
        foreach (var url in new[] { ToRawUrl(category.SourceUrl), category.SourceUrl }.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Macintosh; ARM64) DaylilyToolbox");
                req.Headers.TryAddWithoutValidation("Accept", "application/json,text/plain,*/*");
                using var resp = await Http.SendAsync(req, ct);
                var text = await resp.Content.ReadAsStringAsync(ct);
                if (!resp.IsSuccessStatusCode || string.IsNullOrWhiteSpace(text) ||
                    text.Contains("<html", StringComparison.OrdinalIgnoreCase)) continue;
                var items = Parse(text);
                if (items.Count > 0)
                {
                    _log($"已加载「{category.Name}」{items.Count} 条（{items.Count(x => x.IsDownloadable)} 个可下载）");
                    return items;
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { _log($"读取「{category.Name}」失败（{url}）：{ex.Message}"); }
        }
        _log($"「{category.Name}」清单暂不可用");
        return new List<FileItem>();
    }

    public static List<FileItem> Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return new List<FileItem>();
        try
        {
            using var doc = JsonDocument.Parse(text, new JsonDocumentOptions
            {
                AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip
            });
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Array) return ParseArray(root);
            if (root.ValueKind == JsonValueKind.Object)
            {
                foreach (var key in new[] { "files", "items", "drivers", "list", "data" })
                {
                    if (root.TryGetProperty(key, out var arr) && arr.ValueKind == JsonValueKind.Array)
                        return ParseArray(arr);
                }
                var single = ParseObject(root);
                if (single != null) return new List<FileItem> { single };
            }
        }
        catch (JsonException) { /* 尝试松散格式 */ }

        var loose = new List<FileItem>();
        foreach (Match m in Regex.Matches(text,
                     "\\{[^\\{\\}]*?\"name\"\\s*:\\s*\"(?<name>[^\"]+)\"[^\\{\\}]*?\"url\"\\s*:\\s*\"(?<url>[^\"]+)\"[^\\{\\}]*?\\}",
                     RegexOptions.IgnoreCase | RegexOptions.Singleline))
        {
            var name = Clean(m.Groups["name"].Value);
            var url = Clean(m.Groups["url"].Value);
            if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(url))
                loose.Add(Make(name, url));
        }
        if (loose.Count > 0) return loose;

        var kv = new List<FileItem>();
        string? curName = null, curUrl = null;
        foreach (var raw in Regex.Split(text, "\r\n|\r|\n"))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            var nm = Regex.Match(line, @"^\s*name\s*[:：]\s*(.+)\s*$", RegexOptions.IgnoreCase);
            if (nm.Success) curName = Clean(nm.Groups[1].Value);
            var um = Regex.Match(line, @"^\s*url\s*[:：]\s*(.+)\s*$", RegexOptions.IgnoreCase);
            if (um.Success) curUrl = Clean(um.Groups[1].Value);
            else if (line.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                     line.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) curUrl = Clean(line);
            if (!string.IsNullOrEmpty(curName) && !string.IsNullOrEmpty(curUrl))
            {
                kv.Add(Make(curName, curUrl));
                curName = null;
                curUrl = null;
            }
        }
        return kv;
    }

    private static List<FileItem> ParseArray(JsonElement array)
    {
        var result = new List<FileItem>();
        foreach (var el in array.EnumerateArray())
            if (el.ValueKind == JsonValueKind.Object && ParseObject(el) is { } item) result.Add(item);
        return result;
    }

    private static FileItem? ParseObject(JsonElement obj)
    {
        string? name = null, url = null;
        foreach (var n in new[] { "name", "Name", "filename", "fileName", "title" })
            if (obj.TryGetProperty(n, out var p) && p.ValueKind == JsonValueKind.String) { name = Clean(p.GetString()); break; }
        foreach (var u in new[] { "url", "Url", "link", "downloadUrl", "download" })
            if (obj.TryGetProperty(u, out var p) && p.ValueKind == JsonValueKind.String) { url = Clean(p.GetString()); break; }
        return string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url) ? null : Make(name, url);
    }

    private static string Clean(string? value)
        => string.IsNullOrWhiteSpace(value) ? "" : value.Trim().Trim('`', '"', '\'').Replace("`", "").Trim();

    private static FileItem Make(string name, string url)
        => new(name, url, !url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                          !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase));

    public static string SelfTest()
    {
        var sample = """
        {
          "version": 2,
          "files": [
            { "name": "--内核级ROOT管理器 ↓--", "url": "violettool.top" },
            { "name": "（4.1.3）SukiSU_40796.apk", "url": "https://wwauy.lanzouv.com/ixd5q3rt24ij" }
          ]
        }
        """;
        var items = Parse(sample);
        if (items.Count != 2 || items[0].IsDownloadable || !items[1].IsDownloadable ||
            items[1].Name != "（4.1.3）SukiSU_40796.apk")
            throw new InvalidOperationException("下载专区 JSON 清单解析自测失败");
        if (ToRawUrl("https://gitee.com/smartpaocai/smart-tool/blob/master/download/rootmanager.json") !=
            "https://gitee.com/smartpaocai/smart-tool/raw/master/download/rootmanager.json")
            throw new InvalidOperationException("Gitee raw 地址转换自测失败");
        var kv = Parse("name: 驱动A\nurl: https://example.com/a.exe\n");
        if (kv.Count != 1 || kv[0].Name != "驱动A") throw new InvalidOperationException("键值文本清单解析自测失败");
        return $"下载专区自测通过：{Categories.Length} 类云清单 / JSON / 分组标题 / 键值文本解析";
    }
}

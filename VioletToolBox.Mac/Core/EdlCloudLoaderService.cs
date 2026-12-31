using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using VioletToolBox.Mac.Tools;

namespace VioletToolBox.Mac.Core;

/// <summary>
/// EDL 云端加载器服务：移植自上游 MainWindow.EdlFlash.cs 的云端引导清单、
/// violettool.top 签名、缓存与下载解压逻辑（约 600 行）。
/// 使 Apple Silicon 版无需手工寻找 Firehose/Programmer，即可自动拉取 OPLUS/一加等引导。
/// </summary>
public sealed class EdlCloudLoaderService
{
    public const string CloudBaseUrl = "https://violettool.top/firehose/";
    private const string SignSecret = "g28q7yMH8dEEM07jA648Z6C9";
    private const string SignParam = "sign";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(25) };

    private static readonly string[] ManifestNames = { "manifest.php", "index.json", "loaders.json", "manifest.json" };
    private static readonly string[] LoaderExtensions = { ".mbn", ".bin", ".elf", ".melf", ".img", ".hex" };
    private static readonly string[] AuxiliaryMarkers =
        { "digest", "design", "sign", "sig", "multi_image", "sequencer", "xbl", "tme_config" };
    private static readonly char[] RandomChars = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789".ToCharArray();

    public sealed record CloudLoaderEntry(
        string DisplayName, string Brand, string Folder, string? File,
        string? DownloadUrl, string? Package, string? LoaderType,
        string? FirehoseProfile, string? AuthType, bool Enabled, int SortOrder)
    {
        public string Key => $"{Brand}/{Folder}";
    }

    private readonly Action<string> _log;
    public EdlCloudLoaderService(Action<string> log) => _log = log;

    public static string CacheRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache", "VioletToolBox", "edl-loaders");

    /// <summary>构造 violettool.top 受保护路径的签名 URL（与上游 RomDownload.BuildSignedUrl 一致）。</summary>
    public static string BuildSignedUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            !uri.Host.Equals("violettool.top", StringComparison.OrdinalIgnoreCase))
            return url;
        var path = uri.AbsolutePath;
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var randChars = new char[12];
        using (var rng = RandomNumberGenerator.Create())
        {
            var bytes = new byte[12];
            rng.GetBytes(bytes);
            for (int i = 0; i < 12; i++) randChars[i] = RandomChars[bytes[i] % RandomChars.Length];
        }
        var rand = new string(randChars);
        var raw = $"{path}-{timestamp}-{rand}-0-{SignSecret}";
        string md5;
        using (var md5Alg = MD5.Create())
            md5 = Convert.ToHexString(md5Alg.ComputeHash(Encoding.UTF8.GetBytes(raw))).ToLowerInvariant();
        return $"{uri.Scheme}://{uri.Host}{path}?{SignParam}={timestamp}-{rand}-0-{md5}";
    }

    public static List<CloudLoaderEntry> ParseManifest(string json)
    {
        var entries = new List<CloudLoaderEntry>();
        if (string.IsNullOrWhiteSpace(json)) return entries;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            JsonElement array = default;
            if (root.ValueKind == JsonValueKind.Array) array = root;
            else if (root.ValueKind == JsonValueKind.Object)
            {
                var found = false;
                foreach (var key in new[] { "loaders", "items", "folders" })
                    if (root.TryGetProperty(key, out var a) && a.ValueKind == JsonValueKind.Array)
                    { array = a; found = true; break; }
                if (!found) return entries;
            }
            else return entries;

            foreach (var item in array.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    var folder = item.GetString();
                    if (!string.IsNullOrWhiteSpace(folder))
                        entries.Add(new CloudLoaderEntry(folder, "oneplus", folder, null, null, null, null, null, null, true, 0));
                    continue;
                }
                if (item.ValueKind != JsonValueKind.Object) continue;
                string? S(params string[] keys)
                {
                    foreach (var k in keys)
                        if (item.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String)
                            return v.GetString();
                    return null;
                }
                int? I(params string[] keys)
                {
                    foreach (var k in keys)
                        if (item.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n))
                            return n;
                    return null;
                }
                bool? B(params string[] keys)
                {
                    foreach (var k in keys)
                        if (item.TryGetProperty(k, out var v) && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False))
                            return v.GetBoolean();
                    return null;
                }
                var display = S("displayName", "name", "title");
                var folderName = S("folder", "folderName", "name");
                var file = S("file", "zip", "zipFile", "fileName");
                var url = S("url", "downloadUrl");
                var brand = S("brand", "brandName") ?? "oneplus";
                var package = S("package", "packageType", "type");
                var loaderType = S("loaderType", "loader_type");
                var profile = S("firehoseProfile", "firehose_profile");
                var authType = S("authType", "auth_type");
                var enabled = B("enabled") ?? true;
                var order = I("order", "sort", "sortOrder") ?? 0;
                if (string.IsNullOrWhiteSpace(folderName)) continue;
                entries.Add(new CloudLoaderEntry(
                    display ?? folderName, brand, folderName, file, url, package,
                    loaderType, profile, authType, enabled, order));
            }
        }
        catch (JsonException) { }
        return entries;
    }

    public async Task<List<CloudLoaderEntry>> FetchManifestAsync(CancellationToken ct = default)
    {
        foreach (var name in ManifestNames)
        {
            ct.ThrowIfCancellationRequested();
            var url = BuildSignedUrl(new Uri(new Uri(CloudBaseUrl), name).ToString());
            try
            {
                using var r = await Http.GetAsync(url, ct);
                if (!r.IsSuccessStatusCode) continue;
                var body = await r.Content.ReadAsStringAsync(ct);
                var entries = ParseManifest(body);
                if (entries.Count > 0)
                {
                    _log($"云端引导清单加载成功：{entries.Count} 项（{name}）");
                    return entries.OrderBy(e => e.SortOrder).ThenBy(e => e.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
                }
            }
            catch (Exception ex) { _log($"读取 {name} 失败：{ex.Message}"); }
        }
        throw new InvalidOperationException("无法从 violettool.top/firehose 获取云端引导清单（请检查网络或服务端状态）");
    }

    public static string ResolveDownloadUrl(CloudLoaderEntry entry)
    {
        if (!string.IsNullOrWhiteSpace(entry.DownloadUrl)) return BuildSignedUrl(entry.DownloadUrl!);
        var fileName = string.IsNullOrWhiteSpace(entry.File) ? entry.Folder + ".zip" : entry.File!.Trim();
        var segments = new[] { entry.Brand, entry.Folder, fileName }
            .Select(s => Uri.EscapeDataString((s ?? "").Trim('/')));
        return BuildSignedUrl("https://violettool.top/firehose/" + string.Join("/", segments));
    }

    public string EntryCacheDir(CloudLoaderEntry entry)
        => Path.Combine(CacheRoot, Sanitize(entry.Brand), Sanitize(entry.Folder));

    private static string Sanitize(string name)
        => new string(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray()).Trim();

    private static bool IsAuxiliaryFile(string file)
    {
        var name = Path.GetFileNameWithoutExtension(file);
        return AuxiliaryMarkers.Any(m => name.Contains(m, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 查找缓存目录中可用的 Firehose/Programmer 文件：按上游 FindEdlCloudFirehoseFile 规则
    /// 排除 digest/sign/sig 等辅助文件，优先 prog_firehose、firehose、.melf、.elf。
    /// </summary>
    public static List<string> FindLoaderFiles(string directory)
    {
        if (!Directory.Exists(directory)) return new List<string>();
        var all = Directory.GetFiles(directory, "*.*", SearchOption.AllDirectories)
            .Where(f => LoaderExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
            .ToList();
        var primary = all.Where(f => !IsAuxiliaryFile(f))
            .OrderByDescending(f => Path.GetFileName(f).Contains("prog_firehose", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(f => Path.GetFileName(f).Contains("firehose", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(f => Path.GetExtension(f).Equals(".melf", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(f => Path.GetExtension(f).Equals(".elf", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(f => new FileInfo(f).Length)
            .ToList();
        return primary.Count > 0 ? primary : all;
    }

    /// <summary>下载并解压云端引导包；返回解压后候选 Loader 路径列表。</summary>
    public async Task<List<string>> DownloadAndExtractAsync(CloudLoaderEntry entry,
        IProgress<(double Percent, string Status)>? progress = null, CancellationToken ct = default)
    {
        var dir = EntryCacheDir(entry);
        var cached = FindLoaderFiles(dir);
        if (cached.Count > 0)
        {
            _log($"使用缓存引导：{dir}");
            return cached;
        }
        Directory.CreateDirectory(dir);
        var url = ResolveDownloadUrl(entry);
        var archive = Path.Combine(dir, "loader.zip");
        _log($"下载云端引导：{entry.DisplayName}");
        progress?.Report((0, $"下载 {entry.DisplayName}"));
        var dl = new ResumableDownloadService(_log);
        var res = await dl.DownloadAsync(new ResumableDownloadService.DownloadOptions(url, dir, "loader.zip", 8),
            p => progress?.Report((p.Percentage, p.Speed)), ct);
        if (!res.Succeeded || !File.Exists(archive))
            throw new InvalidOperationException($"引导下载失败：{res.Message}");

        var sevenZip = ToolResolver.FindInPath("7z")
                       ?? throw new FileNotFoundException("解压引导包需要 7z，请执行 brew install sevenzip");
        progress?.Report((100, "解压引导包"));
        var psi = new ProcessStartInfo(sevenZip, $"x -y -o\"{dir}\" \"{archive}\"")
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 7z");
        var outTask = proc.StandardOutput.ReadToEndAsync(ct);
        var errTask = proc.StandardError.ReadToEndAsync(ct);
        await Task.WhenAll(outTask, errTask);
        await proc.WaitForExitAsync(ct);
        var o = outTask.Result;
        var e = errTask.Result;
        if (proc.ExitCode != 0) throw new InvalidOperationException($"引导解压失败：{(o + "\n" + e).Trim()}");
        try { File.Delete(archive); } catch { /* 保留解压文件即可 */ }

        var files = FindLoaderFiles(dir);
        if (files.Count == 0) throw new InvalidOperationException("引导包解压后未找到 .mbn/.bin/.elf 引导文件");
        _log($"引导就绪：{files.Count} 个候选文件，首选 {Path.GetFileName(files[0])}");
        return files;
    }

    public static string SelfTest()
    {
        var signed = BuildSignedUrl("https://violettool.top/firehose/manifest.php");
        if (!signed.Contains("?sign=", StringComparison.Ordinal) ||
            !signed.Contains("-0-", StringComparison.Ordinal))
            throw new InvalidOperationException("云端签名 URL 自测失败");
        if (BuildSignedUrl("https://example.com/a") != "https://example.com/a")
            throw new InvalidOperationException("非本站 URL 不应被签名");
        const string sample = "[{\"name\":\"[熔断]OPLUS_8Gen3\",\"brand\":\"oneplus\",\"folder\":\"[熔断]OnePlus_8Gen3\",\"file\":\"oplus_firehose_8gen3.zip\",\"order\":1}," +
                              "{\"name\":\"Fallback\",\"folder\":\"fallback\",\"enabled\":false}]";
        var entries = ParseManifest(sample);
        if (entries.Count != 2 || entries[0].Brand != "oneplus" || entries[0].SortOrder != 1 || entries[1].Enabled)
            throw new InvalidOperationException("云端清单解析自测失败");
        var url = ResolveDownloadUrl(entries[0]);
        if (!url.Contains("firehose/oneplus/", StringComparison.Ordinal) || !url.Contains("?sign="))
            throw new InvalidOperationException("云端下载 URL 构造自测失败");
        var tmp = Path.Combine(Path.GetTempPath(), "vt_edl_loader_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        try
        {
            File.WriteAllText(Path.Combine(tmp, "OPPO_8Gen3_Sign.bin"), "sign");
            File.WriteAllText(Path.Combine(tmp, "OPPO_8Gen3_Digest.elf"), "digest");
            File.WriteAllText(Path.Combine(tmp, "OPPO_SM8650_Chimera.melf"), "main");
            var found = FindLoaderFiles(tmp);
            if (found.Count != 1 || Path.GetFileName(found[0]) != "OPPO_SM8650_Chimera.melf")
                throw new InvalidOperationException("主引导/辅助文件筛选自测失败");
        }
        finally { Directory.Delete(tmp, true); }
        return "EDL 云端引导自测通过：签名 URL/清单解析/下载 URL/主引导筛选";
    }
}

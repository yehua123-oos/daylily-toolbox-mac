using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using VioletToolBox.Mac.Tools;

namespace VioletToolBox.Mac.Core;

/// <summary>
/// 备份助手服务：移植自上游 MainWindow.BackupAssistant.cs（1,762 行）。
/// 覆盖 ADB 设备检测、相机照片与多目录视频扫描、按勾选批量 pull 备份、
/// 联系人 content provider 查询 -> VCF 导出与 VCF 推送恢复。
/// </summary>
public sealed class BackupAssistantService
{
    private const string PhonePhotoPath = "/sdcard/DCIM/Camera/";
    private static readonly string[] PhoneVideoPaths =
    {
        "/sdcard/DCIM/Camera/",
        "/sdcard/Movies/",
        "/sdcard/Videos/",
        "/sdcard/Pictures/Screenshots/",
        "/sdcard/Movies/ScreenRecord/",
        "/sdcard/Download/"
    };

    private static readonly string[] PhotoExts = { ".jpg", ".jpeg", ".png" };
    private static readonly string[] VideoExts = { ".mp4", ".avi", ".mov", ".mkv", ".3gp", ".webm" };

    private readonly Action<string> _log;
    public BackupAssistantService(Action<string> log) => _log = log;

    private static string Prefix(string serial) => string.IsNullOrWhiteSpace(serial) ? "" : $"-s {serial.Trim()} ";

    private async Task<(int ExitCode, string Output)> RunAdbAsync(string args, string serial = "", CancellationToken ct = default, bool quiet = false)
    {
        var adb = ToolResolver.FindInPath("adb")
                  ?? throw new FileNotFoundException("未找到 adb，请执行 brew install android-platform-tools");
        var fullArgs = Prefix(serial) + args;
        var psi = new ProcessStartInfo(adb, fullArgs)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 adb");
        var outTask = proc.StandardOutput.ReadToEndAsync(ct);
        var errTask = proc.StandardError.ReadToEndAsync(ct);
        await Task.WhenAll(outTask, errTask);
        await proc.WaitForExitAsync(ct);
        var o = outTask.Result;
        var e = errTask.Result;
        if (!quiet) _log($"$ adb {fullArgs}\n{(o + "\n" + e).Trim()}");
        return (proc.ExitCode, (o + "\n" + e).Trim());
    }

    // ---------- 纯解析函数（供自测） ----------

    public static List<string> ParseAdbDevices(string output)
        => (output ?? "")
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Where(l => l.Contains("\tdevice") && !l.StartsWith("List", StringComparison.OrdinalIgnoreCase))
            .Select(l => l.Split('\t')[0].Trim())
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .ToList();

    public static bool IsPhotoFile(string name)
        => !string.IsNullOrWhiteSpace(name) &&
           !name.Equals("Raw", StringComparison.OrdinalIgnoreCase) &&
           PhotoExts.Any(ext => name.EndsWith(ext, StringComparison.OrdinalIgnoreCase));

    public static bool IsVideoFile(string name)
        => !string.IsNullOrWhiteSpace(name) &&
           VideoExts.Any(ext => name.EndsWith(ext, StringComparison.OrdinalIgnoreCase));

    public static List<string> ParseDirectoryListing(string output, Func<string, bool> predicate)
        => (output ?? "")
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(predicate)
            .ToList();

    public static List<(string Name, string Phone)> ParseContactQueryOutput(string output)
    {
        var result = new List<(string, string)>();
        // Android content query 输出可能是 "Row: 0 display_name=张三 data1=138..."（空格分隔），
        // 也可能是 "display_name=张三, data1=138..."（逗号分隔），且姓名本身可含空格。
        // 以所有 "key=" 位置为边界切分，避免把后续列吞进 display_name。
        var keyPattern = new System.Text.RegularExpressions.Regex(
            @"(?<![A-Za-z0-9_.])(?<key>[A-Za-z0-9_.]+)=");
        foreach (var raw in (output ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.Trim();
            var keys = keyPattern.Matches(line);
            if (keys.Count == 0) continue;
            string? name = null, phone = null;
            for (int i = 0; i < keys.Count; i++)
            {
                var key = keys[i].Groups["key"].Value;
                if (key != "display_name" && key != "data1") continue;
                var start = keys[i].Index + keys[i].Length;
                var end = i + 1 < keys.Count ? keys[i + 1].Index : line.Length;
                var value = line[start..end].Trim().TrimEnd(',').Trim();
                if (key == "display_name") name = value;
                else phone = value;
            }
            if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(phone))
                result.Add((name, phone));
        }
        return result;
    }

    /// <summary>vCard 3.0 文本转义，避免姓名中的逗号/分号/换行破坏字段结构。</summary>
    private static string EscapeVcf(string value)
        => (value ?? "").Replace("\\", "\\\\")
            .Replace("\r\n", "\\n").Replace("\n", "\\n").Replace("\r", "\\n")
            .Replace(",", "\\,").Replace(";", "\\;");

    public static string BuildVcf(IEnumerable<(string Name, string Phone)> contacts)
    {
        var sb = new StringBuilder();
        foreach (var (name, phone) in contacts)
        {
            sb.AppendLine("BEGIN:VCARD");
            sb.AppendLine("VERSION:3.0");
            sb.AppendLine($"FN:{EscapeVcf(name)}");
            sb.AppendLine($"TEL:{EscapeVcf(phone)}");
            sb.AppendLine("END:VCARD");
        }
        return sb.ToString();
    }

    public static int ParseVcfContacts(string vcfPath)
        => File.Exists(vcfPath)
            ? File.ReadLines(vcfPath, Encoding.UTF8).Count(l => l.StartsWith("FN:", StringComparison.Ordinal))
            : 0;

    // ---------- 设备与文件扫描 ----------

    public async Task<List<string>> GetConnectedDeviceIdsAsync(CancellationToken ct = default)
    {
        var r = await RunAdbAsync("devices", "", ct, quiet: true);
        return ParseAdbDevices(r.Output);
    }

    public async Task<List<string>> ListPhotosAsync(string serial = "", CancellationToken ct = default)
    {
        var r = await RunAdbAsync($"shell ls {PhonePhotoPath}", serial, ct, quiet: true);
        return ParseDirectoryListing(r.Output, IsPhotoFile)
            .Select(name => PhonePhotoPath + name)
            .ToList();
    }

    public async Task<List<string>> ListVideosAsync(string serial = "", CancellationToken ct = default)
    {
        var all = new List<string>();
        foreach (var dir in PhoneVideoPaths)
        {
            ct.ThrowIfCancellationRequested();
            var r = await RunAdbAsync($"shell ls {dir}", serial, ct, quiet: true);
            if (r.ExitCode != 0 || r.Output.Contains("No such file", StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var name in ParseDirectoryListing(r.Output, IsVideoFile))
                all.Add(dir + name);
        }
        return all.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<(int Success, List<string> Failed)> BackupFilesAsync(
        IReadOnlyList<string> devicePaths, string saveDir, string serial = "",
        IProgress<(int Done, int Total, string File)>? progress = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(saveDir);
        var failed = new List<string>();
        int success = 0;
        for (int i = 0; i < devicePaths.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var remote = devicePaths[i];
            var fileName = Path.GetFileName(remote);
            var local = Path.Combine(saveDir, fileName);
            try
            {
                var r = await RunAdbAsync($"pull \"{remote}\" \"{local}\"", serial, ct, quiet: true);
                if (r.ExitCode == 0 && File.Exists(local))
                {
                    success++;
                    _log($"备份成功：{fileName}");
                }
                else
                {
                    failed.Add(fileName);
                    _log($"备份失败：{fileName} - {r.Output}");
                }
            }
            catch (Exception ex)
            {
                failed.Add(fileName);
                _log($"备份异常：{fileName} - {ex.Message}");
            }
            progress?.Report((i + 1, devicePaths.Count, fileName));
        }
        _log($"备份完成：成功 {success}，失败 {failed.Count} → {saveDir}");
        return (success, failed);
    }

    // ---------- 联系人 ----------

    public async Task<int> ExportContactsAsync(string localVcfPath, string serial = "", CancellationToken ct = default)
    {
        const string uri = "content://com.android.contacts/data/phones";
        var r = await RunAdbAsync($"shell content query --uri {uri} --projection display_name:data1", serial, ct, quiet: true);
        var contacts = ParseContactQueryOutput(r.Output);
        if (contacts.Count == 0)
        {
            _log("未从设备读取到联系人数据（content query 返回为空或权限不足）");
            return 0;
        }
        var dir = Path.GetDirectoryName(localVcfPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(localVcfPath, BuildVcf(contacts), new UTF8Encoding(false));
        _log($"通讯录导出成功：{contacts.Count} 个联系人 → {localVcfPath}");
        return contacts.Count;
    }

    public async Task<bool> UploadVcfToPhoneAsync(string localVcfPath, string serial = "", CancellationToken ct = default)
    {
        if (!File.Exists(localVcfPath)) throw new FileNotFoundException("VCF 文件不存在", localVcfPath);
        var fileName = Path.GetFileName(localVcfPath);
        var r = await RunAdbAsync($"push \"{localVcfPath}\" \"/sdcard/{fileName}\"", serial, ct, quiet: true);
        var ok = r.ExitCode == 0 && !r.Output.Contains("error", StringComparison.OrdinalIgnoreCase) &&
                 !r.Output.Contains("failed", StringComparison.OrdinalIgnoreCase);
        _log(ok ? $"已上传通讯录到手机 /sdcard/{fileName}（请在系统「联系人」中导入）"
                : $"上传通讯录失败：{r.Output}");
        return ok;
    }

    public static string SelfTest()
    {
        var devices = ParseAdbDevices("List of devices attached\ndeadbeef\tdevice\nemulator-5554\toffline\n");
        var photos = ParseDirectoryListing("IMG_001.jpg\nRaw\nIMG_002.JPEG\nshot.png\nthumb.txt\n", IsPhotoFile);
        var videos = ParseDirectoryListing("vid.mp4\nclip.3gp\nraw.bin\n", IsVideoFile);
        var contacts = ParseContactQueryOutput("Row: 0 display_name=张三, data1=13800138000, data2=1\nRow: 1 display_name=李四, data1=13900139000\n");
        var spaceContacts = ParseContactQueryOutput("Row: 0 data1=13800138000 display_name=张三\nRow: 1 display_name=John Smith data1=13900139000\n");
        var vcf = BuildVcf(contacts);
        if (devices.Count != 1 || devices[0] != "deadbeef") throw new InvalidOperationException("ADB 设备解析自测失败");
        if (photos.Count != 3 || videos.Count != 2) throw new InvalidOperationException("照片/视频筛选自测失败");
        if (contacts.Count != 2 || contacts[0].Name != "张三" || contacts[0].Phone != "13800138000")
            throw new InvalidOperationException("联系人查询解析自测失败");
        if (spaceContacts.Count != 2 || spaceContacts[0].Name != "张三" || spaceContacts[0].Phone != "13800138000" ||
            spaceContacts[1].Name != "John Smith" || spaceContacts[1].Phone != "13900139000")
            throw new InvalidOperationException("空格分隔联系人查询解析自测失败");
        if (!vcf.Contains("FN:李四") || !vcf.Contains("TEL:13900139000"))
            throw new InvalidOperationException("VCF 生成自测失败");
        if (!BuildVcf(new[] { ("张,三;测试", "13800138000") }).Contains(@"FN:张\,三\;测试"))
            throw new InvalidOperationException("VCF 特殊字符转义自测失败");
        return "备份助手自测通过：ADB 设备/照片视频筛选/联系人查询（空格与逗号分隔）/VCF 生成";
    }
}

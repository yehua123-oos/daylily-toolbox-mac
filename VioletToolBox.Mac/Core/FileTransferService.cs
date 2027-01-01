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
/// 文件传输服务：移植自上游 MainWindow.xaml.cs 的「文件传输 / SystemZone」模块。
/// 支持 ADB 目录浏览（find + stat）、Root 模式 su 上下文与 staging 中转、
/// 批量 push/pull、新建文件夹/文件、重命名与删除。
/// </summary>
public sealed class FileTransferService
{
    public sealed record FileItem(string Name, string FullPath, long ModifiedEpoch, int Mode, bool IsDirectory, long Size)
    {
        public string SizeText => IsDirectory ? "<DIR>" : FormatSize(Size);
        public string TimeText => IsDirectory ? "" : FormatTime(ModifiedEpoch);
    }

    public sealed record BatchTransferResult(int Success, int Failed, IReadOnlyList<string> FailedNames)
    {
        public int Total => Success + Failed;
    }

    public const string StagingDirectory = "/data/local/tmp";

    private readonly Action<string> _log;
    private bool? _toyboxAvailable;
    public FileTransferService(Action<string> log) => _log = log;

    private static string Prefix(string serial) => string.IsNullOrWhiteSpace(serial) ? "" : $"-s {serial.Trim()} ";

    /// <summary>与上游一致的 Android shell 单引号转义。</summary>
    public static string QuoteAndroidShellArgument(string value)
        => "'" + (value ?? "").Replace("'", "'\\''") + "'";

    public static string CombineRemote(string dir, string name)
        => (dir.EndsWith('/') ? dir : dir + "/") + name.TrimStart('/');

    public static string ParentRemote(string path)
    {
        var trimmed = (path ?? "/").TrimEnd('/');
        var idx = trimmed.LastIndexOf('/');
        return idx <= 0 ? "/" : trimmed[..idx];
    }

    public static string FormatSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024):F1} MB";
        return $"{bytes / (1024.0 * 1024 * 1024):F2} GB";
    }

    public static string FormatTime(long epoch)
    {
        try
        {
            return DateTimeOffset.FromUnixTimeSeconds(epoch).LocalDateTime.ToString("yyyy-MM-dd HH:mm");
        }
        catch { return ""; }
    }

    /// <summary>
    /// 解析 find -exec stat -c '%n|%Y|%f|%s' 输出；同时兼容上游 3 段格式 '%n|%Y|%f'。
    /// </summary>
    public static bool TryParseFileDetail(string line, out FileItem item)
    {
        item = null!;
        var parts = (line ?? "").Split('|');
        if (parts.Length < 3 || parts.Length > 4) return false;
        var fullPath = parts[0];
        if (string.IsNullOrWhiteSpace(fullPath)) return false;
        if (!long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var epoch)) return false;
        if (!int.TryParse(parts[2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var mode)) return false;
        long size = 0;
        if (parts.Length == 4 && !long.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out size)) return false;

        var trimmed = fullPath.TrimEnd('/');
        var idx = trimmed.LastIndexOf('/');
        var name = idx >= 0 ? trimmed[(idx + 1)..] : trimmed;
        if (string.IsNullOrWhiteSpace(name)) return false;

        item = new FileItem(name, fullPath, epoch, mode, (mode & 0xF000) == 0x4000, size);
        return true;
    }

    private readonly Dictionary<string, bool> _nativeRootCache = new(StringComparer.OrdinalIgnoreCase);

    private async Task<bool> HasNativeRootAsync(string serial, CancellationToken ct)
    {
        var key = serial ?? "";
        if (_nativeRootCache.TryGetValue(key, out var cached)) return cached;
        var adb = ToolResolver.FindInPath("adb")
                  ?? throw new FileNotFoundException("未找到 adb，请执行 brew install android-platform-tools");
        var psi = new ProcessStartInfo(adb, $"{Prefix(serial)}shell id")
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
        };
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 adb");
        var o = await proc.StandardOutput.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct);
        bool root = Regex.IsMatch(o, @"\buid=0\b", RegexOptions.IgnoreCase);
        _nativeRootCache[key] = root;
        return root;
    }

    private async Task<(int ExitCode, string StdOut, string StdErr)> RunShellAsync(
        string shellCommand, bool rootMode, string serial = "", CancellationToken ct = default, bool quiet = false)
    {
        var adb = ToolResolver.FindInPath("adb")
                  ?? throw new FileNotFoundException("未找到 adb，请执行 brew install android-platform-tools");
        bool needSu = rootMode && !await HasNativeRootAsync(serial, ct);
        if (needSu)
        {
            var suCheck = await RunAdbAsync("shell command -v su", serial, ct, quiet: true);
            if (suCheck.ExitCode != 0 || string.IsNullOrWhiteSpace(suCheck.Output))
            {
                needSu = false;
                _log("设备 Shell 非 root 且未提供 su，按普通 Shell 权限执行");
            }
        }
        var cmd = needSu
            ? $"shell su -c {QuoteAndroidShellArgument(shellCommand)}"
            : $"shell {shellCommand}";
        var fullArgs = Prefix(serial) + cmd;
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
        return (proc.ExitCode, o, e);
    }

    /// <summary>
    /// Skyward Recovery 等定制 Recovery 会将 /system/bin/rm、mkdir 替换为仅接受自身子命令的 CLI，
    /// 而 toybox 多调用二进制仍提供标准 POSIX 语义；探测到 toybox 时统一加前缀。
    /// </summary>
    private async Task<string> CoreUtilsPrefixAsync(bool rootMode, string serial, CancellationToken ct)
    {
        if (_toyboxAvailable is null)
        {
            var r = await RunShellAsync("command -v toybox 2>/dev/null", rootMode, serial, ct, quiet: true);
            _toyboxAvailable = r.ExitCode == 0 && !string.IsNullOrWhiteSpace(r.StdOut.Trim());
        }
        return _toyboxAvailable == true ? "toybox " : "";
    }

    private async Task<(int ExitCode, string Output)> RunAdbAsync(string args, string serial = "", CancellationToken ct = default, bool quiet = true)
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
        var output = (o + "\n" + e).Trim();
        if (!quiet) _log($"$ adb {fullArgs}\n{output}");
        return (proc.ExitCode, output);
    }

    private static string StagingPath() => $"{StagingDirectory}/violet-systemzone-{Guid.NewGuid():N}";

    public async Task<List<FileItem>> ListDirectoryAsync(string path, bool rootMode = false,
        string serial = "", CancellationToken ct = default)
    {
        var normalized = path.EndsWith('/') ? path : path + "/";
        var find = $"find {QuoteAndroidShellArgument(normalized)} -mindepth 1 -maxdepth 1 -exec stat -c '%n|%Y|%f|%s' {{}} \\;";
        var r = await RunShellAsync(find, rootMode, serial, ct, quiet: true);
        if (r.ExitCode != 0)
        {
            _log($"读取目录失败（exit={r.ExitCode}）：{r.StdErr.Trim()}");
            return new List<FileItem>();
        }
        // find/stat 对个别无权限项输出到 stderr 但仍返回 0，不应导致整页目录为空
        if (!string.IsNullOrWhiteSpace(r.StdErr))
            _log($"读取目录时出现非致命警告：{r.StdErr.Trim()}");
        var items = new List<FileItem>();
        foreach (var line in r.StdOut.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (TryParseFileDetail(line.Trim(), out var item)) items.Add(item);
        }
        return items.OrderByDescending(i => i.IsDirectory).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<BatchTransferResult> PushFilesAsync(IEnumerable<string> localPaths, string remoteDir,
        bool rootMode = false, string serial = "", CancellationToken ct = default)
    {
        var files = localPaths.Where(File.Exists).ToList();
        var failed = new List<string>();
        int success = 0;
        foreach (var local in files)
        {
            ct.ThrowIfCancellationRequested();
            var name = Path.GetFileName(local);
            var remote = CombineRemote(remoteDir, name);
            _log($"传入 [{success + failed.Count + 1}/{files.Count}]：{local} → {remote}");
            try
            {
                if (!rootMode)
                {
                    var r = await RunAdbAsync($"push \"{local}\" \"{remote}\"", serial, ct);
                    if (r.ExitCode != 0) throw new InvalidOperationException(r.Output);
                }
                else
                {
                    var staging = StagingPath();
                    try
                    {
                        var p = await RunAdbAsync($"push \"{local}\" \"{staging}\"", serial, ct);
                        if (p.ExitCode != 0) throw new InvalidOperationException(p.Output);
                        var pfx = await CoreUtilsPrefixAsync(true, serial, ct);
                        var c = await RunShellAsync($"{pfx}cp -f -- {QuoteAndroidShellArgument(staging)} {QuoteAndroidShellArgument(remote)}",
                            true, serial, ct);
                        if (c.ExitCode != 0 || !string.IsNullOrWhiteSpace(c.StdErr))
                            throw new InvalidOperationException(c.StdErr.Trim());
                    }
                    finally
                    {
                        var pfx = await CoreUtilsPrefixAsync(true, serial, ct);
                        await RunShellAsync($"{pfx}rm -f -- {QuoteAndroidShellArgument(staging)}", true, serial, ct, quiet: true);
                    }
                }
                success++;
                _log($"传入成功：{name}");
            }
            catch (Exception ex)
            {
                failed.Add(name);
                _log($"传入失败：{name} - {ex.Message}");
            }
        }
        _log($"传入完成：成功 {success}，失败 {failed.Count}");
        return new BatchTransferResult(success, failed.Count, failed);
    }

    public async Task<BatchTransferResult> PullFilesAsync(IEnumerable<FileItem> items, string localDir,
        bool rootMode = false, string serial = "", CancellationToken ct = default)
    {
        Directory.CreateDirectory(localDir);
        var list = items.ToList();
        var failed = new List<string>();
        int success = 0;
        foreach (var item in list)
        {
            ct.ThrowIfCancellationRequested();
            var local = Path.Combine(localDir, item.Name);
            _log($"传出 [{success + failed.Count + 1}/{list.Count}]：{item.FullPath} → {local}");
            try
            {
                if (!rootMode)
                {
                    var r = await RunAdbAsync($"pull \"{item.FullPath}\" \"{local}\"", serial, ct);
                    if (r.ExitCode != 0) throw new InvalidOperationException(r.Output);
                }
                else
                {
                    var staging = StagingPath();
                    try
                    {
                        var pfx = await CoreUtilsPrefixAsync(true, serial, ct);
                        var c = await RunShellAsync(
                            $"{pfx}cp -f -- {QuoteAndroidShellArgument(item.FullPath)} {QuoteAndroidShellArgument(staging)} && " +
                            $"{pfx}chmod 0644 -- {QuoteAndroidShellArgument(staging)}", true, serial, ct);
                        if (c.ExitCode != 0 || !string.IsNullOrWhiteSpace(c.StdErr))
                            throw new InvalidOperationException(c.StdErr.Trim());
                        var p = await RunAdbAsync($"pull \"{staging}\" \"{local}\"", serial, ct);
                        if (p.ExitCode != 0) throw new InvalidOperationException(p.Output);
                    }
                    finally
                    {
                        var pfx = await CoreUtilsPrefixAsync(true, serial, ct);
                        await RunShellAsync($"{pfx}rm -f -- {QuoteAndroidShellArgument(staging)}", true, serial, ct, quiet: true);
                    }
                }
                success++;
                _log($"传出成功：{item.Name}");
            }
            catch (Exception ex)
            {
                failed.Add(item.Name);
                _log($"传出失败：{item.Name} - {ex.Message}");
            }
        }
        _log($"传出完成：成功 {success}，失败 {failed.Count}");
        return new BatchTransferResult(success, failed.Count, failed);
    }

    public async Task<bool> CreateEntryAsync(string remoteDir, string name, bool isDirectory,
        bool rootMode = false, string serial = "", CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Contains('/') || name.Contains('\\')) return false;
        var remote = CombineRemote(remoteDir, name.Trim());
        var pfx = await CoreUtilsPrefixAsync(rootMode, serial, ct);
        var cmd = isDirectory ? $"{pfx}mkdir {QuoteAndroidShellArgument(remote)}" : $"{pfx}touch {QuoteAndroidShellArgument(remote)}";
        var r = await RunShellAsync(cmd, rootMode, serial, ct);
        var ok = r.ExitCode == 0 && string.IsNullOrWhiteSpace(r.StdErr);
        _log(ok ? $"已创建{(isDirectory ? "文件夹" : "文件")}：{remote}" : $"创建失败：{r.StdErr.Trim()}");
        return ok;
    }

    public async Task<bool> RenameEntryAsync(string oldPath, string newName,
        bool rootMode = false, string serial = "", CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(newName) || newName.Contains('/') || newName.Contains('\\')) return false;
        var newPath = CombineRemote(ParentRemote(oldPath), newName.Trim());
        const string existsMarker = "__VIOLET_EXISTS__";
        var cmd = $"if [ -e {QuoteAndroidShellArgument(newPath)} ]; then echo {existsMarker}; " +
                  $"else mv {QuoteAndroidShellArgument(oldPath)} {QuoteAndroidShellArgument(newPath)}; fi";
        var r = await RunShellAsync(cmd, rootMode, serial, ct);
        var ok = r.ExitCode == 0 && !r.StdOut.Contains(existsMarker, StringComparison.Ordinal) && string.IsNullOrWhiteSpace(r.StdErr);
        _log(ok ? $"重命名成功：{oldPath} → {newName}" : $"重命名失败：{r.StdErr.Trim()}");
        return ok;
    }

    public async Task<int> DeleteEntriesAsync(IEnumerable<FileItem> items,
        bool rootMode = false, string serial = "", CancellationToken ct = default)
    {
        int deleted = 0;
        var pfx = await CoreUtilsPrefixAsync(rootMode, serial, ct);
        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();
            var cmd = item.IsDirectory
                ? $"{pfx}rm -rf -- {QuoteAndroidShellArgument(item.FullPath)}"
                : $"{pfx}rm -f -- {QuoteAndroidShellArgument(item.FullPath)}";
            var r = await RunShellAsync(cmd, rootMode, serial, ct);
            if (r.ExitCode == 0 && string.IsNullOrWhiteSpace(r.StdErr)) deleted++;
            else _log($"删除失败：{item.Name} - {r.StdErr.Trim()}");
        }
        _log($"删除完成：{deleted}/{items.Count()}");
        return deleted;
    }

    public static string SelfTest()
    {
        var line = TryParseFileDetail("/sdcard/DCIM/Camera/IMG_001.jpg|1735536000|81a4|204800", out var file);
        var dirOk = TryParseFileDetail("/sdcard/Download|1735536000|41ed|4096", out var dir);
        var legacyOk = TryParseFileDetail("/sdcard/a.txt|1735536000|81a4", out var legacy);
        if (!line || file!.Name != "IMG_001.jpg" || file.IsDirectory || file.Size != 204800)
            throw new InvalidOperationException("文件详情解析自测失败");
        if (!dirOk || !dir!.IsDirectory || !legacyOk || legacy!.Name != "a.txt")
            throw new InvalidOperationException("目录/旧格式解析自测失败");
        if (QuoteAndroidShellArgument("/sdcard/a'b") != "'/sdcard/a'\\''b'")
            throw new InvalidOperationException("Android shell 转义自测失败");
        if (CombineRemote("/sdcard", "a.apk") != "/sdcard/a.apk" || ParentRemote("/sdcard/Download/a") != "/sdcard/Download")
            throw new InvalidOperationException("远程路径组合自测失败");
        if (FormatSize(204800) != "200.0 KB") throw new InvalidOperationException("大小格式化自测失败");
        return "文件传输自测通过：stat 解析/shell 转义/路径组合/大小格式化";
    }
}

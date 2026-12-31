using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using VioletToolBox.Mac.Tools;

namespace VioletToolBox.Mac.Core;

/// <summary>
/// 应用管理服务：移植自上游 MainWindow.xaml.cs 的「应用管理」页与「安装 APK」逻辑。
/// 覆盖包列表读取、aapt 应用名/版本解析、卸载、冻结/解冻、清除数据、APK 提取与安装、
/// 系统更新冻结/恢复。所有设备操作均通过 macOS 原生 adb 执行。
/// </summary>
public sealed class AppManagementService
{
    public sealed class AppPackageItem : INotifyPropertyChanged
    {
        private bool _isSelected;
        private string _packageName = "";
        private string _appName = "";
        private string _version = "";

        public bool IsSelected
        {
            get => _isSelected;
            set { if (_isSelected != value) { _isSelected = value; OnPropertyChanged(); } }
        }

        public string PackageName
        {
            get => _packageName;
            set { if (_packageName != value) { _packageName = value; OnPropertyChanged(); } }
        }

        public string AppName
        {
            get => _appName;
            set { if (_appName != value) { _appName = value; OnPropertyChanged(); } }
        }

        public string Version
        {
            get => _version;
            set { if (_version != value) { _version = value; OnPropertyChanged(); } }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public enum PackageFilter { All, ThirdParty, System, Disabled }

    public sealed record BatchResult(int Success, int Failed, IReadOnlyList<string> FailedPackages)
    {
        public int Total => Success + Failed;
    }

    private readonly Action<string> _log;

    /// <summary>可选：用户指定的设备端 aapt-arm-pie 本机路径（ARM64 Android 二进制）。</summary>
    public string? AaptLocalPath { get; set; }

    public AppManagementService(Action<string> log) => _log = log;

    private static string Prefix(string serial) => string.IsNullOrWhiteSpace(serial) ? "" : $"-s {serial.Trim()} ";

    private async Task<string> RunAdbAsync(string args, string serial = "", CancellationToken ct = default, bool quiet = false)
    {
        var adb = ToolResolver.FindInPath("adb")
                  ?? throw new FileNotFoundException("未找到 adb，请执行 brew install android-platform-tools");
        var fullArgs = Prefix(serial) + args;
        var psi = new ProcessStartInfo(adb, fullArgs)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 adb");
        var outTask = proc.StandardOutput.ReadToEndAsync(ct);
        var errTask = proc.StandardError.ReadToEndAsync(ct);
        await Task.WhenAll(outTask, errTask);
        await proc.WaitForExitAsync(ct);
        var o = outTask.Result;
        var e = errTask.Result;
        var text = (o + "\n" + e).Trim();
        if (!quiet) _log($"$ adb {fullArgs}\n{text}");
        return text;
    }

    // ---------- 解析工具（纯函数，供自测） ----------

    public static List<string> ParsePackageList(string output)
        => (output ?? "")
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Select(l => l.StartsWith("package:", StringComparison.Ordinal) ? l["package:".Length..].Trim()
                       : l.StartsWith("package ", StringComparison.Ordinal) ? l["package ".Length..].Trim()
                       : "")
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .ToList();

    public static List<string> ParseApkPaths(string output)
        => (output ?? "")
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => l.StartsWith("package:", StringComparison.Ordinal))
            .Select(l => l["package:".Length..].Trim())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .ToList();

    public static (string? Label, string? Version) ParseBadging(string badging)
    {
        var mCn = Regex.Match(badging ?? "", "application-label-zh-(?:r)?CN:'([^']+)'", RegexOptions.IgnoreCase);
        var mZh = Regex.Match(badging ?? "", "application-label-zh:'([^']+)'", RegexOptions.IgnoreCase);
        var mDef = Regex.Match(badging ?? "", "application-label:'([^']+)'", RegexOptions.IgnoreCase);
        var mVer = Regex.Match(badging ?? "", "versionName='([^']+)'", RegexOptions.IgnoreCase);
        var label = mCn.Success ? mCn.Groups[1].Value
                  : mZh.Success ? mZh.Groups[1].Value
                  : mDef.Success ? mDef.Groups[1].Value
                  : null;
        return (label, mVer.Success ? mVer.Groups[1].Value : null);
    }

    public static string MakeSafeApkFileName(string? name)
    {
        var n = (name ?? "").Trim();
        if (string.IsNullOrWhiteSpace(n)) return "";
        // 同时规避 Windows/macOS 非法字符，保证导出的 APK 文件名跨平台可用
        var invalid = Path.GetInvalidFileNameChars()
            .Concat(new[] { ':', '<', '>', '"', '|', '?', '*', '\\', '/' })
            .ToHashSet();
        var sanitized = new string(n.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        return string.IsNullOrWhiteSpace(sanitized) ? "" : sanitized;
    }

    public static bool IsRecognizedApkPackagePath(string path)
    {
        var fileName = Path.GetFileName(path ?? "");
        return Regex.IsMatch(fileName, @"\.apk(?:\.\d+)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private static string FilterFlag(PackageFilter filter) => filter switch
    {
        PackageFilter.ThirdParty => "-3",
        PackageFilter.System => "-s",
        PackageFilter.Disabled => "-d",
        _ => ""
    };

    // ---------- 列表读取与信息解析 ----------

    public async Task<List<string>> ListPackagesAsync(PackageFilter filter = PackageFilter.All,
        string serial = "", CancellationToken ct = default)
    {
        var output = await RunAdbAsync($"shell pm list packages {FilterFlag(filter)}".TrimEnd(), serial, ct);
        return ParsePackageList(output);
    }

    public string? FindAaptBinary()
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(AaptLocalPath)) candidates.Add(AaptLocalPath!);
        var baseDir = AppContext.BaseDirectory;
        candidates.Add(Path.Combine(baseDir, "aapt-arm-pie"));
        candidates.Add(Path.Combine(baseDir, "..", "Resources", "aapt-arm-pie"));
        candidates.Add(Path.Combine(baseDir, "Contents", "Resources", "aapt-arm-pie"));
        if (Environment.ProcessPath is { } exe)
            candidates.Add(Path.Combine(Path.GetDirectoryName(exe) ?? "", "aapt-arm-pie"));
        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>推送 aapt-arm-pie 到设备并解析应用中文名称与版本（与上游流程一致）。</summary>
    public async Task<(int Enriched, bool AaptFound)> EnrichWithAaptAsync(
        IReadOnlyList<AppPackageItem> items, string serial = "", CancellationToken ct = default)
    {
        var aapt = FindAaptBinary();
        if (aapt is null)
        {
            _log("未找到本地 aapt-arm-pie，跳过应用名称与版本解析（可在输入框指定路径）");
            return (0, false);
        }

        _log($"推送 aapt-arm-pie 到设备临时目录：{aapt}");
        var push = await RunAdbAsync($"push \"{aapt}\" /data/local/tmp/aapt-arm-pie", serial, ct, quiet: true);
        if (push.Contains("failed to push", StringComparison.OrdinalIgnoreCase) ||
            push.Contains("error: ", StringComparison.OrdinalIgnoreCase))
        {
            _log($"推送 aapt-arm-pie 失败：{push}");
            return (0, false);
        }
        await RunAdbAsync("shell chmod 755 /data/local/tmp/aapt-arm-pie", serial, ct, quiet: true);

        int enriched = 0;
        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();
            var pkg = item.PackageName.Trim();
            if (string.IsNullOrWhiteSpace(pkg) || pkg.Contains("未获取到") || pkg.StartsWith("读取失败") || pkg.StartsWith("Error"))
                continue;

            var pathOutput = await RunAdbAsync($"shell pm path {pkg}", serial, ct, quiet: true);
            var deviceApkPath = ParseApkPaths(pathOutput).FirstOrDefault();
            if (string.IsNullOrWhiteSpace(deviceApkPath)) continue;

            var badging = await RunAdbAsync($"shell /data/local/tmp/aapt-arm-pie d badging {deviceApkPath}", serial, ct, quiet: true);
            if (badging.Contains("ERROR:", StringComparison.OrdinalIgnoreCase) ||
                badging.Contains("not found", StringComparison.OrdinalIgnoreCase))
            {
                _log($"aapt 无法解析 {pkg}：{badging}");
                continue;
            }
            var parsed = ParseBadging(badging);
            if (string.IsNullOrWhiteSpace(parsed.Label) && string.IsNullOrWhiteSpace(parsed.Version))
            {
                _log($"未从 aapt 输出解析到 {pkg} 的名称与版本");
                continue;
            }
            if (!string.IsNullOrWhiteSpace(parsed.Label)) item.AppName = parsed.Label!;
            if (!string.IsNullOrWhiteSpace(parsed.Version)) item.Version = parsed.Version!;
            enriched++;
        }
        _log($"应用名称与版本解析完成：{enriched}/{items.Count}");
        return (enriched, true);
    }

    // ---------- 批量操作 ----------

    public async Task<BatchResult> UninstallAsync(IEnumerable<string> packages,
        bool keepData = false, string serial = "", CancellationToken ct = default)
    {
        var list = packages.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).ToList();
        var failed = new List<string>();
        int success = 0;
        foreach (var pkg in list)
        {
            ct.ThrowIfCancellationRequested();
            var flag = keepData ? "-k --user 0 " : "";
            var res = await RunAdbAsync($"shell pm uninstall {flag}{pkg}", serial, ct);
            if (res.IndexOf("Success", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                _log($"卸载成功: {pkg}");
                success++;
            }
            else
            {
                _log($"卸载失败: {pkg} - {res}");
                failed.Add(pkg);
            }
        }
        _log($"卸载完成：成功 {success}，失败 {failed.Count}");
        return new BatchResult(success, failed.Count, failed);
    }

    public async Task<BatchResult> FreezeAsync(IEnumerable<string> packages,
        string serial = "", CancellationToken ct = default)
    {
        var list = packages.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).ToList();
        foreach (var pkg in list)
        {
            ct.ThrowIfCancellationRequested();
            var res = await RunAdbAsync($"shell pm disable-user {pkg}", serial, ct);
            if (res.IndexOf("disabled-user", StringComparison.OrdinalIgnoreCase) >= 0 ||
                res.IndexOf("new state", StringComparison.OrdinalIgnoreCase) >= 0 ||
                res.IndexOf("success", StringComparison.OrdinalIgnoreCase) >= 0)
                _log($"冻结命令返回成功: {pkg}");
            else if (!string.IsNullOrEmpty(res))
                _log($"冻结返回: {pkg} - {res}");
        }
        var disabled = new HashSet<string>(await ListPackagesAsync(PackageFilter.Disabled, serial, ct), StringComparer.OrdinalIgnoreCase);
        var failed = list.Where(p => !disabled.Contains(p)).ToList();
        _log($"已成功冻结 {list.Count - failed.Count}/{list.Count} 个应用");
        if (failed.Count > 0) _log($"冻结失败的应用包名为：{string.Join(", ", failed)}");
        return new BatchResult(list.Count - failed.Count, failed.Count, failed);
    }

    public async Task<BatchResult> UnfreezeAsync(IEnumerable<string> packages,
        string serial = "", CancellationToken ct = default)
    {
        var list = packages.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).ToList();
        foreach (var pkg in list)
        {
            ct.ThrowIfCancellationRequested();
            var res = await RunAdbAsync($"shell pm enable {pkg}", serial, ct);
            if (res.IndexOf("enabled", StringComparison.OrdinalIgnoreCase) >= 0 ||
                res.IndexOf("new state", StringComparison.OrdinalIgnoreCase) >= 0 ||
                res.IndexOf("success", StringComparison.OrdinalIgnoreCase) >= 0)
                _log($"解冻命令返回成功: {pkg}");
            else if (!string.IsNullOrEmpty(res))
                _log($"解冻返回: {pkg} - {res}");
        }
        var disabled = new HashSet<string>(await ListPackagesAsync(PackageFilter.Disabled, serial, ct), StringComparer.OrdinalIgnoreCase);
        var failed = list.Where(disabled.Contains).ToList();
        _log($"已成功解冻 {list.Count - failed.Count}/{list.Count} 个应用");
        if (failed.Count > 0) _log($"解冻失败的应用包名为：{string.Join(", ", failed)}");
        return new BatchResult(list.Count - failed.Count, failed.Count, failed);
    }

    public async Task<BatchResult> ClearAppDataAsync(IEnumerable<string> packages,
        string serial = "", CancellationToken ct = default)
    {
        var list = packages.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).ToList();
        var failed = new List<string>();
        int success = 0;
        for (int i = 0; i < list.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var pkg = list[i];
            _log($"[{i + 1}/{list.Count}] 正在清除: {pkg}");
            var res = await RunAdbAsync($"shell pm clear {pkg}", serial, ct);
            if (res.IndexOf("Success", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                _log($"[{i + 1}/{list.Count}] 清除成功: {pkg}");
                success++;
            }
            else
            {
                _log($"[{i + 1}/{list.Count}] 清除失败: {pkg} - {res}");
                failed.Add(pkg);
            }
        }
        _log($"清除完成，成功 {success}，失败 {failed.Count}");
        return new BatchResult(success, failed.Count, failed);
    }

    public async Task<BatchResult> ExtractApkAsync(IEnumerable<string> packages, string saveDir,
        IReadOnlyList<AppPackageItem>? items = null, string serial = "", CancellationToken ct = default)
    {
        Directory.CreateDirectory(saveDir);
        var list = packages.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).ToList();
        var failed = new List<string>();
        int success = 0;
        foreach (var pkg in list)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                _log($"正在处理: {pkg}");
                var pathOutput = await RunAdbAsync($"shell pm path {pkg}", serial, ct, quiet: true);
                var paths = ParseApkPaths(pathOutput);
                var deviceApkPath = paths.FirstOrDefault(p => p.EndsWith("/base.apk", StringComparison.OrdinalIgnoreCase))
                                    ?? paths.FirstOrDefault();
                if (string.IsNullOrWhiteSpace(deviceApkPath))
                {
                    _log($"未找到安装包路径: {pkg} - {pathOutput}");
                    failed.Add(pkg);
                    continue;
                }

                var itemName = items?.FirstOrDefault(p => string.Equals(p.PackageName?.Trim(), pkg, StringComparison.OrdinalIgnoreCase))?.AppName;
                var baseName = MakeSafeApkFileName(itemName);
                if (string.IsNullOrWhiteSpace(baseName) || baseName == pkg) baseName = MakeSafeApkFileName(pkg);
                var dest = Path.Combine(saveDir, baseName + ".apk");
                int suffix = 1;
                while (File.Exists(dest)) dest = Path.Combine(saveDir, $"{baseName}({suffix++}).apk");

                _log($"拉取: {deviceApkPath} -> {dest}");
                var pull = await RunAdbAsync($"pull \"{deviceApkPath}\" \"{dest}\"", serial, ct);
                if (File.Exists(dest))
                {
                    _log($"提取成功: {pkg} -> {dest}");
                    success++;
                }
                else
                {
                    _log($"提取失败: {pkg} - {pull}");
                    failed.Add(pkg);
                }
            }
            catch (Exception ex)
            {
                _log($"处理 {pkg} 失败: {ex.Message}");
                failed.Add(pkg);
            }
        }
        _log($"提取完成，成功 {success}，失败 {failed.Count}");
        return new BatchResult(success, failed.Count, failed);
    }

    public async Task<bool> FreezeMiuiUpdaterAsync(string serial = "", CancellationToken ct = default)
    {
        _log("正在冻结系统更新 (com.android.updater)…");
        var res = await RunAdbAsync("shell pm uninstall -k --user 0 com.android.updater", serial, ct);
        var ok = res.IndexOf("Success", StringComparison.OrdinalIgnoreCase) >= 0;
        _log(ok ? "冻结系统更新成功" : $"冻结系统更新可能失败: {res}");
        return ok;
    }

    public async Task<bool> RestoreMiuiUpdaterAsync(string serial = "", CancellationToken ct = default)
    {
        _log("正在恢复系统更新 (com.android.updater)…");
        var res = await RunAdbAsync("shell cmd package install-existing com.android.updater", serial, ct);
        var installed = res.IndexOf("installed", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        res.IndexOf("Success", StringComparison.OrdinalIgnoreCase) >= 0;
        var pathCheck = await RunAdbAsync("shell pm path com.android.updater", serial, ct, quiet: true);
        var hasPath = pathCheck.Contains("package:", StringComparison.OrdinalIgnoreCase);
        var ok = installed || hasPath;
        _log(ok ? "恢复系统更新成功" : $"恢复系统更新可能失败: {res}");
        return ok;
    }

    // ---------- 批量安装 APK ----------

    public async Task<BatchResult> InstallApksAsync(IReadOnlyList<string> apkPaths,
        string serial = "", CancellationToken ct = default)
    {
        var paths = apkPaths.Where(IsRecognizedApkPackagePath).ToList();
        var ignored = apkPaths.Count - paths.Count;
        if (ignored > 0) _log($"已忽略 {ignored} 个无法识别的文件（仅支持 .apk / .apk.数字）");
        if (paths.Count == 0) return new BatchResult(0, 0, Array.Empty<string>());

        var rootCheck = await RunAdbAsync("shell \"su -c 'echo root_check'\"", serial, ct, quiet: true);
        bool hasRoot = rootCheck.Contains("root_check", StringComparison.OrdinalIgnoreCase);
        _log(hasRoot ? "ROOT 权限已授予，将使用静默安装" : "未获取 ROOT 权限，将使用普通安装");

        var failed = new List<string>();
        int success = 0;
        for (int i = 0; i < paths.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var apk = paths[i];
            var fileName = Path.GetFileName(apk);
            _log($"正在安装 ({i + 1}/{paths.Count}): {fileName}");
            try
            {
                bool ok;
                if (hasRoot)
                {
                    var temp = $"/data/local/tmp/violet_install_{i + 1}.apk";
                    var push = await RunAdbAsync($"push \"{apk}\" \"{temp}\"", serial, ct, quiet: true);
                    if (push.Contains("error", StringComparison.OrdinalIgnoreCase) ||
                        push.Contains("failed", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException($"APK 推送失败: {push.Trim()}");
                    try
                    {
                        var install = await RunAdbAsync($"shell \"su -c 'pm install -r -g {temp}'\"", serial, ct, quiet: true);
                        ok = install.Contains("Success", StringComparison.OrdinalIgnoreCase);
                        _log($"{fileName} 安装{(ok ? "成功" : "失败")}" + (ok ? "" : $"：{install.Trim()}"));
                    }
                    finally
                    {
                        await RunAdbAsync($"shell \"su -c 'rm -f {temp}'\"", serial, ct, quiet: true);
                    }
                }
                else
                {
                    var res = await RunAdbAsync($"install -r \"{apk}\"", serial, ct, quiet: true);
                    ok = res.Contains("Success", StringComparison.OrdinalIgnoreCase);
                    _log($"{fileName} 安装{(ok ? "成功" : "失败")}：{res.Trim()}");
                }
                if (ok) success++; else failed.Add(fileName);
            }
            catch (Exception ex)
            {
                _log($"安装 {fileName} 时发生错误: {ex.Message}");
                failed.Add(fileName);
            }
            if (i < paths.Count - 1) await Task.Delay(200, ct);
        }
        _log($"批量 APK 安装完成：成功 {success}，失败 {failed.Count}（共 {paths.Count}）");
        return new BatchResult(success, failed.Count, failed);
    }

    public static string SelfTest()
    {
        var pkgs = ParsePackageList("package:com.foo.bar\r\npackage com.baz.qux\n\nerror: device\n");
        var apks = ParseApkPaths("package:/system/priv-app/A/A.apk\npackage:/data/app/base.apk\n");
        var badging = ParseBadging("package: name='com.foo'\napplication-label-zh-CN:'应用管理'\nversionName='3.7.0'\n");
        var safe = MakeSafeApkFileName("通讯录/录:v1.");
        if (pkgs.Count != 2 || pkgs[0] != "com.foo.bar" || pkgs[1] != "com.baz.qux")
            throw new InvalidOperationException("包列表解析自测失败");
        if (apks.Count != 2 || apks[0] != "/system/priv-app/A/A.apk")
            throw new InvalidOperationException("APK 路径解析自测失败");
        if (badging.Label != "应用管理" || badging.Version != "3.7.0")
            throw new InvalidOperationException("badging 解析自测失败");
        if (safe.Contains('/') || safe.Contains(':') || safe.EndsWith('.'))
            throw new InvalidOperationException("APK 文件名安全化自测失败");
        if (!IsRecognizedApkPackagePath("base.apk.1") || !IsRecognizedApkPackagePath("/tmp/a.apk") ||
            IsRecognizedApkPackagePath("a.zip") || IsRecognizedApkPackagePath("a.apk.bak"))
            throw new InvalidOperationException("APK 扩展名识别自测失败");
        if (FilterFlag(PackageFilter.All) != "" || FilterFlag(PackageFilter.ThirdParty) != "-3" ||
            FilterFlag(PackageFilter.System) != "-s" || FilterFlag(PackageFilter.Disabled) != "-d")
            throw new InvalidOperationException("包列表筛选参数自测失败");
        return "应用管理自测通过：包列表/筛选参数/APK 路径/badging/文件名安全化/扩展名识别";
    }
}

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
/// 模块专区服务：移植自上游 MainWindow.HiddenEnvironment.cs（2,450 行）。
/// 覆盖 ROOT 管理器识别、Magisk/APatch/KernelSU/SukiSU 模块批量安装，
/// 以及隐藏 ROOT 环境的 7z 解包、SukiSU selinux_hide、模块序列安装与重启等待。
/// </summary>
public sealed class ModuleZoneService
{
    public enum HideScheme { MagiskAlpha28104, MagiskAlpha29000, SukiSuLkm, SukiSuGki }

    public sealed record HideRootOptions(
        HideScheme Scheme,
        string ResourcePack7z,
        bool InstallRescueModule,
        bool InstallLspModule,
        string Serial = "");

    public sealed record BatchInstallResult(int Success, int Failed, string RootManager)
    {
        public int Total => Success + Failed;
    }

    public const string ResourcePackDownloadUrl = "https://violettoolbox.lanzouv.com/iUzOI4ayjlze";
    private const string RemoteVioletDir = "/storage/emulated/0/violet";

    private readonly Action<string> _log;
    public ModuleZoneService(Action<string> log) => _log = log;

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
        var text = (o + "\n" + e).Trim();
        if (!quiet) _log($"$ adb {fullArgs}\n{text}");
        return (proc.ExitCode, text);
    }

    private Task<(int ExitCode, string Output)> RunSuAsync(string shellCommand, bool suDashS,
        string serial = "", CancellationToken ct = default, bool quiet = false)
    {
        var escaped = "'" + shellCommand.Replace("'", "'\\''") + "'";
        var adbCmd = suDashS ? $"shell \"su -s {escaped}\"" : $"shell \"su -c {escaped}\"";
        return RunAdbAsync(adbCmd, serial, ct, quiet);
    }

    // ---------- 纯函数（供自测） ----------

    public static bool IsModuleInstallSuccessful(string output)
    {
        if (string.IsNullOrWhiteSpace(output)) return false;
        var normalized = output.ToLowerInvariant();
        return normalized.Contains("success") || normalized.Contains("done") ||
               normalized.Contains("installed") || output.Contains("安装成功", StringComparison.Ordinal) ||
               normalized.Contains("inflating:") || normalized.Contains("extracting") ||
               normalized.Contains("created:") || normalized.Contains("creating:");
    }

    public static bool IsShellCommandFailure(string output)
    {
        if (string.IsNullOrWhiteSpace(output)) return false;
        var normalized = output.ToLowerInvariant();
        return normalized.Contains("permission denied") || normalized.Contains("not found") ||
               normalized.Contains("no such file") || normalized.Contains("invalid") ||
               normalized.Contains("failed") || normalized.Contains("error:");
    }

    public static (string SuCommand, string InstallCommand, bool SuDashS) GetSchemeCommands(HideScheme scheme) => scheme switch
    {
        HideScheme.MagiskAlpha29000 => ("shell su -s", "magisk --install-module", true),
        HideScheme.SukiSuLkm or HideScheme.SukiSuGki => ("shell su -c", "ksud module install", false),
        _ => ("shell su -c", "magisk --install-module", false)
    };

    public static string? FindModuleZip(string extractPath, string prefix)
    {
        try
        {
            return Directory.GetFiles(extractPath, "*.zip", SearchOption.TopDirectoryOnly)
                .Select(Path.GetFileName)
                .FirstOrDefault(f => f!.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        }
        catch { return null; }
    }

    // ---------- ROOT 管理器检测与模块安装 ----------

    public async Task<List<string>> DetectRootManagersAsync(string serial = "", CancellationToken ct = default)
    {
        var ksud = await RunAdbAsync("shell \"su -c 'ls /data/adb/ksud 2>/dev/null'\"", serial, ct, quiet: true);
        var apd = await RunAdbAsync("shell \"su -c 'ls /data/adb/apd 2>/dev/null'\"", serial, ct, quiet: true);
        var magisk = await RunAdbAsync("shell \"su -c 'ls /data/adb/magisk.db 2>/dev/null'\"", serial, ct, quiet: true);
        var found = new List<string>();
        if (ksud.Output.Contains("/data/adb/ksud")) found.Add("KernelSU/SukiSU Ultra");
        if (apd.Output.Contains("/data/adb/apd")) found.Add("APatch");
        if (magisk.Output.Contains("/data/adb/magisk.db")) found.Add("Magisk");
        _log(found.Count > 0 ? $"检测到 ROOT 管理器：{string.Join("、", found)}" : "未检测到 ROOT 管理器");
        return found;
    }

    public static string InstallCommandForManager(string manager) => manager switch
    {
        var m when m.Contains("KernelSU") || m.Contains("SukiSU") => "ksud module install",
        var m when m.Contains("APatch") => "apd module install",
        _ => "magisk --install-module"
    };

    public async Task<BatchInstallResult> InstallModulesAsync(IReadOnlyList<string> localZips,
        string rootManager, string serial = "", CancellationToken ct = default)
    {
        if (localZips.Count == 0) return new BatchInstallResult(0, 0, rootManager);
        var devices = await RunAdbAsync("devices", serial, ct, quiet: true);
        if (!devices.Output.Contains("\tdevice")) throw new InvalidOperationException("未检测到已授权的 ADB 设备");
        var rootCheck = await RunAdbAsync("shell \"su -c 'echo root_check'\"", serial, ct, quiet: true);
        if (!rootCheck.Output.Contains("root_check")) throw new InvalidOperationException("请先向 Shell 授予 ROOT 权限");

        var installCmd = InstallCommandForManager(rootManager);
        int success = 0, failed = 0;
        for (int i = 0; i < localZips.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var zip = localZips[i];
            var name = Path.GetFileName(zip);
            _log($"[{i + 1}/{localZips.Count}] 安装模块 {name}（{rootManager}）");
            // 设备端临时路径固定为无空格文件名，避免模块 zip 名称含空格/特殊字符导致推送与安装失败
            var temp = $"/data/local/tmp/daylily_module_{i + 1}.zip";
            try
            {
                var push = await RunAdbAsync($"push \"{zip}\" \"{temp}\"", serial, ct, quiet: true);
                if (push.ExitCode != 0) throw new InvalidOperationException($"推送失败: {push.Output}");

                string result;
                if (rootManager.Contains("Magisk"))
                {
                    result = (await RunSuAsync($"{installCmd} {temp}", false, serial, ct, quiet: true)).Output;
                    if (!IsModuleInstallSuccessful(result))
                        result = (await RunSuAsync($"{installCmd} {temp}", true, serial, ct, quiet: true)).Output;
                }
                else
                {
                    result = (await RunSuAsync($"{installCmd} {temp}", false, serial, ct, quiet: true)).Output;
                }
                if (IsModuleInstallSuccessful(result))
                {
                    _log($"模块 {name} 安装成功");
                    success++;
                }
                else
                {
                    _log($"模块 {name} 安装失败：{result}");
                    failed++;
                }
            }
            catch (Exception ex)
            {
                _log($"模块 {name} 安装异常：{ex.Message}");
                failed++;
            }
            finally
            {
                await RunSuAsync($"rm -f {temp}", false, serial, ct, quiet: true);
            }
            if (i < localZips.Count - 1) await Task.Delay(500, ct);
        }
        _log($"模块安装完成：成功 {success}，失败 {failed}（请重启设备生效）");
        return new BatchInstallResult(success, failed, rootManager);
    }

    // ---------- 隐藏 ROOT 环境 ----------

    public async Task ExtractResourcePackAsync(string archive7z, string extractDir, CancellationToken ct = default)
    {
        var sevenZip = ToolResolver.FindInPath("7z")
                       ?? throw new FileNotFoundException("未找到原生 7z，请执行 brew install sevenzip");
        if (Directory.Exists(extractDir)) Directory.Delete(extractDir, true);
        Directory.CreateDirectory(extractDir);
        var psi = new ProcessStartInfo(sevenZip, $"x -y -o\"{extractDir}\" \"{archive7z}\"")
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
        if (proc.ExitCode != 0) throw new InvalidOperationException($"7z 解压失败：{(o + "\n" + e).Trim()}");
        _log("资源包解压完成");
    }

    public async Task ConfigureSukiSuSelinuxHideAsync(string extractPath, string serial = "", CancellationToken ct = default)
    {
        _log("启用 SukiSU selinux_hide 内核特性...");
        var set = await RunSuAsync("ksud feature set selinux_hide 1", false, serial, ct, quiet: true);
        if (IsShellCommandFailure(set.Output))
        {
            _log($"启用 selinux_hide 失败(不影响后续)：{set.Output}");
            await TryReplaceFeatureConfigAsync(extractPath, serial, ct);
        }
        else _log("selinux_hide 已启用");

        var list = await RunSuAsync("ksud feature list", false, serial, ct, quiet: true);
        _log(IsShellCommandFailure(list.Output) ? $"读取 feature 状态失败(不影响后续)：{list.Output}" : "SukiSU feature 状态读取成功");

        var save = await RunSuAsync("ksud feature save", false, serial, ct, quiet: true);
        _log(IsShellCommandFailure(save.Output) ? $"保存 feature 状态失败(不影响后续)：{save.Output}" : "SukiSU feature 状态已持久化");
    }

    private async Task TryReplaceFeatureConfigAsync(string extractPath, string serial, CancellationToken ct)
    {
        var local = Path.Combine(extractPath, ".feature_config");
        if (!File.Exists(local)) { _log("资源包中未找到 .feature_config，跳过替换"); return; }
        var check = await RunSuAsync("test -d /data/adb/ksu && echo ksu_dir_exists", false, serial, ct, quiet: true);
        if (!check.Output.Contains("ksu_dir_exists")) { _log("设备无 /data/adb/ksu/ 目录，跳过替换"); return; }

        var push = await RunAdbAsync($"push \"{local}\" /data/local/tmp/.feature_config", serial, ct, quiet: true);
        if (IsShellCommandFailure(push.Output)) { _log($"推送 .feature_config 失败：{push.Output}"); return; }
        var replace = await RunSuAsync(
            "mkdir -p /data/adb/ksu && chmod 700 /data/adb/ksu && " +
            "(chattr -i /data/adb/ksu/.feature_config 2>/dev/null || true) && " +
            "rm -f /data/adb/ksu/.feature_config.tmp && " +
            "cp /data/local/tmp/.feature_config /data/adb/ksu/.feature_config.tmp && " +
            "chown 0:0 /data/adb/ksu/.feature_config.tmp && chmod 600 /data/adb/ksu/.feature_config.tmp && " +
            "mv -f /data/adb/ksu/.feature_config.tmp /data/adb/ksu/.feature_config && " +
            "test -s /data/adb/ksu/.feature_config && echo feature_config_replace_ok", false, serial, ct, quiet: true);
        await RunSuAsync("rm -f /data/local/tmp/.feature_config", false, serial, ct, quiet: true);
        _log(replace.Output.Contains("feature_config_replace_ok") ? ".feature_config 替换成功" : $".feature_config 替换失败：{replace.Output}");
    }

    private async Task<bool> InstallHiddenModuleAsync(string moduleName, bool suDashS,
        string installCommand, string serial, CancellationToken ct)
    {
        _log($"安装模块 {moduleName}...");
        var path = FileTransferService.QuoteAndroidShellArgument($"{RemoteVioletDir}/{moduleName}");
        var res = await RunSuAsync($"{installCommand} {path}", suDashS, serial, ct, quiet: true);
        if (IsModuleInstallSuccessful(res.Output)) { _log($"模块 {moduleName} 安装成功"); return true; }
        _log($"模块 {moduleName} 安装失败：{res.Output}");
        return false;
    }

    public async Task RunHiddenRootAsync(HideRootOptions options,
        Action<double, string> progress, CancellationToken ct = default)
    {
        var scheme = GetSchemeCommands(options.Scheme);
        progress(0, "校验运行条件");
        if (!File.Exists(options.ResourcePack7z) ||
            !Path.GetExtension(options.ResourcePack7z).Equals(".7z", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("请先选择有效的隐藏环境资源包 7z 文件");

        _log("警告：仅支持 Android 12 及以上设备，建议线刷后使用；本功能仅供学习交流，请勿用于非法用途。");
        var dir = Path.GetDirectoryName(options.ResourcePack7z)!;
        var extractDir = Path.Combine(dir, "violettoolbox");

        progress(5, "解压资源包");
        await ExtractResourcePackAsync(options.ResourcePack7z, extractDir, ct);

        var devices = await RunAdbAsync("devices", options.Serial, ct, quiet: true);
        if (!devices.Output.Contains("\tdevice")) throw new InvalidOperationException("未检测到已授权的 ADB 设备");
        var rootCheck = await RunAdbAsync("shell \"su -c 'echo root_check'\"", options.Serial, ct, quiet: true);
        if (!rootCheck.Output.Contains("root_check")) throw new InvalidOperationException("请先向 Shell 授予 ROOT 权限");
        _log("设备连接与 Shell ROOT 检查通过");

        progress(20, "配置 SukiSU 特性");
        if (options.Scheme is HideScheme.SukiSuLkm or HideScheme.SukiSuGki)
            await ConfigureSukiSuSelinuxHideAsync(extractDir, options.Serial, ct);

        var zygisk = FindModuleZip(extractDir, "zygisk-next");
        var hma = FindModuleZip(extractDir, "HMA-OSS");
        var omk = FindModuleZip(extractDir, "omk");
        var yuri = FindModuleZip(extractDir, "yuri");
        var add = FindModuleZip(extractDir, "add");
        var susfs = FindModuleZip(extractDir, "susfs");
        var help = FindModuleZip(extractDir, "help");
        var lsp = FindModuleZip(extractDir, "lsp");
        var missing = new[] { ("zygisk-next", zygisk), ("HMA-OSS", hma), ("omk", omk), ("yuri", yuri), ("add", add) }
            .Where(x => x.Item2 is null).Select(x => x.Item1).ToList();
        if (missing.Count > 0) throw new InvalidOperationException($"资源包缺少模块：{string.Join("、", missing)}");

        progress(38, "准备手机目录");
        await RunSuAsync($"rm -rf {RemoteVioletDir}", scheme.SuDashS, options.Serial, ct, quiet: true);
        await RunSuAsync($"mkdir -p {RemoteVioletDir}", scheme.SuDashS, options.Serial, ct, quiet: true);
        await RunSuAsync($"chmod 777 {RemoteVioletDir}", scheme.SuDashS, options.Serial, ct, quiet: true);

        progress(40, "推送资源文件");
        var files = Directory.GetFiles(extractDir, "*.*", SearchOption.AllDirectories)
            .Where(f => !f.EndsWith(".apk", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (files.Length == 0) throw new InvalidOperationException("资源包解压后未找到可推送文件");
        long totalBytes = files.Sum(f => new FileInfo(f).Length);
        long doneBytes = 0;
        for (int i = 0; i < files.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var name = Path.GetFileName(files[i]);
            var push = await RunAdbAsync($"push \"{files[i]}\" \"{RemoteVioletDir}/{name}\"", options.Serial, ct, quiet: true);
            if (push.ExitCode != 0) throw new InvalidOperationException($"推送 {name} 失败：{push.Output}");
            doneBytes += new FileInfo(files[i]).Length;
            progress(40 + (totalBytes > 0 ? doneBytes * 22.0 / totalBytes : (i + 1) * 22.0 / files.Length),
                $"ADB 推送 {i + 1}/{files.Length}：{name}");
        }
        await RunSuAsync($"chmod -R 777 {RemoteVioletDir}/*", scheme.SuDashS, options.Serial, ct, quiet: true);

        progress(65, "验证文件完整性");
        var required = new List<string> { zygisk!, hma!, omk!, yuri!, add!, "target.txt" };
        if (options.Scheme == HideScheme.SukiSuGki && susfs is not null) required.Add(susfs);
        if (options.InstallRescueModule && help is not null) required.Add(help);
        if (options.InstallLspModule && lsp is not null) required.Add(lsp);
        foreach (var module in required)
        {
            var check = await RunAdbAsync(
                $"shell \"ls -l {FileTransferService.QuoteAndroidShellArgument($"{RemoteVioletDir}/{module}")} 2>&1\"",
                options.Serial, ct, quiet: true);
            if (check.Output.Contains("No such file") || check.Output.Contains("does not exist"))
                throw new InvalidOperationException($"文件完整性校验失败：缺少 {module}");
        }

        progress(68, "安装核心模块");
        var installList = new List<string> { zygisk!, hma!, omk!, yuri!, add! };
        if (options.Scheme == HideScheme.SukiSuGki && susfs is not null) installList.Add(susfs);
        if (options.InstallRescueModule && help is not null) installList.Add(help);
        if (options.InstallLspModule && lsp is not null) installList.Add(lsp);
        for (int i = 0; i < installList.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (!await InstallHiddenModuleAsync(installList[i], scheme.SuDashS, scheme.InstallCommand, options.Serial, ct))
                throw new InvalidOperationException($"模块安装失败：{installList[i]}");
            progress(68 + (i + 1) * 12.0 / installList.Count, $"正在安装模块 {i + 1}/{installList.Count}");
            await Task.Delay(1000, ct);
        }

        progress(82, "重启设备");
        await RunAdbAsync("reboot", options.Serial, ct, quiet: true);
        _log("设备重启中，等待重新连接…");

        bool recovered = false;
        for (int wait = 1; wait <= 100 && !recovered; wait++)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(3000, ct);
            progress(85 + Math.Min(wait, 100) * 7.0 / 100, $"等待设备重新连接 ({wait}/100)");
            try
            {
                var checkDev = await RunAdbAsync("devices", options.Serial, ct, quiet: true);
                if (checkDev.Output.Contains("\tdevice"))
                {
                    var probe = await RunAdbAsync($"shell ls {RemoteVioletDir}/target.txt 2>&1", options.Serial, ct, quiet: true);
                    if (!probe.Output.Contains("No such file") && !probe.Output.Contains("does not exist") && !probe.Output.Contains("ls:"))
                        recovered = true;
                }
            }
            catch { /* 重启期间设备离线属正常 */ }
        }
        if (!recovered) throw new InvalidOperationException("等待设备重启超时");

        await Task.Delay(5000, ct);
        progress(97, "启动 HMA-OSS");
        await RunAdbAsync("shell monkey -p org.frknkrc44.hma_oss 1", options.Serial, ct, quiet: true);
        await Task.Delay(5000, ct);
        progress(99, "清理临时文件");
        await RunAdbAsync($"shell rm -rf {RemoteVioletDir}/", options.Serial, ct, quiet: true);
        progress(100, "隐藏 ROOT 流程完成");
        _log("隐藏 ROOT 流程完成");
        if (options.Scheme is HideScheme.MagiskAlpha28104 or HideScheme.MagiskAlpha29000)
            _log("检测到 Magisk：请在超级用户列表中向 WsuWebUI 授予 ROOT 权限，并在 HMA-OSS 中授予应用列表权限后重启设备");
    }

    public static string SelfTest()
    {
        if (!IsModuleInstallSuccessful("Success") || !IsModuleInstallSuccessful("inflating: module.zip") ||
            IsModuleInstallSuccessful("error: invalid zip"))
            throw new InvalidOperationException("模块安装结果判定自测失败");
        if (!IsShellCommandFailure("Permission denied") || IsShellCommandFailure("root_check"))
            throw new InvalidOperationException("Shell 失败判定自测失败");
        if (GetSchemeCommands(HideScheme.MagiskAlpha29000).SuDashS != true ||
            GetSchemeCommands(HideScheme.SukiSuGki).InstallCommand != "ksud module install" ||
            InstallCommandForManager("APatch") != "apd module install")
            throw new InvalidOperationException("方案命令映射自测失败");
        var tmp = Path.Combine(Path.GetTempPath(), "vt_mod_selftest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        try
        {
            File.WriteAllText(Path.Combine(tmp, "omk-v1.2.zip"), "");
            File.WriteAllText(Path.Combine(tmp, "HMA-OSS-2.0.zip"), "");
            if (FindModuleZip(tmp, "omk") != "omk-v1.2.zip" || FindModuleZip(tmp, "HMA-OSS") != "HMA-OSS-2.0.zip")
                throw new InvalidOperationException("模块 zip 前缀匹配自测失败");
        }
        finally { Directory.Delete(tmp, true); }
        return "模块专区自测通过：安装结果判定/方案命令映射/模块 zip 前缀匹配";
    }
}

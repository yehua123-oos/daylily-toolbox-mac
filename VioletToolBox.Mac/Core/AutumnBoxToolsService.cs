using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Platform;

namespace VioletToolBox.Mac.Core;

/// <summary>
/// 移植自 zsh2401/AutumnBox（LGPL-3.0）的 ADB / DPM / Fastboot 实用模块。
/// 仅封装命令与结果解析，所有高风险操作由界面显式触发并给出风险提示。
/// </summary>
public static class AutumnBoxToolsService
{
    public sealed record DpmTarget(string Name, string Package, string Component);

    /// <summary>AutumnBox 标准扩展中的 10 个设备管理员目标，组件名原样取自上游。</summary>
    public static readonly IReadOnlyList<DpmTarget> DpmTargets = new[]
    {
        new DpmTarget("黑洞", "com.hld.apurikakusu", "com.hld.apurikakusu/.receiver.DPMReceiver"),
        new DpmTarget("冰箱 IceBox", "com.catchingnow.icebox", "com.catchingnow.icebox/.receiver.DPMReceiver"),
        new DpmTarget("小黑屋", "web1n.stopapp", "web1n.stopapp/.receiver.AdminReceiver"),
        new DpmTarget("太极", "me.weishu.exp", "me.weishu.exp/.DeviceAdmin"),
        new DpmTarget("Island", "com.oasisfeng.island", "com.oasisfeng.island/.IslandDeviceAdminReceiver"),
        new DpmTarget("FreezeYou", "cf.playhi.freezeyou", "cf.playhi.freezeyou/.DeviceAdminReceiver"),
        new DpmTarget("安全盒", "com.hld.anzenbokusu", "com.hld.anzenbokusu/.receiver.DPMReceiver"),
        new DpmTarget("安全盒隐藏版", "com.hld.anzenbokusufake", "com.hld.anzenbokusufake/com.hld.anzenbokusu.receiver.DPMReceiver"),
        new DpmTarget("空气冻结", "me.yourbay.airfrozen", "me.yourbay.airfrozen/.main.core.mgmt.MDeviceAdminReceiver"),
        new DpmTarget("自定义组件", "", ""),
    };

    public enum ScriptKind { Shizuku, Brevent, PermissionDog, StopAppMaxWell }

    private const string DpmProRemote = "/data/local/tmp/dpmpro";
    private const string DpmProCommand = "com.android.commands.dpm.Dpm";
    private const string ScreenshotRemote = "/data/local/tmp/vtb_screenshot.png";

    public const string UrlOfficial = "https://atmb.top/";
    public const string UrlExtensionStore = "https://atmb.top/extensions/";
    // 官网已启用 HTTPS，上游源码中的 http 接口会返回空响应，这里统一使用 https
    public const string UrlNotice = "https://atmb.top/client-api/moonboat/textad.json";
    public const string UrlLatestVersion = "https://atmb.top/client-api/moonboat/latest-version.json";

    private static readonly Regex ComponentPattern = new(@"^[A-Za-z0-9_.]+/[A-Za-z0-9_.$]+$", RegexOptions.Compiled);
    private static readonly Regex PackagePattern = new(@"^[A-Za-z0-9_.]+$", RegexOptions.Compiled);
    private static readonly Regex SlotPattern = new(@"^current-slot:\s*([ab])\b", RegexOptions.IgnoreCase | RegexOptions.Multiline);
    private static readonly Regex DensityPattern = new(@"(?:Physical|Override) density:\s*(\d+)", RegexOptions.IgnoreCase | RegexOptions.Multiline);
    private static readonly Regex Ipv4Pattern = new(@"\b(?:\d{1,3}\.){3}\d{1,3}\b", RegexOptions.Compiled);
    private static readonly Regex EndpointPattern = new(@"^[A-Za-z0-9._-]+:\d{1,5}$", RegexOptions.Compiled);

    public static string? ResolveAdb() => DeviceInfoService.ResolveAdb();
    public static string? ResolveFastboot() => DeviceInfoService.ResolveFastboot();

    private static string Require(string? exe, string name) =>
        exe ?? throw new InvalidOperationException($"未找到 {name}，请检查工具链或 PATH");

    public static async Task<(int ExitCode, string Output)> RunAdbAsync(string[] args,
        CancellationToken ct = default, int timeoutSeconds = 30)
        => await DeviceInfoService.RunAsync(Require(ResolveAdb(), "adb"), args, ct, timeoutSeconds);

    public static async Task<(int ExitCode, string Output)> RunFastbootAsync(string[] args,
        CancellationToken ct = default, int timeoutSeconds = 30)
        => await DeviceInfoService.RunAsync(Require(ResolveFastboot(), "fastboot"), args, ct, timeoutSeconds);

    public static Task<(int ExitCode, string Output)> RunShellAsync(string serial, string shell,
        CancellationToken ct = default, int timeoutSeconds = 30)
        => RunAdbAsync(new[] { "-s", serial, "shell", shell }, ct, timeoutSeconds);

    public static async Task<bool> IsPackageInstalledAsync(string serial, string package, CancellationToken ct = default)
    {
        if (!PackagePattern.IsMatch(package)) return false;
        var (code, _) = await RunShellAsync(serial, $"pm path {package}", ct, 15);
        return code == 0;
    }

    /// <summary>读取当前设备所有者（Android 8+ 使用 dpm list-owners）。</summary>
    public static async Task<string> GetDeviceOwnerAsync(string serial, CancellationToken ct = default)
    {
        var (_, output) = await RunShellAsync(serial, "dpm list-owners", ct, 15);
        var text = output.Trim();
        return string.IsNullOrWhiteSpace(text) || text.Equals("no owners", StringComparison.OrdinalIgnoreCase)
            ? "（无）" : text;
    }

    /// <summary>解析错误输出为可操作的中文提示，移植自 AutumnBox DpmFailedMessageParser。</summary>
    public static string ExplainDpmFailure(int exitCode, string output)
    {
        var o = output.ToLowerInvariant();
        if (o.Contains("segmentation fault"))
            return "设备移除账号/用户时出现段错误，请手动清理后重试";
        if (o.Contains("already several accounts on the device"))
            return "设备上存在多个账号，请到「设置 → 账号与同步」删除后再试";
        if (o.Contains("already several users on the device"))
            return "设备上存在多个用户（访客/应用双开），请删除后再试";
        if (o.Contains("android.permission.manage_device_admins"))
            return "缺少 MANAGE_DEVICE_ADMINS 权限：小米需关闭 MIUI 优化并开启 USB 安全设置";
        if (o.Contains("but device owner is already set"))
            return "设备已存在设备所有者，需先到对应应用的设置中移除";
        if (exitCode == 127)
            return "设备缺少 dpm 命令，可勾选「使用 dpmpro 回退」重试";
        if (o.Contains("unknown admin"))
            return "找不到设备管理员组件，请确认目标应用已安装且组件名正确";
        return "设置未成功，请检查屏幕锁是否已移除、账号与多用户是否已清理，并查看日志输出";
    }

    public sealed record DpmOptions(
        bool RemoveAccounts = false,
        bool RemoveUsers = false,
        bool UseDpmProFallback = false);

    /// <summary>执行 dpm set-device-owner 全流程，返回 (是否成功, 详细结果)。</summary>
    public static async Task<(bool Ok, string Message)> ActivateDeviceOwnerAsync(
        string serial, string component, string package, DpmOptions options, CancellationToken ct = default)
    {
        if (!ComponentPattern.IsMatch(component))
            return (false, "组件名格式应为 包名/.Receiver 或 包名/完整类名");
        var pkg = component.Split('/')[0];
        if (!string.IsNullOrWhiteSpace(package) && !PackagePattern.IsMatch(package))
            return (false, "目标包名不合法");
        if (!await IsPackageInstalledAsync(serial, pkg, ct))
            return (false, $"未检测到目标应用 {pkg}，请先安装");

        if (options.RemoveAccounts)
        {
            var (code, outp) = await RunShellAsync(serial, "dpm remove-all-accounts", ct, 20);
            if (code != 0) return (false, $"移除账号失败：{outp}");
        }
        if (options.RemoveUsers)
        {
            var (code, outp) = await RunShellAsync(serial, "dpm remove-all-users", ct, 20);
            if (code != 0) return (false, $"移除用户失败：{outp}");
        }

        var (exit, output) = await RunShellAsync(serial, $"dpm set-device-owner {component}", ct, 30);
        var usedDpmPro = false;
        if (exit == 127 && options.UseDpmProFallback)
        {
            var apk = ExtractDpmProApk();
            var (pushCode, pushOut) = await RunAdbAsync(new[] { "-s", serial, "push", apk, DpmProRemote }, ct, 30);
            File.Delete(apk);
            if (pushCode != 0) return (false, $"推送 dpmpro 失败：{pushOut}");

            var dpmCmd = $"CLASSPATH={DpmProRemote} app_process /system/bin {DpmProCommand} set-device-owner {component}";
            (exit, output) = await RunShellAsync(serial, dpmCmd, ct, 30);
            usedDpmPro = true;
        }
        if (exit != 0 || !output.ToLowerInvariant().Contains("success"))
            return (false, ExplainDpmFailure(exit, output) + (string.IsNullOrWhiteSpace(output) ? "" : $"\n{output}"));

        if (pkg is "com.catchingnow.icebox" or "web1n.stopapp")
            await RunShellAsync(serial, $"pm grant {pkg} android.permission.GET_APP_OPS_STATS", ct, 15);

        return (true, (usedDpmPro ? "通过 dpmpro 设置成功" : "设备管理员设置成功") +
            "。请到应用内确认；卸载时务必在应用设置内移除管理员，否则可能残留。");
    }

    /// <summary>从 Assets 目录或嵌入资源提取 AutumnBox 附带文件到临时路径。</summary>
    public static string ExtractAsset(string assetName, string prefix, string? extension = null)
    {
        if (assetName.Contains('/') || assetName.Contains('\\'))
            throw new ArgumentException("资源名不合法", nameof(assetName));
        var ext = extension ?? Path.GetExtension(assetName);
        var path = Path.Combine(Path.GetTempPath(), $"vtb-{prefix}-{Guid.NewGuid():N}{ext}");
        var local = Path.Combine(AppContext.BaseDirectory, "Assets", assetName);
        if (File.Exists(local))
        {
            File.Copy(local, path);
            return path;
        }
        using var stream = AssetLoader.Open(new Uri($"avares://VioletToolBox/Assets/{assetName}"));
        using var fs = File.Create(path);
        stream.CopyTo(fs);
        return path;
    }

    /// <summary>从嵌入资源提取 AutumnBox 的 dpmpro APK 到临时文件。</summary>
    public static string ExtractDpmProApk() => ExtractAsset("dpmpro.file", "dpmpro", ".apk");

    /// <summary>提取 AutumnBox 内置辅助 APK（godpower.apk）。</summary>
    public static string ExtractGodPowerApk() => ExtractAsset("godpower.apk", "godpower");

    /// <summary>Greenify 免 Root 授权（WRITE_SECURE_SETTINGS / DUMP / READ_LOGS / GET_APP_OPS_STATS）。</summary>
    public static async Task<(int ExitCode, string Output)> GrantGreenifyAsync(string serial, CancellationToken ct = default)
    {
        const string pkg = "com.oasisfeng.greenify";
        string[] perms =
        {
            "android.permission.WRITE_SECURE_SETTINGS", "android.permission.DUMP",
            "android.permission.READ_LOGS", "android.permission.GET_APP_OPS_STATS"
        };
        var sb = new System.Text.StringBuilder();
        var last = 0;
        foreach (var p in perms)
        {
            var (code, output) = await RunShellAsync(serial, $"pm grant {pkg} {p}", ct, 15);
            sb.AppendLine($"pm grant {p} → {(code == 0 ? "OK" : output)}");
            last = code != 0 ? code : last;
        }
        var (stopCode, _) = await RunShellAsync(serial, $"am force-stop {pkg}", ct, 15);
        if (stopCode != 0) last = stopCode;
        return (last, sb.ToString().Trim());
    }

    /// <summary>执行目标应用自带的免 Root 激活脚本（移植自 AutumnBox 对应扩展）。</summary>
    public static Task<(int ExitCode, string Output)> RunActivationScriptAsync(
        string serial, ScriptKind kind, CancellationToken ct = default)
    {
        var cmd = kind switch
        {
            ScriptKind.Shizuku => "sh /sdcard/Android/data/moe.shizuku.privileged.api/start.sh",
            ScriptKind.Brevent => "sh /data/data/me.piebridge.brevent/brevent.sh",
            ScriptKind.PermissionDog => "sh /storage/emulated/0/Android/data/com.web1n.permissiondog/files/starter.sh",
            ScriptKind.StopAppMaxWell =>
                "base=/system; path=`pm path web1n.stopapp`; path=${path:8}; " +
                "export CLASSPATH=$path; exec app_process $base/bin com.web1n.stopapp.app_process.DemonStart \"$@\"",
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        return RunShellAsync(serial, cmd, ct, 30);
    }

    public static async Task<(int ExitCode, string Output)> GetDensityAsync(string serial, CancellationToken ct = default)
        => await RunShellAsync(serial, "wm density", ct, 15);

    public static int? ParseDensity(string output)
    {
        var m = DensityPattern.Matches(output);
        return m.Count > 0 && int.TryParse(m[^1].Groups[1].Value, out var d) ? d : null;
    }

    public static Task<(int ExitCode, string Output)> SetDensityAsync(string serial, string dpi, CancellationToken ct = default)
    {
        if (dpi.Equals("reset", StringComparison.OrdinalIgnoreCase))
            return RunShellAsync(serial, "wm density reset", ct, 15);
        if (!Regex.IsMatch(dpi, @"^\d{2,4}$"))
            throw new ArgumentException("DPI 应为 2-4 位数字");
        return RunShellAsync(serial, $"wm density {dpi}", ct, 15);
    }

    /// <summary>解锁 System 分区写权限（disable-verity，非解锁 BL）。</summary>
    public static async Task<(int ExitCode, string Output)> DisableVerityAsync(string serial, CancellationToken ct = default)
    {
        var (rootCode, rootOut) = await RunAdbAsync(new[] { "-s", serial, "root" }, ct, 20);
        if (rootCode != 0) return (rootCode, $"adb root 失败：{rootOut}");
        return await RunAdbAsync(new[] { "-s", serial, "disable-verity" }, ct, 30);
    }

    /// <summary>移除设备所有者配置（需 Root，修正了上游 rm - rf 的空格错误）。</summary>
    public static Task<(int ExitCode, string Output)> RemoveDeviceOwnerAsync(string serial, CancellationToken ct = default)
        => RunShellAsync(serial, "su -c 'rm -f /data/system/device_owner_2.xml /data/system/device_policies.xml'", ct, 20);

    public static string? ParseCurrentSlot(string output)
    {
        var m = SlotPattern.Match(output);
        return m.Success ? m.Groups[1].Value.ToLowerInvariant() : null;
    }

    public static Task<(int ExitCode, string Output)> GetCurrentSlotAsync(CancellationToken ct = default)
        => RunFastbootAsync(new[] { "getvar", "current-slot" }, ct, 20);

    public static Task<(int ExitCode, string Output)> SetActiveSlotAsync(string slot, CancellationToken ct = default)
    {
        if (slot is not ("a" or "b")) throw new ArgumentException("槽位只支持 a / b");
        return RunFastbootAsync(new[] { $"--set-active={slot}" }, ct, 30);
    }

    public static Task<(int ExitCode, string Output)> OemLockAsync(CancellationToken ct = default)
        => RunFastbootAsync(new[] { "oem", "lock" }, ct, 30);

    /// <summary>借鉴秋之盒 EFlashBoot / EFlashRecovery：按 A/B 槽位解析目标分区名。</summary>
    public static string ResolveFlashPartition(string basePartition, string? slot)
        => string.IsNullOrEmpty(slot) || slot is not ("a" or "b")
            ? basePartition : $"{basePartition}_{slot}";

    public static string[] BuildFlashImageArgs(string basePartition, string? slot, string imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
            throw new FileNotFoundException("镜像文件不存在", imagePath);
        return new[] { "flash", ResolveFlashPartition(basePartition, slot), imagePath };
    }

    public static string[] BuildBootImageArgs(string? slot, string imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
            throw new FileNotFoundException("镜像文件不存在", imagePath);
        return new[] { string.IsNullOrEmpty(slot) || slot is not ("a" or "b") ? "boot" : $"boot_{slot}", imagePath };
    }

    public static async Task<(int ExitCode, string Output)> FlashImageAsync(
        string basePartition, string imagePath, CancellationToken ct = default)
    {
        var (code, output) = await GetCurrentSlotAsync(ct);
        var slot = code == 0 ? ParseCurrentSlot(output) : null;
        return await RunFastbootAsync(BuildFlashImageArgs(basePartition, slot, imagePath), ct, 120);
    }

    public static async Task<(int ExitCode, string Output)> BootImageAsync(
        string imagePath, CancellationToken ct = default)
    {
        var (code, output) = await GetCurrentSlotAsync(ct);
        var slot = code == 0 ? ParseCurrentSlot(output) : null;
        return await RunFastbootAsync(BuildBootImageArgs(slot, imagePath), ct, 120);
    }

    // ── Fastboot 只读诊断：流式读取 getvar all，兼容 bootloader 中途无响应 ──────

    public sealed record FastbootVarResult(IReadOnlyDictionary<string, string> Vars, string Raw, bool TimedOut);

    /// <summary>解析 (bootloader) key: value；支持 partition-size:xxx 这类含冒号的键。</summary>
    public static IReadOnlyDictionary<string, string> ParseFastbootVars(string output)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var m = Regex.Match(raw.Trim(), @"^\((?:bootloader|getvar)\)\s*(.+)$", RegexOptions.IgnoreCase);
            if (!m.Success) continue;
            var body = m.Groups[1].Value;
            // partition-size:<name>: <hex> / partition-type:<name>: <type> 的键本身含冒号
            var part = Regex.Match(body, @"^(partition-(?:size|type)):([^:]+):\s*(.*)$", RegexOptions.IgnoreCase);
            if (part.Success)
            {
                dict[$"{part.Groups[1].Value}:{part.Groups[2].Value.Trim()}"] = part.Groups[3].Value.Trim();
                continue;
            }
            var idx = body.IndexOf(':');
            if (idx <= 0) continue;
            var key = body.Substring(0, idx).Trim();
            var val = body.Substring(idx + 1).Trim();
            if (key.Length > 0) dict[key] = val;
        }
        return dict;
    }

    /// <summary>将 fastboot 的 0x 十六进制分区大小转为可读单位。</summary>
    public static string FormatFastbootSize(string value)
    {
        var s = value.Trim();
        if (!s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ||
            !long.TryParse(s.Substring(2), System.Globalization.NumberStyles.HexNumber, null, out var bytes))
            return s;
        if (bytes >= 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024 * 1024):0.##} GiB";
        if (bytes >= 1024L * 1024) return $"{bytes / (1024.0 * 1024):0.##} MiB";
        if (bytes >= 1024) return $"{bytes / 1024.0:0.##} KiB";
        return $"{bytes} B";
    }

    /// <summary>
    /// 流式读取 fastboot getvar all：只要仍有输出就继续，空闲或总时长超限即终止进程并保留已获取变量。
    /// 部分高通 bootloader 在遍历末尾分区时会停止响应，等待进程自然退出会永久挂起。
    /// </summary>
    public static async Task<FastbootVarResult> GetFastbootVarsAsync(
        string? serial = null, CancellationToken ct = default, int idleTimeoutSeconds = 8, int maxSeconds = 45)
    {
        await DeviceInfoService.FastbootGate.WaitAsync(ct);
        try
        {
            var exe = Require(ResolveFastboot(), "fastboot");
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                CreateNoWindow = true, StandardOutputEncoding = System.Text.Encoding.UTF8,
                StandardErrorEncoding = System.Text.Encoding.UTF8
            };
            if (!string.IsNullOrWhiteSpace(serial)) { psi.ArgumentList.Add("-s"); psi.ArgumentList.Add(serial); }
            psi.ArgumentList.Add("getvar");
            psi.ArgumentList.Add("all");
            using var proc = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 fastboot");
            try
            {
                var lines = new List<string>();
                var gate = new object();
                var lastData = DateTime.UtcNow;
                void OnData(object? sender, DataReceivedEventArgs e)
                {
                    if (e.Data is null) return;
                    lock (gate) { lines.Add(e.Data); lastData = DateTime.UtcNow; }
                }
                proc.OutputDataReceived += OnData;
                proc.ErrorDataReceived += OnData;
                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();

                var sw = Stopwatch.StartNew();
                var timedOut = false;
                while (!proc.HasExited)
                {
                    await Task.Delay(150, ct);
                    bool idle, finished;
                    lock (gate)
                    {
                        idle = (DateTime.UtcNow - lastData).TotalSeconds >= idleTimeoutSeconds;
                        finished = lines.Any(l => l.Trim().Equals("Finished", StringComparison.OrdinalIgnoreCase));
                    }
                    if (finished) break;
                    if (idle || sw.Elapsed.TotalSeconds >= maxSeconds) { timedOut = true; break; }
                }
                if (timedOut || !proc.HasExited)
                {
                    try { proc.Kill(entireProcessTree: true); } catch { /* 已退出 */ }
                    try { proc.WaitForExit(2000); } catch { /* 已退出 */ }
                }
                string raw;
                lock (gate) raw = string.Join("\n", lines);
                return new FastbootVarResult(ParseFastbootVars(raw), raw, timedOut);
            }
            catch
            {
                // 取消或异常时也必须终止 fastboot，否则残留进程会持续占用 USB 并锁死 FastbootGate
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { /* 已退出 */ }
                throw;
            }
        }
        finally { DeviceInfoService.FastbootGate.Release(); }
    }

    private static readonly string[] FastbootSummaryKeys =
    {
        "product", "variant", "unlocked", "security-patch-level", "current-slot",
        "slot-all", "max-download-size", "version-bootloader", "version-baseband",
        "erase-block-size", "logical-block-size", "battery-voltage", "battery-soc-ok",
        "off-mode-charge", "parallel-download-flash", "snapshot-update-status", "crc"
    };

    /// <summary>生成刷机前只读诊断摘要，含关键变量与分区容量排行。</summary>
    public static string BuildFastbootSummary(FastbootVarResult result)
    {
        var vars = result.Vars;
        var sb = new System.Text.StringBuilder();
        sb.AppendLine(result.TimedOut
            ? "注意：bootloader 未在限定时间内返回全部变量，以下为已读取内容。"
            : "getvar all 读取完成。");
        sb.AppendLine();
        foreach (var key in FastbootSummaryKeys)
        {
            if (!vars.TryGetValue(key, out var val) || string.IsNullOrWhiteSpace(val)) continue;
            var display = key.Contains("size", StringComparison.OrdinalIgnoreCase) && val.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                ? $"{val} ({FormatFastbootSize(val)})" : val;
            sb.AppendLine($"{key}: {display}");
        }
        var partitions = vars.Where(kv => kv.Key.StartsWith("partition-size:", StringComparison.OrdinalIgnoreCase))
            .Select(kv => (Name: kv.Key.Substring("partition-size:".Length), Size: kv.Value))
            .OrderByDescending(p => long.TryParse(p.Size.Trim().TrimStart('0', 'x', 'X'),
                System.Globalization.NumberStyles.HexNumber, null, out var n) ? n : 0)
            .ToList();
        if (partitions.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"分区数量：{partitions.Count}");
            foreach (var p in partitions.Take(8))
                sb.AppendLine($"  {p.Name}: {FormatFastbootSize(p.Size)}");
        }
        return sb.ToString().TrimEnd();
    }

    // ── Essentials：网络调试、清空账号/用户、终端、在线资源 ──────────────────

    /// <summary>从 ip / getprop 输出中提取合法 IPv4 地址。</summary>
    public static string? ParseIpv4(string output)
    {
        foreach (Match m in Ipv4Pattern.Matches(output))
        {
            var parts = m.Value.Split('.');
            if (parts.Length == 4 && parts.All(p => byte.TryParse(p, out var v) && v <= 255))
                return m.Value;
        }
        return null;
    }

    public static bool IsValidEndpoint(string endpoint)
    {
        if (!EndpointPattern.IsMatch(endpoint)) return false;
        var port = int.Parse(endpoint.Split(':')[1]);
        return port is >= 1 and <= 65535;
    }

    /// <summary>开启 USB 设备的网络调试并读取其 IP（移植自 EEnableCurrentDeviceNetDebugging）。</summary>
    public static async Task<(bool Ok, string Endpoint, string Output)> EnableNetDebuggingAsync(
        string serial, int port = 5555, CancellationToken ct = default)
    {
        if (port is < 1 or > 65535) return (false, "", "端口号需在 1-65535 之间");
        var (code, output) = await RunAdbAsync(new[] { "-s", serial, "tcpip", port.ToString() }, ct, 20);
        if (code != 0) return (false, "", output);
        var (_, ipOut) = await RunShellAsync(serial, "ip -f inet addr show wlan0; getprop dhcp.wlan0.ipaddress", ct, 15);
        var ip = ParseIpv4(ipOut);
        return (true, ip is null ? "" : $"{ip}:{port}",
            $"adb tcpip {port} 成功" + (ip is null ? "\n未能读取设备 IP，请手动连接" : $"\n设备地址：{ip}:{port}") +
            (string.IsNullOrWhiteSpace(output) ? "" : $"\n{output.Trim()}"));
    }

    public static Task<(int ExitCode, string Output)> ConnectNetDeviceAsync(string endpoint, CancellationToken ct = default)
    {
        if (!IsValidEndpoint(endpoint)) throw new ArgumentException("地址格式应为 主机:端口", nameof(endpoint));
        return RunAdbAsync(new[] { "connect", endpoint }, ct, 20);
    }

    public static Task<(int ExitCode, string Output)> DisconnectNetDeviceAsync(string endpoint, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(endpoint))
            return RunAdbAsync(new[] { "disconnect" }, ct, 20);
        if (!IsValidEndpoint(endpoint)) throw new ArgumentException("地址格式应为 主机:端口", nameof(endpoint));
        return RunAdbAsync(new[] { "disconnect", endpoint }, ct, 20);
    }

    public static Task<(int ExitCode, string Output)> ClearAccountsAsync(string serial, CancellationToken ct = default)
        => RunShellAsync(serial, "dpm remove-all-accounts", ct, 20);

    public static Task<(int ExitCode, string Output)> ClearUsersAsync(string serial, CancellationToken ct = default)
        => RunShellAsync(serial, "dpm remove-all-users", ct, 20);

    /// <summary>设备截图并拉取到本地 PNG（移植自 EScreenShoter）。</summary>
    public static async Task<string> TakeScreenshotAsync(string serial, string? localPath = null, CancellationToken ct = default)
    {
        var target = localPath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Pictures",
            $"黄花菜截图-{DateTime.Now:yyyyMMdd-HHmmss}.png");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var (capCode, capOut) = await RunShellAsync(serial, $"screencap -p {ScreenshotRemote}", ct, 30);
        if (capCode != 0) throw new InvalidOperationException($"截图失败：{capOut}");
        try
        {
            var (pullCode, pullOut) = await RunAdbAsync(
                new[] { "-s", serial, "pull", ScreenshotRemote, target }, ct, 30);
            if (pullCode != 0) throw new InvalidOperationException($"拉取截图失败：{pullOut}");
            return target;
        }
        finally { await RunShellAsync(serial, $"rm -f {ScreenshotRemote}", ct, 10); }
    }

    public static Task<(int ExitCode, string Output)> InstallApkAsync(string serial, string apkPath, CancellationToken ct = default)
    {
        if (!File.Exists(apkPath)) throw new FileNotFoundException("APK 文件不存在", apkPath);
        if (!apkPath.EndsWith(".apk", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("请选择 .apk 文件", nameof(apkPath));
        return RunAdbAsync(new[] { "-s", serial, "install", "-r", apkPath }, ct, 120);
    }

    /// <summary>推送任意文件到设备主目录（移植自秋之盒 EFilePusher）。</summary>
    public static Task<(int ExitCode, string Output)> PushFileAsync(
        string serial, string localPath, string remoteDir = "/sdcard", CancellationToken ct = default)
    {
        if (!File.Exists(localPath)) throw new FileNotFoundException("文件不存在", localPath);
        var dir = remoteDir.Trim();
        if (dir != "/sdcard" && !dir.StartsWith("/sdcard/", StringComparison.Ordinal))
            throw new ArgumentException("仅允许推送到 /sdcard 目录", nameof(remoteDir));
        var target = dir.TrimEnd('/') + "/" + Path.GetFileName(localPath);
        return RunAdbAsync(new[] { "-s", serial, "push", localPath, target }, ct, 120);
    }

    /// <summary>打开已配置 adb 路径的 macOS 终端（移植自 ECmdLauncher / EPSLauncher）。</summary>
    public static async Task<string> OpenTerminalAsync(bool powershell = false)
    {
        var adb = ResolveAdb();
        if (adb is null) return "未找到 adb，无法配置终端环境";
        var adbDir = Path.GetDirectoryName(adb) ?? "";
        var shell = powershell ? "pwsh" : "/bin/bash -i";
        if (powershell && !await Task.Run(() => FindOnPath("pwsh") is not null))
            return "未检测到 pwsh，macOS 请使用 ADB 终端";
        var script = Path.Combine(Path.GetTempPath(), $"vtb-adb-shell-{Guid.NewGuid():N}.command");
        var esc = static (string s) => "'" + s.Replace("'", "'\\''") + "'";
        var body = $"#!/bin/bash\nexport PATH={esc(adbDir)}:$PATH\ncd {esc(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))}\n" +
                   $"echo '黄花菜工具箱 ADB 终端：adb 已就绪'\nexec {shell}\n";
        await File.WriteAllTextAsync(script, body);
        // .command 文件必须可执行，否则 Terminal 会以文本方式打开或直接报权限被拒
        if (OperatingSystem.IsMacOS() || OperatingSystem.IsLinux())
            File.SetUnixFileMode(script,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        var psi = new ProcessStartInfo("open") { UseShellExecute = false, CreateNoWindow = true };
        psi.ArgumentList.Add("-a");
        psi.ArgumentList.Add("Terminal");
        psi.ArgumentList.Add(script);
        Process.Start(psi);
        return "已打开终端窗口";
    }

    private static string? FindOnPath(string exe)
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(Path.PathSeparator))
        {
            var candidate = Path.Combine(dir, exe);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    public sealed record NoticeInfo(string Content, string Url);
    public sealed record LatestVersionInfo(string Title, string Version, string Description, string DownloadUrl);

    private static async Task<string> FetchJsonAsync(string url, CancellationToken ct = default)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        return await client.GetStringAsync(url, ct);
    }

    public static Task<string> FetchNoticeRawAsync(CancellationToken ct = default) => FetchJsonAsync(UrlNotice, ct);

    public static NoticeInfo? ParseNotice(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("content", out var c)) return null;
        var url = doc.RootElement.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "";
        return new NoticeInfo(c.GetString() ?? "", url);
    }

    public static Task<string> FetchLatestVersionRawAsync(CancellationToken ct = default) => FetchJsonAsync(UrlLatestVersion, ct);

    public static LatestVersionInfo? ParseLatestVersion(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        using var doc = JsonDocument.Parse(json);
        string Get(string key) => doc.RootElement.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? "" : "";
        var version = Get("version");
        return string.IsNullOrWhiteSpace(version) ? null : new LatestVersionInfo(Get("title"), version, Get("description"), Get("downloadUrl"));
    }

    public static void OpenUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new ArgumentException("仅允许打开 http/https 链接", nameof(url));
        Process.Start(new ProcessStartInfo("open", uri.AbsoluteUri) { UseShellExecute = false });
    }

    public static string SelfTest()
    {
        if (DpmTargets.Count != 10) throw new InvalidOperationException("DPM 目标数量不正确");
        if (DpmTargets[0].Name != "黑洞" || DpmTargets[0].Package != "com.hld.apurikakusu" ||
            DpmTargets.Any(t => t.Name == "黑域"))
            throw new InvalidOperationException("DPM 目标映射错误：黑域走脚本激活，不是 DPM 目标");
        foreach (var t in DpmTargets.Where(t => t.Package.Length > 0))
        {
            if (!PackagePattern.IsMatch(t.Package) || !ComponentPattern.IsMatch(t.Component))
                throw new InvalidOperationException($"DPM 组件名不合法：{t.Name}");
            if (!t.Component.StartsWith(t.Package + "/", StringComparison.Ordinal))
                throw new InvalidOperationException($"DPM 组件与包名不匹配：{t.Name}");
        }
        if (ParseDensity("Physical density: 480\nOverride density: 420") != 420)
            throw new InvalidOperationException("DPI 解析自测失败");
        if (ParseCurrentSlot("current-slot: a\nFinished") != "a")
            throw new InvalidOperationException("A/B 槽位解析自测失败");
        if (ResolveFlashPartition("boot", "a") != "boot_a" ||
            ResolveFlashPartition("recovery", "b") != "recovery_b" ||
            ResolveFlashPartition("boot", null) != "boot")
            throw new InvalidOperationException("A/B 分区名解析自测失败");
        var probe = Path.GetTempFileName();
        try
        {
            var flash = BuildFlashImageArgs("boot", "b", probe);
            var boot = BuildBootImageArgs("a", probe);
            if (flash[0] != "flash" || flash[1] != "boot_b" || flash[2] != probe ||
                boot[0] != "boot_a" || boot[1] != probe)
                throw new InvalidOperationException("Fastboot 镜像命令构造自测失败");
        }
        finally { File.Delete(probe); }
        if (!ExplainDpmFailure(127, "").Contains("dpmpro") ||
            !ExplainDpmFailure(1, "but device owner is already set").Contains("设备所有者"))
            throw new InvalidOperationException("DPM 错误解释自测失败");
        if (ParseIpv4("inet 192.168.1.23/24 brd 192.168.1.255") != "192.168.1.23")
            throw new InvalidOperationException("IPv4 解析自测失败");
        if (!IsValidEndpoint("192.168.1.23:5555") || IsValidEndpoint("192.168.1.23:99999") ||
            IsValidEndpoint("not-an-endpoint"))
            throw new InvalidOperationException("网络调试地址校验自测失败");
        var notice = ParseNotice("{\"content\":\"公告测试\",\"url\":\"https://atmb.top\"}");
        if (notice is null || notice.Content != "公告测试") throw new InvalidOperationException("公告解析自测失败");
        var latest = ParseLatestVersion("{\"title\":\"秋之盒\",\"version\":\"2019.4\",\"description\":\"d\",\"downloadUrl\":\"https://atmb.top\"}");
        if (latest is null || latest.Version != "2019.4") throw new InvalidOperationException("版本信息解析自测失败");
        var sampleVars = ParseFastbootVars(
            "(bootloader) unlocked:yes\n(bootloader) partition-size:persist: 0x2000000\n(bootloader) security-patch-level:2026-02-01\nFinished\n");
        if (sampleVars.Count != 3 ||
            !sampleVars.TryGetValue("unlocked", out var unlocked) || unlocked != "yes" ||
            !sampleVars.TryGetValue("partition-size:persist", out var persist) || persist != "0x2000000")
            throw new InvalidOperationException("Fastboot getvar 解析自测失败");
        if (FormatFastbootSize("0x2000000") != "32 MiB" || FormatFastbootSize("abc") != "abc")
            throw new InvalidOperationException("Fastboot 分区容量格式化自测失败");
        var summary = BuildFastbootSummary(new FastbootVarResult(sampleVars, "", true));
        if (!summary.Contains("unlocked: yes") || !summary.Contains("分区数量：1") || !summary.Contains("bootloader 未在限定时间内"))
            throw new InvalidOperationException("Fastboot 诊断摘要自测失败");
        try { PushFileAsync("serial", typeof(AutumnBoxToolsService).Assembly.Location, "/system"); throw new InvalidOperationException("推送目录校验未生效"); }
        catch (ArgumentException) { }
        foreach (var (file, prefix) in new[] { ("dpmpro.file", "dpmpro"), ("godpower.apk", "godpower") })
        {
            var apk = prefix == "dpmpro" ? ExtractDpmProApk() : ExtractGodPowerApk();
            try
            {
                if (new FileInfo(apk).Length < 1024) throw new InvalidOperationException($"{file} 资源异常");
            }
            finally { File.Delete(apk); }
        }
        return "秋之盒扩展自测通过：10 个 DPM 目标、dpmpro/godpower 资源、网络调试与在线解析、错误解析、DPI、A/B 槽位、Fastboot 诊断与镜像命令、文件推送";
    }
}

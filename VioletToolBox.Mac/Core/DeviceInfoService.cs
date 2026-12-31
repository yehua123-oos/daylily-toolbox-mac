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
/// 上游「主页」设备信息面板的 macOS 实现：通过原生 adb / fastboot 与 IOKit 读取设备状态、
/// 型号/系统/电池/存储/内存，并支持无线调试、切换槽位、重启与保存设备信息。
/// </summary>
public sealed class DeviceInfoService
{
    public sealed record DeviceSnapshot(
        string Mode,
        string Serial,
        Dictionary<string, string> Props,
        string BatteryText,
        double StoragePercent,
        string StorageText,
        double MemoryPercent,
        string MemoryText,
        string BootMode,
        string Selinux = "");

    private readonly Action<string> _log;
    public DeviceInfoService(Action<string> log) => _log = log;

    public static string? ResolveAdb() => ToolResolver.FindInPath("adb");
    public static string? ResolveFastboot() => ToolResolver.FindInPath("fastboot");

    /// <summary>fastboot 直连 USB，并发调用会导致高通 bootloader 事务卡死；所有 fastboot 进程统一串行。</summary>
    public static readonly SemaphoreSlim FastbootGate = new(1, 1);

    public static async Task<(int ExitCode, string Output)> RunAsync(string exe, string[] args,
        CancellationToken ct = default, int timeoutSeconds = 20)
    {
        var isFastboot = Path.GetFileNameWithoutExtension(exe).Equals("fastboot", StringComparison.OrdinalIgnoreCase);
        var gate = isFastboot ? FastbootGate : null;
        if (gate is not null) await gate.WaitAsync(ct);
        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"无法启动 {exe}");
            var sb = new StringBuilder();
            var sync = new object();
            proc.OutputDataReceived += (_, e) => { if (e.Data != null) lock (sync) sb.AppendLine(e.Data); };
            proc.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (sync) sb.AppendLine(e.Data); };
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
            try { await proc.WaitForExitAsync(linked.Token); }
            catch (OperationCanceledException)
            {
                try { proc.Kill(entireProcessTree: true); } catch { /* 已退出 */ }
                if (ct.IsCancellationRequested) throw;
                throw new TimeoutException($"{exe} {string.Join(" ", args)} 超时");
            }
            lock (sync) return (proc.ExitCode, sb.ToString().Trim());
        }
        finally { gate?.Release(); }
    }

    /// <summary>解析 adb devices -l；兼容 device / recovery / sideload 三种在线状态。</summary>
    public static List<(string Serial, string State)> ParseAdbDeviceStates(string output)
        => output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => Regex.Match(l.Trim(), @"^(\S+)\s+(device|recovery|sideload)\b", RegexOptions.IgnoreCase))
            .Where(m => m.Success)
            .Select(m => (m.Groups[1].Value, m.Groups[2].Value.ToLowerInvariant()))
            .Distinct().ToList();

    public static List<string> ParseAdbDevices(string output)
        => ParseAdbDeviceStates(output).Select(x => x.Serial).Distinct().ToList();

    public static List<string> ParseFastbootDevices(string output)
        => output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => Regex.Match(l.Trim(), @"^(\S+)\s+fastboot\b", RegexOptions.IgnoreCase))
            .Where(m => m.Success).Select(m => m.Groups[1].Value).Distinct().ToList();

    /// <summary>从 macOS ioreg / system_profiler 检测高通 9008（PID 0x9008）设备。</summary>
    public static bool DetectEdlPort()
    {
        try
        {
            var psi = new ProcessStartInfo("ioreg", new[] { "-p", "IOUSB", "-l" })
            {
                UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            if (proc is null) return false;
            var text = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(5000);
            return Regex.IsMatch(text, """"0x9008"""", RegexOptions.IgnoreCase);
        }
        catch { return false; }
    }

    public static Dictionary<string, string> ParseProps(string output)
    {
        var props = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var m = Regex.Match(line.Trim(), @"^\[([^\]]+)\]:\s*\[([^\]]*)\]");
            if (m.Success) props[m.Groups[1].Value.Trim()] = m.Groups[2].Value.Trim();
        }
        return props;
    }

    public static (double Percent, string Text) ParseStorage(string dfOutput)
    {
        foreach (var line in dfOutput.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Skip(1))
        {
            var parts = Regex.Split(line.Trim(), @"\s+");
            if (parts.Length < 6) continue;
            var mount = parts[^1];
            if (mount is not ("/sdcard" or "/storage/emulated" or "/storage/emulated/0" or "/mnt/sdcard")) continue;
            var pct = parts[4].TrimEnd('%');
            if (double.TryParse(pct, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
                return (value, $"{parts[2]} / {parts[1]}（{parts[4]}）");
        }
        return (0, "未挂载（恢复模式）");
    }

    public static (double Percent, string Text) ParseMemory(string meminfo)
    {
        long total = 0, available = 0;
        foreach (var line in meminfo.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var m = Regex.Match(line.Trim(), @"^(MemTotal|MemAvailable):\s*(\d+)\s*kB", RegexOptions.IgnoreCase);
            if (!m.Success) continue;
            var kb = long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            if (m.Groups[1].Value.Equals("MemTotal", StringComparison.OrdinalIgnoreCase)) total = kb;
            else available = kb;
        }
        if (total <= 0) return (0, "未检测到");
        double usedPct = Math.Clamp(100.0 * (total - available) / total, 0, 100);
        return (usedPct, $"{FormatMb(total - available)} / {FormatMb(total)}（{usedPct:0.0}%）");
    }

    private static string FormatMb(long kb) => kb >= 1024 * 1024 ? $"{kb / 1024.0 / 1024.0:0.00} GB" : $"{kb / 1024.0:0} MB";

    public static string ParseBattery(string dumpsys)
    {
        var level = Regex.Match(dumpsys, @"level:\s*(\d+)");
        var temp = Regex.Match(dumpsys, @"temperature:\s*(\d+)");
        var status = Regex.Match(dumpsys, @"status:\s*(\d+)");
        if (!level.Success) return "未检测到";
        string state = status.Success ? status.Groups[1].Value switch
        {
            "1" => "未充电", "2" => "充电中", "3" => "放电中", "4" => "充满", "5" => "未充电", _ => ""
        } : "";
        var t = temp.Success ? $" · {int.Parse(temp.Groups[1].Value) / 10.0:0.0}°C" : "";
        return $"{level.Groups[1].Value}% {state}{t}";
    }

    public async Task<Dictionary<string, string>> ProbeModesAsync(CancellationToken ct = default)
    {
        var modes = new Dictionary<string, string>
        {
            ["系统"] = "未连接", ["Fastboot"] = "未连接", ["FastbootD"] = "未连接",
            ["Recovery"] = "未连接", ["9008(EDL)"] = DetectEdlPort() ? "已连接" : "未连接"
        };
        var adb = ResolveAdb();
        var fb = ResolveFastboot();
        if (adb is not null)
        {
            try
            {
                var r = await RunAsync(adb, new[] { "devices", "-l" }, ct, 10);
                var devices = ParseAdbDeviceStates(r.Output);
                int online = devices.Count(d => d.State == "device" || d.State == "recovery" || d.State == "sideload");
                modes["系统"] = devices.Any(d => d.State == "device") ? $"已连接（{devices.Count(d => d.State == "device")}）" : "未连接";
                if (devices.Any(d => d.State == "recovery" || d.State == "sideload"))
                    modes["Recovery"] = $"已连接（{devices.Count(d => d.State == "recovery" || d.State == "sideload")}）";
                if (online > 0)
                {
                    var serial = devices[0].Serial;
                    var mode = await RunAsync(adb, new[] { "-s", serial, "shell", "getprop", "ro.bootmode" }, ct, 10);
                    if (mode.Output.Contains("recovery", StringComparison.OrdinalIgnoreCase)) modes["Recovery"] = "已连接";
                }
            }
            catch (Exception ex) { _log($"ADB 检测异常：{ex.Message}"); }
        }
        if (fb is not null)
        {
            try
            {
                var r = await RunAsync(fb, new[] { "devices", "-l" }, ct, 10);
                var devices = ParseFastbootDevices(r.Output);
                if (devices.Count > 0)
                {
                    // 先按 devices 结果确认在线，避免 getvar 无响应时把已连接的设备误报为「未连接」
                    modes["Fastboot"] = $"已连接（{devices.Count}）";
                    try
                    {
                        var u = await RunAsync(fb, new[] { "-s", devices[0], "getvar", "is-userspace" }, ct, 3);
                        if (Regex.IsMatch(u.Output, @"is-userspace:\s*yes", RegexOptions.IgnoreCase))
                        {
                            modes["Fastboot"] = "未连接";
                            modes["FastbootD"] = $"已连接（{devices.Count}）";
                        }
                    }
                    catch (Exception ex) { _log($"FastbootD 细分检测跳过：{ex.Message}"); }
                }
            }
            catch (Exception ex) { _log($"Fastboot 检测异常：{ex.Message}"); }
        }
        return modes;
    }

    public async Task<DeviceSnapshot?> ReadSnapshotAsync(string? serial = null, CancellationToken ct = default)
    {
        var adb = ResolveAdb();
        if (adb is null) return null;
        var baseArgs = string.IsNullOrWhiteSpace(serial) ? Array.Empty<string>() : new[] { "-s", serial };
        var list = await RunAsync(adb, baseArgs.Concat(new[] { "devices", "-l" }).ToArray(), ct, 10);
        var devices = ParseAdbDevices(list.Output);
        if (devices.Count == 0) return null;
        var target = string.IsNullOrWhiteSpace(serial) || !devices.Contains(serial) ? devices[0] : serial;
        var prefix = new[] { "-s", target, "shell" };
        var propsTask = RunAsync(adb, prefix.Concat(new[] { "getprop" }).ToArray(), ct, 15);
        var storageTask = RunAsync(adb, prefix.Concat(new[] { "df", "-h", "/sdcard" }).ToArray(), ct, 15);
        var memTask = RunAsync(adb, prefix.Concat(new[] { "cat", "/proc/meminfo" }).ToArray(), ct, 15);
        var batteryTask = RunAsync(adb, prefix.Concat(new[] { "dumpsys", "battery" }).ToArray(), ct, 15);
        var bootTask = RunAsync(adb, prefix.Concat(new[] { "getprop", "ro.bootmode" }).ToArray(), ct, 10);
        var selinuxTask = RunAsync(adb, prefix.Concat(new[] { "getenforce" }).ToArray(), ct, 10);
        var displayTask = RunAsync(adb, prefix.Concat(new[] { "wm", "size" }).ToArray(), ct, 10);
        await Task.WhenAll(propsTask, storageTask, memTask, batteryTask, bootTask, selinuxTask, displayTask);
        var props = ParseProps(propsTask.Result.Output);
        var sizeMatch = Regex.Match(displayTask.Result.Output, @"(\d{2,5}x\d{2,5})");
        if (sizeMatch.Success) props["display.size"] = sizeMatch.Groups[1].Value;
        var storage = ParseStorage(storageTask.Result.Output);
        var memory = ParseMemory(memTask.Result.Output);
        bool inRecovery = props.TryGetValue("init.svc.recovery", out var rec) &&
                          rec.Equals("running", StringComparison.OrdinalIgnoreCase);
        string battery = batteryTask.Result.Output.Contains("Can't find service: battery", StringComparison.OrdinalIgnoreCase) ||
                         !Regex.IsMatch(batteryTask.Result.Output, @"level:\s*\d+")
            ? "恢复模式不可用" : ParseBattery(batteryTask.Result.Output);
        return new DeviceSnapshot(inRecovery ? "Recovery" : "系统", target, props, battery,
            storage.Percent, storage.Text, memory.Percent, memory.Text, bootTask.Result.Output.Trim(),
            selinuxTask.Result.Output.Trim());
    }

    public static string BuildReport(DeviceSnapshot snap, Dictionary<string, string> modes)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"黄花菜工具箱 · 设备信息  {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"序列号：{snap.Serial}   模式：{snap.Mode}   BootMode：{snap.BootMode}");
        sb.AppendLine($"型号：{Prop(snap, "ro.product.model")}   品牌：{Prop(snap, "ro.product.brand")}");
        sb.AppendLine($"Android：{Prop(snap, "ro.build.version.release")}   系统版本：{Prop(snap, "ro.build.display.id")}");
        sb.AppendLine($"分辨率：{Prop(snap, "display.size")}");
        sb.AppendLine($"安全补丁：{Prop(snap, "ro.build.version.security_patch")}   地区：{Prop(snap, "ro.vendor.oplus.regionmark")}");
        sb.AppendLine($"系统指纹：{Prop(snap, "ro.build.fingerprint")}");
        sb.AppendLine($"电池：{snap.BatteryText}   SELinux：{snap.Selinux}");
        sb.AppendLine($"内部存储：{snap.StorageText}");
        sb.AppendLine($"运行内存：{snap.MemoryText}");
        sb.AppendLine("连接模式：" + string.Join("，", modes.Select(kv => $"{kv.Key}={kv.Value}")));
        return sb.ToString();
    }

    public static string Prop(DeviceSnapshot snap, params string[] keys)
    {
        foreach (var k in keys)
            if (snap.Props.TryGetValue(k, out var v) && !string.IsNullOrWhiteSpace(v)) return v;
        return "—";
    }

    public static string SelfTest()
    {
        var props = ParseProps("[ro.product.model]: [PJD110]\n[ro.build.version.release]: [15]\n");
        if (props.Count != 2 || props["ro.product.model"] != "PJD110") throw new InvalidOperationException("getprop 解析自测失败");
        var st = ParseStorage("Filesystem Size Used Avail Use% Mounted on\n/dev/block 128G 64G 64G 50% /sdcard");
        if (Math.Abs(st.Percent - 50) > 0.01) throw new InvalidOperationException("存储用量解析自测失败");
        var mem = ParseMemory("MemTotal:       12000000 kB\nMemAvailable:     6000000 kB\n");
        if (Math.Abs(mem.Percent - 50) > 0.01) throw new InvalidOperationException("内存用量解析自测失败");
        var bat = ParseBattery("level: 87\ntemperature: 320\nstatus: 2");
        if (!bat.StartsWith("87%") || !bat.Contains("32.0°C")) throw new InvalidOperationException("电池解析自测失败");
        var devs = ParseAdbDevices("List of devices attached\nABC123\tdevice product:foo\nXYZ\tunauthorized\nREC01\trecovery usb:1-1");
        if (devs.Count != 2 || devs[0] != "ABC123" || devs[1] != "REC01")
            throw new InvalidOperationException("adb devices 解析自测失败");
        var stRec = ParseStorage("Filesystem Size Used Avail Use% Mounted on\nrootfs 5.2G 149M 5.1G 3% /");
        if (stRec.Percent != 0 || !stRec.Text.Contains("未挂载")) throw new InvalidOperationException("恢复模式存储识别自测失败");
        var stFuse = ParseStorage("Filesystem Size Used Avail Use% Mounted on\n/dev/fuse 193G 13G 180G 7% /storage/emulated");
        if (Math.Abs(stFuse.Percent - 7) > 0.01 || !stFuse.Text.Contains("193G"))
            throw new InvalidOperationException("FUSE 内部存储解析自测失败");
        return "主页设备信息自测通过：getprop / df（含 /storage/emulated）/ meminfo / battery / adb devices（含 recovery）";
    }
}

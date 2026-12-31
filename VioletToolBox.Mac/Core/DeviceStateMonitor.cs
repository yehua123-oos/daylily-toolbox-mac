using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace VioletToolBox.Mac.Core;

/// <summary>
/// 设备连接模式位标志，设计参考 zsh2401/AutumnBox 的 DeviceState 位枚举。
/// 允许组合声明（例如「系统 + Recovery」）作为功能页的适用条件。
/// </summary>
[Flags]
public enum DeviceMode
{
    None = 0,
    Poweron = 1 << 0,
    Recovery = 1 << 1,
    Fastboot = 1 << 2,
    Sideload = 1 << 3,
    Unauthorized = 1 << 4,
    Offline = 1 << 5,
    Edl = 1 << 6,
    Any = Poweron | Recovery | Fastboot | Sideload | Unauthorized | Offline | Edl
}

public sealed record DeviceEntry(string Serial, string State, string Source)
{
    public string Label => Source == "ADB"
        ? $"{Serial}  ·  {State}" : $"{Serial}  ·  fastboot";
}

public sealed record DeviceSnapshot(
    DeviceMode Mode,
    string? Serial,
    IReadOnlyList<(string Serial, string State)> AdbDevices,
    IReadOnlyList<string> FastbootDevices)
{
    public string Signature => string.Join("|",
        AdbDevices.Select(x => $"{x.Serial}:{x.State}")
            .Concat(FastbootDevices.Select(x => $"fb:{x}")));

    public string ModeLabel => DeviceStateMonitor.Describe(Mode);

    /// <summary>ADB 与 Fastboot 在线设备合并视图，供多设备选择器展示。</summary>
    public IReadOnlyList<DeviceEntry> Entries => AdbDevices
        .Select(x => new DeviceEntry(x.Serial, x.State, "ADB"))
        .Concat(FastbootDevices.Where(s => !AdbDevices.Any(a => a.Serial == s))
            .Select(s => new DeviceEntry(s, "fastboot", "Fastboot")))
        .ToList();
}

/// <summary>
/// 设备状态解析、门禁判定与热插拔监视器。
/// 借鉴 AutumnBox DevicesMonitor + ExtRequiredDeviceStates：仅在设备集合变化时通知，避免高频刷新 UI。
/// </summary>
public static class DeviceStateMonitor
{
    private static string? _selectedSerial;
    private static readonly string SelectionPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".daylily-toolbox", "selected-device");

    static DeviceStateMonitor() => LoadSelectedSerial();

    /// <summary>用户显式选定的设备序列号；为 null 时自动选择首台在线设备。</summary>
    public static string? SelectedSerial => _selectedSerial;

    public static void SetSelectedSerial(string? serial)
    {
        var value = string.IsNullOrWhiteSpace(serial) ? null : serial.Trim();
        _selectedSerial = value;
        try
        {
            var dir = Path.GetDirectoryName(SelectionPath)!;
            Directory.CreateDirectory(dir);
            if (value is null)
            {
                if (File.Exists(SelectionPath)) File.Delete(SelectionPath);
            }
            else File.WriteAllText(SelectionPath, value);
        }
        catch { /* 偏好写盘失败不影响当前会话 */ }
    }

    private static void LoadSelectedSerial()
    {
        try
        {
            if (File.Exists(SelectionPath))
                _selectedSerial = File.ReadAllText(SelectionPath).Trim() is { Length: > 0 } s ? s : null;
        }
        catch { _selectedSerial = null; }
    }

    private static readonly Regex AdbLine = new(
        @"^(\S+)\s+(device|recovery|sideload|unauthorized|offline|no\s+permissions)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static DeviceMode ParseAdbState(string state) => state.Trim().ToLowerInvariant() switch
    {
        "device" => DeviceMode.Poweron,
        "recovery" => DeviceMode.Recovery,
        "sideload" => DeviceMode.Sideload,
        "unauthorized" or "no permissions" => DeviceMode.Unauthorized,
        "offline" => DeviceMode.Offline,
        _ => DeviceMode.None
    };

    public static List<(string Serial, string State)> ParseAdbLines(string output)
        => output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => AdbLine.Match(l.Trim()))
            .Where(m => m.Success)
            .Select(m => (m.Groups[1].Value, m.Groups[2].Value.Replace(" ", "").ToLowerInvariant()))
            .Distinct().ToList();

    public static DeviceMode ParseAdbOutput(string output)
        => ParseAdbLines(output).Aggregate(DeviceMode.None, (acc, d) => acc | ParseAdbState(d.State));

    public static DeviceMode ParseFastbootOutput(string output)
        => output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Any(l => Regex.IsMatch(l.Trim(), @"^\S+\s+fastboot\b", RegexOptions.IgnoreCase))
            ? DeviceMode.Fastboot : DeviceMode.None;

    public static List<string> ParseFastbootLines(string output)
        => output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => Regex.Match(l.Trim(), @"^(\S+)\s+fastboot\b", RegexOptions.IgnoreCase))
            .Where(m => m.Success).Select(m => m.Groups[1].Value).Distinct().ToList();

    /// <summary>required 为 None 表示不限设备；否则当前模式需命中任意一位。</summary>
    public static bool IsAllowed(DeviceMode required, DeviceMode current)
        => required == DeviceMode.None || (required & current) != 0;

    public static string Describe(DeviceMode mode)
    {
        if (mode == DeviceMode.None) return "未连接";
        var parts = new List<string>();
        if (mode.HasFlag(DeviceMode.Poweron)) parts.Add("系统");
        if (mode.HasFlag(DeviceMode.Recovery)) parts.Add("Recovery");
        if (mode.HasFlag(DeviceMode.Fastboot)) parts.Add("Fastboot");
        if (mode.HasFlag(DeviceMode.Sideload)) parts.Add("Sideload");
        if (mode.HasFlag(DeviceMode.Unauthorized)) parts.Add("未授权");
        if (mode.HasFlag(DeviceMode.Offline)) parts.Add("离线");
        if (mode.HasFlag(DeviceMode.Edl)) parts.Add("EDL 9008");
        return parts.Count > 0 ? string.Join(" / ", parts) : "未连接";
    }

    /// <summary>按用户偏好选择序列号；偏好设备离线时回退到首台在线 ADB / Fastboot 设备。</summary>
    public static string? ResolveSerial(IReadOnlyList<(string Serial, string State)> adbDevices,
        IReadOnlyList<string> fbDevices, string? preferred)
    {
        if (!string.IsNullOrWhiteSpace(preferred) &&
            (adbDevices.Any(x => x.Serial == preferred) || fbDevices.Contains(preferred)))
            return preferred;
        return adbDevices.FirstOrDefault(x => x.State == "device").Serial
            ?? adbDevices.FirstOrDefault().Serial
            ?? fbDevices.FirstOrDefault();
    }

    /// <summary>并行采集 ADB 与 Fastboot 设备列表，单条命令失败独立降级，返回当前模式与首选序列号。</summary>
    public static async Task<DeviceSnapshot> CaptureAsync(CancellationToken ct = default)
    {
        var adb = DeviceInfoService.ResolveAdb();
        var fastboot = DeviceInfoService.ResolveFastboot();
        static async Task<string> SafeProbe(string? exe, string[] args, CancellationToken token)
        {
            if (exe is null) return "";
            try { return (await DeviceInfoService.RunAsync(exe, args, token, 8)).Output; }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception) { return ""; }
        }
        var adbTask = SafeProbe(adb, new[] { "devices" }, ct);
        var fbTask = SafeProbe(fastboot, new[] { "devices" }, ct);
        await Task.WhenAll(adbTask, fbTask);

        var adbDevices = ParseAdbLines(adbTask.Result);
        var fbDevices = ParseFastbootLines(fbTask.Result);
        var mode = ParseAdbOutput(adbTask.Result) | ParseFastbootOutput(fbTask.Result);
        var serial = ResolveSerial(adbDevices, fbDevices, _selectedSerial);
        return new DeviceSnapshot(mode, serial, adbDevices, fbDevices);
    }

    public static string SelfTest()
    {
        if (ParseAdbState("device") != DeviceMode.Poweron || ParseAdbState("recovery") != DeviceMode.Recovery ||
            ParseAdbState("unauthorized") != DeviceMode.Unauthorized)
            throw new InvalidOperationException("设备状态解析自测失败");
        const string adbOut = "List of devices attached\ndeadbeef\tdevice\nPFEM10\trecovery\nBAD\tunauthorized";
        if (!ParseAdbOutput(adbOut).HasFlag(DeviceMode.Poweron) ||
            !ParseAdbOutput(adbOut).HasFlag(DeviceMode.Recovery) ||
            ParseAdbLines(adbOut).Count != 3)
            throw new InvalidOperationException("ADB 多行状态解析自测失败");
        if (ParseFastbootOutput("deadbeef\tfastboot") != DeviceMode.Fastboot)
            throw new InvalidOperationException("Fastboot 状态解析自测失败");
        if (!IsAllowed(DeviceMode.Poweron | DeviceMode.Recovery, DeviceMode.Recovery) ||
            IsAllowed(DeviceMode.Poweron, DeviceMode.Fastboot) ||
            !IsAllowed(DeviceMode.None, DeviceMode.None))
            throw new InvalidOperationException("设备状态门禁自测失败");
        if (Describe(DeviceMode.None) != "未连接" ||
            Describe(DeviceMode.Poweron | DeviceMode.Fastboot) != "系统 / Fastboot")
            throw new InvalidOperationException("模式标签自测失败");
        var snapshot = new DeviceSnapshot(DeviceMode.Poweron, "a1", new[] { ("a1", "device") }, new[] { "b1" });
        if (snapshot.Signature != "a1:device|fb:b1")
            throw new InvalidOperationException("快照变更签名自测失败");
        if (snapshot.Entries.Count != 2 || snapshot.Entries[1].Source != "Fastboot" ||
            !snapshot.Entries[0].Label.Contains("device"))
            throw new InvalidOperationException("多设备合并列表自测失败");
        var adbList = new[] { ("a1", "device"), ("a2", "recovery") };
        var fbList = new[] { "b1" };
        if (ResolveSerial(adbList, fbList, "a2") != "a2" ||
            ResolveSerial(adbList, fbList, "b1") != "b1" ||
            ResolveSerial(adbList, fbList, "gone") != "a1")
            throw new InvalidOperationException("多设备偏好选择自测失败");
        return "设备状态监视自测通过：位标志/ADB+Fastboot 解析/门禁判定/模式标签/变更签名/多设备选择";
    }
}

/// <summary>定时轮询设备集合，仅在变化时通过 Changed 事件通知 UI。</summary>
public sealed class DeviceWatcher : IDisposable
{
    private CancellationTokenSource? _cts;
    private string? _lastSignature;
    private bool _disposed;

    public int IntervalMilliseconds { get; set; } = 1500;
    public event Action<DeviceSnapshot>? Changed;

    public void Start()
    {
        if (_cts is not null || _disposed) return;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    var snapshot = await DeviceStateMonitor.CaptureAsync(token);
                    if (snapshot.Signature != _lastSignature)
                    {
                        _lastSignature = snapshot.Signature;
                        Changed?.Invoke(snapshot);
                        MessageBus.Publish(MessageBus.DeviceChanged, snapshot);
                    }
                }
                catch (OperationCanceledException) { break; }
                catch { /* 轮询期间工具短暂不可用不打断 UI */ }
                try { await Task.Delay(IntervalMilliseconds, token); }
                catch (OperationCanceledException) { break; }
            }
        }, token);
    }

    public void Stop()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}

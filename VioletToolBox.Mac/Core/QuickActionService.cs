using System;
using System.Collections.Generic;
using System.Linq;

namespace VioletToolBox.Mac.Core;

/// <summary>快捷操作的双传输命令定义：按设备当前模式选用 adb 或 fastboot 命令。</summary>
public sealed record QuickAction(string Name, string? AdbArgs, string? FastbootArgs)
{
    public string RequirementHint => (AdbArgs is null, FastbootArgs is null) switch
    {
        (true, false) => "需 Fastboot 模式",
        (false, true) => "需 ADB 模式",
        (false, false) => "需 ADB 或 Fastboot 模式",
        _ => "无可用命令"
    };
}

/// <summary>已解析的可执行快捷操作计划，包含工具、目标序列号与参数。</summary>
public sealed record QuickActionPlan(string Tool, string Serial, string Args)
{
    public string[] BuildArguments()
        => new[] { "-s", Serial }.Concat(Args.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToArray();
}

/// <summary>
/// 主页快捷操作命令路由：同一动作在 ADB 与 Fastboot 下分别映射到对应工具，
/// 并显式带上目标序列号，避免多设备时命令落到别的设备上。
/// </summary>
public static class QuickActionService
{
    private static readonly string[] AdbUsableStates = { "device", "recovery", "sideload" };

    public static readonly QuickAction WirelessDebug = new("无线调试", "tcpip 5555", null);
    public static readonly QuickAction SwitchSlotA = new("切换槽位 A", null, "set_active a");
    public static readonly QuickAction SwitchSlotB = new("切换槽位 B", null, "set_active b");
    public static readonly QuickAction SwitchSlotAuto = new("自动切换另一槽位", null, "set_active <auto>");
    public static readonly QuickAction RebootSystem = new("重启系统", "reboot", "reboot");
    public static readonly QuickAction RebootBootloader = new("重启 Bootloader", "reboot bootloader", "reboot bootloader");
    public static readonly QuickAction RebootFastbootD = new("重启 FastbootD", "reboot fastboot", "reboot fastboot");
    public static readonly QuickAction RebootRecovery = new("重启 Recovery", "reboot recovery", "reboot recovery");
    public static readonly QuickAction RebootEdl = new("重启 9008", "reboot edl", "reboot edl");
    public static readonly QuickAction RebootSideload = new("重启 Sideload", "reboot sideload", "reboot sideload");
    public static readonly QuickAction Shutdown = new("关机", "shell reboot -p", null);
    public static readonly QuickAction LenovoEdl = new("联想 9008", "reboot edl", "oem edl");

    public static IReadOnlyList<QuickAction> All { get; } = new[]
    {
        WirelessDebug, SwitchSlotA, SwitchSlotB, SwitchSlotAuto,
        RebootSystem, RebootBootloader, RebootFastbootD, RebootRecovery,
        RebootEdl, RebootSideload, Shutdown, LenovoEdl
    };

    /// <summary>按快照与用户所选设备解析命令；目标设备不支持该操作时返回 null。</summary>
    public static QuickActionPlan? Resolve(QuickAction action, DeviceSnapshot? snapshot, string? preferredSerial = null)
    {
        if (snapshot is null) return null;
        var adbOnline = snapshot.AdbDevices
            .Where(x => AdbUsableStates.Contains(x.State, StringComparer.OrdinalIgnoreCase))
            .ToList();
        var fbOnline = snapshot.FastbootDevices;

        var target = !string.IsNullOrWhiteSpace(preferredSerial) &&
                     (adbOnline.Any(x => x.Serial == preferredSerial) || fbOnline.Contains(preferredSerial))
            ? preferredSerial
            : snapshot.Serial;
        if (string.IsNullOrWhiteSpace(target)) return null;

        if (adbOnline.Any(x => x.Serial == target) && action.AdbArgs is not null)
            return new QuickActionPlan("adb", target, action.AdbArgs);
        if (fbOnline.Contains(target) && action.FastbootArgs is not null)
            return new QuickActionPlan("fastboot", target, action.FastbootArgs);
        return null;
    }

    public static string SelfTest()
    {
        var fbOnly = new DeviceSnapshot(DeviceMode.Fastboot, "deadbeef",
            Array.Empty<(string, string)>(), new[] { "deadbeef" });
        var adbOnly = new DeviceSnapshot(DeviceMode.Poweron, "deadbeef",
            new[] { ("deadbeef", "device") }, Array.Empty<string>());

        var p = Resolve(RebootRecovery, fbOnly)
            ?? throw new InvalidOperationException("Fastboot 下重启 Recovery 未映射到 fastboot");
        if (p.Tool != "fastboot" || p.Serial != "deadbeef" || p.Args != "reboot recovery")
            throw new InvalidOperationException("Fastboot 重启 Recovery 命令错误");
        if (!p.BuildArguments().SequenceEqual(new[] { "-s", "deadbeef", "reboot", "recovery" }))
            throw new InvalidOperationException("Fastboot 参数序列错误");
        if (Resolve(WirelessDebug, fbOnly) is not null)
            throw new InvalidOperationException("Fastboot 下不应启用无线调试");
        if (Resolve(Shutdown, fbOnly) is not null)
            throw new InvalidOperationException("Fastboot 下不应启用 ADB 关机");
        if (Resolve(LenovoEdl, fbOnly)?.Args != "oem edl")
            throw new InvalidOperationException("Fastboot 下联想 9008 命令错误");

        p = Resolve(RebootRecovery, adbOnly)
            ?? throw new InvalidOperationException("ADB 下重启 Recovery 未映射到 adb");
        if (p.Tool != "adb" || p.Args != "reboot recovery")
            throw new InvalidOperationException("ADB 重启 Recovery 命令错误");
        if (Resolve(SwitchSlotA, adbOnly) is not null)
            throw new InvalidOperationException("ADB 下不应启用槽位切换");
        if (Resolve(Shutdown, adbOnly)?.Args != "shell reboot -p")
            throw new InvalidOperationException("ADB 关机命令错误");

        var dual = new DeviceSnapshot(DeviceMode.Poweron | DeviceMode.Fastboot, "a1",
            new[] { ("a1", "device") }, new[] { "b1" });
        if (Resolve(RebootSystem, dual, "b1") is not { Tool: "fastboot", Serial: "b1" })
            throw new InvalidOperationException("多设备时未按所选序列号路由到 fastboot");
        if (Resolve(RebootSystem, dual, "a1") is not { Tool: "adb", Serial: "a1" })
            throw new InvalidOperationException("多设备时未按所选序列号路由到 adb");
        if (Resolve(RebootSystem, null) is not null)
            throw new InvalidOperationException("无快照时不应生成命令");
        return "快捷操作路由自测通过：ADB/Fastboot 双模式映射、多设备序列号定向与不可用门禁";
    }
}

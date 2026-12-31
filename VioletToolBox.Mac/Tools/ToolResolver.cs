using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace VioletToolBox.Mac.Tools;

/// <summary>
/// 上游 Windows 工具到 macOS arm64 原生工具的映射与解析。
/// 上游代码中大量 .exe 调用（adb.exe / fastboot.exe / 7z.exe ...）在移植阶段
/// 通过本解析器转发到 PATH 或应用包内的原生二进制。
/// </summary>
public static class ToolResolver
{
    private static readonly Dictionary<string, string> WindowsToMac = new(StringComparer.OrdinalIgnoreCase)
    {
        ["adb.exe"] = "adb",
        ["fastboot.exe"] = "fastboot",
        ["scrcpy.exe"] = "scrcpy",
        ["scrcpy-server.exe"] = "scrcpy-server",
        ["7z.exe"] = "7z",
        ["aria2c.exe"] = "aria2c",
        ["magiskboot.exe"] = "magiskboot",
        ["lpmake.exe"] = "lpmake",
        ["ksud.exe"] = "ksud",
        ["kptools.exe"] = "kptools",
        ["avbtool.exe"] = "avbtool",
        ["violet_payload.exe"] = "violet_payload",
        ["python.exe"] = "python3",
    };

    private static readonly HashSet<string> WindowsOnly = new(StringComparer.OrdinalIgnoreCase)
    {
        "QSaharaServer.exe", "fh_loader.exe", "NDM.exe", "explorer.exe", "mmc.exe",
        "cmd.exe", "powershell.exe", "fix_usb3.bat", "GKIPatch.bat", "flash_all.bat"
    };

    public static string Resolve(string exeName)
    {
        if (WindowsOnly.Contains(exeName))
            throw new PlatformNotSupportedException($"工具 {exeName} 仅提供 Windows 版本，macOS 需使用跨平台替代实现。");
        if (WindowsToMac.TryGetValue(exeName, out var macName)) return macName;
        return exeName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exeName[..^4] : exeName;
    }

    public static string? FindInPath(string command)
    {
        var name = Resolve(command);
        if (name.Contains('/')) return File.Exists(name) ? name : null;
        var pathVar = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathVar.Split(Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            var candidate = Path.Combine(dir, name);
            if (File.Exists(candidate)) return candidate;
        }
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        // PATH 之后优先使用应用内嵌的 arm64 工具链，保证无 Homebrew 环境也可直接刷机
        foreach (var prefix in new[] { AppContext.BaseDirectory,
                     Path.Combine(AppContext.BaseDirectory, "toolchain", "bin"),
                     "/opt/homebrew/bin", "/usr/local/bin",
                     Path.Combine(home, ".edl-venv", "bin"), Path.Combine(home, ".local", "bin") })
        {
            var candidate = Path.Combine(prefix, name);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    public static IReadOnlyList<(string Name, string? Path)> Audit()
    {
        var names = new[]
        {
            "adb", "fastboot", "scrcpy", "7z", "aria2c", "magiskboot",
            "kptools", "ksud", "lpmake", "avbtool", "python3", "protoc", "edl"
        };
        var list = new List<(string, string?)>();
        foreach (var n in names) list.Add((n, FindInPath(n)));
        return list;
    }

    public static string Architecture =>
        $"{RuntimeInformation.OSDescription} / {RuntimeInformation.ProcessArchitecture}";
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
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
        // 内嵌工具 dyld 依赖库缺失时文件仍存在，需实际启动一次避免「假可用」误报
        var launchArgs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["adb"] = "version", ["fastboot"] = "--version", ["7z"] = "i",
            ["aria2c"] = "--version", ["scrcpy"] = "--version"
        };
        var baseDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var list = new List<(string, string?)>();
        foreach (var n in names)
        {
            var path = FindInPath(n);
            if (path is not null && launchArgs.TryGetValue(n, out var arg) &&
                path.StartsWith(baseDir, StringComparison.OrdinalIgnoreCase) && !CanLaunch(path, arg))
                path = null;
            list.Add((n, path));
        }
        return list;
    }

    private static bool CanLaunch(string path, string args)
    {
        try
        {
            var psi = new ProcessStartInfo(path, args)
            {
                UseShellExecute = false, RedirectStandardOutput = true,
                RedirectStandardError = true, CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            if (proc is null) return false;
            var stdout = proc.StandardOutput.ReadToEndAsync();
            var stderr = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(4000)) { try { proc.Kill(entireProcessTree: true); } catch { /* 已退出 */ } return false; }
            _ = stdout; _ = stderr;
            return proc.ExitCode == 0;
        }
        catch { return false; }
    }

    public static string Architecture =>
        $"{RuntimeInformation.OSDescription} / {RuntimeInformation.ProcessArchitecture}";
}

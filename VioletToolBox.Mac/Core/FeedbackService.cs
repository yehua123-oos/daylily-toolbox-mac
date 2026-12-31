using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace VioletToolBox.Mac.Core;

/// <summary>
/// 借鉴 AutumnBox ISoundService + INotificationManager 的操作反馈：
/// 任务完成提示音（ok.wav / afplay）与 macOS 桌面通知（osascript），均可独立开关。
/// 偏好持久化到 ~/.daylily-toolbox/sound 与 ~/.daylily-toolbox/notify；
/// 提示音默认关闭以避免打扰，通知默认开启。
/// </summary>
public static class FeedbackService
{
    private static readonly string SoundConfig = Path.Combine(AppGuard.ConfigDir, "sound");
    private static readonly string NotifyConfig = Path.Combine(AppGuard.ConfigDir, "notify");

    private static bool _soundEnabled = ReadFlag(SoundConfig, false);
    private static bool _notifyEnabled = ReadFlag(NotifyConfig, true);
    private static string? _soundPath;

    public static bool SoundEnabled => _soundEnabled;
    public static bool NotifyEnabled => _notifyEnabled;

    public static void SetSoundEnabled(bool value)
    {
        _soundEnabled = value;
        WriteFlag(SoundConfig, value);
        ToolboxLogger.Info("Feedback", $"操作提示音：{(value ? "开启" : "关闭")}");
    }

    public static void SetNotifyEnabled(bool value)
    {
        _notifyEnabled = value;
        WriteFlag(NotifyConfig, value);
        ToolboxLogger.Info("Feedback", $"桌面通知：{(value ? "开启" : "关闭")}");
    }

    private static bool ReadFlag(string path, bool fallback)
    {
        try
        {
            return File.Exists(path)
                ? File.ReadAllText(path).Trim().Equals("1", StringComparison.Ordinal)
                : fallback;
        }
        catch { return fallback; }
    }

    private static void WriteFlag(string path, bool value)
    {
        try
        {
            Directory.CreateDirectory(AppGuard.ConfigDir);
            File.WriteAllText(path, value ? "1" : "0", Encoding.UTF8);
        }
        catch { /* 偏好写盘失败不影响当前会话 */ }
    }

    /// <summary>提取秋之盒 ok.wav 到配置目录，供 afplay 复用。</summary>
    public static string? EnsureOkSound()
    {
        if (_soundPath is not null && File.Exists(_soundPath)) return _soundPath;
        var target = Path.Combine(AppGuard.ConfigDir, "ok.wav");
        try
        {
            if (!File.Exists(target))
            {
                Directory.CreateDirectory(AppGuard.ConfigDir);
                File.Copy(AutumnBoxToolsService.ExtractAsset("ok.wav", "ok"), target, true);
            }
            _soundPath = target;
            return target;
        }
        catch (Exception ex)
        {
            ToolboxLogger.Warn("Feedback", $"提示音资源提取失败：{ex.Message}");
            return null;
        }
    }

    /// <summary>播放操作完成提示音；未开启或播放失败时静默降级。</summary>
    public static bool PlayOk()
    {
        if (!_soundEnabled) return false;
        var sound = EnsureOkSound() ?? "/System/Library/Sounds/Ping.aiff";
        return Run("/usr/bin/afplay", new[] { sound }, 3000);
    }

    public static void Complete() => PlayOk();

    /// <summary>识别命令输出中的明确失败信号，避免失败操作也播放完成音效。</summary>
    public static bool LooksLikeFailure(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        return text.Contains("FAILED", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("error:", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("失败", StringComparison.Ordinal) ||
               text.Contains("错误", StringComparison.Ordinal) ||
               text.Contains("未找到", StringComparison.Ordinal) ||
               text.Contains("异常", StringComparison.Ordinal) ||
               text.Contains("无法", StringComparison.Ordinal);
    }

    /// <summary>按命令输出统一给出完成或告警反馈，供各页面本地按钮复用。</summary>
    public static void Finish(string? result)
    {
        if (LooksLikeFailure(result)) Warn("操作未成功，请查看日志");
        else Complete();
    }

    public static void Finish(int exitCode, string? output, string actionName)
    {
        if (exitCode != 0 || LooksLikeFailure(output)) Warn($"「{actionName}」失败（退出码 {exitCode}）");
        else Success($"「{actionName}」已完成");
    }

    public static string[] BuildNotificationArguments(string message, string title = "黄花菜工具箱")
        => new[] { "-e", $"display notification {EscapeAppleString(message)} with title {EscapeAppleString(title)}" };

    public static void Notify(string message, string title = "黄花菜工具箱")
    {
        if (!_notifyEnabled || string.IsNullOrWhiteSpace(message)) return;
        if (!Run("/usr/bin/osascript", BuildNotificationArguments(message, title), 4000))
            ToolboxLogger.Debug("Feedback", "桌面通知不可用（可能未授权），已忽略");
    }

    public static void Success(string message) { PlayOk(); Notify(message); }
    public static void Warn(string message) => Notify(message, "黄花菜工具箱 · 注意");

    /// <summary>AppleScript 字符串字面量转义（双引号与反斜杠）。</summary>
    public static string EscapeAppleString(string value)
        => "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", " ").Replace("\n", " ") + "\"";

    private static bool Run(string exe, string[] args, int timeoutMs)
    {
        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false, RedirectStandardError = true, CreateNoWindow = true
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p is null) return false;
            p.WaitForExit(timeoutMs);
            return p.HasExited && p.ExitCode == 0;
        }
        catch { return false; }
    }

    public static string SelfTest()
    {
        var escape = EscapeAppleString("刷入 \"boot_a\" 完成\n第二行");
        if (!escape.StartsWith("\"") || !escape.EndsWith("\"") ||
            !escape.Contains("\\\"boot_a\\\"") || escape.Contains('\n'))
            throw new InvalidOperationException("通知文本转义自测失败");
        var args = BuildNotificationArguments("刷入 \"boot_a\" 完成", "标题");
        if (args.Length != 2 || args[0] != "-e" || !args[1].Contains("\\\"boot_a\\\""))
            throw new InvalidOperationException("通知参数构造自测失败");
        if (!LooksLikeFailure("FAILED (remote: ...)" ) || !LooksLikeFailure("刷入失败：镜像校验错误") ||
            LooksLikeFailure("Sending 'boot_a' (65536 KB) OKAY"))
            throw new InvalidOperationException("失败信号识别自测失败");
        var oldSound = _soundEnabled;
        var oldNotify = _notifyEnabled;
        try
        {
            SetSoundEnabled(!oldSound);
            SetNotifyEnabled(!oldNotify);
            if (SoundEnabled == oldSound || NotifyEnabled == oldNotify ||
                !File.Exists(SoundConfig) || !File.Exists(NotifyConfig))
                throw new InvalidOperationException("反馈偏好持久化自测失败");
        }
        finally
        {
            SetSoundEnabled(oldSound);
            SetNotifyEnabled(oldNotify);
        }
        var embedded = typeof(FeedbackService).Assembly.GetManifestResourceNames()
            .Any(n => n.Contains("ok.wav", StringComparison.OrdinalIgnoreCase));
        if (!File.Exists(Path.Combine(AppContext.BaseDirectory, "Assets", "ok.wav")) && !embedded)
            throw new InvalidOperationException("ok.wav 提示音资源缺失");
        return "操作反馈自测通过：提示音资源、AppleScript 转义与偏好持久化";
    }
}

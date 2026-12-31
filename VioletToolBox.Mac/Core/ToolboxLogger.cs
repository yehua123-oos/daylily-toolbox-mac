using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace VioletToolBox.Mac.Core;

/// <summary>日志级别，借鉴 AutumnBox.Logging.Shared 的日志分级。</summary>
public enum LogLevel
{
    Debug = 0,
    Info = 1,
    Warn = 2,
    Error = 3
}

public sealed record LogEntry(DateTime Time, LogLevel Level, string Source, string Message)
{
    public string Format() => $"[{Time:HH:mm:ss}] [{Level.ToString().ToUpperInvariant(),-5}] [{Source}] {Message}";
}

/// <summary>
/// 应用级分级日志：内存环形缓冲供实时查看，按天追加落盘便于反馈。
/// 借鉴 AutumnBox.Logging.Management.LoggingManager / AsyncBufferedRealtimeFileLogger，
/// 但采用同步单行追加（无后台线程），避免退出时丢失最后几条记录。
/// </summary>
public static class ToolboxLogger
{
    private const int MaxMemory = 600;
    /// <summary>清空时通过 Appended 广播的刷新信号，不写入内存缓冲与磁盘。</summary>
    public const string ClearSignal = "__CLEAR__";
    private static readonly object Sync = new();
    private static readonly ConcurrentQueue<LogEntry> Memory = new();
    private static int _count;

    public static event Action<LogEntry>? Appended;

    public static void Write(LogLevel level, string source, string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        var entry = new LogEntry(DateTime.Now, level,
            string.IsNullOrWhiteSpace(source) ? "App" : source.Trim(), message.TrimEnd());
        try
        {
            lock (Sync)
            {
                // 环形缓冲的入队与计数必须在同一锁内，避免并发写入时计数漂移或误删新条目
                Memory.Enqueue(entry);
                while (Interlocked.Increment(ref _count) > MaxMemory && Memory.TryDequeue(out _))
                    Interlocked.Decrement(ref _count);
                Directory.CreateDirectory(AppGuard.LogDir);
                var file = Path.Combine(AppGuard.LogDir, $"toolbox-{entry.Time:yyyyMMdd}.log");
                File.AppendAllText(file, entry.Format() + Environment.NewLine, Encoding.UTF8);
            }
        }
        catch { /* 日志写盘失败不影响主流程 */ }
        try { Appended?.Invoke(entry); } catch { /* 订阅者异常隔离 */ }
    }

    public static void Debug(string source, string message) => Write(LogLevel.Debug, source, message);
    public static void Info(string source, string message) => Write(LogLevel.Info, source, message);
    public static void Warn(string source, string message) => Write(LogLevel.Warn, source, message);
    public static void Error(string source, string message) => Write(LogLevel.Error, source, message);

    /// <summary>按级别与关键字筛选，返回按时间正序的最近 limit 条记录。</summary>
    public static System.Collections.Generic.List<LogEntry> Snapshot(
        LogLevel minLevel = LogLevel.Debug, string keyword = "", int limit = 400)
    {
        var needle = keyword?.Trim();
        return Memory.Where(x => x.Level >= minLevel &&
                (string.IsNullOrEmpty(needle) ||
                 x.Message.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                 x.Source.Contains(needle, StringComparison.OrdinalIgnoreCase)))
            .TakeLast(Math.Max(1, Math.Min(limit, MaxMemory)))
            .ToList();
    }

    public static string Render(LogLevel minLevel = LogLevel.Debug, string keyword = "", int limit = 400)
        => string.Join(Environment.NewLine, Snapshot(minLevel, keyword, limit).Select(x => x.Format()));

    /// <summary>清空内存缓冲与当前应用日志文件，保留崩溃报告。</summary>
    public static void Clear()
    {
        lock (Sync)
        {
            while (Memory.TryDequeue(out _)) { }
            Interlocked.Exchange(ref _count, 0);
            try
            {
                if (Directory.Exists(AppGuard.LogDir))
                    foreach (var file in Directory.GetFiles(AppGuard.LogDir, "toolbox-*.log"))
                        File.Delete(file);
            }
            catch { /* 忽略清理失败 */ }
        }
        try { Appended?.Invoke(new LogEntry(DateTime.Now, LogLevel.Info, "Logger", ClearSignal)); }
        catch { /* 订阅者异常隔离，与 Write 保持一致 */ }
    }

    public static string SelfTest()
    {
        var temp = Path.Combine(Path.GetTempPath(), $"vtb-logger-{Guid.NewGuid():N}");
        var old = Environment.GetEnvironmentVariable("VIOLET_LOG_DIR");
        try
        {
            Environment.SetEnvironmentVariable("VIOLET_LOG_DIR", temp);
            while (Memory.TryDequeue(out _)) { }
            Interlocked.Exchange(ref _count, 0);
            Debug("SelfTest", "调试条目");
            Info("SelfTest", "安装完成");
            Warn("SelfTest", "权限不足");
            Error("SelfTest", "刷写失败");
            var all = Snapshot();
            if (all.Count != 4 || all[0].Level != LogLevel.Debug || all[3].Level != LogLevel.Error)
                throw new InvalidOperationException("分级日志缓冲自测失败");
            var warnOnly = Snapshot(LogLevel.Warn);
            if (warnOnly.Count != 2 || warnOnly[0].Message != "权限不足")
                throw new InvalidOperationException("日志级别筛选自测失败");
            var filtered = Snapshot(LogLevel.Debug, "刷写");
            if (filtered.Count != 1 || !filtered[0].Format().Contains("[ERROR]"))
                throw new InvalidOperationException("日志关键字筛选自测失败");
            var file = Directory.GetFiles(temp, "toolbox-*.log").SingleOrDefault();
            if (file is null || !File.ReadAllText(file).Contains("刷写失败"))
                throw new InvalidOperationException("日志按天落盘自测失败");
            var exported = AppGuard.ExportLogs();
            if (!File.Exists(exported) || !File.ReadAllText(exported).Contains("安装完成"))
                throw new InvalidOperationException("日志导出包含运行日志自测失败");
            File.Delete(exported);
            Clear();
            if (Snapshot().Count != 0)
                throw new InvalidOperationException("日志清空自测失败");
            if (Directory.GetFiles(temp, "toolbox-*.log").Length != 0)
                throw new InvalidOperationException("日志文件清理自测失败");
        }
        finally
        {
            Environment.SetEnvironmentVariable("VIOLET_LOG_DIR", old);
            try { Directory.Delete(temp, true); } catch { }
        }
        return "分级日志自测通过：级别/关键字筛选、按天落盘、导出与清空";
    }
}

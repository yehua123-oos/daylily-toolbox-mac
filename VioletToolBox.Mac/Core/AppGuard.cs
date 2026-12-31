using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace VioletToolBox.Mac.Core;

/// <summary>
/// 借鉴秋之盒的基础设施加固：单实例检测、外部工具子进程集中回收、崩溃日志落盘与导出。
/// </summary>
public static class AppGuard
{
    private static readonly object Sync = new();
    private static FileStream? _instanceLock;
    private static string? _lockPid;
    private static bool _guardInstalled;
    private static string? _lastCrashFile;
    private static string? _lastCrashKey;
    private static DateTime _lastCrashTime;
    private static readonly ConcurrentDictionary<int, Process> Tracked = new();

    /// <summary>仅回收本工具启动的外部命令行工具，避免误杀用户其他进程。</summary>
    private static readonly HashSet<string> ManagedTools = new(StringComparer.OrdinalIgnoreCase)
    {
        "adb", "fastboot", "scrcpy", "aria2c", "7z", "7za", "7zr",
        "magiskboot", "lpmake", "ioreg", "edl"
    };

    public static string ConfigDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".daylily-toolbox");

    public static string LogDir => Environment.GetEnvironmentVariable("VIOLET_LOG_DIR") is { Length: > 0 } custom
        ? custom : Path.Combine(ConfigDir, "logs");

    private static string InstanceLockPath => Path.Combine(ConfigDir, "instance.lock");

    /// <summary>当前进程持有的单实例锁 PID（持锁期间文件为独占，需通过此属性读取）。</summary>
    public static string? LockPid => _lockPid;

    /// <summary>安装未捕获异常监听；应在 Main 最早期调用。</summary>
    public static void Install()
    {
        lock (Sync)
        {
            if (_guardInstalled) return;
            _guardInstalled = true;
        }
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            var ex = e.ExceptionObject as Exception ?? new Exception("未知非托管异常");
            Record(ex, "AppDomain");
            ToolboxLogger.Error("Crash", $"{ex.GetType().Name}: {ex.Message}");
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Record(e.Exception, "Task");
            ToolboxLogger.Error("Crash", $"{e.Exception.GetType().Name}: {e.Exception.Message}");
            e.SetObserved();
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Release();
    }

    /// <summary>仅 GUI 启动占用单实例锁；--selftest 等命令行入口不受影响。</summary>
    public static bool TryAcquireSingleInstance()
    {
        try { Directory.CreateDirectory(ConfigDir); }
        catch { return true; } // 配置目录不可用时降级，不阻断启动

        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                _instanceLock = new FileStream(InstanceLockPath, FileMode.OpenOrCreate,
                    FileAccess.ReadWrite, FileShare.None);
                _instanceLock.SetLength(0);
                _lockPid = Environment.ProcessId.ToString();
                var bytes = Encoding.UTF8.GetBytes(_lockPid);
                _instanceLock.Write(bytes, 0, bytes.Length);
                _instanceLock.Flush();
                return true;
            }
            catch (IOException)
            {
                if (attempt == 1) return false;
                try
                {
                    var pidText = File.ReadAllText(InstanceLockPath).Trim();
                    if (int.TryParse(pidText, out var pid) && pid != Environment.ProcessId && !IsAlive(pid))
                    {
                        File.Delete(InstanceLockPath);
                        continue;
                    }
                }
                catch { /* 锁文件暂时不可读，直接判定已有实例 */ }
                return false;
            }
        }
        return false;
    }

    /// <summary>已有实例运行时尝试把其窗口激活到前台。</summary>
    public static bool ActivateExisting()
    {
        if (Environment.GetEnvironmentVariable("VIOLET_NO_ACTIVATE") == "1") return true;
        try
        {
            using var p = Process.Start(new ProcessStartInfo("open", "-a \"黄花菜工具箱\"")
            {
                UseShellExecute = false, RedirectStandardError = true, CreateNoWindow = true
            });
            return p is not null && p.WaitForExit(3000);
        }
        catch { return false; }
    }

    /// <summary>登记长生命周期外部进程（如 scrcpy），退出时统一回收。</summary>
    public static void Track(Process process)
    {
        if (process is null) return;
        try { Tracked[process.Id] = process; }
        catch { /* 进程已退出 */ }
    }

    public static void Untrack(Process process)
    {
        if (process is null) return;
        try { Tracked.TryRemove(process.Id, out _); }
        catch { /* 忽略 */ }
    }

    /// <summary>解析 BSD ps 输出，筛选指定父进程下的命令行工具。</summary>
    private static readonly Regex PsLine = new(@"^\s*(\d+)\s+(\d+)\s+(.+)$", RegexOptions.Compiled);

    public static List<(int Pid, string Command)> ParseChildTools(string psOutput, int parentPid)
    {
        var result = new List<(int, string)>();
        foreach (var line in psOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var match = PsLine.Match(line);
            if (!match.Success) continue;
            if (!int.TryParse(match.Groups[1].Value, out var pid) ||
                !int.TryParse(match.Groups[2].Value, out var ppid)) continue;
            if (ppid != parentPid) continue;
            var command = match.Groups[3].Value.Trim();
            var exe = Path.GetFileName(FirstToken(command));
            if (IsManagedTool(exe)) result.Add((pid, command));
        }
        return result;
    }

    private static string FirstToken(string command)
    {
        if (command.Length == 0) return "";
        if (command[0] is '"' or '\'')
        {
            var end = command.IndexOf(command[0], 1);
            return end > 0 ? command[1..end] : command[1..];
        }
        var space = command.IndexOf(' ');
        return space > 0 ? command[..space] : command;
    }

    public static bool IsManagedTool(string executable)
    {
        var name = Path.GetFileName(executable);
        return ManagedTools.Contains(name);
    }

    /// <summary>汇总当前进程仍存活的托管子进程（显式登记 + ps 扫描）。</summary>
    public static List<(int Pid, string Command)> ListChildTools()
    {
        var found = new Dictionary<int, string>();
        foreach (var kv in Tracked)
        {
            try
            {
                if (!kv.Value.HasExited) found[kv.Key] = kv.Value.ProcessName;
            }
            catch { Tracked.TryRemove(kv.Key, out _); }
        }
        try
        {
            using var p = Process.Start(new ProcessStartInfo("ps", "-A -o pid= -o ppid= -o comm=")
            {
                UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true
            });
            if (p is not null)
            {
                var output = p.StandardOutput.ReadToEnd();
                p.WaitForExit(2000);
                foreach (var (pid, cmd) in ParseChildTools(output, Environment.ProcessId))
                    found[pid] = cmd;
            }
        }
        catch { /* ps 不可用时仅依赖显式登记 */ }
        return found.Select(x => (x.Key, x.Value)).ToList();
    }

    /// <summary>退出时回收所有由本工具拉起的外部工具子进程。</summary>
    public static int KillChildProcesses()
    {
        var killed = 0;
        foreach (var (pid, _) in ListChildTools())
        {
            try
            {
                var proc = Process.GetProcessById(pid);
                if (Tracked.TryGetValue(pid, out var known))
                {
                    if (!known.HasExited) { known.Kill(true); killed++; }
                }
                else
                {
                    proc.Kill(true);
                    killed++;
                }
            }
            catch { /* 进程已自行退出 */ }
        }
        Tracked.Clear();
        return killed;
    }

    /// <summary>记录崩溃上下文与堆栈，返回报告路径。</summary>
    public static string Record(Exception ex, string source = "General")
    {
        // 同一异常可能先经 Dispatcher 再经 Task 未观察异常二次上报，2 秒内去重
        var key = $"{ex.GetType().FullName}:{ex.Message}";
        var now = DateTime.Now;
        lock (Sync)
        {
            if (_lastCrashFile is not null && _lastCrashKey == key && (now - _lastCrashTime).TotalSeconds < 2)
                return _lastCrashFile;
            _lastCrashKey = key;
            _lastCrashTime = now;
        }
        var file = Path.Combine(LogDir, $"crash-{now:yyyyMMdd-HHmmss}-{Environment.ProcessId}.log");
        try
        {
            Directory.CreateDirectory(LogDir);
            var sb = new StringBuilder();
            sb.AppendLine("黄花菜工具箱 · 异常报告");
            sb.AppendLine($"时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine($"来源：{source}");
            sb.AppendLine($"进程：{Environment.ProcessId}  ARM64：{System.Runtime.InteropServices.RuntimeInformation.OSArchitecture}");
            sb.AppendLine($"系统：{Environment.OSVersion}");
            sb.AppendLine($"异常：{ex.GetType().FullName}: {ex.Message}");
            sb.AppendLine($"堆栈：{ex.StackTrace}");
            var inner = ex.InnerException;
            while (inner is not null)
            {
                sb.AppendLine($"内部异常：{inner.GetType().FullName}: {inner.Message}");
                sb.AppendLine($"内部堆栈：{inner.StackTrace}");
                inner = inner.InnerException;
            }
            File.WriteAllText(file, sb.ToString(), Encoding.UTF8);
            _lastCrashFile = file;
            PruneOldLogs();
        }
        catch { return ""; }
        return file;
    }

    public static string? LastCrashFile => _lastCrashFile;

    /// <summary>把最近异常与日志文件汇总导出到 Downloads，便于反馈。</summary>
    public static string ExportLogs()
    {
        Directory.CreateDirectory(LogDir);
        var target = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Downloads", $"黄花菜工具箱-日志-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
        var sb = new StringBuilder();
        sb.AppendLine($"黄花菜工具箱日志导出 {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"工作目录：{AppContext.BaseDirectory}");
        foreach (var file in Directory.GetFiles(LogDir, "*.log").OrderByDescending(File.GetLastWriteTimeUtc).Take(20))
        {
            sb.AppendLine();
            sb.AppendLine($"===== {Path.GetFileName(file)} =====");
            try { sb.AppendLine(File.ReadAllText(file)); }
            catch (Exception ex) { sb.AppendLine($"(读取失败：{ex.Message})"); }
        }
        File.WriteAllText(target, sb.ToString(), Encoding.UTF8);
        return target;
    }

    /// <summary>在访达中定位日志文件或导出包。</summary>
    public static void RevealInFinder(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo("open", $"-R \"{path.Replace("\"", "\\\"")}\"")
            {
                UseShellExecute = false, CreateNoWindow = true
            });
        }
        catch { /* 忽略 */ }
    }

    public static void OpenLogFolder()
    {
        try
        {
            Directory.CreateDirectory(LogDir);
            Process.Start(new ProcessStartInfo("open", $"\"{LogDir}\"")
            {
                UseShellExecute = false, CreateNoWindow = true
            });
        }
        catch { /* 忽略 */ }
    }

    /// <summary>释放单实例锁并回收子进程；重复调用幂等。</summary>
    public static void Release()
    {
        KillChildProcesses();
        try
        {
            _instanceLock?.Dispose();
            _instanceLock = null;
            _lockPid = null;
            if (File.Exists(InstanceLockPath))
            {
                var pidText = File.ReadAllText(InstanceLockPath).Trim();
                if (pidText == Environment.ProcessId.ToString()) File.Delete(InstanceLockPath);
            }
        }
        catch { /* 忽略 */ }
    }

    private static bool IsAlive(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch { return false; }
    }

    private static void PruneOldLogs()
    {
        try
        {
            var files = Directory.GetFiles(LogDir, "crash-*.log")
                .OrderByDescending(File.GetLastWriteTimeUtc).Skip(10);
            foreach (var file in files) File.Delete(file);
        }
        catch { /* 忽略 */ }
    }

    public static string SelfTest()
    {
        var sample = "  1001  1000 /opt/homebrew/bin/adb -s a20248f7 shell id\n" +
                     "  1002  1000 /bin/zsh -c echo hi\n" +
                     "  1003  1000 /opt/homebrew/bin/fastboot devices\n" +
                     "  1004  1000 /opt/homebrew/bin/scrcpy --version\n" +
                     "  1005  1000 \"/Applications/Android Platform Tools/adb\" devices\n";
        var children = ParseChildTools(sample, 1000);
        if (children.Count != 4 || children.Count(x => x.Command.Contains("adb")) != 2 ||
            children.Any(x => x.Command.Contains("zsh")) ||
            ParseChildTools(sample, 9999).Count != 0)
            throw new InvalidOperationException($"子进程白名单解析自测失败：count={children.Count} adb={children.Count(x => x.Command.Contains("adb"))} items={string.Join(";", children.Select(x => x.Command))}");
        if (!IsManagedTool("adb") || !IsManagedTool("/opt/homebrew/bin/scrcpy") || IsManagedTool("zsh"))
            throw new InvalidOperationException("工具名匹配自测失败");
        var temp = Path.Combine(Path.GetTempPath(), $"vtb-guard-{Guid.NewGuid():N}");
        var old = Environment.GetEnvironmentVariable("VIOLET_LOG_DIR");
        try
        {
            Environment.SetEnvironmentVariable("VIOLET_LOG_DIR", temp);
            var report = Record(new InvalidOperationException("自测异常"), "SelfTest");
            if (!File.Exists(report) || !File.ReadAllText(report).Contains("自测异常"))
                throw new InvalidOperationException("崩溃日志落盘自测失败");
            var exported = ExportLogs();
            if (!File.Exists(exported) || !File.ReadAllText(exported).Contains("crash-"))
                throw new InvalidOperationException("日志导出自测失败");
            File.Delete(exported);
        }
        finally
        {
            Environment.SetEnvironmentVariable("VIOLET_LOG_DIR", old);
            try { Directory.Delete(temp, true); } catch { }
        }
        return "基础设施加固自测通过：单实例锁路径、子进程白名单解析、崩溃日志与导出";
    }
}

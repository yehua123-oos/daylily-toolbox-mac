using System;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace VioletToolBox.Mac.Tools;

/// <summary>
/// 跨平台进程执行器，替代上游大量 Process.Start("cmd.exe", ...) 调用。
/// </summary>
public sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError);

public static class ProcessRunner
{
    public static async Task<ProcessResult> RunAsync(
        string exe,
        string arguments = "",
        string? workingDirectory = null,
        Action<string>? onOutput = null,
        CancellationToken cancellationToken = default)
    {
        var resolved = ToolResolver.FindInPath(exe) ?? throw new FileNotFoundException($"未找到工具：{exe}");
        var psi = new ProcessStartInfo(resolved, arguments)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory ?? AppContext.BaseDirectory,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        using var proc = new Process { StartInfo = psi };
        proc.Start();
        var stderrTask = proc.StandardError.ReadToEndAsync(cancellationToken);
        // 同一 StandardOutput 流只能由一个读取器消费：onOutput 模式下逐行读取并同时累积结果
        var stdoutTask = onOutput is null
            ? proc.StandardOutput.ReadToEndAsync(cancellationToken)
            : Task.Run(async () =>
            {
                var sb = new StringBuilder();
                string? line;
                while ((line = await proc.StandardOutput.ReadLineAsync(cancellationToken)) is not null)
                {
                    sb.AppendLine(line);
                    try { onOutput(line); } catch { /* 回调异常不影响进程输出读取 */ }
                }
                return sb.ToString();
            }, cancellationToken);
        try { await proc.WaitForExitAsync(cancellationToken); }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch { /* 已退出 */ }
            throw;
        }
        var stdout = await stdoutTask;
        var stderr = await stderrTask;
        return new ProcessResult(proc.ExitCode, stdout, stderr);
    }
}

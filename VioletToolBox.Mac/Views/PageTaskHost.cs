using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using System;
using System.Threading.Tasks;
using VioletToolBox.Mac.Core;

namespace VioletToolBox.Mac.Views;

/// <summary>
/// 借鉴 AutumnBox ILeafUI 的统一任务宿主：收敛按钮防重入、日志输出、异常提示、
/// 二次确认与一键复制日志，供各功能页复用。
/// </summary>
public static class PageTaskHost
{
    public static TextBox CreateLog(double height = 180) => new()
    {
        IsReadOnly = true, AcceptsReturn = true, Height = height, Classes = { "page-caption" },
        FontFamily = new FontFamily("Menlo, monospace"), TextWrapping = TextWrapping.Wrap,
        Background = AppTheme.Brush("#F5EBD9"), Foreground = AppTheme.Brush("#473828")
    };

    public static void AppendLog(TextBox? box, string text, LogLevel level = LogLevel.Info)
    {
        ToolboxLogger.Write(level, "UI", text);
        Dispatcher.UIThread.Post(() =>
        {
            if (box is null) return;
            box.Text += $"[{DateTime.Now:HH:mm:ss}] {text}\n";
            if (box.IsFocused) box.CaretIndex = int.MaxValue;
        });
    }

    /// <summary>创建带防重入与异常收敛的按钮；action 返回的可选文本会写入统一日志。</summary>
    public static Button CreateButton(string label, Func<Task<string?>> action, TextBox? log = null)
    {
        var btn = new Button { Content = label, Padding = new Thickness(12, 6) };
        btn.Click += async (_, _) =>
        {
            btn.IsEnabled = false;
            try
            {
                var result = await action();
                if (!string.IsNullOrWhiteSpace(result)) AppendLog(log, result);
                FeedbackService.Finish(result);
            }
            catch (Exception ex)
            {
                AppendLog(log, $"异常：{ex.Message}", LogLevel.Error);
                FeedbackService.Warn($"操作异常：{ex.Message}");
            }
            finally { btn.IsEnabled = true; }
        };
        return btn;
    }

    /// <summary>统一的 Yes/No 确认对话框（对应 ILeafUI.DoYN）。</summary>
    public static Task<bool> ConfirmAsync(Window owner, string message, string title = "确认操作")
    {
        var tcs = new TaskCompletionSource<bool>();
        var yes = new Button { Content = "确认", Padding = new Thickness(16, 6), HorizontalAlignment = HorizontalAlignment.Right };
        var no = new Button { Content = "取消", Padding = new Thickness(16, 6) };
        var dialog = new Window
        {
            Title = title,
            Width = 440,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = AppTheme.Brush("#FBF6EC"),
            Foreground = AppTheme.Brush("#473828"),
            Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 16,
                Children =
                {
                    new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap,
                        Foreground = AppTheme.Brush("#473828"), FontSize = 14 },
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal, Spacing = 10,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Children = { no, yes }
                    }
                }
            }
        };
        yes.Click += (_, _) => { tcs.TrySetResult(true); dialog.Close(); };
        no.Click += (_, _) => { tcs.TrySetResult(false); dialog.Close(); };
        dialog.Closed += (_, _) => tcs.TrySetResult(false);
        dialog.ShowDialog(owner);
        return tcs.Task;
    }

    public static async Task CopyLogAsync(TextBox? box, TopLevel? top)
    {
        if (top?.Clipboard is null || box is null) return;
        await top.Clipboard.SetTextAsync(box.Text ?? "");
        AppendLog(box, "日志已复制到剪贴板");
    }
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;
using VioletToolBox.Mac.Core;
using VioletToolBox.Mac.Views;

namespace VioletToolBox.Mac;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            Dispatcher.UIThread.UnhandledException += (_, e) =>
            {
                var file = AppGuard.Record(e.Exception, "Dispatcher");
                ToolboxLogger.Error("Crash", $"{e.Exception.GetType().Name}: {e.Exception.Message}");
                e.Handled = true;
                ShowCrashWindow(file);
            };
            AppTheme.Initialize(this);
            desktop.MainWindow = new MainWindow();
        }
        base.OnFrameworkInitializationCompleted();
    }

    private static void ShowCrashWindow(string file)
    {
        var win = new Window
        {
            Title = "黄花菜工具箱 · 异常",
            Width = 520, Height = 220,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Background = AppTheme.Brush("#FBF6EC"),
            Foreground = AppTheme.Brush("#3B2D1F")
        };
        var export = new Button { Content = "导出日志到「下载」目录", Padding = new Thickness(12, 6), HorizontalAlignment = HorizontalAlignment.Left };
        export.Click += (_, _) => AppGuard.RevealInFinder(AppGuard.ExportLogs());
        win.Content = new StackPanel
        {
            Margin = new Thickness(22), Spacing = 12,
            Children =
            {
                new TextBlock { Text = "发生未预期异常，已记录详细堆栈。程序将继续运行，可导出日志反馈。", Foreground = AppTheme.Brush("#3B2D1F"), TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = file, Foreground = AppTheme.Brush("#A96A2B"), TextWrapping = TextWrapping.Wrap },
                export
            }
        };
        win.Show();
    }
}

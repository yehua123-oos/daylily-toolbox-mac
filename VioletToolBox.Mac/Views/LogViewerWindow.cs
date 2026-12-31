using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using System;
using VioletToolBox.Mac.Core;

namespace VioletToolBox.Mac.Views;

/// <summary>
/// 借鉴 AutumnBox「Debug Window / VMLog」的实时日志查看窗口：
/// 支持级别与关键字筛选、自动追加、复制、导出与清空，主题随全局设置切换。
/// </summary>
public sealed class LogViewerWindow : Window
{
    private readonly ComboBox _level;
    private readonly TextBox _keyword, _view;
    private readonly Button _refresh, _copy, _export, _clear;
    private bool _closed;

    public LogViewerWindow()
    {
        Title = "黄花菜工具箱 · 日志";
        Width = 900;
        Height = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = AppTheme.Brush("#FBF6EC");
        Foreground = AppTheme.Brush("#3B2D1F");

        _level = new ComboBox
        {
            Width = 110,
            ItemsSource = new[] { "全部", "Debug", "Info", "Warn", "Error" },
            SelectedIndex = 0
        };
        _keyword = new TextBox { Watermark = "筛选关键字", Width = 220 };
        _refresh = new Button { Content = "刷新", Padding = new Thickness(12, 6) };
        _copy = new Button { Content = "复制", Padding = new Thickness(12, 6) };
        _export = new Button { Content = "导出", Padding = new Thickness(12, 6) };
        _clear = new Button { Content = "清空", Padding = new Thickness(12, 6) };

        _view = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            FontFamily = new FontFamily("Menlo, monospace"),
            FontSize = 12.5,
            TextWrapping = TextWrapping.NoWrap,
            Background = AppTheme.Brush("#F5EBD9"),
            Foreground = AppTheme.Brush("#473828"),
            BorderBrush = PageDecor.SoftLineBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6)
        };

        _level.SelectionChanged += (_, _) => Refresh();
        _keyword.KeyUp += (_, _) => Refresh();
        _refresh.Click += (_, _) => Refresh();
        _copy.Click += async (_, _) =>
        {
            if (Clipboard is not null) await Clipboard.SetTextAsync(_view.Text ?? "");
        };
        _export.Click += (_, _) =>
        {
            try { AppGuard.RevealInFinder(AppGuard.ExportLogs()); }
            catch (Exception ex) { ToolboxLogger.Error("LogViewer", $"导出失败：{ex.Message}"); }
        };
        _clear.Click += (_, _) => ToolboxLogger.Clear();

        var topBar = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 10),
            Children = { _level, _keyword, _refresh, _copy, _export, _clear }
        };
        var scroll = new ScrollViewer
        {
            Content = _view,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        Content = new Grid
        {
            Margin = new Thickness(16),
            RowDefinitions = new RowDefinitions { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star) },
            Children = { topBar, scroll }
        };
        Grid.SetRow(topBar, 0);
        Grid.SetRow(scroll, 1);

        ToolboxLogger.Appended += OnAppended;
        Closed += (_, _) =>
        {
            _closed = true;
            ToolboxLogger.Appended -= OnAppended;
            AppTheme.Changed -= OnThemeChanged;
        };
        AppTheme.Changed += OnThemeChanged;
        Refresh();
    }

    private LogLevel SelectedLevel => _level.SelectedIndex switch
    {
        1 => LogLevel.Debug, 2 => LogLevel.Info, 3 => LogLevel.Warn, 4 => LogLevel.Error,
        _ => LogLevel.Debug
    };

    private void OnAppended(LogEntry entry)
    {
        if (_closed) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_closed) return;
            if (entry.Message == ToolboxLogger.ClearSignal)
            {
                _view.Text = "";
                return;
            }
            if (entry.Level < SelectedLevel) return;
            var keyword = _keyword.Text?.Trim() ?? "";
            if (keyword.Length > 0 &&
                !entry.Message.Contains(keyword, StringComparison.OrdinalIgnoreCase) &&
                !entry.Source.Contains(keyword, StringComparison.OrdinalIgnoreCase)) return;
            _view.Text += entry.Format() + Environment.NewLine;
            _view.CaretIndex = int.MaxValue;
        });
    }

    private void Refresh() => Dispatcher.UIThread.Post(() =>
    {
        if (_closed) return;
        _view.Text = ToolboxLogger.Render(SelectedLevel, _keyword.Text ?? "");
        _view.CaretIndex = int.MaxValue;
    });

    private void OnThemeChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (_closed) return;
        Background = AppTheme.Brush("#FBF6EC");
        Foreground = AppTheme.Brush("#3B2D1F");
        _view.Background = AppTheme.Brush("#F5EBD9");
        _view.Foreground = AppTheme.Brush("#473828");
        _view.BorderBrush = PageDecor.SoftLineBrush;
    });
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Threading;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using VioletToolBox.Mac.Core;

namespace VioletToolBox.Mac.Views;

/// <summary>设置窗口与主窗口之间的同步契约，避免直接耦合窗口内部控件。</summary>
public interface ISettingsHost
{
    bool IsGroupCollapsed(string group);
    void SetGroupCollapsed(string group, bool collapsed);
    void RefreshDeviceSelection();
}

/// <summary>
/// 借鉴 AutumnBox VMSettingsDialog / ISettings 的集中设置窗口：
/// 主题、语言、侧栏折叠、设备选择与日志入口统一可视化管理，无需手工编辑配置文件。
/// </summary>
public sealed class SettingsWindow : Window
{
    private readonly ISettingsHost? _host;
    private readonly RadioButton _light, _dark, _system, _zh, _en;
    private readonly Dictionary<string, CheckBox> _groups = new();
    private readonly CheckBox _sound, _notify;
    private readonly List<Action> _themeRefresh = new();
    private readonly ComboBox _devices;
    private bool _closed;
    private bool _loadingDevices;

    public SettingsWindow(ISettingsHost? host = null)
    {
        _host = host;
        Title = "黄花菜工具箱 · 设置";
        Width = 560;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = AppTheme.Brush("#FBF6EC");
        Foreground = AppTheme.Brush("#3B2D1F");

        _light = new RadioButton { Content = "亮色", IsChecked = AppTheme.Mode == ThemeMode.Light, Margin = new Thickness(0, 0, 18, 0) };
        _dark = new RadioButton { Content = "暗色", IsChecked = AppTheme.Mode == ThemeMode.Dark, Margin = new Thickness(0, 0, 18, 0) };
        _system = new RadioButton { Content = "跟随系统", IsChecked = AppTheme.Mode == ThemeMode.System };
        _light.Click += (_, _) => AppTheme.SetMode(ThemeMode.Light);
        _dark.Click += (_, _) => AppTheme.SetMode(ThemeMode.Dark);
        _system.Click += (_, _) => AppTheme.SetMode(ThemeMode.System);

        var loc = LocalizationService.Instance;
        _zh = new RadioButton { Content = "简体中文", IsChecked = !loc.IsEnglish, Margin = new Thickness(0, 0, 18, 0) };
        _en = new RadioButton { Content = "English", IsChecked = loc.IsEnglish };
        _zh.Click += (_, _) => { if (!loc.IsEnglish) loc.Toggle(); };
        _en.Click += (_, _) => { if (loc.IsEnglish) loc.Toggle(); };

        foreach (var group in MainWindow.CollapsibleGroups)
        {
            var cb = new CheckBox
            {
                Content = group,
                IsChecked = _host?.IsGroupCollapsed(group) ?? false,
                Margin = new Thickness(0, 0, 20, 0)
            };
            cb.Click += (_, _) => _host?.SetGroupCollapsed(group, cb.IsChecked == true);
            _groups[group] = cb;
        }

        _devices = new ComboBox { Width = 340, HorizontalAlignment = HorizontalAlignment.Left };
        _devices.SelectionChanged += (_, _) =>
        {
            if (_loadingDevices || _devices.SelectedItem is not string text) return;
            var serial = text.StartsWith("自动") ? null : text.Split(' ', 2)[0];
            DeviceStateMonitor.SetSelectedSerial(serial);
            _host?.RefreshDeviceSelection();
            ToolboxLogger.Info("Settings", serial is null ? "设备选择：自动" : $"设备选择：{serial}");
        };
        _ = LoadDevicesAsync();

        _sound = new CheckBox { Content = "操作提示音", IsChecked = FeedbackService.SoundEnabled };
        _sound.Click += (_, _) => FeedbackService.SetSoundEnabled(_sound.IsChecked == true);
        _notify = new CheckBox { Content = "桌面通知", IsChecked = FeedbackService.NotifyEnabled };
        _notify.Click += (_, _) => FeedbackService.SetNotifyEnabled(_notify.IsChecked == true);

        var stack = new StackPanel { Margin = new Thickness(20), Spacing = 12 };
        stack.Children.Add(Section("外观", new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 4,
            Children = { _light, _dark, _system }
        }));
        stack.Children.Add(Section("语言", new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 4,
            Children = { _zh, _en }
        }));
        var groupRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        foreach (var cb in _groups.Values) groupRow.Children.Add(cb);
        stack.Children.Add(Section("侧栏折叠", groupRow));
        stack.Children.Add(Section("默认设备", new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { _devices, Btn("刷新", () => LoadDevicesAsync()) }
        }));
        stack.Children.Add(Section("反馈", new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 12,
            Children =
            {
                _sound, _notify,
                Btn("测试提示音", () => { FeedbackService.PlayOk(); return Task.CompletedTask; }),
                Btn("测试通知", () => { FeedbackService.Notify("这是一条测试通知"); return Task.CompletedTask; })
            }
        }));
        stack.Children.Add(Section("日志", new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children =
            {
                Btn("日志查看器", () => { new LogViewerWindow().Show(this); return Task.CompletedTask; }),
                Btn("导出日志", () => { AppGuard.RevealInFinder(AppGuard.ExportLogs()); return Task.CompletedTask; }),
                Btn("打开目录", () => { AppGuard.OpenLogFolder(); return Task.CompletedTask; }),
                Btn("清空日志", () => { ToolboxLogger.Clear(); return Task.CompletedTask; })
            }
        }));
        Content = new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

        loc.Changed += SyncLanguage;
        AppTheme.Changed += OnThemeChanged;
        Closed += (_, _) =>
        {
            _closed = true;
            loc.Changed -= SyncLanguage;
            AppTheme.Changed -= OnThemeChanged;
        };
    }

    private Border Section(string title, Control body)
    {
        var heading = new TextBlock
        {
            Text = title, FontSize = 15, FontWeight = Avalonia.Media.FontWeight.SemiBold
        };
        var border = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14),
            Child = new StackPanel { Spacing = 8, Children = { heading, body } }
        };
        void Apply()
        {
            heading.Foreground = AppTheme.Brush("#A96A2B");
            border.Background = AppTheme.Brush("#D9FCF6EA");
            border.BorderBrush = PageDecor.CardLineBrush;
        }
        _themeRefresh.Add(Apply);
        Apply();
        return border;
    }

    private static Button Btn(string label, Func<Task> action)
    {
        var btn = new Button { Content = label, Padding = new Thickness(12, 6) };
        btn.Click += async (_, _) =>
        {
            btn.IsEnabled = false;
            try { await action(); }
            catch (Exception ex) { ToolboxLogger.Error("Settings", $"{label}失败：{ex.Message}"); }
            finally { btn.IsEnabled = true; }
        };
        return btn;
    }

    private async Task LoadDevicesAsync()
    {
        try
        {
            var snapshot = await DeviceStateMonitor.CaptureAsync();
            var entries = new List<string> { "自动选择首台设备" };
            entries.AddRange(snapshot.Entries.Select(e => e.Label));
            var current = DeviceStateMonitor.SelectedSerial is null
                ? entries[0]
                : entries.FirstOrDefault(x => x.StartsWith(DeviceStateMonitor.SelectedSerial + " ", StringComparison.Ordinal))
                  ?? entries[0];
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (_closed) return;
                _loadingDevices = true;
                try
                {
                    _devices.ItemsSource = entries;
                    _devices.SelectedItem = current;
                }
                finally { _loadingDevices = false; }
            });
        }
        catch (Exception ex) { ToolboxLogger.Warn("Settings", $"设备列表读取失败：{ex.Message}"); }
    }

    private void SyncLanguage() => Dispatcher.UIThread.Post(() =>
    {
        if (_closed) return;
        _zh.IsChecked = !LocalizationService.Instance.IsEnglish;
        _en.IsChecked = LocalizationService.Instance.IsEnglish;
        foreach (var kv in _groups)
            kv.Value.Content = LocalizationService.Instance.T(kv.Key);
    });

    private void OnThemeChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (_closed) return;
        Background = AppTheme.Brush("#FBF6EC");
        Foreground = AppTheme.Brush("#3B2D1F");
        foreach (var apply in _themeRefresh) apply();
        _light.IsChecked = AppTheme.Mode == ThemeMode.Light;
        _dark.IsChecked = AppTheme.Mode == ThemeMode.Dark;
        _system.IsChecked = AppTheme.Mode == ThemeMode.System;
    });

    public static string SelfTest()
    {
        if (MainWindow.CollapsibleGroups.Length != 3 ||
            !MainWindow.CollapsibleGroups.Contains("刷写功能") ||
            MainWindow.CollapsibleGroups.Contains("主页"))
            throw new InvalidOperationException("设置页可折叠分组声明自测失败");
        return "设置窗口契约自测通过：可折叠分组与偏好主机接口";
    }
}

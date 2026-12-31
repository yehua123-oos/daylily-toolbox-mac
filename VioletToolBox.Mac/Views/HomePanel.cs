using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using VioletToolBox.Mac.Core;

namespace VioletToolBox.Mac.Views;

/// <summary>对齐上游 MainWindow.xaml「主页」：设备信息、存储/内存用量、模式状态与快捷操作。</summary>
public sealed class HomePanel : UserControl
{
    private readonly DeviceInfoService _service;
    private readonly TextBlock _summary, _status, _storage, _memory, _battery, _selinux;
    private readonly TextBlock _brandModel, _codename, _android, _resolution, _serialText, _modeText;
    private readonly TextBlock _storagePct, _memoryPct;
    private readonly ProgressBar _storageBar, _memoryBar;
    private readonly ComboBox _device;
    private readonly TextBox _log;
    private readonly CheckBox _detectToggle;
    private readonly Button _refresh, _saveInfo, _wireless, _switchA, _switchB, _switchAuto,
        _rebootSystem, _rebootBootloader, _rebootFastbootD, _rebootRecovery, _rebootEdl,
        _rebootSideload, _rebootShutdown, _rebootLenovoEdl;
    private readonly Dictionary<Button, Core.QuickAction> _quickActions = new();
    private readonly Grid _modeGrid;
    private DeviceInfoService.DeviceSnapshot? _snapshot;
    private Core.DeviceSnapshot? _lastMonitor;
    private Dictionary<string, string> _modes = new();
    private bool _refreshing;
    private string? _autoSelectedSerial;
    private readonly Action<Core.DeviceSnapshot> _onDeviceChanged;

    public HomePanel()
    {
        _service = new DeviceInfoService(AppendLog);
        _summary = new TextBlock { Text = "未检测到 ADB 设备", Classes = { "page-card-title" }, Foreground = AppTheme.Brush("#A96A2B"), TextWrapping = TextWrapping.Wrap };
        _status = new TextBlock { Text = "等待检测", Foreground = AppTheme.Brush("#87725C") };
        _storage = new TextBlock { Text = "内部存储", Classes = { "page-caption" }, Foreground = AppTheme.Brush("#87725C") };
        _memory = new TextBlock { Text = "运行内存", Classes = { "page-caption" }, Foreground = AppTheme.Brush("#87725C") };
        _storagePct = new TextBlock { Text = "—", Foreground = AppTheme.Brush("#54432F"), HorizontalAlignment = HorizontalAlignment.Right };
        _memoryPct = new TextBlock { Text = "—", Foreground = AppTheme.Brush("#54432F"), HorizontalAlignment = HorizontalAlignment.Right };
        _storageBar = new ProgressBar { Minimum = 0, Maximum = 100, Height = 8, Foreground = AppTheme.Brush("#C98F4E"), Background = AppTheme.Brush("#EADCC6") };
        _memoryBar = new ProgressBar { Minimum = 0, Maximum = 100, Height = 8, Foreground = AppTheme.Brush("#C98F4E"), Background = AppTheme.Brush("#EADCC6") };
        _brandModel = DashValue();
        _codename = DashValue();
        _android = DashValue();
        _resolution = DashValue();
        _serialText = DashValue();
        _battery = DashValue();
        _selinux = DashValue();
        _modeText = DashValue();
        _detectToggle = new CheckBox { Content = "设备检测", IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
        _detectToggle.Checked += (_, _) => _refresh.IsEnabled = true;
        _detectToggle.Unchecked += (_, _) => { _refresh.IsEnabled = false; _status.Text = "设备检测已关闭"; };
        _summary.PointerPressed += async (_, _) =>
        {
            if (_snapshot is null) return;
            try
            {
                await TopLevel.GetTopLevel(this)!.Clipboard!.SetTextAsync(DeviceInfoService.BuildReport(_snapshot, _modes));
                _status.Text = "已复制设备信息";
            }
            catch (Exception ex) { AppendLog($"复制失败：{ex.Message}"); }
        };
        _device = new ComboBox { Width = 220, PlaceholderText = "选择设备" };
        _device.SelectionChanged += async (_, _) =>
        {
            if (_refreshing || _device.SelectedItem is not string serial || serial == _autoSelectedSerial) return;
            DeviceStateMonitor.SetSelectedSerial(serial);
            await RefreshAsync();
        };
        _log = new TextBox
        {
            IsReadOnly = true, AcceptsReturn = true, Height = 200, Classes = { "page-caption" },
            FontFamily = new FontFamily("Menlo, monospace"), TextWrapping = TextWrapping.Wrap,
            Background = AppTheme.Brush("#F5EBD9"), Foreground = AppTheme.Brush("#473828")
        };
        _modeGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*,*,*"), Margin = new Thickness(0, 4) };

        _refresh = Btn("刷新设备", () => RefreshAsync());
        _saveInfo = Btn("保存设备信息", () => SaveInfoAsync());
        _wireless = Btn("无线调试（adb tcpip 5555）", () => RunQuickAsync(Core.QuickActionService.WirelessDebug));
        _switchA = Btn("切换槽位 A", () => RunQuickAsync(Core.QuickActionService.SwitchSlotA));
        _switchB = Btn("切换槽位 B", () => RunQuickAsync(Core.QuickActionService.SwitchSlotB));
        _switchAuto = Btn("自动切换另一槽位", () => SwitchOppositeSlotAsync());
        _rebootSystem = Btn("重启系统", () => RunQuickAsync(Core.QuickActionService.RebootSystem));
        _rebootBootloader = Btn("重启 Bootloader", () => RunQuickAsync(Core.QuickActionService.RebootBootloader));
        _rebootFastbootD = Btn("重启 FastbootD", () => RunQuickAsync(Core.QuickActionService.RebootFastbootD));
        _rebootRecovery = Btn("重启 Recovery", () => RunQuickAsync(Core.QuickActionService.RebootRecovery));
        _rebootEdl = Btn("重启 9008", () => RunQuickAsync(Core.QuickActionService.RebootEdl));
        _rebootSideload = Btn("重启 Sideload", () => RunQuickAsync(Core.QuickActionService.RebootSideload));
        _rebootShutdown = Btn("关机", () => RunQuickAsync(Core.QuickActionService.Shutdown));
        _rebootLenovoEdl = Btn("联想 9008", () => RunQuickAsync(Core.QuickActionService.LenovoEdl));

        _quickActions[_wireless] = Core.QuickActionService.WirelessDebug;
        _quickActions[_switchA] = Core.QuickActionService.SwitchSlotA;
        _quickActions[_switchB] = Core.QuickActionService.SwitchSlotB;
        _quickActions[_switchAuto] = Core.QuickActionService.SwitchSlotAuto;
        _quickActions[_rebootSystem] = Core.QuickActionService.RebootSystem;
        _quickActions[_rebootBootloader] = Core.QuickActionService.RebootBootloader;
        _quickActions[_rebootFastbootD] = Core.QuickActionService.RebootFastbootD;
        _quickActions[_rebootRecovery] = Core.QuickActionService.RebootRecovery;
        _quickActions[_rebootEdl] = Core.QuickActionService.RebootEdl;
        _quickActions[_rebootSideload] = Core.QuickActionService.RebootSideload;
        _quickActions[_rebootShutdown] = Core.QuickActionService.Shutdown;
        _quickActions[_rebootLenovoEdl] = Core.QuickActionService.LenovoEdl;

        var root = new StackPanel { Spacing = 10 };
        root.Children.Add(Card("设备信息", ""));
        root.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { _detectToggle, _device, _refresh, _saveInfo, _status }
        });
        root.Children.Add(_summary);
        root.Children.Add(BuildDeviceDash());
        root.Children.Add(Card("连接模式", ""));
        root.Children.Add(_modeGrid);
        root.Children.Add(Card("快捷操作", "按钮按当前设备模式自动选用 ADB / Fastboot 命令；切换槽位需在 Bootloader Fastboot 模式下执行。"));
        root.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { _wireless, _switchA, _switchB, _switchAuto }
        });
        root.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { _rebootSystem, _rebootBootloader, _rebootFastbootD, _rebootRecovery, _rebootEdl }
        });
        root.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { _rebootSideload, _rebootShutdown, _rebootLenovoEdl }
        });
        root.Children.Add(_log);
        Content = root;
        _onDeviceChanged = _ => Dispatcher.UIThread.Post(async () => await RefreshAsync());
        MessageBus.Subscribe(MessageBus.DeviceChanged, _onDeviceChanged);
        Unloaded += (_, _) => MessageBus.Unsubscribe(MessageBus.DeviceChanged, _onDeviceChanged);
        Loaded += async (_, _) => await RefreshAsync();
    }

    private Button Btn(string label, Func<Task> action)
    {
        var b = new Button { Content = label, Padding = new Thickness(12, 5) };
        b.Click += async (_, _) =>
        {
            try { await action(); }
            catch (Exception ex) { AppendLog($"错误：{ex.Message}"); }
        };
        return b;
    }

    private async Task RefreshAsync()
    {
        if (_detectToggle.IsChecked != true || _refreshing) return;
        _refreshing = true;
        _status.Text = "正在检测…";
        try
        {
            var monitor = await DeviceStateMonitor.CaptureAsync();
            _lastMonitor = monitor;
            var serials = monitor.Entries.Select(x => x.Serial).Distinct().ToArray();
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _refreshing = true;
                _device.ItemsSource = serials;
                _autoSelectedSerial = serials.Length > 0 ? monitor.Serial : null;
                _device.SelectedItem = _autoSelectedSerial;
            });
            _modes = await _service.ProbeModesAsync();
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _modeGrid.Children.Clear();
                int col = 0;
                foreach (var (name, state) in _modes)
                {
                    var border = new Border
                    {
                        Background = AppTheme.Brush("#D9FCF6EA"),
                        BorderBrush = PageDecor.SoftLineBrush,
                        BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
                        Padding = new Thickness(10, 8), Margin = new Thickness(0, 0, 6, 0),
                        Child = new StackPanel
                        {
                            Spacing = 3,
                            Children =
                            {
                                new TextBlock { Text = name, Classes = { "page-caption" }, Foreground = AppTheme.Brush("#87725C") },
                                new TextBlock { Text = state, Classes = { "page-emphasis" },
                                    Foreground = state == "已连接" || state.StartsWith("已连接") ? AppTheme.Brush("#2E8B57") : AppTheme.Brush("#87725C") }
                            }
                        }
                    };
                    Grid.SetColumn(border, col++);
                    _modeGrid.Children.Add(border);
                }
            });

            var serial = _device.SelectedItem as string;
            _snapshot = await _service.ReadSnapshotAsync(serial);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                var selectedSerial = _device.SelectedItem as string;
                var fbSerial = monitor.FastbootDevices.Contains(selectedSerial ?? "")
                    ? selectedSerial : monitor.FastbootDevices.FirstOrDefault();
                if (_snapshot is null)
                {
                    _device.ItemsSource = serials;
                    _storagePct.Text = "—"; _memoryPct.Text = "—";
                    _storageBar.Value = 0; _memoryBar.Value = 0;
                    _brandModel.Text = "—"; _codename.Text = "—"; _android.Text = "—"; _resolution.Text = "—";
                    _battery.Text = "—"; _selinux.Text = "—";
                    if (fbSerial is not null)
                    {
                        _summary.Text = $"Fastboot 已连接 · {fbSerial}";
                        _serialText.Text = fbSerial;
                        _modeText.Text = "Fastboot";
                        _status.Text = "检测完成 · Fastboot 模式";
                        AppendLog($"检测到 Fastboot 设备：{fbSerial}（无 ADB 设备，系统信息需进入系统或 Recovery 读取）");
                        _ = LoadFastbootSummaryAsync(fbSerial);
                    }
                    else
                    {
                        _summary.Text = "未检测到 ADB 设备（可检查 USB 调试授权或连接模式）";
                        _serialText.Text = "—"; _modeText.Text = "—";
                        _status.Text = "检测完成 · 无 ADB 设备";
                    }
                    UpdateQuickActions();
                    AppendLog($"检测完成：{string.Join("，", _modes.Select(kv => $"{kv.Key}={kv.Value}"))}");
                    return;
                }
                var model = DeviceInfoService.Prop(_snapshot, "ro.product.model");
                var brand = DeviceInfoService.Prop(_snapshot, "ro.product.brand");
                var android = DeviceInfoService.Prop(_snapshot, "ro.build.version.release");
                var version = DeviceInfoService.Prop(_snapshot, "ro.build.display.id");
                _summary.Text = $"{brand} {model}  ·  Android {android}  ·  {version}  ·  {_snapshot.Serial}";
                _storagePct.Text = _snapshot.StorageText;
                _memoryPct.Text = _snapshot.MemoryText;
                _storageBar.Value = Math.Clamp(_snapshot.StoragePercent, 0, 100);
                _memoryBar.Value = Math.Clamp(_snapshot.MemoryPercent, 0, 100);
                _brandModel.Text = $"{brand} {model}";
                _codename.Text = DeviceInfoService.Prop(_snapshot, "ro.product.device", "ro.product.board", "ro.build.product");
                _android.Text = $"{android} (API {DeviceInfoService.Prop(_snapshot, "ro.build.version.sdk")})";
                _resolution.Text = DeviceInfoService.Prop(_snapshot, "display.size");
                _serialText.Text = _snapshot.Serial;
                _battery.Text = _snapshot.BatteryText;
                _selinux.Text = string.IsNullOrEmpty(_snapshot.Selinux) ? "—" : _snapshot.Selinux;
                _modeText.Text = _snapshot.Mode;
                _status.Text = "设备已连接";
            });
            await Dispatcher.UIThread.InvokeAsync(UpdateQuickActions);
            AppendLog($"检测完成：{string.Join("，", _modes.Select(kv => $"{kv.Key}={kv.Value}"))}");
        }
        catch (Exception ex) { _status.Text = "检测失败"; AppendLog($"检测失败：{ex.Message}"); }
        finally { _refreshing = false; }
    }

    private async Task LoadFastbootSummaryAsync(string serial)
    {
        try
        {
            var r = await AutumnBoxToolsService.GetFastbootVarsAsync(serial, default, idleTimeoutSeconds: 2, maxSeconds: 6);
            if (r.Vars.Count == 0) return;
            r.Vars.TryGetValue("product", out var product);
            r.Vars.TryGetValue("unlocked", out var unlocked);
            r.Vars.TryGetValue("current-slot", out var slot);
            r.Vars.TryGetValue("security-patch-level", out var patch);
            r.Vars.TryGetValue("is-userspace", out var userspace);
            var mode = string.Equals(userspace, "yes", StringComparison.OrdinalIgnoreCase) ? "FastbootD" : "Fastboot";
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (_snapshot is not null || _lastMonitor?.FastbootDevices.Contains(serial) != true) return;
                _modeText.Text = mode;
                _codename.Text = string.IsNullOrWhiteSpace(product) ? "—" : product;
                _summary.Text = $"{mode} 已连接 · {serial}" +
                    (string.IsNullOrWhiteSpace(unlocked) ? "" : $" · BL {(unlocked == "yes" ? "已解锁" : "已锁定")}") +
                    (string.IsNullOrWhiteSpace(slot) ? "" : $" · 槽位 {slot}");
                if (!string.IsNullOrWhiteSpace(patch)) _android.Text = $"安全补丁 {patch}";
                _status.Text = $"检测完成 · {mode} 模式";
            });
        }
        catch (Exception ex) { AppendLog($"Fastboot 摘要读取跳过：{ex.Message}"); }
    }

    private async Task SaveInfoAsync()
    {
        if (_snapshot is null)
        {
            var fb = _lastMonitor?.FastbootDevices.FirstOrDefault();
            if (fb is null) { AppendLog("请先刷新并连接 ADB 设备"); return; }
            var r = await AutumnBoxToolsService.GetFastbootVarsAsync(fb, default, idleTimeoutSeconds: 2, maxSeconds: 6);
            var fbDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Daylily_DeviceInfo");
            Directory.CreateDirectory(fbDir);
            var fbFile = Path.Combine(fbDir, $"fastboot_{fb}_{DateTime.Now:yyyyMMdd_HHmmss}.txt");
            await File.WriteAllTextAsync(fbFile, AutumnBoxToolsService.BuildFastbootSummary(r) + "\n\n--- getvar all ---\n" + r.Raw);
            AppendLog($"Fastboot 诊断已保存：{fbFile}");
            _status.Text = "已保存 Fastboot 诊断";
            return;
        }
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Daylily_DeviceInfo");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, $"device_{_snapshot.Serial}_{DateTime.Now:yyyyMMdd_HHmmss}.txt");
        await File.WriteAllTextAsync(file, DeviceInfoService.BuildReport(_snapshot, _modes));
        AppendLog($"设备信息已保存：{file}");
        _status.Text = "已保存设备信息";
    }

    /// <summary>按当前设备模式启用/禁用快捷按钮，并在悬浮提示中展示将要执行的命令。</summary>
    private void UpdateQuickActions()
    {
        var selected = _device.SelectedItem as string;
        foreach (var (button, action) in _quickActions)
        {
            if (action == Core.QuickActionService.SwitchSlotAuto)
            {
                var slotPlan = Core.QuickActionService.Resolve(Core.QuickActionService.SwitchSlotA, _lastMonitor, selected);
                button.IsEnabled = slotPlan is not null;
                ToolTip.SetTip(button, slotPlan is null
                    ? "需 Fastboot 模式"
                    : $"fastboot -s {slotPlan.Serial} set_active <另一槽位>");
                continue;
            }
            var plan = Core.QuickActionService.Resolve(action, _lastMonitor, selected);
            button.IsEnabled = plan is not null;
            ToolTip.SetTip(button, plan is null
                ? action.RequirementHint
                : $"{plan.Tool} -s {plan.Serial} {plan.Args}");
        }
    }

    private async Task SwitchOppositeSlotAsync()
    {
        var plan = Core.QuickActionService.Resolve(Core.QuickActionService.SwitchSlotA, _lastMonitor, _device.SelectedItem as string);
        if (plan is null) { AppendLog("切换槽位需在 Bootloader Fastboot 模式下执行，请先刷新设备"); return; }
        var exe = DeviceInfoService.ResolveFastboot();
        if (exe is null) { AppendLog("未找到 fastboot，请先安装 android-platform-tools"); return; }
        var getArgs = new[] { "-s", plan.Serial, "getvar", "current-slot" };
        AppendLog($"$ fastboot {string.Join(" ", getArgs)}");
        var r = await DeviceInfoService.RunAsync(exe, getArgs);
        if (!string.IsNullOrWhiteSpace(r.Output)) AppendLog(r.Output);
        var m = System.Text.RegularExpressions.Regex.Match(r.Output, @"current-slot\s*:\s*([ab])", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!m.Success)
        {
            AppendLog($"未能读取当前槽位（退出码 {r.ExitCode}）");
            Core.FeedbackService.Warn("未能读取当前槽位");
            return;
        }
        var next = m.Groups[1].Value.Equals("a", StringComparison.OrdinalIgnoreCase) ? "b" : "a";
        AppendLog($"当前槽位 {m.Groups[1].Value.ToUpperInvariant()}，自动切换到 {next.ToUpperInvariant()}");
        var setArgs = new[] { "-s", plan.Serial, "set_active", next };
        AppendLog($"$ fastboot {string.Join(" ", setArgs)}");
        var set = await DeviceInfoService.RunAsync(exe, setArgs);
        if (!string.IsNullOrWhiteSpace(set.Output)) AppendLog(set.Output);
        AppendLog($"退出码：{set.ExitCode}");
        if (set.ExitCode == 0) Core.FeedbackService.Success($"已切换至槽位 {next.ToUpperInvariant()}");
        else Core.FeedbackService.Warn($"切换槽位失败（退出码 {set.ExitCode}）");
    }

    private async Task RunQuickAsync(Core.QuickAction action)
    {
        var plan = Core.QuickActionService.Resolve(action, _lastMonitor, _device.SelectedItem as string);
        if (plan is null)
        {
            AppendLog($"当前状态不支持「{action.Name}」（{action.RequirementHint}），请先刷新设备");
            Core.FeedbackService.Warn($"当前模式不支持「{action.Name}」");
            return;
        }
        var exe = plan.Tool == "adb" ? DeviceInfoService.ResolveAdb() : DeviceInfoService.ResolveFastboot();
        if (exe is null) { AppendLog($"未找到 {plan.Tool}，请先安装 android-platform-tools"); return; }
        var args = plan.BuildArguments();
        AppendLog($"$ {plan.Tool} {string.Join(" ", args)}");
        var r = await DeviceInfoService.RunAsync(exe, args);
        if (!string.IsNullOrWhiteSpace(r.Output)) AppendLog(r.Output);
        AppendLog($"退出码：{r.ExitCode}");
        if (r.ExitCode == 0) Core.FeedbackService.Success($"「{action.Name}」已完成");
        else Core.FeedbackService.Warn($"「{action.Name}」失败（退出码 {r.ExitCode}）");
    }

    private void AppendLog(string text)
    {
        Core.ToolboxLogger.Write(Core.LogLevel.Info, "Home", text);
        Dispatcher.UIThread.Post(() =>
        {
            _log.Text += $"[{DateTime.Now:HH:mm:ss}] {text}\n";
            if (_log.IsFocused) _log.CaretIndex = int.MaxValue;
        });
    }

    private static TextBlock DashValue() => new()
    {
        Text = "—", Classes = { "page-emphasis" }, Foreground = AppTheme.Brush("#54432F"),
        TextTrimming = TextTrimming.CharacterEllipsis
    };

    /// <summary>借鉴 AutumnBox DeviceDash：用量进度条 + 分隔线分区的设备信息面板。</summary>
    private Border BuildDeviceDash()
    {
        static Grid BarRow(TextBlock label, ProgressBar bar, TextBlock value)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("72,*,260"), VerticalAlignment = VerticalAlignment.Center };
            bar.Margin = new Thickness(0, 0, 12, 0);
            Grid.SetColumn(label, 0);
            Grid.SetColumn(bar, 1);
            Grid.SetColumn(value, 2);
            row.Children.Add(label);
            row.Children.Add(bar);
            row.Children.Add(value);
            return row;
        }

        static Border InfoCell(string title, TextBlock value)
        {
            var cell = new Border { Padding = new Thickness(12, 0, 12, 0), Child = new StackPanel
            {
                Spacing = 2,
                Children =
                {
                    new TextBlock { Text = title, Classes = { "page-caption" }, Foreground = AppTheme.Brush("#87725C") },
                    value
                }
            }};
            return cell;
        }

        static Grid InfoRow(params (string Title, TextBlock Value)[] cells)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,1,*,1,*,1,*") };
            for (var i = 0; i < cells.Length; i++)
            {
                var col = i * 2;
                var cell = InfoCell(cells[i].Title, cells[i].Value);
                Grid.SetColumn(cell, col);
                row.Children.Add(cell);
                if (i < cells.Length - 1)
                {
                    var line = new Border { Width = 1, Background = PageDecor.SoftLineBrush, Margin = new Thickness(0, 2) };
                    Grid.SetColumn(line, col + 1);
                    row.Children.Add(line);
                }
            }
            return row;
        }

        return new Border
        {
            Background = PageDecor.PanelBackground,
            BorderBrush = PageDecor.SoftLineBrush,
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(14),
            Child = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    BarRow(_storage, _storageBar, _storagePct),
                    BarRow(_memory, _memoryBar, _memoryPct),
                    PageDecor.Divider(),
                    InfoRow(("品牌型号", _brandModel), ("设备代号", _codename), ("Android", _android), ("分辨率", _resolution)),
                    PageDecor.Divider(),
                    InfoRow(("序列号", _serialText), ("电池", _battery), ("SELinux", _selinux), ("模式", _modeText))
                }
            }
        };
    }

    private static Border Card(string title, string body) => new()
    {
        Background = AppTheme.Brush("#D9FCF6EA"),
        BorderBrush = PageDecor.SoftLineBrush,
        BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(14),
        Child = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new TextBlock { Text = title, Classes = { "page-card-title" }, Foreground = AppTheme.Brush("#A96A2B") },
                new TextBlock { Text = body, Foreground = AppTheme.Brush("#6B5844"), TextWrapping = TextWrapping.Wrap }
            }
        }
    };
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using WpfApp1;
using Payload_Dumper_C_.Core;
using VioletToolBox.Mac.Core;

namespace VioletToolBox.Mac.Views;

public sealed record NavItem(string Name, string Icon, string Subtitle, string State, string[] Sources,
    bool IsHeader = false, string Key = "", string Group = "", bool IsSubItem = false,
    DeviceMode RequiredMode = DeviceMode.None)
{
    public bool ShowHeader => IsHeader;
    public bool ShowTop => !IsHeader && !IsSubItem;
    public bool ShowSub => !IsHeader && IsSubItem;
}

public partial class MainWindow : Window, ISettingsHost
{
    // 与上游 MainWindow.xaml 侧栏分组保持一致：主页 / 投屏 / 刷写功能 / 实用功能 / 刷机资源 / 关于
    private readonly List<NavItem> _modules = DefaultModules();
    private string _toolStatusSuffix = "";

    public static List<NavItem> DefaultModules()
    {
        static NavItem M(string name, string icon, string subtitle, string state, string[] sources, DeviceMode required)
            => new(name, icon, subtitle, state, sources, RequiredMode: required);
        return new()
        {
            M("主页", "◈", "设备信息、存储/内存用量、连接模式、无线调试、切换槽位与重启", "原生", new[] { "MainWindow.xaml.cs" }, DeviceMode.None),
            M("投屏", "◉", "scrcpy 投屏参数与进程控制", "原生", new[] { "MainWindow.xaml.cs" }, DeviceMode.Poweron),
            M("基本刷入", "⚡", "boot / init_boot 刷入、解锁回锁、格式化、ADB 快捷指令、OCDT 分析", "原生", new[] { "MainWindow.xaml.cs" }, DeviceMode.Poweron | DeviceMode.Recovery | DeviceMode.Fastboot),
            M("可视刷写", "▤", "ADB / Fastboot 分区表读写擦、GPT 备份与 rawprogram XML 生成", "原生", new[] { "MainWindow.FastbootGpt.cs", "MainWindow.xaml.cs" }, DeviceMode.Poweron | DeviceMode.Recovery | DeviceMode.Fastboot),
            M("欧加线刷", "✦", "Payload 解包、普通/仅 FastbootD/强力/AB 线刷（含 Super 重构）、ARB 检测", "原生", new[] { "oujiaflash.cs" }, DeviceMode.Poweron | DeviceMode.Fastboot),
            M("EDL刷写", "⚙", "bkerler/edl + libusb：GPT 读写、版本信息、动态 Super、基带指纹、QFIL", "原生", new[] { "MainWindow.EdlFlash.cs", "MainWindow.EdlDynamicSuper.cs" }, DeviceMode.None),
            M("降级助手", "↺", "ColorOS DUID 认证、降级包查询与 aria2c 多线程下载", "原生", new[] { "DowngradeTool.cs" }, DeviceMode.None),
            M("Super 真死修复", "✚", "云端售后包 nv_id 校验、原厂 LP metadata、空 Super 生成校验与 Fastboot 刷入", "原生", new[] { "MainWindow.SuperRepair.cs", "SuperRepair/RepairSuperWindow.xaml.cs" }, DeviceMode.Fastboot),
            M("模块专区", "▦", "批量安装模块、隐藏 ROOT 环境一键流程", "原生", new[] { "MainWindow.HiddenEnvironment.cs" }, DeviceMode.Poweron),
            M("断点续传", "⇩", "aria2c 多线程下载、链接过期替换续传、ROM API 直链解析", "原生", new[] { "Aria2DownloadService.cs", "RomDownload.cs" }, DeviceMode.None),
            M("文件传输", "⇄", "ADB 文件管理器：目录浏览、Root 中转、批量传入/传出、增删改", "原生", new[] { "MainWindow.xaml.cs" }, DeviceMode.Poweron | DeviceMode.Recovery),
            M("脱机修补", "✂", "vbmeta 签名分析、AVB 重签、Magisk 脱机修补、GKI 镜像制作", "原生", new[] { "MainWindow.xaml.cs", "Avb/NativeAvbRebuilder.cs", "GKIPatch.bat" }, DeviceMode.None),
            M("应用管理", "▧", "应用列表、冻结/解冻、卸载、清除数据、APK 提取与安装、系统更新冻结", "原生", new[] { "MainWindow.xaml.cs" }, DeviceMode.Poweron),
            M("安卓通用", "⚒", "OFP/OPS 解包、Super 合并、Payload 转换", "原生", new[] { "SuperMaker.cs", "OppoOfpExtractor.cs", "OnePlusOpsExtractor.cs" }, DeviceMode.None),
            M("Payload", "▤", "全量包 ZIP 信息读取与按需提取", "原生", new[] { "Payload_Dumper_C#/Core/*" }, DeviceMode.None),
            M("备份助手", "☁", "照片/视频/联系人备份与恢复", "原生", new[] { "MainWindow.BackupAssistant.cs" }, DeviceMode.Poweron),
            M("一键 Root", "✧", "一加全自动 ROOT：云端 ROM 提取、Alpha/APatch/KernelSU/SukiSU LKM 修补与刷入", "原生", new[] { "MainWindow.OnePlusAutoRoot.cs", "KernelPatch/*", "LKM_Patch/*" }, DeviceMode.Poweron | DeviceMode.Fastboot),
            M("离线镜像处理", "▣", "OFP / OPS 解包、分段 Super 合并、AVB 分析、ADB/Fastboot 命令台", "原生", new[] { "OppoOfpExtractor.cs", "OfpSegmentedSuperMerger.cs", "Avb/NativeAvbRebuilder.cs" }, DeviceMode.None),
            M("下载专区", "⇣", "8 类云更新刷机文件清单（驱动/ROOT/AK3/实用软件/用户上传）与断点续传下载", "原生", new[] { "DownloadZoneService.cs", "ResumableDownloadService.cs" }, DeviceMode.None),
            M("Rom专区", "☁", "ROM API 品牌/系列/机型/版本查询与售后包直链下载", "原生", new[] { "RomDownload.cs" }, DeviceMode.None),
            M("拓展", "✿", "DPM 授权、网络调试、DPI、Fastboot 与在线资源（移植自 zsh2401/AutumnBox）", "原生", new[] { "AutumnBox.Extensions.Standard.Shared" }, DeviceMode.Poweron | DeviceMode.Fastboot),
            M("关于", "◈", "黄花菜工具箱 · Apple Silicon 移植进度与工具链自检", "原生", new[] { "App.xaml.cs" }, DeviceMode.None),
        };
    }

    private readonly List<NavItem> _navDisplay = new();
    private readonly Core.LocalizationService _loc = Core.LocalizationService.Instance;
    private readonly HashSet<string> _collapsedGroups = new(StringComparer.Ordinal);
    private readonly DeviceWatcher _deviceWatcher = new();
    private DeviceSnapshot _deviceSnapshot = new(DeviceMode.None, null,
        Array.Empty<(string, string)>(), Array.Empty<string>());
    private bool _suppressNavSelection;
    private int _lastValidIndex = 0;
    private readonly StringBuilder _log = new();
    private SettingsWindow? _settingsWindow;
    private LogViewerWindow? _logViewerWindow;
    private bool _deviceNotifiedOnce;

    // 只有包含二级功能页的分组才提供折叠；单条目分组直接作为一级菜单项
    public static readonly string[] CollapsibleGroups = { "刷写功能", "实用功能", "刷机资源" };

    private static readonly string CollapsedConfigPath = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".daylily-toolbox", "collapsed-groups");

    public MainWindow()
    {
        InitializeComponent();
        LoadCollapsedGroups();
        BuildNavDisplay();
        var initial = int.TryParse(Environment.GetEnvironmentVariable("VIOLET_INITIAL_TAB"), out var tab) ? tab : 0;
        NavList.SelectedIndex = initial >= 0 && initial < _navDisplay.Count && !_navDisplay[initial].IsHeader ? initial :
            _navDisplay.FindIndex(x => !x.IsHeader);
        _lastValidIndex = NavList.SelectedIndex;
        _loc.Changed += ApplyLanguage;
        ApplyLanguage();
        AppTheme.Changed += OnThemeChanged;
        UpdateThemeUi();
        CheckToolchain();
        _deviceWatcher.Changed += OnDeviceChanged;
        // 窗口显示后把焦点放回侧栏并复位内容滚动，避免首个可聚焦控件把页面顶部滚出视口
        Opened += (_, _) =>
        {
            NavList.Focus();
            ContentScroll.Offset = new Vector(0, 0);
            Dispatcher.UIThread.Post(() => ContentScroll.Offset = new Vector(0, 0), Avalonia.Threading.DispatcherPriority.ApplicationIdle);
            UpdateModeHint();
            ToolboxLogger.Info("App", $"黄花菜工具箱 0.5.27 启动 · 主题 {AppTheme.Mode} · 语言 {(_loc.IsEnglish ? "en" : "zh")}");
            if (Environment.GetEnvironmentVariable("VIOLET_OPEN_SETTINGS") == "1")
                OnOpenSettings(null!, new RoutedEventArgs());
            if (Environment.GetEnvironmentVariable("VIOLET_OPEN_LOGS") == "1")
                OnOpenLogViewer(null!, new RoutedEventArgs());
            _deviceWatcher.Start();
        };
        Closed += (_, _) =>
        {
            _deviceWatcher.Stop();
            _loc.Changed -= ApplyLanguage;
            AppTheme.Changed -= OnThemeChanged;
            _deviceWatcher.Changed -= OnDeviceChanged;
            Core.AppGuard.Release();
        };
    }

    private void LoadCollapsedGroups()
    {
        try
        {
            if (!System.IO.File.Exists(CollapsedConfigPath)) return;
            foreach (var g in System.IO.File.ReadAllText(CollapsedConfigPath).Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                var name = g.Trim();
                if (CollapsibleGroups.Contains(name)) _collapsedGroups.Add(name);
            }
        }
        catch { /* 忽略折叠偏好读取失败 */ }
    }

    private void SaveCollapsedGroups()
    {
        try
        {
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(CollapsedConfigPath)!);
            System.IO.File.WriteAllText(CollapsedConfigPath, string.Join(',', _collapsedGroups));
        }
        catch { /* 忽略折叠偏好保存失败 */ }
    }

    private void BuildNavDisplay()
    {
        _navDisplay.Clear();
        _navDisplay.AddRange(BuildNavItems(_modules, _loc, _collapsedGroups));
        NavList.ItemsSource = _navDisplay.ToList();
    }

    public static List<NavItem> BuildNavItems(List<NavItem> modules, Core.LocalizationService? loc = null,
        HashSet<string>? collapsedGroups = null)
    {
        loc ??= Core.LocalizationService.Instance;
        var list = new List<NavItem>();
        NavItem M(string name, string group, bool subItem = false)
        {
            var m = modules.First(x => x.Name == name);
            return m with { Name = loc.T(name), Key = name, Group = group, IsSubItem = subItem };
        }
        void AddGroup(string group, IEnumerable<string> names)
        {
            var items = names.ToList();
            if (items.Count <= 1)
            {
                // 只有一级（无二级子菜单）的分组不生成折叠标题，直接呈现为普通一级菜单项
                if (items.Count == 1) list.Add(M(items[0], group));
                return;
            }
            var collapsed = collapsedGroups?.Contains(group) == true;
            list.Add(new NavItem(loc.T(group), collapsed ? "▶" : "▼", "", "", Array.Empty<string>(), true, group));
            if (collapsed) return;
            foreach (var n in items) list.Add(M(n, group, true));
        }

        AddGroup("主页", new[] { "主页" });
        AddGroup("投屏", new[] { "投屏" });
        AddGroup("刷写功能", new[] { "基本刷入", "可视刷写", "欧加线刷", "EDL刷写", "降级助手", "Super 真死修复" });
        AddGroup("实用功能", new[] { "模块专区", "断点续传", "文件传输", "脱机修补", "应用管理", "安卓通用",
                     "Payload", "备份助手", "一键 Root", "离线镜像处理", "拓展" });
        AddGroup("刷机资源", new[] { "下载专区", "Rom专区" });
        AddGroup("关于", new[] { "关于" });
        if (collapsedGroups is null || collapsedGroups.Count == 0)
        {
            if (list.Count(x => !x.IsHeader) != modules.Count)
                throw new InvalidOperationException("导航分组遗漏或重复了功能页");
        }
        return list;
    }

    private void OnGroupHeaderClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not string group || !CollapsibleGroups.Contains(group)) return;
        var selectedKey = (NavList.SelectedItem as NavItem)?.Key ?? "";
        if (!_collapsedGroups.Add(group)) _collapsedGroups.Remove(group);
        SaveCollapsedGroups();
        _suppressNavSelection = true;
        int idx;
        try
        {
            BuildNavDisplay();
            idx = _navDisplay.FindIndex(x => !x.IsHeader && x.Key == selectedKey);
            NavList.SelectedIndex = idx >= 0 ? idx : _navDisplay.FindIndex(x => !x.IsHeader);
            _lastValidIndex = NavList.SelectedIndex;
        }
        finally { _suppressNavSelection = false; }
        if (idx < 0 && NavList.SelectedItem is NavItem fallback) SelectPage(fallback);
    }

    private void ApplyLanguage()
    {
        var selectedKey = NavList.SelectedItem is NavItem cur ? cur.Key : "";
        // 语言切换只刷新导航与标题，避免重建导航时触发 SelectionChanged 重复实例化当前功能页
        _suppressNavSelection = true;
        try
        {
            BuildNavDisplay();
            var idx = _navDisplay.FindIndex(x => !x.IsHeader && (x.Key == selectedKey || x.Name == selectedKey));
            if (idx < 0) idx = _navDisplay.FindIndex(x => !x.IsHeader);
            NavList.SelectedIndex = idx;
            _lastValidIndex = idx;
        }
        finally { _suppressNavSelection = false; }
        Title = _loc.T("黄花菜工具箱 · Apple Silicon 版");
        StatusText.Text = _loc.T("就绪");
        TerminalButton.Content = _loc.T("打开终端");
        SysInfoButton.Content = _loc.T("系统信息(USB)");
        LogButton.Content = _loc.T("日志");
        ViewLogsItem.Header = _loc.T("日志查看器");
        ExportLogsItem.Header = _loc.T("导出日志");
        OpenLogDirItem.Header = _loc.T("打开日志目录");
        SettingsButton.Content = _loc.T("设置");
        LangButton.Content = _loc.IsEnglish ? "中 / EN" : "EN / 中";
        UpdateThemeUi();
        UpdateToolStatusText();
        if (NavList.SelectedItem is NavItem item)
        {
            PageTitle.Text = item.Name;
            PageSubtitle.Text = $"{_loc.T(item.Subtitle)}  ·  {_loc.T("状态：")}{_loc.T(item.State)}";
        }
        UpdateModeHint();
    }

    private void UpdateToolStatusText()
        => ToolStatus.Text = _loc.T("工具链：") +
            (_toolStatusSuffix.Length > 0 ? _toolStatusSuffix : _loc.T("未检测到外部工具"));

    private static string DescribeEntryMode(DeviceSnapshot snapshot, string serial)
    {
        var adb = snapshot.AdbDevices.FirstOrDefault(x => x.Serial == serial);
        if (adb.Serial == serial) return adb.State switch
        {
            "recovery" => "Recovery",
            "sideload" => "Sideload",
            "unauthorized" => "未授权",
            "offline" => "离线",
            _ => "系统"
        };
        return "Fastboot";
    }

    private void OnDeviceChanged(DeviceSnapshot snapshot)
    {
        _deviceSnapshot = snapshot;
        Dispatcher.UIThread.Post(() =>
        {
            DeviceModeButton.Content = snapshot.Serial is null
                ? snapshot.ModeLabel : $"{DescribeEntryMode(snapshot, snapshot.Serial)} · {snapshot.Serial}";
            RebuildDeviceMenu(snapshot);
            UpdateModeHint();
            if (_deviceNotifiedOnce)
                FeedbackService.Notify(snapshot.Serial is null
                    ? $"设备状态：{snapshot.ModeLabel}" : $"设备状态：{snapshot.ModeLabel} · {snapshot.Serial}");
            else _deviceNotifiedOnce = true;
        });
    }

    /// <summary>借鉴 AutumnBox DeviceSelector：状态栏下拉列出全部在线 ADB / Fastboot 设备并支持切换。</summary>
    private void RebuildDeviceMenu(DeviceSnapshot snapshot)
    {
        if (DeviceModeButton.Flyout is not MenuFlyout menu) return;
        menu.Items.Clear();
        if (snapshot.Entries.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = "未检测到设备", IsEnabled = false });
            return;
        }
        var activeSerial = DeviceStateMonitor.ResolveSerial(
            snapshot.AdbDevices, snapshot.FastbootDevices, DeviceStateMonitor.SelectedSerial);
        foreach (var entry in snapshot.Entries)
        {
            var serial = entry.Serial;
            var item = new MenuItem
            {
                Header = entry.Label,
                ToggleType = MenuItemToggleType.Radio,
                IsChecked = serial == activeSerial
            };
            item.Click += (_, _) =>
            {
                DeviceStateMonitor.SetSelectedSerial(serial);
                var selected = snapshot with { Serial = serial };
                _deviceSnapshot = selected;
                DeviceModeButton.Content = $"{DescribeEntryMode(snapshot, serial)} · {serial}";
                RebuildDeviceMenu(selected);
                UpdateModeHint();
                StatusText.Text = $"已选择设备：{serial}";
                // 广播选择变化，让主页等设备相关页面立即同步，而不必等待下一次设备集合变更
                MessageBus.Publish(MessageBus.DeviceChanged, selected);
            };
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var auto = new MenuItem
        {
            Header = "自动选择首台设备",
            ToggleType = MenuItemToggleType.Radio,
            IsChecked = string.IsNullOrEmpty(DeviceStateMonitor.SelectedSerial)
        };
        auto.Click += (_, _) =>
        {
            DeviceStateMonitor.SetSelectedSerial(null);
            var fallback = DeviceStateMonitor.ResolveSerial(snapshot.AdbDevices, snapshot.FastbootDevices, null);
            var selected = snapshot with { Serial = fallback };
            _deviceSnapshot = selected;
            if (fallback is not null)
                DeviceModeButton.Content = $"{DescribeEntryMode(snapshot, fallback)} · {fallback}";
            else DeviceModeButton.Content = snapshot.ModeLabel;
            StatusText.Text = fallback is null ? "已恢复自动选择" : $"已选择设备：{fallback}";
            RebuildDeviceMenu(selected);
            UpdateModeHint();
            MessageBus.Publish(MessageBus.DeviceChanged, selected);
        };
        menu.Items.Add(auto);
    }

    private void UpdateModeHint()
    {
        var current = NavList.SelectedItem as NavItem;
        if (current is null || current.IsHeader ||
            DeviceStateMonitor.IsAllowed(current.RequiredMode, _deviceSnapshot.Mode))
        {
            ModeHintText.IsVisible = false;
            return;
        }
        var cur = _deviceSnapshot.Mode == DeviceMode.None
            ? "未连接设备" : $"当前为 {_deviceSnapshot.ModeLabel}";
        ModeHintText.Text = $"{cur}；本页主要功能需：{DeviceStateMonitor.Describe(current.RequiredMode)}";
        ModeHintText.IsVisible = true;
    }

    private void OnToggleLanguage(object? sender, RoutedEventArgs e) => _loc.Toggle();

    private void OnExportLogs(object? sender, RoutedEventArgs e)
    {
        try
        {
            var file = Core.AppGuard.ExportLogs();
            Core.AppGuard.RevealInFinder(file);
            StatusText.Text = _loc.T("日志已导出") + "：" + Path.GetFileName(file);
        }
        catch (Exception ex)
        {
            Core.AppGuard.Record(ex, "ExportLogs");
            StatusText.Text = "导出失败：" + ex.Message;
        }
    }

    private void OnOpenLogDir(object? sender, RoutedEventArgs e) => Core.AppGuard.OpenLogFolder();

    private void OnOpenLogViewer(object? sender, RoutedEventArgs e)
    {
        if (_logViewerWindow is null)
        {
            _logViewerWindow = new LogViewerWindow();
            _logViewerWindow.Closed += (_, _) => _logViewerWindow = null;
        }
        _logViewerWindow.Show(this);
        _logViewerWindow.Activate();
    }

    private void OnOpenSettings(object? sender, RoutedEventArgs e)
    {
        if (_settingsWindow is null)
        {
            _settingsWindow = new SettingsWindow(this);
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        }
        _settingsWindow.Show(this);
        _settingsWindow.Activate();
    }

    public bool IsGroupCollapsed(string group) => _collapsedGroups.Contains(group);

    public void SetGroupCollapsed(string group, bool collapsed)
    {
        if (!CollapsibleGroups.Contains(group)) return;
        var selectedKey = (NavList.SelectedItem as NavItem)?.Key ?? "";
        if (collapsed) { if (!_collapsedGroups.Add(group)) return; }
        else { if (!_collapsedGroups.Remove(group)) return; }
        SaveCollapsedGroups();
        _suppressNavSelection = true;
        int idx;
        try
        {
            BuildNavDisplay();
            idx = _navDisplay.FindIndex(x => !x.IsHeader && x.Key == selectedKey);
            NavList.SelectedIndex = idx >= 0 ? idx : _navDisplay.FindIndex(x => !x.IsHeader);
            _lastValidIndex = NavList.SelectedIndex;
        }
        finally { _suppressNavSelection = false; }
        if (idx < 0 && NavList.SelectedItem is NavItem fallback) SelectPage(fallback);
        ToolboxLogger.Info("Settings", $"侧栏分组「{group}」{(collapsed ? "已折叠" : "已展开")}");
    }

    public void RefreshDeviceSelection()
    {
        _ = Task.Run(async () =>
        {
            try { OnDeviceChanged(await DeviceStateMonitor.CaptureAsync()); }
            catch (Exception ex) { ToolboxLogger.Warn("Settings", $"设备状态刷新失败：{ex.Message}"); }
        });
    }

    private void UpdateThemeUi()
    {
        if (ThemeButton is null) return;
        var label = _loc.IsEnglish
            ? AppTheme.Mode switch { ThemeMode.Light => "Light", ThemeMode.Dark => "Dark", _ => "System" }
            : AppTheme.ModeLabel(AppTheme.Mode);
        ThemeButton.Content = _loc.IsEnglish ? $"Theme: {label}" : $"主题：{label}";
        ThemeLightItem.Header = _loc.T("亮色");
        ThemeDarkItem.Header = _loc.T("暗色");
        ThemeSystemItem.Header = _loc.T("跟随系统");
        ThemeLightItem.IsChecked = AppTheme.Mode == ThemeMode.Light;
        ThemeDarkItem.IsChecked = AppTheme.Mode == ThemeMode.Dark;
        ThemeSystemItem.IsChecked = AppTheme.Mode == ThemeMode.System;
    }

    private void OnThemeChanged()
    {
        Dispatcher.UIThread.Post(() =>
        {
            UpdateThemeUi();
            if (NavList.SelectedItem is NavItem item && !item.IsHeader) SelectPage(item);
        });
    }

    private void OnThemeLightClick(object? sender, RoutedEventArgs e) => AppTheme.SetMode(ThemeMode.Light);

    private void OnThemeDarkClick(object? sender, RoutedEventArgs e) => AppTheme.SetMode(ThemeMode.Dark);

    private void OnThemeSystemClick(object? sender, RoutedEventArgs e) => AppTheme.SetMode(ThemeMode.System);

    private void OnOpenTerminal(object? sender, RoutedEventArgs e)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("open", "-a Terminal")
            { UseShellExecute = false });
            Log("已打开 macOS 终端");
        }
        catch (Exception ex) { Log($"打开终端失败：{ex.Message}"); }
    }

    private void OnOpenSysInfo(object? sender, RoutedEventArgs e)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("open", "-a \"System Information\"")
            { UseShellExecute = false });
            Log("已打开「系统信息」，可在硬件 → USB 中查看 9008 / ADB 设备");
        }
        catch (Exception ex) { Log($"打开系统信息失败：{ex.Message}"); }
    }

    private void OnNavSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressNavSelection) return;
        if (NavList.SelectedItem is not NavItem item) return;
        if (item.IsHeader)
        {
            if (_lastValidIndex >= 0 && _lastValidIndex < _navDisplay.Count && !_navDisplay[_lastValidIndex].IsHeader)
                NavList.SelectedIndex = _lastValidIndex;
            return;
        }
        _lastValidIndex = NavList.SelectedIndex;
        SelectPage(item);
    }

    private void SelectPage(NavItem item)
    {
        PageTitle.Text = item.Name;
        PageSubtitle.Text = $"{_loc.T(item.Subtitle)}  ·  {_loc.T("状态：")}{_loc.T(item.State)}";
        ContentArea.Children.Clear();
        PageTypography.Apply(ContentArea, PageFontSpec.ForPage(item.Key));
        switch (item.Key)
        {
            case "主页": ContentArea.Children.Add(new HomePanel()); break;
            case "关于": BuildOverview(item); break;
            case "离线镜像处理":
            case "安卓通用": BuildOfflineTools(item); break;
            case "AVB / vbmeta 分析": BuildAvbPanel(item); break;
            case "ADB / Fastboot": BuildDevicePanel(item); break;
            case "可视刷写": ContentArea.Children.Add(new VisualFlashPanel()); break;
            case "欧加线刷": ContentArea.Children.Add(new OplusFlashPanel()); break;
            case "基本刷入": ContentArea.Children.Add(new BasicFlashPanel()); break;
            case "脱机修补": ContentArea.Children.Add(new OfflinePatchPanel()); break;
            case "一键 Root": ContentArea.Children.Add(new AutoRootPanel()); break;
            case "投屏": ContentArea.Children.Add(new ScrcpyPanel()); break;
            case "断点续传": ContentArea.Children.Add(new ResumableDownloadPanel()); break;
            case "Payload": ContentArea.Children.Add(new PayloadPanel()); break;
            case "下载专区": ContentArea.Children.Add(new DownloadZonePanel()); break;
            case "应用管理": ContentArea.Children.Add(new AppManagementPanel()); break;
            case "备份助手": ContentArea.Children.Add(new BackupRomPanel()); break;
            case "Rom专区": ContentArea.Children.Add(new BackupRomPanel(romOnly: true)); break;
            case "文件传输": ContentArea.Children.Add(new FileTransferPanel()); break;
            case "降级助手": ContentArea.Children.Add(new DowngradePanel()); break;
            case "模块专区": ContentArea.Children.Add(new ModuleZonePanel()); break;
            case "EDL刷写": ContentArea.Children.Add(new EdlPanel()); break;
            case "Super 真死修复": ContentArea.Children.Add(new SuperRepairPanel()); break;
            case "拓展": ContentArea.Children.Add(new AutumnBoxPanel(
                int.TryParse(Environment.GetEnvironmentVariable("VIOLET_AB_TAB"), out var abTab) ? abTab : 0)); break;
            default: BuildPendingPanel(item); break;
        }
        PageDecor.Apply(ContentArea);
        ContentScroll.Offset = new Vector(0, 0);
        Dispatcher.UIThread.Post(() => ContentScroll.Offset = new Vector(0, 0), Avalonia.Threading.DispatcherPriority.Background);
        // 焦点保持在侧栏，避免页面首个可聚焦控件触发 BringIntoView 把顶部内容滚出视口
        NavList.Focus();
        UpdateModeHint();
    }

    private void BuildOverview(NavItem item)
    {
        ContentArea.Children.Add(Card("黄花菜工具箱 · Apple Silicon", "基于 Smart-Paocai/VioletToolBox（GPL-3.0）重构的 macOS arm64 原生版。"));

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), RowDefinitions = new RowDefinitions("Auto,Auto,Auto") };
        grid.Children.Add(Cell("已复用核心源码", "约 14,000 行纯托管 C#（原样复用上游）", 0, 0));
        grid.Children.Add(Cell("功能覆盖", $"{_modules.Count} 个功能页 + 6 组上游式导航", 1, 0));
        grid.Children.Add(Cell("可用运行时", ".NET 8.0.428 osx-arm64 + Avalonia 11.3.24", 0, 1));
        grid.Children.Add(Cell("上游许可", "GPL-3.0（本衍生版须保持同许可开源）", 1, 1));
        grid.Children.Add(Cell("macOS 工具链", "内置 magiskboot / kptools / ksud / 23 个 KMI 模块；7z / Python edl / aria2c / adb / fastboot 免 Windows 驱动", 0, 2));
        grid.Children.Add(Cell("验证边界", "解析/下载/GKI 制作已端到端验证；ADB/Fastboot 已在真机链路验证（含重启与诊断）；未执行破坏性分区刷写与 EDL", 1, 2));
        ContentArea.Children.Add(grid);
        ContentArea.Children.Add(BuildLogBox());
    }

    private void BuildOfflineTools(NavItem item)
    {
        ContentArea.Children.Add(Card("OFP / OPS 解包与 Super 合并", ""));

        var panel = new StackPanel { Spacing = 10 };
        var ofpPath = AddFileRow(panel, "OFP / OPS 文件（或分段目录）", "选择 .ofp / .ops 文件");
        var outDir = AddFileRow(panel, "输出目录", "选择输出目录", folder: true);
        panel.Children.Add(ActionRow("解包 OFP / OPS", async () =>
        {
            var src = ofpPath.Text?.Trim() ?? "";
            var dst = outDir.Text?.Trim() ?? "";
            if (!File.Exists(src) || !Directory.Exists(dst)) { Log("请先选择有效的源文件与输出目录"); return; }
            Log($"开始解包：{src}");
            var progress = new Progress<OfpExtractProgress>(p => Log($"  OFP 进度：{p}"));
            await OppoOfpExtractor.ExtractAsync(src, dst, progress);
            Log($"解包完成 → {dst}");
        }));
        panel.Children.Add(ActionRow("合并 OFP 分段 Super", async () =>
        {
            var dir = ofpPath.Text?.Trim() ?? "";
            var dst = outDir.Text?.Trim() ?? "";
            if (!Directory.Exists(dir) || !Directory.Exists(dst)) { Log("请选择分段所在目录与输出目录"); return; }
            var segs = OfpSegmentedSuperMerger.FindSegments(dir);
            Log($"发现 {segs.Count} 个分段文件");
            var res = await OfpSegmentedSuperMerger.MergeAsync(dir, Path.Combine(dst, "super.img"));
            Log($"合并结果：{res}");
        }));
        ContentArea.Children.Add(panel);

        ContentArea.Children.Add(Card("Payload 解包", ""));
        var pp = new StackPanel { Spacing = 10 };
        var payloadPath = AddFileRow(pp, "OTA ZIP / payload.bin", "选择全量包 ZIP 或 payload.bin");
        var payloadOut = AddFileRow(pp, "提取目录", "选择输出目录", folder: true);
        var partition = AddFileRow(pp, "分区名（留空=全部）", "例如 boot,system_a,vbmeta");
        pp.Children.Add(ActionRow("提取 Payload 分区", async () =>
        {
            var src = payloadPath.Text?.Trim() ?? "";
            var dst = payloadOut.Text?.Trim() ?? "";
            if (!File.Exists(src) || !Directory.Exists(dst)) { Log("请先选择 Payload 源文件与输出目录"); return; }
            Log($"打开 Payload：{src}");
            var reader = await PayloadProcessing.OpenSourceAsync(src, default);
            var ctx = await PayloadProcessing.ReadManifestAsync(reader, default);
            var parts = PayloadProcessing.GetPartitions(ctx);
            Log($"清单含 {parts.Count} 个分区");
            var wanted = partition.Text?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var selected = wanted is { Length: > 0 } ? parts.Where(p => wanted.Contains(p.Name)).ToList() : parts;
            var names = new HashSet<string>(selected.Select(p => p.Name), StringComparer.Ordinal);
            Log($"开始提取 {selected.Count} 个分区 → {dst}");
            await PayloadProcessing.ExtractPartitionsAsync(ctx, names, dst, 4, s => Log(s), null, default);
            Log("Payload 提取完成");
        }));
        ContentArea.Children.Add(pp);
        ContentArea.Children.Add(BuildLogBox());
    }

    private void BuildAvbPanel(NavItem item)
    {
        ContentArea.Children.Add(Card("vbmeta / AVB 只读解析", ""));
        var panel = new StackPanel { Spacing = 10 };
        var vbPath = AddFileRow(panel, "vbmeta 镜像", "选择 vbmeta.img");
        panel.Children.Add(ActionRow("解析 vbmeta", () =>
        {
            var src = vbPath.Text?.Trim();
            if (string.IsNullOrEmpty(src) || !File.Exists(src)) { Log("请先选择 vbmeta 镜像"); return Task.CompletedTask; }
            var bytes = File.ReadAllBytes(src);
            var magic = Encoding.ASCII.GetString(bytes, 0, Math.Min(4, bytes.Length));
            Log($"文件：{src}  大小：{bytes.Length}  魔数：{magic}");
            if (magic != "AVB0") { Log("不是有效的 AVB0 vbmeta 镜像"); return Task.CompletedTask; }
            if (bytes.Length < 88) { Log("AVB0 头长度不足（小于 88 字节），镜像可能已损坏"); return Task.CompletedTask; }
            int major = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(4, 4));
            int minor = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(8, 4));
            long descriptors = System.Buffers.Binary.BinaryPrimitives.ReadInt64BigEndian(bytes.AsSpan(24, 8));
            long descriptorSize = System.Buffers.Binary.BinaryPrimitives.ReadInt64BigEndian(bytes.AsSpan(80, 8));
            Log($"AVB 版本：{major}.{minor}  描述符偏移：{descriptors}  单条大小：{descriptorSize}");
            return Task.CompletedTask;
        }));
        ContentArea.Children.Add(panel);
        ContentArea.Children.Add(BuildLogBox());
    }

    private void BuildDevicePanel(NavItem item)
    {
        ContentArea.Children.Add(Card("macOS 原生 ADB / Fastboot", ""));
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(ActionRow("检查 adb devices", () => RunTool("adb", "devices -l")));
        panel.Children.Add(ActionRow("检查 fastboot devices", () => RunTool("fastboot", "devices -l")));
        panel.Children.Add(CommandRow("自定义命令", out var cmdInput));
        panel.Children.Add(ActionRow("执行命令", () =>
        {
            var line = cmdInput.Text?.Trim();
            if (string.IsNullOrEmpty(line)) return Task.CompletedTask;
            var parts = line.Split(' ', 2);
            return RunTool(parts[0], parts.Length > 1 ? parts[1] : "");
        }));
        ContentArea.Children.Add(panel);
        ContentArea.Children.Add(BuildLogBox());
    }

    private void BuildPendingPanel(NavItem item)
    {
        ContentArea.Children.Add(Card($"迁移中：{item.Name}",
            "该模块在 WPF 源码中依赖 Windows 专属 API、Win32 对话框或 .exe 工具链，尚未完成 Avalonia 迁移。\n" +
            "对应上游源码：" + string.Join("、", item.Sources)));
        ContentArea.Children.Add(BuildLogBox());
    }

    private async Task RunTool(string exe, string args)
    {
        Log($"$ {exe} {args}");
        try
        {
            var resolved = VioletToolBox.Mac.Tools.ToolResolver.FindInPath(exe)
                           ?? throw new FileNotFoundException($"未找到工具：{exe}");
            var isFastboot = Path.GetFileNameWithoutExtension(resolved)
                .Equals("fastboot", StringComparison.OrdinalIgnoreCase);
            if (isFastboot) await DeviceInfoService.FastbootGate.WaitAsync();
            try
            {
                var psi = new ProcessStartInfo(resolved, args)
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using var proc = Process.Start(psi)
                                 ?? throw new InvalidOperationException($"无法启动 {exe}");
                var outTask = proc.StandardOutput.ReadToEndAsync();
                var errTask = proc.StandardError.ReadToEndAsync();
                await Task.WhenAll(outTask, errTask);
                await proc.WaitForExitAsync();
                var stdout = outTask.Result;
                var stderr = errTask.Result;
                if (!string.IsNullOrWhiteSpace(stdout)) Log(stdout.TrimEnd());
                if (!string.IsNullOrWhiteSpace(stderr)) Log(stderr.TrimEnd());
                Log($"退出码：{proc.ExitCode}");
                FeedbackService.Finish(proc.ExitCode, stdout + "\n" + stderr, exe);
            }
            finally { if (isFastboot) DeviceInfoService.FastbootGate.Release(); }
        }
        catch (Exception ex)
        {
            Log($"执行失败：{ex.Message}");
            FeedbackService.Warn($"执行失败：{ex.Message}");
        }
    }

    private void CheckToolchain()
    {
        var audit = VioletToolBox.Mac.Tools.ToolResolver.Audit();
        var found = audit.Where(x => x.Path is not null).Select(x => $"{x.Name} ✓").ToList();
        _toolStatusSuffix = string.Join("  ", found);
        UpdateToolStatusText();
        Log($"运行时：{Environment.Version}  OS：{Environment.OSVersion}  架构：{System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}");
        Log($"外部工具自检：{audit.Count(x => x.Path is not null)}/{audit.Count} 可用（{string.Join(", ", found)}）");
        Log("核心模块：OppoOfpExtractor / OnePlusOpsExtractor / OfpSegmentedSuperMerger / SuperMaker / PayloadProcessing / DowngradeTool 已加载");
    }

    private Border Card(string title, string body)
    {
        return new Border
        {
            Background = AppTheme.Brush("#D9FCF6EA"),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(16),
            BorderBrush = PageDecor.CardLineBrush,
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    new TextBlock { Text = title, Classes = { "page-card-title" }, Foreground = AppTheme.Brush("#A96A2B") },
                    new TextBlock { Text = body, Foreground = AppTheme.Brush("#6B5844"), TextWrapping = TextWrapping.Wrap }
                }
            }
        };
    }

    private Border Cell(string title, string body, int col, int row)
    {
        var b = Card(title, body);
        Grid.SetColumn(b, col);
        Grid.SetRow(b, row);
        b.Margin = new Thickness(6);
        return b;
    }

    private TextBox AddFileRow(StackPanel parent, string label, string watermark, bool folder = false)
    {
        var box = new TextBox { Watermark = watermark, [Avalonia.Controls.Grid.ColumnProperty] = 0 };
        var pick = new Button { Content = "浏览…", Padding = new Thickness(12, 4), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right, [Avalonia.Controls.Grid.ColumnProperty] = 1 };
        pick.Click += async (_, _) =>
        {
            var top = TopLevel.GetTopLevel(this)!;
            if (folder)
            {
                var dirs = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = false });
                if (dirs.Count > 0) box.Text = dirs[0].TryGetLocalPath() ?? "";
            }
            else
            {
                var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { AllowMultiple = false });
                if (files.Count > 0) box.Text = files[0].TryGetLocalPath() ?? "";
            }
        };
        parent.Children.Add(new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new TextBlock { Text = label, Foreground = AppTheme.Brush("#87725C") },
                new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                    ColumnSpacing = 6,
                    Margin = new Thickness(0, 0, 0, 0),
                    Children = { box, pick }
                }
            }
        });
        return box;
    }

    private StackPanel CommandRow(string label, out TextBox box)
    {
        box = new TextBox { Watermark = "例如 fastboot getvar all" };
        return new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new TextBlock { Text = label, Foreground = AppTheme.Brush("#87725C") },
                box
            }
        };
    }

    private Button ActionRow(string label, Func<Task> action)
    {
        var btn = new Button { Content = label, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left, Padding = new Thickness(16, 6) };
        btn.Click += async (_, _) =>
        {
            btn.IsEnabled = false;
            StatusText.Text = $"执行中：{label}";
            try { await action(); }
            catch (Exception ex)
            {
                Log($"错误：{ex.Message}");
                FeedbackService.Warn($"操作异常：{ex.Message}");
            }
            finally { btn.IsEnabled = true; StatusText.Text = "就绪"; }
        };
        return btn;
    }

    private TextBox BuildLogBox()
    {
        var log = new TextBox
        {
            Tag = "log",
            Text = _log.ToString(),
            IsReadOnly = true,
            AcceptsReturn = true,
            FontFamily = new FontFamily("Menlo, monospace"),
            Classes = { "page-caption" },
            Height = 180,
            TextWrapping = TextWrapping.Wrap,
            Background = AppTheme.Brush("#F5EBD9"),
            Foreground = AppTheme.Brush("#473828")
        };
        _log.Clear();
        _log.Append(log.Text);
        return log;
    }

    private void Log(string line)
    {
        ToolboxLogger.Info("App", line);
        var text = $"[{DateTime.Now:HH:mm:ss}] {line}\n";
        Dispatcher.UIThread.Post(() =>
        {
            // 仅写入标记为日志框的只读 TextBox，避免污染路径/命令等输入控件
            foreach (var child in ContentArea.Children.OfType<TextBox>().Where(x => Equals(x.Tag, "log")))
                child.Text += text;
        });
    }
}

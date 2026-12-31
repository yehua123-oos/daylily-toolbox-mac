using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VioletToolBox.Mac.Core;

namespace VioletToolBox.Mac.Views;

/// <summary>
/// 模块专区面板：移植自上游「隐藏环境 / 模块安装」页面。
/// 页签一：批量安装 Magisk / APatch / KernelSU / SukiSU 模块；
/// 页签二：隐藏 ROOT 环境一键流程（7z 资源包、selinux_hide、模块序列与重启）。
/// </summary>
public sealed class ModuleZonePanel : UserControl
{
    private readonly ContentControl _content;
    private readonly Button _tabInstall, _tabHide;
    private readonly InstallSubPanel _install;
    private readonly HideRootSubPanel _hide;

    public ModuleZonePanel()
    {
        _install = new InstallSubPanel();
        _hide = new HideRootSubPanel();
        _content = new ContentControl { Content = _install };
        _tabInstall = TabButton("批量安装模块", () => Switch(_install));
        _tabHide = TabButton("隐藏 ROOT 环境", () => Switch(_hide));
        UpdateTabs();
        Content = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _tabInstall, _tabHide } },
                _content
            }
        };
    }

    private void Switch(Control target) { _content.Content = target; UpdateTabs(); }
    private void UpdateTabs()
    {
        _tabInstall.Background = ReferenceEquals(_content.Content, _install) ? AppTheme.Brush("#C98F4E") : AppTheme.Brush("#EADCC6");
        _tabHide.Background = ReferenceEquals(_content.Content, _hide) ? AppTheme.Brush("#C98F4E") : AppTheme.Brush("#EADCC6");
    }

    private static Button TabButton(string label, Action action)
    {
        var b = new Button { Content = label, Padding = new Thickness(18, 7), Classes = { "page-dialog" } };
        b.Click += (_, _) => action();
        return b;
    }

    private static Border Card(string title, string body) => new()
    {
        Background = AppTheme.Brush("#D9FCF6EA"),
        BorderBrush = PageDecor.CardLineBrush,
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

    private static TextBox MakeLog() => new()
    {
        IsReadOnly = true, AcceptsReturn = true, Height = 180, Classes = { "page-caption" },
        FontFamily = new FontFamily("Menlo, monospace"), TextWrapping = TextWrapping.Wrap,
        Background = AppTheme.Brush("#F5EBD9"), Foreground = AppTheme.Brush("#473828")
    };

    private static void AppendLog(TextBox box, string text) => Dispatcher.UIThread.Post(() =>
    {
        box.Text += $"[{DateTime.Now:HH:mm:ss}] {text}\n";
        if (box.IsFocused) box.CaretIndex = int.MaxValue;
    });

    // ── 批量安装模块 ────────────────────────────────────────────────

    private sealed class InstallSubPanel : StackPanel
    {
        private sealed class Row
        {
            public string Name { get; init; } = "";
            public string FullPath { get; init; } = "";
            public bool Selected { get; set; } = true;
        }

        private readonly ObservableCollection<Row> _rows = new();
        private readonly ModuleZoneService _service;
        private readonly TextBox _serial, _log;
        private readonly ComboBox _manager;
        private readonly DataGrid _grid;
        private readonly ProgressBar _progress;
        private readonly TextBlock _status;
        private readonly Button _add, _clear, _detect, _install, _stop;
        private CancellationTokenSource? _cts;

        public InstallSubPanel()
        {
            Spacing = 10;
            _service = new ModuleZoneService(t => AppendLog(_log, t));
            _log = MakeLog();
            _status = new TextBlock { Text = "就绪", Foreground = AppTheme.Brush("#9A8874") };
            _progress = new ProgressBar { Minimum = 0, Maximum = 100, Value = 0, Height = 10 };
            _serial = new TextBox { Watermark = "序列号（留空=自动）", Width = 170 };
            _manager = new ComboBox
            {
                Width = 190,
                ItemsSource = new[] { "KernelSU/SukiSU Ultra", "APatch", "Magisk" },
                SelectedIndex = 0
            };
            _grid = new DataGrid
            {
                ItemsSource = _rows, AutoGenerateColumns = false, Height = 220,
                RowBackground = AppTheme.Brush("#F7EFE1"),
                HeadersVisibility = DataGridHeadersVisibility.All
            };
            _grid.Columns.Add(new DataGridCheckBoxColumn { Header = "选", Binding = new Avalonia.Data.Binding("Selected"), Width = new DataGridLength(38) });
            _grid.Columns.Add(new DataGridTextColumn { Header = "模块文件", Binding = new Avalonia.Data.Binding("Name"), Width = new DataGridLength(1, DataGridLengthUnitType.Star), IsReadOnly = true });
            _grid.Columns.Add(new DataGridTextColumn { Header = "本机路径", Binding = new Avalonia.Data.Binding("FullPath"), Width = new DataGridLength(1, DataGridLengthUnitType.Star), IsReadOnly = true });

            _add = Btn("添加模块 ZIP", () => AddModulesAsync());
            _clear = Btn("清空列表", () => { _rows.Clear(); return Task.CompletedTask; });
            _detect = Btn("检测 ROOT 管理器", () => DetectAsync());
            _install = Btn("开始安装", () => InstallAsync());
            _stop = Btn("停止", () => { _cts?.Cancel(); return Task.CompletedTask; });

            Children.Add(Card("批量安装模块", "安装前需向设备 Shell 授予 ROOT 权限，完成后需重启生效。"));
            Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children = { new TextBlock { Text = "ROOT 管理器", VerticalAlignment = VerticalAlignment.Center }, _manager, _serial, _detect, _stop }
            });
            Children.Add(_grid);
            Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _add, _clear, _install, _status } });
            Children.Add(_progress);
            Children.Add(_log);
        }

        private string Serial() => _serial.Text?.Trim() ?? "";
        private CancellationToken Token() => _cts?.Token ?? CancellationToken.None;

        private CancellationToken Begin()
        {
            _cts = new CancellationTokenSource();
            foreach (var b in new[] { _add, _detect, _install }) b.IsEnabled = false;
            return _cts.Token;
        }
        private void End()
        {
            foreach (var b in new[] { _add, _detect, _install }) b.IsEnabled = true;
            _cts = null;
        }

        private async Task AddModulesAsync()
        {
            var top = TopLevel.GetTopLevel(this);
            if (top?.StorageProvider is null) return;
            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择模块 ZIP", AllowMultiple = true,
                FileTypeFilter = new[] { new FilePickerFileType("模块 ZIP") { Patterns = new[] { "*.zip" } }, FilePickerFileTypes.All }
            });
            foreach (var f in files)
            {
                var path = f.TryGetLocalPath();
                if (string.IsNullOrEmpty(path)) continue;
                var name = Path.GetFileName(path);
                if (_rows.Any(r => r.FullPath == path)) continue;
                _rows.Add(new Row { Name = name, FullPath = path });
            }
            _status.Text = $"共 {_rows.Count} 个模块";
        }

        private async Task DetectAsync()
        {
            var ct = Begin();
            try
            {
                var found = await _service.DetectRootManagersAsync(Serial(), ct);
                if (found.Count == 0) { _status.Text = "未检测到 ROOT 管理器"; return; }
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    _manager.ItemsSource = found;
                    _manager.SelectedIndex = 0;
                });
                _status.Text = $"检测到 {found.Count} 个 ROOT 管理器";
            }
            finally { End(); }
        }

        private async Task InstallAsync()
        {
            var zips = _rows.Where(r => r.Selected).Select(r => r.FullPath).ToList();
            if (zips.Count == 0) { AppendLog(_log, "请先添加并勾选模块 ZIP"); return; }
            var manager = _manager.SelectedItem as string ?? "KernelSU/SukiSU Ultra";
            var ct = Begin();
            try
            {
                _progress.Value = 0;
                _progress.Maximum = zips.Count;
                var r = await _service.InstallModulesAsync(zips, manager, Serial(), ct);
                _progress.Value = r.Total;
                _status.Text = $"安装成功 {r.Success}/{r.Total}";
            }
            finally { End(); }
        }

        private Button Btn(string label, Func<Task> action)
        {
            var b = new Button { Content = label, Padding = new Thickness(12, 5) };
            b.Click += async (_, _) =>
            {
                try { await action(); Core.FeedbackService.Complete(); }
                catch (OperationCanceledException) { AppendLog(_log, "操作已取消"); }
                catch (Exception ex) { AppendLog(_log, $"错误：{ex.Message}"); Core.FeedbackService.Warn($"操作异常：{ex.Message}"); }
                finally { End(); }
            };
            return b;
        }
    }

    // ── 隐藏 ROOT 环境 ──────────────────────────────────────────────

    private sealed class HideRootSubPanel : StackPanel
    {
        private readonly ModuleZoneService _service;
        private readonly TextBox _pack, _log, _serial;
        private readonly ComboBox _scheme;
        private readonly CheckBox _rescue, _lsp;
        private readonly ProgressBar _progress;
        private readonly TextBlock _status;
        private readonly Button _pick, _download, _start, _stop;
        private CancellationTokenSource? _cts;

        public HideRootSubPanel()
        {
            Spacing = 10;
            _service = new ModuleZoneService(t => AppendLog(_log, t));
            _log = MakeLog();
            _status = new TextBlock { Text = "就绪", Foreground = AppTheme.Brush("#9A8874") };
            _progress = new ProgressBar { Minimum = 0, Maximum = 100, Value = 0, Height = 10 };
            _scheme = new ComboBox
            {
                Width = 220, SelectedIndex = 0,
                ItemsSource = new[]
                {
                    "Magisk Alpha 28104", "Magisk Alpha 29000", "SukiSU LKM", "SukiSU GKI (含 susfs)"
                }
            };
            _pack = new TextBox { Watermark = "选择隐藏环境资源包 7z 文件", Width = 320 };
            _serial = new TextBox { Watermark = "序列号（留空=自动）", Width = 160 };
            _rescue = new CheckBox { Content = "安装救砖模块 (help)", VerticalAlignment = VerticalAlignment.Center };
            _lsp = new CheckBox { Content = "安装 LSPosed (lsp)", VerticalAlignment = VerticalAlignment.Center };
            _pick = new Button { Content = "选择 7z…", Padding = new Thickness(12, 5) };
            _download = new Button { Content = "下载资源包", Padding = new Thickness(12, 5) };
            _start = Btn("开始隐藏 ROOT 流程", () => RunAsync());
            _stop = Btn("停止", () => { _cts?.Cancel(); return Task.CompletedTask; });

            _pick.Click += async (_, _) =>
            {
                var top = TopLevel.GetTopLevel(this);
                if (top?.StorageProvider is null) return;
                var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = "选择隐藏环境资源包 7z", AllowMultiple = false,
                    FileTypeFilter = new[] { new FilePickerFileType("7z 资源包") { Patterns = new[] { "*.7z" } } }
                });
                if (files.Count > 0) _pack.Text = files[0].TryGetLocalPath() ?? "";
            };
            _download.Click += (_, _) =>
            {
                try
                {
                    Process.Start(new ProcessStartInfo("/usr/bin/open", ModuleZoneService.ResourcePackDownloadUrl) { UseShellExecute = false });
                    AppendLog(_log, $"已打开资源包下载页：{ModuleZoneService.ResourcePackDownloadUrl}");
                }
                catch (Exception ex) { AppendLog(_log, $"打开下载页失败：{ex.Message}"); }
            };

            Children.Add(Card("隐藏 ROOT 环境", "仅支持 Android 12 及以上；建议线刷后使用并提前备份原厂内核信息。"));
            Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children = { _scheme, _pack, _pick, _download }
            });
            Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children = { _rescue, _lsp, _serial, _start, _stop, _status }
            });
            Children.Add(_progress);
            Children.Add(_log);
        }

        private async Task RunAsync()
        {
            var scheme = (ModuleZoneService.HideScheme)Math.Clamp(_scheme.SelectedIndex, 0, 3);
            var options = new ModuleZoneService.HideRootOptions(
                scheme, _pack.Text?.Trim() ?? "", _rescue.IsChecked == true, _lsp.IsChecked == true,
                _serial.Text?.Trim() ?? "");
            _cts = new CancellationTokenSource();
            _start.IsEnabled = false;
            _progress.Value = 0;
            try
            {
                await _service.RunHiddenRootAsync(options, (p, status) => Dispatcher.UIThread.Post(() =>
                {
                    _progress.Value = Math.Clamp(p, 0, 100);
                    _status.Text = $"{p:0}%  {status}";
                }), _cts.Token);
            }
            catch (OperationCanceledException) { AppendLog(_log, "操作已取消"); _status.Text = "已取消"; }
            catch (Exception ex) { AppendLog(_log, $"流程失败：{ex.Message}"); _status.Text = "失败"; }
            finally { _start.IsEnabled = true; _cts = null; }
        }

        private Button Btn(string label, Func<Task> action)
        {
            var b = new Button { Content = label, Padding = new Thickness(12, 5) };
            b.Click += async (_, _) =>
            {
                try { await action(); Core.FeedbackService.Complete(); }
                catch (Exception ex) { AppendLog(_log, $"错误：{ex.Message}"); Core.FeedbackService.Warn($"操作异常：{ex.Message}"); }
            };
            return b;
        }
    }
}

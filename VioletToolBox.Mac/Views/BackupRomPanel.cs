using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VioletToolBox.Mac.Core;

namespace VioletToolBox.Mac.Views;

/// <summary>
/// 备份助手 / ROM 专区面板：移植自上游 MainWindow.BackupAssistant.cs 与 RomDownload.cs。
/// 备份助手支持照片/视频批量拉取、联系人 VCF 导出与恢复；
/// ROM 专区支持 ROM API 品牌→系列→机型→版本→直链查询，并调用 aria2c 断点续传下载。
/// </summary>
public sealed class BackupRomPanel : UserControl
{
    private readonly ContentControl _content;
    private readonly Button _tabBackup, _tabRom;
    private readonly BackupSubPanel _backup;
    private readonly RomSubPanel _rom;

    public BackupRomPanel(bool romOnly = false)
    {
        _backup = new BackupSubPanel();
        _rom = new RomSubPanel();
        _content = new ContentControl { Content = romOnly ? _rom : _backup };
        _tabBackup = TabButton("备份助手", () => Switch(_backup));
        _tabRom = TabButton("ROM 专区", () => Switch(_rom));
        UpdateTabs();

        Content = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8,
                    Children = { _tabBackup, _tabRom }
                },
                _content
            }
        };
        if (string.Equals(Environment.GetEnvironmentVariable("VIOLET_BACKUP_SUBTAB"), "rom", StringComparison.OrdinalIgnoreCase))
            Switch(_rom);
    }

    private void Switch(Control target)
    {
        _content.Content = target;
        UpdateTabs();
    }

    private void UpdateTabs()
    {
        var active = AppTheme.Brush("#C98F4E");
        var idle = AppTheme.Brush("#EADCC6");
        _tabBackup.Background = ReferenceEquals(_content.Content, _backup) ? active : idle;
        _tabRom.Background = ReferenceEquals(_content.Content, _rom) ? active : idle;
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
        IsReadOnly = true, AcceptsReturn = true, Height = 160, Classes = { "page-caption" },
        FontFamily = new FontFamily("Menlo, monospace"), TextWrapping = TextWrapping.Wrap,
        Background = AppTheme.Brush("#F5EBD9"), Foreground = AppTheme.Brush("#473828")
    };

    private static void AppendLog(TextBox box, string text)
    {
        Dispatcher.UIThread.Post(() =>
        {
            box.Text += $"[{DateTime.Now:HH:mm:ss}] {text}\n";
            if (box.IsFocused) box.CaretIndex = int.MaxValue;
        });
    }

    // ── 备份助手子面板 ────────────────────────────────────────────────

    private sealed class BackupSubPanel : StackPanel
    {
        private sealed class Row
        {
            public string Path { get; init; } = "";
            public bool Selected { get; set; }
        }

        private readonly ObservableCollection<Row> _rows = new();
        private readonly BackupAssistantService _service;
        private readonly TextBox _serial, _log;
        private readonly ComboBox _mode;
        private readonly DataGrid _grid;
        private readonly ProgressBar _progress;
        private readonly TextBlock _status;
        private readonly Button _scan, _selectAll, _deselectAll, _backup, _exportVcf, _restoreVcf, _stop;
        private CancellationTokenSource? _cts;

        public BackupSubPanel()
        {
            Spacing = 10;
            _service = new BackupAssistantService(t => AppendLog(_log, t));
            _log = MakeLog();
            _status = new TextBlock { Text = "就绪", Foreground = AppTheme.Brush("#9A8874") };
            _serial = new TextBox { Watermark = "设备序列号（留空=自动）", Width = 180 };
            _mode = new ComboBox { Width = 130, SelectedIndex = 0, ItemsSource = new[] { "相机照片", "视频文件", "联系人" } };
            _mode.SelectionChanged += (_, _) =>
            {
                var contacts = _mode.SelectedIndex == 2;
                _scan.IsEnabled = !contacts;
                _grid.IsVisible = !contacts;
                _selectAll.IsEnabled = !contacts;
                _deselectAll.IsEnabled = !contacts;
                _backup.IsEnabled = !contacts;
                _status.Text = contacts ? "联系人模式：使用下方导出 / 恢复 VCF 按钮" : "就绪";
            };

            _grid = new DataGrid
            {
                ItemsSource = _rows, AutoGenerateColumns = false, Height = 220,
                RowBackground = AppTheme.Brush("#F7EFE1"),
                HeadersVisibility = DataGridHeadersVisibility.All
            };
            _grid.Columns.Add(new DataGridCheckBoxColumn { Header = "选", Binding = new Avalonia.Data.Binding("Selected"), Width = new DataGridLength(38) });
            _grid.Columns.Add(new DataGridTextColumn { Header = "设备路径", Binding = new Avalonia.Data.Binding("Path"), Width = new DataGridLength(1, DataGridLengthUnitType.Star), IsReadOnly = true });

            _progress = new ProgressBar { Minimum = 0, Maximum = 100, Value = 0, Height = 12 };
            _scan = Btn("扫描设备文件", async () => await ScanAsync());
            _selectAll = Btn("全选", () => { foreach (var r in _rows) r.Selected = true; return Task.CompletedTask; });
            _deselectAll = Btn("取消全选", () => { foreach (var r in _rows) r.Selected = false; return Task.CompletedTask; });
            _backup = Btn("备份选中到 Mac", () => BackupAsync());
            _exportVcf = Btn("导出通讯录 VCF", () => ExportContactsAsync());
            _restoreVcf = Btn("从 VCF 恢复通讯录", () => RestoreContactsAsync());
            _stop = Btn("停止", () => { _cts?.Cancel(); return Task.CompletedTask; });

            Children.Add(Card("备份助手", "照片 / 视频经 adb pull 拉取到 Mac；联系人可导出或恢复 VCF。"));
            Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children = { new TextBlock { Text = "序列号", VerticalAlignment = VerticalAlignment.Center }, _serial, _mode, _scan, _stop }
            });
            Children.Add(_grid);
            Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children = { _selectAll, _deselectAll, _backup, _exportVcf, _restoreVcf, _status }
            });
            Children.Add(_progress);
            Children.Add(_log);
        }

        private string Serial() => _serial.Text?.Trim() ?? "";

        private CancellationToken Begin()
        {
            _cts = new CancellationTokenSource();
            foreach (var b in new[] { _scan, _backup, _exportVcf, _restoreVcf }) b.IsEnabled = false;
            return _cts.Token;
        }

        private void End()
        {
            foreach (var b in new[] { _scan, _backup, _exportVcf, _restoreVcf }) b.IsEnabled = true;
            _cts = null;
        }

        private async Task ScanAsync()
        {
            var ct = Begin();
            try
            {
                var ids = await _service.GetConnectedDeviceIdsAsync(ct);
                if (ids.Count == 0)
                {
                    _status.Text = "未检测到 ADB 设备（需设备状态且已授权 USB 调试）";
                    AppendLog(_log, "错误：未检测到安卓设备");
                    return;
                }
                AppendLog(_log, $"检测到设备：{string.Join(", ", ids)}");
                var files = _mode.SelectedIndex == 0
                    ? await _service.ListPhotosAsync(Serial(), ct)
                    : await _service.ListVideosAsync(Serial(), ct);
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    _rows.Clear();
                    foreach (var f in files) _rows.Add(new Row { Path = f });
                });
                _status.Text = $"扫描到 {files.Count} 个文件";
                AppendLog(_log, $"扫描完成：{files.Count} 个{(_mode.SelectedIndex == 0 ? "照片" : "视频")}");
            }
            finally { End(); }
        }

        private async Task BackupAsync()
        {
            var paths = _rows.Where(r => r.Selected).Select(r => r.Path).ToList();
            if (paths.Count == 0) { AppendLog(_log, "请先勾选要备份的文件"); return; }
            var dir = await PickFolderAsync(this, "选择备份保存目录");
            if (string.IsNullOrEmpty(dir)) { AppendLog(_log, "用户取消了目录选择"); return; }
            var ct = Begin();
            try
            {
                _progress.Value = 0;
                _progress.Maximum = paths.Count;
                var result = await _service.BackupFilesAsync(paths, dir, Serial(),
                    new Progress<(int Done, int Total, string File)>(p =>
                    {
                        Dispatcher.UIThread.Post(() =>
                        {
                            _progress.Value = p.Done;
                            _status.Text = $"备份中 {p.Done}/{p.Total}：{p.File}";
                        });
                    }), ct);
                _status.Text = $"备份完成：成功 {result.Success}，失败 {result.Failed.Count}";
            }
            finally { End(); }
        }

        private async Task ExportContactsAsync()
        {
            var file = await PickSaveFileAsync(this, "选择通讯录保存位置", "contacts.vcf");
            if (string.IsNullOrEmpty(file)) { AppendLog(_log, "已取消导出"); return; }
            var ct = Begin();
            try
            {
                _progress.IsIndeterminate = true;
                var count = await _service.ExportContactsAsync(file, Serial(), ct);
                _status.Text = count > 0 ? $"导出 {count} 个联系人 → {file}" : "未读取到联系人数据";
            }
            finally { _progress.IsIndeterminate = false; End(); }
        }

        private async Task RestoreContactsAsync()
        {
            var file = await PickOpenFileAsync(this, "选择要恢复到手机的 VCF 文件");
            if (string.IsNullOrEmpty(file)) { AppendLog(_log, "已取消恢复"); return; }
            var ct = Begin();
            try
            {
                _progress.IsIndeterminate = true;
                var ok = await _service.UploadVcfToPhoneAsync(file, Serial(), ct);
                _status.Text = ok ? "VCF 已推送到 /sdcard/，请在手机联系人应用中导入" : "推送失败";
            }
            finally { _progress.IsIndeterminate = false; End(); }
        }

        private Button Btn(string label, Func<Task> action)
        {
            var b = new Button { Content = label, Padding = new Thickness(12, 5) };
            b.Click += async (_, _) =>
            {
                try { await action(); Core.FeedbackService.Complete(); }
                catch (OperationCanceledException) { AppendLog(_log, "操作已取消"); }
                catch (Exception ex) { AppendLog(_log, $"错误：{ex.Message}"); Core.FeedbackService.Warn($"操作异常：{ex.Message}"); }
            };
            return b;
        }
    }

    // ── ROM 专区子面板 ────────────────────────────────────────────────

    private sealed class RomSubPanel : StackPanel
    {
        private readonly RomZoneService _rom;
        private readonly ResumableDownloadService _download;
        private readonly TextBox _log;
        private readonly ComboBox _packageType, _brand, _series, _device, _version, _link;
        private readonly TextBox _saveDir, _threads, _headers;
        private readonly ProgressBar _progress;
        private readonly TextBlock _status;
        private readonly Button _qSeries, _qDevices, _qVersions, _qLinks, _downloadBtn, _stop, _pickDir;
        private CancellationTokenSource? _cts;

        public RomSubPanel()
        {
            Spacing = 10;
            _log = MakeLog();
            _rom = new RomZoneService(t => AppendLog(_log, t));
            _download = new ResumableDownloadService(t => AppendLog(_log, t));
            _status = new TextBlock { Text = "就绪", Foreground = AppTheme.Brush("#9A8874") };
            _progress = new ProgressBar { Minimum = 0, Maximum = 100, Value = 0, Height = 12 };

            _packageType = new ComboBox { Width = 120, SelectedIndex = 0, ItemsSource = new[] { "全量包", "售后包" } };
            _brand = new ComboBox { Width = 120, ItemsSource = RomZoneService.GetBrands(false) };
            _series = new ComboBox { Width = 180 };
            _device = new ComboBox { Width = 180 };
            _version = new ComboBox { Width = 260 };
            _link = new ComboBox { Width = 420 };
            _saveDir = new TextBox { Watermark = "保存目录", Width = 280 };
            _threads = new TextBox { Text = "16", Width = 60 };
            _headers = new TextBox { Watermark = "额外请求头（可选，Header: Value 每行一条）", Width = 300 };

            _packageType.SelectionChanged += (_, _) =>
            {
                var afterSales = _packageType.SelectedIndex == 1;
                _brand.ItemsSource = RomZoneService.GetBrands(afterSales);
                _brand.SelectedItem = null;
                _series.Items.Clear(); _device.Items.Clear(); _version.Items.Clear(); _link.Items.Clear();
            };

            _qSeries = Btn("① 查询系列", async () => await QueryAsync(_series, () => _rom.FetchSeriesAsync(Type(), Brand(), Token())));
            _qDevices = Btn("② 查询机型", async () => await QueryAsync(_device, () => _rom.FetchDevicesAsync(Type(), Brand(), Pick(_series), Token())));
            _qVersions = Btn("③ 查询版本", async () => await QueryAsync(_version, () => _rom.FetchVersionsAsync(Type(), Brand(), Pick(_series), Pick(_device), Token())));
            _qLinks = Btn("④ 查询直链", () => QueryLinksAsync());
            _downloadBtn = Btn("开始下载", () => DownloadAsync());
            _stop = Btn("停止", () => { _cts?.Cancel(); return Task.CompletedTask; });
            _pickDir = new Button { Content = "选择目录…", Padding = new Thickness(10, 5), VerticalAlignment = VerticalAlignment.Center };
            _pickDir.Click += async (_, _) =>
            {
                var dir = await PickFolderAsync(this, "选择 ROM 保存目录");
                if (!string.IsNullOrEmpty(dir)) _saveDir.Text = dir;
            };

            Children.Add(Card("ROM 专区",
                $"后端：{RomZoneService.BaseUrl}（可用 VIOLET_ROM_API_BASE 覆盖）。按「系列 → 机型 → 版本 → 直链」逐级查询，" +
                "获取直链后调用 macOS 原生 aria2c 多线程断点续传下载；请合理使用 API，勿高频请求。"));
            Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children = { _packageType, _brand, _qSeries, _series, _qDevices, _device, _qVersions }
            });
            Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children = { _version, _qLinks, _stop }
            });
            Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children = { _link, _pickDir }
            });
            Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children =
                {
                    _saveDir, new TextBlock { Text = "线程", VerticalAlignment = VerticalAlignment.Center },
                    _threads, _headers, _downloadBtn, _status
                }
            });
            Children.Add(_progress);
            Children.Add(_log);
        }

        private string Type() => RomZoneService.ToPackageType(_packageType.SelectedIndex == 1);
        private string Brand() => Pick(_brand);
        private string Pick(ComboBox box) => box.SelectedItem as string ?? "";
        private CancellationToken Token() => _cts?.Token ?? CancellationToken.None;

        private CancellationToken Begin()
        {
            _cts = new CancellationTokenSource();
            foreach (var b in new[] { _qSeries, _qDevices, _qVersions, _qLinks, _downloadBtn }) b.IsEnabled = false;
            return _cts.Token;
        }

        private void End()
        {
            foreach (var b in new[] { _qSeries, _qDevices, _qVersions, _qLinks, _downloadBtn }) b.IsEnabled = true;
            _cts = null;
        }

        private async Task QueryAsync(ComboBox target, Func<Task<List<string>>> fetch)
        {
            var ct = Begin();
            try
            {
                var items = await fetch();
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    target.Items.Clear();
                    foreach (var i in items) target.Items.Add(i);
                    target.SelectedIndex = items.Count > 0 ? 0 : -1;
                });
                _status.Text = $"{items.Count} 项";
                AppendLog(_log, $"查询返回 {items.Count} 项");
            }
            catch (Exception ex) { AppendLog(_log, $"查询失败：{ex.Message}"); _status.Text = "查询失败"; }
            finally { End(); }
        }

        private async Task QueryLinksAsync()
        {
            var ct = Begin();
            try
            {
                var r = await _rom.FetchLinksAsync(Type(), Brand(), Pick(_series), Pick(_device), Pick(_version), ct);
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    _link.Items.Clear();
                    foreach (var l in r.Links) _link.Items.Add(l);
                    _link.SelectedIndex = r.Links.Count > 0 ? 0 : -1;
                });
                _status.Text = $"{r.Links.Count} 条直链";
                AppendLog(_log, $"获取到 {r.Links.Count} 条直链，请求头 {r.RequestHeaders.Count} 项，解析线路 {r.ResolveRoute}");
            }
            catch (Exception ex) { AppendLog(_log, $"直链查询失败：{RomZoneService.SanitizeErrorMessage(ex.Message, "")}"); }
            finally { End(); }
        }

        private async Task DownloadAsync()
        {
            var url = Pick(_link);
            if (string.IsNullOrWhiteSpace(url)) { AppendLog(_log, "请先查询并选择下载直链"); return; }
            var dir = _saveDir.Text?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(dir)) { AppendLog(_log, "请选择保存目录"); return; }
            if (!int.TryParse(_threads.Text?.Trim(), out var threads)) threads = 16;
            threads = Math.Clamp(threads, 1, 32);
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in (_headers.Text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var idx = line.IndexOf(':');
                if (idx > 0) headers[line[..idx].Trim()] = line[(idx + 1)..].Trim();
            }
            var ct = Begin();
            try
            {
                _progress.Value = 0;
                var result = await _download.DownloadAsync(
                    new ResumableDownloadService.DownloadOptions(url, dir, null, threads, headers),
                    p => Dispatcher.UIThread.Post(() =>
                    {
                        _progress.Value = Math.Clamp(p.Percentage, 0, 100);
                        _status.Text = $"{p.Percentage:F1}%  {p.Speed}  ETA {p.Eta}  CN:{p.Connections}";
                    }), ct);
                _status.Text = result.Succeeded ? "下载完成" : $"下载失败：{result.Message}";
            }
            catch (Exception ex) { AppendLog(_log, $"下载异常：{ex.Message}"); }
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
            };
            return b;
        }
    }

    // ── 共享文件选择器 ────────────────────────────────────────────────

    private static async Task<string?> PickFolderAsync(Control owner, string title)
    {
        var dirs = await TopLevel.GetTopLevel(owner)!.StorageProvider.OpenFolderPickerAsync(
            new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
        return dirs.Count > 0 ? dirs[0].TryGetLocalPath() : null;
    }

    private static async Task<string?> PickSaveFileAsync(Control owner, string title, string suggested)
    {
        var file = await TopLevel.GetTopLevel(owner)!.StorageProvider.SaveFilePickerAsync(
            new FilePickerSaveOptions
            {
                Title = title, SuggestedFileName = suggested,
                FileTypeChoices = new[] { new FilePickerFileType("vCard") { Patterns = new[] { "*.vcf" } } }
            });
        return file?.TryGetLocalPath();
    }

    private static async Task<string?> PickOpenFileAsync(Control owner, string title)
    {
        var files = await TopLevel.GetTopLevel(owner)!.StorageProvider.OpenFilePickerAsync(
            new FilePickerOpenOptions
            {
                Title = title, AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("vCard") { Patterns = new[] { "*.vcf" } },
                    FilePickerFileTypes.All
                }
            });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }
}

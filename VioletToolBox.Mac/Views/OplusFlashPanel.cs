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
using VioletToolBox.Mac.Tools;

namespace VioletToolBox.Mac.Views;

/// <summary>欧加线刷面板：移植上游「欧加线刷」页的核心可用流程。</summary>
public sealed class OplusFlashPanel : UserControl
{
    private sealed class Row
    {
        public string Name { get; init; } = "";
        public string Size { get; init; } = "";
        public string Path { get; init; } = "";
        public bool Selected { get; set; } = true;
    }

    private readonly ObservableCollection<Row> _allRows = new();
    private readonly ObservableCollection<Row> _rows = new();
    private readonly OplusFlashService _service;
    private readonly TextBox _source, _search, _log, _urlSource, _urlParts;
    private readonly TextBlock _status;
    private readonly ComboBox _packageMode, _flashMode, _targetSlot, _repairPlatform;
    private readonly CheckBox _eraseFrp, _clearData, _autoReboot, _validateTable;
    private readonly DataGrid _grid;
    private readonly Button _loadBtn, _payloadBtn, _flashBtn, _arbBtn, _deviceArbBtn, _stopBtn, _cloudExtractBtn, _repairFbdBtn;
    private readonly ProgressBar _progress;
    private CancellationTokenSource? _cts;

    public OplusFlashPanel()
    {
        _service = new OplusFlashService(AppendLog);
        _source = new TextBox { Watermark = "选择解包后的镜像目录、售后散包根目录或 OTA 全量包 ZIP" };
        _search = new TextBox { Watermark = "筛选分区…", Width = 180 };
        _search.TextChanged += (_, _) => ApplyFilter();
        _status = new TextBlock { Text = "就绪", Foreground = AppTheme.Brush("#9A8874") };
        _log = new TextBox
        {
            IsReadOnly = true, AcceptsReturn = true, Height = 200, Classes = { "page-caption" },
            FontFamily = new FontFamily("Menlo, monospace"), TextWrapping = TextWrapping.Wrap,
            Background = AppTheme.Brush("#F5EBD9"), Foreground = AppTheme.Brush("#473828")
        };
        _packageMode = new ComboBox { SelectedIndex = 0, Width = 150, ItemsSource = new[] { "全量包解包目录", "售后散包目录" } };
        _flashMode = new ComboBox { SelectedIndex = 0, Width = 210, ItemsSource = new[] { "普通线刷（全量/FB）", "仅 FastbootD（全量/FBD）", "强力线刷（Super 重构）", "AB 通刷（Super 重构）" } };
        _targetSlot = new ComboBox { Width = 100, SelectedIndex = 0, ItemsSource = new[] { "默认 A", "A 槽", "B 槽" } };
        _repairPlatform = new ComboBox { Width = 100, SelectedIndex = 0, ItemsSource = new[] { "高通", "联发科" } };
        _urlSource = new TextBox { Watermark = "云端全量包 URL（http/https，直接按需提取镜像）" };
        _urlParts = new TextBox { Watermark = "分区名（逗号分隔，留空=全部）", Width = 220 };
        _eraseFrp = new CheckBox { Content = "擦除 FRP", IsChecked = true };
        _clearData = new CheckBox { Content = "清除数据" };
        _autoReboot = new CheckBox { Content = "自动重启" };
        _validateTable = new CheckBox { Content = "分区表校验", IsChecked = false };
        _progress = new ProgressBar { Height = 6, Minimum = 0, Maximum = 100, Value = 0 };

        _loadBtn = Btn("加载镜像", () => LoadImagesAsync());
        _payloadBtn = Btn("解包 Payload", () => ExtractPayloadAsync());
        _flashBtn = Btn("开始线刷", () => StartFlashAsync());
        _arbBtn = Btn("本地 ARB 检测", () => CheckArbAsync());
        _deviceArbBtn = Btn("设备侧 ARB 检测", () => CheckDeviceArbAsync());
        _cloudExtractBtn = Btn("云端 URL 提取", () => CloudExtractAsync());
        _repairFbdBtn = Btn("提取修复FBD关键分区", () => ExtractRepairFbdAsync());
        _stopBtn = Btn("停止", () => { _cts?.Cancel(); return Task.CompletedTask; });

        _grid = new DataGrid
        {
            ItemsSource = _rows, AutoGenerateColumns = false, Height = 260,
            RowBackground = AppTheme.Brush("#F7EFE1"),
            HeadersVisibility = DataGridHeadersVisibility.All
        };
        _grid.Columns.Add(new DataGridCheckBoxColumn { Header = "选", Binding = new Avalonia.Data.Binding("Selected"), Width = new DataGridLength(38) });
        _grid.Columns.Add(new DataGridTextColumn { Header = "分区名", Binding = new Avalonia.Data.Binding("Name"), Width = new DataGridLength(1, DataGridLengthUnitType.Star), IsReadOnly = true });
        _grid.Columns.Add(new DataGridTextColumn { Header = "大小", Binding = new Avalonia.Data.Binding("Size"), Width = new DataGridLength(100), IsReadOnly = true });
        _grid.Columns.Add(new DataGridTextColumn { Header = "文件路径", Binding = new Avalonia.Data.Binding("Path"), Width = new DataGridLength(1.4, DataGridLengthUnitType.Star), IsReadOnly = true });

        var root = new StackPanel { Spacing = 10 };
        root.Children.Add(Card("欧加线刷 · Apple Silicon", "AB 通刷需 tmp/my_company.img 与 tmp/my_preload.img；Super 重构会删除并重建双槽逻辑分区，操作不可逆，请提前备份。"));

        root.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children =
            {
                _source,
                new Button { Content = "浏览…", Padding = new Thickness(12, 5) }
            }
        });
        ((Button)((StackPanel)root.Children[^1]).Children[1]).Click += async (_, _) =>
        {
            var path = await PickAsync(_packageMode.SelectedIndex == 1);
            if (!string.IsNullOrEmpty(path)) _source.Text = path;
        };

        root.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 10,
            Children = { _packageMode, _loadBtn, _payloadBtn, _arbBtn, _deviceArbBtn, _stopBtn }
        });
        root.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { _urlSource, _urlParts, _cloudExtractBtn, _repairPlatform, _repairFbdBtn }
        });
        root.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 10,
            Children = { _search, _status }
        });
        root.Children.Add(_grid);
        root.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 10,
            Children = { _flashMode, _targetSlot, _eraseFrp, _clearData, _autoReboot, _validateTable, _flashBtn }
        });
        root.Children.Add(_progress);
        root.Children.Add(_log);
        Content = root;
        UpdateButtons();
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

    private Button Btn(string label, Func<Task> action)
    {
        var b = new Button { Content = label, Padding = new Thickness(12, 5) };
        b.Click += async (_, _) =>
        {
            b.IsEnabled = false;
            try { await action(); Core.FeedbackService.Complete(); }
            catch (OperationCanceledException) { AppendLog("操作已停止"); }
            catch (Exception ex) { AppendLog($"错误：{ex.Message}"); Core.FeedbackService.Warn($"操作异常：{ex.Message}"); }
            finally { UpdateButtons(); }
        };
        return b;
    }

    private void UpdateButtons()
    {
        bool busy = _cts is not null;
        _loadBtn.IsEnabled = !busy;
        _payloadBtn.IsEnabled = !busy;
        _flashBtn.IsEnabled = !busy;
        _arbBtn.IsEnabled = !busy;
        _deviceArbBtn.IsEnabled = !busy;
        _cloudExtractBtn.IsEnabled = !busy;
        _repairFbdBtn.IsEnabled = !busy;
        _stopBtn.IsEnabled = busy;
    }

    private CancellationToken Begin()
    {
        if (_cts is not null) throw new InvalidOperationException("已有操作正在进行");
        _cts = new CancellationTokenSource();
        UpdateButtons();
        return _cts.Token;
    }

    private void End()
    {
        _cts?.Dispose();
        _cts = null;
        UpdateButtons();
    }

    private void AppendLog(string line) =>
        Dispatcher.UIThread.Post(() => _log.Text += $"[{DateTime.Now:HH:mm:ss}] {line}\n");

    private void SetStatus(string s) => Dispatcher.UIThread.Post(() => _status.Text = s);

    private void ApplyFilter()
    {
        var q = _search.Text?.Trim() ?? "";
        var matches = string.IsNullOrEmpty(q)
            ? _allRows.ToList()
            : _allRows.Where(r => r.Name.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        _rows.Clear();
        foreach (var r in matches) _rows.Add(r);
        SetStatus($"显示 {_rows.Count}/{_allRows.Count} 个镜像");
    }

    private async Task<string?> PickAsync(bool folder)
    {
        var top = TopLevel.GetTopLevel(this)!;
        if (folder)
        {
            var dirs = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = false });
            return dirs.Count > 0 ? dirs[0].TryGetLocalPath() : null;
        }
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            AllowMultiple = false,
            FileTypeFilter = new List<FilePickerFileType>
            {
                new("Android OTA 包") { Patterns = new[] { "*.zip", "*.bin", "*.ops", "*.ofp" } }
            }
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    private async Task LoadImagesAsync()
    {
        var path = _source.Text?.Trim();
        if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
        {
            AppendLog("请先选择有效的镜像目录");
            return;
        }
        var items = OplusFlashService.LoadImagesFromDirectory(path, _packageMode.SelectedIndex == 1);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            _allRows.Clear();
            foreach (var i in items)
                _allRows.Add(new Row { Name = i.Name, Size = i.SizeText, Path = i.Path });
            _search.Text = "";
            ApplyFilter();
        });
        AppendLog($"已加载 {items.Count} 个镜像");
    }

    private async Task ExtractPayloadAsync()
    {
        var src = _source.Text?.Trim();
        if (string.IsNullOrEmpty(src) || !File.Exists(src)) { AppendLog("请先选择 OTA ZIP 或 payload.bin"); return; }
        var dir = await PickAsync(true);
        if (string.IsNullOrEmpty(dir)) return;
        var ct = Begin();
        try
        {
            SetStatus("解包 Payload…");
            var items = await _service.ExtractPayloadAsync(src, dir, null, ct);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _allRows.Clear();
                foreach (var i in items)
                    _allRows.Add(new Row { Name = i.Name, Size = i.SizeText, Path = i.Path });
                _search.Text = "";
                ApplyFilter();
                _source.Text = dir;
                _packageMode.SelectedIndex = 0;
            });
            AppendLog($"Payload 解包完成，共 {items.Count} 个镜像");
        }
        finally { End(); }
    }

    private async Task CheckArbAsync()
    {
        var file = await PickAsync(false);
        if (string.IsNullOrEmpty(file)) return;
        try
        {
            var info = OplusFlashService.ParseXblConfigArb(file);
            AppendLog($"[ARB检测] {Path.GetFileName(file)}：{info}");
        }
        catch (Exception ex) { AppendLog($"ARB 检测失败：{ex.Message}"); }
    }

    private async Task CheckDeviceArbAsync()
    {
        var ct = Begin();
        try
        {
            AppendLog("[设备ARB] 正在通过 ADB 回读当前槽 xbl_config…");
            var r = await _service.DetectDeviceArbAsync(null, ct);
            AppendLog($"[设备ARB] {r.Serial}：{r}");
            SetStatus(r.Arb is not null ? "设备侧 ARB 检测完成" : "设备侧 ARB 不可用");
        }
        catch (Exception ex) { AppendLog($"[设备ARB] 检测失败：{ex.Message}"); }
        finally { End(); }
    }

    private async Task CloudExtractAsync()
    {
        var url = _urlSource.Text?.Trim();
        if (string.IsNullOrEmpty(url) || (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                                          !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
                                          !File.Exists(url)))
        { AppendLog("请输入有效的云端全量包 URL 或本地 ZIP / payload.bin 路径"); return; }
        var dir = await PickAsync(true);
        if (string.IsNullOrEmpty(dir)) return;
        var parts = (_urlParts.Text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var ct = Begin();
        try
        {
            SetStatus("云端按需提取镜像…");
            var items = await _service.ExtractPayloadFromUrlAsync(url, dir, parts.Count > 0 ? parts : null, ct);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _allRows.Clear();
                foreach (var i in items) _allRows.Add(new Row { Name = i.Name, Size = i.SizeText, Path = i.Path });
                _search.Text = "";
                ApplyFilter();
                _source.Text = dir;
                _packageMode.SelectedIndex = 0;
            });
            AppendLog($"云提取完成，共 {items.Count} 个镜像 → {dir}");
        }
        finally { End(); }
    }

    private async Task ExtractRepairFbdAsync()
    {
        var platform = _repairPlatform.SelectedItem as string ?? "高通";
        var critical = OplusFlashService.RepairFbdCriticalPartitions[platform];
        var src = _urlSource.Text?.Trim();
        if (string.IsNullOrEmpty(src) || !(src.StartsWith("http", StringComparison.OrdinalIgnoreCase) || File.Exists(src)))
            src = _source.Text?.Trim();
        if (string.IsNullOrEmpty(src) || !(src.StartsWith("http", StringComparison.OrdinalIgnoreCase) || File.Exists(src)))
        { AppendLog("请先选择全量包 ZIP / payload.bin 或填入云端 URL"); return; }
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Daylily_Download");
        Directory.CreateDirectory(dir);
        var ct = Begin();
        try
        {
            AppendLog($"修复 FastbootD（{platform}）：提取 {string.Join(", ", critical)}");
            var items = await _service.ExtractPayloadFromUrlAsync(src, dir, critical.ToHashSet(StringComparer.OrdinalIgnoreCase), ct);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _allRows.Clear();
                foreach (var i in items) _allRows.Add(new Row { Name = i.Name, Size = i.SizeText, Path = i.Path });
                _search.Text = "";
                ApplyFilter();
                _source.Text = dir;
                _packageMode.SelectedIndex = 0;
                _eraseFrp.IsChecked = false;
                _clearData.IsChecked = false;
            });
            AppendLog($"修复 FBD 关键分区提取完成：{items.Count}/{critical.Length} 个 → {dir}");
            SetStatus($"已提取 {items.Count} 个修复 FBD 关键分区，可点击「开始线刷」刷入");
        }
        finally { End(); }
    }

    private async Task StartFlashAsync()
    {
        var images = _allRows.Where(r => r.Selected).Select(r => new OplusFlashService.ImageItem(r.Name, r.Size, r.Path, true)).ToList();
        if (images.Count == 0) { AppendLog("请先勾选要刷写的镜像"); return; }
        if (_validateTable.IsChecked == true)
        {
            try
            {
                var table = await OplusFlashService.ReadFastbootPartitionTableAsync(CancellationToken.None);
                var available = OplusFlashService.ParseAvailablePartitions(table);
                var (ok, missing) = OplusFlashService.ValidatePartitionTableCompatibility(images, available);
                if (!ok)
                {
                    AppendLog($"分区表效验失败：设备缺少分区 {string.Join("、", missing)}，已阻止刷写（若确认包正确可关闭分区表校验）");
                    SetStatus("分区表效验失败");
                    return;
                }
                AppendLog($"分区表效验通过：设备可用分区 {available.Count} 个，固件非逻辑分区全部匹配");
            }
            catch (Exception ex) { AppendLog($"分区表效验无法完成：{ex.Message}"); SetStatus("分区表效验失败"); return; }
        }
        var mode = _flashMode.SelectedIndex switch
        {
            1 => OplusFlashService.FlashMode.PureFastbootd,
            2 => OplusFlashService.FlashMode.Force,
            3 => OplusFlashService.FlashMode.Ab,
            _ => OplusFlashService.FlashMode.Normal
        };
        if (mode is OplusFlashService.FlashMode.Force or OplusFlashService.FlashMode.Ab)
        {
            var ok = await ShowConfirmAsync("确认 Super 重构线刷",
                $"即将以「{(_flashMode.SelectedItem as string)}」模式执行 Super 逻辑分区重构并刷写 {images.Count} 个镜像。\n" +
                "此操作会删除 A/B 双槽逻辑分区并重建，失败可能导致 Super 真死，请确认已备份关键数据。");
            if (!ok) return;
        }
        var targetSlot = _targetSlot.SelectedIndex switch { 1 => "a", 2 => "b", _ => "" };
        var ct = Begin();
        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            await _service.FlashAsync(new OplusFlashService.FlashOptions(
                images, mode, "", _eraseFrp.IsChecked == true,
                _clearData.IsChecked == true, _autoReboot.IsChecked == true, targetSlot), ct);
            SetStatus($"线刷结束，耗时 {sw.Elapsed:mm\\:ss}");
        }
        finally { End(); }
    }

    private async Task<bool> ShowConfirmAsync(string title, string message)
    {
        var tcs = new TaskCompletionSource<bool>();
        var cancel = new Button { Content = "取消", Width = 90 };
        var ok = new Button { Content = "确认开始", Width = 110 };
        var dlg = new Window
        {
            Title = title, Width = 480, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = AppTheme.Brush("#EFE2CE"),
            Content = new StackPanel
            {
                Spacing = 14, Margin = new Thickness(18),
                Children =
                {
                    new TextBlock { Text = message, Classes = { "page-dialog" }, TextWrapping = TextWrapping.Wrap },
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right,
                        Children = { cancel, ok }
                    }
                }
            }
        };
        cancel.Click += (_, _) => { tcs.TrySetResult(false); dlg.Close(); };
        ok.Click += (_, _) => { tcs.TrySetResult(true); dlg.Close(); };
        dlg.Closed += (_, _) => tcs.TrySetResult(false);
        await dlg.ShowDialog((Window)TopLevel.GetTopLevel(this)!);
        return await tcs.Task;
    }
}

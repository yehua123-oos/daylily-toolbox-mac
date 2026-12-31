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
/// 可视刷写面板：从上游「可视刷写」页移植，支持 ADB Root 与 Fastboot 两种模式。
/// 功能：读取分区表、GPT 备份与 rawprogram XML 生成、分区回读/写入/擦除。
/// </summary>
public sealed class VisualFlashPanel : UserControl
{
    private sealed class Row
    {
        public string Name { get; init; } = "";
        public string Size { get; init; } = "";
        public string Type { get; init; } = "";
        public string DevicePath { get; init; } = "";
        public bool Selected { get; set; }
    }

    private readonly ObservableCollection<Row> _allRows = new();
    private readonly ObservableCollection<Row> _rows = new();
    private readonly TextBlock _status;
    private readonly TextBox _log;
    private readonly TextBox _search;
    private readonly ComboBox _mode;
    private readonly DataGrid _grid;
    private readonly Button _readTable, _backupGpt, _readPart, _writePart, _erasePart, _stopBtn;
    private readonly CheckBox _generateXml;
    private CancellationTokenSource? _cts;
    private FastbootVisualService? _service;

    public VisualFlashPanel()
    {
        _service = new FastbootVisualService(AppendLog);
        _status = new TextBlock { Text = "就绪", Foreground = AppTheme.Brush("#9A8874") };
        _log = new TextBox
        {
            IsReadOnly = true, AcceptsReturn = true, Height = 180, Classes = { "page-caption" },
            FontFamily = new FontFamily("Menlo, monospace"), TextWrapping = TextWrapping.Wrap,
            Background = AppTheme.Brush("#F5EBD9"), Foreground = AppTheme.Brush("#473828")
        };
        _search = new TextBox { Watermark = "筛选分区名…", Width = 200 };
        _search.TextChanged += (_, _) => ApplyFilter();
        _mode = new ComboBox
        {
            Width = 150, SelectedIndex = 0,
            ItemsSource = new[] { "ADB Root 模式", "Fastboot 模式" }
        };
        _mode.SelectionChanged += (_, _) => UpdateButtons();

        _generateXml = new CheckBox { Content = "同时生成 rawprogram XML", IsChecked = true, Margin = new Thickness(0, 0, 12, 0) };

        _readTable = Btn("读取分区表", () => ReadTableAsync());
        _backupGpt = Btn("备份 GPT", () => BackupGptAsync());
        _readPart = Btn("回读选中分区", () => ReadSelectedAsync());
        _writePart = Btn("写入镜像", () => WriteAsync());
        _erasePart = Btn("擦除选中分区", () => EraseSelectedAsync());
        _stopBtn = Btn("停止", () => { _cts?.Cancel(); return Task.CompletedTask; });

        _grid = new DataGrid
        {
            ItemsSource = _rows,
            AutoGenerateColumns = false,
            IsReadOnly = false,
            CanUserResizeColumns = true,
            CanUserSortColumns = true,
            Height = 300,
            RowBackground = AppTheme.Brush("#F7EFE1"),
            HeadersVisibility = DataGridHeadersVisibility.All
        };
        _grid.Columns.Add(new DataGridCheckBoxColumn { Header = "选", Binding = new Avalonia.Data.Binding("Selected"), Width = new DataGridLength(38) });
        _grid.Columns.Add(new DataGridTextColumn { Header = "分区名", Binding = new Avalonia.Data.Binding("Name"), Width = new DataGridLength(1, DataGridLengthUnitType.Star), IsReadOnly = true });
        _grid.Columns.Add(new DataGridTextColumn { Header = "大小", Binding = new Avalonia.Data.Binding("Size"), Width = new DataGridLength(100), IsReadOnly = true });
        _grid.Columns.Add(new DataGridTextColumn { Header = "类型", Binding = new Avalonia.Data.Binding("Type"), Width = new DataGridLength(90), IsReadOnly = true });
        _grid.Columns.Add(new DataGridTextColumn { Header = "设备路径", Binding = new Avalonia.Data.Binding("DevicePath"), Width = new DataGridLength(1, DataGridLengthUnitType.Star), IsReadOnly = true });

        var root = new StackPanel { Spacing = 12 };
        root.Children.Add(Card("模式与设备", "ADB 模式需 Shell ROOT；Fastboot 模式支持 getvar / flash / erase。"));
        root.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 10,
            Children = { _mode, _readTable, _backupGpt, _generateXml, _stopBtn }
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
            Children = { _readPart, _writePart, _erasePart }
        });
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
            finally { b.IsEnabled = true; UpdateButtons(); }
        };
        return b;
    }

    private bool IsFastboot => _mode.SelectedIndex == 1;

    private void UpdateButtons()
    {
        bool adb = !IsFastboot;
        _backupGpt.IsEnabled = adb && _cts is null;
        _readPart.IsEnabled = adb && _cts is null;
        _generateXml.IsEnabled = adb;
        _readTable.IsEnabled = _cts is null;
        _writePart.IsEnabled = _cts is null;
        _erasePart.IsEnabled = _cts is null;
        _stopBtn.IsEnabled = _cts is not null;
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

    private void AppendLog(string line)
    {
        var text = $"[{DateTime.Now:HH:mm:ss}] {line}\n";
        Dispatcher.UIThread.Post(() => _log.Text += text);
    }

    private void SetStatus(string s) => Dispatcher.UIThread.Post(() => _status.Text = s);

    private void ApplyFilter()
    {
        var q = _search.Text?.Trim() ?? "";
        var matches = string.IsNullOrEmpty(q)
            ? _allRows.ToList()
            : _allRows.Where(r => r.Name.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        _rows.Clear();
        foreach (var r in matches) _rows.Add(r);
        if (string.IsNullOrEmpty(q)) SetStatus($"共 {_allRows.Count} 个分区");
        else SetStatus($"匹配 {_rows.Count}/{_allRows.Count} 个分区");
    }

    private async Task ReadTableAsync()
    {
        var ct = Begin();
        try
        {
            SetStatus("读取分区表…");
            List<FastbootVisualService.PartitionRow> rows;
            if (IsFastboot)
            {
                var serials = await _service!.ListFastbootSerialsAsync(ct);
                if (serials.Count == 0) { AppendLog("未检测到 Fastboot 设备"); return; }
                AppendLog($"Fastboot 设备：{string.Join(", ", serials)}");
                rows = await _service.ReadFastbootPartitionsAsync(serials[0], ct);
            }
            else
            {
                var device = await _service!.ResolveRootAdbDeviceAsync(ct: ct);
                if (!device.Success) { AppendLog(device.Error); return; }
                rows = await _service.ReadAdbPartitionsAsync(device.Serial, ct);
            }
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _allRows.Clear();
                foreach (var r in rows)
                    _allRows.Add(new Row { Name = r.Name, Size = r.Size, Type = r.Type, DevicePath = r.DevicePath });
                _search.Text = "";
                ApplyFilter();
            });
            SetStatus($"共 {rows.Count} 个分区");
            AppendLog($"分区表读取完成，共 {rows.Count} 个分区");
        }
        finally { End(); }
    }

    private Task<string?> PickFolder(string title) => PickAsync(folder: true, title);
    private Task<string?> PickFile(string title) => PickAsync(folder: false, title);

    private async Task<string?> PickAsync(bool folder, string title)
    {
        var top = TopLevel.GetTopLevel(this)!;
        if (folder)
        {
            var dirs = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
            return dirs.Count > 0 ? dirs[0].TryGetLocalPath() : null;
        }
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = title, AllowMultiple = false });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    private async Task BackupGptAsync()
    {
        var dir = await PickFolder("选择 GPT 备份目录");
        if (string.IsNullOrEmpty(dir)) return;
        var ct = Begin();
        try
        {
            SetStatus("读取物理 GPT…");
            var files = await _service!.BackupGptAsync(dir, _generateXml.IsChecked == true,
                (done, total) => SetStatus($"GPT 探测 {done}/{total}"), ct);
            FastbootVisualService.OpenDirectory(files[0]);
            SetStatus("GPT 备份完成");
        }
        finally { End(); }
    }

    private List<string> SelectedNames() => _rows.Where(r => r.Selected).Select(r => r.Name).ToList();

    private async Task ReadSelectedAsync()
    {
        var names = SelectedNames();
        if (names.Count == 0) { AppendLog("请先勾选要回读的分区"); return; }
        var dir = await PickFolder("选择分区镜像保存目录");
        if (string.IsNullOrEmpty(dir)) return;
        var ct = Begin();
        try
        {
            foreach (var name in names)
            {
                ct.ThrowIfCancellationRequested();
                SetStatus($"回读 {name}…");
                await _service!.ReadPartitionAsync(name, dir, ".img", ct);
            }
            FastbootVisualService.OpenDirectory(dir);
            SetStatus($"已回读 {names.Count} 个分区");
        }
        finally { End(); }
    }

    private async Task WriteAsync()
    {
        var name = await ShowChoiceDialog("选择要写入的分区", _allRows.Select(r => r.Name).ToList());
        if (string.IsNullOrEmpty(name)) return;
        var image = await PickFile("选择分区镜像文件");
        if (string.IsNullOrEmpty(image)) return;
        var ct = Begin();
        try
        {
            SetStatus($"写入 {name}…");
            var serial = "";
            if (IsFastboot)
            {
                var serials = await _service!.ListFastbootSerialsAsync(ct);
                if (serials.Count == 0) { AppendLog("未检测到 Fastboot 设备"); return; }
                serial = serials[0];
            }
            await _service!.WritePartitionAsync(name, image, IsFastboot, serial, ct);
            SetStatus($"写入 {name} 完成");
        }
        finally { End(); }
    }

    private async Task EraseSelectedAsync()
    {
        var names = SelectedNames();
        if (names.Count == 0) { AppendLog("请先勾选要擦除的分区"); return; }
        var ok = await ShowConfirmDialog(names);
        if (!ok) return;
        var ct = Begin();
        try
        {
            SetStatus($"擦除 {names.Count} 个分区…");
            var serial = "";
            if (IsFastboot)
            {
                var serials = await _service!.ListFastbootSerialsAsync(ct);
                if (serials.Count == 0) { AppendLog("未检测到 Fastboot 设备"); return; }
                serial = serials[0];
            }
            await _service!.ErasePartitionAsync(names, IsFastboot, serial, ct);
            SetStatus("擦除完成");
        }
        finally { End(); }
    }

    private async Task<string?> ShowChoiceDialog(string title, IReadOnlyList<string> options)
    {
        var input = new ComboBox { ItemsSource = options, Width = 260, SelectedIndex = 0 };
        return await ShowDialogAsync(title, input, () => input.SelectedItem as string);
    }

    private async Task<bool> ShowConfirmDialog(IReadOnlyList<string> names)
    {
        var preview = string.Join("、", names.Take(6)) + (names.Count > 6 ? $" 等 {names.Count} 个分区" : "");
        var panel = new StackPanel { Spacing = 8, Width = 400 };
        panel.Children.Add(new TextBlock
        {
            Text = $"即将擦除 {names.Count} 个分区：{preview}",
            TextWrapping = TextWrapping.Wrap, Classes = { "page-dialog" }
        });
        panel.Children.Add(new TextBlock
        {
            Text = "擦除分区不等于清理设备，擦除所有分区会导致黑砖，请谨慎操作。",
            TextWrapping = TextWrapping.Wrap, Foreground = AppTheme.Brush("#B8641F")
        });
        return await ShowDialogAsync("确认擦除分区", panel, () => true, confirmText: "确认擦除");
    }

    private async Task<T> ShowDialogAsync<T>(string title, Control body, Func<T> result, string confirmText = "确定")
    {
        var tcs = new TaskCompletionSource<T>();
        var cancel = new Button { Content = "取消", Width = 90, HorizontalAlignment = HorizontalAlignment.Right };
        var ok = new Button { Content = confirmText, Width = 100, HorizontalAlignment = HorizontalAlignment.Right };
        var dlg = new Window
        {
            Title = title, Width = 460, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = AppTheme.Brush("#EFE2CE"),
            Content = new StackPanel
            {
                Spacing = 14, Margin = new Thickness(18),
                Children =
                {
                    body,
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal, Spacing = 10,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Children = { cancel, ok }
                    }
                }
            }
        };
        cancel.Click += (_, _) => { tcs.TrySetResult(default!); dlg.Close(); };
        ok.Click += (_, _) => { tcs.TrySetResult(result()); dlg.Close(); };
        dlg.Closed += (_, _) => tcs.TrySetResult(default!);
        await dlg.ShowDialog((Window)TopLevel.GetTopLevel(this)!);
        return await tcs.Task;
    }
}

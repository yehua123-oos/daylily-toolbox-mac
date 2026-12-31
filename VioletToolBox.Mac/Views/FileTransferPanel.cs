using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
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
/// 文件传输面板：移植自上游「文件传输 / SystemZone」ADB 文件管理器。
/// 支持目录浏览、Root 模式切换、文件传入/传出、新建、重命名与删除。
/// </summary>
public sealed class FileTransferPanel : UserControl
{
    private sealed class Row
    {
        public string Name { get; init; } = "";
        public string Size { get; init; } = "";
        public string Modified { get; init; } = "";
        public string FullPath { get; init; } = "";
        public bool IsDirectory { get; init; }
        public bool Selected { get; set; }
        public FileTransferService.FileItem ToItem() => new(Name, FullPath, 0, 0, IsDirectory, 0);
    }

    private readonly FileTransferService _service;
    private readonly ObservableCollection<Row> _rows = new();
    private readonly TextBox _serial, _path, _log;
    private readonly ComboBox _location;
    private readonly DataGrid _grid;
    private readonly ProgressBar _progress;
    private readonly TextBlock _status;
    private readonly CheckBox _rootMode;
    private readonly Button _load, _up, _push, _pull, _newDir, _newFile, _rename, _delete, _stop;
    private CancellationTokenSource? _cts;

    public FileTransferPanel()
    {
        _service = new FileTransferService(AppendLog);
        _log = new TextBox
        {
            IsReadOnly = true, AcceptsReturn = true, Height = 180, Classes = { "page-caption" },
            FontFamily = new FontFamily("Menlo, monospace"), TextWrapping = TextWrapping.Wrap,
            Background = AppTheme.Brush("#F5EBD9"), Foreground = AppTheme.Brush("#473828")
        };
        _status = new TextBlock { Text = "就绪", Foreground = AppTheme.Brush("#9A8874") };
        _progress = new ProgressBar { Minimum = 0, Maximum = 100, Value = 0, Height = 10 };
        _serial = new TextBox { Watermark = "序列号（留空=自动）", Width = 170 };
        _path = new TextBox { Text = "/sdcard" };
        _location = new ComboBox
        {
            Width = 140, SelectedIndex = 0,
            ItemsSource = new[] { "内部存储", "根目录 /", "相机目录" }
        };
        _location.SelectionChanged += (_, _) =>
        {
            _path.Text = _location.SelectedIndex switch
            {
                1 => "/",
                2 => "/sdcard/DCIM/Camera",
                _ => "/sdcard"
            };
            _rootMode.IsChecked = _location.SelectedIndex == 1;
            if (_rows.Count > 0) _ = LoadAsync();
        };
        _rootMode = new CheckBox { Content = "Root 模式 (su)", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0) };

        _grid = new DataGrid
        {
            ItemsSource = _rows, AutoGenerateColumns = false, Height = 300,
            RowBackground = AppTheme.Brush("#F7EFE1"),
            HeadersVisibility = DataGridHeadersVisibility.All
        };
        _grid.Columns.Add(new DataGridCheckBoxColumn { Header = "选", Binding = new Avalonia.Data.Binding("Selected"), Width = new DataGridLength(38) });
        _grid.Columns.Add(new DataGridTextColumn { Header = "名称", Binding = new Avalonia.Data.Binding("Name"), Width = new DataGridLength(1, DataGridLengthUnitType.Star), IsReadOnly = true });
        _grid.Columns.Add(new DataGridTextColumn { Header = "大小", Binding = new Avalonia.Data.Binding("Size"), Width = new DataGridLength(90), IsReadOnly = true });
        _grid.Columns.Add(new DataGridTextColumn { Header = "修改时间", Binding = new Avalonia.Data.Binding("Modified"), Width = new DataGridLength(130), IsReadOnly = true });
        _grid.Columns.Add(new DataGridTextColumn { Header = "路径", Binding = new Avalonia.Data.Binding("FullPath"), Width = new DataGridLength(1, DataGridLengthUnitType.Star), IsReadOnly = true });
        _grid.DoubleTapped += async (_, _) =>
        {
            if (_grid.SelectedItem is Row row && row.IsDirectory)
            {
                _path.Text = row.FullPath;
                await LoadAsync();
            }
        };

        _load = Btn("加载目录", () => LoadAsync());
        _up = Btn("上级", () => { _path.Text = FileTransferService.ParentRemote(_path.Text?.Trim() ?? "/"); return LoadAsync(); });
        _push = Btn("传入文件到设备", () => PushAsync());
        _pull = Btn("传出选中到 Mac", () => PullAsync());
        _newDir = Btn("新建文件夹", () => CreateAsync(true));
        _newFile = Btn("新建文件", () => CreateAsync(false));
        _rename = Btn("重命名", () => RenameAsync());
        _delete = Btn("删除选中", () => DeleteAsync());
        _stop = Btn("停止", () => { _cts?.Cancel(); return Task.CompletedTask; });

        var root = new StackPanel { Spacing = 10 };
        root.Children.Add(Card("文件传输", "双击进入目录，勾选后可批量传出或删除；访问根目录需 Shell ROOT。"));
        root.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children =
            {
                _location, _path, _load, _up, _serial, _rootMode, _stop
            }
        });
        root.Children.Add(_grid);
        root.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { _push, _pull, _newDir, _newFile, _rename, _delete, _status }
        });
        root.Children.Add(_progress);
        root.Children.Add(_log);
        Content = root;
    }

    private string Serial() => _serial.Text?.Trim() ?? "";
    private bool RootMode() => _rootMode.IsChecked == true;
    private CancellationToken Token() => _cts?.Token ?? CancellationToken.None;

    private void AppendLog(string text)
    {
        Dispatcher.UIThread.Post(() =>
        {
            _log.Text += $"[{DateTime.Now:HH:mm:ss}] {text}\n";
            if (_log.IsFocused) _log.CaretIndex = int.MaxValue;
        });
    }

    private void SetStatus(string text) => Dispatcher.UIThread.Post(() => _status.Text = text);

    private CancellationToken Begin()
    {
        _cts = new CancellationTokenSource();
        foreach (var b in new[] { _load, _up, _push, _pull, _newDir, _newFile, _rename, _delete })
            b.IsEnabled = false;
        return _cts.Token;
    }

    private void End()
    {
        foreach (var b in new[] { _load, _up, _push, _pull, _newDir, _newFile, _rename, _delete })
            b.IsEnabled = true;
        _cts = null;
    }

    private async Task LoadAsync()
    {
        var ct = Begin();
        try
        {
            var dir = _path.Text?.Trim() ?? "/sdcard";
            SetStatus("读取目录…");
            var items = await _service.ListDirectoryAsync(dir, RootMode(), Serial(), ct);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _rows.Clear();
                foreach (var i in items)
                    _rows.Add(new Row
                    {
                        Name = i.Name, Size = i.SizeText, Modified = i.TimeText,
                        FullPath = i.FullPath, IsDirectory = i.IsDirectory
                    });
            });
            SetStatus($"{dir}：{items.Count} 项");
        }
        catch (Exception ex) { AppendLog($"加载失败：{ex.Message}"); }
        finally { End(); }
    }

    private List<Row> SelectedRows() => _rows.Where(r => r.Selected).ToList();

    private async Task PushAsync()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top?.StorageProvider is null) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择要传入设备的文件", AllowMultiple = true
        });
        var paths = files.Select(f => f.TryGetLocalPath() ?? "").Where(File.Exists).ToList();
        if (paths.Count == 0) { AppendLog("未选择本地文件"); return; }
        var ct = Begin();
        try
        {
            _progress.Value = 0;
            _progress.Maximum = paths.Count;
            var r = await _service.PushFilesAsync(paths, _path.Text?.Trim() ?? "/sdcard", RootMode(), Serial(), ct);
            _progress.Value = r.Total;
            SetStatus($"传入成功 {r.Success}/{r.Total}");
            await LoadAsyncSilently(ct);
        }
        catch (OperationCanceledException) { AppendLog("操作已取消"); }
        catch (Exception ex) { AppendLog($"传入异常：{ex.Message}"); }
        finally { End(); }
    }

    private async Task PullAsync()
    {
        var rows = SelectedRows();
        if (rows.Count == 0) { AppendLog("请先勾选要传出的文件或目录"); return; }
        var top = TopLevel.GetTopLevel(this);
        if (top?.StorageProvider is null) return;
        var dirs = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "选择 Mac 保存目录", AllowMultiple = false
        });
        var dir = dirs.Count > 0 ? dirs[0].TryGetLocalPath() : null;
        if (string.IsNullOrEmpty(dir)) { AppendLog("用户取消目录选择"); return; }
        var ct = Begin();
        try
        {
            _progress.Value = 0;
            _progress.Maximum = rows.Count;
            var r = await _service.PullFilesAsync(rows.Select(x => x.ToItem()), dir, RootMode(), Serial(), ct);
            _progress.Value = r.Total;
            SetStatus($"传出成功 {r.Success}/{r.Total} → {dir}");
        }
        catch (OperationCanceledException) { AppendLog("操作已取消"); }
        catch (Exception ex) { AppendLog($"传出异常：{ex.Message}"); }
        finally { End(); }
    }

    private async Task CreateAsync(bool isDirectory)
    {
        var name = await ShowTextDialogAsync(isDirectory ? "新建文件夹" : "新建文件", "名称：", "");
        if (string.IsNullOrWhiteSpace(name)) return;
        var ct = Begin();
        try
        {
            var ok = await _service.CreateEntryAsync(_path.Text?.Trim() ?? "/sdcard", name, isDirectory, RootMode(), Serial(), ct);
            SetStatus(ok ? "创建成功" : "创建失败");
            if (ok) await LoadAsyncSilently(ct);
        }
        finally { End(); }
    }

    private async Task RenameAsync()
    {
        var row = SelectedRows().FirstOrDefault();
        if (row is null) { AppendLog("请先勾选一项再重命名"); return; }
        var name = await ShowTextDialogAsync("重命名", "新名称：", row.Name);
        if (string.IsNullOrWhiteSpace(name) || name == row.Name) return;
        var ct = Begin();
        try
        {
            var ok = await _service.RenameEntryAsync(row.FullPath, name, RootMode(), Serial(), ct);
            SetStatus(ok ? "重命名成功" : "重命名失败（名称可能已存在）");
            if (ok) await LoadAsyncSilently(ct);
        }
        finally { End(); }
    }

    private async Task DeleteAsync()
    {
        var rows = SelectedRows();
        if (rows.Count == 0) { AppendLog("请先勾选要删除的项目"); return; }
        var ok = await ShowConfirmAsync("确认删除",
            $"即将从设备删除 {rows.Count} 项：\n{string.Join("\n", rows.Take(10).Select(r => r.FullPath))}" +
            (rows.Count > 10 ? $"\n…等共 {rows.Count} 项" : "") +
            "\n\n目录将递归删除且不可恢复，请确认。");
        if (!ok) return;
        var ct = Begin();
        try
        {
            var deleted = await _service.DeleteEntriesAsync(rows.Select(r => r.ToItem()), RootMode(), Serial(), ct);
            SetStatus($"已删除 {deleted}/{rows.Count}");
            await LoadAsyncSilently(ct);
        }
        finally { End(); }
    }

    private async Task LoadAsyncSilently(CancellationToken ct)
    {
        var items = await _service.ListDirectoryAsync(_path.Text?.Trim() ?? "/sdcard", RootMode(), Serial(), ct);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            _rows.Clear();
            foreach (var i in items)
                _rows.Add(new Row
                {
                    Name = i.Name, Size = i.SizeText, Modified = i.TimeText,
                    FullPath = i.FullPath, IsDirectory = i.IsDirectory
                });
        });
    }

    private async Task<string?> ShowTextDialogAsync(string title, string label, string initial)
    {
        var box = new TextBox { Text = initial, Width = 300, Classes = { "page-dialog" } };
        var tcs = new TaskCompletionSource<string?>();
        var cancel = new Button { Content = "取消", Width = 90 };
        var ok = new Button { Content = "确定", Width = 90 };
        var dlg = BuildDialog(title, new StackPanel
        {
            Spacing = 10, Children = { new TextBlock { Text = label, Classes = { "page-dialog" } }, box }
        }, cancel, ok);
        cancel.Click += (_, _) => { tcs.TrySetResult(null); dlg.Close(); };
        ok.Click += (_, _) => { tcs.TrySetResult(box.Text?.Trim()); dlg.Close(); };
        dlg.Closed += (_, _) => tcs.TrySetResult(null);
        await dlg.ShowDialog((Window)TopLevel.GetTopLevel(this)!);
        return await tcs.Task;
    }

    private async Task<bool> ShowConfirmAsync(string title, string message)
    {
        var tcs = new TaskCompletionSource<bool>();
        var cancel = new Button { Content = "取消", Width = 90 };
        var ok = new Button { Content = "确认删除", Width = 110 };
        var dlg = BuildDialog(title, new TextBlock { Text = message, Classes = { "page-dialog" }, TextWrapping = TextWrapping.Wrap }, cancel, ok);
        cancel.Click += (_, _) => { tcs.TrySetResult(false); dlg.Close(); };
        ok.Click += (_, _) => { tcs.TrySetResult(true); dlg.Close(); };
        dlg.Closed += (_, _) => tcs.TrySetResult(false);
        await dlg.ShowDialog((Window)TopLevel.GetTopLevel(this)!);
        return await tcs.Task;
    }

    private static Window BuildDialog(string title, Control body, Button cancel, Button ok) => new()
    {
        Title = title, Width = 440, SizeToContent = SizeToContent.Height,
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
            try { await action(); Core.FeedbackService.Complete(); }
            catch (OperationCanceledException) { AppendLog("操作已取消"); }
            catch (Exception ex) { AppendLog($"错误：{ex.Message}"); Core.FeedbackService.Warn($"操作异常：{ex.Message}"); }
            finally { End(); }
        };
        return b;
    }
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Payload_Dumper_C_.Core;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VioletToolBox.Mac.Core;

namespace VioletToolBox.Mac.Views;

/// <summary>对齐上游「Payload」页：全量包 ZIP / payload.bin / HTTP(S) 直链的分区表读取与按需提取。</summary>
public sealed class PayloadPanel : UserControl
{
    private sealed class Row : INotifyPropertyChanged
    {
        private bool _selected = true;
        public bool Selected
        {
            get => _selected;
            set { if (_selected == value) return; _selected = value; OnPropertyChanged(); }
        }
        public string Name { get; init; } = "";
        public string Size { get; init; } = "";
        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    private readonly TextBox _source, _outDir, _workers, _log;
    private readonly Button _read, _extract, _stop, _all, _none, _pickFile, _pickDir;
    private readonly DataGrid _grid;
    private readonly ObservableCollection<Row> _rows = new();
    private readonly ProgressBar _progress;
    private readonly TextBlock _status;
    private PayloadContext? _ctx;
    private CancellationTokenSource? _cts;

    public PayloadPanel()
    {
        _source = new TextBox { Watermark = "OTA 全量包 ZIP / payload.bin 路径，或 HTTP(S) 直链" };
        _outDir = new TextBox { Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "黄花菜工具箱", "Payload") };
        _workers = new TextBox { Text = "4", Width = 56 };
        _status = new TextBlock { Text = "就绪", Foreground = AppTheme.Brush("#87725C") };
        _progress = new ProgressBar { Minimum = 0, Maximum = 100, Value = 0, Height = 6 };
        _log = new TextBox
        {
            IsReadOnly = true, AcceptsReturn = true, Height = 180, Classes = { "page-caption" },
            FontFamily = new FontFamily("Menlo, monospace"), TextWrapping = TextWrapping.Wrap,
            Background = AppTheme.Brush("#F5EBD9"), Foreground = AppTheme.Brush("#473828")
        };
        _grid = new DataGrid
        {
            ItemsSource = _rows, AutoGenerateColumns = false, Height = 260,
            RowBackground = AppTheme.Brush("#F7EFE1"),
            HeadersVisibility = DataGridHeadersVisibility.All
        };
        _grid.Columns.Add(new DataGridCheckBoxColumn { Header = "提取", Binding = new Avalonia.Data.Binding("Selected"), Width = new DataGridLength(60), IsReadOnly = false });
        _grid.Columns.Add(new DataGridTextColumn { Header = "分区名", Binding = new Avalonia.Data.Binding("Name"), Width = new DataGridLength(1, DataGridLengthUnitType.Star), IsReadOnly = true });
        _grid.Columns.Add(new DataGridTextColumn { Header = "大小", Binding = new Avalonia.Data.Binding("Size"), Width = new DataGridLength(120), IsReadOnly = true });

        _read = new Button { Content = "读取分区表", Padding = new Thickness(12, 5) };
        _extract = new Button { Content = "开始提取", Padding = new Thickness(12, 5) };
        _stop = new Button { Content = "停止", Padding = new Thickness(12, 5), IsEnabled = false };
        _all = new Button { Content = "全选", Padding = new Thickness(10, 5) };
        _none = new Button { Content = "取消全选", Padding = new Thickness(10, 5) };
        _pickFile = new Button { Content = "选择文件…", Padding = new Thickness(10, 5) };
        _pickDir = new Button { Content = "浏览…", Padding = new Thickness(10, 5) };

        _pickFile.Click += async (_, _) =>
        {
            var files = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { AllowMultiple = false });
            if (files.Count > 0) _source.Text = files[0].TryGetLocalPath() ?? _source.Text;
        };
        _pickDir.Click += async (_, _) =>
        {
            var dirs = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions());
            if (dirs.Count > 0) _outDir.Text = dirs[0].TryGetLocalPath() ?? _outDir.Text;
        };
        _read.Click += async (_, _) => await ReadManifestAsync();
        _all.Click += (_, _) => { foreach (var r in _rows) r.Selected = true; };
        _none.Click += (_, _) => { foreach (var r in _rows) r.Selected = false; };
        _extract.Click += async (_, _) => await ExtractAsync();
        _stop.Click += (_, _) => _cts?.Cancel();

        var root = new StackPanel { Spacing = 10 };
        root.Children.Add(Card("Payload · 全量包分区表与按需提取", "直接解析 OTA ZIP / payload.bin（或 HTTP(S) 直链），支持按分区勾选提取，无需 Windows 组件。"));

        root.Children.Add(new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 6,
            Children = { _source, _pickFile }
        });
        _source.SetValue(Grid.ColumnProperty, 0);
        _pickFile.SetValue(Grid.ColumnProperty, 1);

        root.Children.Add(new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto"),
            ColumnSpacing = 8,
            Children = { _outDir, _pickDir, new TextBlock { Text = "线程", VerticalAlignment = VerticalAlignment.Center }, _workers }
        });
        _outDir.SetValue(Grid.ColumnProperty, 0);
        _pickDir.SetValue(Grid.ColumnProperty, 1);
        ((TextBlock)((Grid)root.Children[^1]).Children[2]).SetValue(Grid.ColumnProperty, 2);
        _workers.SetValue(Grid.ColumnProperty, 3);

        root.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { _read, _all, _none, _extract, _stop, _status }
        });
        root.Children.Add(_grid);
        root.Children.Add(_progress);
        root.Children.Add(_log);
        Content = root;
    }

    private async Task ReadManifestAsync()
    {
        var src = _source.Text?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(src)) { AppendLog("请先选择 Payload 源文件或输入直链"); return; }
        _read.IsEnabled = false;
        _status.Text = "读取分区表…";
        try
        {
            var reader = await PayloadProcessing.OpenSourceAsync(src, CancellationToken.None);
            _ctx = await PayloadProcessing.ReadManifestAsync(reader, CancellationToken.None);
            var parts = PayloadProcessing.GetPartitions(_ctx);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _rows.Clear();
                foreach (var p in parts)
                    _rows.Add(new Row { Name = p.Name, Size = p.SizeReadable });
                _status.Text = $"清单含 {parts.Count} 个分区";
            });
            AppendLog($"已加载分区表：{parts.Count} 个分区（块大小 {_ctx.BlockSize} 字节）");
        }
        catch (Exception ex)
        {
            AppendLog($"读取分区表失败：{ex.Message}");
            _status.Text = "读取失败";
            FeedbackService.Warn($"Payload 分区表读取失败：{ex.Message}");
        }
        finally { _read.IsEnabled = true; }
    }

    private async Task ExtractAsync()
    {
        if (_ctx is null) { AppendLog("请先点击「读取分区表」"); return; }
        var dst = _outDir.Text?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(dst)) { AppendLog("请选择输出目录"); return; }
        int workers = int.TryParse(_workers.Text?.Trim(), out var w) ? Math.Clamp(w, 1, 16) : 4;
        var selected = _rows.Where(r => r.Selected).Select(r => r.Name).ToHashSet(StringComparer.Ordinal);
        if (selected.Count == 0) { AppendLog("请至少勾选一个分区"); return; }

        _cts = new CancellationTokenSource();
        _extract.IsEnabled = false;
        _read.IsEnabled = false;
        _stop.IsEnabled = true;
        _progress.Value = 0;
        _status.Text = $"提取 {selected.Count} 个分区…";
        var progress = new Progress<(long DoneBytes, long TotalBytes)>(p =>
            Dispatcher.UIThread.Post(() =>
                _progress.Value = p.TotalBytes > 0 ? Math.Clamp((double)p.DoneBytes / p.TotalBytes * 100, 0, 100) : 0));
        try
        {
            await PayloadProcessing.ExtractPartitionsAsync(_ctx, selected, dst, workers, AppendLog, progress, _cts.Token);
            if (_cts.IsCancellationRequested)
            {
                _status.Text = "已停止";
                FeedbackService.Warn("Payload 提取已停止");
            }
            else
            {
                _status.Text = $"提取完成：{selected.Count} 个分区";
                AppendLog($"提取完成 → {dst}");
                FeedbackService.Success($"Payload 提取完成（{selected.Count} 个分区）");
            }
        }
        catch (OperationCanceledException)
        {
            _status.Text = "已停止";
            FeedbackService.Warn("Payload 提取已停止");
        }
        catch (Exception ex)
        {
            AppendLog($"提取失败：{ex.Message}");
            _status.Text = "提取失败";
            FeedbackService.Warn($"Payload 提取失败：{ex.Message}");
        }
        finally
        {
            _extract.IsEnabled = true;
            _read.IsEnabled = true;
            _stop.IsEnabled = false;
        }
    }

    private void AppendLog(string text) => Dispatcher.UIThread.Post(() =>
    {
        _log.Text += $"[{DateTime.Now:HH:mm:ss}] {text}\n";
        if (_log.IsFocused) _log.CaretIndex = int.MaxValue;
    });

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
}

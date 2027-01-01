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
using System.Threading.Tasks;
using VioletToolBox.Mac.Core;

namespace VioletToolBox.Mac.Views;

/// <summary>对齐上游「下载专区 / 刷机资源」：8 类云更新高频刷机文件清单、下载与复制链接。</summary>
public sealed class DownloadZonePanel : UserControl
{
    private readonly DownloadZoneService _service;
    private readonly ResumableDownloadService _downloader;
    private readonly ObservableCollection<DownloadZoneService.FileItem> _items = new();
    private readonly ComboBox _category;
    private readonly TextBox _search, _dir, _log;
    private readonly DataGrid _grid;
    private readonly TextBlock _status;
    private readonly Button _refresh, _download, _copy, _pickDir;
    private readonly ProgressBar _progress;
    private bool _loading;

    public DownloadZonePanel()
    {
        _service = new DownloadZoneService(AppendLog);
        _downloader = new ResumableDownloadService(AppendLog);
        _category = new ComboBox
        {
            Width = 170, SelectedIndex = 0,
            ItemsSource = DownloadZoneService.Categories.Select(c => c.Name).ToArray()
        };
        _search = new TextBox { Watermark = "筛选文件…", Width = 220 };
        _dir = new TextBox
        {
            Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "黄花菜工具箱"),
            Width = 380
        };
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
            ItemsSource = _items, AutoGenerateColumns = false, Height = 300,
            RowBackground = AppTheme.Brush("#F7EFE1"),
            HeadersVisibility = DataGridHeadersVisibility.All
        };
        _grid.Columns.Add(new DataGridTextColumn { Header = "文件名", Binding = new Avalonia.Data.Binding("Name"), Width = new DataGridLength(1, DataGridLengthUnitType.Star), IsReadOnly = true });
        _grid.Columns.Add(new DataGridTextColumn { Header = "下载链接", Binding = new Avalonia.Data.Binding("Url"), Width = new DataGridLength(1.4, DataGridLengthUnitType.Star), IsReadOnly = true });

        _refresh = new Button { Content = "刷新清单", Padding = new Thickness(12, 5) };
        _download = new Button { Content = "下载选中", Padding = new Thickness(12, 5) };
        _copy = new Button { Content = "复制链接", Padding = new Thickness(12, 5) };
        _pickDir = new Button { Content = "下载目录…", Padding = new Thickness(10, 5) };

        _category.SelectionChanged += async (_, _) => await LoadAsync();
        _search.TextChanged += (_, _) => ApplyFilter();
        _refresh.Click += async (_, _) => await LoadAsync();
        _download.Click += async (_, _) => await DownloadAsync();
        _copy.Click += async (_, _) => await CopyAsync();
        _pickDir.Click += async (_, _) =>
        {
            var dirs = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions());
            if (dirs.Count > 0) _dir.Text = dirs[0].TryGetLocalPath() ?? _dir.Text;
        };
        Loaded += async (_, _) => await LoadAsync();

        var root = new StackPanel { Spacing = 10 };
        root.Children.Add(Card("下载专区 · 刷机资源", ""));
        root.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { _category, _refresh, _search, _status }
        });
        root.Children.Add(_grid);
        root.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { _dir, _pickDir, _download, _copy }
        });
        root.Children.Add(_progress);
        root.Children.Add(_log);
        Content = root;
    }

    private void ApplyFilter()
    {
        var q = _search.Text?.Trim() ?? "";
        _items.Clear();
        var cat = DownloadZoneService.Categories[_category.SelectedIndex >= 0 ? _category.SelectedIndex : 0];
        // 先用缓存（可根据当前类别重新加载时保留列表）；筛选直接对 _all 做
        foreach (var item in _all.Where(x => string.IsNullOrEmpty(q) ||
                     x.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                     x.Url.Contains(q, StringComparison.OrdinalIgnoreCase)))
            _items.Add(item);
        _status.Text = $"显示 {_items.Count}/{_all.Count} 条 · {cat.Name}";
    }

    private List<DownloadZoneService.FileItem> _all = new();

    private async Task LoadAsync()
    {
        if (_loading) return;
        var cat = DownloadZoneService.Categories[_category.SelectedIndex >= 0 ? _category.SelectedIndex : 0];
        _loading = true;
        _refresh.IsEnabled = false;
        _status.Text = $"正在加载 {cat.Name}…";
        try
        {
            _all = await _service.FetchAsync(cat);
            await Dispatcher.UIThread.InvokeAsync(ApplyFilter);
        }
        catch (Exception ex) { AppendLog($"加载失败：{ex.Message}"); _status.Text = "加载失败"; }
        finally { _loading = false; _refresh.IsEnabled = true; }
    }

    private DownloadZoneService.FileItem? Selected()
        => _grid.SelectedItem as DownloadZoneService.FileItem;

    private async Task DownloadAsync()
    {
        var item = Selected();
        if (item is null || !item.IsDownloadable) { AppendLog("请选择可下载的文件条目"); return; }
        var defaultDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Downloads", "黄花菜工具箱");
        var dir = _dir.Text?.Trim();
        if (string.IsNullOrWhiteSpace(dir)) dir = defaultDir;
        Directory.CreateDirectory(dir);
        _dir.Text = dir;
        _download.IsEnabled = false;
        _progress.Value = 0;
        try
        {
            var r = await _downloader.DownloadAsync(new ResumableDownloadService.DownloadOptions(
                    item.Url, dir, item.Name, 8),
                p => Dispatcher.UIThread.Post(() => _progress.Value = Math.Clamp(p.Percentage, 0, 100)));
            _status.Text = r.Succeeded ? $"下载完成：{item.Name}" : "下载失败";
            AppendLog($"{item.Name}：{r.Message}");
            if (r.Succeeded) Core.FeedbackService.Success($"「{item.Name}」下载完成");
            else Core.FeedbackService.Warn($"「{item.Name}」下载失败");
        }
        catch (Exception ex)
        {
            AppendLog($"下载失败：{ex.Message}");
            _status.Text = "下载失败";
            Core.FeedbackService.Warn($"「{item.Name}」下载失败：{ex.Message}");
        }
        finally { _download.IsEnabled = true; }
    }

    private async Task CopyAsync()
    {
        var item = Selected();
        if (item is null) return;
        try
        {
            await TopLevel.GetTopLevel(this)!.Clipboard!.SetTextAsync(item.Url);
            _status.Text = "链接已复制";
            AppendLog($"已复制：{item.Url}");
        }
        catch (Exception ex) { AppendLog($"复制失败：{ex.Message}"); }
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

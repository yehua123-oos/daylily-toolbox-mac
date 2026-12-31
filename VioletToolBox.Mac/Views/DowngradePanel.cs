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
using SmartTool;

namespace VioletToolBox.Mac.Views;

/// <summary>
/// 降级助手面板：直接驱动上游 1,229 行纯托管 SmartTool.DowngradeTool，
/// 通过 ADB server (5037) 与手机端 OTA 降级助手通信，查询并下载 ColorOS 降级包。
/// macOS 侧经 Compat/Aria2DownloadService 转发到原生 aria2c 多线程下载。
/// </summary>
public sealed class DowngradePanel : UserControl
{
    private sealed class Row
    {
        public int Index { get; init; }
        public string ColorOs { get; init; } = "";
        public string Android { get; init; } = "";
        public string Size { get; init; } = "";
        public string OtaVersion { get; init; } = "";
        public string Url { get; init; } = "";
    }

    private readonly ObservableCollection<Row> _rows = new();
    private readonly TextBox _port, _dir, _apk, _pushOnly, _log;
    private readonly CheckBox _installApk, _queryOnly;
    private readonly DataGrid _grid;
    private readonly ProgressBar _progress;
    private readonly TextBlock _status;
    private readonly Button _query, _download, _pickDir, _pickApk;
    private readonly DowngradeTool _tool;
    private bool _busy;

    public DowngradePanel()
    {
        _log = new TextBox
        {
            IsReadOnly = true, AcceptsReturn = true, Height = 240, Classes = { "page-caption" },
            FontFamily = new FontFamily("Menlo, monospace"), TextWrapping = TextWrapping.Wrap,
            Background = AppTheme.Brush("#F5EBD9"), Foreground = AppTheme.Brush("#473828")
        };
        _status = new TextBlock { Text = "就绪", Foreground = AppTheme.Brush("#9A8874") };
        _progress = new ProgressBar { Minimum = 0, Maximum = 100, Value = 0, Height = 10 };
        _port = new TextBox { Text = "8500", Width = 70 };
        _dir = new TextBox { Watermark = "下载目录（留空=~/ColorOSData）", Width = 260 };
        _apk = new TextBox { Watermark = "手机端降级助手 APK 路径（可选）", Width = 250 };
        _pushOnly = new TextBox { Watermark = "仅推送本地包路径（可选）", Width = 220 };
        _installApk = new CheckBox { Content = "查询前安装 APK", VerticalAlignment = VerticalAlignment.Center };
        _queryOnly = new CheckBox { Content = "仅查询不下载", IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
        _pickDir = new Button { Content = "选择目录…", Padding = new Thickness(10, 5) };
        _pickApk = new Button { Content = "选择 APK…", Padding = new Thickness(10, 5) };

        _grid = new DataGrid
        {
            ItemsSource = _rows, AutoGenerateColumns = false, Height = 220,
            RowBackground = AppTheme.Brush("#F7EFE1"),
            HeadersVisibility = DataGridHeadersVisibility.All
        };
        _grid.Columns.Add(new DataGridTextColumn { Header = "#", Binding = new Avalonia.Data.Binding("Index"), Width = new DataGridLength(40), IsReadOnly = true });
        _grid.Columns.Add(new DataGridTextColumn { Header = "ColorOS", Binding = new Avalonia.Data.Binding("ColorOs"), Width = new DataGridLength(150), IsReadOnly = true });
        _grid.Columns.Add(new DataGridTextColumn { Header = "Android", Binding = new Avalonia.Data.Binding("Android"), Width = new DataGridLength(80), IsReadOnly = true });
        _grid.Columns.Add(new DataGridTextColumn { Header = "大小", Binding = new Avalonia.Data.Binding("Size"), Width = new DataGridLength(80), IsReadOnly = true });
        _grid.Columns.Add(new DataGridTextColumn { Header = "OTA 版本", Binding = new Avalonia.Data.Binding("OtaVersion"), Width = new DataGridLength(1, DataGridLengthUnitType.Star), IsReadOnly = true });
        _grid.Columns.Add(new DataGridTextColumn { Header = "下载直链", Binding = new Avalonia.Data.Binding("Url"), Width = new DataGridLength(1, DataGridLengthUnitType.Star), IsReadOnly = true });

        _query = Btn("查询降级包", true);
        _download = Btn("下载并执行降级", false);
        _pickDir.Click += async (_, _) =>
        {
            var dirs = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "选择降级包保存目录" });
            if (dirs.Count > 0) _dir.Text = dirs[0].TryGetLocalPath() ?? "";
        };
        _pickApk.Click += async (_, _) =>
        {
            var files = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "选择降级助手 APK", AllowMultiple = false });
            if (files.Count > 0) _apk.Text = files[0].TryGetLocalPath() ?? "";
        };

        _tool = new DowngradeTool(AppendLog);
        _tool.OnPackagesFound = packages => Dispatcher.UIThread.Post(() =>
        {
            _rows.Clear();
            foreach (var p in packages)
                _rows.Add(new Row
                {
                    Index = p.Index, ColorOs = p.ColorOSVersion ?? "", Android = p.AndroidVersionDisplay,
                    Size = $"{p.SizeGB:0.00} GB", OtaVersion = p.OtaVersion ?? "", Url = p.DownloadUrl ?? ""
                });
            _status.Text = $"查询到 {packages.Count} 个降级包";
        });
        _tool.OnDownloadProgress = (percent, speed, info) => Dispatcher.UIThread.Post(() =>
        {
            _progress.Value = Math.Clamp(percent, 0, 100);
            _status.Text = $"{percent:F1}%  {speed:0.0} MB/s  {info}";
        });

        var root = new StackPanel { Spacing = 10 };
        root.Children.Add(Card("降级助手（OPPO / 一加 ColorOS）", "降级会清空设备数据，请务必提前备份；流程开始后不支持中途取消。"));
        root.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children =
            {
                new TextBlock { Text = "端口", VerticalAlignment = VerticalAlignment.Center },
                _port, _dir, _pickDir, _installApk, _queryOnly
            }
        });
        root.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { _apk, _pickApk, _pushOnly }
        });
        root.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { _query, _download, _status }
        });
        root.Children.Add(_grid);
        root.Children.Add(_progress);
        root.Children.Add(_log);
        Content = root;
    }

    private void AppendLog(string text) => Dispatcher.UIThread.Post(() =>
    {
        _log.Text += $"[{DateTime.Now:HH:mm:ss}] {text}\n";
        if (_log.IsFocused) _log.CaretIndex = int.MaxValue;
    });

    private Button Btn(string label, bool queryOnly)
    {
        var b = new Button { Content = label, Padding = new Thickness(14, 6) };
        b.Click += async (_, _) =>
        {
            if (_busy) return;
            _busy = true;
            _query.IsEnabled = false;
            _download.IsEnabled = false;
            _progress.Value = 0;
            try
            {
                var options = new DowngradeTool.DowngradeOptions
                {
                    Port = int.TryParse(_port.Text?.Trim(), out var p) ? p : 8500,
                    DownloadDir = _dir.Text?.Trim() ?? "",
                    ApkPath = _apk.Text?.Trim() ?? "",
                    InstallApkBeforeQuery = _installApk.IsChecked == true,
                    PushOnlyFile = _pushOnly.Text?.Trim() ?? "",
                    QueryOnly = queryOnly
                };
                if (!queryOnly)
                {
                    var selected = _grid.SelectedItem as Row;
                    if (selected is null && _rows.Count > 0)
                    {
                        AppendLog("请先在列表中选中要下载降级的版本");
                        return;
                    }
                    options.PkgIndex = selected?.Index ?? 0;
                }
                await _tool.RunAsync(options);
                if (!queryOnly) _status.Text = "降级流程已结束";
                Core.FeedbackService.Complete();
            }
            catch (Exception ex)
            {
                AppendLog($"降级助手异常：{ex.Message}"); _status.Text = "执行失败";
                Core.FeedbackService.Warn($"降级助手异常：{ex.Message}");
            }
            finally
            {
                _busy = false;
                _query.IsEnabled = true;
                _download.IsEnabled = true;
            }
        };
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
}

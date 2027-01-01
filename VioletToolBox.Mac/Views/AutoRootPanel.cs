using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using VioletToolBox.Mac.Core;

namespace VioletToolBox.Mac.Views;

/// <summary>一加全自动 ROOT 面板：移植上游 MainWindow.OnePlusAutoRoot.cs 的主流程。</summary>
public sealed class AutoRootPanel : UserControl
{
    private readonly AutoRootService _service;
    private readonly ComboBox _scheme;
    private readonly CheckBox _fastbootD;
    private readonly TextBox _bootOverride, _managerOverride, _log;
    private readonly TextBlock _status;
    private readonly ProgressBar _progress;
    private readonly Button _start, _stop;
    private CancellationTokenSource? _cts;

    public AutoRootPanel()
    {
        _progress = new ProgressBar { Height = 6, Minimum = 0, Maximum = 100, Value = 0 };
        _status = new TextBlock { Text = "就绪", Foreground = AppTheme.Brush("#87725C") };
        _log = new TextBox
        {
            IsReadOnly = true, AcceptsReturn = true, Height = 240, Classes = { "page-caption" },
            FontFamily = new FontFamily("Menlo, monospace"), TextWrapping = TextWrapping.Wrap,
            Background = AppTheme.Brush("#F5EBD9"), Foreground = AppTheme.Brush("#473828")
        };
        _scheme = new ComboBox
        {
            Width = 190, SelectedIndex = 0,
            ItemsSource = new[] { "Alpha (Magisk)", "APatch", "FolkPatch", "KernelSU LKM", "SukiSU LKM", "ReSukiSU LKM" }
        };
        _fastbootD = new CheckBox { Content = "重启到 FastbootD（默认 bootloader）" };
        _bootOverride = new TextBox { Watermark = "可选：本地 boot / init_boot 镜像（留空则云端提取）" };
        _managerOverride = new TextBox { Watermark = "可选：本地 ROOT 管理器 APK（留空则云端下载）" };
        _service = new AutoRootService(AppendLog, (p, s) => Dispatcher.UIThread.Post(() =>
        {
            _progress.Value = Math.Clamp(p, 0, 100);
            _status.Text = $"{p:0}% · {s}";
        }));

        _start = new Button { Content = "开始全自动 ROOT", Padding = new Thickness(14, 6) };
        _stop = new Button { Content = "停止", Padding = new Thickness(14, 6), IsEnabled = false };
        _start.Click += async (_, _) => await RunAsync();
        _stop.Click += (_, _) => { _cts?.Cancel(); };

        var root = new StackPanel { Spacing = 10 };
        root.Children.Add(Card("一加全自动 ROOT · Apple Silicon", "仅限已解锁 Bootloader 的一加设备；刷写有风险，请提前备份。"));
        root.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 10,
            Children = { _scheme, _fastbootD, _start, _stop }
        });
        FileRow(root, "boot / init_boot 镜像（可选）", _bootOverride, "选择本地镜像");
        FileRow(root, "管理器 APK（可选）", _managerOverride, "选择本地 APK");
        root.Children.Add(_progress);
        root.Children.Add(_status);
        root.Children.Add(_log);
        Content = root;
    }

    private async Task RunAsync()
    {
        if (_cts is not null) return;
        _cts = new CancellationTokenSource();
        _start.IsEnabled = false;
        _stop.IsEnabled = true;
        try
        {
            var scheme = _scheme.SelectedIndex switch
            {
                1 => "APatch", 2 => "FolkPatch", 3 => "KernelSU LKM",
                4 => "SukiSU LKM", 5 => "ReSukiSU LKM", _ => "Alpha"
            };
            AppendLog($"开始一加全自动 ROOT（{scheme}）…");
            var result = await _service.RunAsync(new AutoRootService.AutoRootOptions(
                scheme, _fastbootD.IsChecked == true,
                File.Exists(_managerOverride.Text?.Trim() ?? "") ? _managerOverride.Text!.Trim() : null,
                File.Exists(_bootOverride.Text?.Trim() ?? "") ? _bootOverride.Text!.Trim() : null), _cts.Token);
            AppendLog($"完成：{result.Partition} 已刷入，修补镜像 {result.PatchedImage}");
            AppendLog($"管理器：{result.ManagerName}（{result.ManagerApk}）");
            Core.FeedbackService.Success($"全自动 ROOT 完成（{result.Partition} 已刷入）");
        }
        catch (OperationCanceledException) { AppendLog("已停止"); }
        catch (Exception ex)
        {
            AppendLog($"错误：{ex.Message}");
            Core.FeedbackService.Warn($"全自动 ROOT 失败：{ex.Message}");
        }
        finally
        {
            _cts?.Dispose(); _cts = null;
            _start.IsEnabled = true; _stop.IsEnabled = false;
        }
    }

    private void AppendLog(string s) =>
        Dispatcher.UIThread.Post(() => _log.Text += $"[{DateTime.Now:HH:mm:ss}] {s}\n");

    private void FileRow(StackPanel parent, string label, TextBox box, string watermark)
    {
        var pick = new Button { Content = "浏览…", Padding = new Thickness(12, 5) };
        pick.Click += async (_, _) =>
        {
            var top = TopLevel.GetTopLevel(this)!;
            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { AllowMultiple = false });
            if (files.Count > 0) box.Text = files[0].TryGetLocalPath() ?? "";
        };
        box.Watermark = watermark;
        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 6,
            Children = { box, pick }
        };
        box.SetValue(Grid.ColumnProperty, 0);
        pick.SetValue(Grid.ColumnProperty, 1);
        parent.Children.Add(new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new TextBlock { Text = label, Foreground = AppTheme.Brush("#87725C") },
                row
            }
        });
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

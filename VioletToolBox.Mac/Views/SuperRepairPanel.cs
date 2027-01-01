using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using VioletToolBox.Mac.Core;
using WpfApp1.SuperRepair;

namespace VioletToolBox.Mac.Views;

/// <summary>
/// 对齐上游 SuperRepair/RepairSuperWindow.xaml.cs「Super 真死修复」。
/// 云端售后包 → nv_id 校验 → 原厂 LP metadata → 空 Super 生成与回读校验 → Fastboot 刷入。
/// </summary>
public sealed class SuperRepairPanel : UserControl
{
    private readonly SuperRepairService _service;
    private readonly ComboBox _brand, _series, _device;
    private readonly TextBox _output, _log;
    private readonly TextBlock _status;
    private readonly Button _load, _generate, _repair, _pickOutput;
    private readonly CheckBox _flash;
    private readonly ProgressBar _progress;
    private SuperRepairCloudCatalog? _catalog;
    private bool _loading;

    private static readonly (string Display, string Api)[] Brands =
    {
        ("一加", "OnePlus"), ("真我", "Realme")
    };

    public SuperRepairPanel()
    {
        _service = new SuperRepairService(AppendLog);
        _brand = new ComboBox { Width = 120, ItemsSource = Brands.Select(b => b.Display).ToArray(), SelectedIndex = 0 };
        _series = new ComboBox { Width = 220, PlaceholderText = "系列…" };
        _device = new ComboBox { Width = 260, PlaceholderText = "机型…" };
        _load = new Button { Content = "加载云端目录", Padding = new Thickness(12, 5) };
        _output = new TextBox { Watermark = "空 Super 输出路径（默认 ~/Desktop/Daylily_EmptySuper/empty_super.img）", Width = 440 };
        _pickOutput = new Button { Content = "另存为…", Padding = new Thickness(10, 5) };
        _flash = new CheckBox { Content = "生成后立即刷入 Fastboot super", VerticalAlignment = VerticalAlignment.Center };
        _generate = new Button { Content = "仅生成并校验空 Super", Padding = new Thickness(12, 5) };
        _repair = new Button { Content = "一键修复并刷入", Padding = new Thickness(12, 5) };
        _status = new TextBlock { Text = "就绪", Foreground = AppTheme.Brush("#87725C") };
        _progress = new ProgressBar { Minimum = 0, Maximum = 100, IsIndeterminate = false, Height = 6 };
        _log = new TextBox
        {
            IsReadOnly = true, AcceptsReturn = true, Height = 260, Classes = { "page-caption" },
            FontFamily = new FontFamily("Menlo, monospace"), TextWrapping = TextWrapping.Wrap,
            Background = AppTheme.Brush("#F5EBD9"), Foreground = AppTheme.Brush("#473828")
        };

        _brand.SelectionChanged += async (_, _) => await LoadSeriesAsync();
        _series.SelectionChanged += async (_, _) => await LoadDevicesAsync();
        _load.Click += async (_, _) => await LoadSeriesAsync();
        _pickOutput.Click += async (_, _) =>
        {
            var file = await TopLevel.GetTopLevel(this)!.StorageProvider.SaveFilePickerAsync(
                new FilePickerSaveOptions { Title = "空 Super 保存位置", SuggestedFileName = "empty_super.img" });
            if (file?.TryGetLocalPath() is string path) _output.Text = path;
        };
        _generate.Click += async (_, _) => await RunAsync(false);
        _repair.Click += async (_, _) => await RunAsync(true);
        Loaded += async (_, _) => await LoadSeriesAsync();

        var root = new StackPanel { Spacing = 10 };
        root.Children.Add(Card("Super 真死修复（云端售后包 → 空 Super）", "按品牌 / 系列 / 机型匹配云端售后包，强校验 nv_id 与 download_type，生成空 Super 并回读 SHA-256 校验后经 Fastboot 写入。"));
        root.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { _brand, _series, _device, _load, _status }
        });
        root.Children.Add(_progress);
        root.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { _output, _pickOutput }
        });
        root.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { _flash, _generate, _repair }
        });
        root.Children.Add(_log);
        Content = root;
    }

    private string ApiBrand => Brands[_brand.SelectedIndex >= 0 ? _brand.SelectedIndex : 0].Api;

    private async Task LoadSeriesAsync()
    {
        if (_loading) return;
        _catalog = _service.BuildCatalog();
        _loading = true;
        _progress.IsIndeterminate = true;
        _series.ItemsSource = Array.Empty<string>();
        _device.ItemsSource = Array.Empty<string>();
        _status.Text = "正在加载云端系列…";
        try
        {
            var series = await _catalog.LoadSeriesAsync(ApiBrand, default);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _series.ItemsSource = series;
                _series.SelectedIndex = series.Count > 0 ? 0 : -1;
                _status.Text = $"已加载 {series.Count} 个系列";
            });
        }
        catch (Exception ex)
        {
            AppendLog($"加载系列失败：{ex.Message}");
            _status.Text = "云端目录不可用";
        }
        finally { _loading = false; _progress.IsIndeterminate = false; }
    }

    private async Task LoadDevicesAsync()
    {
        if (_loading || _catalog is null || _series.SelectedItem is not string series) return;
        _loading = true;
        _progress.IsIndeterminate = true;
        _device.ItemsSource = Array.Empty<string>();
        _status.Text = "正在加载机型…";
        try
        {
            var devices = await _catalog.LoadDevicesAsync(ApiBrand, series, default);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _device.ItemsSource = devices;
                _device.SelectedIndex = devices.Count > 0 ? 0 : -1;
                _status.Text = $"已加载 {devices.Count} 个机型";
            });
        }
        catch (Exception ex)
        {
            AppendLog($"加载机型失败：{ex.Message}");
            _status.Text = "机型加载失败";
        }
        finally { _loading = false; _progress.IsIndeterminate = false; }
    }

    private async Task RunAsync(bool flash)
    {
        if (_series.SelectedItem is not string series || _device.SelectedItem is not string device)
        {
            AppendLog("请先选择品牌、系列与机型");
            return;
        }
        var output = string.IsNullOrWhiteSpace(_output.Text)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                "Daylily_EmptySuper", $"empty_super_{device}.img")
            : _output.Text.Trim();
        if (flash && !await ConfirmAsync("确认刷入空 Super",
            $"即将把空 Super 刷入设备 {device} 的 super 分区，操作不可逆。\n请确认已选择正确机型，且刷入后将继续执行强力线刷。", "确认刷入"))
            return;

        _generate.IsEnabled = _repair.IsEnabled = false;
        _progress.IsIndeterminate = true;
        try
        {
            var v = await _service.RepairAsync(ApiBrand, series, device, output, flash);
            _status.Text = flash ? "修复完成 · 请继续强力线刷" : "空 Super 生成并校验完成";
            AppendLog($"完成：{output}（{v.ImageSize:N0} B，SHA-256 {v.Sha256}）");
            Core.FeedbackService.Success(flash ? "空 Super 修复并刷入完成" : "空 Super 生成并校验完成");
        }
        catch (OperationCanceledException) { AppendLog("已取消"); _status.Text = "已取消"; }
        catch (Exception ex)
        {
            AppendLog($"修复失败：{ex.Message}");
            _status.Text = "修复失败";
            Core.FeedbackService.Warn($"Super 修复失败：{ex.Message}");
        }
        finally
        {
            _generate.IsEnabled = _repair.IsEnabled = true;
            _progress.IsIndeterminate = false;
        }
    }

    private async Task<bool> ConfirmAsync(string title, string message, string confirmText)
    {
        var tcs = new TaskCompletionSource<bool>();
        var cancel = new Button { Content = "取消", Width = 90 };
        var ok = new Button { Content = confirmText, Width = 110 };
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

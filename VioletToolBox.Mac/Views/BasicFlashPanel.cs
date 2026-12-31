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

/// <summary>基本刷入面板：boot/init_boot 刷入、解锁回锁、格式化、ADB 快捷指令与 OCDT 分析。</summary>
public sealed class BasicFlashPanel : UserControl
{
    private readonly BasicFlashService _service;
    private readonly TextBox _serial, _image, _log, _ocdtResult;
    private readonly ComboBox _partition;
    private readonly CheckBox _disableVerity;
    private CancellationTokenSource? _cts;

    public BasicFlashPanel()
    {
        _service = new BasicFlashService(AppendLog);
        _serial = new TextBox { Watermark = "设备序列号（可留空）", Width = 220 };
        _image = new TextBox { Watermark = "选择 boot / init_boot / vbmeta 等镜像" };
        _partition = new ComboBox
        {
            SelectedIndex = 0, Width = 130,
            ItemsSource = new[] { "boot", "init_boot", "vendor_boot", "vbmeta", "recovery", "dtbo" }
        };
        _disableVerity = new CheckBox { Content = "刷 vbmeta 时禁用校验" };
        _ocdtResult = new TextBox
        {
            IsReadOnly = true, AcceptsReturn = true, Height = 150, Classes = { "page-caption" },
            FontFamily = new FontFamily("Menlo, monospace"), TextWrapping = TextWrapping.Wrap,
            Background = AppTheme.Brush("#F5EBD9"), Foreground = AppTheme.Brush("#473828")
        };
        _log = new TextBox
        {
            IsReadOnly = true, AcceptsReturn = true, Height = 190, Classes = { "page-caption" },
            FontFamily = new FontFamily("Menlo, monospace"), TextWrapping = TextWrapping.Wrap,
            Background = AppTheme.Brush("#F5EBD9"), Foreground = AppTheme.Brush("#473828")
        };

        var root = new StackPanel { Spacing = 10 };
        root.Children.Add(Card("基本刷入 · Fastboot", "解锁 / 回锁与格式化会清除设备数据，请谨慎操作。"));

        root.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { _serial, PickBtn("浏览…", async () => _image.Text = await PickFile("选择镜像") ?? _image.Text) }
        });
        root.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { _image, PickBtn("选择镜像", async () => _image.Text = await PickFile("选择镜像") ?? _image.Text) }
        });
        root.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 10,
            Children =
            {
                _partition, _disableVerity,
                ActionBtn("刷入镜像", () => _service.FlashImageAsync(_partition.SelectedItem?.ToString() ?? "boot",
                    _image.Text?.Trim() ?? "", _serial.Text?.Trim() ?? "", _disableVerity.IsChecked == true, Token())),
                ActionBtn("解锁 BL", () => _service.UnlockBootloaderAsync(_serial.Text?.Trim() ?? "", Token())),
                ActionBtn("回锁 BL", () => _service.LockBootloaderAsync(_serial.Text?.Trim() ?? "", Token()))
            }
        });
        root.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 10,
            Children =
            {
                ActionBtn("擦除 FRP", () => _service.EraseFrpAsync(_serial.Text?.Trim() ?? "", Token())),
                ActionBtn("格式化设备", async () =>
                {
                    if (!await Confirm("格式化将擦除 userdata 与 metadata 并重启，确认继续？"))
                        return "";
                    return await _service.FormatDeviceAsync(_serial.Text?.Trim() ?? "", Token());
                }),
                ActionBtn("重启到 BL", () => _service.RebootAsync("bootloader", _serial.Text?.Trim() ?? "", Token())),
                ActionBtn("重启系统", () => _service.RebootAsync("system", _serial.Text?.Trim() ?? "", Token()))
            }
        });

        root.Children.Add(Card("ADB 快捷指令", ""));
        root.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 10,
            Children =
            {
                ActionBtn("读一加 DDR 版本", () => _service.ReadOnePlusDdrAsync(_serial.Text?.Trim() ?? "", Token())),
                ActionBtn("强开基带调试端口", () => _service.EnableDiagPortAsync(_serial.Text?.Trim() ?? "", Token())),
                ActionBtn("切换 MTP 传输", () => _service.SwitchToMtpAsync(_serial.Text?.Trim() ?? "", Token())),
                ActionBtn("fastboot getvar all", () => _service.FastbootGetVarAllAsync(_serial.Text?.Trim() ?? "", Token()))
            }
        });

        root.Children.Add(Card("OPLUS OCDT 分析", ""));
        root.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 10,
            Children =
            {
                ActionBtn("选择并分析 OCDT", () => AnalyzeOcdtAsync()),
                ActionBtn("OCDT 加解密自测", () => Task.FromResult(BasicFlashService.SelfTest()))
            }
        });
        root.Children.Add(_ocdtResult);
        root.Children.Add(_log);
        Content = root;
    }

    private CancellationToken Token() => _cts?.Token ?? CancellationToken.None;

    private void AppendLog(string s) =>
        Dispatcher.UIThread.Post(() => _log.Text += $"[{DateTime.Now:HH:mm:ss}] {s}\n");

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

    private Button PickBtn(string label, Func<Task> action)
    {
        var b = new Button { Content = label, Padding = new Thickness(12, 5) };
        b.Click += async (_, _) =>
        {
            try { await action(); Core.FeedbackService.Complete(); }
            catch (Exception ex) { AppendLog($"错误：{ex.Message}"); Core.FeedbackService.Warn($"操作异常：{ex.Message}"); }
        };
        return b;
    }

    private Button ActionBtn(string label, Func<Task<string>> action)
    {
        var b = new Button { Content = label, Padding = new Thickness(12, 5) };
        b.Click += async (_, _) =>
        {
            _cts = new CancellationTokenSource();
            b.IsEnabled = false;
            try
            {
                var res = await action();
                if (!string.IsNullOrWhiteSpace(res)) AppendLog(res);
                Core.FeedbackService.Finish(res);
            }
            catch (OperationCanceledException) { AppendLog("已停止"); }
            catch (Exception ex) { AppendLog($"错误：{ex.Message}"); Core.FeedbackService.Warn($"操作异常：{ex.Message}"); }
            finally { _cts?.Dispose(); _cts = null; b.IsEnabled = true; }
        };
        return b;
    }

    private async Task<string?> PickFile(string title)
    {
        var top = TopLevel.GetTopLevel(this)!;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = title, AllowMultiple = false });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    private async Task<bool> Confirm(string message)
    {
        var tcs = new TaskCompletionSource<bool>();
        var dlg = new Window
        {
            Title = "确认操作", Width = 420, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = AppTheme.Brush("#EFE2CE"),
            Content = new StackPanel
            {
                Spacing = 14, Margin = new Thickness(18),
                Children =
                {
                    new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Classes = { "page-dialog" }, Foreground = AppTheme.Brush("#B8641F") },
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right,
                        Children =
                        {
                            new Button { Content = "取消", Width = 86 },
                            new Button { Content = "确认", Width = 86 }
                        }
                    }
                }
            }
        };
        var buttons = ((StackPanel)((StackPanel)dlg.Content!).Children[1]).Children;
        ((Button)buttons[0]).Click += (_, _) => { tcs.TrySetResult(false); dlg.Close(); };
        ((Button)buttons[1]).Click += (_, _) => { tcs.TrySetResult(true); dlg.Close(); };
        dlg.Closed += (_, _) => tcs.TrySetResult(false);
        await dlg.ShowDialog((Window)TopLevel.GetTopLevel(this)!);
        return await tcs.Task;
    }

    private async Task<string> AnalyzeOcdtAsync()
    {
        var file = await PickFile("选择 OCDT 镜像");
        if (string.IsNullOrEmpty(file)) return "";
        try
        {
            var r = BasicFlashService.AnalyzeOcdt(file);
            var text = $"文件类型     : {r.FileType}\n" +
                       $"TDCO 版本    : {r.Version}  偏移 0x{r.DataOffset:X}  长度 {r.DataLength}\n" +
                       $"项目号       : {r.ProjectIds}（{(r.ProjectIdsMatch ? "一致" : "不一致")}）\n" +
                       $"配置变体     : {r.Variant}\n" +
                       $"匹配设备     : {r.MatchedDevice}\n" +
                       (r.OsigInfo != "无" ? $"OSIG 信息    : {r.OsigInfo}\nOSIG MD5     : {r.OsigMd5}\n" +
                        $"TDCO 副本    : {(r.HasTdcoCopy ? "存在" : "全零")}\nRSA 签名     : {(r.HasRsaSignature ? "存在（256字节）" : "不存在")}\n" +
                        $"备份 OSIG    : {(r.HasBackupOsig ? "存在" : "不存在")}" : "");
            await Dispatcher.UIThread.InvokeAsync(() => _ocdtResult.Text = text);
            AppendLog($"OCDT 分析完成：{Path.GetFileName(file)}");
            return "";
        }
        catch (Exception ex) { return $"OCDT 分析失败：{ex.Message}"; }
    }
}

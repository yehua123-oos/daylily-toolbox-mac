using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using VioletToolBox.Mac.Core;
using VioletToolBox.Mac.Tools;

namespace VioletToolBox.Mac.Views;

/// <summary>脱机修补面板：vbmeta 签名方案分析、AVB 重签、Magisk boot/init_boot 脱机修补、GKI 镜像制作。</summary>
public sealed class OfflinePatchPanel : UserControl
{
    private readonly OfflinePatchService _service;
    private readonly GkiBuildService _gki;
    private readonly TextBox _vbmeta, _boot, _magiskApk, _output, _avbRoot, _log;
    private readonly ComboBox _avbMode;
    private readonly CheckBox _keepVerity, _keepForceEncrypt, _patchVbmetaFlag;
    private readonly TextBox _gkiBoot, _gkiAk3, _gkiKernel, _gkiMagiskBoot;
    private readonly CheckBox _gkiPatchDtb, _gkiPatchInitramfs;
    private readonly TextBlock _gkiToolStatus;
    private CancellationTokenSource? _cts;

    public OfflinePatchPanel()
    {
        _service = new OfflinePatchService(AppendLog);
        _gki = new GkiBuildService(AppendLog);
        _vbmeta = new TextBox { Watermark = "vbmeta.img" };
        _boot = new TextBox { Watermark = "boot.img 或 init_boot.img" };
        _magiskApk = new TextBox { Watermark = "Magisk APK（.apk）" };
        _output = new TextBox { Watermark = "修补输出路径（留空则生成 *_patched.img）" };
        _avbRoot = new TextBox { Watermark = "AVB 密钥根目录（含 tools/pem/testkey_rsa*.pem）" };
        _avbMode = new ComboBox { SelectedIndex = 0, Width = 170, ItemsSource = new[] { "非链式签名", "链式签名", "新版本 AOSP 签名" } };
        _keepVerity = new CheckBox { Content = "KEEPVERITY" };
        _keepForceEncrypt = new CheckBox { Content = "KEEPFORCEENCRYPT" };
        _patchVbmetaFlag = new CheckBox { Content = "PATCHVBMETAFLAG" };

        _gkiBoot = new TextBox { Watermark = "选择 boot.img（文件名不限）" };
        _gkiAk3 = new TextBox { Watermark = "选择 AnyKernel3 压缩包（.zip）" };
        _gkiKernel = new TextBox { Watermark = "内核文件名（留空默认 Image，可回退 Image.gz/lz4/xz/zImage）" };
        _gkiMagiskBoot = new TextBox { Watermark = "magiskboot 路径（留空自动从 PATH 解析）" };
        _gkiPatchDtb = new CheckBox { Content = "修补 dtb / kernel_dtb（移除 verity/avb）", IsChecked = true };
        _gkiPatchInitramfs = new CheckBox { Content = "hexpatch skip_initramfs → want_initramfs" };
        _gkiToolStatus = new TextBlock { Classes = { "page-caption" }, Foreground = AppTheme.Brush("#87725C"), TextWrapping = TextWrapping.Wrap };
        UpdateGkiToolStatus();

        _log = new TextBox
        {
            IsReadOnly = true, AcceptsReturn = true, Height = 200, Classes = { "page-caption" },
            FontFamily = new FontFamily("Menlo, monospace"), TextWrapping = TextWrapping.Wrap,
            Background = AppTheme.Brush("#F5EBD9"), Foreground = AppTheme.Brush("#473828")
        };

        var avbTab = new StackPanel { Spacing = 10 };
        avbTab.Children.Add(Card("vbmeta 自动分析 / AVB 签名", ""));
        FileRow(avbTab, "vbmeta.img（分析/重签）", _vbmeta, "选择 vbmeta.img");
        var bootAosp = new TextBox();
        var recoveryAosp = new TextBox();
        var vbmetaSystem = new TextBox();
        FileRow(avbTab, "boot.img（AOSP 链式）", bootAosp, "选择 boot.img");
        FileRow(avbTab, "recovery.img（AOSP 链式）", recoveryAosp, "选择 recovery.img");
        FileRow(avbTab, "vbmeta_system.img（AOSP 链式）", vbmetaSystem, "选择 vbmeta_system.img");
        FileRow(avbTab, "AVB PEM 密钥根目录", _avbRoot, "选择含 tools/pem 的目录", folder: true);
        avbTab.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 10,
            Children =
            {
                _avbMode,
                ActionBtn("分析 vbmeta", () =>
                {
                    var r = _service.AnalyzeVbmeta(_vbmeta.Text?.Trim() ?? "");
                    return Task.FromResult($"结论：{r.Scheme}（旧方案可用：{r.OldSchemeAvailable}）");
                }),
                ActionBtn("验证 AVB", () =>
                {
                    var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    if (File.Exists(_vbmeta.Text ?? "")) dict["vbmeta"] = _vbmeta.Text!;
                    if (File.Exists(bootAosp.Text ?? "")) dict["boot"] = bootAosp.Text!;
                    if (File.Exists(recoveryAosp.Text ?? "")) dict["recovery"] = recoveryAosp.Text!;
                    if (File.Exists(vbmetaSystem.Text ?? "")) dict["vbmeta_system"] = vbmetaSystem.Text!;
                    _service.VerifyAvb(_vbmeta.Text?.Trim(), dict);
                    return Task.FromResult("验证完成");
                }),
                ActionBtn("执行 AVB 重签", () =>
                {
                    var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    if (File.Exists(bootAosp.Text ?? "")) dict["boot"] = bootAosp.Text!;
                    if (File.Exists(recoveryAosp.Text ?? "")) dict["recovery"] = recoveryAosp.Text!;
                    if (File.Exists(vbmetaSystem.Text ?? "")) dict["vbmeta_system"] = vbmetaSystem.Text!;
                    if (File.Exists(_boot.Text ?? "")) dict["boot"] = _boot.Text!;
                    _service.RebuildAvb(new OfflinePatchService.AvbSignOptions(
                        dict, _vbmeta.Text?.Trim(), _avbRoot.Text?.Trim() ?? "",
                        _avbMode.SelectedIndex == 1, true, 1, _avbMode.SelectedIndex == 2));
                    return Task.FromResult("AVB 重签完成");
                })
            }
        });

        var magiskTab = new StackPanel { Spacing = 10 };
        magiskTab.Children.Add(Card("Magisk 脱机修补 boot / init_boot", ""));
        FileRow(magiskTab, "boot / init_boot 镜像", _boot, "选择 boot.img");
        FileRow(magiskTab, "Magisk APK", _magiskApk, "选择 Magisk APK");
        FileRow(magiskTab, "输出镜像", _output, "修补输出路径");
        magiskTab.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 10,
            Children =
            {
                _keepVerity, _keepForceEncrypt, _patchVbmetaFlag,
                ActionBtn("开始 Magisk 修补", async () => await _service.PatchBootWithMagiskAsync(
                    _boot.Text?.Trim() ?? "", _magiskApk.Text?.Trim() ?? "",
                    string.IsNullOrWhiteSpace(_output.Text)
                        ? Path.Combine(Path.GetDirectoryName(_boot.Text?.Trim() ?? "") ?? "",
                            Path.GetFileNameWithoutExtension(_boot.Text?.Trim() ?? "") + "_patched.img")
                        : _output.Text!.Trim(),
                    _keepVerity.IsChecked == true, _keepForceEncrypt.IsChecked == true,
                    _patchVbmetaFlag.IsChecked == true, ct: Token()))
            }
        });

        var gkiTab = new StackPanel { Spacing = 10 };
        gkiTab.Children.Add(Card("GKI 镜像制作（AnyKernel3）", "产物输出到 ~/Desktop/SmartTool_GKI/boot-new.img。"));
        gkiTab.Children.Add(_gkiToolStatus);
        FileRow(gkiTab, "boot 镜像", _gkiBoot, "选择 boot.img（文件名不限）");
        FileRow(gkiTab, "AnyKernel3 压缩包", _gkiAk3, "选择 AnyKernel3.zip");
        FileRow(gkiTab, "内核文件名（可选）", _gkiKernel, "留空默认 Image，缺失时依次回退 Image.gz / Image.lz4 / Image.xz / zImage");
        FileRow(gkiTab, "magiskboot 路径（可选）", _gkiMagiskBoot, "留空自动从 PATH 解析 macOS arm64 版 magiskboot");
        gkiTab.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 14,
            Children = { _gkiPatchDtb, _gkiPatchInitramfs }
        });
        gkiTab.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right,
            Children =
            {
                ActionBtn("开始制作 GKI 镜像", async () =>
                {
                    var r = await _gki.BuildAsync(new GkiBuildService.GkiOptions(
                        _gkiBoot.Text?.Trim() ?? "", _gkiAk3.Text?.Trim() ?? "",
                        _gkiMagiskBoot.Text?.Trim(), null, _gkiKernel.Text?.Trim(),
                        _gkiPatchDtb.IsChecked == true, _gkiPatchInitramfs.IsChecked == true),
                        Token());
                    return $"GKI 镜像已生成：{r.OutputImage}";
                })
            }
        });

        var tabs = new TabControl
        {
            ItemsSource = new[]
            {
                new TabItem { Header = "AVB / vbmeta", Content = avbTab },
                new TabItem { Header = "Magisk 脱机修补", Content = magiskTab },
                new TabItem { Header = "GKI 镜像制作", Content = gkiTab }
            }
        };
        if (int.TryParse(Environment.GetEnvironmentVariable("VIOLET_PATCH_SUBTAB"), out var sub) && sub is >= 0 and <= 2)
            tabs.SelectedIndex = sub;

        var root = new StackPanel { Spacing = 10 };
        root.Children.Add(tabs);
        root.Children.Add(_log);
        Content = root;
    }

    private void UpdateGkiToolStatus()
    {
        var mb = GkiBuildService.ResolveMagiskBoot(_gkiMagiskBoot.Text?.Trim());
        var sz = GkiBuildService.ResolveSevenZip();
        _gkiToolStatus.Text = $"工具链：magiskboot {(mb is null ? "✗ 未检测到（需 macOS arm64 原生二进制）" : "✓ " + mb)}    |    7z {(sz is null ? "✗" : "✓ " + sz)}";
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

    private void FileRow(StackPanel parent, string label, TextBox box, string watermark, bool folder = false)
    {
        var pick = new Button { Content = "浏览…", Padding = new Thickness(12, 5) };
        pick.Click += async (_, _) =>
        {
            var top = TopLevel.GetTopLevel(this)!;
            if (folder)
            {
                var dirs = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = false });
                if (dirs.Count > 0) box.Text = dirs[0].TryGetLocalPath() ?? "";
            }
            else
            {
                var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { AllowMultiple = false });
                if (files.Count > 0) box.Text = files[0].TryGetLocalPath() ?? "";
            }
            UpdateGkiToolStatus();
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
        var panel = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new TextBlock { Text = label, Foreground = AppTheme.Brush("#87725C") },
                row
            }
        };
        parent.Children.Add(panel);
    }

    private Button ActionBtn(string label, Func<Task<string>> action)
    {
        var b = new Button { Content = label, Padding = new Thickness(12, 5) };
        b.Click += async (_, _) =>
        {
            _cts = new CancellationTokenSource();
            b.IsEnabled = false;
            try { var r = await action(); if (!string.IsNullOrWhiteSpace(r)) AppendLog(r); Core.FeedbackService.Finish(r); }
            catch (OperationCanceledException) { AppendLog("已停止"); }
            catch (Exception ex) { AppendLog($"错误：{ex.Message}"); Core.FeedbackService.Warn($"操作异常：{ex.Message}"); }
            finally { _cts?.Dispose(); _cts = null; b.IsEnabled = true; }
        };
        return b;
    }
}

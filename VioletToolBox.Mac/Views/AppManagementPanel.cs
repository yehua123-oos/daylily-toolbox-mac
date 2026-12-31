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
/// 应用管理面板：移植自上游「应用管理」页，支持读取列表、冻结/解冻、
/// 卸载、清除数据、提取 APK、批量安装 APK 与系统更新冻结/恢复。
/// </summary>
public sealed class AppManagementPanel : UserControl
{
    private readonly ObservableCollection<AppManagementService.AppPackageItem> _all = new();
    private readonly ObservableCollection<AppManagementService.AppPackageItem> _rows = new();
    private readonly AppManagementService _service;
    private readonly TextBox _serial, _aapt, _search, _log;
    private readonly ComboBox _filter;
    private readonly DataGrid _grid;
    private readonly TextBlock _status;
    private readonly Button _read, _disabled, _selectAll, _deselectAll, _copy, _freeze, _unfreeze,
        _uninstall, _clearData, _extract, _install, _freezeUpdater, _restoreUpdater, _stop;
    private CancellationTokenSource? _cts;

    public AppManagementPanel()
    {
        _service = new AppManagementService(AppendLog);
        _status = new TextBlock { Text = "就绪", Foreground = AppTheme.Brush("#9A8874") };
        _log = new TextBox
        {
            IsReadOnly = true, AcceptsReturn = true, Height = 200, Classes = { "page-caption" },
            FontFamily = new FontFamily("Menlo, monospace"), TextWrapping = TextWrapping.Wrap,
            Background = AppTheme.Brush("#F5EBD9"), Foreground = AppTheme.Brush("#473828")
        };
        _serial = new TextBox { Watermark = "设备序列号（留空=自动）", Width = 180 };
        _aapt = new TextBox { Watermark = "aapt-arm-pie 本机路径（可选）", Width = 260 };
        _aapt.Text = _service.FindAaptBinary();
        _search = new TextBox { Watermark = "按包名筛选…", Width = 180 };
        _search.TextChanged += (_, _) => ApplyFilter();
        _filter = new ComboBox
        {
            Width = 130, SelectedIndex = 0,
            ItemsSource = new[] { "全部应用", "第三方", "系统应用", "已冻结" }
        };
        _filter.SelectionChanged += (_, _) => { if (_all.Count > 0) ApplyFilter(); };

        _grid = new DataGrid
        {
            ItemsSource = _rows,
            AutoGenerateColumns = false,
            CanUserResizeColumns = true,
            CanUserSortColumns = true,
            Height = 320,
            RowBackground = AppTheme.Brush("#F7EFE1"),
            HeadersVisibility = DataGridHeadersVisibility.All
        };
        _grid.Columns.Add(new DataGridCheckBoxColumn { Header = "选", Binding = new Avalonia.Data.Binding("IsSelected"), Width = new DataGridLength(38) });
        _grid.Columns.Add(new DataGridTextColumn { Header = "应用名称", Binding = new Avalonia.Data.Binding("AppName"), Width = new DataGridLength(1, DataGridLengthUnitType.Star), IsReadOnly = true });
        _grid.Columns.Add(new DataGridTextColumn { Header = "包名", Binding = new Avalonia.Data.Binding("PackageName"), Width = new DataGridLength(260), IsReadOnly = true });
        _grid.Columns.Add(new DataGridTextColumn { Header = "版本", Binding = new Avalonia.Data.Binding("Version"), Width = new DataGridLength(100), IsReadOnly = true });

        _read = Btn("读取应用列表", () => ReadListAsync(false));
        _disabled = Btn("查看冻结应用", () => ReadListAsync(true));
        _selectAll = Btn("全选", () => { foreach (var r in _rows) r.IsSelected = true; return Task.CompletedTask; });
        _deselectAll = Btn("取消全选", () => { foreach (var r in _rows) r.IsSelected = false; return Task.CompletedTask; });
        _copy = Btn("复制包名", () => CopySelectedAsync());
        _freeze = Btn("冻结选中", () => FreezeSelectedAsync());
        _unfreeze = Btn("解冻选中", () => UnfreezeSelectedAsync());
        _uninstall = Btn("卸载选中", () => UninstallSelectedAsync());
        _clearData = Btn("清除数据", () => ClearDataAsync());
        _extract = Btn("提取 APK", () => ExtractApkAsync());
        _install = Btn("安装 APK", () => InstallApksAsync());
        _freezeUpdater = Btn("冻结系统更新", () => _service.FreezeMiuiUpdaterAsync(Serial(), Token()));
        _restoreUpdater = Btn("恢复系统更新", () => _service.RestoreMiuiUpdaterAsync(Serial(), Token()));
        _stop = Btn("停止", () => { _cts?.Cancel(); return Task.CompletedTask; });

        var root = new StackPanel { Spacing = 10 };
        root.Children.Add(Card("应用管理", "卸载系统应用、清除数据及冻结操作不可逆或可能影响系统功能，请谨慎操作。"));

        root.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { new TextBlock { Text = "序列号", VerticalAlignment = VerticalAlignment.Center }, _serial, _aapt }
        });
        root.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { _filter, _search, _read, _disabled, _stop }
        });
        root.Children.Add(_grid);
        root.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { _selectAll, _deselectAll, _copy, _freeze, _unfreeze, _uninstall, _clearData, _extract, _install }
        });
        root.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children =
            {
                new TextBlock { Text = "系统更新快捷项：", VerticalAlignment = VerticalAlignment.Center },
                _freezeUpdater, _restoreUpdater, _status
            }
        });
        root.Children.Add(_log);
        Content = root;
    }

    private string Serial() => _serial.Text?.Trim() ?? "";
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

    private void ApplyFilter()
    {
        var q = _search.Text?.Trim() ?? "";
        foreach (var r in _all) r.IsSelected = false;
        _rows.Clear();
        foreach (var r in _all)
        {
            if (string.IsNullOrEmpty(q) || r.PackageName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                r.AppName.Contains(q, StringComparison.OrdinalIgnoreCase))
                _rows.Add(r);
        }
        SetStatus($"显示 {_rows.Count}/{_all.Count} 个应用");
    }

    private List<string> SelectedPackages() => _rows.Where(r => r.IsSelected && !string.IsNullOrWhiteSpace(r.PackageName)).Select(r => r.PackageName.Trim()).ToList();

    private async Task ReadListAsync(bool disabledOnly)
    {
        var ct = Begin().Token;
        try
        {
            var filter = disabledOnly
                ? AppManagementService.PackageFilter.Disabled
                : _filter.SelectedIndex switch
                {
                    1 => AppManagementService.PackageFilter.ThirdParty,
                    2 => AppManagementService.PackageFilter.System,
                    _ => AppManagementService.PackageFilter.All
                };
            SetStatus("正在读取应用列表…");
            var pkgs = await _service.ListPackagesAsync(filter, Serial(), ct);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _all.Clear();
                foreach (var p in pkgs)
                    _all.Add(new AppManagementService.AppPackageItem { PackageName = p, AppName = p, Version = "" });
                if (_all.Count == 0)
                {
                    var msg = disabledOnly ? "未获取到冻结应用或设备未连接。" : "未获取到包列表或设备未连接。";
                    _all.Add(new AppManagementService.AppPackageItem { PackageName = msg, AppName = msg });
                }
                ApplyFilter();
            });
            AppendLog($"读取到 {pkgs.Count} 个{(disabledOnly ? "已冻结" : "")}应用");
            _service.AaptLocalPath = string.IsNullOrWhiteSpace(_aapt.Text) ? null : _aapt.Text.Trim();
            var items = await Dispatcher.UIThread.InvokeAsync(() => _all.ToList());
            await _service.EnrichWithAaptAsync(items, Serial(), ct);
            SetStatus($"已读取 {items.Count} 个应用");
        }
        finally { End(); }
    }

    private async Task FreezeSelectedAsync()
    {
        var pkgs = SelectedPackages();
        if (pkgs.Count == 0) { AppendLog("未选择任何应用"); return; }
        var ct = Begin().Token;
        try
        {
            var r = await _service.FreezeAsync(pkgs, Serial(), ct);
            foreach (var p in pkgs.Except(r.FailedPackages))
            {
                var item = _all.FirstOrDefault(x => x.PackageName == p);
                if (item != null) item.IsSelected = false;
            }
            SetStatus($"冻结成功 {r.Success}/{r.Total}");
        }
        finally { End(); }
    }

    private async Task UnfreezeSelectedAsync()
    {
        var pkgs = SelectedPackages();
        if (pkgs.Count == 0) { AppendLog("未选择任何应用"); return; }
        var ct = Begin().Token;
        try
        {
            var r = await _service.UnfreezeAsync(pkgs, Serial(), ct);
            foreach (var p in pkgs.Except(r.FailedPackages))
            {
                var item = _all.FirstOrDefault(x => x.PackageName == p);
                if (item != null) item.IsSelected = false;
            }
            SetStatus($"解冻成功 {r.Success}/{r.Total}");
        }
        finally { End(); }
    }

    private async Task UninstallSelectedAsync()
    {
        var pkgs = SelectedPackages();
        if (pkgs.Count == 0) { AppendLog("未选择任何应用"); return; }
        var ok = await ShowConfirmAsync("确认卸载应用",
            $"即将为当前用户卸载 {pkgs.Count} 个应用：\n{string.Join("\n", pkgs.Take(10))}" +
            (pkgs.Count > 10 ? $"\n…等共 {pkgs.Count} 个" : "") +
            "\n\n卸载系统应用可能导致功能缺失或无法恢复，请确认已了解风险。", "确认卸载");
        if (!ok) return;
        var ct = Begin().Token;
        try
        {
            var r = await _service.UninstallAsync(pkgs, false, Serial(), ct);
            foreach (var p in pkgs.Except(r.FailedPackages))
            {
                var item = _all.FirstOrDefault(x => x.PackageName == p);
                if (item != null) item.IsSelected = false;
            }
            SetStatus($"卸载成功 {r.Success}/{r.Total}");
        }
        finally { End(); }
    }

    private async Task ClearDataAsync()
    {
        var pkgs = SelectedPackages();
        if (pkgs.Count == 0) { AppendLog("未选择任何应用"); return; }
        var ok = await ShowConfirmAsync("确认清除应用数据",
            $"即将清除 {pkgs.Count} 个应用的数据（等效 pm clear，不可恢复）：\n{string.Join("\n", pkgs.Take(10))}" +
            (pkgs.Count > 10 ? $"\n…等共 {pkgs.Count} 个" : ""), "确认清除");
        if (!ok) return;
        var ct = Begin().Token;
        try
        {
            var r = await _service.ClearAppDataAsync(pkgs, Serial(), ct);
            SetStatus($"清除成功 {r.Success}/{r.Total}");
        }
        finally { End(); }
    }

    private async Task ExtractApkAsync()
    {
        var pkgs = SelectedPackages();
        if (pkgs.Count == 0) { AppendLog("未选择任何应用"); return; }
        var dir = await PickFolderAsync("选择保存 APK 的文件夹");
        if (string.IsNullOrEmpty(dir)) { AppendLog("用户取消了保存路径选择"); return; }
        var ct = Begin().Token;
        try
        {
            var r = await _service.ExtractApkAsync(pkgs, dir, _all.ToList(), Serial(), ct);
            SetStatus($"APK 提取成功 {r.Success}/{r.Total} → {dir}");
        }
        finally { End(); }
    }

    private async Task InstallApksAsync()
    {
        var files = await PickFilesAsync("选择 APK 安装包");
        if (files.Count == 0) return;
        var ct = Begin().Token;
        try
        {
            var r = await _service.InstallApksAsync(files, Serial(), ct);
            SetStatus($"APK 安装成功 {r.Success}/{r.Total}");
        }
        finally { End(); }
    }

    private async Task CopySelectedAsync()
    {
        var pkgs = SelectedPackages();
        if (pkgs.Count == 0) { AppendLog("未选择任何包名"); return; }
        var text = pkgs.Count == 1 ? pkgs[0] : string.Join("|", pkgs);
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null) { AppendLog("当前环境不支持剪贴板"); return; }
            await clipboard.SetTextAsync(text);
            AppendLog($"成功复制了 {pkgs.Count} 个包名");
        }
        catch (Exception ex) { AppendLog($"复制包名失败: {ex.Message}"); }
    }

    private async Task<string?> PickFolderAsync(string title)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top?.StorageProvider is null) return null;
        var dirs = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
        return dirs.Count > 0 ? dirs[0].TryGetLocalPath() : null;
    }

    private async Task<List<string>> PickFilesAsync(string title)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top?.StorageProvider is null) return new List<string>();
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title, AllowMultiple = true,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("APK 安装包") { Patterns = new[] { "*.apk", "*.apk.*" } },
                FilePickerFileTypes.All
            }
        });
        return files.Select(f => f.TryGetLocalPath() ?? "").Where(p => !string.IsNullOrEmpty(p)).ToList();
    }

    private CancellationTokenSource Begin()
    {
        _cts = new CancellationTokenSource();
        foreach (var b in new[] { _read, _disabled, _freeze, _unfreeze, _uninstall, _clearData, _extract, _install, _freezeUpdater, _restoreUpdater })
            b.IsEnabled = false;
        return _cts;
    }

    private void End()
    {
        foreach (var b in new[] { _read, _disabled, _freeze, _unfreeze, _uninstall, _clearData, _extract, _install, _freezeUpdater, _restoreUpdater })
            b.IsEnabled = true;
        _cts = null;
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
            try { await action(); Core.FeedbackService.Complete(); }
            catch (OperationCanceledException) { AppendLog("操作已取消"); }
            catch (Exception ex) { AppendLog($"错误：{ex.Message}"); Core.FeedbackService.Warn($"操作异常：{ex.Message}"); }
        };
        return b;
    }

    private async Task<bool> ShowConfirmAsync(string title, string message, string confirmText)
    {
        var tcs = new TaskCompletionSource<bool>();
        var cancel = new Button { Content = "取消", Width = 90, HorizontalAlignment = HorizontalAlignment.Right };
        var ok = new Button { Content = confirmText, Width = 110, HorizontalAlignment = HorizontalAlignment.Right };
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
                    new TextBlock { Text = message, Classes = { "page-dialog" }, TextWrapping = TextWrapping.Wrap },
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal, Spacing = 10,
                        HorizontalAlignment = HorizontalAlignment.Right,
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

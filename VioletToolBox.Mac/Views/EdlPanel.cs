using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VioletToolBox.Mac.Core;
using AFlashTool.Modular.Super;

namespace VioletToolBox.Mac.Views;

/// <summary>
/// EDL 9008 面板：通过 Python bkerler/edl（libusb）后端执行上游 EDL 页面主要操作。
/// 分区读写擦、GPT 备份、全量备份/写入、QFIL XML、强开 OEM、熔丝与存储信息读取。
/// </summary>
public sealed class EdlPanel : UserControl
{
    private readonly EdlBackendService _service;
    private readonly EdlCloudLoaderService _cloud;
    private readonly ObservableCollection<EdlBackendService.EdlPartition> _parts = new();
    private List<EdlCloudLoaderService.CloudLoaderEntry> _cloudEntries = new();
    private readonly ComboBox _memory, _cloudList;
    private readonly TextBox _lun, _loader, _sectorStart, _sectorCount, _skip, _log;
    private readonly CheckBox _skipResponse, _skipSafe, _skipData;
    private readonly DataGrid _grid;
    private readonly TextBlock _status;
    private readonly Button _printGpt, _pickLoader, _backupGpt, _dumpAll, _flashAll, _qfil,
        _oemUnlock, _secureBoot, _storageInfo, _readPart, _writePart, _erasePart, _readSectors, _stop,
        _refreshCloud, _downloadCloud, _versionInfo, _versionLocal, _backupFingerprint,
        _slotRead, _slotA, _slotB, _formatLun, _writeGpt, _resetEdl, _resetBootloader, _factoryReset, _analyzeXml,
        _dynAnalyze, _dynFlash, _dynExport, _pickDynDir;
    private readonly TextBox _dynDir;
    private DynamicSuperPlan? _dynPlan;
    private readonly ProgressBar _cloudProgress;
    private CancellationTokenSource? _cts;

    public EdlPanel()
    {
        _service = new EdlBackendService(AppendLog);
        _cloud = new EdlCloudLoaderService(AppendLog);
        _status = new TextBlock { Text = EdlBackendService.ResolveExecutable() is null ? "edl 后端未就绪" : "edl 后端就绪", Foreground = AppTheme.Brush("#9A8874") };
        _log = new TextBox
        {
            IsReadOnly = true, AcceptsReturn = true, Height = 220, Classes = { "page-caption" },
            FontFamily = new FontFamily("Menlo, monospace"), TextWrapping = TextWrapping.Wrap,
            Background = AppTheme.Brush("#F5EBD9"), Foreground = AppTheme.Brush("#473828")
        };
        _memory = new ComboBox { Width = 110, SelectedIndex = 0, ItemsSource = new[] { "eMMC", "UFS" } };
        _lun = new TextBox { Watermark = "LUN（留空=自动）", Width = 140 };
        _loader = new TextBox { Watermark = "Firehose / Programmer 路径（可选，留空=自动匹配）", Width = 340 };
        _skip = new TextBox { Watermark = "全量备份跳过分区（如 userdata,metadata）", Width = 240 };
        _sectorStart = new TextBox { Text = "0", Width = 70 };
        _sectorCount = new TextBox { Text = "16", Width = 70 };
        _skipResponse = new CheckBox { Content = "跳过 ACK", VerticalAlignment = VerticalAlignment.Center };
        _skipSafe = new CheckBox { Content = "跳过安全检查（允许受保护分区）", VerticalAlignment = VerticalAlignment.Center };
        _skipData = new CheckBox { Content = "备份时跳过 userdata/metadata", VerticalAlignment = VerticalAlignment.Center };
        _cloudList = new ComboBox { Width = 320, IsEnabled = false, PlaceholderText = "正在加载云端引导…" };
        _refreshCloud = new Button { Content = "刷新云端引导", Padding = new Thickness(10, 5) };
        _downloadCloud = new Button { Content = "下载并选用", Padding = new Thickness(10, 5), IsEnabled = false };
        _cloudProgress = new ProgressBar { Minimum = 0, Maximum = 100, Value = 0, Height = 6 };

        _grid = new DataGrid
        {
            ItemsSource = _parts, AutoGenerateColumns = false, Height = 260,
            RowBackground = AppTheme.Brush("#F7EFE1"),
            HeadersVisibility = DataGridHeadersVisibility.All
        };
        _grid.Columns.Add(new DataGridTextColumn { Header = "分区名", Binding = new Avalonia.Data.Binding("Name"), Width = new DataGridLength(200), IsReadOnly = true });
        _grid.Columns.Add(new DataGridTextColumn { Header = "偏移", Binding = new Avalonia.Data.Binding("OffsetText"), Width = new DataGridLength(140), IsReadOnly = true });
        _grid.Columns.Add(new DataGridTextColumn { Header = "大小", Binding = new Avalonia.Data.Binding("SizeText"), Width = new DataGridLength(100), IsReadOnly = true });
        _grid.Columns.Add(new DataGridTextColumn { Header = "LUN", Binding = new Avalonia.Data.Binding("Lun"), Width = new DataGridLength(60), IsReadOnly = true });
        _grid.Columns.Add(new DataGridTextColumn { Header = "Active", Binding = new Avalonia.Data.Binding("ActiveText"), Width = new DataGridLength(60), IsReadOnly = true });

        _printGpt = Btn("检测 9008 / 读取 GPT", () => PrintGptAsync());
        _pickLoader = new Button { Content = "选择 Loader…", Padding = new Thickness(10, 5) };
        _backupGpt = Btn("备份 GPT + XML", () => BackupGptAsync());
        _dumpAll = Btn("全量备份分区", () => DumpAllAsync());
        _flashAll = Btn("全量写入分区", () => FlashAllAsync());
        _qfil = Btn("QFIL XML 刷写", () => QfilAsync());
        _oemUnlock = Btn("强开 OEM", () => _service.OemUnlockAsync(Options(), Token()));
        _secureBoot = Btn("读取 secureboot 熔丝", () => _service.SecureBootAsync(Options(), Token()));
        _storageInfo = Btn("存储信息", () => _service.GetStorageInfoAsync(Options(), Token()));
        _readPart = Btn("读取选中分区", () => ReadPartitionAsync());
        _writePart = Btn("写入选中分区", () => WritePartitionAsync());
        _erasePart = Btn("擦除选中分区", () => ErasePartitionAsync());
        _readSectors = Btn("读取扇区", () => ReadSectorsAsync());
        _stop = Btn("停止", () => { _cts?.Cancel(); return Task.CompletedTask; });
        _versionInfo = Btn("读取设备版本信息", () => ReadVersionInfoAsync());
        _versionLocal = Btn("解析本地镜像版本", () => ReadLocalVersionInfoAsync());
        _backupFingerprint = Btn("备份基带指纹", () => BackupFingerprintAsync());
        _slotRead = Btn("读取槽位", () => SlotAsync("get"));
        _slotA = Btn("切换槽位 A", () => SlotAsync("a"));
        _slotB = Btn("切换槽位 B", () => SlotAsync("b"));
        _formatLun = Btn("格式化 LUN", () => FormatLunAsync());
        _writeGpt = Btn("写入 GPT", () => WriteGptAsync());
        _resetEdl = Btn("重启到 EDL", () => ResetAsync("edl"));
        _resetBootloader = Btn("重启到 Bootloader", () => ResetAsync("bootloader"));
        _factoryReset = Btn("工厂重置（清数据）", () => FactoryResetAsync());
        _analyzeXml = Btn("分析 rawprogram/patch XML", () => AnalyzeXmlAsync());
        _dynDir = new TextBox { Watermark = "售后包 / 线刷包目录（含 META/super_def*.json）", Width = 340 };
        _pickDynDir = new Button { Content = "选择目录…", Padding = new Thickness(10, 5) };
        _dynAnalyze = Btn("分析动态 Super", () => AnalyzeDynamicSuperAsync());
        _dynFlash = Btn("EDL 直写动态 Super", () => FlashDynamicSuperAsync());
        _dynExport = Btn("导出合并 super.img", () => ExportDynamicSuperAsync());
        _pickDynDir.Click += async (_, _) =>
        {
            var dir = await PickFolderAsync("选择线刷包目录");
            if (!string.IsNullOrEmpty(dir)) _dynDir.Text = dir;
        };

        _pickLoader.Click += async (_, _) =>
        {
            var files = await PickFilesAsync("选择 Firehose / Sahara Programmer 文件");
            if (files.Count > 0) _loader.Text = files[0];
        };
        _refreshCloud.Click += async (_, _) => await RefreshCloudAsync();
        _downloadCloud.Click += async (_, _) => await DownloadCloudAsync();
        _cloudList.SelectionChanged += (_, _) => ApplyCachedCloudLoader();
        Loaded += async (_, _) => await RefreshCloudAsync();

        var root = new StackPanel { Spacing = 10 };
        root.Children.Add(Card("EDL 9008（Python bkerler/edl + libusb）", "设备需进入 9008（USB PID 0x9008）模式；EDL 直接访问底层存储，误操作可致不可恢复变砖，请务必先备份 GPT 与关键分区。"));
        root.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { _memory, _lun, _loader, _pickLoader, _skipResponse, _skipSafe, _skipData, _stop }
        });
        root.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children =
            {
                new TextBlock { Text = "云端引导", VerticalAlignment = VerticalAlignment.Center },
                _cloudList, _refreshCloud, _downloadCloud
            }
        });
        root.Children.Add(_cloudProgress);
        root.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { _printGpt, _backupGpt, _dumpAll, _flashAll, _qfil, _oemUnlock, _secureBoot, _storageInfo, _status }
        });
        root.Children.Add(Card("上游 EDL 扩展操作", "跳过安全检查仅在明确知晓风险时勾选。"));
        root.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { _versionInfo, _versionLocal, _backupFingerprint, _slotRead, _slotA, _slotB, _analyzeXml }
        });
        root.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { _formatLun, _writeGpt, _resetEdl, _resetBootloader, _factoryReset }
        });
        root.Children.Add(Card("动态 Super 免合并写入（复用上游 DynamicSuperPlanner / LpMake）", "检测 META/super_def*.json，可经 EDL ws 逐段直写 super，或导出合并 super.img。"));
        root.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { _dynDir, _pickDynDir, _dynAnalyze, _dynFlash, _dynExport }
        });
        root.Children.Add(_grid);
        root.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { _readPart, _writePart, _erasePart, _readSectors, _sectorStart, _sectorCount, _skip }
        });
        root.Children.Add(_log);
        Content = root;
    }

    private EdlBackendService.EdlOptions Options()
    {
        int? lun = int.TryParse(_lun.Text?.Trim(), out var l) ? l : null;
        return new EdlBackendService.EdlOptions(
            _memory.SelectedIndex == 1 ? "ufs" : "emmc",
            lun,
            string.IsNullOrWhiteSpace(_loader.Text) ? null : _loader.Text.Trim(),
            _skipResponse.IsChecked == true);
    }

    private CancellationToken Token() => _cts?.Token ?? CancellationToken.None;

    private EdlCloudLoaderService.CloudLoaderEntry? SelectedCloudEntry()
        => _cloudList.SelectedIndex >= 0 && _cloudList.SelectedIndex < _cloudEntries.Count
            ? _cloudEntries[_cloudList.SelectedIndex] : null;

    private async Task RefreshCloudAsync()
    {
        _refreshCloud.IsEnabled = false;
        try
        {
            _cloudEntries = await _cloud.FetchManifestAsync();
            var names = _cloudEntries.Select(e => e.DisplayName).ToList();
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _cloudList.ItemsSource = names;
                _cloudList.PlaceholderText = "选择云端引导…";
                _cloudList.IsEnabled = true;
                _cloudList.SelectedIndex = -1;
                _downloadCloud.IsEnabled = false;
            });
            SetStatus($"云端引导 {names.Count} 项");
        }
        catch (Exception ex)
        {
            AppendLog($"云端引导加载失败：{ex.Message}");
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _cloudList.IsEnabled = false;
                _cloudList.PlaceholderText = "云端引导不可用";
                _downloadCloud.IsEnabled = false;
            });
        }
        finally { await Dispatcher.UIThread.InvokeAsync(() => _refreshCloud.IsEnabled = true); }
    }

    private void ApplyCachedCloudLoader()
    {
        var entry = SelectedCloudEntry();
        if (entry is null) { _downloadCloud.IsEnabled = false; return; }
        _downloadCloud.IsEnabled = true;
        var cached = EdlCloudLoaderService.FindLoaderFiles(_cloud.EntryCacheDir(entry));
        if (cached.Count > 0)
        {
            _loader.Text = cached[0];
            SetStatus($"已使用缓存引导：{Path.GetFileName(cached[0])}");
        }
        else SetStatus("点击「下载并选用」获取该云端引导");
    }

    private async Task DownloadCloudAsync()
    {
        var entry = SelectedCloudEntry();
        if (entry is null) return;
        _downloadCloud.IsEnabled = false;
        try
        {
            _cloudProgress.Value = 0;
            var files = await _cloud.DownloadAndExtractAsync(entry,
                new Progress<(double Percent, string Status)>(p => Dispatcher.UIThread.Post(() =>
                {
                    _cloudProgress.Value = Math.Clamp(p.Percent, 0, 100);
                    _status.Text = $"{p.Percent:0}%  {p.Status}";
                })));
            _loader.Text = files[0];
            SetStatus($"引导就绪：{Path.GetFileName(files[0])}");
        }
        catch (Exception ex) { AppendLog($"下载云端引导失败：{ex.Message}"); SetStatus("引导下载失败"); }
        finally { _downloadCloud.IsEnabled = true; }
    }

    private void AppendLog(string text) => Dispatcher.UIThread.Post(() =>
    {
        _log.Text += $"[{DateTime.Now:HH:mm:ss}] {text}\n";
        if (_log.IsFocused) _log.CaretIndex = int.MaxValue;
    });

    private void SetStatus(string text) => Dispatcher.UIThread.Post(() => _status.Text = text);

    private CancellationToken Begin()
    {
        _cts = new CancellationTokenSource();
        foreach (var b in AllButtons()) b.IsEnabled = false;
        return _cts.Token;
    }
    private void End()
    {
        foreach (var b in AllButtons()) b.IsEnabled = true;
        _cts = null;
    }
    private Button[] AllButtons() => new[]
    {
        _printGpt, _backupGpt, _dumpAll, _flashAll, _qfil, _oemUnlock, _secureBoot, _storageInfo,
        _readPart, _writePart, _erasePart, _readSectors, _versionInfo, _versionLocal, _backupFingerprint,
        _slotRead, _slotA, _slotB, _formatLun, _writeGpt, _resetEdl, _resetBootloader, _factoryReset, _analyzeXml,
        _dynAnalyze, _dynFlash, _dynExport
    };

    private bool SkipSafety => _skipSafe.IsChecked == true;

    private async Task PrintGptAsync()
    {
        var ct = Begin();
        try
        {
            SetStatus("等待 9008 设备并读取 GPT…");
            var parts = await _service.PrintGptAsync(Options(), ct);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _parts.Clear();
                foreach (var p in parts) _parts.Add(p);
            });
            SetStatus($"GPT 解析出 {parts.Count} 个分区");
        }
        finally { End(); }
    }

    private async Task BackupGptAsync()
    {
        var dir = await PickFolderAsync("选择 GPT 备份目录");
        if (string.IsNullOrEmpty(dir)) return;
        var ct = Begin();
        try
        {
            var r = await _service.BackupGptAsync(dir, Options(), ct);
            SetStatus(r.ExitCode == 0 ? $"GPT 与 rawprogram XML 已保存至 {dir}" : "备份 GPT 失败");
        }
        finally { End(); }
    }

    private async Task DumpAllAsync()
    {
        var dir = await PickFolderAsync("选择全量备份目录");
        if (string.IsNullOrEmpty(dir)) return;
        var ct = Begin();
        try
        {
            var r = await _service.DumpAllAsync(dir, _skip.Text ?? "", Options(), ct);
            SetStatus(r.ExitCode == 0 ? $"全量备份完成 → {dir}" : "全量备份失败");
        }
        finally { End(); }
    }

    private async Task FlashAllAsync()
    {
        var dir = await PickFolderAsync("选择包含分区镜像的目录");
        if (string.IsNullOrEmpty(dir)) return;
        var ok = await ShowConfirmAsync("确认全量写入",
            $"即将用 {dir} 中的镜像通过 EDL 写入设备全部分区，操作不可逆且可能变砖。确认已备份并选对镜像？", "确认写入");
        if (!ok) return;
        var ct = Begin();
        try
        {
            var r = await _service.FlashAllAsync(dir, Options(), ct);
            SetStatus(r.ExitCode == 0 ? "全量写入完成" : "全量写入失败");
        }
        finally { End(); }
    }

    private async Task QfilAsync()
    {
        var files = await PickFilesAsync("选择 rawprogram XML 与 patch XML（可多选，第一项作为 rawprogram）");
        if (files.Count < 1) return;
        var raw = files[0];
        var patch = files.Count > 1 ? files[1] : Path.Combine(Path.GetDirectoryName(raw) ?? "", "patch0.xml");
        var dir = await PickFolderAsync("选择镜像目录");
        if (string.IsNullOrEmpty(dir)) return;
        var ok = await ShowConfirmAsync("确认 QFIL 刷写",
            $"即将执行 QFIL XML 刷写：\nrawprogram: {raw}\npatch: {patch}\n镜像目录: {dir}\n\n此操作会直接写入底层分区，请确认无误。", "确认刷写");
        if (!ok) return;
        var ct = Begin();
        try
        {
            var r = await _service.QfilFlashAsync(raw, patch, dir, Options(), ct);
            SetStatus(r.ExitCode == 0 ? "QFIL 刷写完成" : "QFIL 刷写失败");
        }
        finally { End(); }
    }

    private async Task ReadPartitionAsync()
    {
        var part = _grid.SelectedItem as EdlBackendService.EdlPartition;
        if (part is null) { AppendLog("请先读取 GPT 并选中一个分区"); return; }
        var file = await PickSaveFileAsync($"读取 {part.Name} 到本地", $"{part.Name}.img");
        if (string.IsNullOrEmpty(file)) return;
        var ct = Begin();
        try
        {
            var r = await _service.ReadPartitionAsync(part.Name, file, Options(), ct);
            SetStatus(r.ExitCode == 0 ? $"已读取 {part.Name} → {file}" : $"读取 {part.Name} 失败");
        }
        finally { End(); }
    }

    private async Task WritePartitionAsync()
    {
        var part = _grid.SelectedItem as EdlBackendService.EdlPartition;
        if (part is null) { AppendLog("请先读取 GPT 并选中一个分区"); return; }
        var files = await PickFilesAsync($"选择写入 {part.Name} 的镜像");
        if (files.Count == 0) return;
        var ok = await ShowConfirmAsync("确认写入分区",
            $"即将通过 EDL 将 {Path.GetFileName(files[0])} 写入分区 {part.Name}（LUN {part.Lun}）。\n操作不可逆，请确认镜像与目标匹配。", "确认写入");
        if (!ok) return;
        var ct = Begin();
        try
        {
            var r = await _service.WritePartitionAsync(part.Name, files[0], Options(), ct);
            SetStatus(r.ExitCode == 0 ? $"已写入 {part.Name}" : $"写入 {part.Name} 失败");
        }
        finally { End(); }
    }

    private async Task ErasePartitionAsync()
    {
        var part = _grid.SelectedItem as EdlBackendService.EdlPartition;
        if (part is null) { AppendLog("请先读取 GPT 并选中一个分区"); return; }
        if (!SkipSafety && EdlBackendService.IsProtectedPartition(part.Name))
        {
            AppendLog($"分区 {part.Name} 属于受保护分区，已拒绝擦除（勾选「跳过安全检查」可解除）");
            SetStatus("受保护分区已拦截");
            return;
        }
        var ok = await ShowConfirmAsync("确认擦除分区",
            $"即将通过 EDL 擦除分区 {part.Name}（LUN {part.Lun}），不可恢复。确认继续？", "确认擦除");
        if (!ok) return;
        var ct = Begin();
        try
        {
            var r = await _service.ErasePartitionAsync(part.Name, Options(), ct);
            SetStatus(r.ExitCode == 0 ? $"已擦除 {part.Name}" : $"擦除 {part.Name} 失败");
        }
        finally { End(); }
    }

    private async Task ReadSectorsAsync()
    {
        if (!long.TryParse(_sectorStart.Text?.Trim(), out var start) ||
            !long.TryParse(_sectorCount.Text?.Trim(), out var count) || count <= 0)
        { AppendLog("请输入有效的起始扇区与扇区数量"); return; }
        var file = await PickSaveFileAsync("读取扇区到本地", $"sectors_{start}_{count}.bin");
        if (string.IsNullOrEmpty(file)) return;
        var ct = Begin();
        try
        {
            var r = await _service.ReadSectorsAsync(start, count, file, Options(), ct);
            SetStatus(r.ExitCode == 0 ? $"已读取扇区 {start}+{count} → {file}" : "读取扇区失败");
        }
        finally { End(); }
    }

    private async Task ReadVersionInfoAsync()
    {
        var ct = Begin();
        try
        {
            var parts = _parts.Count > 0 ? _parts.ToList() : await _service.PrintGptAsync(Options(), ct);
            if (parts.Count == 0) { AppendLog("未读取到分区表，无法读取版本信息"); return; }
            var svc = new EdlVersionInfoService(AppendLog);
            var (result, requests) = await svc.ReadFromDeviceAsync(_service, Options(), parts, ct);
            PrintVersionSummary(result);
            SetStatus($"设备版本信息读取完成（按需扇区请求 {requests} 次）");
        }
        finally { End(); }
    }

    private async Task ReadLocalVersionInfoAsync()
    {
        var files = await PickFilesAsync("选择 super.img 或若干物理分区镜像（可多选）");
        if (files.Count == 0) return;
        try
        {
            var result = files.Count == 1
                ? EdlVersionInfoService.ReadFromLocalImage(files[0], AppendLog)
                : EdlVersionInfoService.ReadFromLocalImages(files, AppendLog);
            PrintVersionSummary(result);
            SetStatus($"本地镜像版本解析完成：{result.Properties.Count} 项属性");
        }
        catch (Exception ex) { AppendLog($"解析本地镜像失败：{ex.Message}"); SetStatus("解析失败"); }
    }

    private void PrintVersionSummary(Yu.Modular.Qualcomm.Firehose.Parsers.BuildPropResult result)
    {
        AppendLog("──── 设备版本信息 ────");
        var rows = EdlVersionInfoService.FormatSummary(result);
        if (rows.Count == 0) { AppendLog("未能从镜像中提取 build.prop"); return; }
        foreach (var (label, value) in rows) AppendLog($"  {label,-10} {value}");
        AppendLog("──── 读取完成 ────");
    }

    private async Task BackupFingerprintAsync()
    {
        var dir = await PickFolderAsync("选择基带指纹备份保存目录");
        if (string.IsNullOrEmpty(dir)) return;
        var backupDir = Path.Combine(dir, "Daylily_Backup_Modem_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
        var ct = Begin();
        try
        {
            var parts = _parts.Count > 0 ? _parts.ToList() : await _service.PrintGptAsync(Options(), ct);
            Directory.CreateDirectory(backupDir);
            var selected = EdlBackendService.SelectBasebandFingerprintPartitions(parts);
            int ok = 0;
            foreach (var part in selected)
            {
                var file = Path.Combine(backupDir, $"{part.Name}.img");
                var r = await _service.ReadPartitionAsync(part.Name, file, Options(), ct);
                if (r.ExitCode == 0) ok++; else AppendLog($"读取 {part.Name} 失败：{r.Output}");
            }
            var footer = Path.Combine(backupDir, "crypto_footer.bin");
            var fr = await _service.BackupCryptoFooterAsync(footer, Options(), ct);
            if (fr.ExitCode == 0) ok++;
            SetStatus($"基带指纹备份完成：{ok}/{selected.Count + 1} 项 → {backupDir}");
        }
        finally { End(); }
    }

    private async Task SlotAsync(string target)
    {
        var ct = Begin();
        try
        {
            if (target == "get")
            {
                var r = await _service.GetActiveSlotAsync(Options(), ct);
                AppendLog($"当前启动槽位：{r.Output}");
                SetStatus("已读取槽位");
                return;
            }
            var ok = await ShowConfirmAsync("确认切换槽位", $"即将把设备活动槽位切换为 {target.ToUpperInvariant()}。确认继续？", "确认切换");
            if (!ok) return;
            var res = await _service.SetActiveSlotAsync(target, Options(), ct);
            SetStatus(res.ExitCode == 0 ? $"已切换槽位 {target.ToUpperInvariant()}" : "切换槽位失败");
        }
        finally { End(); }
    }

    private async Task FormatLunAsync()
    {
        var luns = (_lun.Text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => int.TryParse(s, out var v) ? (int?)v : null).Where(v => v.HasValue).Select(v => v!.Value).ToList();
        if (luns.Count == 0) luns = _parts.Select(p => p.Lun).Distinct().OrderBy(x => x).ToList();
        if (luns.Count == 0) { AppendLog("请先读取 GPT，或在 LUN 框输入要格式化的 LUN 编号"); return; }
        var ok = await ShowConfirmAsync("确认格式化 LUN",
            $"即将擦除 LUN {string.Join(", ", luns)} 上所有分区头部并重建分区表，设备数据将不可恢复。\n请确认已备份基带指纹与所有关键分区！", "确认格式化");
        if (!ok) return;
        var ct = Begin();
        try
        {
            int erased = 0;
            foreach (var lun in luns)
            {
                var lunParts = _parts.Where(p => p.Lun == lun && p.LengthBytes > 0).ToList();
                foreach (var part in lunParts)
                {
                    if (!SkipSafety && EdlBackendService.IsProtectedPartition(part.Name)) continue;
                    long start = part.OffsetBytes / Math.Max(1, part.SectorSize);
                    long sectors = Math.Min(32, Math.Max(1, part.LengthBytes / Math.Max(1, part.SectorSize)));
                    var r = await _service.EraseSectorsAsync(start, sectors, new EdlBackendService.EdlOptions(
                        Options().MemoryType, lun, Options().LoaderPath, Options().SkipResponse), ct);
                    if (r.ExitCode == 0) erased++;
                }
            }
            var remaining = _parts.Where(p => !luns.Contains(p.Lun)).ToList();
            await Dispatcher.UIThread.InvokeAsync(() => { _parts.Clear(); foreach (var p in remaining) _parts.Add(p); });
            SetStatus($"已擦除 {erased} 个分区头部（LUN {string.Join(", ", luns)}）");
        }
        finally { End(); }
    }

    private async Task WriteGptAsync()
    {
        var files = await PickFilesAsync("选择备份目录中的 rawprogram*.xml（可多选）");
        if (files.Count == 0) return;
        var dir = Path.GetDirectoryName(files[0]) ?? "";
        var analysis = EdlBackendService.AnalyzeProgramXmls(files.ToArray());
        AppendLog($"GPT XML 分析：program {analysis.ProgramCount} 项，patch {analysis.PatchCount} 项，涉及 LUN {string.Join(",", analysis.Luns)}");
        var ok = await ShowConfirmAsync("确认写入 GPT",
            $"即将按 {files.Count} 个 XML 从 {dir} 回写 GPT 与分区镜像，操作不可逆。确认继续？", "确认写入");
        if (!ok) return;
        var ct = Begin();
        try
        {
            var patch = files.FirstOrDefault(f => Path.GetFileName(f).StartsWith("patch", StringComparison.OrdinalIgnoreCase))
                        ?? files.FirstOrDefault(f => f.EndsWith("patch0.xml", StringComparison.OrdinalIgnoreCase))
                        ?? Path.Combine(dir, "patch0.xml");
            var raw = files.FirstOrDefault(f => Path.GetFileName(f).StartsWith("rawprogram", StringComparison.OrdinalIgnoreCase)) ?? files[0];
            var r = await _service.QfilFlashAsync(raw, patch, dir, Options(), ct);
            SetStatus(r.ExitCode == 0 ? "GPT 回写完成" : "GPT 回写失败");
        }
        finally { End(); }
    }

    private async Task ResetAsync(string mode)
    {
        var ok = await ShowConfirmAsync("确认重启设备",
            $"即将通过 EDL 命令将设备重启到 {mode}。确认继续？", "确认重启");
        if (!ok) return;
        var ct = Begin();
        try
        {
            var r = await _service.ResetAsync(mode, Options(), ct);
            SetStatus(r.ExitCode == 0 ? $"已发送重启到 {mode}" : "重启命令失败");
        }
        finally { End(); }
    }

    private async Task FactoryResetAsync()
    {
        if (!SkipSafety)
        {
            AppendLog("工厂重置会擦除 userdata / metadata / frp，请先勾选「跳过安全检查」以确认知晓风险");
            SetStatus("受保护分区已拦截");
            return;
        }
        var ok = await ShowConfirmAsync("⚠️ 确认工厂重置",
            "即将通过 EDL 擦除 userdata、metadata、frp 分区并重启到 Bootloader，手机数据将被全部清除且无法恢复。确认继续？", "确认清除");
        if (!ok) return;
        var ct = Begin();
        try
        {
            int done = 0;
            foreach (var name in new[] { "userdata", "metadata", "frp" })
            {
                var part = _parts.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (part is null) { AppendLog($"未找到分区 {name}，跳过"); continue; }
                var r = await _service.ErasePartitionAsync(part.Name, Options(), ct);
                if (r.ExitCode == 0) done++;
            }
            await _service.ResetAsync("bootloader", Options(), ct);
            SetStatus($"工厂重置完成：已擦除 {done}/3 个分区并重启到 Bootloader");
        }
        finally { End(); }
    }

    private async Task AnalyzeXmlAsync()
    {
        var files = await PickFilesAsync("选择 rawprogram*.xml / patch*.xml（可多选）");
        if (files.Count == 0) return;
        try
        {
            var a = EdlBackendService.AnalyzeProgramXmls(files.ToArray());
            AppendLog($"XML 分析：program={a.ProgramCount}，patch={a.PatchCount}，LUN={string.Join(",", a.Luns)}");
            AppendLog($"引用镜像（{a.FileNames.Count}）：{string.Join(", ", a.FileNames.Take(40))}");
            SetStatus($"已分析 {files.Count} 个 XML，引用 {a.FileNames.Count} 个镜像");
        }
        catch (Exception ex) { AppendLog($"XML 分析失败：{ex.Message}"); }
    }

    private async Task AnalyzeDynamicSuperAsync()
    {
        var dir = _dynDir.Text?.Trim();
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) { AppendLog("请选择线刷包目录"); return; }
        try
        {
            _dynPlan = await Task.Run(() => EdlDynamicSuperService.Analyze(dir));
            foreach (var line in EdlDynamicSuperService.Describe(_dynPlan)) AppendLog(line);
            SetStatus($"动态 Super 规划就绪：{_dynPlan.Images.Count} 个分区");
        }
        catch (Exception ex) { AppendLog($"动态 Super 分析失败：{ex.Message}"); SetStatus("分析失败"); }
    }

    private async Task FlashDynamicSuperAsync()
    {
        var dir = _dynDir.Text?.Trim();
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) { AppendLog("请选择线刷包目录"); return; }
        if (_parts.Count == 0) { AppendLog("请先「检测 9008 / 读取 GPT」获取 super 分区信息"); return; }
        var super = _parts.FirstOrDefault(p => p.Name.Equals("super", StringComparison.OrdinalIgnoreCase) ||
                                               p.Name.Equals("super_a", StringComparison.OrdinalIgnoreCase));
        if (super is null) { AppendLog("分区表中未找到 super 分区"); return; }
        var plan = _dynPlan ?? EdlDynamicSuperService.Analyze(dir);
        var ok = await ShowConfirmAsync("确认 EDL 直写动态 Super",
            $"即将按 {Path.GetFileName(plan.DefinitionPath)} 将 {plan.Images.Count} 个动态分区直写到 LUN{super.Lun} 的 super 分区。\n" +
            "此操作不可逆，请确认机型与包匹配且已备份关键分区。", "确认直写");
        if (!ok) return;
        var ct = Begin();
        try
        {
            await new EdlDynamicSuperService(AppendLog).FlashAsync(_service, Options(), super, plan, ct);
            SetStatus("动态 Super 直写完成");
        }
        finally { End(); }
    }

    private async Task ExportDynamicSuperAsync()
    {
        var dir = _dynDir.Text?.Trim();
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) { AppendLog("请选择线刷包目录"); return; }
        var file = await PickSaveFileAsync("导出合并 super.img", "super.img");
        if (string.IsNullOrEmpty(file)) return;
        var ct = Begin();
        try
        {
            var plan = _dynPlan ?? EdlDynamicSuperService.Analyze(dir);
            await EdlDynamicSuperService.ExportSuperImageAsync(plan, file, AppendLog, ct);
            SetStatus($"已导出 super.img → {file}");
        }
        finally { End(); }
    }

    private async Task<string?> PickFolderAsync(string title)
    {
        var dirs = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFolderPickerAsync(
            new FolderPickerOpenOptions { Title = title });
        return dirs.Count > 0 ? dirs[0].TryGetLocalPath() : null;
    }

    private async Task<List<string>> PickFilesAsync(string title)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top?.StorageProvider is null) return new List<string>();
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = title, AllowMultiple = true });
        return files.Select(f => f.TryGetLocalPath() ?? "").Where(File.Exists).ToList();
    }

    private async Task<string?> PickSaveFileAsync(string title, string suggested)
    {
        var file = await TopLevel.GetTopLevel(this)!.StorageProvider.SaveFilePickerAsync(
            new FilePickerSaveOptions { Title = title, SuggestedFileName = suggested });
        return file?.TryGetLocalPath();
    }

    private async Task<bool> ShowConfirmAsync(string title, string message, string confirmText)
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

    private Button Btn(string label, Func<Task> action)
    {
        var b = new Button { Content = label, Padding = new Thickness(12, 5) };
        b.Click += async (_, _) =>
        {
            try { await action(); Core.FeedbackService.Complete(); }
            catch (OperationCanceledException) { AppendLog("操作已取消"); }
            catch (Exception ex) { AppendLog($"错误：{ex.Message}"); SetStatus("执行失败"); Core.FeedbackService.Warn($"操作异常：{ex.Message}"); }
            finally { End(); }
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

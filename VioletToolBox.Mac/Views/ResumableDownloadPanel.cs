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
using System.Threading;
using System.Threading.Tasks;
using VioletToolBox.Mac.Core;

namespace VioletToolBox.Mac.Views;

/// <summary>断点续传下载面板：多线程 aria2c、链接过期替换续传、ROM 专区 API 直链解析。</summary>
public sealed class ResumableDownloadPanel : UserControl
{
    private readonly ResumableDownloadService _service;
    private readonly TextBox _url, _dir, _fileName, _split, _headers, _brand, _series, _device, _version, _log;
    private readonly ComboBox _packageType;
    private readonly ProgressBar _progress;
    private readonly TextBlock _speed;
    private CancellationTokenSource? _cts;
    private string? _lastCompletedUrl;

    public ResumableDownloadPanel()
    {
        _service = new ResumableDownloadService(AppendLog);
        _url = new TextBox { Watermark = "下载直链（HTTP/HTTPS）" };
        _dir = new TextBox { Watermark = "选择保存目录" };
        _fileName = new TextBox { Watermark = "文件名（留空自动从 URL 识别）", Width = 220 };
        _split = new TextBox { Text = "16", Width = 60 };
        _headers = new TextBox { Watermark = "可选请求头，每行一条，如 Referer: https://...", Height = 56, AcceptsReturn = true, Classes = { "page-caption" } };
        _brand = new TextBox { Watermark = "品牌（如 OPPO）", Width = 110 };
        _series = new TextBox { Watermark = "系列", Width = 110 };
        _device = new TextBox { Watermark = "机型代号", Width = 130 };
        _version = new TextBox { Watermark = "版本", Width = 110 };
        _packageType = new ComboBox { SelectedIndex = 0, Width = 120, ItemsSource = new[] { "全量包", "售后包" } };
        _progress = new ProgressBar { Height = 8, Minimum = 0, Maximum = 100 };
        _speed = new TextBlock { Text = "就绪", Foreground = AppTheme.Brush("#9A8874") };
        _log = new TextBox
        {
            IsReadOnly = true, AcceptsReturn = true, Height = 200, Classes = { "page-caption" },
            FontFamily = new FontFamily("Menlo, monospace"), TextWrapping = TextWrapping.Wrap,
            Background = AppTheme.Brush("#F5EBD9"), Foreground = AppTheme.Brush("#473828")
        };

        var root = new StackPanel { Spacing = 10 };
        root.Children.Add(Card("断点续传 · aria2c", "链接过期时粘贴新直链后点「替换链接续传」，已有分片与 .aria2 控制文件会被复用。"));

        FileRow(root, "下载直链", _url, "https://...");
        root.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children =
            {
                _dir,
                new Button { Content = "浏览…", Padding = new Thickness(12, 5) }
            }
        });
        ((Button)((StackPanel)root.Children[^1]).Children[1]).Click += async (_, _) =>
        {
            var top = TopLevel.GetTopLevel(this)!;
            var dirs = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = false });
            if (dirs.Count > 0) _dir.Text = dirs[0].TryGetLocalPath() ?? "";
        };
        root.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 10,
            Children =
            {
                _fileName,
                new TextBlock { Text = "线程数", VerticalAlignment = VerticalAlignment.Center },
                _split,
                Btn("开始下载", () => StartDownloadAsync(false)),
                Btn("替换链接续传", () => StartDownloadAsync(true)),
                Btn("停止", () => { _cts?.Cancel(); return Task.CompletedTask; })
            }
        });
        root.Children.Add(new TextBlock { Text = "自定义请求头（可选）", Foreground = AppTheme.Brush("#9A8874") });
        root.Children.Add(_headers);

        root.Children.Add(Card("ROM 专区 / C16 直链解析", ""));
        root.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { _packageType, _brand, _series, _device, _version }
        });
        root.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 10,
            Children =
            {
                Btn("查询 ROM 链接", () => FetchRomLinksAsync()),
                Btn("解析 C16 直链", () => ResolveC16Async()),
                Btn("进度解析自测", () => Task.FromResult(ResumableDownloadService.SelfTest()))
            }
        });
        root.Children.Add(_progress);
        root.Children.Add(_speed);
        root.Children.Add(_log);
        Content = root;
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

    private static void FileRow(StackPanel parent, string label, TextBox box, string watermark)
    {
        box.Watermark = watermark;
        parent.Children.Add(new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new TextBlock { Text = label, Foreground = AppTheme.Brush("#9A8874") },
                box
            }
        });
    }

    private Button Btn(string label, Func<Task> action)
    {
        var b = new Button { Content = label, Padding = new Thickness(12, 5) };
        b.Click += async (_, _) =>
        {
            b.IsEnabled = false;
            try { await action(); Core.FeedbackService.Complete(); }
            catch (OperationCanceledException) { AppendLog("下载已停止"); }
            catch (Exception ex) { AppendLog($"错误：{ex.Message}"); Core.FeedbackService.Warn($"操作异常：{ex.Message}"); }
            finally { b.IsEnabled = true; }
        };
        return b;
    }

    private void AppendLog(string s) =>
        Dispatcher.UIThread.Post(() => _log.Text += $"[{DateTime.Now:HH:mm:ss}] {s}\n");

    private Dictionary<string, string> ParseHeaders()
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in (_headers.Text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var idx = line.IndexOf(':');
            if (idx > 0) dict[line[..idx].Trim()] = line[(idx + 1)..].Trim();
        }
        return dict;
    }

    private async Task StartDownloadAsync(bool replaceLink)
    {
        var url = _url.Text?.Trim() ?? "";
        var dir = _dir.Text?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(url)) { AppendLog("请先输入下载链接"); return; }
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) { AppendLog("请先选择有效的保存目录"); return; }
        if (!int.TryParse(_split.Text, out var split)) split = 16;
        if (_cts is not null) { AppendLog("已有下载任务正在进行"); return; }

        if (replaceLink && !string.IsNullOrWhiteSpace(_lastCompletedUrl))
        {
            var name = string.IsNullOrWhiteSpace(_fileName.Text) ? "" : _fileName.Text!.Trim();
            var aria2File = Directory.EnumerateFiles(dir, (name.Length > 0 ? name : "*") + ".aria2").FirstOrDefault();
            if (aria2File is null && name.Length == 0)
                AppendLog("提示：未发现 .aria2 分片控制文件；如旧链接已过期，aria2 将使用新链接从头下载");
        }

        _cts = new CancellationTokenSource();
        try
        {
            var result = await _service.DownloadAsync(
                new ResumableDownloadService.DownloadOptions(url, dir,
                    string.IsNullOrWhiteSpace(_fileName.Text) ? null : _fileName.Text!.Trim(),
                    split, ParseHeaders()),
                p => Dispatcher.UIThread.Post(() =>
                {
                    _progress.Value = p.Percentage;
                    _speed.Text = $"{p.Percentage:F1}%  ·  DL {p.Speed}  ·  ETA {p.Eta}  ·  CN {p.Connections}";
                }), _cts.Token);
            _lastCompletedUrl = url;
            _speed.Text = result.Succeeded ? "下载完成" : "下载未完成";
        }
        finally { _cts?.Dispose(); _cts = null; }
    }

    private async Task FetchRomLinksAsync()
    {
        var package = _packageType.SelectedIndex == 1 ? "after_sales" : "full";
        var res = await _service.FetchRomLinksAsync(package,
            _brand.Text?.Trim() ?? "", _series.Text?.Trim() ?? "",
            _device.Text?.Trim() ?? "", _version.Text?.Trim() ?? "");
        AppendLog($"ROM API 返回 {res.Links.Count} 个链接，路由：{res.ResolveRoute}");
        if (res.Links.Count == 0) return;
        _url.Text = res.Links[0];
        if (res.RequestHeaders.Count > 0 && string.IsNullOrWhiteSpace(_headers.Text))
            _headers.Text = string.Join("\n", res.RequestHeaders.Select(kv => $"{kv.Key}: {kv.Value}"));
    }

    private async Task ResolveC16Async()
    {
        var url = _url.Text?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(url)) { AppendLog("请先输入 downloadCheck 链接"); return; }
        var direct = await _service.ResolveC16DirectUrlAsync(url, _device.Text?.Trim() ?? "", _version.Text?.Trim() ?? "");
        if (string.IsNullOrWhiteSpace(direct)) { AppendLog("未解析到直链"); return; }
        AppendLog("已获取最新直链");
        _url.Text = direct;
    }
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using VioletToolBox.Mac.Core;
using VioletToolBox.Mac.Tools;

namespace VioletToolBox.Mac.Views;

/// <summary>scrcpy 投屏：移植上游 MainWindow.xaml.cs 的投屏参数构造与进程管理（不含 Win32 控制条挂钩）。</summary>
public sealed class ScrcpyPanel : UserControl
{
    private readonly TextBox _serial, _log;
    private readonly TextBlock _status;
    private readonly ComboBox _maxSize, _orientation;
    private readonly NumericUpDown _fps, _bitrate;
    private readonly CheckBox _clipboard, _stayAwake, _fullscreen, _topmost;
    private readonly Button _start, _stop, _refresh;
    private Process? _proc;

    public ScrcpyPanel()
    {
        _serial = new TextBox { Watermark = "设备序列号（留空自动检测）", Width = 220 };
        _fps = new NumericUpDown { Minimum = 1, Maximum = 120, Value = 60, Width = 80, FormatString = "0" };
        _bitrate = new NumericUpDown { Minimum = 1, Maximum = 100, Value = 8, Width = 80, FormatString = "0" };
        _maxSize = new ComboBox { Width = 110, SelectedIndex = 0, ItemsSource = new[] { "0 (原始)", "720", "1080", "1440", "1920" } };
        _orientation = new ComboBox { Width = 110, SelectedIndex = 0, ItemsSource = new[] { "默认", "90°", "180°", "270°" } };
        _clipboard = new CheckBox { Content = "剪贴板自动同步", IsChecked = true };
        _stayAwake = new CheckBox { Content = "保持唤醒" };
        _fullscreen = new CheckBox { Content = "全屏" };
        _topmost = new CheckBox { Content = "置顶" };
        _status = new TextBlock { Text = "未启动", Foreground = AppTheme.Brush("#87725C") };
        _log = new TextBox
        {
            IsReadOnly = true, AcceptsReturn = true, Height = 220, Classes = { "page-caption" },
            FontFamily = new FontFamily("Menlo, monospace"), TextWrapping = TextWrapping.Wrap,
            Background = AppTheme.Brush("#F5EBD9"), Foreground = AppTheme.Brush("#473828")
        };
        _start = new Button { Content = "开始投屏", Padding = new Thickness(14, 6) };
        _stop = new Button { Content = "停止投屏", Padding = new Thickness(14, 6), IsEnabled = false };
        _refresh = new Button { Content = "刷新设备", Padding = new Thickness(12, 6) };

        _refresh.Click += async (_, _) => await RefreshDevicesAsync();
        _start.Click += async (_, _) => await StartAsync();
        _stop.Click += (_, _) => Stop();

        var root = new StackPanel { Spacing = 10 };
        root.Children.Add(Card("scrcpy 投屏 · Apple Silicon", "关闭投屏窗口即结束投屏。"));
        root.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { _serial, _refresh, _start, _stop }
        });
        root.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 10,
            Children =
            {
                new TextBlock { Text = "码率(Mbps)", VerticalAlignment = VerticalAlignment.Center },
                _bitrate,
                new TextBlock { Text = "最大帧率", VerticalAlignment = VerticalAlignment.Center },
                _fps,
                new TextBlock { Text = "最大尺寸", VerticalAlignment = VerticalAlignment.Center },
                _maxSize,
                new TextBlock { Text = "旋转", VerticalAlignment = VerticalAlignment.Center },
                _orientation
            }
        });
        root.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 14,
            Children = { _clipboard, _stayAwake, _fullscreen, _topmost }
        });
        root.Children.Add(_status);
        root.Children.Add(_log);
        Content = root;
    }

    public static string BuildArguments(string? serial, string title, int bitrate, int fps,
        int maxSize, bool clipboard, bool stayAwake, bool fullscreen, bool topmost, int orientation)
    {
        var args = new List<string>();
        if (!string.IsNullOrWhiteSpace(serial))
        {
            args.Add($"-s {serial.Trim()}");
            args.Add($"--window-title \"{title.Replace("\"", "\\\"")}\"");
        }
        args.Add($"--video-bit-rate {Math.Max(1, bitrate)}M");
        args.Add($"--max-fps {Math.Max(1, fps)}");
        if (maxSize > 0) args.Add($"--max-size {maxSize}");
        if (!clipboard) args.Add("--no-clipboard-autosync");
        if (stayAwake) args.Add("--stay-awake");
        if (fullscreen) args.Add("--fullscreen");
        if (topmost) args.Add("--always-on-top");
        if (orientation is 90 or 180 or 270) args.Add($"--capture-orientation {orientation}");
        return string.Join(" ", args);
    }

    private async Task RefreshDevicesAsync()
    {
        var adb = ToolResolver.FindInPath("adb");
        if (adb is null) { AppendLog("未找到 adb"); return; }
        try
        {
            var psi = new ProcessStartInfo(adb, "devices")
            {
                RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true
            };
            using var p = Process.Start(psi)!;
            var output = await p.StandardOutput.ReadToEndAsync();
            var rows = output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(l => Regex.Match(l.Trim(), @"^(\S+)\s+(device|recovery|sideload|unauthorized|offline)\b"))
                .Where(m => m.Success)
                .Select(m => (Serial: m.Groups[1].Value, State: m.Groups[2].Value.ToLowerInvariant()))
                .ToList();
            var serials = rows.Where(r => r.State == "device").Select(r => r.Serial).ToList();
            AppendLog($"已连接设备：{(serials.Count > 0 ? string.Join(", ", serials) : "无")}");
            foreach (var r in rows.Where(r => r.State != "device"))
                AppendLog($"  {r.Serial} 处于 {r.State} 状态，不支持投屏");
            if (serials.Count == 1) _serial.Text = serials[0];
        }
        catch (Exception ex) { AppendLog($"读取设备失败：{ex.Message}"); }
    }

    private async Task StartAsync()
    {
        if (_proc is not null && !_proc.HasExited) return;
        var scrcpy = ToolResolver.FindInPath("scrcpy");
        if (scrcpy is null) { AppendLog("未找到 scrcpy，可通过 brew install scrcpy 安装"); return; }
        var serial = _serial.Text?.Trim();
        int maxSize = int.TryParse(_maxSize.SelectedItem?.ToString()?.Split(' ')[0], out var s) ? s : 0;
        int orientation = _orientation.SelectedIndex switch { 1 => 90, 2 => 180, 3 => 270, _ => 0 };
        var args = BuildArguments(serial, "黄花菜工具箱投屏",
            (int)_bitrate.Value, (int)_fps.Value, maxSize, _clipboard.IsChecked == true,
            _stayAwake.IsChecked == true, _fullscreen.IsChecked == true,
            _topmost.IsChecked == true, orientation);
        var psi = new ProcessStartInfo(scrcpy, args)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
        };
        // scrcpy 内部通过 execvp("adb") 启动 adb；无 Homebrew 环境时需在子进程 PATH 中注入内嵌 adb 目录。
        var adb = ToolResolver.FindInPath("adb");
        if (adb is not null)
        {
            var adbDir = Path.GetDirectoryName(adb);
            if (!string.IsNullOrEmpty(adbDir))
            {
                var currentPath = Environment.GetEnvironmentVariable("PATH") ?? "";
                psi.Environment["PATH"] = adbDir + Path.PathSeparator + currentPath;
                psi.Environment["ADB"] = adb;
            }
        }
        try
        {
            _proc = Process.Start(psi);
            if (_proc is null) throw new InvalidOperationException("无法启动 scrcpy");
            Core.AppGuard.Track(_proc);
            _start.IsEnabled = false; _stop.IsEnabled = true;
            _status.Text = "投屏运行中";
            AppendLog($"启动 scrcpy：{args}");
            void Pipe(StreamReader r) => Task.Run(async () =>
            {
                while (await r.ReadLineAsync() is { } line)
                    if (!string.IsNullOrWhiteSpace(line)) AppendLog("[scrcpy] " + line);
            });
            Pipe(_proc.StandardOutput);
            Pipe(_proc.StandardError);
            _proc.EnableRaisingEvents = true;
            _proc.Exited += (_, _) =>
            {
                Core.AppGuard.Untrack(_proc);
                Dispatcher.UIThread.Post(() =>
                {
                    _status.Text = "已退出";
                    _start.IsEnabled = true; _stop.IsEnabled = false;
                    AppendLog("scrcpy 已退出");
                });
            };
            await Task.CompletedTask;
        }
        catch (Exception ex) { AppendLog($"启动失败：{ex.Message}"); }
    }

    private void Stop()
    {
        try { if (_proc is not null && !_proc.HasExited) _proc.Kill(true); } catch { /* ignore */ }
        if (_proc is not null) Core.AppGuard.Untrack(_proc);
        _status.Text = "已停止";
        _start.IsEnabled = true; _stop.IsEnabled = false;
    }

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
}

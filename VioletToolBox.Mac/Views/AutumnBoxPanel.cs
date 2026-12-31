using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using System;
using System.Linq;
using System.Threading.Tasks;
using VioletToolBox.Mac.Core;

namespace VioletToolBox.Mac.Views;

/// <summary>
/// 移植自 zsh2401/AutumnBox（LGPL-3.0）的实用模块：
/// 页签一「权限激活」：DPM 设备管理员、免 Root 授权脚本；
/// 页签二「系统调校」：DPI、System 分区、Fastboot 槽位与 OEM Lock。
/// </summary>
public sealed class AutumnBoxPanel : UserControl
{
    private readonly ContentControl _content;
    private readonly Button _tabActivate, _tabTune, _tabTools;
    private readonly ActivateSubPanel _activate;
    private readonly TuneSubPanel _tune;
    private readonly ToolsSubPanel _tools;

    public AutumnBoxPanel(int initialTab = 0)
    {
        _activate = new ActivateSubPanel();
        _tune = new TuneSubPanel();
        _tools = new ToolsSubPanel();
        _content = new ContentControl
        {
            Content = initialTab switch { 1 => _tune, 2 => _tools, _ => _activate }
        };
        _tabActivate = TabButton("权限激活", () => Switch(_activate));
        _tabTune = TabButton("系统调校", () => Switch(_tune));
        _tabTools = TabButton("设备与工具", () => Switch(_tools));
        UpdateTabs();
        Content = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _tabActivate, _tabTune, _tabTools } },
                _content
            }
        };
    }

    private void Switch(Control target) { _content.Content = target; UpdateTabs(); }
    private void UpdateTabs()
    {
        _tabActivate.Background = ReferenceEquals(_content.Content, _activate) ? AppTheme.Brush("#C98F4E") : AppTheme.Brush("#EADCC6");
        _tabTune.Background = ReferenceEquals(_content.Content, _tune) ? AppTheme.Brush("#C98F4E") : AppTheme.Brush("#EADCC6");
        _tabTools.Background = ReferenceEquals(_content.Content, _tools) ? AppTheme.Brush("#C98F4E") : AppTheme.Brush("#EADCC6");
    }

    private static Button TabButton(string label, Action action)
    {
        var b = new Button { Content = label, Padding = new Thickness(18, 7), Classes = { "page-dialog" } };
        b.Click += (_, _) => action();
        return b;
    }

    internal static Button Btn(string label, Func<Task> action, TextBox? log = null)
        => PageTaskHost.CreateButton(label, async () => { await action(); return null; }, log);

    internal static Border Card(string title, string body = "")
    {
        var stack = new StackPanel
        {
            Spacing = 4,
            Children = { new TextBlock { Text = title, Classes = { "page-card-title" }, Foreground = AppTheme.Brush("#A96A2B") } }
        };
        if (!string.IsNullOrWhiteSpace(body))
            stack.Children.Add(new TextBlock { Text = body, Foreground = AppTheme.Brush("#6B5844"), TextWrapping = TextWrapping.Wrap });
        return new Border
        {
            Background = AppTheme.Brush("#D9FCF6EA"),
            BorderBrush = PageDecor.CardLineBrush,
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(14),
            Child = stack
        };
    }

    internal static TextBox MakeLog() => PageTaskHost.CreateLog();

    internal static void Log(TextBox? box, string text) => PageTaskHost.AppendLog(box, text);

    /// <summary>自动检测在线 ADB 序列号；失败时返回用户输入。</summary>
    internal static async Task<string> ResolveSerialAsync(TextBox box)
    {
        var manual = box.Text?.Trim() ?? "";
        if (manual.Length > 0) return manual;
        var (code, output) = await AutumnBoxToolsService.RunAdbAsync(new[] { "devices" }, default, 15);
        var states = DeviceInfoService.ParseAdbDeviceStates(output);
        var preferred = DeviceStateMonitor.SelectedSerial;
        var serial = states.FirstOrDefault(x => x.Serial == preferred).Serial
            ?? states.FirstOrDefault(x => x.State == "device").Serial
            ?? states.FirstOrDefault().Serial;
        if (code == 0 && !string.IsNullOrEmpty(serial))
        {
            box.Text = serial;
            return serial;
        }
        throw new InvalidOperationException("未检测到在线 ADB 设备，请连接后重试");
    }

    private sealed class ActivateSubPanel : StackPanel
    {
        private readonly TextBox _serial, _component, _log;
        private readonly ComboBox _target;
        private readonly CheckBox _rmAcc, _rmUser, _dpmPro;

        public ActivateSubPanel()
        {
            Spacing = 10;
            _log = MakeLog();
            _serial = new TextBox { Watermark = "序列号（留空=自动）", Width = 180 };
            _target = new ComboBox
            {
                Width = 180,
                ItemsSource = AutumnBoxToolsService.DpmTargets.Select(x => x.Name).ToArray(),
                SelectedIndex = 0
            };
            _component = new TextBox { Width = 380, Text = AutumnBoxToolsService.DpmTargets[0].Component };
            _target.SelectionChanged += (_, _) =>
            {
                var name = _target.SelectedItem as string;
                var t = AutumnBoxToolsService.DpmTargets.FirstOrDefault(x => x.Name == name);
                if (t is not null) _component.Text = t.Component;
            };
            _rmAcc = new CheckBox { Content = "移除账号" };
            _rmUser = new CheckBox { Content = "移除用户" };
            _dpmPro = new CheckBox { Content = "dpmpro 回退" };

            Children.Add(Card("设备管理员（DPM）", "激活前需移除屏幕锁与指纹锁；卸载须在目标应用内移除管理员。"));
            Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children =
                {
                    new TextBlock { Text = "目标应用", VerticalAlignment = VerticalAlignment.Center },
                    _target, _serial, Btn("刷新管理员状态", () => ShowOwnerAsync())
                }
            });
            Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children =
                {
                    new TextBlock { Text = "组件名", VerticalAlignment = VerticalAlignment.Center },
                    _component
                }
            });
            Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 12,
                Children = { _rmAcc, _rmUser, _dpmPro }
            });
            Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children = { Btn("激活设备管理员", () => ActivateAsync()) }
            });

            Children.Add(Card("免 Root 授权", "需已在设备安装对应应用，执行应用自带激活脚本。"));
            Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children =
                {
                    Btn("Greenify 授权", () => RunAsync("Greenify 授权",
                        async s => await AutumnBoxToolsService.GrantGreenifyAsync(s))),
                    Btn("Shizuku", () => RunScriptAsync(AutumnBoxToolsService.ScriptKind.Shizuku)),
                    Btn("Brevent", () => RunScriptAsync(AutumnBoxToolsService.ScriptKind.Brevent)),
                    Btn("权限狗", () => RunScriptAsync(AutumnBoxToolsService.ScriptKind.PermissionDog)),
                    Btn("小黑屋麦克斯韦", () => RunScriptAsync(AutumnBoxToolsService.ScriptKind.StopAppMaxWell))
                }
            });
            Children.Add(_log);
        }

        private async Task ShowOwnerAsync()
        {
            var serial = await ResolveSerialAsync(_serial);
            var owner = await AutumnBoxToolsService.GetDeviceOwnerAsync(serial);
            Log(_log, $"当前设备所有者：{owner}");
        }

        private async Task ActivateAsync()
        {
            var serial = await ResolveSerialAsync(_serial);
            var component = _component.Text?.Trim() ?? "";
            var name = _target.SelectedItem as string ?? "";
            var target = AutumnBoxToolsService.DpmTargets.FirstOrDefault(x => x.Name == name);
            var options = new AutumnBoxToolsService.DpmOptions(
                _rmAcc.IsChecked == true, _rmUser.IsChecked == true, _dpmPro.IsChecked == true);
            Log(_log, $"设置设备管理员：{component}");
            var (ok, msg) = await AutumnBoxToolsService.ActivateDeviceOwnerAsync(
                serial, component, target?.Package ?? "", options);
            Log(_log, $"{component} → {(ok ? "成功" : "失败")}：{msg}");
        }

        private Task RunScriptAsync(AutumnBoxToolsService.ScriptKind kind) => RunAsync(kind.ToString(),
            async s => await AutumnBoxToolsService.RunActivationScriptAsync(s, kind));

        private async Task RunAsync(string label, Func<string, Task<(int ExitCode, string Output)>> op)
        {
            var serial = await ResolveSerialAsync(_serial);
            var (code, output) = await op(serial);
            Log(_log, $"{label} → 退出码 {code}{(string.IsNullOrWhiteSpace(output) ? "" : $"\n{output}")}");
        }
    }

    private sealed class TuneSubPanel : StackPanel
    {
        private readonly TextBox _serial, _dpi, _log, _imagePath, _diag;
        private readonly CheckBox _confirmLock, _confirmFastboot;
        private string _diagRaw = "";

        public TuneSubPanel()
        {
            Spacing = 10;
            _log = MakeLog();
            _serial = new TextBox { Watermark = "序列号（留空=自动）", Width = 180 };
            _dpi = new TextBox { Watermark = "DPI（建议 300-1000）", Width = 200 };
            _imagePath = new TextBox { Watermark = "boot / recovery 镜像路径", Width = 320 };
            _confirmLock = new CheckBox { Content = "我已了解上锁可能清空数据" };
            _confirmFastboot = new CheckBox { Content = "我已确认镜像与设备匹配" };
            _diag = PageTaskHost.CreateLog(200);

            Children.Add(Card("DPI 分辨率密度", "修改后需重启生效；可随时重置为物理密度。"));
            Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children =
                {
                    new TextBlock { Text = "DPI", VerticalAlignment = VerticalAlignment.Center },
                    _dpi, _serial,
                    Btn("读取当前", () => ReadDpiAsync()),
                    Btn("修改 DPI", () => SetDpiAsync(reset: false)),
                    Btn("重置 DPI", () => SetDpiAsync(reset: true))
                }
            });

            Children.Add(Card("System 分区 / 设备所有者", "解锁 System 分区不是解锁 BL；移除设备所有者仅限已 Root 设备。"));
            Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children =
                {
                    Btn("解锁 System 分区", () => RunAdbAsync("disable-verity",
                        s => AutumnBoxToolsService.DisableVerityAsync(s))),
                    Btn("移除设备所有者", () => RunAdbAsync("移除设备所有者",
                        s => AutumnBoxToolsService.RemoveDeviceOwnerAsync(s)))
                }
            });

            Children.Add(Card("Fastboot 控制", "需将设备重启至 Fastboot 模式；上 BL 锁有清空数据的风险。"));
            Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children =
                {
                    Btn("读取当前槽位", () => RunFastAsync("读取槽位",
                        () => AutumnBoxToolsService.GetCurrentSlotAsync())),
                    Btn("切换 A/B 槽位", () => SwitchSlotAsync()),
                    Btn("上 BL 锁", () => OemLockAsync()),
                    _confirmLock
                }
            });

            Children.Add(Card("Fastboot 镜像刷入", "自动识别 A/B 槽位；临时启动不会写入分区。"));
            Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children =
                {
                    _imagePath, Btn("选择镜像", () => PickImageAsync(), _log),
                    Btn("刷入 boot", () => FlashImageAsync("boot", bootOnly: false), _log),
                    Btn("刷入 Recovery", () => FlashImageAsync("recovery", bootOnly: false), _log),
                    Btn("临时启动", () => FlashImageAsync("boot", bootOnly: true), _log),
                    _confirmFastboot
                }
            });

            Children.Add(Card("Fastboot 设备诊断", "只读读取 getvar all，刷机前核对解锁状态、安全补丁等级与分区容量。"));
            Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children =
                {
                    Btn("读取 getvar all", () => ReadDiagnosticsAsync(), _log),
                    Btn("导出诊断报告", () => ExportDiagnosticsAsync(), _log)
                }
            });
            Children.Add(_diag);
            Children.Add(_log);
        }

        private async Task ReadDpiAsync()
        {
            var serial = await ResolveSerialAsync(_serial);
            var (code, output) = await AutumnBoxToolsService.GetDensityAsync(serial);
            var dpi = AutumnBoxToolsService.ParseDensity(output);
            if (dpi.HasValue) _dpi.Text = dpi.Value.ToString();
            Log(_log, $"wm density（{code}）：{output}");
        }

        private async Task SetDpiAsync(bool reset)
        {
            var serial = await ResolveSerialAsync(_serial);
            var value = reset ? "reset" : _dpi.Text?.Trim() ?? "";
            var (code, output) = await AutumnBoxToolsService.SetDensityAsync(serial, value);
            Log(_log, $"wm density {value} → 退出码 {code}{(string.IsNullOrWhiteSpace(output) ? "" : $"\n{output}")}");
        }

        private async Task SwitchSlotAsync()
        {
            var (code, output) = await AutumnBoxToolsService.GetCurrentSlotAsync();
            var current = AutumnBoxToolsService.ParseCurrentSlot(output);
            if (current is null)
            {
                Log(_log, $"未读取到 current-slot，设备可能不支持 A/B 槽位：{output}");
                return;
            }
            var target = current == "a" ? "b" : "a";
            var (setCode, setOut) = await AutumnBoxToolsService.SetActiveSlotAsync(target);
            Log(_log, $"current-slot={current} → --set-active={target}：退出码 {setCode} {setOut}");
        }

        private Task OemLockAsync()
        {
            if (_confirmLock.IsChecked != true)
            {
                Log(_log, "请先勾选「我已了解上锁可能清空数据」再执行上 BL 锁");
                return Task.CompletedTask;
            }
            return RunFastAsync("fastboot oem lock", () => AutumnBoxToolsService.OemLockAsync());
        }

        private async Task PickImageAsync()
        {
            var top = TopLevel.GetTopLevel(this);
            if (top is null) throw new InvalidOperationException("无法打开文件选择器");
            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择镜像文件", AllowMultiple = false,
                FileTypeFilter = new[] { new FilePickerFileType("镜像") { Patterns = new[] { "*.img" } } }
            });
            if (files.Count == 0) return;
            _imagePath.Text = files[0].TryGetLocalPath() ?? files[0].Path.LocalPath;
            Log(_log, $"已选择镜像：{_imagePath.Text}");
        }

        private async Task FlashImageAsync(string partition, bool bootOnly)
        {
            if (_confirmFastboot.IsChecked != true)
            {
                Log(_log, "请先勾选「我已确认镜像与设备匹配」");
                return;
            }
            var path = _imagePath.Text?.Trim() ?? "";
            if (!File.Exists(path)) throw new FileNotFoundException("请选择存在的镜像文件", path);
            var label = bootOnly ? "fastboot boot（临时启动）" : $"fastboot flash {partition}";
            Log(_log, $"执行 {label}：{Path.GetFileName(path)}");
            var (code, output) = bootOnly
                ? await AutumnBoxToolsService.BootImageAsync(path)
                : await AutumnBoxToolsService.FlashImageAsync(partition, path);
            Log(_log, $"{label} → 退出码 {code}{(string.IsNullOrWhiteSpace(output) ? "" : $"\n{output}")}");
        }

        private async Task RunAdbAsync(string label, Func<string, Task<(int ExitCode, string Output)>> op)
        {
            var serial = await ResolveSerialAsync(_serial);
            var (code, output) = await op(serial);
            Log(_log, $"{label} → 退出码 {code}{(string.IsNullOrWhiteSpace(output) ? "" : $"\n{output}")}");
        }

        private async Task RunFastAsync(string label, Func<Task<(int ExitCode, string Output)>> op)
        {
            var (code, output) = await op();
            Log(_log, $"{label} → 退出码 {code}{(string.IsNullOrWhiteSpace(output) ? "" : $"\n{output}")}");
        }

        private async Task ReadDiagnosticsAsync()
        {
            var result = await AutumnBoxToolsService.GetFastbootVarsAsync();
            _diagRaw = result.Raw;
            _diag.Text = AutumnBoxToolsService.BuildFastbootSummary(result);
            Log(_log, $"Fastboot 诊断：读取 {result.Vars.Count} 个变量{(result.TimedOut ? "（bootloader 未返回全部变量，保留已读取内容）" : "（完成）")}");
        }

        private Task ExportDiagnosticsAsync()
        {
            if (string.IsNullOrWhiteSpace(_diagRaw))
            {
                Log(_log, "请先点击「读取 getvar all」");
                return Task.CompletedTask;
            }
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads",
                $"fastboot-diag-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, _diag.Text + "\n\n--- getvar all 原始输出 ---\n" + _diagRaw);
            Log(_log, $"诊断报告已保存：{path}");
            return Task.CompletedTask;
        }
    }

    private sealed class ToolsSubPanel : StackPanel
    {
        private readonly TextBox _serial, _log, _port, _endpoint;
        private readonly CheckBox _confirmClear;

        public ToolsSubPanel()
        {
            Spacing = 10;
            _log = MakeLog();
            _serial = new TextBox { Watermark = "序列号（留空=自动）", Width = 180 };
            _port = new TextBox { Text = "5555", Width = 90 };
            _endpoint = new TextBox { Watermark = "192.168.1.23:5555", Width = 220 };
            _confirmClear = new CheckBox { Content = "确认清空账号/用户" };

            Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children = { new TextBlock { Text = "序列号", VerticalAlignment = VerticalAlignment.Center }, _serial }
            });

            Children.Add(Card("网络调试"));
            Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children =
                {
                    new TextBlock { Text = "端口", VerticalAlignment = VerticalAlignment.Center },
                    _port, _endpoint,
                    Btn("开启网络调试", () => EnableNetAsync(), _log),
                    Btn("连接", () => ConnectAsync(), _log),
                    Btn("断开", () => DisconnectAsync(), _log)
                }
            });

            Children.Add(Card("账号与用户"));
            Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children =
                {
                    _confirmClear,
                    Btn("清空账号", () => ClearAsync(true), _log),
                    Btn("清空用户", () => ClearAsync(false), _log)
                }
            });

            Children.Add(Card("应用与终端"));
            Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children =
                {
                    Btn("安装 APK", () => InstallApkAsync(), _log),
                    Btn("推送文件", () => PushFileAsync(), _log),
                    Btn("截图保存", () => ScreenshotAsync(), _log),
                    Btn("提取 godpower.apk", () => ExtractGodPowerAsync(), _log),
                    Btn("ADB 终端", () => OpenTerminalAsync(false), _log)
                }
            });

            Children.Add(Card("在线资源"));
            Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children =
                {
                    Btn("扩展商店", () => OpenUrlAsync(AutumnBoxToolsService.UrlExtensionStore), _log),
                    Btn("秋之盒官网", () => OpenUrlAsync(AutumnBoxToolsService.UrlOfficial), _log),
                    Btn("读取公告", () => FetchNoticeAsync(), _log),
                    Btn("检查秋之盒版本", () => FetchVersionAsync(), _log),
                    Btn("复制日志", () => PageTaskHost.CopyLogAsync(_log, TopLevel.GetTopLevel(this)), _log)
                }
            });
            Children.Add(_log);
        }

        private async Task EnableNetAsync()
        {
            var serial = await ResolveSerialAsync(_serial);
            if (!int.TryParse(_port.Text?.Trim(), out var port)) { Log(_log, "端口应为数字"); return; }
            var (ok, endpoint, output) = await AutumnBoxToolsService.EnableNetDebuggingAsync(serial, port);
            if (!string.IsNullOrEmpty(endpoint)) _endpoint.Text = endpoint;
            Log(_log, $"开启网络调试 → {(ok ? "成功" : "失败")}：{output}");
        }

        private async Task ConnectAsync()
        {
            var endpoint = _endpoint.Text?.Trim() ?? "";
            var (code, output) = await AutumnBoxToolsService.ConnectNetDeviceAsync(endpoint);
            Log(_log, $"adb connect {endpoint} → 退出码 {code}{(string.IsNullOrWhiteSpace(output) ? "" : $"\n{output}")}");
        }

        private async Task DisconnectAsync()
        {
            var endpoint = _endpoint.Text?.Trim() ?? "";
            var (code, output) = await AutumnBoxToolsService.DisconnectNetDeviceAsync(endpoint);
            Log(_log, $"adb disconnect {endpoint} → 退出码 {code}{(string.IsNullOrWhiteSpace(output) ? "" : $"\n{output}")}");
        }

        private async Task ClearAsync(bool accounts)
        {
            if (_confirmClear.IsChecked != true)
            {
                Log(_log, "请先勾选「确认清空账号/用户」");
                return;
            }
            var serial = await ResolveSerialAsync(_serial);
            var name = accounts ? "清空账号" : "清空用户";
            var (code, output) = accounts
                ? await AutumnBoxToolsService.ClearAccountsAsync(serial)
                : await AutumnBoxToolsService.ClearUsersAsync(serial);
            Log(_log, $"{name} → 退出码 {code}{(string.IsNullOrWhiteSpace(output) ? "" : $"\n{output}")}");
        }

        private async Task InstallApkAsync()
        {
            var top = TopLevel.GetTopLevel(this);
            if (top is null) { Log(_log, "无法打开文件选择器"); return; }
            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择 APK",
                AllowMultiple = false,
                FileTypeFilter = new[] { new FilePickerFileType("APK") { Patterns = new[] { "*.apk" } } }
            });
            if (files.Count == 0) return;
            var path = files[0].TryGetLocalPath() ?? files[0].Path.LocalPath;
            var serial = await ResolveSerialAsync(_serial);
            Log(_log, $"安装 {Path.GetFileName(path)} …");
            var (code, output) = await AutumnBoxToolsService.InstallApkAsync(serial, path);
            Log(_log, $"安装 APK → 退出码 {code}{(string.IsNullOrWhiteSpace(output) ? "" : $"\n{output}")}");
        }

        private async Task PushFileAsync()
        {
            var top = TopLevel.GetTopLevel(this);
            if (top is null) { Log(_log, "无法打开文件选择器"); return; }
            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择要推送到 /sdcard 的文件", AllowMultiple = false
            });
            if (files.Count == 0) return;
            var path = files[0].TryGetLocalPath() ?? files[0].Path.LocalPath;
            var serial = await ResolveSerialAsync(_serial);
            Log(_log, $"推送 {Path.GetFileName(path)} → /sdcard/ …");
            var (code, output) = await AutumnBoxToolsService.PushFileAsync(serial, path);
            Log(_log, $"推送文件 → 退出码 {code}{(string.IsNullOrWhiteSpace(output) ? "" : $"\n{output}")}");
        }

        private async Task ScreenshotAsync()
        {
            var serial = await ResolveSerialAsync(_serial);
            var path = await AutumnBoxToolsService.TakeScreenshotAsync(serial);
            Log(_log, $"截图已保存：{path}");
        }

        private Task ExtractGodPowerAsync()
        {
            var tmp = AutumnBoxToolsService.ExtractGodPowerApk();
            var dest = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "godpower.apk");
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(tmp, dest, true);
            File.Delete(tmp);
            Log(_log, $"godpower.apk 已提取：{dest}");
            return Task.CompletedTask;
        }

        private Task OpenTerminalAsync(bool powershell) => RunLogAsync(
            () => AutumnBoxToolsService.OpenTerminalAsync(powershell));

        private Task OpenUrlAsync(string url) => RunLogAsync(() =>
        {
            AutumnBoxToolsService.OpenUrl(url);
            return Task.FromResult($"已打开：{url}");
        });

        private async Task FetchNoticeAsync()
        {
            var json = await AutumnBoxToolsService.FetchNoticeRawAsync();
            var info = AutumnBoxToolsService.ParseNotice(json);
            Log(_log, info is null
                ? (string.IsNullOrWhiteSpace(json) ? "秋之盒官网公告接口暂无数据" : "公告格式无法解析")
                : $"秋之盒公告：{info.Content}\n{info.Url}");
        }

        private async Task FetchVersionAsync()
        {
            var json = await AutumnBoxToolsService.FetchLatestVersionRawAsync();
            var info = AutumnBoxToolsService.ParseLatestVersion(json);
            Log(_log, info is null
                ? (string.IsNullOrWhiteSpace(json) ? "秋之盒官网版本接口暂无数据" : "版本信息无法解析")
                : $"秋之盒官网版本：{info.Version} {info.Title}\n{info.Description}\n{info.DownloadUrl}");
        }

        private async Task RunLogAsync(Func<Task<string>> op) => Log(_log, await op());
    }
}

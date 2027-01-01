using Avalonia;
using System;
using System.Text;

namespace VioletToolBox.Mac;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        VioletToolBox.Mac.Core.AppGuard.Install();
        if (args.Length == 0)
        {
            if (!VioletToolBox.Mac.Core.AppGuard.TryAcquireSingleInstance())
            {
                Console.WriteLine("黄花菜工具箱已在运行，正在激活已有窗口。");
                VioletToolBox.Mac.Core.AppGuard.ActivateExisting();
                return;
            }
        }
        if (args.Contains("--selftest"))
        {
            Console.WriteLine(VioletToolBox.Mac.Core.FastbootVisualService.SelfTest());
            Console.WriteLine(VioletToolBox.Mac.Core.OplusFlashService.SelfTest());
            Console.WriteLine(VioletToolBox.Mac.Core.BasicFlashService.SelfTest());
            Console.WriteLine(VioletToolBox.Mac.Core.ResumableDownloadService.SelfTest());
            Console.WriteLine(VioletToolBox.Mac.Core.AppManagementService.SelfTest());
            Console.WriteLine(VioletToolBox.Mac.Core.BackupAssistantService.SelfTest());
            Console.WriteLine(VioletToolBox.Mac.Core.RomZoneService.SelfTest());
            Console.WriteLine(VioletToolBox.Mac.Core.DownloadZoneService.SelfTest());
            Console.WriteLine(VioletToolBox.Mac.Core.LocalizationService.SelfTest());
            Console.WriteLine(VioletToolBox.Mac.Core.FileTransferService.SelfTest());
            Console.WriteLine("降级助手 aria2c 兼容层：" + (SmartTool.Aria2DownloadService.ResolveExecutablePath() ?? "未检测到 aria2c，将回退单连接"));
            Console.WriteLine(VioletToolBox.Mac.Core.ModuleZoneService.SelfTest());
            Console.WriteLine(VioletToolBox.Mac.Core.EdlBackendService.SelfTest());
            Console.WriteLine(VioletToolBox.Mac.Core.EdlVersionInfoService.SelfTest());
            Console.WriteLine(VioletToolBox.Mac.Core.EdlDynamicSuperService.SelfTest());
            Console.WriteLine(VioletToolBox.Mac.Core.SuperRepairService.SelfTest());
            Console.WriteLine(VioletToolBox.Mac.Core.MacFastbootService.SelfTest());
            Console.WriteLine(VioletToolBox.Mac.Core.DeviceInfoService.SelfTest());
            Console.WriteLine(VioletToolBox.Mac.Core.EdlCloudLoaderService.SelfTest());
            Console.WriteLine(VioletToolBox.Mac.Core.GkiBuildService.SelfTest());
            Console.WriteLine(VioletToolBox.Mac.Core.AutoRootService.SelfTest());
            Console.WriteLine(VioletToolBox.Mac.Views.PageTypography.SelfTest());
            Console.WriteLine(VioletToolBox.Mac.Views.PageDecor.SelfTest());
            Console.WriteLine(VioletToolBox.Mac.Core.AutumnBoxToolsService.SelfTest());
            Console.WriteLine(VioletToolBox.Mac.Core.DeviceStateMonitor.SelfTest());
            Console.WriteLine(VioletToolBox.Mac.Core.QuickActionService.SelfTest());
            Console.WriteLine(VioletToolBox.Mac.Core.MessageBus.SelfTest());
            Console.WriteLine(VioletToolBox.Mac.Core.AppGuard.SelfTest());
            Console.WriteLine(VioletToolBox.Mac.Views.AppTheme.SelfTest());
            Console.WriteLine(VioletToolBox.Mac.Core.ToolboxLogger.SelfTest());
            Console.WriteLine(VioletToolBox.Mac.Core.FeedbackService.SelfTest());
            Console.WriteLine(VioletToolBox.Mac.Views.SettingsWindow.SelfTest());
            var echoed = new System.Collections.Generic.List<string>();
            var pr = VioletToolBox.Mac.Tools.ProcessRunner.RunAsync("/bin/echo", "alpha beta",
                onOutput: echoed.Add).GetAwaiter().GetResult();
            if (pr.ExitCode != 0 || pr.StandardOutput.Trim() != "alpha beta" ||
                !echoed.SequenceEqual(new[] { "alpha beta" }))
                throw new InvalidOperationException("进程执行器 onOutput 回调自测失败");
            Console.WriteLine("进程执行器自测通过：onOutput 逐行回调与标准输出一致");
            var scrcpyArgs = VioletToolBox.Mac.Views.ScrcpyPanel.BuildArguments(
                "deadbeef", "黄花菜工具箱投屏", 8, 60, 1080, false, true, false, true, 90);
            if (!scrcpyArgs.Contains("--video-bit-rate 8M") || !scrcpyArgs.Contains("--max-size 1080") ||
                !scrcpyArgs.Contains("--no-clipboard-autosync") || !scrcpyArgs.Contains("--stay-awake") ||
                !scrcpyArgs.Contains("--always-on-top") || !scrcpyArgs.Contains("--capture-orientation 90"))
                throw new InvalidOperationException("scrcpy 参数自测失败");
            Console.WriteLine("scrcpy 投屏自测通过：" + scrcpyArgs);
            var modules = VioletToolBox.Mac.Views.MainWindow.DefaultModules();
            var nav = VioletToolBox.Mac.Views.MainWindow.BuildNavItems(modules);
            var collapsible = VioletToolBox.Mac.Views.MainWindow.CollapsibleGroups;
            if (nav.Count(x => x.IsHeader) != collapsible.Length ||
                nav.Count(x => !x.IsHeader) != 22 ||
                nav.Any(x => x.IsHeader && (x.Icon != "▼" || !collapsible.Contains(x.Key))) ||
                nav.Any(x => x.IsHeader && (x.Key == "主页" || x.Key == "投屏" || x.Key == "关于")))
                throw new InvalidOperationException("导航分组自测失败：单条目分组不应折叠");
            if (nav.Count(x => x.ShowTop) != 3 || nav.Count(x => x.ShowSub) != 19 ||
                nav.Zip(nav.Select(x => x.Group)).Any(x => x.First.ShowSub && x.First.Group is "主页" or "投屏" or "关于"))
                throw new InvalidOperationException("导航层级标识自测失败：一级项/子项划分错误");
            if (modules.Count(x => x.RequiredMode != VioletToolBox.Mac.Core.DeviceMode.None) != 11)
                throw new InvalidOperationException("设备模式门禁元数据自测失败：应有 11 个页面声明适用设备状态");
            var collapsed = VioletToolBox.Mac.Views.MainWindow.BuildNavItems(modules, null,
                new System.Collections.Generic.HashSet<string> { "刷写功能", "实用功能", "主页", "投屏", "关于" });
            if (collapsed.Count(x => x.IsHeader) != collapsible.Length || collapsed.Count(x => !x.IsHeader) != 5 ||
                collapsed.First(x => x.IsHeader && x.Key == "刷写功能").Icon != "▶" ||
                collapsed.First(x => x.IsHeader && x.Key == "实用功能").Icon != "▶" ||
                collapsed.Any(x => !x.IsHeader && (x.Group == "刷写功能" || x.Group == "实用功能")) ||
                collapsed.Count(x => !x.IsHeader && (x.Key == "主页" || x.Key == "投屏" || x.Key == "关于")) != 3)
                throw new InvalidOperationException("一级菜单折叠自测失败");
            Console.WriteLine($"导航结构自测通过：{collapsible.Length} 个可折叠分组，{nav.Count(x => !x.IsHeader)} 个功能页（单条目分组不折叠；折叠 2 组后 {collapsed.Count(x => !x.IsHeader)} 页）");
            return;
        }
        if (args.Length == 3 && args[0] == "--download-test")
        {
            var svc = new VioletToolBox.Mac.Core.ResumableDownloadService(Console.WriteLine);
            var r = svc.DownloadAsync(new VioletToolBox.Mac.Core.ResumableDownloadService.DownloadOptions(
                args[1], args[2], "test.bin", 4)).GetAwaiter().GetResult();
            Console.WriteLine($"RESULT: {r.Succeeded} / {r.ExitCode} / {r.Message}");
            return;
        }
        if (args.Length >= 1 && args[0] == "--edl-cloud-test")
        {
            var svc = new VioletToolBox.Mac.Core.EdlCloudLoaderService(Console.WriteLine);
            var entries = svc.FetchManifestAsync().GetAwaiter().GetResult();
            Console.WriteLine($"MANIFEST: {entries.Count}");
            var files = svc.DownloadAndExtractAsync(entries[0]).GetAwaiter().GetResult();
            Console.WriteLine($"LOADERS: {files.Count}");
            foreach (var f in files.Take(5)) Console.WriteLine("  " + f);
            return;
        }
        if (args.Length >= 1 && args[0] == "--autumnbox-device-test")
        {
            var (_, devOut) = VioletToolBox.Mac.Core.AutumnBoxToolsService.RunAdbAsync(new[] { "devices" }).GetAwaiter().GetResult();
            var states = VioletToolBox.Mac.Core.DeviceInfoService.ParseAdbDeviceStates(devOut);
            var dev = states.FirstOrDefault(x => x.State == "device");
            if (dev.Serial is null) dev = states.FirstOrDefault();
            if (string.IsNullOrEmpty(dev.Serial)) { Console.WriteLine("NO DEVICE"); return; }
            Console.WriteLine($"设备：{dev.Serial}（{dev.State}）");
            Console.WriteLine("设备所有者：" + VioletToolBox.Mac.Core.AutumnBoxToolsService.GetDeviceOwnerAsync(dev.Serial).GetAwaiter().GetResult());
            var (dpiCode, dpiOut) = VioletToolBox.Mac.Core.AutumnBoxToolsService.GetDensityAsync(dev.Serial).GetAwaiter().GetResult();
            Console.WriteLine($"DPI（{dpiCode}）：{dpiOut} → {VioletToolBox.Mac.Core.AutumnBoxToolsService.ParseDensity(dpiOut)}");
            Console.WriteLine("已安装 com.miui.calculator：" + VioletToolBox.Mac.Core.AutumnBoxToolsService.IsPackageInstalledAsync(dev.Serial, "com.miui.calculator").GetAwaiter().GetResult());
            Console.WriteLine("已安装 com.oasisfeng.greenify：" + VioletToolBox.Mac.Core.AutumnBoxToolsService.IsPackageInstalledAsync(dev.Serial, "com.oasisfeng.greenify").GetAwaiter().GetResult());
            Console.WriteLine("未安装包名安全返回：" + VioletToolBox.Mac.Core.AutumnBoxToolsService.IsPackageInstalledAsync(dev.Serial, "com.nonexistent.test").GetAwaiter().GetResult());
            var (_, ipOut) = VioletToolBox.Mac.Core.AutumnBoxToolsService.RunShellAsync(
                dev.Serial, "ip -f inet addr show wlan0; getprop dhcp.wlan0.ipaddress").GetAwaiter().GetResult();
            Console.WriteLine("设备 IP 解析：" + (VioletToolBox.Mac.Core.AutumnBoxToolsService.ParseIpv4(ipOut) ?? "（未获取，可能未连接 Wi-Fi）"));
            try
            {
                var notice = VioletToolBox.Mac.Core.AutumnBoxToolsService.ParseNotice(
                    VioletToolBox.Mac.Core.AutumnBoxToolsService.FetchNoticeRawAsync().GetAwaiter().GetResult());
                var latest = VioletToolBox.Mac.Core.AutumnBoxToolsService.ParseLatestVersion(
                    VioletToolBox.Mac.Core.AutumnBoxToolsService.FetchLatestVersionRawAsync().GetAwaiter().GetResult());
                Console.WriteLine($"官网公告：{notice?.Content ?? "（空）"}；官网版本：{latest?.Version ?? "（空）"}");
            }
            catch (Exception ex) { Console.WriteLine("官网接口读取失败：" + ex.Message); }
            return;
        }
        if (args.Length >= 1 && args[0] == "--device-test")
        {
            var log = new Action<string>(s => Console.WriteLine("  " + s));
            var dev = new VioletToolBox.Mac.Core.DeviceInfoService(log);
            Console.WriteLine("== 1. 连接模式 ==");
            var modes = dev.ProbeModesAsync().GetAwaiter().GetResult();
            foreach (var kv in modes) Console.WriteLine($"  {kv.Key}: {kv.Value}");
            Console.WriteLine("== 2. 设备信息快照 ==");
            var snap = dev.ReadSnapshotAsync().GetAwaiter().GetResult();
            if (snap is null) Console.WriteLine("  未检测到 ADB 设备");
            else Console.WriteLine(VioletToolBox.Mac.Core.DeviceInfoService.BuildReport(snap, modes));
            Console.WriteLine("== 3. 可视刷写：ADB 分区表（只读） ==");
            var vis = new VioletToolBox.Mac.Core.FastbootVisualService(log);
            var serials = vis.ListAdbSerialsAsync().GetAwaiter().GetResult();
            Console.WriteLine("  ADB 序列号：" + string.Join(", ", serials));
            var root = vis.ResolveRootAdbDeviceAsync().GetAwaiter().GetResult();
            Console.WriteLine($"  Root ADB：{root.Success} / {root.Serial} / {root.Error}");
            if (root.Success)
            {
                var parts = vis.ReadAdbPartitionsAsync(root.Serial).GetAwaiter().GetResult();
                Console.WriteLine($"  分区数：{parts.Count}");
                foreach (var p in parts.Take(12)) Console.WriteLine($"    {p.Name,-24} {p.Size,-12} {p.Type}");
                var disks = vis.ReadDeviceGptDisksAsync(root.Serial).GetAwaiter().GetResult();
                Console.WriteLine($"  GPT 磁盘：{disks.Count}，分区项：{disks.Sum(d => d.Partitions.Count)}");
            }
            Console.WriteLine("== 4. 文件传输：/vendor 目录（只读） ==");
            var ft = new VioletToolBox.Mac.Core.FileTransferService(log);
            var files = ft.ListDirectoryAsync("/vendor", rootMode: true).GetAwaiter().GetResult();
            Console.WriteLine($"  条目数：{files.Count}");
            foreach (var f in files.Take(10)) Console.WriteLine($"    {f.Name,-28} {f.SizeText,-10} {f.TimeText}");
            Console.WriteLine("== 5. 应用管理：包列表（只读） ==");
            var apm = new VioletToolBox.Mac.Core.AppManagementService(log);
            var pkgs = apm.ListPackagesAsync().GetAwaiter().GetResult();
            Console.WriteLine($"  包数：{pkgs.Count}");
            foreach (var p in pkgs.Take(6)) Console.WriteLine($"    {p}");
            Console.WriteLine("== 6. 欧加 ARB 设备检测（只读，非欧加设备应安全跳过） ==");
            try
            {
                var of = new VioletToolBox.Mac.Core.OplusFlashService(log);
                var arb = of.DetectDeviceArbAsync().GetAwaiter().GetResult();
                Console.WriteLine("  " + arb);
            }
            catch (Exception ex) { Console.WriteLine("  预期不适用：" + ex.Message); }
            Console.WriteLine("== 7. 真实 super LP metadata 解析（只读） ==");
            try
            {
                var adb = VioletToolBox.Mac.Tools.ToolResolver.FindInPath("adb")!;
                var tmp = Path.Combine(Path.GetTempPath(), $"violet_super_meta_{Guid.NewGuid():N}.bin");
                var psi = new System.Diagnostics.ProcessStartInfo(adb)
                {
                    UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
                };
                psi.ArgumentList.Add("-s"); psi.ArgumentList.Add(serials[0]);
                psi.ArgumentList.Add("exec-out"); psi.ArgumentList.Add("head -c 77824 /dev/block/by-name/super");
                using var proc = System.Diagnostics.Process.Start(psi)!;
                using (var fs = File.Create(tmp)) proc.StandardOutput.BaseStream.CopyTo(fs);
                proc.WaitForExit();
                var meta = VioletToolBox.Mac.Core.EdlVersionInfoService.ParseSuperMetadata(tmp);
                Console.WriteLine($"  super 头部 {new FileInfo(tmp).Length} B，解析出 {meta.Count} 个逻辑分区：" +
                                  string.Join(", ", meta.Take(14).Select(p => p.Name)));
                File.Delete(tmp);
                Console.WriteLine("== 8. GPT 备份与 rawprogram XML 生成（仅写本地临时目录） ==");
                var gptDir = Path.Combine(Path.GetTempPath(), "violet_gpt_selftest_" + Guid.NewGuid().ToString("N"));
                var written = vis.BackupGptAsync(gptDir, true).GetAwaiter().GetResult();
                var xmls = Directory.EnumerateFiles(written[0], "rawprogram*.xml").ToList();
                var xmlInfo = VioletToolBox.Mac.Core.EdlBackendService.AnalyzeProgramXmls(xmls.ToArray());
                Console.WriteLine($"  输出目录：{written[0]}");
                Console.WriteLine($"  GPT 文件：{Directory.EnumerateFiles(written[0], "gpt_*.bin").Count()} 个，rawprogram XML：{xmls.Count} 个，program 条目：{xmlInfo.ProgramCount}，引用镜像：{xmlInfo.FileNames.Count}");
                try { Directory.Delete(written[0], true); } catch { /* 忽略 */ }

                Console.WriteLine("== 9. EROFS build.prop 解析（vendor 分区前 16MB 只读） ==");
                var vendorTmp = Path.Combine(Path.GetTempPath(), $"violet_vendor_{Guid.NewGuid():N}.bin");
                var psi2 = new System.Diagnostics.ProcessStartInfo(adb)
                {
                    UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
                };
                psi2.ArgumentList.Add("-s"); psi2.ArgumentList.Add(serials[0]);
                psi2.ArgumentList.Add("exec-out"); psi2.ArgumentList.Add("toybox dd if=/dev/block/dm-5 bs=512 skip=0 count=32768");
                using var proc2 = System.Diagnostics.Process.Start(psi2)!;
                using (var fs = File.Create(vendorTmp)) proc2.StandardOutput.BaseStream.CopyTo(fs);
                proc2.WaitForExit();
                var bp = VioletToolBox.Mac.Core.EdlVersionInfoService.ReadPhysicalImage(vendorTmp, "vendor");
                foreach (var (label, value) in VioletToolBox.Mac.Core.EdlVersionInfoService.FormatSummary(bp))
                    Console.WriteLine($"  {label,-10} {value}");
                File.Delete(vendorTmp);
            }
            catch (Exception ex) { Console.WriteLine("  LP metadata / GPT / EROFS 解析失败：" + ex.Message); }
            return;
        }
        if (args.Length >= 1 && args[0] == "--device-audit")
        {
            var log = new Action<string>(s => Console.WriteLine("    " + s));
            void Check(string name, Func<string> action)
            {
                try
                {
                    var r = action().Replace("\r", "").Replace("\n", " ").Trim();
                    Console.WriteLine($"[OK]   {name}: {r}");
                }
                catch (Exception ex) { Console.WriteLine($"[FAIL] {name}: {ex.GetType().Name}: {ex.Message}"); }
            }

            Console.WriteLine("== 备份助手 ==");
            var bak = new VioletToolBox.Mac.Core.BackupAssistantService(log);
            Check("设备列表", () => string.Join(", ", bak.GetConnectedDeviceIdsAsync().GetAwaiter().GetResult()));
            Check("照片列表", () => $"{bak.ListPhotosAsync().GetAwaiter().GetResult().Count} 项");
            Check("视频列表", () => $"{bak.ListVideosAsync().GetAwaiter().GetResult().Count} 项");
            Check("联系人查询解析", () =>
            {
                var raw = "Row: 0 _id=1 display_name=张三 data1=13800138000\nRow: 1 _id=2 display_name=李四 data1=13900139000";
                var contacts = VioletToolBox.Mac.Core.BackupAssistantService.ParseContactQueryOutput(raw);
                return $"{contacts.Count} 条，首条 {contacts[0].Name}/{contacts[0].Phone}";
            });

            Console.WriteLine("== 模块专区 ==");
            var mod = new VioletToolBox.Mac.Core.ModuleZoneService(log);
            Check("ROOT 管理器检测", () => string.Join(", ", mod.DetectRootManagersAsync().GetAwaiter().GetResult()));

            Console.WriteLine("== 应用管理 ==");
            var apm = new VioletToolBox.Mac.Core.AppManagementService(log);
            Check("aapt 查找", () => apm.FindAaptBinary() ?? "未找到（可选）");
            Check("APK 路径识别", () =>
            {
                var pkgs = apm.ListPackagesAsync().GetAwaiter().GetResult();
                var ok = VioletToolBox.Mac.Core.AppManagementService.IsRecognizedApkPackagePath("/data/app/~~abc/com.miui.home-1/base.apk");
                var bad = VioletToolBox.Mac.Core.AppManagementService.IsRecognizedApkPackagePath("/data/app/~~abc/base.txt");
                return $"包 {pkgs.Count}，路径识别 {ok}/{bad}";
            });
            Check("aapt-arm-pie 应用名称与版本解析（3 个包）", () =>
            {
                var items = new[] { "com.android.settings", "com.miui.home", "com.android.camera" }
                    .Select(p => new VioletToolBox.Mac.Core.AppManagementService.AppPackageItem { PackageName = p })
                    .ToList();
                var r = apm.EnrichWithAaptAsync(items).GetAwaiter().GetResult();
                return $"AaptFound={r.AaptFound} Enriched={r.Enriched}：" +
                       string.Join("; ", items.Select(x => $"{x.PackageName}={x.AppName}/{x.Version}"));
            });
            Check("提取单个 APK（仅写本地临时目录）", () =>
            {
                var dir = Path.Combine(Path.GetTempPath(), "violet_audit_apk_" + Guid.NewGuid().ToString("N"));
                var res = apm.ExtractApkAsync(new[] { "com.android.settings" }, dir).GetAwaiter().GetResult();
                var files = Directory.Exists(dir) ? Directory.EnumerateFiles(dir).ToList() : new List<string>();
                var head = files.Count > 0 ? File.ReadAllBytes(files[0])[..2] : Array.Empty<byte>();
                var magic = head.Length == 2 && head[0] == 'P' && head[1] == 'K' ? "ZIP-OK" : "BAD-MAGIC";
                var info = $"成功 {res.Success}/{res.Total}，文件 {string.Join(", ", files.Select(Path.GetFileName))}，{magic}";
                try { Directory.Delete(dir, true); } catch { }
                return info;
            });

            Console.WriteLine("== 文件传输与路径工具 ==");
            var ft = new VioletToolBox.Mac.Core.FileTransferService(log);
            Check("路径工具", () =>
            {
                var q = VioletToolBox.Mac.Core.FileTransferService.QuoteAndroidShellArgument("/sdcard/My Photos/a'b.txt");
                var p = VioletToolBox.Mac.Core.FileTransferService.ParentRemote("/sdcard/DCIM/Camera/img.jpg");
                var c = VioletToolBox.Mac.Core.FileTransferService.CombineRemote("/sdcard/DCIM/", "img.jpg");
                var ok = VioletToolBox.Mac.Core.FileTransferService.TryParseFileDetail(
                    "test.txt|1767225600|33188|1024", out var item);
                return $"quote={q} parent={p} combine={c} parse={ok}:{(ok ? item.Name : "")}";
            });
            Check("列出 /sdcard/DCIM", () =>
                $"{ft.ListDirectoryAsync("/sdcard/DCIM").GetAwaiter().GetResult().Count} 项");

            Console.WriteLine("== 非 ROOT 设备上的只读降级 ==");
            var vis = new VioletToolBox.Mac.Core.FastbootVisualService(log);
            Check("Root ADB 判定", () =>
            {
                var r = vis.ResolveRootAdbDeviceAsync().GetAwaiter().GetResult();
                return $"Success={r.Success} / {r.Error}";
            });
            Check("ADB 分区列举（无 root 应安全返回空）", () =>
                $"{vis.ReadAdbPartitionsAsync("deadbeef").GetAwaiter().GetResult().Count} 项");
            Check("欧加 ARB 检测（非欧加/无 root 应安全不适用）", () =>
            {
                var of = new VioletToolBox.Mac.Core.OplusFlashService(log);
                return of.DetectDeviceArbAsync().GetAwaiter().GetResult().ToString() ?? "";
            });

            Console.WriteLine("== 在线只读接口 ==");
            Check("ROM 品牌与系列", () =>
            {
                var rom = new VioletToolBox.Mac.Core.RomZoneService(log);
                var brands = VioletToolBox.Mac.Core.RomZoneService.GetBrands(false);
                var series = rom.FetchSeriesAsync("full", "OPPO").GetAwaiter().GetResult();
                return $"品牌 {brands.Count}，OPPO 系列 {series.Count}";
            });
            Check("下载专区清单", () =>
            {
                var dz = new VioletToolBox.Mac.Core.DownloadZoneService(log);
                var total = 0;
                foreach (var cat in VioletToolBox.Mac.Core.DownloadZoneService.Categories)
                    total += dz.FetchAsync(cat).GetAwaiter().GetResult().Count;
                return $"8 类合计 {total} 条";
            });
            return;
        }
        if (args.Length >= 1 && args[0] == "--device-rw-test")
        {
            var log = new Action<string>(s => Console.WriteLine("    " + s));
            var work = Path.Combine(Path.GetTempPath(), "vtb_rw_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            int pass = 0, fail = 0;
            void Check(string name, Func<string> action)
            {
                try
                {
                    var info = action();
                    pass++;
                    Console.WriteLine($"[OK]   {name}: {info}");
                }
                catch (Exception ex)
                {
                    fail++;
                    Console.WriteLine($"[FAIL] {name}: {ex.GetType().Name}: {ex.Message}");
                }
            }
            static void Assert(bool cond, string message)
            {
                if (!cond) throw new InvalidOperationException(message);
            }

            var bak = new VioletToolBox.Mac.Core.BackupAssistantService(log);
            var serial = bak.GetConnectedDeviceIdsAsync().GetAwaiter().GetResult().FirstOrDefault() ?? "";
            Console.WriteLine($"设备：{serial}");
            var ft = new VioletToolBox.Mac.Core.FileTransferService(log);
            var apmRef = (VioletToolBox.Mac.Core.AppManagementService?)null;
            const string testDirName = "__vtb_rw_test__";
            const string downloadDir = "/sdcard/Download";
            var testDir = downloadDir + "/" + testDirName;
            var pushedVideo = downloadDir + "/vtb_scan_test.mp4";

            try
            {
                // 预清理
                ft.DeleteEntriesAsync(new[]
                {
                    new VioletToolBox.Mac.Core.FileTransferService.FileItem(testDirName, testDir, 0, 0, true, 0),
                    new VioletToolBox.Mac.Core.FileTransferService.FileItem("vtb_scan_test.mp4", pushedVideo, 0, 0, false, 0)
                }, false, serial).GetAwaiter().GetResult();

                Console.WriteLine("== 文件传输（/sdcard/Download 临时目录，非 root） ==");
                Check("创建测试目录", () =>
                {
                    var ok = ft.CreateEntryAsync(downloadDir, testDirName, true, false, serial).GetAwaiter().GetResult();
                    Assert(ok, "CreateEntryAsync 返回 false");
                    return testDir;
                });

                var localSrc = Path.Combine(work, "vtb_a.bin");
                var payload = new byte[1024 * 1024];
                new Random(20261230).NextBytes(payload);
                File.WriteAllBytes(localSrc, payload);
                var srcHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(payload));

                Check("传入 1MB 文件", () =>
                {
                    var r = ft.PushFilesAsync(new[] { localSrc }, testDir, false, serial).GetAwaiter().GetResult();
                    Assert(r.Success == 1 && r.Failed == 0, $"成功 {r.Success} 失败 {r.Failed}");
                    return $"成功 {r.Success}";
                });

                Check("列出目录并校验大小", () =>
                {
                    var items = ft.ListDirectoryAsync(testDir, false, serial).GetAwaiter().GetResult();
                    var f = items.FirstOrDefault(x => x.Name == "vtb_a.bin");
                    Assert(f is not null, "未列出 vtb_a.bin，实际：" + string.Join(",", items.Select(x => x.Name)));
                    Assert(f!.Size == 1024 * 1024, $"大小不符：{f.Size}");
                    return $"{items.Count} 项，vtb_a.bin {f.Size} B";
                });

                Check("重命名为 vtb_b.bin", () =>
                {
                    var ok = ft.RenameEntryAsync(testDir + "/vtb_a.bin", "vtb_b.bin", false, serial).GetAwaiter().GetResult();
                    Assert(ok, "RenameEntryAsync 返回 false");
                    var items = ft.ListDirectoryAsync(testDir, false, serial).GetAwaiter().GetResult();
                    Assert(items.Any(x => x.Name == "vtb_b.bin") && items.All(x => x.Name != "vtb_a.bin"), "重命名后目录未生效");
                    return "vtb_a.bin → vtb_b.bin";
                });

                Check("重命名冲突保护（目标已存在应拒绝）", () =>
                {
                    ft.CreateEntryAsync(testDir, "vtb_c.bin", false, false, serial).GetAwaiter().GetResult();
                    var ok = ft.RenameEntryAsync(testDir + "/vtb_b.bin", "vtb_c.bin", false, serial).GetAwaiter().GetResult();
                    var items = ft.ListDirectoryAsync(testDir, false, serial).GetAwaiter().GetResult();
                    Assert(!ok, "目标存在时不应返回成功");
                    Assert(items.Any(x => x.Name == "vtb_b.bin"), "源文件应保持不变");
                    ft.DeleteEntriesAsync(new[] { new VioletToolBox.Mac.Core.FileTransferService.FileItem("vtb_c.bin", testDir + "/vtb_c.bin", 0, 0, false, 0) }, false, serial).GetAwaiter().GetResult();
                    return "正确拒绝并保留源文件";
                });

                Check("传出并校验 SHA256", () =>
                {
                    var items = ft.ListDirectoryAsync(testDir, false, serial).GetAwaiter().GetResult();
                    var target = items.First(x => x.Name == "vtb_b.bin");
                    var outDir = Path.Combine(work, "pull_out");
                    var r = ft.PullFilesAsync(new[] { target }, outDir, false, serial).GetAwaiter().GetResult();
                    Assert(r.Success == 1, $"传出失败：{string.Join(",", r.FailedNames)}");
                    var received = File.ReadAllBytes(Path.Combine(outDir, "vtb_b.bin"));
                    var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(received));
                    Assert(hash == srcHash, $"SHA256 不一致：{hash} != {srcHash}");
                    return $"SHA256 一致 {hash[..16]}…";
                });

                Check("备份助手：备份该项目录文件到本地", () =>
                {
                    var saveDir = Path.Combine(work, "backup_out");
                    var r = bak.BackupFilesAsync(new[] { testDir + "/vtb_b.bin" }, saveDir, serial).GetAwaiter().GetResult();
                    Assert(r.Success == 1 && File.Exists(Path.Combine(saveDir, "vtb_b.bin")), $"失败：{string.Join(",", r.Failed)}");
                    return $"{new FileInfo(Path.Combine(saveDir, "vtb_b.bin")).Length} B";
                });

                Check("删除测试文件", () =>
                {
                    var items = ft.ListDirectoryAsync(testDir, false, serial).GetAwaiter().GetResult();
                    var n = ft.DeleteEntriesAsync(items, false, serial).GetAwaiter().GetResult();
                    Assert(n == items.Count, $"删除 {n}/{items.Count}");
                    var left = ft.ListDirectoryAsync(testDir, false, serial).GetAwaiter().GetResult();
                    Assert(left.Count == 0, "删除后目录非空");
                    return $"已删除 {n} 项";
                });

                Console.WriteLine("== 备份助手：视频扫描（临时放置 1 个 .mp4） ==");
                Check("列出 /sdcard/Download 中的测试视频", () =>
                {
                    var vidPath = Path.Combine(work, "vtb_scan_test.mp4");
                    File.WriteAllBytes(vidPath, new byte[] { 0, 0, 0, 0x18, (byte)'f', (byte)'t', (byte)'y', (byte)'p' });
                    var r = ft.PushFilesAsync(new[] { vidPath }, downloadDir, false, serial).GetAwaiter().GetResult();
                    Assert(r.Success == 1, "推送测试视频失败");
                    var videos = bak.ListVideosAsync(serial).GetAwaiter().GetResult();
                    Assert(videos.Any(v => v.EndsWith("vtb_scan_test.mp4", StringComparison.OrdinalIgnoreCase)), "未扫描到测试视频");
                    return $"扫描到 {videos.Count} 个视频，含 vtb_scan_test.mp4";
                });

                Console.WriteLine("== 应用管理（冻结/解冻可逆验证） ==");
                var apm = new VioletToolBox.Mac.Core.AppManagementService(log);
                apmRef = apm;
                var pmCheck = VioletToolBox.Mac.Core.AutumnBoxToolsService.RunShellAsync(
                    "command -v pm", serial).GetAwaiter().GetResult();
                bool hasPm = pmCheck.Item1 == 0 && !string.IsNullOrWhiteSpace(pmCheck.Item2);
                if (!hasPm)
                {
                    Console.WriteLine("[SKIP] 当前设备模式无 pm（如 Recovery），应用管理冻结/解冻与卸载不可用");
                }
                const string testPkg = "com.miui.calculator";
                var disabledBefore = apm.ListPackagesAsync(VioletToolBox.Mac.Core.AppManagementService.PackageFilter.Disabled, serial).GetAwaiter().GetResult();
                bool wasDisabled = disabledBefore.Any(p => p.Equals(testPkg, StringComparison.OrdinalIgnoreCase));
                if (hasPm) Check($"冻结/解冻 {testPkg}（初始{(wasDisabled ? "已冻结，跳过冻结只测解冻后恢复" : "启用")}）", () =>
                {
                    VioletToolBox.Mac.Core.AppManagementService.BatchResult f;
                    if (!wasDisabled)
                    {
                        f = apm.FreezeAsync(new[] { testPkg }, serial).GetAwaiter().GetResult();
                        Assert(f.Success == 1, $"冻结失败：{string.Join(",", f.FailedPackages)}");
                        var d = apm.ListPackagesAsync(VioletToolBox.Mac.Core.AppManagementService.PackageFilter.Disabled, serial).GetAwaiter().GetResult();
                        Assert(d.Contains(testPkg, StringComparer.OrdinalIgnoreCase), "冻结后未出现在禁用列表");
                    }
                    var u = apm.UnfreezeAsync(new[] { testPkg }, serial).GetAwaiter().GetResult();
                    Assert(u.Success == 1, $"解冻失败：{string.Join(",", u.FailedPackages)}");
                    var d2 = apm.ListPackagesAsync(VioletToolBox.Mac.Core.AppManagementService.PackageFilter.Disabled, serial).GetAwaiter().GetResult();
                    Assert(!d2.Contains(testPkg, StringComparer.OrdinalIgnoreCase), "解冻后仍在禁用列表");
                    return wasDisabled ? "初始已冻结 → 解冻成功（已恢复为启用）" : "冻结成功 → 解冻成功";
                });
                if (hasPm) Check("卸载不存在的包名应安全失败", () =>
                {
                    var r = apm.UninstallAsync(new[] { "com.vtb.nonexistent.pkg" }, false, serial).GetAwaiter().GetResult();
                    Assert(r.Success == 0 && r.Failed == 1, $"预期失败 1，实际成功 {r.Success} 失败 {r.Failed}");
                    return "正确返回失败，无异常";
                });
            }
            finally
            {
                try
                {
                    // 兜底恢复：确保测试应用未被留在冻结状态
                    apmRef?.UnfreezeAsync(new[] { "com.miui.calculator" }, serial).GetAwaiter().GetResult();
                }
                catch { }
                try
                {
                    ft.DeleteEntriesAsync(new[]
                    {
                        new VioletToolBox.Mac.Core.FileTransferService.FileItem(testDirName, testDir, 0, 0, true, 0),
                        new VioletToolBox.Mac.Core.FileTransferService.FileItem("vtb_scan_test.mp4", pushedVideo, 0, 0, false, 0)
                    }, false, serial).GetAwaiter().GetResult();
                }
                catch { }
                try { Directory.Delete(work, true); } catch { }
            }
            Console.WriteLine($"汇总：通过 {pass}，失败 {fail}");
            return;
        }
        if (args.Length >= 1 && args[0] == "--sound-test")
        {
            Console.WriteLine($"提示音开关：{(VioletToolBox.Mac.Core.FeedbackService.SoundEnabled ? "开启" : "关闭")}");
            Console.WriteLine($"桌面通知开关：{(VioletToolBox.Mac.Core.FeedbackService.NotifyEnabled ? "开启" : "关闭")}");
            Console.WriteLine($"音效文件：{VioletToolBox.Mac.Core.FeedbackService.EnsureOkSound() ?? "未提取"}");
            var played = VioletToolBox.Mac.Core.FeedbackService.PlayOk();
            Console.WriteLine($"afplay 播放结果：{(played ? "成功" : "未播放（开关关闭或播放失败）")}");
            return;
        }
        if (args.Length >= 1 && args[0] == "--device-state")
        {
            var snap = VioletToolBox.Mac.Core.DeviceStateMonitor.CaptureAsync().GetAwaiter().GetResult();
            Console.WriteLine($"工具：adb={VioletToolBox.Mac.Core.DeviceInfoService.ResolveAdb() ?? "缺失"} fastboot={VioletToolBox.Mac.Core.DeviceInfoService.ResolveFastboot() ?? "缺失"}");
            Console.WriteLine($"状态栏快照：Mode={snap.ModeLabel} Serial={snap.Serial ?? "(空)"} Signature={snap.Signature}");
            foreach (var e in snap.Entries) Console.WriteLine($"  设备条目：{e.Label} [{e.Source}]");
            var di = new VioletToolBox.Mac.Core.DeviceInfoService(Console.WriteLine);
            foreach (var kv in di.ProbeModesAsync().GetAwaiter().GetResult()) Console.WriteLine($"  模式卡片：{kv.Key}={kv.Value}");
            Console.WriteLine("快捷操作路由：");
            foreach (var action in VioletToolBox.Mac.Core.QuickActionService.All)
            {
                var plan = VioletToolBox.Mac.Core.QuickActionService.Resolve(action, snap, snap.Serial);
                Console.WriteLine($"  {action.Name}：{(plan is null ? "禁用（" + action.RequirementHint + "）" : plan.Tool + " " + string.Join(" ", plan.BuildArguments()))}");
            }
            return;
        }
        if (args.Length >= 1 && args[0] == "--device-fastboot-diag")
        {
            var result = VioletToolBox.Mac.Core.AutumnBoxToolsService.GetFastbootVarsAsync().GetAwaiter().GetResult();
            Console.WriteLine($"读取变量：{result.Vars.Count}，空闲超时截断：{result.TimedOut}");
            Console.WriteLine(VioletToolBox.Mac.Core.AutumnBoxToolsService.BuildFastbootSummary(result));
            return;
        }
        if (args.Length >= 1 && args[0] == "--device-fastboot-test")
        {
            var log = new Action<string>(s => Console.WriteLine("  " + s));
            Console.WriteLine("== 1. 连接模式 ==");
            var dev = new VioletToolBox.Mac.Core.DeviceInfoService(log);
            foreach (var kv in dev.ProbeModesAsync().GetAwaiter().GetResult())
                Console.WriteLine($"  {kv.Key}: {kv.Value}");

            Console.WriteLine("== 2. Fastboot 分区表解析（只读） ==");
            var vis = new VioletToolBox.Mac.Core.FastbootVisualService(log);
            var serials = vis.ListFastbootSerialsAsync().GetAwaiter().GetResult();
            Console.WriteLine($"  序列号：{string.Join(", ", serials)}");
            var rows = vis.ReadFastbootPartitionsAsync(serials.FirstOrDefault() ?? "").GetAwaiter().GetResult();
            Console.WriteLine($"  分区数：{rows.Count}");
            foreach (var r in rows.Take(12)) Console.WriteLine($"    {r.Name,-24} {r.Size,-12} {r.Type}");

            Console.WriteLine("== 3. getvar all 关键变量与双解析器交叉校验 ==");
            var fb = VioletToolBox.Mac.Tools.ToolResolver.FindInPath("fastboot")!;
            var psi = new System.Diagnostics.ProcessStartInfo(fb)
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
            };
            psi.ArgumentList.Add("getvar"); psi.ArgumentList.Add("all");
            using var p = System.Diagnostics.Process.Start(psi)!;
            var raw = p.StandardOutput.ReadToEnd() + "\n" + p.StandardError.ReadToEnd();
            p.WaitForExit();
            foreach (var line in raw.Split('\n'))
                if (System.Text.RegularExpressions.Regex.IsMatch(line, @"^\(bootloader\)\s*(unlocked|current-slot|product|version-bootloader|version-baseband|serialno|partition-num)\s*:", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                    Console.WriteLine("  " + line.Trim());
            var names = VioletToolBox.Mac.Core.OplusFlashService.ParseAvailablePartitionNames(raw);
            Console.WriteLine($"  OplusFlashService 可用分区名：{names.Count}，含 boot_a={names.Contains("boot_a")}，含 super={names.Contains("super")}");
            Console.WriteLine($"  与 FastbootVisualService 交集：{names.Count(n => rows.Any(r => r.Name.Equals(n, StringComparison.OrdinalIgnoreCase)))} / {rows.Count}");
            return;
        }
        if (args.Length >= 1 && args[0] == "--device-system-test")
        {
            var log = new Action<string>(s => Console.WriteLine("  " + s));
            Console.WriteLine("== 1. 系统模式与设备信息 ==");
            var dev = new VioletToolBox.Mac.Core.DeviceInfoService(log);
            var modes = dev.ProbeModesAsync().GetAwaiter().GetResult();
            foreach (var kv in modes) Console.WriteLine($"  {kv.Key}: {kv.Value}");
            var snap = dev.ReadSnapshotAsync().GetAwaiter().GetResult();
            if (snap is null) Console.WriteLine("  未检测到 ADB 设备");
            else Console.WriteLine(VioletToolBox.Mac.Core.DeviceInfoService.BuildReport(snap, modes));

            Console.WriteLine("== 2. 应用管理：包列表分类统计（只读） ==");
            var apm = new VioletToolBox.Mac.Core.AppManagementService(log);
            foreach (var filter in new[]
                     {
                         VioletToolBox.Mac.Core.AppManagementService.PackageFilter.All,
                         VioletToolBox.Mac.Core.AppManagementService.PackageFilter.ThirdParty,
                         VioletToolBox.Mac.Core.AppManagementService.PackageFilter.System,
                         VioletToolBox.Mac.Core.AppManagementService.PackageFilter.Disabled
                     })
            {
                var pkgs = apm.ListPackagesAsync(filter).GetAwaiter().GetResult();
                Console.WriteLine($"  {filter,-10} {pkgs.Count,4} 个，示例：{string.Join(", ", pkgs.Take(4))}");
            }

            Console.WriteLine("== 3. 文件传输：/sdcard 与 /data/local/tmp 目录（只读） ==");
            var ft = new VioletToolBox.Mac.Core.FileTransferService(log);
            foreach (var (path, rootMode) in new[] { ("/sdcard", false), ("/data/local/tmp", true) })
            {
                var items = ft.ListDirectoryAsync(path, rootMode).GetAwaiter().GetResult();
                Console.WriteLine($"  {path}: {items.Count} 项，示例：{string.Join(", ", items.Take(8).Select(x => x.Name))}");
            }

            Console.WriteLine("== 4. 无线调试与解锁状态（只读） ==");
            var adb = VioletToolBox.Mac.Tools.ToolResolver.FindInPath("adb");
            if (adb is not null)
            {
                foreach (var key in new[] { "adb_wifi_enabled", "bootloader_unlocked" })
                {
                    var psi = new System.Diagnostics.ProcessStartInfo(adb)
                    {
                        UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
                    };
                    psi.ArgumentList.Add("shell"); psi.ArgumentList.Add("settings"); psi.ArgumentList.Add("get");
                    psi.ArgumentList.Add("global"); psi.ArgumentList.Add(key);
                    using var p = System.Diagnostics.Process.Start(psi)!;
                    var o = p.StandardOutput.ReadToEnd().Trim();
                    p.WaitForExit();
                    Console.WriteLine($"  settings global {key} = {o}");
                }
            }

            Console.WriteLine("== 5. ADB Root 判定（系统模式预期非 root） ==");
            var vis = new VioletToolBox.Mac.Core.FastbootVisualService(log);
            var root = vis.ResolveRootAdbDeviceAsync().GetAwaiter().GetResult();
            Console.WriteLine($"  Success={root.Success} / Serial={root.Serial} / Error={root.Error}");
            return;
        }
        if (args.Length >= 1 && args[0] == "--device-image-test")
        {
            var log = new Action<string>(s => Console.WriteLine("  " + s));
            var work = Path.Combine(Path.GetTempPath(), "violet_device_image_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            try
            {
                Console.WriteLine("== 1. 真机分区镜像只读回读（4 个分区） ==");
                var vis = new VioletToolBox.Mac.Core.FastbootVisualService(log);
                foreach (var part in new[] { "vbmeta_a", "vbmeta_system_a", "boot_a", "init_boot_a" })
                    vis.ReadPartitionAsync(part, work).GetAwaiter().GetResult();

                Console.WriteLine("== 2. vbmeta 公钥与签名方案判定（真机） ==");
                var patch = new VioletToolBox.Mac.Core.OfflinePatchService(log);
                foreach (var part in new[] { "vbmeta_a", "vbmeta_system_a" })
                {
                    try
                    {
                        var a = patch.AnalyzeVbmeta(Path.Combine(work, part + ".img"));
                        Console.WriteLine($"  {part}: RSA-{a.MainKeyBits} / SHA-256 {a.MainKeySha256} / {a.Scheme}");
                    }
                    catch (Exception ex) { Console.WriteLine($"  {part}: 解析不适用（{ex.Message}）"); }
                }

                Console.WriteLine("== 3. magiskboot 解包真机 boot / init_boot ==");
                var magiskboot = VioletToolBox.Mac.Tools.ToolResolver.FindInPath("magiskboot");
                if (magiskboot is null) Console.WriteLine("  未找到 magiskboot");
                else foreach (var part in new[] { "boot_a", "init_boot_a" })
                {
                    var sub = Path.Combine(work, part);
                    Directory.CreateDirectory(sub);
                    var psi = new System.Diagnostics.ProcessStartInfo(magiskboot, $"unpack -h \"{Path.Combine(work, part + ".img")}\"")
                    {
                        WorkingDirectory = sub,
                        UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
                    };
                    using var p = System.Diagnostics.Process.Start(psi)!;
                    var o = p.StandardOutput.ReadToEnd();
                    var e = p.StandardError.ReadToEnd();
                    p.WaitForExit();
                    Console.WriteLine($"  {part}: exit={p.ExitCode} {(o + " " + e).Trim().Replace('\n', ' ')}");
                    var hdr = Path.Combine(sub, "header");
                    if (File.Exists(hdr))
                        foreach (var line in File.ReadAllLines(hdr).Where(l => l.Contains("kernel_size") || l.Contains("ramdisk_size") || l.Contains("os_version") || l.Contains("header_version") || l.Contains("cmdline")))
                            Console.WriteLine("    " + line.Trim());
                    foreach (var f in new[] { "kernel", "kernel_dtb", "ramdisk.cpio", "vendor_ramdisk" })
                    {
                        var fp = Path.Combine(sub, f);
                        if (File.Exists(fp)) Console.WriteLine($"    {f}: {new FileInfo(fp).Length} B");
                    }
                }

                Console.WriteLine("== 4. 文件传输：拉取只读文件 ==");
                var ft = new VioletToolBox.Mac.Core.FileTransferService(log);
                var pulls = ft.PullFilesAsync(new[]
                {
                    new VioletToolBox.Mac.Core.FileTransferService.FileItem("version", "/proc/version", 0, 0, false, 0),
                    new VioletToolBox.Mac.Core.FileTransferService.FileItem("build.prop", "/vendor/build.prop", 0, 0, false, 0)
                }, Path.Combine(work, "pulled")).GetAwaiter().GetResult();
                Console.WriteLine($"  拉取成功 {pulls.Success} / {pulls.Total}，失败：{string.Join(", ", pulls.FailedNames)}");
                foreach (var f in Directory.EnumerateFiles(Path.Combine(work, "pulled")))
                    Console.WriteLine($"    {Path.GetFileName(f)}: {new FileInfo(f).Length} B");

                Console.WriteLine("== 5. 真机 build.prop 字段汇总交叉验证 ==");
                var propFile = Path.Combine(work, "pulled", "build.prop");
                if (File.Exists(propFile))
                {
                    var bp = new Yu.Modular.Qualcomm.Firehose.Parsers.BuildPropResult();
                    foreach (var raw in File.ReadAllLines(propFile))
                    {
                        var line = raw.Trim();
                        if (line.Length == 0 || line.StartsWith('#')) continue;
                        var idx = line.IndexOf('=');
                        if (idx > 0) bp.Properties[line[..idx].Trim()] = line[(idx + 1)..].Trim();
                    }
                    foreach (var (label, value) in VioletToolBox.Mac.Core.EdlVersionInfoService.FormatSummary(bp))
                        Console.WriteLine($"  {label,-10} {value}");
                }

                Console.WriteLine("== 6. Magisk 脱机修补真机 init_boot_a（仅本地临时目录，不刷设备） ==");
                var magiskApk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    "Downloads", "Magisk-v31.1.apk");
                if (!File.Exists(magiskApk))
                {
                    Console.WriteLine("  未找到 Magisk-v31.1.apk，跳过");
                }
                else
                {
                    var patched = Path.Combine(work, "init_boot_magisk.img");
                    var res = patch.PatchBootWithMagiskAsync(
                        Path.Combine(work, "init_boot_a.img"), magiskApk, patched).GetAwaiter().GetResult();
                    Console.WriteLine("  " + res);
                    Console.WriteLine($"  修补后大小：{new FileInfo(patched).Length} B");
                    var verifyDir = Path.Combine(work, "patched_verify");
                    Directory.CreateDirectory(verifyDir);
                    var psi3 = new System.Diagnostics.ProcessStartInfo(magiskboot!, $"unpack -h \"{patched}\"")
                    {
                        WorkingDirectory = verifyDir,
                        UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
                    };
                    using var p3 = System.Diagnostics.Process.Start(psi3)!;
                    var o3 = p3.StandardOutput.ReadToEnd();
                    var e3 = p3.StandardError.ReadToEnd();
                    p3.WaitForExit();
                    Console.WriteLine($"  修补镜像解包 exit={p3.ExitCode} {(o3 + " " + e3).Trim().Replace('\n', ' ')}");
                    if (File.Exists(Path.Combine(verifyDir, "ramdisk.cpio")))
                    {
                        var cpio = File.ReadAllBytes(Path.Combine(verifyDir, "ramdisk.cpio"));
                        var text = System.Text.Encoding.UTF8.GetString(cpio);
                        Console.WriteLine($"  含 .backup/.magisk：{text.Contains(".backup/.magisk")}，含 magiskinit：{text.Contains("magiskinit")}");
                    }
                }
            }
            finally
            {
                try { Directory.Delete(work, true); } catch { }
            }
            return;
        }
        if (args.Length >= 1 && args[0] == "--download-zone-test")
        {
            var svc = new VioletToolBox.Mac.Core.DownloadZoneService(Console.WriteLine);
            foreach (var cat in VioletToolBox.Mac.Core.DownloadZoneService.Categories)
            {
                var items = svc.FetchAsync(cat).GetAwaiter().GetResult();
                Console.WriteLine($"CATEGORY: {cat.Name} / {items.Count} / downloadable={items.Count(x => x.IsDownloadable)}");
            }
            return;
        }
        if (args.Length == 2 && args[0] == "--erofs-test")
        {
            var bp = VioletToolBox.Mac.Core.EdlVersionInfoService.ReadPhysicalImage(args[1], "vendor");
            Console.WriteLine($"PartitionProps={bp.PartitionProps.Count} Props={bp.Properties.Count} FS={string.Join(",", bp.FileSystems)}");
            foreach (var k in bp.Properties.Keys.Take(15))
                Console.WriteLine($"  {k} = {bp.Properties[k]}");
            foreach (var (label, value) in VioletToolBox.Mac.Core.EdlVersionInfoService.FormatSummary(bp))
                Console.WriteLine($"  {label,-10} {value}");
            return;
        }
        if (args.Length == 4 && args[0] == "--gki-test")
        {
            var svc = new VioletToolBox.Mac.Core.GkiBuildService(Console.WriteLine);
            var r = svc.BuildAsync(new VioletToolBox.Mac.Core.GkiBuildService.GkiOptions(
                args[1], args[2], OutputDir: args[3])).GetAwaiter().GetResult();
            Console.WriteLine($"RESULT: {r.OutputImage}");
            return;
        }
        if (args.Length == 1 && args[0] == "--guard-runtime-test")
        {
            if (!VioletToolBox.Mac.Core.AppGuard.TryAcquireSingleInstance()) throw new InvalidOperationException("单实例锁获取失败");
            var lockFile = System.IO.Path.Combine(VioletToolBox.Mac.Core.AppGuard.ConfigDir, "instance.lock");
            if (VioletToolBox.Mac.Core.AppGuard.LockPid != Environment.ProcessId.ToString())
                throw new InvalidOperationException("锁内 PID 不匹配");
            VioletToolBox.Mac.Core.AppGuard.Release();
            if (System.IO.File.Exists(lockFile)) throw new InvalidOperationException("单实例锁释放失败");
            var adb = VioletToolBox.Mac.Core.DeviceInfoService.ResolveAdb();
            if (adb is not null)
            {
                var psi = new System.Diagnostics.ProcessStartInfo(adb, "devices")
                {
                    UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true
                };
                using var child = System.Diagnostics.Process.Start(psi)!;
                VioletToolBox.Mac.Core.AppGuard.Track(child);
                var seen = VioletToolBox.Mac.Core.AppGuard.ListChildTools().Any(x => x.Pid == child.Id);
                var killed = VioletToolBox.Mac.Core.AppGuard.KillChildProcesses();
                child.WaitForExit(3000);
                Console.WriteLine($"子进程回收实测：可见={seen} 回收数={killed} 已退出={child.HasExited}");
                if (!seen || !child.HasExited) throw new InvalidOperationException("子进程回收自测失败");
            }
            Console.WriteLine("单实例锁与子进程回收运行时自测通过");
            return;
        }
        if (args.Length == 1 && args[0] == "--crash-test")
            _ = Task.Run(async () =>
            {
                await Task.Delay(1500);
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                    throw new InvalidOperationException("崩溃兜底验证异常"));
            });
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}

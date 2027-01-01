# VioletToolBox → Avalonia / Apple Silicon 迁移分析报告

源码根目录：`../VTB-src/VioletToolBox`

## 一、XAML 迁移量

| 文件 | 行数 | Trigger | ControlTemplate | SvgViewbox | HandyControl | DataGrid |
|---|---:|---:|---:|---:|---:|---:|
| `App.xaml` | 14 | 0 | 0 | 0 | 0 | 0 |
| `HorizontalBattery.xaml` | 95 | 0 | 0 | 0 | 0 | 0 |
| `MainWindow.xaml` | 10769 | 100 | 118 | 141 | 46 | 73 |
| `SuperRepair/RepairSuperWindow.xaml` | 222 | 3 | 3 | 0 | 0 | 0 |
| `SuperRepair/SuperSizeMismatchWindow.xaml` | 127 | 2 | 2 | 0 | 0 | 0 |
| `Window1.xaml` | 155 | 2 | 4 | 2 | 0 | 0 |

## 二、C# 文件 Windows 耦合度（按耦合点降序）

| 文件 | 代码行数 | 耦合总数 | Win32 文件对话框 | P/Invoke | WMI / 注册表 | cmd / PowerShell / BAT | 外部 .exe 调用 | WPF 类型引用 |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| `MainWindow.xaml.cs` | 21739 | 538 | 37 | 8 | 0 | 14 | 94 | 385 |
| `oujiaflash.cs` | 11428 | 144 | 7 | 0 | 0 | 0 | 32 | 105 |
| `MainWindow.EdlFlash.cs` | 12801 | 96 | 5 | 0 | 3 | 0 | 19 | 69 |
| `MainWindow.FastbootGpt.cs` | 1177 | 69 | 0 | 0 | 0 | 0 | 1 | 68 |
| `MainWindow.BackupAssistant.cs` | 1762 | 63 | 4 | 0 | 0 | 0 | 1 | 58 |
| `MainWindow.HiddenEnvironment.cs` | 2450 | 52 | 3 | 0 | 0 | 0 | 12 | 37 |
| `MainWindow.ColorOSAssistant.cs` | 630 | 34 | 2 | 0 | 0 | 0 | 0 | 32 |
| `RomDownload.cs` | 4573 | 22 | 1 | 0 | 0 | 1 | 3 | 17 |
| `MainWindow.OnePlusAutoRoot.cs` | 2136 | 21 | 0 | 0 | 0 | 0 | 9 | 12 |
| `Payload_Dumper_C#/MainWindow.xaml.cs` | 669 | 14 | 2 | 0 | 0 | 0 | 0 | 12 |
| `MainWindow.Payload.cs` | 1476 | 12 | 2 | 0 | 0 | 0 | 0 | 10 |
| `MainWindow.EdlFeedback.cs` | 651 | 11 | 0 | 0 | 0 | 0 | 0 | 11 |
| `MainWindow.Localization.cs` | 1621 | 10 | 0 | 0 | 0 | 0 | 0 | 10 |
| `Window1.xaml.cs` | 133 | 8 | 0 | 0 | 0 | 0 | 2 | 6 |
| `HorizontalBattery.xaml.cs` | 295 | 7 | 0 | 0 | 0 | 0 | 0 | 7 |
| `SuperMaker.cs` | 607 | 7 | 0 | 0 | 0 | 0 | 7 | 0 |
| `MainWindow.VioletDownload.cs` | 529 | 6 | 0 | 0 | 0 | 0 | 2 | 4 |
| `Aria2DownloadService.cs` | 369 | 5 | 0 | 0 | 0 | 0 | 5 | 0 |
| `MainWindow.BroadcastNotice.cs` | 259 | 5 | 0 | 0 | 0 | 0 | 0 | 5 |
| `SuperRepair/Services/FastbootService.cs` | 408 | 4 | 0 | 0 | 0 | 0 | 4 | 0 |
| `Payload_Dumper_C#/App.xaml.cs` | 305 | 3 | 0 | 2 | 0 | 0 | 1 | 0 |
| `DowngradeTool.cs` | 1229 | 2 | 0 | 0 | 0 | 0 | 2 | 0 |
| `FilteredOpenFileDialog.cs` | 360 | 2 | 0 | 2 | 0 | 0 | 0 | 0 |
| `MainWindow.SuperRepair.cs` | 207 | 1 | 0 | 0 | 0 | 0 | 0 | 1 |
| `OfpSegmentedSuperMerger.cs` | 826 | 1 | 0 | 1 | 0 | 0 | 0 | 0 |
| `RelayCommand.cs` | 33 | 1 | 0 | 0 | 0 | 0 | 0 | 1 |
| `SuperRepair/RepairSuperWindow.xaml.cs` | 533 | 1 | 0 | 0 | 0 | 0 | 0 | 1 |

## 三、迁移分层建议

1. **直接复用（已完成）**：纯托管核心模块，无 WPF/Win32 依赖。
2. **兼容层适配（进行中）**：`Microsoft.Win32.*` 与 WinForms 对话框（已提供 Avalonia 实现）；`cmd.exe` 转 `ProcessRunner`。
3. **条件编译隔离**：`DllImport`、WMI/注册表（EDL USB 检测、USB 3.0 修复）使用 `#if WINDOWS` 包裹，macOS 侧用 libusb / IOKit 替代。
4. **界面重写**：XAML 中 Trigger/ControlTemplate 需转换为 Avalonia Style Selector；`hc:SideMenu` 与 `svg:SvgViewbox` 需等价控件。
5. **外部工具替换**：`*.exe` 调用统一经 `ToolResolver` 映射到 macOS arm64 原生工具，EDL 的 `QSaharaServer.exe`/`fh_loader.exe` 需替换为跨平台 Sahara/Firehose 实现。

## 四、0.3.0 贴近原版补齐

侧栏已按上游 reorganize 为「主页 / 投屏 / 刷写功能 / 实用功能 / 刷机资源 / 关于」6 组、21 个功能页，并新增/补齐：

| 模块 | 上游来源 | macOS 实现 |
|---|---|---|
| 主页设备信息 | `MainWindow.xaml.cs` 主页 | `Core/DeviceInfoService.cs` + `Views/HomePanel.cs`：getprop、df、meminfo、battery、5 种连接模式（含 ioreg 检测 9008）、无线调试、切换槽位、重启与保存设备信息 |
| EDL 版本信息 | `MainWindow.EdlFlash.cs` + `EdlVersionInfo/` | `Core/EdlVersionInfoService.cs`：复用 EROFS/EXT4/LP metadata/LZ4 解析器；通过 `edl rs` 按需读扇区或解析本地镜像，输出与上游一致的 11 项字段 |
| EDL 扩展操作 | `MainWindow.EdlFlash.cs` | `Core/EdlBackendService.cs` + `Views/EdlPanel.cs`：基带指纹/crypto footer 备份、槽位管理、格式化 LUN、GPT 回写、rawprogram/patch XML 分析、重启与工厂重置、分区保护/跳过数据选项 |
| EDL 动态 Super | `MainWindow.EdlDynamicSuper.cs` + `EdlDynamicSuper/` | `Core/EdlDynamicSuperService.cs`：复用 `DynamicSuperPlanner`/`SuperDefParser`/LpMake，按上游流程经 `edl ws` 逐 extent 直写或导出合并 super.img |
| Super 真死修复 | `MainWindow.SuperRepair.cs` + `RepairSuperWindow.xaml.cs` | `Core/SuperRepairService.cs` + `Views/SuperRepairPanel.cs`：云端售后包目录、`nv_id`/`download_type` 强校验、原厂 LP metadata 匹配、空 Super 生成与回读验证、macOS 原生 fastboot 刷入 |

离线自测共 20 项全部通过（含新增 5 项与导航结构自测）。仍未覆盖：WPF 10,769 行 XAML 中 100+ Trigger / 118 ControlTemplate / 141 SvgViewbox 的逐行视觉还原；高通 USB 3.0 修复（WMI/注册表）；真机 ADB/Fastboot/EDL 链路验证。

## 五、0.4.0 对照官网 violettool.top 补齐

官网 v3.7（2026-10-05，SHA256 `3FA017C4...05403B6`）公布 17 个功能专区 / 120+ 功能、12 种刷写模式与完整更新日志；据此补齐：

| 官网细节 | macOS 实现 |
|---|---|
| 下载专区（云更新高频刷机文件） | `Core/DownloadZoneService.cs` + `Views/DownloadZonePanel.cs`：8 类清单（驱动、ROOT 管理器、Kernel4、一加/欧加/安卓 AK3、实用软件、用户上传），兼容 Gitee raw、JSON/松散 JSON/键值文本，支持断点续传下载与复制链接。已实测 7/8 类在线可解析（安卓 AK3 源站 Gitee 当前返回内容审核提示，属上游同源问题） |
| 欧加线刷 12 模式细节 | `Core/OplusFlashService.cs` + `Views/OplusFlashPanel.cs`：分区表校验（getvar all 比对非逻辑分区）、云端/本地 URL 快捷提取、修复 FastbootD 高通/联发科关键分区预设（9 / 8 个分区）、售后 FB/FBD 模式说明 |
| v3.7 简中/English 切换 | `Core/LocalizationService.cs` + 主窗口右下角切换按钮，覆盖导航分组/功能页/状态栏，偏好持久化到 `~/.daylily-toolbox/lang` |
| 主页交互细节 | 设备检测开关、单击设备信息复制、SELinux 检测、自动切换另一槽位、重启到 Sideload/关机/联想 9008、状态栏「打开终端」「系统信息(USB)」 |

离线自测增至 22 项全部通过；新增 `--download-zone-test` 可实测 8 类云清单。

## 六、0.4.1 真机只读联调（Xiaomi 测试机型 / Skyward Recovery）

连接设备 `deadbeef`（`example-device` / `example-recovery` / Android 16 / BL unlocked / slot A / UFS，处于 Skyward Recovery，shell 原生 root）后，仅执行只读验证（未做任何写入/擦除/刷写/重启），新增 `--device-test` 集成入口，并据此修复多处真实兼容问题：

| 真机暴露的问题 | 修复 |
|---|---|
| `adb devices -l` 状态为 `recovery`，`ParseAdbDevices` / `ListAdbSerialsAsync` / `ResolveRootAdbDeviceAsync` 只认 `device` | 兼容 `device`/`recovery`/`sideload`；Recovery 模式状态栏正确显示，电池/存储显示「不可用 / 未挂载」而非误报 rootfs |
| 恢复模式 shell 已为 `uid=0(root)` 但无 `su` 命令 | `DeviceInfoService` / `FastbootVisualService` / `FileTransferService` 增加原生 root 检测，跳过 `su -c` |
| Skyward Recovery 将 `/system/bin/dd` 替换为自定义 CLI（`dd <COMMAND>`），`toybox dd` 仍支持标准参数 | 块设备读取与 GPT/ARB 链路统一改用 `toybox dd`；GPT 探测恢复为 6 个 LUN / 122 个分区 |
| 上游 `ErofsReader.FindDirEntry` 对内联目录未以 `inlineDataOff` 为起点计算偏移 | 复制为 `Core/ErofsReader.cs` 并修复内联目录寻址，可在真实 EROFS 中定位 `build.prop` inode |

真机只读结果：设备信息/模式检测通过；可视刷写读取 122 个分区、6 个 GPT 磁盘，备份 12 个 GPT 文件并生成 6 个 rawprogram XML；文件传输列举 `/vendor` 17 项；ARB 检测读出高通 A 槽 ARB 1（已熔断）；从真实 super 头部解析出 8 个非空 LP 逻辑分区；EROFS 识别与目录遍历通过（Xiaomi 的 compressed compact `build.prop` 解码仍受上游 `ErofsReader` 压缩索引实现限制）。应用管理 `pm list packages` 在 Recovery 模式不可用，属预期。

## 七、0.4.2 真机镜像与脱机修补联调

新增 `--device-image-test`（仅只读设备、全部输出写本地临时目录并清理），用真机 `vbmeta_a`、`vbmeta_system_a`、`boot_a`、`init_boot_a` 与 `/vendor/build.prop` 交叉验证脱机修补链路，发现并修复一个**危险性正确性问题**：

| 真机暴露的问题 | 修复 |
|---|---|
| `OfflinePatchService.PatchBootWithMagiskAsync` 沿用旧版 Magisk 的 `assets/stub.apk` 注入流程；Magisk v28+ 已移除该文件，提取被静默跳过，且 `magiskboot` 各步骤未检查退出码，导致 `cpio` 报错后仍 `repack` 出与原镜像完全一致的「假成功」镜像 | 按 Magisk v31 官方 `boot_patch.sh` 重写：必需条目 `libmagiskinit.so`/`libmagisk.so`/`libinit-ld.so` 缺失即报错、`assets/stub.apk` 改为可选；`RunMagiskbootCheckedAsync` 严格校验每步 exit code；增加 `cpio test` 原版/已修补/不支持状态判定与备份 SHA1 继承；注入后再次 `cpio test` 确认写入 `.backup/.magisk` 才允许 repack |
| `ScrcpyPanel.RefreshDevicesAsync` 只识别 `device` 状态，Recovery 下不说明原因 | 同时解析 `recovery`/`sideload`/`unauthorized`/`offline` 并给出「该状态不支持投屏」提示，仅将可投屏设备填入序列号 |

真机验证结果（0.4.2 发布包）：
- 4 个分区只读回读成功；`vbmeta_a` 主公钥 RSA-2048 `bb9cd3d3...dcedf62`（小米密钥，上游只内置欧加两把公钥，判定为「未知公钥」属预期）。
- `magiskboot` 正确解包真机 `boot_a`（HEADER_VER 4，kernel raw 36,481,536 B）与 `init_boot_a`（HEADER_VER 4，ramdisk lz4_legacy 2,308,998 B → 4,412,160 B）。
- 用 `~/Downloads/Magisk-v31.1.apk` 脱机修补真机 `init_boot_a` 成功：ramdisk 2,308,998 → 2,587,611 B，解包验证含 `.backup/.magisk` 与 `magiskinit`；全程未触碰设备。
- `FileTransferService.PullFilesAsync` 拉取 `/proc/version` 与真机 `/vendor/build.prop`（17,404 B）成功；`EdlVersionInfoService.FormatSummary` 对真机属性汇总出 Xiaomi / example-recovery / 2026-02-01 / 系统指纹，与设备 `getprop` 一致。
- 真机 `boot_a` 经 GKI 端到端生成 `boot-new.img`（96 MiB），内核 SHA-256 `dd875f16...c15922f` 与源镜像完全一致。
- `aria2c` 断点续传下载 SHA-256 与源站一致；EDL 云端引导 36 项、下载专区 8 类清单复验正常。
- GUI 全部 21 个功能页逐一启动巡检，0 异常。
- `scrcpy 5.0.1 --no-window` 明确报 `Device could not be connected (state=recovery)`，Recovery 模式不支持投屏属预期。

仍未覆盖：WPF 10,769 行 XAML 的逐行视觉还原；高通 USB 3.0 修复（WMI/注册表）；真机刷写/擦除/清数据等不可逆操作未执行。

## 八、0.4.3 系统模式与 Fastboot 模式联调

经用户明确授权后，依次将设备重启进 Android 系统 → Fastboot → Android 系统（仅模式切换，未刷写/擦除/清数据/改分区），新增 `--device-system-test` 与 `--device-fastboot-test`，并修复两处真机兼容问题：

| 真机暴露的问题 | 修复 |
|---|---|
| `DeviceInfoService.ParseStorage` 只认 `/sdcard`、`/storage/emulated/0`、`/mnt/sdcard`，而 Android 16 FUSE 挂载点为 `/storage/emulated`，导致系统模式误报「内部存储：未挂载（恢复模式）」 | 增加 `/storage/emulated` 挂载点识别，并补 FUSE 格式自测；真机显示 `13G / 193G（7%）` |
| `FileTransferService.RunShellAsync` 在 `rootMode=true` 且设备无原生 root 时硬编码 `su -c`，系统模式报 `su: inaccessible or not found` | 先探测 `command -v su`，不存在时降级为普通 Shell 权限并给出日志提示，`/sdcard` 与 `/data/local/tmp` 均正常列举 |

真机验证结果：
- **系统模式**：模式检测正确；设备信息报告完整（Android 16 / BP2A.250605.031.A3 / 安全补丁 2026-08-01 / SELinux Enforcing / 电池 100% / 内部存储 13G/193G / 内存 3.18GB/11.24GB）；应用管理四分类统计 393 个包（第三方 44 / 系统 349 / 已禁用 10）；文件传输列举 `/sdcard` 15 项、`/data/local/tmp` 0 项；无线调试 `adb_wifi_enabled=0`；ADB Root 判定正确返回「未授予 Shell ROOT 权限」。
- **scrcpy 5.0.1**：系统模式下成功推送 server 并识别 `Xiaomi 测试机型 (Android 16)`；`--no-window --record` 端到端录制 223 KB MP4，视频捕获链路通过（Recovery 模式则明确拒绝连接，属预期）。
- **Fastboot 模式**：识别 122 个分区；`unlocked:yes`、`current-slot:a`、`product:example-device`；`FastbootVisualService.ParseFastbootPartitionInfo` 与 `OplusFlashService.ParseAvailablePartitionNames` 双解析器交叉校验 122/122 一致。
- 最终已 `fastboot reboot` 回到 Android 系统并确认 `BOOT_COMPLETED`，设备保持正常可用状态。

## 九、0.4.4 广度审计与缺陷修复

新增 `--device-audit`（全模块真机只读审计）与 `--erofs-test`（本地 EROFS 镜像解析），结合静态审查共发现并修复 9 类问题：

| 发现的问题 | 修复 |
|---|---|
| `BackupAssistantService.ParseContactQueryOutput` 仅按 `, ` 分隔取字段，而真机 `content query --projection display_name:data1` 输出为空格分隔，导致姓名吞入 `data1=...`；含空格姓名亦无法解析 | 改为按所有 `key=` 位置切分值，兼容空格/逗号分隔与含空格姓名，补自测 |
| `LocalizationService.SelfTest` 调用 `Toggle()` 会改写 `~/.daylily-toolbox/lang` 的用户语言偏好 | 改为纯词条表校验，零副作用；补齐 21 条副标题与「原生」英文映射，`MainWindow` 两处页头赋值统一走 `_loc.T` |
| 14 处 `Process` 顺序 `ReadToEndAsync` 读 stdout 再读 stderr，stderr 缓冲写满时可能死锁 | 统一改为 `Task.WhenAll` 并行读取 |
| `OplusFlashService.DetectDeviceArbAsync` 在无 ROOT 系统模式抛 `UnauthorizedAccessException`，面板显示「检测失败」 | 新增 `Platform.Unknown`，返回带明确原因的 `DeviceArbResult`；面板按 `Arb is not null` 区分「检测完成 / 不可用」 |
| `AppManagementService.EnrichWithAaptAsync` 未检查 aapt `ERROR:` 与解析结果，小米 `Settings.apk` 资源表不被旧版 aapt 支持时仍 `enriched++`，虚报成功 | 检查推送与 `ERROR:` 输出，仅在解析出名称或版本时计数；`ParseBadging` 兼容 `application-label-zh-rCN` |
| 应用管理缺少 `aapt-arm-pie`（此前记为需另提供），实际上游源码自带 785 KB ARM PIE 二进制 | 复制为 `Tools/aapt-arm-pie`，加入 `.csproj` 与发布脚本 chmod，真机 3 包解析出 2 包中文名与版本 |
| `MainWindow`「下载专区」副标题仍为旧的断点续传描述，与实际 8 类云清单面板不符 | 更新副标题与英文映射 |
| `ErofsReader.ReadCompressedData` 将 `i_blocks` 全段（含尾部全零填充块）当作单个 LZ4 流，导致真机 EROFS `build.prop` 解码失败/截断 | 按物理块独立解压并跳过全零块；真机 vendor 前 16 MB 镜像从 172 条截断属性提升至 378 条完整属性，正确输出设备/品牌/平台/安全补丁/系统指纹 |
| `EdlVersionInfoService.FormatSummary` 缺少 `ro.product.vendor.device` 与 `ro.vendor.build.date` 候选键 | 补齐候选键 |

审计结果：系统模式 16 项全部 `[OK]`；新增 `--device-audit` 验证联系人、aapt、APK 提取、路径工具、无 ROOT 降级、ROM API 与下载专区 8 类清单（197 条）；22 项离线自测全通过。EROFS 压缩解码目前可解出首个物理簇（约 9.3 KB，覆盖关键版本字段），后续物理簇的完整 compact 索引重组仍为已知边界。

## 十、0.4.5 页面级字体与字重体系

此前 18 个视图中散落 233 处硬编码 `FontSize`（182×12、21×11、17×14、12×13、1×15）与 19 处 `FontWeight`，无法按页面统一调整。现改为**页面级统一下发**：

- 新增 `Views/PageTypography.cs`：`PageFontSpec` 定义页面级正文、卡片标题、辅助日志、对话框、强调文字的字号与字重；`PageTypography.ForPage(pageKey)` 集中配置各页面差异（默认正文 12/Normal、卡片标题 14/SemiBold、辅助 11、对话框 13、强调 13/SemiBold；主页/关于 12.5/15；EDL刷写/离线镜像处理 11.5/10.5）。
- `PageTypography.Apply(ContentArea, spec)` 在每次页面切换时设置页面根容器字体，并生成该页面专属的 4 条层级样式（`.page-card-title` / `.page-caption` / `.page-dialog` / `.page-emphasis`）；页面内控件只通过语义样式类继承，不再各自指定字号与字重。
- 18 个面板与 `MainWindow.Card()` 中 233 处硬编码字号、19 处硬编码字重全部替换为页面级样式类（Avalonia 只读 `Classes` 采用集合初始化器 `Classes = { "..." }`），`Views/*.cs` 已无控件级字号/字重硬编码。
- 自测新增「页面级排版」项；发布包 GUI 实机截图确认卡片标题加粗、正文与按钮继承页面字号、日志区使用辅助字号，21 个功能页启动巡检 0 异常。

## 十一、0.4.6 一级菜单折叠

侧栏 6 个一级分组标题改为可点击折叠/展开：

- `Views/MainWindow.axaml`：一级标题由 `TextBlock` 改为带 `Click="OnGroupHeaderClick"`、`Tag="{Binding Key}"` 的 `Button`，并显示 `▾`（展开）/ `▸`（折叠）指示符。
- `Views/MainWindow.axaml.cs`：`NavItem` 增加 `Group` 字段；`BuildNavItems` 接受 `collapsedGroups`，折叠时仅隐藏该组子项、保留分组标题；`OnGroupHeaderClick` 切换折叠状态并重建导航，若当前页所在组被折叠则自动回退到首个可见功能页并路由内容；折叠偏好持久化到 `~/.daylily-toolbox/collapsed-groups`，语言切换与启动初始化均保持折叠状态。
- 自测新增「一级菜单折叠」断言（折叠「刷写功能」「主页」两组后由 21 页变为 14 页、箭头变为 `▸`）；GUI 实机截图确认折叠组子项隐藏、展开组正常显示，21 个功能页启动巡检 21/21 OK。


## 十二、0.4.7 单条目分组不折叠

仅有 1 个功能页的分组（主页、投屏、关于）没有二级子菜单，折叠没有意义且会与同名子项重复显示两行。现改为：

- `MainWindow.CollapsibleGroups` 明确列出仅 3 个含二级页的分组：刷写功能、实用功能、刷机资源。
- `BuildNavItems` 统一走 `AddGroup`：单条目分组直接生成普通一级菜单项（不再生成可点击分组标题与 `▾/▸` 箭头）；多条目分组保留折叠/展开交互。
- `LoadCollapsedGroups` 过滤旧偏好中的单条目分组名，`OnGroupHeaderClick` 也只响应可折叠分组，避免历史 `collapsed-groups` 配置把「主页/投屏/关于」隐藏。
- 导航结构自测同步更新：断言 3 个可折叠分组、21 个功能页、折叠两组后剩 5 页且单条目页始终可见；GUI 实机截图确认主页/投屏为普通一级菜单项，其余 3 组仍可展开折叠。
## 十三、0.4.8 页面级白色分隔线

按「多用白线条隔离不同块」重构视觉分隔：

- 新增 `Views/PageDecor.cs`：定义页面级白线画刷（卡片线框 `#8CFFFFFF`、块间水平分隔线 `#CCFFFFFF`、输入框/表格柔和白边 `#61FFFFFF`），`PageDecor.Apply(ContentArea)` 在页面控件加入后统一下发 3 条类型化白线样式，并在主内容容器相邻块之间插入 1px 白色水平分隔线；重复调用先移除自身旧分隔线与旧白线样式，与 `PageTypography` 的 4 条页面级字体样式共存。
- 17 个面板与 `MainWindow.Card()` 的卡片边框由暗色 `#2E364B` 统一改为 `PageDecor.CardLineBrush`；`MainWindow.axaml` 侧栏、页头、状态栏分隔线改为 `#66FFFFFF` 白色细线。
- 自测新增「页面级白线」项（分隔线构造、块间插入、重复应用幂等、与字体样式共存）；发布包 GUI 实机截图确认卡片白框、模式网格白框与块间白线清晰，卡片标题字重未受影响；21 个功能页巡检 21/21 OK。
## 十四、0.4.9 页面整洁化

针对「页面太乱」，对布局与视觉体系做收敛：

- `Views/PageDecor.cs` 重写为整洁化引擎：每张功能卡片自动吸收其后的操作控件（输入行、按钮行、网格、表格、进度条，直到下一张卡片 / Tab / 日志框），并重构为「标题+说明 → 1px 淡白线 → 内容」的完整功能卡；页面块间距统一为 12，日志框自动包成独立圆角面板。
- 白线整体弱化并规律化：卡片线框由 55% 白降为 25% 白，卡片内部分隔线与输入框/表格白边降为 18% 白；`MainWindow.axaml` 侧栏/页头/状态栏分隔线降为 15% 白；模式格子改用更淡的白边。去掉线框套线框，避免线过多。
- 移除 7 个面板内部嵌套的 `ScrollViewer`（主页/应用管理/降级助手/下载专区/EDL/文件传输/Super 修复），统一由主窗口 `ContentScroll` 滚动并在切页时复位到顶部，修复顶部卡片被裁切与双层滚动问题。
- `App.axaml` 统一 Button / TextBox / ComboBox 圆角为 6；侧栏折叠指示符改为更清晰的 `▼`（展开）/ `▶`（折叠）。
- 自测更新「页面级整洁化」项（卡片吸收内容、日志独立面板、间距统一、样式共存与幂等）；发布包 GUI 实机截图确认主页与欧加线刷页卡片化后层次清晰；21 个功能页巡检 21/21 OK。
## 十五、0.5.0 侧栏层级与可读性

针对「边栏字太小、标识太小、层级归属不明确」重做侧栏导航视觉：

- 侧栏宽度 236 → 252；标题区「黄花菜工具箱」字号 20 → 22，副标题 11 → 12。
- 一级菜单项（主页/投屏/关于）：字号 13 → 14 SemiBold，图标 13 → 18（Apple Symbols 字体），橙色 `#FFC266` 强调。
- 可折叠分组标题：字号 11 → 14 Bold，折叠箭头 11 → 14，顶部增加淡白分隔线标明新分组开始。
- 分组子项：`NavItem` 新增 `IsSubItem` 与 `ShowHeader/ShowTop/ShowSub` 显示属性；子项字号 13、图标 16，整体缩进 18px 并在左侧加 2px 竖向导引线（`#40FFFFFF`），明确隶属关系。
- `ListBoxItem` 悬停底色 `#232A3B`、选中底色 `#2E3750` 与圆角 6，替换默认 Fluent 高亮。
- 自测新增导航层级断言（3 个一级项、18 个子项、单条目组不产生子项）；发布包实机截图确认层级清晰；21 个功能页巡检 21/21 OK。
## 十六、0.5.1 全局字号放大、侧栏收窄与滚动修复

- 页面级排版（`Views/PageTypography.cs`）整体上调：默认正文 12 → 13.5、卡片标题 14 → 16、辅助 11 → 12.5、对话框/强调 13 → 14.5；主页/关于正文 12.5 → 14、标题 15 → 17；EDL刷写/离线镜像处理正文 11.5 → 13、辅助 10.5 → 12。页头标题 19 → 22、副标题 12 → 13.5，状态栏 11 → 12。
- 侧栏收窄：宽度 252 → 224；子项缩进 18 → 12、内边距 13 → 10、图标 15/20、文字 13.5；一级项与分组标题 15 号；图标随宽度相应收紧，展开/折叠与文字完整显示。
- 修复页面初始滚动异常：日志框 `CaretIndex = int.MaxValue` 在只读状态下会触发 BringIntoView 把页面顶部滚出视口（EDL 页尤为明显）；9 个面板统一改为仅在日志框获得焦点时设置光标。窗口显示后焦点回到侧栏并复位 `ContentScroll` 偏移。
- 自测同步更新页面级排版断言；发布包实机截图确认主页与 EDL 页字号明显增大、侧栏紧凑、EDL 页从顶部完整显示；21 个功能页巡检 21/21 OK。
## 十七、0.5.2 精简全局说明文字

- 31 处卡片说明全部重写：删除纯介绍型/来源/安装指引（如「通过 macOS 原生 adb…无需 Windows 驱动」「复用上游 X 行」「brew install」等），仅保留必要的风险与操作提示（解锁/回锁/格式化清数据、EDL 变砖风险、Super 重构不可逆、降级清数据、ROOT 权限与重启等），13 张卡片说明直接置空。
- `PageDecor.StyleCardTexts` 统一下发：保留的说明降级为淡色小字（`page-caption` 字号 + `#7F8AA3`），空说明自动从卡片移除；`CollectDescendants` 补齐 `Decorator`（Border）子树遍历。
- 自测新增「卡片说明淡色小字 / 空说明移除」断言；发布包截图确认主页、EDL、关于页信息密度明显降低；21 页巡检 21/21 OK。
## 十八、0.5.3 侧栏图标再放大、Recovery 分区容量与真机读写回归

- 侧栏图标整体放大一档并同步加宽图标列：分组标题图标 13→15（列宽 16→18）、一级项 17→20（22→26）、子项 15→18（20→24），避免图标被裁切。
- 修复 Recovery / root shell 下 ADB 分区表容量全部显示 `--`：`FastbootVisualService.ReadAdbPartitionsAsync` 改为先用 `blockdev --getsize64` + `readlink` 输出 `名称 容量 目标` 形式，解析失败再回退 `ls -l`；新增 `ParseAdbPartitionInfo` 容量行解析与自测断言。真机 Recovery 下 122 个分区均显示正确容量（如 boot_a 96.00 MB、abl_a 8.00 MB）。
- 新增 `--device-rw-test` 真机读写回归（测试结束自动清理设备残留）：
  - 文件传输非 root 全流程 8 项通过：创建目录、传入 1 MB、列出校验大小、重命名、重命名冲突保护、传出并核对 SHA256、删除、备份助手拉取；
  - 备份助手视频扫描：向 `/sdcard/Download` 临时放入 .mp4 可被正确识别，随后删除；
  - 应用管理：`com.miui.calculator` 冻结 → 出现在禁用列表 → 解冻 → 恢复启用；卸载不存在包名安全返回失败，进程不抛异常。
- 各模式真机复测（Debug 自测构建）：
  - 系统模式：`--device-system-test`、`--device-audit` 全通过；发现 HyperOS 禁止 shell 冻结系统应用（`Cannot disable system packages`，属系统限制，程序已正确报告失败而非假成功）；`aapt-arm-pie` 对 Settings 等系统 APK 报资源表不兼容时安全跳过，不误报名称；
  - Recovery（Skyward，原生 root）：`--device-test` 122 分区 / 6 个 GPT LUN / 12 个 GPT 文件与 rawprogram XML / super 解析 8 个逻辑分区 / ARB Major 3 Minor 0 已熔断 / EROFS vendor 字段完整 / 欧加 ARB 非欧加安全不适用；`--device-image-test` vbmeta RSA-2048 判定、boot/init_boot 解包、Magisk v31 脱机修补真机 init_boot_a 成功（含 `.backup/.magisk` 与 `magiskinit`）；`--device-audit` 通过；
  - Fastboot：`--device-fastboot-test` 122 分区、`getvar all` 关键变量齐全、两套解析器交集 122/122；
  - scrcpy 5.0.1 推送 server 并启动镜像成功。
## 十九、0.5.4 暖米色晨光主题（仿参考图背景）

- 新增背景图 `Assets/bg-warm-sunlight.jpg`（AI 生成：暖米色木饰面墙 + 斜射窗光，无文字/水印，1920px 宽），以 `AvaloniaResource` 嵌入程序集；窗口底层铺满（`UniformToFill`）并叠 44% 暖米色薄纱保证文字对比度。
- 全局由深色切换为暖米色浅色主题（`RequestedThemeVariant="Light"`）：
  - Fluent 主题强调色资源改为暖赭色 `#A96A2B` 系（复选框、焦点框、选中态不再出现默认蓝色）；
  - 全局样式统一 Button / TextBox / ComboBox / ComboBoxItem / TabItem / CheckBox / RadioButton / DataGrid 的暖色底、边框与文字；
  - 全部面板与主窗口硬编码色板一次性映射：卡片 `#D9FCF6EA` 半透明奶油色、日志 `#F5EBD9`、正文 `#3B2D1F`/`#54432F`、辅助 `#6B5844`/`#87725C`、强调标题 `#A96A2B`、成功状态 `#2E8B57`；侧栏/顶栏/状态栏半透明暖色，可透出底图木纹与光影。
  - `PageDecor` 白线体系改为暖棕线（卡片 30%、内部分隔 20%、表格/输入 25% 暖棕），`PanelBackground` 改为半透明奶油色，保持卡片浮于底图之上。
- 截图核对主页、文件传输、应用管理、降级助手、备份助手等页面：底图在卡片间隙与侧栏透出木纹/窗光，表格、标签、复选框配色统一；离线自测全部通过，发布包 141 MB。
## 二十、0.5.5 主题菜单：亮色 / 暗色 / 跟随系统

- 新增 `Views/AppTheme.cs`：主题模式（`Light` / `Dark` / `System`）与两套调色板：
  - 亮色 = 0.5.4 暖米色晨光主题（57 个窗口/控件语义色 + 22 个面板色映射）；
  - 暗色 = 最初的深色主题（`#14171F`/`#1B1F2A`/`#1C2130`/`#0E1118` 等原色，面板通过亮色→暗色映射表还原）；
  - 跟随系统：按 macOS 外观（`PlatformSettings.GetColorValues().ThemeVariant`）解析，并监听 `ActualThemeVariantChanged` 实时跟随。
  - 偏好持久化到 `~/.daylily-toolbox/theme`（light / dark / system），缺省跟随系统；支持 `VIOLET_THEME` 环境变量临时覆盖（不写偏好）。
- 运行时切换：窗口/侧栏/状态栏/全局控件样式颜色改为 `DynamicResource` 键，由 `AppTheme.ApplyResources` 在切换时刷新；面板代码统一改为 `AppTheme.Brush("亮色值")`，切换后重建当前页面即整体换肤（暗色下隐藏暖色底图，还原纯深色背景）。
- 状态栏新增「主题」菜单（`MenuFlyout`：亮色 / 暗色 / 跟随系统，单选打勾，显示当前模式，中英文同步）。
- 验证：`--selftest` 新增主题自测通过；运行时循环切换 亮 → 暗 → 亮 → 跟随系统 无异常，截图确认暗色为原深色界面、亮色为暖米色界面、跟随系统按当前 macOS 深色外观呈现；偏好写入后重启可正确恢复；发布包 141 MB。
## 二十一、0.5.6 全局文字垂直居中对齐

- 针对「字体没有在 y 轴中间」统一加固垂直居中：
  - `App.axaml` 全局样式为 Button / ComboBox / CheckBox / RadioButton / TabItem / DataGridCell 显式设置 `VerticalContentAlignment="Center"`（保留多行 TextBox 顶部对齐）；
  - `MainWindow.axaml` 为 ListBoxItem、分组标题按钮、一级/子项菜单 StackPanel、页面标题栏 StackPanel 与状态栏全部按钮设置 `VerticalAlignment="Center"` / `VerticalContentAlignment="Center"`。
- 编译、离线自测与亮/暗两套主题截图核对通过，文字相对图标、按钮边框、标题栏与状态栏均严格垂直居中。
## 二十二、0.5.7 侧栏分组标题色块对齐

- 修复「边栏色块偏移（把色块移到刷写功能就明显）」：分组标题原先 `Margin="2,8,2,2" Padding="0,8,0,0"` 加 `Button Padding="6,4"`，上留白 20、下留白 6，且 1px 分隔线画在 Border 上边距内，导致 hover/选中色块（覆盖整个 ListBoxItem）与文字明显错位、分隔线切割色块。
- 改为 `Margin="2,0,2,0" Padding="0,8,0,8"`、`Button Padding="6,6"`：分隔线贴色块顶沿，上下留白对称（上 15 / 下 14 逻辑像素），文字与三角图标在色块中严格垂直居中。
- 编译、离线自测与正式包截图核对通过。
## 二十三、0.5.8 补齐 AutumnBox（秋之盒）实用模块

- 参照 `zsh2401/AutumnBox`（LGPL-3.0，C#/.NET 5/WPF，1915 stars，已归档）扩展实现，新增第 22 个功能页「秋之盒扩展」，归入「实用功能」分组，沿用页面级排版、整洁化引擎与亮/暗双主题。
- 新增 `Core/AutumnBoxToolsService.cs` 与 `Views/AutumnBoxPanel.cs`：
  - 权限激活：10 个 DPM 设备管理员目标（黑域、冰箱、小黑屋、太极、Island、FreezeYou、安全盒、安全盒隐藏版、空气冻结、自定义组件），支持 `dpm set-device-owner` 及 `dpmpro` 回退（嵌入 `Assets/dpmpro.file`，5.7 KB）、可选移除账号/用户、移植错误原因解析器；Greenify 四项免 Root 权限授予；Shizuku / Brevent / 权限狗 / 小黑屋麦克斯韦激活脚本。
  - 系统调校：`wm density` 读取/修改/重置；`adb root` + `disable-verity` 解锁 System 分区（非 BL）；移除设备所有者（修正上游 `rm - rf` 空格 bug）；Fastboot `getvar current-slot` / `--set-active` / `oem lock`（需勾选风险确认）。
- 真机只读回归发现并修复：Android 16 已移除 `dpm get-device-owner`，改用 `dpm list-owners`（返回 `no owners` 时显示「（无）」）。
- 验证：离线自测新增「秋之盒扩展自测」共 26 项全通过；真机系统模式只读验证设备所有者、DPI 440、包检测均正常，Recovery 模式下不可用命令安全失败不崩溃；亮/暗两套主题与两个页签截图核对通过；发布包 0.5.8。
## 二十四、0.5.9 补齐秋之盒剩余资源并修正 DPM 映射

- 修正 0.5.8 遗留的 DPM 映射偏差：`DpmTargets[0]` 原标注「黑域」但包名/组件为 `com.hld.apurikakusu/.receiver.DPMReceiver`（秋之盒 `EBlackHole.cs` 的「黑洞」），改为「黑洞」；黑域仍按上游 `EBreventActivator.cs` 走 `/data/data/me.piebridge.brevent/brevent.sh` 脚本激活，不列入 DPM 目标。自测加入防回归断言。
- 补齐内置二进制资源：复制 `Assets/godpower.apk`（29 KB，秋之盒 `godpower.apk`）并纳入 `Content` 构建项；`ExtractAsset` 统一资源提取，`ExtractDpmProApk` 保持 `.apk` 后缀。
- `AutumnBoxPanel` 新增第三页签「设备与工具」（`VIOLET_AB_TAB=2` 可直接进入），`Card` 支持无说明文字以延续简洁排版，`Btn` 异常输出到当前页日志：
  - 网络调试：`adb tcpip <port>`、读取 wlan0/getprop IP、解析 IPv4、`adb connect` / `adb disconnect`；
  - 账号与用户：`dpm remove-all-accounts` / `dpm remove-all-users`（需勾选风险确认）；
  - 应用与终端：`adb install -r`、截图 `screencap -p` + `adb pull` 并清理远端临时文件、提取 `godpower.apk` 到 Downloads、打开预置 adb 路径的 macOS 终端；
  - 在线资源：秋之盒扩展商店、官网、公告与版本信息读取。
- 修复上游在线接口失效：AutumnBox 源码使用 `http://www.atmb.top/client-api/...`，官网启用 HTTPS 后返回空响应；改为 `https://atmb.top/client-api/...` 并对空响应做降级提示。真机验证实际读到公告「测试广告」与版本 `2020.8.11`。
- 验证：26 项离线自测全通过（新增黑洞映射、IPv4/端点校验、公告与版本解析、godpower 资源）；真机 Android 16 系统模式只读验证通过（设备所有者无、DPI 440、包检测、IP 解析降级、官网接口）；亮/暗主题与新页签截图核对通过；发布包 0.5.9。
## 二十五、0.5.10 借鉴秋之盒的设备状态门禁与统一任务宿主

- 新增 `Core/DeviceStateMonitor.cs`，借鉴 AutumnBox `DeviceState` 位枚举与 `DevicesMonitor`：
  - `DeviceMode` 位标志（Poweron / Recovery / Fastboot / Sideload / Unauthorized / Offline / Edl），`IsAllowed(required, current)` 门禁判定；
  - `CaptureAsync` 并行采集 `adb devices` 与 `fastboot devices`，生成 `DeviceSnapshot` 与变更签名；
  - `DeviceWatcher` 每 1.5 秒轮询，仅在设备集合实际变化时触发 `Changed`，避免高频刷新；
  - 自测覆盖位标志、ADB 多行状态、Fastboot、门禁、模式标签与变更签名。
- `NavItem` 增加 `RequiredMode` 元数据，22 个功能页中 11 个声明适用设备模式；主窗口状态栏显示「模式 · 序列号」，侧栏对不适用项以 0.5 透明度弱化（仍可点击查看离线说明与在线资源），页头在模式不匹配时显示一行提示。菜单结构与折叠规则不变。
- 新增 `Views/PageTaskHost.cs`，借鉴 `ILeafUI` 统一任务宿主：收敛按钮防重入、日志框与时间戳日志、异常输出、Yes/No 确认对话框与一键复制日志；`AutumnBoxPanel` 已全面接入，并新增「复制日志」按钮。
- 验证中发现并修复 `DeviceSnapshot.Signature` 的 `string.Join` 重载误用（原把两个懒枚举当 object 拼接，签名恒为类型名，导致设备变化不触发通知）；`DeviceWatcher._lastSignature` 初值改为 `null`，确保首次无设备状态也能通知。
- 验证：27 项离线自测全通过；真机从离线切至 Recovery 时窗口自动更新为「Recovery · deadbeef」，侧栏系统模式专属项淡化、页头显示「当前为 Recovery；本页主要功能需：系统 / Fastboot」；发布包 0.5.10。

## 二十六、侧栏同级字体颜色统一（0.5.11）

- 问题：0.5.10 的 `UpdateNavAvailability` 按各页 `RequiredMode` 对 `ListBoxItem` 直接设置 `Opacity = 0.5`，同一分组内适用模式不同的项目深浅不一（如「断点续传」比「文件传输」明显更深），且容器透明度在列表复用时可能残留旧值，造成同级文字颜色不统一。
- 修复：移除侧栏单项透明度弱化；同级项目统一使用 `NavTopFg` / `NavSubFg` / `NavGroupFg` 与对应图标色，仅保留选中态背景高亮。设备模式信息仍由状态栏「模式 · 序列号」与页头模式提示承担，`RequiredMode` 元数据与门禁判定保留用于自测与页头提示。
- 验证：编译 0 错误，离线自测全部通过；Recovery 模式（`deadbeef`）下亮色与暗色两套主题截图核对，同级字体与图标颜色一致；发布包 0.5.11。

## 二十七、基础设施加固（0.5.12）

- 借鉴秋之盒的启动与容错设计，新增 `Core/AppGuard.cs`：
  - **单实例检测**：`~/.daylily-toolbox/instance.lock` 独占文件锁 + PID 校验，支持陈旧锁自动清理；已有实例时通过 `open -a "黄花菜工具箱"` 激活窗口（`VIOLET_NO_ACTIVATE=1` 供自动化验证跳过）；仅 GUI 无参启动占位，命令行自测不受影响。
  - **崩溃兜底与日志导出**：`AppDomain.UnhandledException`、`TaskScheduler.UnobservedTaskException` 与 Avalonia `Dispatcher.UIThread.UnhandledException` 统一落盘到 `~/.daylily-toolbox/logs/crash-*.log`，保留最近 10 份；Dispatcher 异常弹窗提示导出，2 秒内同异常去重；状态栏新增「日志」菜单（导出日志 / 打开日志目录），导出包写入 `~/Downloads`。
  - **子进程集中回收**：显式登记长生命周期进程（scrcpy 启动/退出/停止均登记或注销），并在退出时按 BSD `ps -A -o pid= -o ppid= -o comm=` 扫描直接子进程，仅回收白名单工具（adb/fastboot/scrcpy/aria2c/7z/magiskboot/lpmake/ioreg/edl），避免误杀其他进程。
- 验证：27 项离线自测新增「基础设施加固自测」全通过；`--guard-runtime-test` 实测单实例锁 PID 匹配与释放、adb 子进程可见与回收；`--crash-test` 端到端验证异常堆栈落盘、异常窗口弹出与程序继续运行；打包版 0.5.12 双次启动确认不重复创建进程、退出后锁自动释放；亮色状态栏截图核对通过。

## 二十八、多设备选择、设备仪表盘与消息总线（0.5.13）

- **借鉴 AutumnBox `DeviceSelector` 实现多设备选择**：
  - `DeviceStateMonitor` 新增 `DeviceEntry` / `DeviceSnapshot.Entries`（合并 ADB 与 Fastboot 在线设备）、`ResolveSerial` 偏好解析，以及 `~/.daylily-toolbox/selected-device` 持久化；选定设备离线时自动回退首台在线设备。
  - 状态栏「模式 · 序列号」改为透明无边框按钮 + `MenuFlyout`，列出全部在线设备及其状态，提供单选切换与「自动选择首台设备」；外观与字号保持原状。
  - 主页设备下拉框改用全部在线序列号并与全局选择同步；`AutumnBoxPanel.ResolveSerialAsync` 优先使用选定序列号。
- **借鉴 AutumnBox `DeviceDash` 改造主页设备信息区**：
  - 用 `StoragePercent` / `MemoryPercent` 绘制内部存储与运行内存进度条，右侧显示详细容量文本。
  - 用横向/竖向分隔线分区展示品牌型号、设备代号、Android（含 API）、分辨率、序列号、电池、SELinux、模式；`DeviceInfoService.ReadSnapshotAsync` 并行追加 `wm size` 解析为 `display.size`，并纳入设备信息报告。
- **借鉴 AutumnBox `IMessageBus` 解耦内部通知**：新增 `Core/MessageBus.cs`（按主题分发、订阅者异常隔离、退订），设备变更、主题与语言切换统一广播；主页通过订阅 `device.changed` 随热插拔自动刷新。
- 验证：28 项离线自测全通过（新增消息总线自测、多设备合并列表与偏好选择断言）；亮/暗双主题主页截图核对，进度条、分隔线与状态栏按钮布局一致；打包版 0.5.13 自测通过。当前设备物理断开，热插拔真机复验待设备接入后补充。

## 二十九、分级日志、可视化日志窗口与集中设置（0.5.14）

- **借鉴 AutumnBox `LoggingManager` / `VMLog`**：新增 `Core/ToolboxLogger.cs`（Debug / Info / Warn / Error 四级、600 条内存环形缓冲、按天追加 `logs/toolbox-YYYYMMDD.log`、级别与关键字筛选、导出与清空）。采用同步单行追加而非后台线程，避免退出时丢失尾日志；订阅者异常隔离。
- `Views/LogViewerWindow.cs`：独立实时日志查看窗口，支持级别下拉、关键字筛选、刷新、复制、导出、清空与自动追加；状态栏「日志」菜单新增「日志查看器」入口（`VIOLET_OPEN_LOGS=1` 供自动化验证）。
- **借鉴 AutumnBox `VMSettingsDialog` / `ISettings`**：新增 `Views/SettingsWindow.cs` 与 `ISettingsHost` 契约，状态栏新增「设置」按钮（`VIOLET_OPEN_SETTINGS=1`）：
  - 主题（亮色 / 暗色 / 跟随系统）、语言（简中 / English）、侧栏折叠分组（刷写功能 / 实用功能 / 刷机资源）、默认设备（在线设备下拉 + 自动选择）、日志入口集中可视化管理，无需手工编辑配置文件；
  - 与状态栏菜单、设备选择及折叠偏好双向同步，初始化下拉时不误写偏好。
- **接入与修复**：`PageTaskHost.AppendLog` 转发到分级日志（异常按 Error 记录）；`AppGuard` 与 `App.axaml.cs` 的未捕获异常同步写入 Error 并记入崩溃报告；崩溃弹窗改用主题语义色。
- 暗色截图核对发现 `AppTheme.LightToDark` 缺少 `#FBF6EC` 映射，导致设置 / 日志 / 确认 / 异常窗口底色仍为亮米色；补 `["#FBF6EC"] = "#1B1F2A"` 并加入主题自测断言。
- 验证：30 项离线自测全通过（新增分级日志与设置窗口契约）；亮/暗双主题设置窗口与日志窗口截图核对通过；打包版 0.5.14 自测通过。

## 三十、操作反馈与 Fastboot 镜像快捷刷入（0.5.15）

- **借鉴 AutumnBox `ISoundService` / `INotificationManager`**：新增 `Core/FeedbackService.cs`：
  - 操作完成提示音：复制秋之盒 `Assets/ok.wav`（68 KB），经 `afplay` 播放，失败降级系统 `Ping.aiff`；默认关闭以避免打扰，可在设置中开启。
  - macOS 桌面通知：通过 `osascript display notification` 发送，AppleScript 文本严格转义；默认开启，未授权时静默降级并写 Debug 日志。
  - 偏好持久化到 `~/.daylily-toolbox/sound` 与 `~/.daylily-toolbox/notify`，设置窗口新增「反馈」区块（提示音 / 通知开关、测试按钮）。
  - 接入：`PageTaskHost.CreateButton` 成功时播放提示音、异常时发警告通知；`MainWindow.OnDeviceChanged` 首次通知后随设备热插拔广播状态变化。
- **借鉴秋之盒 `EFlashBoot` / `EFlashRecovery`**：`AutumnBoxToolsService` 新增 `ResolveFlashPartition` / `BuildFlashImageArgs` / `BuildBootImageArgs` / `FlashImageAsync` / `BootImageAsync`，自动读取 `fastboot getvar current-slot` 解析 A/B 槽位（非 A/B 退回 `boot` / `recovery`）；`AutumnBoxPanel` 系统调校页新增「Fastboot 镜像刷入」区（选择 .img、刷入 boot、刷入 Recovery、临时启动），需勾选「我已确认镜像与设备匹配」。
- 验证：31 项离线自测全通过（新增操作反馈自测与 Fastboot 镜像命令构造断言）；亮色设置窗口、暗色秋之盒系统调校页截图核对通过；打包版 0.5.15 自测通过。真机当前处于 Recovery，未执行任何分区刷写或临时启动。

## 三十一、Fastboot 只读诊断与文件推送（0.5.16）

- **Fastboot 设备诊断**：`AutumnBoxToolsService` 新增 `GetFastbootVarsAsync` / `ParseFastbootVars` / `FormatFastbootSize` / `BuildFastbootSummary` 与 `--device-fastboot-diag` 命令行入口：
  - 流式逐行读取 `fastboot getvar all`，设置空闲超时（8 秒）与总时长上限（45 秒）；部分高通 bootloader 在遍历末尾分区时停止响应，等待进程自然退出会永久挂起，故超时后终止进程并保留已读取变量。
  - 解析 `(bootloader) key: value`，专门兼容 `partition-size:<name>: <hex>` / `partition-type:<name>: <type>` 这类键本身含冒号的分区变量；摘要输出解锁状态、安全补丁等级、槽位、最大下载尺寸、电池与分区容量排行（自动换算 GiB/MiB）。
  - 「秋之盒扩展 → 系统调校」新增「Fastboot 设备诊断」区：读取 `getvar all`、导出诊断报告（含摘要与原始输出）到「下载」目录。
- **借鉴秋之盒 `EFilePusher`**：新增 `PushFileAsync`，将任意本地文件推送至 `/sdcard/<文件名>`，限制目标目录仅 `/sdcard` 防止路径穿越；「秋之盒扩展 → 设备与工具」新增「推送文件」按钮。
- 验证：离线自测全通过（新增 getvar 含冒号分区键解析、容量格式化、诊断摘要与推送目录校验断言）；修复自测首次捕获的 `partition-size` 键切分错误。0.5.16 GUI 进程启动与日志落盘正常。
- 环境限制：真机处于 Fastboot 时，前序 `getvar all` 被 `head` 截断导致 bootloader USB 事务卡住，`fastboot devices` 仍枚举但命令无响应，已语音提醒重新插拔数据线；真机 `--device-fastboot-diag` 复验待通道恢复后补充。macOS 锁屏状态下 Avalonia Native 渲染定时器报 `-6661`，唤醒屏幕后可正常启动，非应用缺陷。

## 三十二、Fastboot 设备检测失真修复（0.5.17）

- 问题：真机已在 Fastboot（`deadbeef`），工具箱仍显示「未检测到设备 / 无 ADB 设备」。根因有三处：
  1. `DeviceStateMonitor.CaptureAsync` 并行执行 `adb devices` 与 `fastboot devices`，任一命令超时即整体抛 `TimeoutException`，`DeviceWatcher` 静默吞掉后 UI 停留在旧状态「未连接」，不能自恢复；
  2. `DeviceInfoService.ProbeModesAsync` 在 `fastboot devices -l` 成功后还要执行 `getvar is-userspace` 才标记 Fastboot 在线，该命令超时会连带吞掉整个 Fastboot 分支，误报「未连接」；
  3. `HomePanel` 仅通过 `ReadSnapshotAsync` 读取 ADB 快照，Fastboot 下返回 null 时清空设备下拉并显示「未检测到 ADB 设备 / 检测完成 · 无 ADB 设备」。
- 修复：
  - `DeviceInfoService.RunAsync` 引入 `FastbootGate` 串行锁，所有 fastboot 进程（含 `AutumnBoxToolsService.GetFastbootVarsAsync`）统一排队，避免并发 USB 事务导致高通 bootloader 卡死；`CaptureAsync` 对 ADB 与 Fastboot 分别降级，单路超时不再影响另一路。
  - `ProbeModesAsync` 先按 `devices -l` 标记 `Fastboot=已连接（N）`，再以 3 秒短超时尝试 `getvar is-userspace` 仅在返回 `yes` 时切换为 `FastbootD`；超时保留 Fastboot 在线状态。
  - `HomePanel` 在无 ADB 快照但存在 Fastboot 设备时保留下拉设备列表，显示 `Fastboot 已连接 · <序列号>` 并异步补充 product / BL 解锁状态 / 槽位 / 安全补丁等级；「保存设备信息」在 Fastboot 下导出 getvar 诊断报告；主页日志同步接入 `ToolboxLogger`；自动选中设备不再触发二次刷新。
  - 新增 `--device-state` 入口，一次性输出工具路径、状态栏快照、设备条目与模式卡片结果，便于自查。
- 验证：真机 Fastboot 通道恢复后，`--device-state` 输出 `Mode=Fastboot Serial=<已脱敏>`、模式卡片 `Fastboot=已连接`；`--device-fastboot-diag` 完整读取 276 个变量、122 个分区（`product: example-device`、`unlocked: yes`、`current-slot: a`）；GUI 主页日志确认输出「检测到 Fastboot 设备：deadbeef」与「Fastboot=已连接（1）」。

## 三十三、主页快捷操作按设备模式自适应（0.5.18）

- 问题：主页「重启 Recovery」等 10 个快捷按钮全部硬编码 `adb` 命令，设备处于 Fastboot 时点击会执行 `adb reboot recovery` 并报 `error: no devices/emulators found`；同时命令未带 `-s <序列号>`，多设备时可能作用到错误目标。
- 修复：
  - 新增 `Core/QuickActionService.cs`：为 12 个快捷操作定义 ADB / Fastboot 双命令映射（如重启 Recovery 分别为 `reboot recovery` 与 `fastboot reboot recovery`），按设备快照与用户所选序列号解析 `QuickActionPlan`，显式生成 `-s <serial> ...` 参数；目标模式不支持的操作返回 null。
  - `Views/HomePanel.cs`：快捷按钮按解析结果动态启用/禁用，悬浮提示展示当前将执行的完整命令；点击时二次解析避免状态过期；`SwitchOppositeSlotAsync` 一并改为带 `-s` 的 `getvar current-slot` / `set_active`；卡片说明更新为「按钮按当前设备模式自动选用 ADB / Fastboot 命令」。
  - `--device-state` 增加只读「快捷操作路由」输出，便于核对每个按钮在当前模式下的命令或禁用原因。
- 验证：离线自测 32/32 通过（新增 ADB/Fastboot 双模式映射、多设备序列号定向与不可用门禁断言）；真机 Fastboot 下 `--device-state` 显示重启系统/Bootloader/FastbootD/Recovery/9008/Sideload 均路由到 `fastboot -s <序列号> ...`，无线调试与关机禁用并提示「需 ADB 模式」，槽位切换与联想 9008 映射到对应 fastboot 命令。

## 三十四、操作提示音覆盖面修复（0.5.19）

- 问题：0.5.15 引入的 `FeedbackService` 只接在 `PageTaskHost.CreateButton`（仅「秋之盒扩展」页使用），主页及其他 12 个功能页均使用各自的本地 `Btn` 助手，成功操作不会触发 `ok.wav`；主页 `RunQuickAsync` 也未区分退出码。
- 修复：
  - `Views/HomePanel.cs`：快捷操作与自动切槽按退出码反馈，`ExitCode == 0` 播放完成提示音，否则发送失败警告；不支持的操作给出警告。刷新设备不发声。
  - 其余本地按钮助手（`BasicFlashPanel`、`VisualFlashPanel`、`OplusFlashPanel`、`OfflinePatchPanel`、`AppManagementPanel`、`BackupRomPanel`、`ModuleZonePanel`、`ResumableDownloadPanel`、`FileTransferPanel`、`EdlPanel`、`DowngradePanel`）统一在动作成功完成时调用 `FeedbackService.Complete()`，异常时调用 `FeedbackService.Warn(...)`，与 `PageTaskHost` 行为一致。
  - 新增 `--sound-test`：输出提示音/通知开关、音效文件路径与 `afplay` 播放结果，便于定位系统音量或资源问题。
- 验证：`--sound-test` 输出「提示音开关：开启 / 音效文件：~/.daylily-toolbox/ok.wav / afplay 播放结果：成功」；32 项离线自测全通过。注意系统输出音量当时为 6/100，需适当调高才能听清。

## 三十五、全量静态排查与正确性加固（0.5.20）

- 排查范围：核心服务 30 个、视图 22 个及进程执行层；无真机在线，采用静态审查 + 离线自测 + 打包版入口验证。
- 高优先级修复：
  1. `Core/SuperRepairService.cs`：`MacFastbootService.ParseGetvar` 原正则未匹配 `getvar all` 的 `(bootloader)` 前缀，且 `partition-size:super` 含冒号无法按 `key:` 拆分，导致 preflight 的 product / current-slot / unlocked / is-userspace / super 容量全部读空；现已兼容前缀与含冒号键，`enforceSuperSize` 下缺失 super 容量直接中止，不再静默跳过校验；`RunAsync` 纳入 `FastbootGate` 并区分外部取消与超时。
  2. `Views/MainWindow.axaml.cs`：`Log` 原实现向 `ContentArea` 内所有 `TextBox` 追加文本，导致自定义命令、路径、分区名等输入框被日志覆盖；现仅为 `Tag="log"` 的只读日志框追加，并同步写入 `ToolboxLogger`。`BuildAvbPanel` 补齐 AVB0 头长度校验；`RunTool` 经 `ToolResolver` 解析并纳入 `FastbootGate`；`ActionRow` 异常补发告警通知；「关于」页验证边界文案更新。
  3. `Views/HomePanel.cs`：`RefreshAsync` 的 Fastboot 分支提前 `return`，跳过 `UpdateQuickActions()` 与完成日志，导致快捷按钮未随模式禁用/更新悬浮命令；现补上，且多 Fastboot 设备时摘要读取当前选中项。
  4. `Views/MainWindow.axaml.cs`：状态栏设备菜单切换后未更新单选标记、未广播 `DeviceChanged`，其他页面不会同步；现按当前偏好重算选中项、显示选中设备自身模式并广播；`ApplyLanguage` 抑制导航重建时的重复 `SelectPage`；关闭窗口时退订静态事件。
  5. `Core/DeviceInfoService.cs`：`RunAsync` 将外部取消误报为超时，且 stdout/stderr 无锁共享 `StringBuilder`；现分别处理并加锁，`FastbootGate` 公开供各模块复用。
  6. `Core/AutumnBoxToolsService.cs`：`GetFastbootVarsAsync` 在取消/异常时未终止 fastboot 子进程，残留进程会占用 USB 并锁死串行门禁；现补 kill。`OpenTerminalAsync` 生成的 `.command` 缺少执行权限，现设置用户可执行并改用 `ArgumentList` 启动。
  7. `Core/BasicFlashService.cs`：`RunAsync` 原不检查退出码且绕过 `FastbootGate`，失败仍播成功音效；`FormatDeviceAsync` 用 `ContinueWith` 忽略首步失败；`FastbootGetVarAllAsync` 同步读取 `getvar all` 易在高通 bootloader 末尾挂死。现按退出码/`FAILED` 抛错、串行化、顺序擦除并在首步失败时中止、getvar all 改为流式读取。
  8. `Core/OplusFlashService.cs`：`RunFastbootAsync` 成功判定补充 `ExitCode == 0` 并纳入 `FastbootGate`。
  9. `Core/FeedbackService.cs`：新增 `LooksLikeFailure` / `Finish`；`PageTaskHost.CreateButton`、`BasicFlashPanel.ActionBtn`、`OfflinePatchPanel.ActionBtn` 在返回失败文本时只告警不播完成音效；`afplay`/`osascript` 改用 `ArgumentList` 避免特殊字符解析。
  10. `Core/ToolboxLogger.cs`：环形缓冲入队与计数在同一锁内串行，修复并发计数漂移；`Clear` 隔离订阅者异常。`Tools/ProcessRunner.cs`：`onOutput` 与 `ReadToEndAsync` 不再并发读同一标准输出流。`Core/AppGuard.cs`：子进程白名单支持带空格的引号路径。`Views/LogViewerWindow.cs`：关闭时退订主题静态事件。
- 验证：离线自测 34/34 通过（新增 `MacFastbootService.SelfTest`、`ProcessRunner` onOutput 自测及 `AppGuard`/`FeedbackService` 扩展断言）；打包版 `--device-state` 与 `--sound-test` 正常，版本号 `CFBundleVersion=0.5.20`。本轮未连接真机，未执行任何刷写或重启操作。

## 三十六、macOS arm64 自包含工具链与 GitHub 发布（0.5.20 修订）

- 目标：让「Mac 也能刷机」开箱即用，不依赖 `brew install android-platform-tools`。
- 工具链：`toolchain/` 收集自本机 Homebrew 的 arm64 原生二进制——`adb`/`fastboot` 37.0.1（Google 原始签名）、`7z` 26.06 + `7z.so`、`aria2c` 1.37.0、`scrcpy` 5.0.1 + `scrcpy-server`，以及递归收集的 21 个动态依赖库。
- 重定位：以 `install_name_tool -id/-change` 将 `/opt/homebrew/...` 依赖统一改为 `@loader_path/../lib/<name>`，移除指向 Homebrew 的 `LC_RPATH`，对全部修改过的 Mach-O 重新 ad-hoc 签名；保留 `adb`/`fastboot` 的 Google 签名。隔离环境（`env -i PATH=/usr/bin:/bin`）下逐个执行 `--version` / `7z i` 验证通过。
- 集成：`scripts/build-mac.sh` 自动将 `toolchain/bin/*`、`lib/`、`share/` 拷入 `.app/Contents/MacOS/`；`ToolResolver.FindInPath` 将 `AppContext.BaseDirectory` 置于 `/opt/homebrew/bin` 之前，确保无 Homebrew 环境仍优先解析内嵌工具。App 体积由 141 MB 增至 209 MB。
- 辅助脚本：`toolchain/scripts/install.sh`（复制工具链并在 `~/.local/bin` 创建 wrapper，不覆盖已有文件）、`toolchain/scripts/setup-edl.sh`（准备 `~/.edl-venv` 与 bkerler/edl）、`toolchain/MANIFEST.sha256`（31 项校验）。
- 发布：公开仓库 `yehua123-oos/daylily-toolbox-mac`，Release v0.5.20 附 DMG / ZIP / 工具链 tar.gz。离线自测 34/34、隔离环境 `--device-state`（工具路径指向 App 内嵌目录）通过；DMG 校验 VALID。

## 三十七、公开发布数据脱敏

- 文本：将 README、本迁移报告、发布说明与离线自测样例中的真机序列号、机型与代号统一替换为示例值（`deadbeef` / `example-device`），历史提交一并重建，不再保留真机标识。
- 二进制：`dotnet publish` 增加 `-p:Deterministic=true -p:DebugType=none -p:DebugSymbols=false -p:PathMap="$(pwd)=/src"`，不再向 `VioletToolBox.dll` 写入本机 PDB 路径；`ksud` 内 141 处 Rust 编译源路径以等长替换改为通用路径并重新 ad-hoc 签名。
- 验证：重建后的 `.app` 全文件扫描无本机用户目录绝对路径、无原真机序列号、无 `.pdb`；离线自测 34/34 通过，DMG 校验 VALID。

## 三十八、应用本体深度纠 bug（0.5.21）

本轮仅针对 `黄花菜工具箱.app` 运行与功能逻辑，不涉及发布流程。共修复 10 项确认缺陷：

1. **可视化刷写页刷入/擦除失败仍报成功**（`Core/FastbootVisualService.cs`）：`WritePartitionAsync`、`ErasePartitionAsync` 忽略 fastboot/adb 退出码与 `FAILED`/`error:` 输出。现统一经 `RunShellWithResultAsync` 返回退出码，写操作按退出码与输出判定并在失败时抛异常；ADB 写入改为推送校验 + `finally` 清理临时镜像。
2. **可视化刷写页 `getvar all` 无空闲超时**（同上）：改用 `AutumnBoxToolsService.GetFastbootVarsAsync` 的流式空闲超时读取，规避高通 bootloader 末尾不返回 EOF 的挂死。
3. **fastboot 并发与残留进程**（`Core/FastbootVisualService.cs`、`Core/OplusFlashService.cs`）：可视化刷写页所有 fastboot 调用纳入 `FastbootGate`，两处在取消/异常时补杀 fastboot 子进程树，避免占用 USB 并锁死串行门禁；欧加线刷的平台检测同样改用空闲超时版 `getvar all`。
4. **EDL 分区表 Active 列判定错误**（`Core/EdlBackendService.cs`）：旧逻辑 `(Flags >> 320) & 1` 在 C# 中实际取 bit 0，与 bkerler/edl `AB_FLAG_OFFSET=6`、`AB_PARTITION_ATTR_SLOT_ACTIVE=1<<2`（bit 50）不符。现与上游对齐并加入自测。
5. **文件传输页个别无权限项导致整页空白**（`Core/FileTransferService.cs`）：`find` 对受限项写 stderr 但返回 0 时旧逻辑判整页失败；现仅 `ExitCode != 0` 判失败，stderr 作为非致命警告记录。
6. **GKI 制作指定压缩内核名时跳过解压**（`Core/GkiBuildService.cs`）：旧逻辑按文件名相等直接复制 `Image.gz` 作为 kernel；现按 gzip/lz4/xz/bzip2/lzma/zstd 魔数判定是否调用 `magiskboot decompress`。
7. **隐藏 ROOT / 模块安装路径含空格失败**（`Core/ModuleZoneService.cs`）：模块 zip 临时路径改为固定无空格名称，完整性校验与模块安装路径使用 Android shell 引用。
8. **联系人 VCF 导出未转义特殊字符**（`Core/BackupAssistantService.cs`）：姓名中的逗号、分号、换行按 vCard 3.0 规则转义。
9. **下载专区空目录导致空引用**（`Views/DownloadZonePanel.cs`）：输入框留空时 `Directory.CreateDirectory("")` 或回读 `_dir.Text!.Trim()` 抛异常；现填充默认下载目录并写回输入框。
10. **反馈覆盖与空输入框防护**（`Views/AutoRootPanel.cs`、`SuperRepairPanel.cs`、`DownloadZonePanel.cs`、`MainWindow.axaml.cs`）：补齐三个长任务页的成功/失败提示音与通知，并将 OFP/Payload 输入框强制解包改为安全空值处理。

验证：打包版 `--selftest` 34/34 通过，隔离环境 `--device-state` 正确识别 Recovery 设备与工具路径，`--sound-test` 正常；GUI 启动日志记录 0.5.21，无新增崩溃报告；App 全文件脱敏扫描零命中。

## 三十九、GUI 全页面实测与布局/功能纠 bug（0.5.22–0.5.26）

在辅助功能与屏幕录制权限就绪后，对打包版 `.app` 进行了 22 个导航页、3 个折叠分组、主题/设置/日志/语言菜单的图形界面巡检与非破坏性交互测试，共确认并修复 8 项缺陷：

1. **内嵌工具链动态库路径与运行环境**（0.5.22）：`scripts/build-mac.sh` 将 `lib/`、`share/` 放到 `Contents/MacOS/` 下，而重定位后的 dylib 依赖 `@loader_path/../lib`，导致 scrcpy / aria2c / 7z 启动失败；现放到 `Contents/` 并在构建末尾逐个执行 5/5 启动自检。`ScrcpyPanel` 启动前注入 `ADB` 环境变量指向内嵌 adb；Skyward Recovery 下删除/建目录改用 `toybox`。
2. **下载专区清单永远为空**（0.5.23，`Views/DownloadZonePanel.cs`）：`DataGrid.ItemsSource` 绑定普通 `List<T>`，增删行不会触发集合变更通知，状态显示「显示 6/6 条」而表格 0 行；现改为 `ObservableCollection<FileItem>`，筛选与刷新均可实时同步。
3. **Payload 页停留在迁移占位**（0.5.23，新增 `Views/PayloadPanel.cs`、`MainWindow.axaml.cs`）：22 个导航项中唯一落到 `BuildPendingPanel` 的页面，标称「原生」却显示「迁移中：Payload」。现实现原生面板，复用上游 `Payload_Dumper_C_.Core.PayloadProcessing`，支持 OTA ZIP / payload.bin / HTTP(S) 直链的分区表读取、按分区勾选、多线程提取、进度与取消。
4. **「浏览…」按钮遮挡输入框文本**（0.5.23–0.5.24，`MainWindow.axaml.cs`、`OfflinePatchPanel.cs`、`AutoRootPanel.cs`）：三处 `Grid("*,Auto")` 未设置 `Grid.Column`，按钮与 TextBox 同处第 0 列，覆盖占位文字左半段（如 `vbmeta.img` 仅露出 `…eta.img`）。现显式分列并设置 `ColumnSpacing=6`。
5. **状态栏左右分组贴连**（0.5.23，`MainWindow.axaml`）：`DockPanel` 左右 StackPanel 之间无间距，窄窗口下「Recovery · <序列号>工具链：」贴在一起；现左侧增加 18px 外边距。
6. **英文界面语言按钮被挤出窗口**（0.5.25，`MainWindow.axaml`）：英文文案变长后右侧 StackPanel 超出 1280px 视口，「EN / 中」完全不可见，切到英文后无法切回。现将 `LangButton` 移至左侧 StackPanel，右侧间距收紧至 6px，`ToolStatus` 限宽 400px + 省略号，确保所有操作按钮始终可达。
7. **英文状态栏残留中文文案**（0.5.26，`Core/LocalizationService.cs`、`MainWindow.axaml.cs`）：`LogButton` 缺「日志」词条，`CheckToolchain` 硬编码「工具链：」且切换语言不刷新。现补齐 `["日志"]="Logs"`、`["未检测到外部工具"]="No external tools found"`，抽出 `UpdateToolStatusText()` 并在 `ApplyLanguage` 中调用。
8. **Payload 占位与 UI 回归验证**：以最小合法 `payload.bin` 端到端验证新面板，读取出 `boot_a`（4.0 KB）并成功导出 4096 字节 `boot_a.img`；下载专区 6/6 行及「驱动」筛选 5/6 行一致；亮/暗/跟随系统主题、设置窗口、日志查看器、主页刷新设备与保存设备信息、中英来回切换均正常。

验证：0.5.26 打包版 `--selftest` 34/34 通过，内嵌工具链 5/5 启动自检通过，启动日志 `黄花菜工具箱 0.5.26 启动 · 主题 Light · 语言 zh`；全程未执行破坏性刷写、擦除、清数据、DPM 激活或 OEM 锁操作。已知边界：短时间内反复杀进程并重启时，Avalonia.Native 偶发 `RenderTimer -6661`，正常启动未复现。

## 四十、导航项「秋之盒扩展」更名为「拓展」（0.5.27）

按用户要求将「实用功能」分组内的「秋之盒扩展」更名为「拓展」，并同步全部关联标识：

- `Views/MainWindow.axaml.cs`：导航项名称、分组列表、`case` 页面路由三处统一改为「拓展」；副标题「（移植自 zsh2401/AutumnBox）」作为来源说明保留。
- `Core/LocalizationService.cs`：英文映射由 `AutumnBox Modules` 改为 `Extensions`，自测词条清单同步；顺带修正该项副标题的英文映射 key 与导航定义不一致的问题，英文下副标题现可正确翻译为 `DPM, wireless debugging, DPI, Fastboot & online resources (ported from zsh2401/AutumnBox)`。
- `Core/AutumnBoxToolsService.cs`：自测返回文案改为「拓展模块自测通过」。
- 页面内部的功能按钮（扩展商店、秋之盒官网、检查秋之盒版本等）保持原样，仅改导航与页面名称。

验证：0.5.27 打包版 `--selftest` 34/34 通过，内嵌工具链 5/5 启动自检通过；GUI 核验中文侧栏/标题为「拓展」，英文为「Extensions」且副标题同步英文，三个页签渲染正常，切回中文恢复；源码不再出现「秋之盒扩展」旧名。已随 v0.5.27 同步至公开 GitHub 仓库与 Release。

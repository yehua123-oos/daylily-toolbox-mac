# 黄花菜工具箱 · macOS Apple Silicon 版

> **Mac 也能刷机。** 不需要 Windows、不需要虚拟机、不需要转接兼容层——Apple Silicon（M1/M2/M3/M4）原生 `arm64` 运行，直接通过 USB 驱动 ADB / Fastboot / EDL 9008，给安卓设备刷分区、刷线刷包、救砖、解包修补镜像。

| 项目 | 说明 |
|---|---|
| 当前版本 | **0.5.27** |
| 支持平台 | macOS 12.0+ · **Apple Silicon（arm64）** |
| 安装包 | `.dmg` / `.zip`（自带 `黄花菜工具箱.app` **与完整 arm64 刷机工具链**，约 196 MB） |
| 许可证 | GPL-3.0（继承自上游 [Smart-Paocai/VioletToolBox](https://github.com/Smart-Paocai/VioletToolBox)） |
| 上游基线 | VioletToolBox v3.6.0 纯托管核心，界面使用 Avalonia 11 重写 |

---

## 下载安装

前往 [Releases](https://github.com/yehua123-oos/daylily-toolbox-mac/releases/latest) 下载 `DaylilyToolbox-0.5.27-macos-arm64.dmg`（或 `.zip`）：

1. 打开 DMG，把 **黄花菜工具箱.app** 拖入「应用程序」；ZIP 则解压后拖入。
2. 首次打开若提示「无法打开，因为来自身份不明的开发者」（未做 Apple 签名/公证），在「访达」中**右键点按 App → 打开**，或执行：

   ```bash
   xattr -cr "/Applications/黄花菜工具箱.app"
   open "/Applications/黄花菜工具箱.app"
   ```

3. **无需 `brew install`**：`adb`、`fastboot`、`7z`、`aria2c`、`scrcpy` 及其 21 个 arm64 动态库已内嵌在 App 中，开箱即刷。若需要单独的命令行工具链，可下载 Release 中的 `DaylilyToolchain-0.5.27-macos-arm64.tar.gz` 并执行 `toolchain/scripts/install.sh`（详见 [toolchain/README.md](toolchain/README.md)）。

4. EDL 9008（高通救砖）需要 Python 环境，可运行 `toolchain/scripts/setup-edl.sh`，或手动执行：

   ```bash
   python3 -m venv ~/.edl-venv
   ~/.edl-venv/bin/pip install -U edl
   ```

可以在「关于」页查看工具链自检结果，或用命令行诊断：

```bash
"/Applications/黄花菜工具箱.app/Contents/MacOS/VioletToolBox" --device-state
"/Applications/黄花菜工具箱.app/Contents/MacOS/VioletToolBox" --selftest
```

---

## 为什么 Mac 能刷机

这不是一个「只能看设备信息」的壳，而是把上游 Windows 刷机工具链完整迁到 macOS arm64：

1. **原生 arm64 二进制 + 自包含工具链**：应用本身以 `osx-arm64` 自包含发布；`adb`、`fastboot`（Google 37.0.1 原始签名）、`7z`、`aria2c`、`scrcpy` 及 21 个重定位后的依赖库随 App 一并分发，`magiskboot`、`kptools`、`ksud`、`akpimg`、`fkpimg`、`aapt-arm-pie` 与 LKM 内核模块亦为 Apple Silicon 原生编译，全程不走 Rosetta、不依赖 Homebrew。
2. **统一外部工具解析与串行门禁**：`ToolResolver` 将上游 `adb.exe` / `fastboot.exe` / `7z.exe` 等映射至 macOS 原生命令；所有 Fastboot 进程经 `FastbootGate` 串行排队，规避高通 bootloader 并发 USB 事务卡死。
3. **ADB / Fastboot / EDL 三通道**：主页快捷操作按设备当前模式自动路由（Fastboot 下不再误发 `adb` 命令），并显式带 `-s <序列号>` 定向到所选设备。
4. **真机链路已验证**：在某 Xiaomi 测试机型（代号 `example-device` / SM8635，序列号已脱敏，Android 16，BL 已解锁）上完成 Fastboot 诊断：一次读取 **276 个 getvar 变量、122 个分区**（`product: example-device`、`unlocked: yes`、`current-slot: a`），并执行 `fastboot -s <序列号> reboot recovery` 返回 `OKAY` / 退出码 0。离线自测 **34/34 通过**。

---

## 功能清单

### 刷写功能

| 模块 | 能力 |
|---|---|
| **基本刷入** | `boot` / `init_boot` 刷入、BL 解锁与回锁、格式化、ADB 快捷指令、OCDT 分析 |
| **可视刷写** | ADB / Fastboot 分区表读写擦、GPT 备份与 `rawprogram` XML 生成 |
| **欧加线刷** | Payload 解包，普通 / 仅 FastbootD / 强力 / AB 线刷（含 Super 重构）、ARB 检测 |
| **EDL刷写** | `bkerler/edl` + libusb：GPT 读写、版本信息、动态 Super、基带指纹、QFIL |
| **降级助手** | ColorOS DUID 认证、降级包查询与 aria2c 多线程下载 |
| **Super 真死修复** | 云端售后包 `nv_id` 校验、原厂 LP metadata、空 Super 生成校验与 Fastboot 刷入 |

### 实用功能

模块专区（批量刷模块 / 隐藏 ROOT 环境）、断点续传、文件传输、脱机修补（vbmeta 分析 / AVB 重签 / Magisk 脱机修补 / GKI 镜像制作）、应用管理、安卓通用（OFP/OPS 解包、Super 合并）、Payload（全量包 ZIP / payload.bin 原生分区提取）、备份助手、一键 Root（KernelSU / APatch / SukiSU LKM）、离线镜像处理、下载专区、Rom专区、拓展（DPM 授权、DPI、Fastboot 诊断、文件推送）。

### 界面与体验

- 暗色 / 亮色 / 跟随系统三套主题，页面级字体规范，可折叠侧栏分组，中英双语。
- 集中设置、分级日志与实时日志窗口、操作完成提示音与桌面通知。
- 多设备下拉选择、热插拔监视、状态门禁与安全提示。

详见 [迁移与修复报告](MIGRATION_REPORT.md)（含 40 节逐版本记录）与 [Mac 刷机实操指南](docs/MAC-FLASH-GUIDE.md)。

---

## 真机验证范围与风险提示

**已验证**：Fastboot 设备枚举与 `getvar all` 全量诊断、模式自适应重启（Recovery / Bootloader / FastbootD / 9008 / Sideload）、ADB 设备信息读取、离线镜像解析、34 项离线自测。

**未做破坏性实刷**：未执行分区镜像刷入、`erase`、清数据、DPM 激活、`disable-verity`、移除设备所有者或 OEM 回锁。这类操作在不同机型/版本上差异很大，请自行核对分区名与镜像匹配性并提前备份。

**刷机有风险，变砖与数据丢失由操作者自行承担。** 请确认设备型号、BL 解锁状态、槽位与镜像一致，保持 USB 连接稳定（优先主板直连 USB 口，避免使用无供电 Hub）。

---

## 从源码构建

需要 .NET 8 SDK（含 `osx-arm64` 运行时）与 macOS 12+：

```bash
git clone <本仓库地址>
cd daylily-toolbox-mac/VioletToolBox.Mac
./scripts/build-mac.sh
```

产物为 `黄花菜工具箱.app`；仓库内 `VTB-src/` 为上游纯托管核心源码，与 `VioletToolBox.Mac/` 保持同级目录即可直接编译；`toolchain/` 提供自包含外部工具链，构建脚本会自动内嵌。构建脚本会执行 `dotnet publish -c Release -r osx-arm64 --self-contained true` 并生成 `Info.plist` 与图标资源。

---

## 致谢与许可

- 上游核心：[Smart-Paocai/VioletToolBox](https://github.com/Smart-Paocai/VioletToolBox)（GPL-3.0）
- 设计借鉴：[zsh2401/AutumnBox](https://github.com/zsh2401/AutumnBox)
- 内置工具来源与各自许可证见 `VioletToolBox.Mac/Tools/*.NOTICE`

本项目以 GPL-3.0 发布，详见 [LICENSE](LICENSE)。

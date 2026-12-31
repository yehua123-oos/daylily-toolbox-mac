# Mac 刷机实操指南（Apple Silicon）

本指南面向在 macOS 上直接给安卓设备刷机、救砖的用户。默认已安装内嵌完整工具链的 `黄花菜工具箱.app`（**无需 Homebrew**）。

## 0. 连接前检查

App 内已自带 `adb` / `fastboot` / `7z` / `aria2c` / `scrcpy` 与 21 个重定位依赖库。若需要命令行单独使用，可从 Release 下载 `DaylilyToolchain-0.5.20-macos-arm64.tar.gz` 并运行 `toolchain/scripts/install.sh`；也可自行 `brew install android-platform-tools`，工具箱会优先使用 PATH 中的命令，其次使用内嵌版本。

- 使用支持数据传输的原装或高质量 USB 线，优先插 Mac 主板直连 USB 口，避免无供电 Hub / 扩展坞。
- macOS 不需要额外安装 Android USB 驱动；若设备不枚举，先换线/换口，再在手机上确认「USB 调试」与 RSA 授权。
- 运行应用自检：

```bash
"/Applications/黄花菜工具箱.app/Contents/MacOS/VioletToolBox" --device-state
```

正常会输出工具路径、当前设备模式、序列号与只读快捷操作路由表。

## 1. Fastboot 模式刷入镜像（最常用）

1. 手机关机后进入 Bootloader（各机型组合键不同，通常为「音量下 + 电源」），或执行 `adb reboot bootloader`。
2. 打开工具箱 →「主页」，确认状态栏显示 `Fastboot · <序列号>`；主页快捷按钮会自动切换为 Fastboot 命令，不可用的按钮自动禁用并给出悬浮说明。
3. 进入「基本刷入」选择 `boot` / `init_boot` / `vendor_boot` 等镜像并执行刷入；批量分区请使用「可视刷写」或「欧加线刷」。
4. 需要诊断设备分区与解锁状态时，使用「秋之盒扩展 → Fastboot 设备诊断」，可导出完整 `getvar all` 报告。

命令行等价操作（用于核对）：

```bash
fastboot devices -l
fastboot getvar unlocked
fastboot flash boot_a boot.img
fastboot reboot
```

> 若 `fastboot getvar all` 在高通 bootloader 末尾分区停住，工具箱已内置空闲超时与进程回收，不会永久挂死；请勿同时开多个 fastboot 进程。

## 2. 欧加 / 一加 / OPPO 线刷

1. 进入「欧加线刷」，选择官方 `.ofp` / `.ops` 或 Payload 全量包。
2. 工具箱在 Mac 本地完成解包、Payload 提取与 Super 重构，无需 Windows 的 `QSaharaServer.exe` / `fh_loader.exe`。
3. 按需求选择普通 / 仅 FastbootD / 强力 / AB 线刷，先确认 ARB 检测结果与 devgraph 版本再执行。
4. 「Super 真死修复」用于 Super 分区损坏场景：会先做 `nv_id`、slot、unlocked 与 Super 容量校验，缺项即中止。

## 3. EDL 9008 救砖（高通）

1. 安装 Python 版 edl（可直接运行工具链脚本）：

   ```bash
   ./toolchain/scripts/setup-edl.sh
   # 或手动：python3 -m venv ~/.edl-venv && ~/.edl-venv/bin/pip install -U edl
   ```

2. 让设备进入 9008（短接测试点或使用工程线；具体方式依机型而定）。macOS 可能需要允许终端/应用的 USB 访问。
3. 进入「EDL刷写」，先读取 GPT 与版本信息，确认端口与分区表无误后再写入。

## 4. 脱机修补与 Root

- 「脱机修补」可在 Mac 本地完成 vbmeta 分析、AVB 重签、Magisk 脱机修补与 GKI 镜像制作，修补后回刷对应分区。
- 「一键 Root」支持一加机型的云端 ROM 提取与 Alpha / APatch / KernelSU / SukiSU LKM 修补，内置 macOS arm64 版 `magiskboot`、`kptools`、`ksud`。

## 5. 常见问题

| 现象 | 处理 |
|---|---|
| 打开提示「身份不明开发者」 | 右键 → 打开，或 `xattr -cr "/Applications/黄花菜工具箱.app"` |
| 显示「未找到 adb / fastboot」 | App 已内嵌工具链；请重新解压安装包，或用 `toolchain/scripts/install.sh` 安装命令行版 |
| Fastboot 下提示无设备 | 先执行 `--device-state` 查看枚举；换线/换口，确认 BL 已解锁、设备处于 bootloader 而非 fastbootd 之外的模式 |
| 快捷按钮被禁用 | 该操作需 ADB 或 Fastboot 模式，按悬浮提示切换设备模式 |
| 无操作完成提示音 | 检查「设置 → 反馈」开关与系统输出音量；运行 `--sound-test` 验证 `afplay` |
| 锁屏状态下启动报 `-6661` | macOS 锁屏渲染定时器限制，唤醒显示会话后重新打开即可 |

## 6. 安全边界

刷写、擦除、解锁/回锁、DPM 激活、移除设备所有者等操作不可撤销，请核对设备型号与镜像匹配性并做好数据备份。工具箱的离线自测与真机诊断用于降低误操作概率，不替代人工确认。

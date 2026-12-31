# macOS arm64 自包含工具链

本目录提供「黄花菜工具箱」运行所需的 macOS Apple Silicon 原生外部工具，**不依赖 Homebrew、不依赖 Rosetta**。所有动态库已重定位到 `@loader_path/../lib/` 并重新 ad-hoc 签名，已在清空 `PATH` 的隔离环境下逐个验证可独立运行。

## 工具清单

| 工具 | 版本 | 用途 | 许可 |
|---|---|---|---|
| `bin/adb` | 37.0.1-15733141（universal arm64/x86_64，Google 原始签名） | ADB 设备通信、安装、文件传输、重启 | Apache-2.0 |
| `bin/fastboot` | 37.0.1-15733141（universal，Google 原始签名） | Bootloader 刷写、getvar、擦除、槽位 | Apache-2.0 |
| `bin/7z` + `bin/7z.so` | 26.06 arm64 | OFP/OPS/Payload 压缩包解包 | LGPL-2.1+ / BSD |
| `bin/aria2c` | 1.37.0 arm64 | 断点续传与多线程 ROM 下载 | GPL-2.0+ |
| `bin/scrcpy` + `share/scrcpy/scrcpy-server` | 5.0.1 arm64 | 设备投屏与控制 | Apache-2.0 / GPL-3.0 |
| `lib/*.dylib` | 21 个依赖库 | 供 `aria2c` / `scrcpy` 加载，已全部重定位 | 见各上游许可 |

`magiskboot`、`kptools`、`ksud`、`akpimg`、`fkpimg`、`aapt-arm-pie` 及 `LKM_Patch/*.ko` 已随应用包内置于 `VioletToolBox.Mac/Tools/`，无需另行安装。

## 三种使用方式

1. **开箱即用**：Release 中的 `DaylilyToolbox-0.5.20-macos-arm64.dmg` / `.zip` 已内嵌本工具链，直接打开 App 即可刷机，无需 `brew install`。
2. **单独安装命令行工具**：

   ```bash
   ./scripts/install.sh
   # 脚本将工具链复制到 ~/.daylily-toolbox/toolchain，并在 ~/.local/bin 创建命令入口
   ```

   工具箱 `ToolResolver` 会自动搜索 `~/.local/bin`、`/opt/homebrew/bin` 与应用自身目录。若 `~/.local/bin` 已有同名文件，脚本会跳过而不覆盖。
3. **从源码打包时集成**：`VioletToolBox.Mac/scripts/build-mac.sh` 会自动把 `toolchain/bin/*`、`toolchain/lib/*`、`toolchain/share/scrcpy/` 拷入 `.app/Contents/MacOS/` 对应位置。

## EDL 9008（可选）

EDL 依赖 Python 与 `bkerler/edl`，因其随系统 Python 版本变化且体积较大，未提供预编译包，使用安装脚本准备：

```bash
./scripts/setup-edl.sh
# 等价命令：python3 -m venv ~/.edl-venv && ~/.edl-venv/bin/pip install -U edl
```

工具箱 `ToolResolver` 会搜索 `~/.edl-venv/bin/edl`。

## 校验与重建

- `MANIFEST.sha256` 记录全部文件的 SHA-256，可用 `shasum -a 256 -c MANIFEST.sha256` 校验。
- 依赖重定位方法：递归收集 `otool -L` 中的 `/opt/homebrew/...` 依赖，复制到 `lib/`，以 `install_name_tool -id/-change` 改为 `@loader_path/../lib/<name>`，清理指向 Homebrew 的 `LC_RPATH`，最后对修改过的 Mach-O 执行 `codesign -f -s -`。`adb`/`fastboot` 无外部依赖，保留 Google 原始签名。

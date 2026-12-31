#!/usr/bin/env python3
"""统计上游 WPF 源码的 Windows 耦合点，输出分模块迁移清单。"""
import re, sys
from pathlib import Path

ROOT = Path(sys.argv[1] if len(sys.argv) > 1 else "../VTB-src/VioletToolBox")
OUT = Path(sys.argv[2] if len(sys.argv) > 2 else "MIGRATION_REPORT.md")

PATTERNS = {
    "Win32 文件对话框": r"Microsoft\.Win32\.(OpenFileDialog|SaveFileDialog)|System\.Windows\.Forms\.(FolderBrowserDialog|OpenFileDialog|SaveFileDialog)",
    "P/Invoke": r"\[(?:System\.Runtime\.InteropServices\.)?DllImport",
    "WMI / 注册表": r"System\.Management|ManagementObjectSearcher|Registry\.LocalMachine",
    "cmd / PowerShell / BAT": r'"(?:cmd\.exe|powershell\.exe|cmd|powershell)"|\.bat"',
    "外部 .exe 调用": r"[A-Za-z0-9_.-]+\.exe",
    "WPF 类型引用": r"System\.Windows\.(Media|Controls|Documents|Input|Shapes|Threading)",
}

def count(text, pat):
    return len(re.findall(pat, text))

rows = []
for f in sorted(ROOT.rglob("*.cs")):
    if ".git" in f.parts:
        continue
    text = f.read_text(encoding="utf-8", errors="ignore")
    counts = {k: count(text, v) for k, v in PATTERNS.items()}
    total = sum(counts.values())
    if total:
        rows.append((str(f.relative_to(ROOT)), len(text.splitlines()), total, counts))

xaml = sorted(ROOT.rglob("*.xaml"))
xaml_stats = {}
for f in xaml:
    text = f.read_text(encoding="utf-8", errors="ignore")
    xaml_stats[str(f.relative_to(ROOT))] = {
        "lines": len(text.splitlines()),
        "Trigger": count(text, r"<(?:Data |Event )?Trigger\b"),
        "ControlTemplate": count(text, r"<ControlTemplate"),
        "SvgViewbox": count(text, r"<svg:SvgViewbox"),
        "hc:": count(text, r"<hc:"),
        "DataGrid": count(text, r"<DataGrid"),
    }

lines = [
    "# VioletToolBox → Avalonia / Apple Silicon 迁移分析报告",
    "",
    f"源码根目录：`{ROOT}`",
    "",
    "## 一、XAML 迁移量",
    "",
    "| 文件 | 行数 | Trigger | ControlTemplate | SvgViewbox | HandyControl | DataGrid |",
    "|---|---:|---:|---:|---:|---:|---:|",
]
for name, s in xaml_stats.items():
    lines.append(f"| `{name}` | {s['lines']} | {s['Trigger']} | {s['ControlTemplate']} | {s['SvgViewbox']} | {s['hc:']} | {s['DataGrid']} |")

lines += ["", "## 二、C# 文件 Windows 耦合度（按耦合点降序）", "",
          "| 文件 | 代码行数 | 耦合总数 | " + " | ".join(PATTERNS.keys()) + " |",
          "|---|---:|---:|" + "|".join(["---:"] * len(PATTERNS)) + "|"]
for name, loc, total, counts in sorted(rows, key=lambda r: -r[2])[:40]:
    lines.append(f"| `{name}` | {loc} | {total} | " + " | ".join(str(counts[k]) for k in PATTERNS) + " |")

lines += ["", "## 三、迁移分层建议", "",
          "1. **直接复用（已完成）**：纯托管核心模块，无 WPF/Win32 依赖。",
          "2. **兼容层适配（进行中）**：`Microsoft.Win32.*` 与 WinForms 对话框（已提供 Avalonia 实现）；`cmd.exe` 转 `ProcessRunner`。",
          "3. **条件编译隔离**：`DllImport`、WMI/注册表（EDL USB 检测、USB 3.0 修复）使用 `#if WINDOWS` 包裹，macOS 侧用 libusb / IOKit 替代。",
          "4. **界面重写**：XAML 中 Trigger/ControlTemplate 需转换为 Avalonia Style Selector；`hc:SideMenu` 与 `svg:SvgViewbox` 需等价控件。",
          "5. **外部工具替换**：`*.exe` 调用统一经 `ToolResolver` 映射到 macOS arm64 原生工具，EDL 的 `QSaharaServer.exe`/`fh_loader.exe` 需替换为跨平台 Sahara/Firehose 实现。",
          ""]
OUT.write_text("\n".join(lines), encoding="utf-8")
print(f"Wrote {OUT}: {len(rows)} C# files with coupling, {len(xaml)} XAML files")

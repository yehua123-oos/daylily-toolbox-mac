#!/bin/bash
# 安装 EDL 9008 救砖所需的 Python 环境（bkerler/edl + libusb）
set -euo pipefail

VENV="${EDL_VENV:-$HOME/.edl-venv}"
if [[ "$(uname -s)" != "Darwin" || "$(uname -m)" != "arm64" ]]; then
  echo "此脚本面向 macOS Apple Silicon (arm64)" >&2
  exit 1
fi
if ! command -v python3 >/dev/null 2>&1; then
  echo "未找到 python3，请先安装 Command Line Tools：xcode-select --install" >&2
  exit 1
fi

if [[ ! -d "$VENV" ]]; then
  python3 -m venv "$VENV"
fi
"$VENV/bin/python" -m pip install -U pip setuptools wheel
"$VENV/bin/pip" install -U edl

echo "完成：$VENV/bin/edl"
echo "验证：$VENV/bin/edl --version"

#!/bin/bash
# 安装黄花菜工具箱 macOS arm64 自包含工具链（不依赖 Homebrew）
set -euo pipefail

TC_SRC="$(cd "$(dirname "$0")/.." && pwd)"
DEST="${DAYLYLY_TOOLCHAIN_HOME:-$HOME/.daylily-toolbox/toolchain}"
WRAPPER_DIR="${DAYLYLY_BIN_HOME:-$HOME/.local/bin}"
TOOLS=(adb fastboot 7z aria2c scrcpy)

if [[ "$(uname -s)" != "Darwin" || "$(uname -m)" != "arm64" ]]; then
  echo "此工具链仅适用于 macOS Apple Silicon (arm64)" >&2
  exit 1
fi

echo "安装到：$DEST"
mkdir -p "$DEST"
cp -R "$TC_SRC/bin" "$TC_SRC/lib" "$TC_SRC/share" "$DEST/"
chmod +x "$DEST/bin/"*

mkdir -p "$WRAPPER_DIR"
created=0
skipped=0
for tool in "${TOOLS[@]}"; do
  wrapper="$WRAPPER_DIR/$tool"
  if [[ -e "$wrapper" || -L "$wrapper" ]]; then
    echo "跳过已存在：$wrapper（如需改用本工具链，请手动调整 PATH 或移除旧文件）"
    skipped=$((skipped + 1))
    continue
  fi
  cat > "$wrapper" <<EOF
#!/bin/bash
exec "$DEST/bin/$tool" "\$@"
EOF
  chmod +x "$wrapper"
  echo "已创建：$wrapper"
  created=$((created + 1))
done

# 将 wrapper 目录加入当前 shell PATH（如尚未包含）
case ":$PATH:" in
  *":$WRAPPER_DIR:"*) ;;
  *) export PATH="$WRAPPER_DIR:$PATH"
     echo "提示：将以下行加入 ~/.zshrc 以永久生效："
     echo "  export PATH=\"$WRAPPER_DIR:\$PATH\"" ;;
esac

echo "完成：新增 $created 个命令入口，跳过 $skipped 个。"
echo "验证：adb version && fastboot version && 7z i | head -n 2"

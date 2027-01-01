#!/bin/bash
set -euo pipefail
export PATH="$HOME/.dotnet:$PATH"
cd "$(dirname "$0")/.."

dotnet publish VioletToolBox.Mac.csproj -c Release -r osx-arm64 --self-contained true -o publish \
  -p:Deterministic=true -p:DebugType=none -p:DebugSymbols=false -p:PathMap="$(pwd)=/src"

APP="黄花菜工具箱.app"
if [ -d "$APP" ]; then rm -rf "$APP"; fi
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
cp -R publish/. "$APP/Contents/MacOS/"
cp Assets/AppIcon.icns "$APP/Contents/Resources/AppIcon.icns"

cat > "$APP/Contents/Info.plist" <<'PLIST'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>黄花菜工具箱</string>
  <key>CFBundleDisplayName</key><string>黄花菜工具箱</string>
  <key>CFBundleIdentifier</key><string>com.daylily.toolbox.mac</string>
  <key>CFBundleVersion</key><string>0.5.27</string>
  <key>CFBundleShortVersionString</key><string>0.5.27</string>
  <key>CFBundleIconFile</key><string>AppIcon.icns</string>
  <key>CFBundleExecutable</key><string>VioletToolBox</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>LSMinimumSystemVersion</key><string>12.0</string>
  <key>NSHighResolutionCapable</key><true/>
</dict>
</plist>
PLIST

chmod +x "$APP/Contents/MacOS/VioletToolBox"
for tool in magiskboot kptools ksud akpimg fkpimg aapt-arm-pie; do
  if [ -f "$APP/Contents/MacOS/$tool" ]; then chmod +x "$APP/Contents/MacOS/$tool"; fi
done

# 内嵌自包含 macOS arm64 工具链（adb / fastboot / 7z / aria2c / scrcpy + 重定位依赖库）
# 内部二进制使用 @loader_path/../lib 与 ../share，故 lib/share 必须位于 Contents/ 下而非 MacOS/ 下。
TC="../toolchain"
if [ -d "$TC/bin" ]; then
  cp -R "$TC/bin/." "$APP/Contents/MacOS/"
  cp -R "$TC/lib" "$APP/Contents/lib"
  cp -R "$TC/share" "$APP/Contents/share"
  chmod +x "$APP/Contents/MacOS/adb" "$APP/Contents/MacOS/fastboot" \
           "$APP/Contents/MacOS/7z" "$APP/Contents/MacOS/aria2c" "$APP/Contents/MacOS/scrcpy"
  echo "Embedded toolchain: $(find "$APP/Contents/lib" -type f | wc -l | tr -d ' ') dylibs"
  # 构建后立即执行依赖库自检，避免仅检查文件存在而漏掉 dyld 加载失败
  for t in adb fastboot 7z aria2c scrcpy; do
    case "$t" in
      7z) check="i" ;;
      adb) check="version" ;;
      *) check="--version" ;;
    esac
    if ! "$APP/Contents/MacOS/$t" "$check" >/dev/null 2>&1; then
      echo "ERROR: embedded tool $t failed to launch (check @loader_path/../lib)" >&2
      exit 1
    fi
  done
  echo "Embedded toolchain launch check: 5/5 OK"
fi
echo "Built: $(pwd)/$APP"

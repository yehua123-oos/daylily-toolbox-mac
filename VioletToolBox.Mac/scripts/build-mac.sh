#!/bin/bash
set -euo pipefail
export PATH="$HOME/.dotnet:$PATH"
cd "$(dirname "$0")/.."

dotnet publish VioletToolBox.Mac.csproj -c Release -r osx-arm64 --self-contained true -o publish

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
  <key>CFBundleVersion</key><string>0.5.20</string>
  <key>CFBundleShortVersionString</key><string>0.5.20</string>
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
echo "Built: $(pwd)/$APP"

#!/bin/sh
# Publishes mp3_tuner for one Mac architecture and wraps it in a double-clickable app.
#   usage: macos/make_app.sh osx-arm64|osx-x64
# Output: publish/<rid>/mp3_tuner.app and publish/mp3_tuner-macOS-<arch>.zip
# Needs native/bin/osx/libtunernative.dylib (native/build_macos.sh) and the .NET 10 SDK.
set -e
RID=$1
cd "$(dirname "$0")/.."
VERSION=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' mp3_tuner.csproj)
OUT=publish/$RID
APP=$OUT/mp3_tuner.app
rm -rf "$OUT"
dotnet publish mp3_tuner.csproj -c Release -r "$RID" --self-contained true -o "$OUT/files"

mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
cp -R "$OUT/files/." "$APP/Contents/MacOS/"

# Icon: the Windows .ico turned into a macOS .icns (skipped if sips can't read it).
if sips -s format png ../assets/app.ico --out "$OUT/icon.png" >/dev/null 2>&1; then
  ICONSET="$OUT/mp3_tuner.iconset"
  mkdir -p "$ICONSET"
  for s in 16 32 128 256 512; do
    sips -z $s $s "$OUT/icon.png" --out "$ICONSET/icon_${s}x${s}.png" >/dev/null
    d=$((s * 2)); sips -z $d $d "$OUT/icon.png" --out "$ICONSET/icon_${s}x${s}@2x.png" >/dev/null
  done
  iconutil -c icns "$ICONSET" -o "$APP/Contents/Resources/mp3_tuner.icns" || echo "icon skipped"
fi

cat > "$APP/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>mp3_tuner</string>
  <key>CFBundleDisplayName</key><string>mp3_tuner</string>
  <key>CFBundleIdentifier</key><string>com.mikeoverbay.mp3tuner</string>
  <key>CFBundleVersion</key><string>$VERSION</string>
  <key>CFBundleShortVersionString</key><string>$VERSION</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleExecutable</key><string>mp3_tuner</string>
  <key>CFBundleIconFile</key><string>mp3_tuner</string>
  <key>LSMinimumSystemVersion</key><string>14.0</string>
  <key>NSHighResolutionCapable</key><true/>
  <key>LSApplicationCategoryType</key><string>public.app-category.music</string>
</dict>
</plist>
PLIST

chmod +x "$APP/Contents/MacOS/mp3_tuner"
codesign --force --deep -s - "$APP"          # ad-hoc signature: required to run on Apple Silicon
codesign --verify --deep "$APP"
ARCH=${RID#osx-}
( cd "$OUT" && ditto -c -k --keepParent mp3_tuner.app "../mp3_tuner-macOS-$ARCH.zip" )
echo "Built $APP and publish/mp3_tuner-macOS-$ARCH.zip"

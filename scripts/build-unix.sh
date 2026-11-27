#!/usr/bin/env bash
set -euo pipefail

# Build Zapret Studio for Linux (linux-x64 / linux-arm64) or macOS (osx-x64 / osx-arm64)
# Usage: ./scripts/build-unix.sh [linux-x64|linux-arm64|osx-x64|osx-arm64]

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT_DIR="$(cd "$SCRIPT_DIR/.." && pwd)"

if [ $# -ge 1 ]; then
  RID="$1"
else
  OS_NAME="$(uname -s)"
  ARCH_RAW="$(uname -m)"
  case "$ARCH_RAW" in
    x86_64|amd64) ARCH="x64" ;;
    aarch64|arm64) ARCH="arm64" ;;
    *) echo "Unsupported arch: $ARCH_RAW"; exit 1 ;;
  esac
  if [ "$OS_NAME" = "Darwin" ]; then
    RID="osx-$ARCH"
  else
    RID="linux-$ARCH"
  fi
fi

OUT_DIR="$ROOT_DIR/dist/$RID/zapret-studio"
rm -rf "$OUT_DIR"
mkdir -p "$OUT_DIR"

echo "[1/3] Publishing ZapretUI.Desktop for $RID..."
dotnet publish "$ROOT_DIR/src/ZapretUI.Desktop/ZapretUI.Desktop.csproj" \
  -c Release \
  -r "$RID" \
  --self-contained true \
  -p:PublishSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true \
  -o "$OUT_DIR"

echo "[2/3] Copying core lists, fake payloads, strategies, tg-ws-proxy, and scripts..."
mkdir -p "$OUT_DIR/bin" "$OUT_DIR/lists" "$OUT_DIR/utils" "$OUT_DIR/.service" "$OUT_DIR/scripts" "$OUT_DIR/tg-ws-proxy"
cp "$ROOT_DIR/bin/"*.bin "$OUT_DIR/bin/" 2>/dev/null || true
if [ -f "$ROOT_DIR/bin/tg-ws-proxy" ]; then
  cp "$ROOT_DIR/bin/tg-ws-proxy" "$OUT_DIR/bin/"
  chmod +x "$OUT_DIR/bin/tg-ws-proxy"
fi
cp -r "$ROOT_DIR/tg-ws-proxy/." "$OUT_DIR/tg-ws-proxy/"
rm -rf "$OUT_DIR/tg-ws-proxy/__pycache__" "$OUT_DIR/tg-ws-proxy/proxy/__pycache__"
cp -r "$ROOT_DIR/lists/." "$OUT_DIR/lists/"
cp "$ROOT_DIR/utils/targets.txt" "$OUT_DIR/utils/" 2>/dev/null || true
cp "$ROOT_DIR/utils/check_updates.enabled" "$OUT_DIR/utils/" 2>/dev/null || true
cp -r "$ROOT_DIR/.service/." "$OUT_DIR/.service/"
cp "$ROOT_DIR/"general*.bat "$OUT_DIR/"
cp "$ROOT_DIR/LICENSE.txt" "$ROOT_DIR/README.md" "$OUT_DIR/"
cp "$ROOT_DIR/scripts/install-zapret-bins.sh" "$OUT_DIR/scripts/"
chmod +x "$OUT_DIR/scripts/install-zapret-bins.sh" "$OUT_DIR/ZapretUI"

echo "[3/3] Creating platform launcher..."
if [[ "$RID" == osx-* ]]; then
  APP_DIR="$ROOT_DIR/dist/$RID/Zapret Studio.app"
  rm -rf "$APP_DIR"
  mkdir -p "$APP_DIR/Contents/MacOS" "$APP_DIR/Contents/Resources"
  cp -r "$OUT_DIR/." "$APP_DIR/Contents/MacOS/"
  cat > "$APP_DIR/Contents/Info.plist" << 'PLIST'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>Zapret Studio</string>
  <key>CFBundleDisplayName</key><string>Zapret Studio</string>
  <key>CFBundleIdentifier</key><string>com.zapret.studio.ui</string>
  <key>CFBundleVersion</key><string>0.4.0</string>
  <key>CFBundleShortVersionString</key><string>0.4.0</string>
  <key>CFBundleExecutable</key><string>ZapretUI</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>NSHighResolutionCapable</key><true/>
</dict>
</plist>
PLIST
  echo "[OK] macOS .app bundle created at: $APP_DIR"
else
  cat > "$OUT_DIR/ZapretStudio.desktop" << DESK
[Desktop Entry]
Name=Zapret Studio
Comment=Modern UI for zapret-discord-youtube
Exec=$OUT_DIR/ZapretUI
Terminal=false
Type=Application
Categories=Network;Utility;
DESK
  echo "[OK] Linux bundle created at: $OUT_DIR"
fi

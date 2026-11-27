#!/usr/bin/env bash
set -euo pipefail

# Official bol-van/zapret binary builder/installer for Linux & macOS
# Installs nfqws (Linux) and tpws (Linux/macOS) into ./bin/<os>/<arch>/

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT_DIR="$(cd "$SCRIPT_DIR/.." && pwd)"
OS_NAME="$(uname -s)"
ARCH_RAW="$(uname -m)"

case "$ARCH_RAW" in
  x86_64|amd64) ARCH="x64" ;;
  aarch64|arm64) ARCH="arm64" ;;
  *) ARCH="$ARCH_RAW" ;;
esac

TMP_DIR="$(mktemp -d)"
cleanup() { rm -rf "$TMP_DIR"; }
trap cleanup EXIT

echo "[Zapret Studio] Detecting platform: $OS_NAME ($ARCH)"

if [ "$OS_NAME" = "Linux" ]; then
  TARGET_DIR="$ROOT_DIR/bin/linux/$ARCH"
  mkdir -p "$TARGET_DIR"
  echo "[Zapret Studio] Cloning bol-van/zapret..."
  git clone --depth 1 https://github.com/bol-van/zapret.git "$TMP_DIR/zapret"
  echo "[Zapret Studio] Building nfqws and tpws..."
  make -C "$TMP_DIR/zapret/nfq"
  make -C "$TMP_DIR/zapret/tpws"
  cp "$TMP_DIR/zapret/nfq/nfqws" "$TARGET_DIR/nfqws"
  cp "$TMP_DIR/zapret/tpws/tpws" "$TARGET_DIR/tpws"
  chmod +x "$TARGET_DIR/nfqws" "$TARGET_DIR/tpws"
  echo "[OK] Installed nfqws and tpws to $TARGET_DIR"

elif [ "$OS_NAME" = "Darwin" ]; then
  TARGET_DIR="$ROOT_DIR/bin/macos/$ARCH"
  mkdir -p "$TARGET_DIR"
  echo "[Zapret Studio] Cloning bol-van/zapret..."
  git clone --depth 1 https://github.com/bol-van/zapret.git "$TMP_DIR/zapret"
  echo "[Zapret Studio] Building tpws for macOS..."
  make -C "$TMP_DIR/zapret/tpws"
  cp "$TMP_DIR/zapret/tpws/tpws" "$TARGET_DIR/tpws"
  chmod +x "$TARGET_DIR/tpws"
  echo "[OK] Installed tpws to $TARGET_DIR"
  echo "[NOTE] On macOS, tpws provides TCP HTTP/TLS DPI bypass via local SOCKS5 proxy."

else
  echo "[ERROR] Unsupported OS for this script: $OS_NAME"
  exit 1
fi

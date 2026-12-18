#!/usr/bin/env bash
# Build the C# WinForms Windows x64 executable (.NET Framework 4.8 built into Windows 10+).
# Only the standalone versioned exe is produced; no zip package is created.
# Requirements: .NET 8 SDK (DOTNET=... or dotnet on PATH).
# Decoupled from machine paths: override VERSION and DOTNET via environment variables.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"
VERSION="${VERSION:-$(tr -d '[:space:]' < VERSION)}"
DOTNET="${DOTNET:-$(command -v dotnet || true)}"
if [[ -z "$DOTNET" && -x "${HOME}/tools/dotnet/dotnet" ]]; then
  DOTNET="${HOME}/tools/dotnet/dotnet"
fi
if [[ -z "$DOTNET" || ! -x "$DOTNET" ]]; then
  echo "缺少 .NET 8 SDK：请安装 dotnet 或用 DOTNET=/path/to/dotnet 指定。" >&2
  exit 1
fi

DIST="$ROOT/dist"
NAME="GitHubGreen-$VERSION-windows-amd64"
EXE_NAME="GitHubGreen-$VERSION.exe"
OUT="$DIST/$NAME"
DIST_EXE="$DIST/$EXE_NAME"
mkdir -p "$DIST"
rm -rf "$OUT" "$DIST/$NAME.zip" "$DIST_EXE"

echo "==> 发布 C# WinForms Windows 程序（.NET Framework 4.8，version=$VERSION）"
"$DOTNET" publish "$ROOT/windows/src/GitHubGreen.App/GitHubGreen.App.csproj" \
  -c Release --no-self-contained \
  -p:DebugType=none -p:DebugSymbols=false \
  -p:Version="$VERSION" \
  -p:InformationalVersion="$VERSION" \
  -p:IncludeSourceRevisionInInformationalVersion=false \
  --nologo -o "$OUT"

if [[ -f "$OUT/GitHubGreen.exe" ]]; then
  mv "$OUT/GitHubGreen.exe" "$OUT/$EXE_NAME"
fi
if [[ ! -f "$OUT/$EXE_NAME" ]]; then
  echo "未找到发布产物: $OUT/$EXE_NAME" >&2
  exit 1
fi

cp "$OUT/$EXE_NAME" "$DIST_EXE"
rm -rf "$OUT" "$DIST/$NAME.zip"
chmod +x "$DIST_EXE" 2>/dev/null || true

echo "==> Windows 产物（仅独立 exe，不生成 zip）: dist/$EXE_NAME"
ls -lh "$DIST_EXE"

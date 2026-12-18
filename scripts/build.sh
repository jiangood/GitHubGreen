#!/usr/bin/env bash
# Build the Windows C# installer + release zip and Android release APK, then
# write dist/SHA256SUMS.txt. Linux desktop builds are intentionally not produced.
# Requirements: .NET 8 SDK, NSIS 3 (makensis), zip (or python3), sha256sum;
# optional JDK 17+ and Android SDK for the APK (skip with SKIP_ANDROID=1).
# Override version with VERSION=x.y.z; tools via DOTNET/JAVA_HOME/ANDROID_HOME.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"
VERSION="${VERSION:-$(tr -d '[:space:]' < VERSION)}"
if [[ "$VERSION" != "$(tr -d '[:space:]' < VERSION)" ]]; then
  printf '%s\n' "$VERSION" > VERSION
fi
DIST="$ROOT/dist"
NAME="GitHubGreen-$VERSION"

echo "==> 构建 GitHubGreen $VERSION（Windows C# 桌面端 + Android）"
VERSION="$VERSION" "$ROOT/scripts/build-windows.sh"

if [[ "${SKIP_ANDROID:-0}" != "1" && -x "$ROOT/scripts/build-android.sh" ]]; then
  if [[ -n "${JAVA_HOME:-}" || -n "$(command -v java || true)" ]]; then
    VERSION="$VERSION" "$ROOT/scripts/build-android.sh"
  else
    echo "==> 跳过 Android APK（未找到 Java；可用 SKIP_ANDROID=1 显式跳过）"
  fi
else
  echo "==> 跳过 Android APK（SKIP_ANDROID=1）"
fi

echo "==> 写入校验和"
(
  cd "$DIST"
  rm -f SHA256SUMS.txt
  CHECK_FILES=("$NAME-windows-amd64.zip")
  if [[ -f "GitHubGreen-$VERSION-android.apk" ]]; then
    CHECK_FILES+=("GitHubGreen-$VERSION-android.apk")
  fi
  sha256sum "${CHECK_FILES[@]}" > SHA256SUMS.txt
)

echo "==> 产物"
ls -lh "$DIST/$NAME-windows-amd64.zip" "$DIST/$NAME-windows-amd64-setup.exe" "$DIST/SHA256SUMS.txt"
[[ -f "$DIST/GitHubGreen-$VERSION-android.apk" ]] && ls -lh "$DIST/GitHubGreen-$VERSION-android.apk"
cat "$DIST/SHA256SUMS.txt"

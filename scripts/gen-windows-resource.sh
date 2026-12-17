#!/usr/bin/env bash
# Regenerate rsrc_windows_amd64.syso (icon + VERSIONINFO) for the current
# VERSION when a MinGW windres cross tool is available. On CI install
# binutils-mingw-w64-x86-64; locally it is optional — the committed .syso is
# used as a fallback.
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"
VERSION="${VERSION:-$(tr -d '[:space:]' < VERSION)}"
WINDRES="${WINDRES:-$(command -v x86_64-w64-mingw32-windres || true)}"
if [[ -z "$WINDRES" ]]; then
  echo "未找到 x86_64-w64-mingw32-windres，保留已提交的 rsrc_windows_amd64.syso"
  exit 0
fi
CORE="${VERSION%%-*}"
IFS='.' read -r MAJOR MINOR PATCH _ <<< "$CORE"
MAJOR="${MAJOR:-1}"; MINOR="${MINOR:-0}"; PATCH="${PATCH:-0}"
if ! [[ "$MAJOR" =~ ^[0-9]+$ && "$MINOR" =~ ^[0-9]+$ && "$PATCH" =~ ^[0-9]+$ ]]; then
  MAJOR=1; MINOR=0; PATCH=0
fi
TMP_RC="$(mktemp "${TMPDIR:-/tmp}/githubgreen-resource.XXXXXX.rc")"
trap 'rm -f "$TMP_RC"' EXIT
sed -e "s/^FILEVERSION .*/FILEVERSION ${MAJOR},${MINOR},${PATCH},0/" \
    -e "s/^PRODUCTVERSION .*/PRODUCTVERSION ${MAJOR},${MINOR},${PATCH},0/" \
    -e "s/\"FileVersion\", \"[^\"]*\"/\"FileVersion\", \"${VERSION}\"/" \
    -e "s/\"ProductVersion\", \"[^\"]*\"/\"ProductVersion\", \"${VERSION}\"/" \
    assets/resource.rc > "$TMP_RC"
if "$WINDRES" --codepage=65001 -I assets -i "$TMP_RC" -O coff -o rsrc_windows_amd64.syso; then
  echo "已生成 Windows 资源 rsrc_windows_amd64.syso (version ${VERSION})"
else
  echo "警告: windres 生成资源失败，保留仓库中已提交的 rsrc_windows_amd64.syso（Windows 文件版本信息可能不是 ${VERSION}）" >&2
fi

#!/usr/bin/env bash
# Build the C# WPF Windows x64 portable package (.NET Framework 4.8 built into Windows 10+).
# Requirements: .NET 8 SDK (DOTNET=... or dotnet on PATH), zip or python3 for archiving.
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
OUT="$DIST/$NAME"
mkdir -p "$DIST"
rm -rf "$OUT" "$DIST/$NAME.zip"

echo "==> 发布 C# WPF Windows 程序（.NET Framework 4.8，version=$VERSION）"
"$DOTNET" publish "$ROOT/windows/src/GitHubGreen.App/GitHubGreen.App.csproj" \
  -c Release --no-self-contained \
  -p:DebugType=none -p:DebugSymbols=false \
  -p:Version="$VERSION" \
  -p:InformationalVersion="$VERSION" \
  -p:IncludeSourceRevisionInInformationalVersion=false \
  --nologo -o "$OUT"

if [[ ! -f "$OUT/GitHubGreen.exe" ]]; then
  echo "未找到发布产物: $OUT/GitHubGreen.exe" >&2
  exit 1
fi

cp README.md LICENSE "$OUT/"
printf '%s\n' "$VERSION" > "$OUT/VERSION"

cat > "$OUT/使用说明.txt" <<'TXT'
GitHubGreen Windows 绿色版
==========================

GitHubGreen 是 Windows 原生（C# / .NET Framework 4.8 WPF）的 GitHub Hosts 加速工具：
绿色便携、单文件约 250 KB、不写注册表、不装服务（仅支持 Windows 10 及以上，系统自带 .NET Framework 4.8），
所有状态与备份都保存在程序旁的 GitHubGreen-data 目录中（不可写时回退到当前用户的本地应用数据目录）。

快速开始
--------
1. 解压整个文件夹到任意可写目录（不要只单独复制 exe，便于保存数据与备份）。
2. 双击 GitHubGreen.exe（原生 Windows 桌面程序，无控制台窗口）。
   首次启动会打开主界面（一键加速 / 设置与更新），同时在通知区域出现 GitHubGreen 托盘图标。
3. 在「一键加速」标签页点击「一键加速」：自动优选线路并写入系统 Hosts；开启后主按钮变为「停止加速」，次要按钮可「更新 Hosts」。
   写入系统 hosts 时通过 UAC 请求管理员授权，仅替换 "# GitHubGreen Start/End" 标记区块并自动备份。
4. 点击窗口关闭按钮不会退出，程序驻留系统托盘、Hosts 加速继续生效；
   左键单击托盘图标可重新打开主界面，右键菜单可启动/停止加速或退出。
5. 退出时请使用托盘菜单「退出 GitHubGreen」或「设置与更新」标签页的「退出程序」；
   可在界面中随时移除 Hosts 标记区块或恢复历史备份。

特性与边界
----------
* 仅支持 Hosts 加速：不启动本地代理、不修改 Git 配置与系统代理、不安装证书。
* 一键加速：线路优选 → 写入系统 Hosts；只替换标记区块，外部内容逐字节保留，自动备份（最多 30 份）。
* 优选线路：完整展示各 GitHub 域名的 IP、来源、延迟与状态。
* 更新提示：从 GitHub Release 检查新版本并提供 Windows 安装包下载地址，
  可打开默认浏览器；由用户手动下载、解压覆盖并重启程序，应用内不下载也不自动替换。
* 界面使用 Windows/WPF 默认控件与默认样式，尽量保持简单。
* 数据目录：默认在 GitHubGreen.exe 旁创建 GitHubGreen-data/；状态、Hosts 备份保存在其中。
* 未签名个人工具可能被 SmartScreen 提示，确认来源后可选择「更多信息 → 仍要运行」。
* 详细说明与工作原理见 README.md。
TXT

echo "==> 打包 Windows 归档"
if command -v zip >/dev/null 2>&1; then
  (cd "$DIST" && zip -qr "$NAME.zip" "$NAME")
elif command -v python3 >/dev/null 2>&1 || command -v python >/dev/null 2>&1; then
  PY="$(command -v python3 || command -v python)"
  "$PY" - "$DIST" "$NAME" <<'PY'
import os, sys, zipfile
dist, name = sys.argv[1], sys.argv[2]
root = os.path.join(dist, name)
out = os.path.join(dist, name + ".zip")
with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as zf:
    for base, _, files in os.walk(root):
        for f in files:
            p = os.path.join(base, f)
            zf.write(p, os.path.relpath(p, dist))
PY
else
  echo "缺少归档工具: 需要 zip 或 python3" >&2
  exit 1
fi

ls -lh "$OUT/GitHubGreen.exe" "$DIST/$NAME.zip"

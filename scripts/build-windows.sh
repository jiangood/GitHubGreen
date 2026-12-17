#!/usr/bin/env bash
# Build the C# WPF Windows x64 portable package (.NET 8, self-contained single file).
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

echo "==> 发布 C# WPF Windows 单文件程序（version=$VERSION）"
"$DOTNET" publish "$ROOT/windows/src/GitHubGreen.App/GitHubGreen.App.csproj" \
  -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true \
  -p:EnableCompressionInSingleFile=true \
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

GitHubGreen 是 Windows 原生（C# / .NET 8 WPF）的 GitHub 访问加速工具：
绿色便携、无需安装、不写注册表、不装服务，所有配置、备份和下载文件都保存在
程序旁的 GitHubGreen-data 目录中（不可写时回退到当前用户的本地应用数据目录）。

快速开始
--------
1. 解压整个文件夹到任意可写目录（不要只单独复制 exe，便于保存数据与备份）。
2. 双击 GitHubGreen.exe（原生 Windows 桌面程序，无控制台窗口）。
   首次启动会打开单页主界面，同时在通知区域出现 GitHubGreen 托盘图标。
3. 在界面顶部点击「一键加速」：自动优选线路、启动本地代理（127.0.0.1:17890）
   并配置 Git 全局代理。
4. 点击窗口关闭按钮不会退出，程序驻留系统托盘、加速不中断；
   左键单击托盘图标可重新打开主界面，右键菜单可启动/停止加速或退出。
5. 退出时请使用托盘菜单「退出 GitHubGreen」或界面设置区「退出程序」；
   程序会自动停止本地代理、还原 Git 配置并保存状态。

特性与边界
----------
* 一键加速：线路优选 → 启动本地 HTTP CONNECT 代理 → 配置 Git 全局代理，
  不修改系统代理、不修改 Hosts、不安装根证书。
* 本地代理仅监听 127.0.0.1:17890，使用 CONNECT 隧道转发 HTTPS，端到端加密；
  浏览器可手动设置 HTTP 代理，或使用仅对 GitHub 生效的 PAC 地址
  http://127.0.0.1:17890/pac 。
* Hosts 加速（可选）：在界面卡片内写入/更新/移除；写入系统 hosts 时通过 UAC
  请求管理员授权，仅替换 "# GitHubGreen Start/End" 标记区块并自动备份。
* 镜像下载：内置 5 个公共镜像 + 最多 8 个自定义镜像；自动选择最快可用通道，
  失败回退直连，支持取消/重试/打开；公共镜像仅适合公开资源，请勿携带 Token。
* 自动更新：从 GitHub Release 检查并下载 Windows 更新包，使用发布附件
  SHA256SUMS.txt 校验 SHA-256 后替换当前 exe，重启生效。
* 数据目录：默认在 GitHubGreen.exe 旁创建 GitHubGreen-data/；
  状态、Git 代理备份、Hosts 备份、下载文件均保存在其中。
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

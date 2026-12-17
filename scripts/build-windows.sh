#!/usr/bin/env bash
# Build the C# WinForms Windows x64 portable package (.NET Framework 4.8 built into Windows 10+).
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
EXE_NAME="GitHubGreen-$VERSION.exe"
OUT="$DIST/$NAME"
mkdir -p "$DIST"
rm -rf "$OUT" "$DIST/$NAME.zip"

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
  if [[ -f "$OUT/GitHubGreen.exe.config" ]]; then
    mv "$OUT/GitHubGreen.exe.config" "$OUT/$EXE_NAME.config"
  fi
fi
if [[ ! -f "$OUT/$EXE_NAME" ]]; then
  echo "未找到发布产物: $OUT/$EXE_NAME" >&2
  exit 1
fi

cp README.md LICENSE "$OUT/"
printf '%s\n' "$VERSION" > "$OUT/VERSION"

cat > "$OUT/使用说明.txt" <<TXT
GitHubGreen Windows 绿色版
==========================

GitHubGreen 是 Windows 原生（C# / .NET Framework 4.8 WinForms）的 GitHub Hosts 加速工具：
绿色便携、单文件约 150 KB、不写注册表、不装服务（仅支持 Windows 10 及以上，系统自带 .NET Framework 4.8），
所有状态与备份都保存在程序旁的 GitHubGreen-data 目录中（不可写时回退到当前用户的本地应用数据目录）。

快速开始
--------
1. 解压整个文件夹到任意可写目录（不要只单独复制 exe，便于保存数据与备份）。
2. 双击 GitHubGreen-$VERSION.exe（发布包内的 exe 文件名带版本号，原生 Windows 桌面程序，无控制台窗口）。
   首次启动会打开主界面（一键加速 / 设置与更新），不驻留系统托盘。
3. 在「一键加速」标签页点击「一键加速」：自动优选线路并写入系统 Hosts；开启后主按钮变为「停止加速」，次要按钮可「更新 Hosts」。
   写入系统 hosts 时通过 UAC 请求管理员授权，仅替换 "# GitHubGreen Start/End" 标记区块并自动备份。
4. 点击窗口关闭按钮或「退出程序」会直接退出进程（不驻留托盘）；
   已写入的 Hosts 标记区块保持原状，再次打开程序可停止加速或更新 Hosts。
5. 可在「设置与更新」标签页退出程序；Hosts 备份恢复位于「一键加速」页的「Hosts 详情与备份」分组。

特性与边界
----------
* 仅支持 Hosts 加速：不启动本地代理、不修改 Git 配置与系统代理、不安装证书。
* 一键加速：线路优选 → 写入系统 Hosts；只替换标记区块，外部内容逐字节保留，自动备份（最多 30 份）。
* 优选线路：完整展示各 GitHub 域名的 IP、来源、延迟与状态。
* 更新提示：从 GitHub Release 检查新版本并提供 Windows 安装包下载地址，
  可「下载到当前目录」直接保存 zip，或打开默认浏览器手动下载；应用不会自动解压或替换程序。
  压缩包内文件直接位于根目录（无嵌套文件夹）；解压到程序所在目录后，新版本 exe（文件名带版本号，如 GitHubGreen-$VERSION.exe）与旧版本 exe 同级并存，由用户自行选择启动。
* 界面使用 WinForms 默认控件与默认样式，不驻留系统托盘，尽量保持简单。
* 数据目录：默认在 exe 旁创建 GitHubGreen-data/；状态、Hosts 备份保存在其中。
* 未签名个人工具可能被 SmartScreen 提示，确认来源后可选择「更多信息 → 仍要运行」。
* 详细说明与工作原理见 README.md。
TXT

echo "==> 打包 Windows 归档（文件直接位于 zip 根目录）"
if command -v zip >/dev/null 2>&1; then
  (cd "$OUT" && zip -qr "$DIST/$NAME.zip" *)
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
            zf.write(p, os.path.relpath(p, root))
PY
else
  echo "缺少归档工具: 需要 zip 或 python3" >&2
  exit 1
fi

ls -lh "$OUT/$EXE_NAME" "$DIST/$NAME.zip"

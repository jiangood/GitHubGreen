#!/usr/bin/env bash
# Build the C# WinForms Windows x64 installer (.exe) and release zip.
# Requirements: .NET 8 SDK (DOTNET=... or dotnet on PATH), NSIS 3
# (makensis on PATH or MAKENSIS=...), zip or python3 for archiving.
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
MAKENSIS="${MAKENSIS:-$(command -v makensis || true)}"
if [[ -z "$MAKENSIS" || ! -x "$MAKENSIS" ]]; then
  echo "缺少 NSIS 3：请安装 nsis（makensis）或用 MAKENSIS=/path/to/makensis 指定。" >&2
  exit 1
fi

DIST="$ROOT/dist"
NAME="GitHubGreen-$VERSION-windows-amd64"
SETUP_NAME="$NAME-setup.exe"
EXE_NAME="GitHubGreen-$VERSION.exe"
OUT="$DIST/$NAME"
SETUP_PATH="$DIST/$SETUP_NAME"
mkdir -p "$DIST"
rm -rf "$OUT" "$DIST/$NAME.zip" "$SETUP_PATH"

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
GitHubGreen Windows 安装版
==========================

GitHubGreen 是 Windows 原生（C# / .NET Framework 4.8 WinForms）的 GitHub Hosts 加速工具：
通过安装程序安装到当前用户目录，创建开始菜单/桌面快捷方式与卸载项；
开机自动启动为设置页开关（默认关闭），开启后登录 Windows 自动启动。
所有状态与备份保存在程序数据目录中（安装目录可写时为程序旁 GitHubGreen-data，否则回退到 %LOCALAPPDATA%\GitHubGreen）。

快速开始
--------
1. 解压 GitHubGreen-$VERSION-windows-amd64.zip，运行其中的 GitHubGreen-$SETUP_NAME。
2. 按安装向导完成安装（默认安装到 %LOCALAPPDATA%\Programs\GitHubGreen，无需管理员权限），
   安装后会自动创建开始菜单与桌面快捷方式并注册卸载项；开机启动默认为关闭，可在「数据与程序」卡片打开「开机自动启动」开关。
3. 首次启动会打开单页主界面（一键加速、Hosts 详情、优选线路、软件更新、数据与程序卡片），不驻留系统托盘。
4. 在主界面顶部点击「一键加速」：自动优选线路并写入系统 Hosts；开启后主按钮变为「停止加速」，次要按钮变为「更新 Hosts」。
   写入系统 hosts 时通过 UAC 请求管理员授权，仅替换 "# GitHubGreen Start/End" 标记区块并自动备份。
5. 开启 Hosts 加速后，程序运行期间每隔 30 分钟自动重新测速并更新 Hosts 标记区块。
6. 关闭窗口或点击「退出程序」会直接退出进程（不驻留托盘）；已写入的 Hosts 标记区块保持原状，再次打开程序可停止加速或更新 Hosts。
7. 卸载可通过开始菜单「卸载 GitHubGreen」或 Windows 设置 → 应用完成；卸载不会删除已有 Hosts 标记区块与数据目录。

特性与边界
----------
* 仅支持 Hosts 加速：不启动本地代理、不修改 Git 配置与系统代理、不安装证书。
* 一键加速：线路优选 → 写入系统 Hosts；只替换标记区块，外部内容逐字节保留，自动备份（最多 30 份）。
* 自动刷新：Hosts 加速开启时，程序每隔 30 分钟自动重新测速并更新 Hosts（不再提供历史备份恢复功能）。
* 优选线路：展示各 GitHub 域名的来源、IP、延迟与状态。
* 更新提示：启动时及每 6 小时自动检查 GitHub Release，发现新版本先询问，同意后「下载更新包」保存 zip 到数据目录 updates/ 并显示进度，也可打开默认浏览器手动下载；应用不会自动解压或运行安装程序。
  压缩包内为新的安装程序 setup exe，运行后可覆盖升级并保留程序数据与 Hosts 区块。
* 界面为深绿色自绘主题（单页滚动卡片 + 矢量图标），不驻留系统托盘。
* 开机自动启动为设置页开关（默认关闭），开启时写入当前用户 Run 启动项，关闭或卸载时移除。
* 未签名个人工具可能被 SmartScreen 提示，确认来源后可选择「更多信息 → 仍要运行」。
* 详细说明与工作原理见 README.md。
TXT

CORE_VERSION="${VERSION%%-*}"
IFS='.' read -r VER_MAJOR VER_MINOR VER_PATCH _ <<< "$CORE_VERSION"
VER_MAJOR="${VER_MAJOR:-0}"; VER_MINOR="${VER_MINOR:-0}"; VER_PATCH="${VER_PATCH:-0}"
if ! [[ "$VER_MAJOR" =~ ^[0-9]+$ && "$VER_MINOR" =~ ^[0-9]+$ && "$VER_PATCH" =~ ^[0-9]+$ ]]; then
  VER_MAJOR=0; VER_MINOR=0; VER_PATCH=0
fi
VERSION_NUMERIC="$VER_MAJOR.$VER_MINOR.$VER_PATCH.0"

echo "==> 生成 Windows 安装程序（NSIS，version=$VERSION）"
"$MAKENSIS" -V2 \
  -DVERSION="$VERSION" \
  -DVERSION_NUMERIC="$VERSION_NUMERIC" \
  -DSOURCE_DIR="$OUT" \
  -DOUTFILE="$SETUP_PATH" \
  -DICONFILE="$ROOT/windows/src/GitHubGreen.App/Assets/icon.ico" \
  "$ROOT/windows/installer/installer.nsi"

if [[ ! -f "$SETUP_PATH" ]]; then
  echo "未找到安装程序产物: $SETUP_PATH" >&2
  exit 1
fi

echo "==> 打包 Windows 发布 zip（根目录平铺：安装程序与说明）"
ZIP_STAGE="$DIST/.stage-$NAME"
rm -rf "$ZIP_STAGE"
mkdir -p "$ZIP_STAGE"
cp "$SETUP_PATH" "$OUT/使用说明.txt" "$OUT/README.md" "$OUT/LICENSE" "$OUT/VERSION" "$ZIP_STAGE/"
if command -v zip >/dev/null 2>&1; then
  (cd "$ZIP_STAGE" && zip -qr "$DIST/$NAME.zip" ./*)
elif command -v python3 >/dev/null 2>&1 || command -v python >/dev/null 2>&1; then
  PY="$(command -v python3 || command -v python)"
  "$PY" - "$ZIP_STAGE" "$DIST/$NAME.zip" <<'PY'
import os, sys, zipfile
root, out = sys.argv[1], sys.argv[2]
with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as zf:
    for name in sorted(os.listdir(root)):
        p = os.path.join(root, name)
        if os.path.isfile(p):
            zf.write(p, name)
PY
else
  echo "缺少归档工具: 需要 zip 或 python3" >&2
  exit 1
fi
rm -rf "$ZIP_STAGE"

ls -lh "$SETUP_PATH" "$DIST/$NAME.zip"

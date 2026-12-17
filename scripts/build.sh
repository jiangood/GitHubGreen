#!/usr/bin/env bash
# Build portable Linux and Windows binaries, Android APK and release archives
# using only tools from PATH / environment variables (CI friendly).
# Requirements: Go 1.22+, zip, tar, sha256sum; optional JDK 17+ and Android SDK
# for the APK (skip with SKIP_ANDROID=1); optional MinGW windres for refreshing
# Windows version metadata. Override version with VERSION=x.y.z.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"
GO="${GO:-go}"
FILE_VERSION="$(tr -d '[:space:]' < VERSION)"
VERSION="${VERSION:-$FILE_VERSION}"
if [[ "$VERSION" != "$FILE_VERSION" ]]; then
  printf '%s\n' "$VERSION" > VERSION
fi
NAME="GitHubGreen-$VERSION"
DIST="$ROOT/dist"
LDFLAGS="-s -w -X main.version=$VERSION"

for tool in "$GO" tar zip sha256sum; do
  command -v "$tool" >/dev/null 2>&1 || { echo "缺少构建依赖: $tool" >&2; exit 1; }
done

echo "==> 构建 GitHubGreen $VERSION"
if [[ -x "$ROOT/scripts/gen-windows-resource.sh" ]]; then
  VERSION="$VERSION" "$ROOT/scripts/gen-windows-resource.sh"
fi
rm -rf "$DIST/$NAME-linux-amd64" "$DIST/$NAME-windows-amd64"
mkdir -p "$DIST/$NAME-linux-amd64/docs/screenshots" "$DIST/$NAME-windows-amd64/docs/screenshots"
export CGO_ENABLED=0

GOOS=linux GOARCH=amd64 "$GO" build -trimpath -buildvcs=false -ldflags "$LDFLAGS" -o "$DIST/$NAME-linux-amd64/github-green" .
GOOS=windows GOARCH=amd64 "$GO" build -trimpath -buildvcs=false -ldflags "$LDFLAGS" -o "$DIST/$NAME-windows-amd64/GitHubGreen.exe" .
GOOS=windows GOARCH=amd64 "$GO" build -trimpath -buildvcs=false -ldflags "$LDFLAGS -H windowsgui" -o "$DIST/$NAME-windows-amd64/GitHubGreen-Desktop.exe" .
cp "$DIST/$NAME-linux-amd64/github-green" "$ROOT/github-green"

for dir in "$DIST/$NAME-linux-amd64" "$DIST/$NAME-windows-amd64"; do
  cp README.md LICENSE VERSION "$dir/"
  if compgen -G "docs/screenshots/*.png" >/dev/null; then
    cp docs/screenshots/*.png "$dir/docs/screenshots/"
  fi
done

cat > "$DIST/$NAME-windows-amd64/使用说明.txt" <<'EOF'
GitHubGreen Windows 绿色版
==========================

GitHubGreen 是绿色便携的 GitHub 访问加速工具：不安装、不写注册表、不装服务，
所有配置、备份和下载文件都保存在程序旁的 GitHubGreen-data 目录中。

快速开始
--------
1. 解压整个文件夹到任意可写目录（不要只单独复制 exe，便于保存数据与备份）。
2. 双击 GitHubGreen-Desktop.exe（无控制台窗口，推荐）或 GitHubGreen.exe。
3. 浏览器会自动打开单页控制台：http://127.0.0.1:17891，同时通知区域出现 GitHubGreen 托盘图标。
   如果没有自动打开，请手动在浏览器访问该地址。
4. 在页面顶部点击「一键加速」：自动优选线路、启动本地代理（127.0.0.1:17890）并配置 Git。
   关闭浏览器后程序继续驻留托盘、加速不中断；托盘菜单可打开控制台/启停加速/退出。
5. 退出时请点击托盘菜单「退出 GitHubGreen」或页面底部设置区的「退出程序」，程序会自动停止代理、
   移除托盘图标并还原 Git 配置。

命令行
------
在解压目录打开 PowerShell 或 CMD：
  .\GitHubGreen.exe version
  .\GitHubGreen.exe scan
  .\GitHubGreen.exe download "https://github.com/owner/repo/releases/download/v1.0/app.zip"
  .\GitHubGreen.exe hosts apply      （需管理员权限；也可在界面中点击「写入 Hosts」触发 UAC）

说明
----
* 控制台和本地代理只监听 127.0.0.1，不对局域网开放。
* 本地代理使用 CONNECT 隧道转发 HTTPS，端到端加密，不安装根证书、不修改系统代理。
* 浏览器如不走 Git、想直接加速网页：把 HTTP 代理设为 127.0.0.1:17890，
  或使用只对 GitHub 生效的 PAC 地址：http://127.0.0.1:17890/pac 。
* 一键加速会修改 Git 全局配置中的 GitHub 专属代理项；停止加速或退出程序时会自动还原。
* 写入 Hosts 需要管理员权限，只替换 "# GitHubGreen Start/End" 之间的区块，修改前会自动备份。
* 未签名的个人工具可能被 SmartScreen 提示，确认来源后可选择「更多信息 → 仍要运行」。
* 公共镜像由第三方提供，仅适合公开资源，请勿携带 Token、Cookie 或访问私有仓库。
* 详细说明、截图与安全边界见 README.md。
EOF

if [[ "${SKIP_ANDROID:-0}" != "1" && -x "$ROOT/scripts/build-android.sh" && -n "${JAVA_HOME:-$(command -v java || true)}" ]]; then
  "$ROOT/scripts/build-android.sh"
else
  echo "==> 跳过 Android APK（SKIP_ANDROID=1 或未找到 Java）"
fi

echo "==> 打包归档"
(
  cd "$DIST"
  rm -f "$NAME-linux-amd64.tar.gz" "$NAME-windows-amd64.zip"
  tar -czf "$NAME-linux-amd64.tar.gz" "$NAME-linux-amd64"
  zip -qr "$NAME-windows-amd64.zip" "$NAME-windows-amd64"
  CHECK_FILES=("$NAME-linux-amd64.tar.gz" "$NAME-windows-amd64.zip")
  if [[ -f "GitHubGreen-$VERSION-android.apk" ]]; then
    CHECK_FILES+=("GitHubGreen-$VERSION-android.apk")
  fi
  sha256sum "${CHECK_FILES[@]}" > SHA256SUMS.txt
)

echo "==> 产物"
ls -lh "$DIST/$NAME-linux-amd64/github-green" "$DIST/$NAME-windows-amd64/GitHubGreen.exe" "$DIST/$NAME-windows-amd64/GitHubGreen-Desktop.exe"
ls -lh "$DIST/$NAME-linux-amd64.tar.gz" "$DIST/$NAME-windows-amd64.zip" "$DIST/SHA256SUMS.txt"
[[ -f "$DIST/GitHubGreen-$VERSION-android.apk" ]] && ls -lh "$DIST/GitHubGreen-$VERSION-android.apk"
cat "$DIST/SHA256SUMS.txt"

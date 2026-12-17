#!/usr/bin/env bash
# Build checks and unit tests for the Windows C# client and its Core library.
# Runs on Linux (cross-targeted WinForms compile) and on Windows (real target).
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"
VERSION="$(tr -d '[:space:]' < VERSION)"
DOTNET="${DOTNET:-$(command -v dotnet || true)}"
if [[ -z "$DOTNET" && -x "${HOME}/tools/dotnet/dotnet" ]]; then
  DOTNET="${HOME}/tools/dotnet/dotnet"
fi
if [[ -z "$DOTNET" || ! -x "$DOTNET" ]]; then
  echo "缺少 .NET 8 SDK：请安装 dotnet 或用 DOTNET=/path/to/dotnet 指定。" >&2
  exit 1
fi

echo "==> dotnet test (Core 单元测试, net8.0)"
"$DOTNET" test "$ROOT/windows/tests/GitHubGreen.Core.Tests/GitHubGreen.Core.Tests.csproj" \
  -c Release -f net8.0 --nologo -p:Version="$VERSION"

if [[ "${RUN_NET48_TESTS:-auto}" == "1" || ( "${RUN_NET48_TESTS:-auto}" == "auto" && "$(uname -s)" == MINGW* ) ]]; then
  echo "==> dotnet test (Core 单元测试, .NET Framework 4.8)"
  "$DOTNET" test "$ROOT/windows/tests/GitHubGreen.Core.Tests/GitHubGreen.Core.Tests.csproj" \
    -c Release -f net48 --nologo -p:Version="$VERSION"
fi

echo "==> dotnet build (WinForms 客户端 net48)"
"$DOTNET" build "$ROOT/windows/src/GitHubGreen.App/GitHubGreen.App.csproj" \
  -c Release --nologo -p:Version="$VERSION"

echo "==> Android WebView JS syntax"
if command -v node >/dev/null 2>&1; then
  node --check android/app/src/main/assets/www/app.js
fi

echo "全部检查通过。"

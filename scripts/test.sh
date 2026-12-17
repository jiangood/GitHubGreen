#!/usr/bin/env bash
# Static checks, unit tests (including race detector) and cross-build checks.
# For the live end-to-end test (needs network), run: scripts/e2e.sh
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"
GO="${GO:-go}"
VERSION="$(tr -d '[:space:]' < VERSION)"

echo "==> gofmt"
UNFORMATTED="$(gofmt -l *.go)"
if [[ -n "$UNFORMATTED" ]]; then
  echo "以下文件未执行 gofmt: $UNFORMATTED" >&2
  exit 1
fi

echo "==> go vet (linux + windows)"
"$GO" vet ./...
GOOS=windows GOARCH=amd64 CGO_ENABLED=0 "$GO" vet ./...

echo "==> go test -race"
"$GO" test -race -count=1 ./...

echo "==> Linux tray D-Bus test"
if command -v dbus-run-session >/dev/null 2>&1; then
  dbus-run-session -- "$GO" test -run TestLinuxTrayDBus -count=1 .
fi

echo "==> JS syntax"
if command -v node >/dev/null 2>&1; then
  node --check web/app.js
  node --check android/app/src/main/assets/www/app.js
fi

echo "==> cross build check"
TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT
CGO_ENABLED=0 GOOS=linux GOARCH=amd64 "$GO" build -trimpath -buildvcs=false -ldflags "-s -w -X main.version=$VERSION" -o "$TMP/github-green" .
CGO_ENABLED=0 GOOS=windows GOARCH=amd64 "$GO" build -trimpath -buildvcs=false -ldflags "-s -w -X main.version=$VERSION" -o "$TMP/GitHubGreen.exe" .
CGO_ENABLED=0 GOOS=windows GOARCH=amd64 "$GO" build -trimpath -buildvcs=false -ldflags "-s -w -X main.version=$VERSION -H windowsgui" -o "$TMP/GitHubGreen-Desktop.exe" .
file "$TMP/github-green" "$TMP/GitHubGreen.exe" "$TMP/GitHubGreen-Desktop.exe"
echo "全部检查通过。"

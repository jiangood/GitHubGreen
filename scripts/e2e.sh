#!/usr/bin/env bash
# End-to-end test for GitHubGreen. Requires network access to GitHub, jq, curl,
# git and unzip. By default tests the workspace binary; override with BIN=...
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
BIN="${BIN:-$ROOT/github-green}"
if [[ ! -x "$BIN" ]]; then
  echo "找不到可执行文件: $BIN（先运行 scripts/build.sh，或用 BIN=... 指定）" >&2
  exit 1
fi
for tool in curl jq git unzip; do
  command -v "$tool" >/dev/null || { echo "缺少依赖: $tool" >&2; exit 1; }
done

TMP="$(mktemp -d "${TMPDIR:-/tmp}/githubgreen-e2e.XXXXXX")"
KEEP="${KEEP:-0}"
APP_PID=""
BASE=""
cleanup() {
  if [[ -n "$APP_PID" ]] && kill -0 "$APP_PID" 2>/dev/null; then
    kill -TERM "$APP_PID" 2>/dev/null || true
    wait "$APP_PID" 2>/dev/null || true
  fi
  if [[ "$KEEP" == "1" ]]; then
    echo "保留测试目录: $TMP"
  else
    rm -rf "$TMP"
  fi
}
trap cleanup EXIT

pass() { printf '  \033[32mPASS\033[0m %s\n' "$*"; }
info() { printf '\n\033[1m%s\033[0m\n' "$*"; }
fail() { printf '  \033[31mFAIL\033[0m %s\n' "$*" >&2; exit 1; }
pick_port() {
  python3 - <<'PY'
import socket
s = socket.socket()
s.bind(("127.0.0.1", 0))
print(s.getsockname()[1])
s.close()
PY
}

post() { # post <path> <json>
  curl -fsS --max-time 110 -X POST \
    -H 'X-GitHubGreen: 1' -H 'Content-Type: application/json' \
    -d "$2" "$BASE$1"
}
post_status() { # post_status <path> <json> -> http code
  curl -sS --max-time 30 -o "$TMP/last-response.json" -w '%{http_code}' -X POST \
    -H 'X-GitHubGreen: 1' -H 'Content-Type: application/json' \
    -d "$2" "$BASE$1"
}

mkdir -p "$TMP/home" "$TMP/cli-home"
printf '\xef\xbb\xbf127.0.0.1 localhost\n# user entry kept by e2e\n' > "$TMP/hosts"
cp "$TMP/hosts" "$TMP/hosts.seed"
export HOME="$TMP/home"
git config --global user.name "E2E Tester"
git config --global user.email "e2e@example.invalid"

CONTROL_PORT="$(pick_port)"
PROXY_PORT="$(pick_port)"
NEW_PROXY_PORT="$(pick_port)"
while [[ "$NEW_PROXY_PORT" == "$PROXY_PORT" ]]; do NEW_PROXY_PORT="$(pick_port)"; done
BASE="http://127.0.0.1:$CONTROL_PORT"

info "0. 启动控制台（数据目录 $TMP/data）"
env HOME="$TMP/home" GITHUBGREEN_HOSTS_FILE="$TMP/hosts" \
  "$BIN" --no-open --no-tray --port "$CONTROL_PORT" --data-dir "$TMP/data" >"$TMP/server.log" 2>&1 &
APP_PID=$!
for _ in $(seq 1 50); do
  if curl -fsS --max-time 1 "$BASE/api/health" >/dev/null 2>&1; then break; fi
  sleep 0.15
done
curl -fsS "$BASE/api/health" | jq -e '.name == "GitHubGreen"' >/dev/null
pass "服务启动，仅监听 127.0.0.1:$CONTROL_PORT"

info "1. 初始状态与安全校验"
STATE="$(curl -fsS "$BASE/api/state")"
jq -e '.proxy.running == false and .hosts.applied == false and (.downloads | length) == 0' <<<"$STATE" >/dev/null
pass "初始状态：代理未启动、Hosts 未写入、无下载任务"
CODE="$(curl -sS -o /dev/null -w '%{http_code}' -X POST -H 'Content-Type: application/json' -d '{}' "$BASE/api/proxy/start")"
[[ "$CODE" == "403" ]] || fail "缺少 X-GitHubGreen 头的 POST 应返回 403，实际 $CODE"
pass "CSRF 防护：无自定义请求头的 POST 被拒绝 (403)"
CODE="$(curl -sS -o /dev/null -w '%{http_code}' -H 'Host: evil.example' "$BASE/api/health")"
[[ "$CODE" == "403" ]] || fail "非本机 Host 应返回 403，实际 $CODE"
pass "Host 校验：非本机 Host 被拒绝 (403)"

info "2. 设置代理端口（$PROXY_PORT）"
RESP="$(post /api/settings "{\"proxyPort\":$PROXY_PORT,\"autoAccelerate\":false,\"customMirrors\":[]}")"
jq -e --argjson p "$PROXY_PORT" '.state.settings.proxyPort == $p' <<<"$RESP" >/dev/null
pass "代理端口已保存为 $PROXY_PORT"
CODE="$(post_status /api/settings '{"proxyPort":80,"autoAccelerate":false,"customMirrors":[]}')"
[[ "$CODE" == "409" ]] || fail "非法端口应返回 409，实际 $CODE"
pass "非法端口 80 被拒绝 (409)"

info "3. 一键加速：测速 + 本地代理 + Git 配置"
RESP="$(post /api/accelerate '{}')"
jq -e '.ok == true' <<<"$RESP" >/dev/null || { jq '.steps' <<<"$RESP"; fail "一键加速失败"; }
jq -e '.state.proxy.running == true and .state.git.managed == true and .state.git.backedUp == true' <<<"$RESP" >/dev/null
OK_DOMAINS="$(jq '[.state.scan.domains[] | select(.ok)] | length' <<<"$RESP")"
OK_MIRRORS="$(jq '[.state.mirrors[] | select(.ok)] | length' <<<"$RESP")"
[[ "$OK_DOMAINS" -ge 1 ]] || fail "没有可用的 GitHub 线路"
[[ "$OK_MIRRORS" -ge 1 ]] || fail "没有可用的下载镜像"
pass "可用线路 $OK_DOMAINS/12，可用镜像 $OK_MIRRORS/5"
jq -r '.steps[] | "    · \(.label): \(.detail)"' <<<"$RESP"
jq -e --argjson p "$PROXY_PORT" '.state.proxy.addr == ("127.0.0.1:" + ($p|tostring))' <<<"$RESP" >/dev/null
pass "本地代理监听 127.0.0.1:$PROXY_PORT"
GIT_PROXY="$(git config --global --get http.https://github.com.proxy)"
[[ "$GIT_PROXY" == "http://127.0.0.1:$PROXY_PORT" ]] || fail "Git 代理配置错误: $GIT_PROXY"
pass "Git 全局代理已指向 $GIT_PROXY（原配置已备份）"

info "4. 通过本地代理真实访问 GitHub"
PAC="$(curl -fsS "http://127.0.0.1:$PROXY_PORT/pac")"
grep -q "PROXY 127.0.0.1:$PROXY_PORT; DIRECT" <<<"$PAC" || fail "PAC 内容错误"
pass "PAC 自动分流脚本可访问，仅代理 GitHub 域名"
ZEN="$(curl -fsS --max-time 25 -x "http://127.0.0.1:$PROXY_PORT" https://api.github.com/zen)"
[[ -n "$ZEN" ]] || fail "通过代理访问 api.github.com 失败"
pass "通过代理访问 api.github.com 成功：$ZEN"
curl -fsS --max-time 25 -x "http://127.0.0.1:$PROXY_PORT" https://raw.githubusercontent.com/521xueweihan/GitHub520/main/hosts -o "$TMP/raw-hosts.txt"
RAW_HEAD="$(head -1 "$TMP/raw-hosts.txt")"
[[ "$RAW_HEAD" == "# GitHub520 Host Start" ]] || fail "通过代理读取 raw 文件失败: $RAW_HEAD"
pass "通过代理读取 raw.githubusercontent.com 成功"
STATE="$(curl -fsS "$BASE/api/state")"
jq -e '.proxy.total >= 2 and .proxy.bytesDown > 1000 and .proxy.bytesUp > 0' <<<"$STATE" >/dev/null || fail "代理流量统计未更新"
pass "代理统计已记录：$(jq -r '.proxy | "连接 \(.total)，下行 \(.bytesDown) 字节，上行 \(.bytesUp) 字节"' <<<"$STATE")"

info "5. Git clone 自动走加速通道"
# Real networks can lose a single connection mid-handshake; like a user would,
# retry a couple of times before declaring failure.
CLONE_OK=0
CLONE_ATTEMPTS=0
for CLONE_ATTEMPTS in 1 2 3; do
  rm -rf "$TMP/clone"
  if git clone --depth 1 https://github.com/octocat/Hello-World.git "$TMP/clone" >"$TMP/clone.log" 2>&1; then
    CLONE_OK=1
    break
  fi
  printf '  git clone 第 %d 次尝试失败: %s\n' "$CLONE_ATTEMPTS" "$(tail -1 "$TMP/clone.log")" >&2
  sleep 2
done
if [[ "$CLONE_OK" != "1" ]]; then
  sed -n '1,20p' "$TMP/clone.log" >&2
  fail "git clone 失败（已尝试 $CLONE_ATTEMPTS 次）"
fi
[[ -f "$TMP/clone/README" ]] || fail "git clone 未得到 README"
pass "git clone https://github.com/octocat/Hello-World.git 成功（第 $CLONE_ATTEMPTS 次尝试），README: $(tr -d '\n' < "$TMP/clone/README")"

info "6. Hosts 写入 / 移除 / 恢复"
RESP="$(post /api/hosts/apply '{}')"
jq -e '.hosts.applied == true and .hosts.entries >= 1 and (.hosts.backups | length) == 1' <<<"$RESP" >/dev/null || fail "Hosts 写入状态异常"
BACKUP="$(jq -r '.hosts.backups[0].name' <<<"$RESP")"
grep -q '# GitHubGreen Start' "$TMP/hosts" || fail "Hosts 缺少开始标记"
grep -q '# user entry kept by e2e' "$TMP/hosts" || fail "Hosts 用户内容丢失"
ENTRIES="$(jq -r '.hosts.entries' <<<"$RESP")"
pass "Hosts 已写入 $ENTRIES 条优选记录，原内容保留，自动备份: $BACKUP"
RESP="$(post /api/hosts/remove '{}')"
jq -e '.hosts.applied == false' <<<"$RESP" >/dev/null
! grep -q '# GitHubGreen' "$TMP/hosts" || fail "Hosts 移除后仍残留标记"
grep -q '# user entry kept by e2e' "$TMP/hosts" || fail "Hosts 移除时破坏了用户内容"
pass "仅移除 GitHubGreen 区块，用户 Hosts 内容保持不变"
RESP="$(post /api/hosts/restore "{\"name\":\"$BACKUP\"}")"
jq -e '.hosts.applied == false' <<<"$RESP" >/dev/null
cmp -s "$TMP/hosts" "$TMP/hosts.seed" || fail "恢复备份后 Hosts 与初始内容不一致"
pass "从自动备份恢复成功，Hosts 与初始内容逐字节一致"

info "7. 链接转换"
RESP="$(post /api/convert '{"url":"github.com/octocat/Hello-World/archive/refs/heads/master.zip"}')"
jq -e '.isGitHub == true and .targetHost == "github.com" and .input == "https://github.com/octocat/Hello-World/archive/refs/heads/master.zip"' <<<"$RESP" >/dev/null
jq -e '.recommended >= 0 and .candidates[.recommended].available == true' <<<"$RESP" >/dev/null || fail "未选出可用推荐链接"
jq -e '.candidates[-1].direct == true and .candidates[-1].available == true' <<<"$RESP" >/dev/null
RECO_NAME="$(jq -r '.candidates[.recommended].name' <<<"$RESP")"
RECO_URL="$(jq -r '.candidates[.recommended].url' <<<"$RESP")"
pass "推荐通道: $RECO_NAME -> $RECO_URL"
CODE="$(post_status /api/convert '{"url":"https://user:secret@github.com/o/r/archive.zip"}')"
[[ "$CODE" == "400" ]] || fail "带凭据的链接应返回 400，实际 $CODE"
pass "带账号/Token 的链接被拒绝 (400)"

info "8. 内置下载器（自动选择镜像）"
RESP="$(post /api/download '{"url":"https://github.com/octocat/Hello-World/archive/refs/heads/master.zip","mirror":"auto"}')"
TASK_ID="$(jq -r '.task.id' <<<"$RESP")"
[[ -n "$TASK_ID" && "$TASK_ID" != "null" ]] || fail "创建下载任务失败"
STATUS="downloading"
for _ in $(seq 1 300); do
  STATE="$(curl -fsS "$BASE/api/state")"
  STATUS="$(jq -r --arg id "$TASK_ID" '.downloads[] | select(.id == $id) | .status' <<<"$STATE")"
  [[ "$STATUS" != "downloading" ]] && break
  sleep 0.2
done
[[ "$STATUS" == "done" ]] || { jq --arg id "$TASK_ID" '.downloads[] | select(.id == $id)' <<<"$STATE"; fail "下载未完成: $STATUS"; }
DL_PATH="$(jq -r --arg id "$TASK_ID" '.downloads[] | select(.id == $id) | .path' <<<"$STATE")"
DL_SRC="$(jq -r --arg id "$TASK_ID" '.downloads[] | select(.id == $id) | .source' <<<"$STATE")"
unzip -t "$DL_PATH" >/dev/null || fail "下载的 ZIP 文件损坏: $DL_PATH"
pass "下载完成: $DL_PATH（来源 $DL_SRC，ZIP 校验通过）"

info "9. 修改代理端口（运行中热切换）"
RESP="$(post /api/settings "{\"proxyPort\":$NEW_PROXY_PORT,\"autoAccelerate\":false,\"customMirrors\":[\"https://mirror.example.invalid/{url}\"]}")"
jq -e --argjson p "$NEW_PROXY_PORT" '.state.proxy.running == true and .state.proxy.addr == ("127.0.0.1:" + ($p|tostring)) and .state.settings.proxyPort == $p' <<<"$RESP" >/dev/null || { echo "$RESP" | jq '.state.proxy,.state.settings'; fail "端口未热切换"; }
jq -e '[.state.mirrors[] | select(.builtin == false) | .template] == ["https://mirror.example.invalid/{url}"]' <<<"$RESP" >/dev/null || fail "自定义镜像校验/写入异常"
CODE="$(post_status /api/settings '{"proxyPort":17890,"autoAccelerate":false,"customMirrors":["bad://mirror"]}')"
[[ "$CODE" == "409" ]] || fail "非法自定义镜像应返回 409，实际 $CODE"
pass "非法自定义镜像被拒绝 (409)"
if curl -fsS --max-time 2 -x "http://127.0.0.1:$PROXY_PORT" https://api.github.com/zen >/dev/null 2>&1; then
  fail "旧端口 $PROXY_PORT 仍然可用"
fi
NEW_ZEN="$(curl -fsS --max-time 25 -x "http://127.0.0.1:$NEW_PROXY_PORT" https://api.github.com/zen || true)"
[[ -n "$NEW_ZEN" ]] || fail "新端口 $NEW_PROXY_PORT 无法代理"
GIT_PROXY="$(git config --global --get http.https://github.com.proxy)"
[[ "$GIT_PROXY" == "http://127.0.0.1:$NEW_PROXY_PORT" ]] || fail "端口切换后 Git 配置未同步: $GIT_PROXY"
pass "代理已从 $PROXY_PORT 热切换到 $NEW_PROXY_PORT，旧端口关闭，Git 配置已同步"

info "10. 停止加速并还原 Git 配置"
RESP="$(post /api/accelerate/stop '{}')"
jq -e '.ok == true and .state.proxy.running == false and .state.git.managed == false' <<<"$RESP" >/dev/null
if git config --global --get http.https://github.com.proxy >/dev/null 2>&1; then
  fail "停止加速后 Git 代理配置仍残留"
fi
[[ "$(git config --global --get user.name)" == "E2E Tester" ]] || fail "原有 Git 配置被破坏"
pass "本地代理已停止，Git 代理配置已完全还原，无关 Git 配置保持不变"

info "11. 优雅退出"
kill -TERM "$APP_PID"
wait "$APP_PID" || true
APP_PID=""
grep -q 'GitHubGreen stopped' "$TMP/server.log" || fail "服务未记录正常退出日志"
pass "SIGTERM 后优雅退出并写入停止日志"

info "12. 命令行 CLI：scan / hosts / download"
CLI_DATA="$TMP/cli-data"
CLI_HOSTS="$TMP/cli-hosts"
printf '127.0.0.1 localhost\n# cli user entry\n' > "$CLI_HOSTS"
env HOME="$TMP/cli-home" "$BIN" scan --json --data-dir "$CLI_DATA" >"$TMP/cli-scan.json" 2>"$TMP/cli-scan.err"
jq -e '(.domains | map(select(.ok)) | length) >= 1' "$TMP/cli-scan.json" >/dev/null || fail "CLI scan 未返回可用线路"
CLI_OK="$(jq '[.domains[] | select(.ok)] | length' "$TMP/cli-scan.json")"
pass "CLI scan 输出有效 JSON：$CLI_OK/12 条可用线路"
env HOME="$TMP/cli-home" GITHUBGREEN_HOSTS_FILE="$CLI_HOSTS" "$BIN" hosts apply --data-dir "$CLI_DATA" >"$TMP/cli-hosts-apply.log"
grep -q '# GitHubGreen Start' "$CLI_HOSTS" || fail "CLI hosts apply 未写入标记"
env HOME="$TMP/cli-home" GITHUBGREEN_HOSTS_FILE="$CLI_HOSTS" "$BIN" hosts status --json --data-dir "$CLI_DATA" >"$TMP/cli-hosts-status.json"
jq -e '.applied == true and .entries >= 1' "$TMP/cli-hosts-status.json" >/dev/null
env HOME="$TMP/cli-home" GITHUBGREEN_HOSTS_FILE="$CLI_HOSTS" "$BIN" hosts remove --data-dir "$CLI_DATA" >"$TMP/cli-hosts-remove.log"
! grep -q '# GitHubGreen' "$CLI_HOSTS" || fail "CLI hosts remove 未清理标记"
grep -q '# cli user entry' "$CLI_HOSTS" || fail "CLI hosts remove 破坏用户内容"
pass "CLI hosts apply/status/remove 全部正常"
env HOME="$TMP/cli-home" "$BIN" download --data-dir "$CLI_DATA" --out "$TMP/cli-dl" \
  "https://github.com/octocat/Hello-World/archive/refs/heads/master.zip" >"$TMP/cli-download.log" 2>&1 || { cat "$TMP/cli-download.log"; fail "CLI download 失败"; }
[[ -f "$TMP/cli-dl/master.zip" ]] || fail "CLI download 未生成文件"
unzip -t "$TMP/cli-dl/master.zip" >/dev/null || fail "CLI 下载的 ZIP 损坏"
pass "CLI download 完成并通过 ZIP 校验: $TMP/cli-dl/master.zip"

printf '\n\033[32m全部端到端测试通过。\033[0m\n'

package main

import (
	"bytes"
	"encoding/json"
	"io"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"testing"
	"time"
)

func newTestApp(t *testing.T) (*App, appPaths) {
	t.Helper()
	isolateGitEnvironment(t)
	root := t.TempDir()
	paths := appPaths{
		DataDir:      filepath.Join(root, "data"),
		DownloadsDir: filepath.Join(root, "downloads"),
		BackupsDir:   filepath.Join(root, "backups"),
		LogsDir:      filepath.Join(root, "logs"),
		HostsPath:    filepath.Join(root, "hosts"),
		Executable:   filepath.Join(root, "github-green"),
		ExecDir:      root,
		Portable:     true,
	}
	for _, dir := range []string{paths.DataDir, paths.DownloadsDir, paths.BackupsDir, paths.LogsDir} {
		if err := os.MkdirAll(dir, 0o755); err != nil {
			t.Fatal(err)
		}
	}
	hostsSeed := "\ufeff127.0.0.1 localhost\n# user entry\n"
	if err := os.WriteFile(paths.HostsPath, []byte(hostsSeed), 0o644); err != nil {
		t.Fatal(err)
	}
	app, err := NewApp("test-version", paths)
	if err != nil {
		t.Fatalf("NewApp() error = %v", err)
	}
	app.ProxyStop()
	return app, paths
}

func doRequest(t *testing.T, client *http.Client, method, url string, body any, csrf bool) (*http.Response, []byte) {
	t.Helper()
	var reader io.Reader
	if body != nil {
		data, err := json.Marshal(body)
		if err != nil {
			t.Fatal(err)
		}
		reader = bytes.NewReader(data)
	}
	req, err := http.NewRequest(method, url, reader)
	if err != nil {
		t.Fatal(err)
	}
	if method == http.MethodPost {
		req.Header.Set("Content-Type", "application/json")
		if csrf {
			req.Header.Set("X-GitHubGreen", "1")
		}
	}
	resp, err := client.Do(req)
	if err != nil {
		t.Fatalf("%s %s error = %v", method, url, err)
	}
	defer resp.Body.Close()
	data, _ := io.ReadAll(resp.Body)
	return resp, data
}

func TestServerStaticFilesAndSecurityHeaders(t *testing.T) {
	app, _ := newTestApp(t)
	handler := NewServer(app)

	req := httptest.NewRequest(http.MethodGet, "http://127.0.0.1:17891/", nil)
	rec := httptest.NewRecorder()
	handler.ServeHTTP(rec, req)
	if rec.Code != http.StatusOK {
		t.Fatalf("GET / status = %d", rec.Code)
	}
	body := rec.Body.String()
	if !strings.Contains(body, "GitHubGreen") || !strings.Contains(body, `id="btn-accelerate"`) {
		t.Fatalf("index.html content looks wrong")
	}
	if csp := rec.Header().Get("Content-Security-Policy"); !strings.Contains(csp, "script-src 'self'") || !strings.Contains(csp, "frame-ancestors 'none'") {
		t.Fatalf("unexpected CSP: %q", csp)
	}
	if rec.Header().Get("X-Content-Type-Options") != "nosniff" || rec.Header().Get("X-Frame-Options") != "DENY" {
		t.Fatalf("security headers missing: %v", rec.Header())
	}

	req = httptest.NewRequest(http.MethodGet, "http://127.0.0.1:17891/app.js", nil)
	rec = httptest.NewRecorder()
	handler.ServeHTTP(rec, req)
	if rec.Code != http.StatusOK || !strings.Contains(rec.Header().Get("Content-Type"), "javascript") {
		t.Fatalf("app.js not served correctly: %d %q", rec.Code, rec.Header().Get("Content-Type"))
	}

	// DNS-rebinding-style Host headers are rejected.
	req = httptest.NewRequest(http.MethodGet, "http://evil.example:17891/api/health", nil)
	req.Host = "evil.example:17891"
	rec = httptest.NewRecorder()
	handler.ServeHTTP(rec, req)
	if rec.Code != http.StatusForbidden {
		t.Fatalf("evil Host status = %d, want 403", rec.Code)
	}
	for _, host := range []string{"127.0.0.1:17891", "localhost:17891", "[::1]:17891"} {
		if !validLocalHost(host) {
			t.Errorf("validLocalHost(%q) = false", host)
		}
	}
}

func TestServerStateCSRFAndActions(t *testing.T) {
	app, paths := newTestApp(t)
	server := httptest.NewServer(NewServer(app))
	defer server.Close()
	client := server.Client()

	// State includes expected defaults.
	resp, body := doRequest(t, client, http.MethodGet, server.URL+"/api/state", nil, false)
	if resp.StatusCode != http.StatusOK {
		t.Fatalf("state status = %d body=%s", resp.StatusCode, body)
	}
	var st StateResponse
	if err := json.Unmarshal(body, &st); err != nil {
		t.Fatalf("decode state: %v", err)
	}
	if st.Version != "test-version" || st.Proxy.Running || st.Hosts.Applied || st.Hosts.Path != paths.HostsPath {
		t.Fatalf("unexpected state: %+v", st)
	}
	if len(st.Mirrors) != len(builtinMirrorDefs) || len(st.Downloads) != 0 || st.Settings.ProxyPort != defaultProxyPort {
		t.Fatalf("defaults wrong: mirrors=%d downloads=%d port=%d", len(st.Mirrors), len(st.Downloads), st.Settings.ProxyPort)
	}
	if resp.Header.Get("Cache-Control") != "no-store" {
		t.Fatalf("API state should not be cached")
	}

	// CSRF protection: POST without the custom header is rejected.
	resp, body = doRequest(t, client, http.MethodPost, server.URL+"/api/convert", map[string]string{"url": "https://github.com/a/b.zip"}, false)
	if resp.StatusCode != http.StatusForbidden {
		t.Fatalf("POST without header status = %d, want 403 (%s)", resp.StatusCode, body)
	}

	// Link conversion without a scan: only the direct candidate, marked available.
	resp, body = doRequest(t, client, http.MethodPost, server.URL+"/api/convert", map[string]string{"url": "github.com/octocat/Hello-World/archive/refs/heads/master.zip"}, true)
	if resp.StatusCode != http.StatusOK {
		t.Fatalf("convert status = %d body=%s", resp.StatusCode, body)
	}
	var conv ConvertResponse
	if err := json.Unmarshal(body, &conv); err != nil {
		t.Fatal(err)
	}
	if conv.Input != "https://github.com/octocat/Hello-World/archive/refs/heads/master.zip" || conv.Recommended != len(conv.Candidates)-1 {
		t.Fatalf("unexpected conversion: %+v", conv)
	}
	direct := conv.Candidates[conv.Recommended]
	if !direct.Direct || !direct.Available {
		t.Fatalf("direct candidate should be recommended and available: %+v", direct)
	}

	// Token-bearing URLs are rejected with a clear error.
	resp, body = doRequest(t, client, http.MethodPost, server.URL+"/api/convert", map[string]string{"url": "https://x-access-token:abc@github.com/o/private/archive.zip"}, true)
	if resp.StatusCode != http.StatusBadRequest || !strings.Contains(string(body), "Token") {
		t.Fatalf("credential URL not rejected properly: %d %s", resp.StatusCode, body)
	}

	// Inject scan results (avoids real network in this unit test) and apply hosts.
	app.mu.Lock()
	app.scan = &ScanResult{
		At:         time.Now().UnixMilli(),
		DurationMs: 10,
		Domains: []DomainResult{
			{Domain: "github.com", IP: "140.82.112.4", LatencyMs: 50, Source: "test", OK: true},
			{Domain: "api.github.com", IP: "140.82.112.6", LatencyMs: 60, Source: "test", OK: true},
		},
	}
	app.proxy.UpdateIPs(buildIPMap(app.scan))
	app.mu.Unlock()

	resp, body = doRequest(t, client, http.MethodPost, server.URL+"/api/hosts/apply", map[string]any{}, true)
	if resp.StatusCode != http.StatusOK {
		t.Fatalf("hosts apply status = %d body=%s", resp.StatusCode, body)
	}
	if err := json.Unmarshal(body, &st); err != nil {
		t.Fatal(err)
	}
	if !st.Hosts.Applied || st.Hosts.Entries != 2 || len(st.Hosts.Backups) != 1 {
		t.Fatalf("hosts state after apply: %+v", st.Hosts)
	}
	hostsBytes, _ := os.ReadFile(paths.HostsPath)
	if !strings.Contains(string(hostsBytes), "140.82.112.4") || !strings.Contains(string(hostsBytes), "# user entry") {
		t.Fatalf("hosts file after apply:\n%s", hostsBytes)
	}
	backupName := st.Hosts.Backups[0].Name

	// Remove only our block.
	resp, body = doRequest(t, client, http.MethodPost, server.URL+"/api/hosts/remove", map[string]any{}, true)
	if resp.StatusCode != http.StatusOK {
		t.Fatalf("hosts remove status = %d body=%s", resp.StatusCode, body)
	}
	hostsBytes, _ = os.ReadFile(paths.HostsPath)
	if hasManagedBlock(string(hostsBytes)) || !strings.Contains(string(hostsBytes), "# user entry") {
		t.Fatalf("hosts file after remove:\n%s", hostsBytes)
	}

	// Restore the backup taken before apply: user entry only, no managed block.
	resp, body = doRequest(t, client, http.MethodPost, server.URL+"/api/hosts/restore", map[string]string{"name": backupName}, true)
	if resp.StatusCode != http.StatusOK {
		t.Fatalf("hosts restore status = %d body=%s", resp.StatusCode, body)
	}
	if err := json.Unmarshal(body, &st); err != nil {
		t.Fatal(err)
	}
	if st.Hosts.Applied {
		t.Fatalf("restoring pre-apply backup should leave hosts unapplied: %+v", st.Hosts)
	}
	// Each write (apply, remove, restore) creates a safety backup, so 3 remain.
	if len(st.Hosts.Backups) != 3 {
		t.Fatalf("backups after restore = %d, want 3", len(st.Hosts.Backups))
	}
	// Invalid backup names are rejected.
	resp, _ = doRequest(t, client, http.MethodPost, server.URL+"/api/hosts/restore", map[string]string{"name": "../state.json"}, true)
	if resp.StatusCode != http.StatusConflict {
		t.Fatalf("invalid backup name status = %d, want 409", resp.StatusCode)
	}

	// Proxy start/stop on a free port.
	port := freeTCPPort(t)
	resp, body = doRequest(t, client, http.MethodPost, server.URL+"/api/settings", map[string]any{
		"proxyPort": port, "autoAccelerate": false, "customMirrors": []string{"https://custom.example/"},
	}, true)
	if resp.StatusCode != http.StatusOK {
		t.Fatalf("settings save status = %d body=%s", resp.StatusCode, body)
	}
	var settingsResp struct {
		State   StateResponse `json:"state"`
		Warning string        `json:"warning"`
	}
	if err := json.Unmarshal(body, &settingsResp); err != nil {
		t.Fatal(err)
	}
	if settingsResp.State.Settings.ProxyPort != port || len(settingsResp.State.Settings.CustomMirrors) != 1 {
		t.Fatalf("settings not applied: %+v", settingsResp.State.Settings)
	}
	customFound := false
	for _, m := range settingsResp.State.Mirrors {
		if m.Template == "https://custom.example/{url}" && !m.Builtin {
			customFound = true
		}
	}
	if !customFound {
		t.Fatalf("custom mirror not added to state: %+v", settingsResp.State.Mirrors)
	}

	// Invalid port is rejected without changing settings.
	resp, _ = doRequest(t, client, http.MethodPost, server.URL+"/api/settings", map[string]any{"proxyPort": 80, "customMirrors": []string{}}, true)
	if resp.StatusCode != http.StatusConflict {
		t.Fatalf("invalid port status = %d, want 409", resp.StatusCode)
	}

	resp, body = doRequest(t, client, http.MethodPost, server.URL+"/api/proxy/start", map[string]any{}, true)
	if resp.StatusCode != http.StatusOK {
		t.Fatalf("proxy start status = %d body=%s", resp.StatusCode, body)
	}
	if err := json.Unmarshal(body, &st); err != nil {
		t.Fatal(err)
	}
	if !st.Proxy.Running || st.Proxy.Addr != "127.0.0.1:"+strconv.Itoa(port) || st.Proxy.PACURL != "http://127.0.0.1:"+strconv.Itoa(port)+"/pac" {
		t.Fatalf("proxy state after start: %+v", st.Proxy)
	}
	// PAC is reachable while running.
	pacResp, err := client.Get(st.Proxy.PACURL)
	if err != nil {
		t.Fatalf("GET PAC: %v", err)
	}
	pacBody, _ := io.ReadAll(pacResp.Body)
	pacResp.Body.Close()
	if !strings.Contains(string(pacBody), "PROXY 127.0.0.1:"+strconv.Itoa(port)) {
		t.Fatalf("PAC body wrong: %s", pacBody)
	}
	resp, body = doRequest(t, client, http.MethodPost, server.URL+"/api/proxy/stop", map[string]any{}, true)
	if resp.StatusCode != http.StatusOK {
		t.Fatalf("proxy stop status = %d body=%s", resp.StatusCode, body)
	}
	if err := json.Unmarshal(body, &st); err != nil || st.Proxy.Running {
		t.Fatalf("proxy should be stopped: %+v err=%v", st.Proxy, err)
	}

	// Unknown API and wrong methods return JSON errors.
	resp, _ = doRequest(t, client, http.MethodPost, server.URL+"/api/nope", map[string]any{}, true)
	if resp.StatusCode != http.StatusNotFound {
		t.Fatalf("unknown API status = %d", resp.StatusCode)
	}
	resp, _ = doRequest(t, client, http.MethodGet, server.URL+"/api/scan", nil, false)
	if resp.StatusCode != http.StatusMethodNotAllowed {
		t.Fatalf("GET /api/scan status = %d, want 405", resp.StatusCode)
	}

	// Quit endpoint asks the host process to shut down cleanly.
	resp, body = doRequest(t, client, http.MethodPost, server.URL+"/api/quit", map[string]any{}, true)
	if resp.StatusCode != http.StatusOK {
		t.Fatalf("quit status = %d body=%s", resp.StatusCode, body)
	}
	select {
	case <-app.Quit():
	case <-time.After(time.Second):
		t.Fatalf("quit request did not close the quit channel")
	}
}

func TestCleanupOnShutdownStopsProxyAndRestoresGit(t *testing.T) {
	app, _ := newTestApp(t)
	port := freeTCPPort(t)
	app.mu.Lock()
	app.settings.ProxyPort = port
	app.scan = &ScanResult{Domains: []DomainResult{{Domain: "github.com", IP: "140.82.112.4", OK: true}}}
	app.proxy.UpdateIPs(buildIPMap(app.scan))
	app.mu.Unlock()

	if err := app.ProxyStart(); err != nil {
		t.Fatalf("ProxyStart() error = %v", err)
	}
	if err := app.GitApply(); err != nil {
		t.Fatalf("GitApply() error = %v", err)
	}
	st := app.State()
	if !st.Proxy.Running || !st.Git.Managed {
		t.Fatalf("precondition failed: proxy=%v git=%+v", st.Proxy.Running, st.Git)
	}

	app.CleanupOnShutdown()
	st = app.State()
	if st.Proxy.Running {
		t.Fatalf("proxy should be stopped after cleanup")
	}
	if st.Git.Managed || st.Git.BackedUp {
		t.Fatalf("git config should be restored after cleanup: %+v", st.Git)
	}
	if vals := mustGitGetAll(t, gitKeyForDomain("github.com")); len(vals) != 0 {
		t.Fatalf("git proxy key still present after cleanup: %#v", vals)
	}
	// A second cleanup is harmless (e.g. signal arrives right after quit).
	app.CleanupOnShutdown()
}

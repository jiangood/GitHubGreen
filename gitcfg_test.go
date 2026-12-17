package main

import (
	"os"
	"path/filepath"
	"reflect"
	"testing"
)

func isolateGitEnvironment(t *testing.T) string {
	t.Helper()
	if !gitInstalled() {
		t.Skip("git is not installed")
	}
	home := t.TempDir()
	t.Setenv("HOME", home)
	t.Setenv("USERPROFILE", home)
	t.Setenv("GIT_CONFIG_GLOBAL", filepath.Join(home, ".gitconfig"))
	t.Setenv("GIT_CONFIG_NOSYSTEM", "1")
	t.Setenv("XDG_CONFIG_HOME", filepath.Join(home, ".config"))
	return home
}

func TestApplyAndRevertGitProxyRestoresOriginalValues(t *testing.T) {
	isolateGitEnvironment(t)
	dataDir := t.TempDir()
	proxyURL := "http://127.0.0.1:17890"

	// Pre-existing user configuration: a custom GitHub proxy, a multi-valued
	// API proxy, and an unrelated setting that must never be touched.
	if _, code, _ := runGit("config", "--global", "http.https://github.com.proxy", "http://old-proxy:8080"); code != 0 {
		t.Fatalf("failed to seed git config, code=%d", code)
	}
	for _, v := range []string{"http://old-api:1", "http://old-api:2"} {
		if _, code, _ := runGit("config", "--global", "--add", "http.https://api.github.com.proxy", v); code != 0 {
			t.Fatalf("failed to seed multi-value config, code=%d", code)
		}
	}
	if _, code, _ := runGit("config", "--global", "user.name", "Green Tester"); code != 0 {
		t.Fatalf("failed to seed user.name")
	}

	state, err := ApplyGitProxy(dataDir, proxyURL)
	if err != nil {
		t.Fatalf("ApplyGitProxy() error = %v", err)
	}
	if !state.Installed || !state.Managed || !state.BackedUp || state.ProxyURL != proxyURL {
		t.Fatalf("unexpected state after apply: %+v", state)
	}
	if len(state.Domains) != len(gitProxyDomains) {
		t.Fatalf("domains = %d, want %d", len(state.Domains), len(gitProxyDomains))
	}
	for _, domain := range gitProxyDomains {
		vals, err := gitConfigGetAll(gitKeyForDomain(domain))
		if err != nil {
			t.Fatalf("get %s: %v", domain, err)
		}
		if !reflect.DeepEqual(vals, []string{proxyURL}) {
			t.Errorf("key for %s = %#v, want [%s]", domain, vals, proxyURL)
		}
	}
	backup, err := loadGitBackup(dataDir)
	if err != nil || backup == nil {
		t.Fatalf("backup file missing or invalid: %v", err)
	}
	if vals := backup.Values[gitKeyForDomain("github.com")]; !reflect.DeepEqual(vals, []string{"http://old-proxy:8080"}) {
		t.Fatalf("backup did not capture original github.com proxy: %#v", vals)
	}
	if vals := backup.Values[gitKeyForDomain("api.github.com")]; !reflect.DeepEqual(vals, []string{"http://old-api:1", "http://old-api:2"}) {
		t.Fatalf("backup did not capture multi-value api proxy: %#v", vals)
	}

	// Re-applying with a new port updates keys but keeps the original backup.
	proxyURL2 := "http://127.0.0.1:18080"
	state2, err := ApplyGitProxy(dataDir, proxyURL2)
	if err != nil {
		t.Fatalf("second ApplyGitProxy() error = %v", err)
	}
	if !state2.Managed || state2.ProxyURL != proxyURL2 {
		t.Fatalf("unexpected state after second apply: %+v", state2)
	}
	if vals := mustGitGetAll(t, gitKeyForDomain("github.com")); !reflect.DeepEqual(vals, []string{proxyURL2}) {
		t.Fatalf("github.com key not updated: %#v", vals)
	}
	if vals := mustGitGetAll(t, gitKeyForDomain("raw.githubusercontent.com")); !reflect.DeepEqual(vals, []string{proxyURL2}) {
		t.Fatalf("raw key not updated: %#v", vals)
	}

	state3, err := RevertGitProxy(dataDir, proxyURL2)
	if err != nil {
		t.Fatalf("RevertGitProxy() error = %v", err)
	}
	if state3.Managed || state3.BackedUp {
		t.Fatalf("unexpected state after revert: %+v", state3)
	}
	if vals := mustGitGetAll(t, gitKeyForDomain("github.com")); !reflect.DeepEqual(vals, []string{"http://old-proxy:8080"}) {
		t.Fatalf("github.com proxy not restored: %#v", vals)
	}
	if vals := mustGitGetAll(t, gitKeyForDomain("api.github.com")); !reflect.DeepEqual(vals, []string{"http://old-api:1", "http://old-api:2"}) {
		t.Fatalf("multi-value api proxy not restored: %#v", vals)
	}
	if vals := mustGitGetAll(t, gitKeyForDomain("raw.githubusercontent.com")); len(vals) != 0 {
		t.Fatalf("raw proxy should have been removed, got %#v", vals)
	}
	if vals := mustGitGetAll(t, "user.name"); !reflect.DeepEqual(vals, []string{"Green Tester"}) {
		t.Fatalf("user.name changed: %#v", vals)
	}
	if _, err := os.Stat(gitBackupPath(dataDir)); !os.IsNotExist(err) {
		t.Fatalf("backup file should be removed after revert, stat err=%v", err)
	}
}

func TestRevertWithoutBackupRemovesOnlyOurProxyValues(t *testing.T) {
	isolateGitEnvironment(t)
	dataDir := t.TempDir()
	proxyURL := "http://127.0.0.1:17890"

	// Simulate a state with no backup file: one key has our proxy plus a
	// user-defined value, another only has our proxy.
	if _, code, _ := runGit("config", "--global", "--add", gitKeyForDomain("github.com"), proxyURL); code != 0 {
		t.Fatalf("seed failed")
	}
	if _, code, _ := runGit("config", "--global", "--add", gitKeyForDomain("github.com"), "http://mine:9999"); code != 0 {
		t.Fatalf("seed failed")
	}
	if _, code, _ := runGit("config", "--global", gitKeyForDomain("raw.githubusercontent.com"), proxyURL); code != 0 {
		t.Fatalf("seed failed")
	}

	state, err := RevertGitProxy(dataDir, proxyURL)
	if err != nil {
		t.Fatalf("RevertGitProxy() error = %v", err)
	}
	if state.Managed || state.BackedUp {
		t.Fatalf("unexpected state: %+v", state)
	}
	if vals := mustGitGetAll(t, gitKeyForDomain("github.com")); !reflect.DeepEqual(vals, []string{"http://mine:9999"}) {
		t.Fatalf("github.com values = %#v, want only user value", vals)
	}
	if vals := mustGitGetAll(t, gitKeyForDomain("raw.githubusercontent.com")); len(vals) != 0 {
		t.Fatalf("raw key should be empty, got %#v", vals)
	}
}

func TestDetectGitStateWithoutConfig(t *testing.T) {
	isolateGitEnvironment(t)
	dataDir := t.TempDir()
	state := DetectGitState(dataDir, "http://127.0.0.1:17890")
	if !state.Installed || state.Managed || state.BackedUp {
		t.Fatalf("unexpected clean state: %+v", state)
	}
}

func mustGitGetAll(t *testing.T, key string) []string {
	t.Helper()
	vals, err := gitConfigGetAll(key)
	if err != nil {
		t.Fatalf("gitConfigGetAll(%s) error = %v", key, err)
	}
	return vals
}

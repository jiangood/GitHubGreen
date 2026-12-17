package main

import (
	"context"
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"
	"time"
)

func TestNormalizeMirrorTemplate(t *testing.T) {
	valid := map[string]string{
		"https://mirror.example/":              "https://mirror.example/{url}",
		"https://mirror.example":               "https://mirror.example/{url}",
		"https://mirror.example/proxy?u={url}": "https://mirror.example/proxy?u={url}",
		"  http://127.0.0.1:8080/gh/{url}  ":   "http://127.0.0.1:8080/gh/{url}",
		"https://mirror.example/base/":         "https://mirror.example/base/{url}",
		"https://mirror.example/{url}/extra":   "https://mirror.example/{url}/extra",
	}
	for input, want := range valid {
		got, err := normalizeMirrorTemplate(input)
		if err != nil {
			t.Errorf("normalizeMirrorTemplate(%q) error = %v", input, err)
			continue
		}
		if got != want {
			t.Errorf("normalizeMirrorTemplate(%q) = %q, want %q", input, got, want)
		}
	}
	invalid := []string{"", "ftp://mirror.example/{url}", "https://user:token@mirror.example/{url}", "https://mirror.example/has space/{url}", "://bad"}
	for _, input := range invalid {
		if got, err := normalizeMirrorTemplate(input); err == nil {
			t.Errorf("normalizeMirrorTemplate(%q) = %q, want error", input, got)
		}
	}
}

func TestBuildMirrorsMergesCustomAndCache(t *testing.T) {
	settings := Settings{CustomMirrors: []string{
		"https://custom.example/",
		"https://custom.example/", // duplicate
		"bad://mirror",
		"https://second.example/{url}",
	}}
	previous := []Mirror{
		{ID: "gh-proxy-org", Template: "https://gh-proxy.org/{url}", OK: true, LatencyMs: 123, TestedAt: 111},
		{ID: "custom-1", Template: "https://custom.example/{url}", OK: true, LatencyMs: 456, TestedAt: 222},
		{ID: "custom-1", Template: "https://different.example/{url}", OK: true, LatencyMs: 1, TestedAt: 333},
	}
	got := buildMirrors(settings, previous)
	if len(got) != len(builtinMirrorDefs)+2 {
		t.Fatalf("len(buildMirrors()) = %d, want %d", len(got), len(builtinMirrorDefs)+2)
	}
	if got[0].ID != "gh-proxy-org" || !got[0].OK || got[0].LatencyMs != 123 {
		t.Fatalf("builtin cache not merged: %+v", got[0])
	}
	var custom1, custom2 *Mirror
	for i := range got {
		switch got[i].ID {
		case "custom-1":
			custom1 = &got[i]
		case "custom-2":
			custom2 = &got[i]
		}
	}
	if custom1 == nil || custom1.Template != "https://custom.example/{url}" || !custom1.OK || custom1.LatencyMs != 456 {
		t.Fatalf("custom-1 wrong: %+v", custom1)
	}
	if custom1.Builtin {
		t.Fatalf("custom mirror marked builtin")
	}
	if custom2 == nil || custom2.Template != "https://second.example/{url}" || custom2.OK {
		t.Fatalf("custom-2 wrong: %+v", custom2)
	}
	if custom2.Name != "second.example" {
		t.Fatalf("custom-2 name = %q", custom2.Name)
	}
}

func TestApplyMirrorResultsSortsWorkingFirst(t *testing.T) {
	current := []Mirror{
		{ID: "a", Template: "https://a/{url}", OK: false},
		{ID: "b", Template: "https://b/{url}", OK: false},
		{ID: "new", Template: "https://new/{url}"},
	}
	checked := []Mirror{
		{ID: "b", Template: "https://b/{url}", OK: true, LatencyMs: 200, TestedAt: 5},
		{ID: "a", Template: "https://a/{url}", OK: true, LatencyMs: 50, TestedAt: 5},
	}
	got := applyMirrorResults(current, checked)
	if len(got) != 3 {
		t.Fatalf("len = %d", len(got))
	}
	if got[0].ID != "a" || got[1].ID != "b" || got[2].ID != "new" {
		t.Fatalf("order wrong: %s, %s, %s", got[0].ID, got[1].ID, got[2].ID)
	}
	if got[0].LatencyMs != 50 || got[1].LatencyMs != 200 || got[2].TestedAt != 0 {
		t.Fatalf("results not merged correctly: %+v", got)
	}
}

func TestConvertURL(t *testing.T) {
	mirrors := []Mirror{
		{ID: "m1", Name: "镜像一", Template: "https://m1.example/{url}", OK: true, LatencyMs: 120},
		{ID: "m2", Name: "镜像二", Template: "https://m2.example/{url}", OK: false, LatencyMs: 0, Error: "连接超时"},
	}
	raw := "https://github.com/octocat/Hello-World/releases/download/v1.0/app.zip"
	resp, err := convertURL(raw, mirrors)
	if err != nil {
		t.Fatalf("convertURL() error = %v", err)
	}
	if !resp.IsGitHub || resp.TargetHost != "github.com" || resp.Input != raw {
		t.Fatalf("unexpected header fields: %+v", resp)
	}
	if len(resp.Candidates) != 3 || resp.Recommended != 0 {
		t.Fatalf("candidates/recommended wrong: %+v", resp)
	}
	if resp.Candidates[0].URL != "https://m1.example/"+raw || !resp.Candidates[0].Available {
		t.Fatalf("first candidate wrong: %+v", resp.Candidates[0])
	}
	if resp.Candidates[1].Available || resp.Candidates[1].Error != "连接超时" {
		t.Fatalf("second candidate should be unavailable: %+v", resp.Candidates[1])
	}
	direct := resp.Candidates[2]
	if !direct.Direct || !direct.Available || direct.URL != raw || direct.MirrorID != "direct" {
		t.Fatalf("direct candidate wrong: %+v", direct)
	}

	// When no mirror is healthy, direct is recommended.
	resp2, err := convertURL("https://raw.githubusercontent.com/a/b/main/README.md", []Mirror{mirrors[1]})
	if err != nil {
		t.Fatal(err)
	}
	if resp2.Recommended != 1 || !resp2.Candidates[1].Direct {
		t.Fatalf("direct should be recommended when mirrors fail: %+v", resp2)
	}

	// Non-GitHub URLs only get the direct option.
	resp3, err := convertURL("example.com/file.zip", mirrors)
	if err != nil {
		t.Fatal(err)
	}
	if resp3.IsGitHub || resp3.Input != "https://example.com/file.zip" || len(resp3.Candidates) != 1 || !resp3.Candidates[0].Direct || resp3.Recommended != 0 {
		t.Fatalf("non-GitHub conversion wrong: %+v", resp3)
	}

	// Credentials must never be forwarded to a third-party mirror.
	if _, err := convertURL("https://user:secret@github.com/a/b.zip", mirrors); err == nil {
		t.Fatalf("expected error for URL with credentials")
	}
	for _, bad := range []string{"", "   ", "ftp://github.com/a.zip", "http://"} {
		if _, err := convertURL(bad, mirrors); err == nil {
			t.Errorf("convertURL(%q) expected error", bad)
		}
	}
}

func TestIsGitHubURL(t *testing.T) {
	yes := []string{"github.com", "www.github.com", "api.github.com", "gist.github.com", "raw.githubusercontent.com", "objects.githubusercontent.com", "release-assets.githubusercontent.com"}
	no := []string{"example.com", "notgithub.com", "github.com.evil.example", "evil-githubusercontent.com"}
	for _, h := range yes {
		if !isGitHubURL(h) {
			t.Errorf("isGitHubURL(%q) = false, want true", h)
		}
	}
	for _, h := range no {
		if isGitHubURL(h) {
			t.Errorf("isGitHubURL(%q) = true, want false", h)
		}
	}
}

func TestProbeMirror(t *testing.T) {
	zipBytes := "PK\x03\x04" + strings.Repeat("x", 64)
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.Header.Get("Range") != "bytes=0-1023" {
			t.Errorf("missing Range header: %q", r.Header.Get("Range"))
		}
		if !strings.HasPrefix(r.URL.Path, "/good/https://github.com/") {
			http.Error(w, "not found", http.StatusNotFound)
			return
		}
		w.Header().Set("Content-Type", "application/zip")
		w.WriteHeader(http.StatusPartialContent)
		_, _ = w.Write([]byte(zipBytes))
	}))
	defer server.Close()

	client := newHTTPClient(3 * time.Second)
	ok, latency, err := probeMirror(context.Background(), client, server.URL+"/good/{url}")
	if err != nil || !ok || latency < 1 {
		t.Fatalf("probeMirror(good) = ok:%v latency:%d err:%v", ok, latency, err)
	}
	ok, _, err = probeMirror(context.Background(), client, server.URL+"/bad/{url}")
	if err == nil || ok {
		t.Fatalf("probeMirror(bad) should fail, got ok=%v err=%v", ok, err)
	}

	htmlServer := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		_, _ = w.Write([]byte("<html>not a zip</html>"))
	}))
	defer htmlServer.Close()
	ok, _, err = probeMirror(context.Background(), client, htmlServer.URL+"/{url}")
	if err == nil || ok {
		t.Fatalf("HTML response should fail ZIP check, got ok=%v err=%v", ok, err)
	}
}

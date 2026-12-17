package main

import (
	"context"
	"fmt"
	"net/http"
	"net/http/httptest"
	"reflect"
	"strings"
	"testing"
	"time"
)

func TestParseHostsText(t *testing.T) {
	text := `# comment
140.82.113.26 alive.github.com github.com # inline comment
20.205.243.168 api.github.com
not-an-ip github.com
2001:db8::1 ipv6.example.com
185.199.108.133 raw.githubusercontent.com raw.githubusercontent.com
`
	got := parseHostsText(text)
	want := map[string][]string{
		"alive.github.com":          {"140.82.113.26"},
		"github.com":                {"140.82.113.26"},
		"api.github.com":            {"20.205.243.168"},
		"raw.githubusercontent.com": {"185.199.108.133"},
	}
	if !reflect.DeepEqual(got, want) {
		t.Fatalf("parseHostsText() = %#v, want %#v", got, want)
	}
}

func TestAddCandidateDeduplicatesAndKeepsSources(t *testing.T) {
	cands := make(map[string][]scanCandidate)
	addCandidate(cands, "github.com", "20.205.243.168", "AliDNS")
	addCandidate(cands, "github.com", "20.205.243.168", "GitHub520")
	addCandidate(cands, "github.com", "20.205.243.168", "AliDNS")
	addCandidate(cands, "github.com", "2001:db8::1", "AliDNS")
	addCandidate(cands, "github.com", "not-an-ip", "AliDNS")
	if len(cands["github.com"]) != 1 {
		t.Fatalf("candidates = %#v", cands["github.com"])
	}
	if got := cands["github.com"][0].Sources; !reflect.DeepEqual(got, []string{"AliDNS", "GitHub520"}) {
		t.Fatalf("sources = %#v", got)
	}
}

func TestQueryDoH(t *testing.T) {
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.URL.Query().Get("name") != "github.com" {
			t.Errorf("unexpected name query: %s", r.URL.RawQuery)
		}
		if r.Header.Get("Accept") != "application/dns-json" {
			t.Errorf("missing dns-json accept header")
		}
		w.Header().Set("Content-Type", "application/json")
		fmt.Fprint(w, `{"Status":0,"Answer":[{"name":"github.com.","type":1,"data":"20.205.243.166"},{"name":"github.com.","type":1,"data":"20.205.243.166"},{"name":"github.com.","type":5,"data":"x"},{"name":"github.com.","type":1,"data":"140.82.112.4"}]}`)
	}))
	defer server.Close()

	client := newHTTPClient(3 * time.Second)
	ips, err := queryDoH(context.Background(), client, server.URL+"/resolve?name=%s&type=A", "github.com")
	if err != nil {
		t.Fatalf("queryDoH() error = %v", err)
	}
	want := []string{"20.205.243.166", "140.82.112.4"}
	if !reflect.DeepEqual(ips, want) {
		t.Fatalf("ips = %#v, want %#v", ips, want)
	}

	bad := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		fmt.Fprint(w, `{"Status":3,"Answer":[]}`)
	}))
	defer bad.Close()
	if _, err := queryDoH(context.Background(), client, bad.URL+"/?name=%s", "github.com"); err == nil {
		t.Fatalf("expected error for NXDOMAIN status")
	}
}

func TestBuildIPMap(t *testing.T) {
	scan := &ScanResult{Domains: []DomainResult{
		{Domain: "GitHub.com", IP: "1.2.3.4", FallbackIPs: []string{"5.6.7.8", "1.2.3.4", "", "9.9.9.9"}, OK: true},
		{Domain: "failed.example", IP: "5.6.7.8", FallbackIPs: []string{"6.6.6.6"}, OK: false},
		{Domain: "api.github.com", IP: "", OK: true},
	}}
	got := buildIPMap(scan)
	want := map[string][]string{"github.com": {"1.2.3.4", "5.6.7.8", "9.9.9.9"}}
	if !reflect.DeepEqual(got, want) {
		t.Fatalf("buildIPMap() = %#v, want %#v", got, want)
	}
	if got := buildIPMap(nil); len(got) != 0 {
		t.Fatalf("buildIPMap(nil) should be empty")
	}
}

func TestShortError(t *testing.T) {
	cases := []struct {
		err  error
		want string
	}{
		{fmt.Errorf("dial tcp 1.2.3.4:443: connect: connection refused"), "连接被拒绝"},
		{fmt.Errorf("x509: certificate signed by unknown authority"), "TLS 证书校验失败"},
		{fmt.Errorf("read tcp: connection reset by peer"), "连接被重置"},
		{fmt.Errorf("dial tcp: lookup bad.invalid: no such host"), "域名解析失败"},
	}
	for _, tc := range cases {
		if got := shortError(tc.err); got != tc.want {
			t.Errorf("shortError(%v) = %q, want %q", tc.err, got, tc.want)
		}
	}
	if got := shortError(nil); got != "" {
		t.Errorf("shortError(nil) = %q", got)
	}
	if got := shortError(fmt.Errorf("some very long custom error %s", strings.Repeat("x", 100))); len([]rune(got)) > 71 {
		t.Errorf("long error was not truncated: %q", got)
	}
}

func TestCoreDomainsAreValidAndUnique(t *testing.T) {
	seen := map[string]bool{}
	for _, d := range coreDomains {
		if d != strings.ToLower(d) || !hostnamePattern.MatchString(d) {
			t.Errorf("invalid core domain %q", d)
		}
		if seen[d] {
			t.Errorf("duplicate core domain %q", d)
		}
		seen[d] = true
	}
	for _, must := range []string{"github.com", "api.github.com", "raw.githubusercontent.com", "objects.githubusercontent.com"} {
		if !seen[must] {
			t.Errorf("coreDomains missing %q", must)
		}
	}
}

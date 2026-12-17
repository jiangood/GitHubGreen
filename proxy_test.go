package main

import (
	"bufio"
	"crypto/tls"
	"fmt"
	"io"
	"net"
	"net/http"
	"net/http/httptest"
	"net/url"
	"strings"
	"testing"
	"time"
)

func freeTCPPort(t *testing.T) int {
	t.Helper()
	ln, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatalf("listen: %v", err)
	}
	port := ln.Addr().(*net.TCPAddr).Port
	_ = ln.Close()
	return port
}

func waitFor(t *testing.T, timeout time.Duration, cond func() bool, msg string) {
	t.Helper()
	deadline := time.Now().Add(timeout)
	for time.Now().Before(deadline) {
		if cond() {
			return
		}
		time.Sleep(20 * time.Millisecond)
	}
	t.Fatalf("timed out waiting for: %s", msg)
}

type bufferedConn struct {
	net.Conn
	r *bufio.Reader
}

func (c *bufferedConn) Read(p []byte) (int, error) {
	return c.r.Read(p)
}

func TestProxyPACAndLifecycle(t *testing.T) {
	port := freeTCPPort(t)
	m := NewProxyManager()
	if err := m.Start(80, nil); err == nil {
		t.Fatalf("Start(80) should fail for a non-privileged port")
	}
	if err := m.Start(port, nil); err != nil {
		t.Fatalf("Start() error = %v", err)
	}
	defer m.Stop()
	if !m.Running() || m.Port() != port {
		t.Fatalf("manager state wrong: running=%v port=%d", m.Running(), m.Port())
	}
	st := m.State()
	if !st.Running || st.Addr != fmt.Sprintf("127.0.0.1:%d", port) || st.PACURL != fmt.Sprintf("http://127.0.0.1:%d/pac", port) {
		t.Fatalf("unexpected state: %+v", st)
	}

	client := &http.Client{Timeout: 3 * time.Second}
	resp, err := client.Get(st.PACURL)
	if err != nil {
		t.Fatalf("GET PAC error = %v", err)
	}
	body, _ := io.ReadAll(resp.Body)
	resp.Body.Close()
	if resp.StatusCode != http.StatusOK {
		t.Fatalf("PAC status = %d", resp.StatusCode)
	}
	if ct := resp.Header.Get("Content-Type"); !strings.Contains(ct, "proxy-autoconfig") {
		t.Fatalf("PAC content-type = %q", ct)
	}
	pac := string(body)
	if !strings.Contains(pac, "FindProxyForURL") || !strings.Contains(pac, fmt.Sprintf("PROXY 127.0.0.1:%d; DIRECT", port)) || !strings.Contains(pac, "github.com") || !strings.Contains(pac, "githubusercontent.com") {
		t.Fatalf("unexpected PAC body:\n%s", pac)
	}

	// A same-port Start refreshes IPs without error.
	if err := m.Start(port, map[string][]string{"github.com": {"127.0.0.1"}}); err != nil {
		t.Fatalf("idempotent Start() error = %v", err)
	}

	m.Stop()
	if m.Running() {
		t.Fatalf("manager should be stopped")
	}
	if _, err := net.DialTimeout("tcp", fmt.Sprintf("127.0.0.1:%d", port), 300*time.Millisecond); err == nil {
		t.Fatalf("proxy port still accepting connections after Stop()")
	}
}

func TestProxyStartPortConflict(t *testing.T) {
	ln, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer ln.Close()
	port := ln.Addr().(*net.TCPAddr).Port
	m := NewProxyManager()
	if err := m.Start(port, nil); err == nil {
		t.Fatalf("expected port conflict error")
	}
	if m.Running() {
		t.Fatalf("manager must not report running after failed Start()")
	}
}

func TestProxyConnectUsesMappedIPAndRelaysTLS(t *testing.T) {
	upstream := httptest.NewTLSServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		_, _ = io.WriteString(w, "tunnel-ok:"+r.Host)
	}))
	defer upstream.Close()
	upURL, _ := url.Parse(upstream.URL)
	upPort := upURL.Port()

	proxyPort := freeTCPPort(t)
	m := NewProxyManager()
	if err := m.Start(proxyPort, map[string][]string{"example.test": {"127.0.0.1"}}); err != nil {
		t.Fatalf("Start() error = %v", err)
	}
	defer m.Stop()

	conn, err := net.DialTimeout("tcp", fmt.Sprintf("127.0.0.1:%d", proxyPort), 2*time.Second)
	if err != nil {
		t.Fatalf("dial proxy: %v", err)
	}
	defer conn.Close()
	target := fmt.Sprintf("example.test:%s", upPort)
	_ = conn.SetDeadline(time.Now().Add(5 * time.Second))
	if _, err := fmt.Fprintf(conn, "CONNECT %s HTTP/1.1\r\nHost: %s\r\n\r\n", target, target); err != nil {
		t.Fatalf("write CONNECT: %v", err)
	}
	br := bufio.NewReader(conn)
	status, err := br.ReadString('\n')
	if err != nil {
		t.Fatalf("read CONNECT status: %v", err)
	}
	if !strings.Contains(status, "200") {
		t.Fatalf("unexpected CONNECT status %q", status)
	}
	for {
		line, err := br.ReadString('\n')
		if err != nil {
			t.Fatalf("read CONNECT headers: %v", err)
		}
		if line == "\r\n" || line == "\n" {
			break
		}
	}

	tlsConn := tls.Client(&bufferedConn{Conn: conn, r: br}, &tls.Config{ServerName: "example.test", InsecureSkipVerify: true}) //nolint:gosec // test-only self-signed httptest certificate
	if err := tlsConn.Handshake(); err != nil {
		t.Fatalf("TLS handshake through tunnel failed: %v", err)
	}
	req, _ := http.NewRequest(http.MethodGet, "https://example.test/", nil)
	req.Host = "example.test"
	if err := req.Write(tlsConn); err != nil {
		t.Fatalf("write tunneled request: %v", err)
	}
	resp, err := http.ReadResponse(bufio.NewReader(tlsConn), req)
	if err != nil {
		t.Fatalf("read tunneled response: %v", err)
	}
	body, _ := io.ReadAll(resp.Body)
	resp.Body.Close()
	if string(body) != "tunnel-ok:example.test" {
		t.Fatalf("tunnel body = %q", body)
	}
	_ = tlsConn.Close()
	_ = conn.Close()

	st := m.State()
	if st.Total < 1 || st.BytesUp == 0 || st.BytesDown == 0 {
		t.Fatalf("traffic stats not counted: %+v", st)
	}
	waitFor(t, 2*time.Second, func() bool { return m.State().Active == 0 }, "active tunnels to return to zero")
}

func TestProxyFailsOverToBackupIP(t *testing.T) {
	upstream := httptest.NewTLSServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		_, _ = io.WriteString(w, "backup-ok")
	}))
	defer upstream.Close()
	upURL, _ := url.Parse(upstream.URL)
	upPort := upURL.Port()

	proxyPort := freeTCPPort(t)
	m := NewProxyManager()
	// 127.0.0.2 has no listener; the proxy must skip it and use 127.0.0.1.
	if err := m.Start(proxyPort, map[string][]string{"example.test": {"127.0.0.2", "127.0.0.1"}}); err != nil {
		t.Fatalf("Start() error = %v", err)
	}
	defer m.Stop()

	conn, err := net.DialTimeout("tcp", fmt.Sprintf("127.0.0.1:%d", proxyPort), 2*time.Second)
	if err != nil {
		t.Fatalf("dial proxy: %v", err)
	}
	defer conn.Close()
	target := fmt.Sprintf("example.test:%s", upPort)
	_ = conn.SetDeadline(time.Now().Add(5 * time.Second))
	if _, err := fmt.Fprintf(conn, "CONNECT %s HTTP/1.1\r\nHost: %s\r\n\r\n", target, target); err != nil {
		t.Fatalf("write CONNECT: %v", err)
	}
	br := bufio.NewReader(conn)
	status, err := br.ReadString('\n')
	if err != nil || !strings.Contains(status, "200") {
		t.Fatalf("CONNECT status = %q err=%v", status, err)
	}
	for {
		line, err := br.ReadString('\n')
		if err != nil {
			t.Fatalf("read CONNECT headers: %v", err)
		}
		if line == "\r\n" || line == "\n" {
			break
		}
	}
	if !m.isBadIP("example.test", "127.0.0.2") {
		t.Fatalf("failed primary IP should be marked bad")
	}
	tlsConn := tls.Client(&bufferedConn{Conn: conn, r: br}, &tls.Config{ServerName: "example.test", InsecureSkipVerify: true}) //nolint:gosec // test-only self-signed httptest certificate
	if err := tlsConn.Handshake(); err != nil {
		t.Fatalf("TLS handshake through failover tunnel failed: %v", err)
	}
	req, _ := http.NewRequest(http.MethodGet, "https://example.test/", nil)
	req.Host = "example.test"
	if err := req.Write(tlsConn); err != nil {
		t.Fatalf("write tunneled request: %v", err)
	}
	resp, err := http.ReadResponse(bufio.NewReader(tlsConn), req)
	if err != nil {
		t.Fatalf("read tunneled response: %v", err)
	}
	body, _ := io.ReadAll(resp.Body)
	resp.Body.Close()
	_ = tlsConn.Close()
	if string(body) != "backup-ok" {
		t.Fatalf("failover body = %q", body)
	}

	// A refreshed IP map clears the cooldown map.
	m.UpdateIPs(map[string][]string{"example.test": {"127.0.0.1"}})
	if m.isBadIP("example.test", "127.0.0.2") {
		t.Fatalf("UpdateIPs should clear bad-IP cooldowns")
	}
}

func TestProxyHTTPForwardingUsesMappedIP(t *testing.T) {
	upstream := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.URL.Path != "/hello" {
			t.Errorf("upstream path = %q", r.URL.Path)
		}
		if !strings.HasPrefix(r.Host, "plain.test:") {
			t.Errorf("upstream Host = %q", r.Host)
		}
		if r.Header.Get("Proxy-Authorization") != "" || r.Header.Get("Proxy-Connection") != "" {
			t.Errorf("proxy headers leaked to upstream: %v", r.Header)
		}
		_, _ = io.WriteString(w, "plain-ok")
	}))
	defer upstream.Close()
	upURL, _ := url.Parse(upstream.URL)

	proxyPort := freeTCPPort(t)
	m := NewProxyManager()
	if err := m.Start(proxyPort, map[string][]string{"plain.test": {"127.0.0.1"}}); err != nil {
		t.Fatalf("Start() error = %v", err)
	}
	defer m.Stop()

	proxyURL, _ := url.Parse(fmt.Sprintf("http://127.0.0.1:%d", proxyPort))
	client := &http.Client{
		Timeout:   5 * time.Second,
		Transport: &http.Transport{Proxy: http.ProxyURL(proxyURL)},
	}
	resp, err := client.Get(fmt.Sprintf("http://plain.test:%s/hello", upURL.Port()))
	if err != nil {
		t.Fatalf("GET through proxy error = %v", err)
	}
	body, _ := io.ReadAll(resp.Body)
	resp.Body.Close()
	if resp.StatusCode != http.StatusOK || string(body) != "plain-ok" {
		t.Fatalf("unexpected response: %d %q", resp.StatusCode, body)
	}
	waitFor(t, 2*time.Second, func() bool {
		st := m.State()
		return st.Requests == 1 && st.BytesDown >= int64(len("plain-ok"))
	}, "HTTP forwarding stats")
}

func TestProxyRejectsPlainRequestAsOrigin(t *testing.T) {
	port := freeTCPPort(t)
	m := NewProxyManager()
	if err := m.Start(port, nil); err != nil {
		t.Fatalf("Start() error = %v", err)
	}
	defer m.Stop()
	resp, err := (&http.Client{Timeout: 3 * time.Second, Transport: &http.Transport{Proxy: nil}}).Get(fmt.Sprintf("http://127.0.0.1:%d/not-a-proxy-request", port))
	if err != nil {
		t.Fatalf("GET error = %v", err)
	}
	defer resp.Body.Close()
	if resp.StatusCode != http.StatusBadRequest {
		t.Fatalf("status = %d, want 400", resp.StatusCode)
	}
}

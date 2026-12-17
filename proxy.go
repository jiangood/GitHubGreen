package main

import (
	"context"
	"errors"
	"fmt"
	"io"
	"log"
	"net"
	"net/http"
	"strconv"
	"strings"
	"sync"
	"sync/atomic"
	"time"
)

// ProxyManager runs a local HTTP proxy that only changes how GitHub domains
// are dialed (to the fastest verified IP). HTTPS stays end-to-end encrypted via
// CONNECT; there is no MITM and no certificate installation.
type ProxyManager struct {
	mu        sync.RWMutex
	srv       *http.Server
	ln        net.Listener
	running   bool
	port      int
	addr      string
	ips       map[string][]string
	transport *http.Transport
	dialer    *net.Dialer
	stats     *proxyStats
	tunnelsMu sync.Mutex
	tunnels   map[net.Conn]struct{}
	closed    bool

	// badIP remembers optimized IPs that recently failed so later requests skip
	// them immediately. goodIP caches IPs that recently passed a full HTTPS
	// preflight so we do not probe again on every new tunnel.
	ipStateMu sync.Mutex
	badIP     map[string]time.Time
	goodIP    map[string]time.Time
}

type proxyStats struct {
	active   atomic.Int64
	total    atomic.Int64
	requests atomic.Int64
	bytesUp  atomic.Int64
	bytesDn  atomic.Int64
	since    atomic.Int64
}

func newProxyStats() *proxyStats {
	s := &proxyStats{}
	s.since.Store(time.Now().UnixMilli())
	return s
}

func NewProxyManager() *ProxyManager {
	p := &ProxyManager{
		ips:     make(map[string][]string),
		dialer:  &net.Dialer{Timeout: 10 * time.Second, KeepAlive: 30 * time.Second},
		stats:   newProxyStats(),
		tunnels: make(map[net.Conn]struct{}),
		badIP:   make(map[string]time.Time),
		goodIP:  make(map[string]time.Time),
	}
	p.transport = &http.Transport{
		Proxy:                 nil, // never loop back through an environment proxy
		DialContext:           p.dialContext,
		ForceAttemptHTTP2:     true,
		MaxIdleConns:          64,
		MaxIdleConnsPerHost:   8,
		IdleConnTimeout:       45 * time.Second,
		TLSHandshakeTimeout:   10 * time.Second,
		ResponseHeaderTimeout: 25 * time.Second,
		ExpectContinueTimeout: time.Second,
	}
	return p
}

func normalizeDomain(host string) string {
	host = strings.TrimSpace(strings.ToLower(host))
	host = strings.TrimPrefix(host, "[")
	host = strings.TrimSuffix(host, "]")
	return strings.TrimSuffix(host, ".")
}

func copyIPMap(ips map[string][]string) map[string][]string {
	copied := make(map[string][]string, len(ips))
	for k, list := range ips {
		host := normalizeDomain(k)
		if host == "" {
			continue
		}
		var clean []string
		for _, ip := range list {
			ip = strings.TrimSpace(ip)
			if ip == "" {
				continue
			}
			dup := false
			for _, existing := range clean {
				if existing == ip {
					dup = true
					break
				}
			}
			if !dup {
				clean = append(clean, ip)
			}
		}
		if len(clean) > 0 {
			copied[host] = clean
		}
	}
	return copied
}

func (p *ProxyManager) UpdateIPs(ips map[string][]string) {
	copied := copyIPMap(ips)
	p.mu.Lock()
	p.ips = copied
	p.mu.Unlock()
	p.ipStateMu.Lock()
	p.badIP = make(map[string]time.Time)
	p.goodIP = make(map[string]time.Time)
	p.ipStateMu.Unlock()
	p.transport.CloseIdleConnections()
}

func (p *ProxyManager) lookupIPs(host string) []string {
	host = normalizeDomain(host)
	p.mu.RLock()
	ips := p.ips[host]
	p.mu.RUnlock()
	return ips
}

func (p *ProxyManager) isBadIP(host, ip string) bool {
	key := host + "|" + ip
	p.ipStateMu.Lock()
	defer p.ipStateMu.Unlock()
	until, ok := p.badIP[key]
	if !ok {
		return false
	}
	if time.Now().After(until) {
		delete(p.badIP, key)
		return false
	}
	return true
}

func (p *ProxyManager) markBadIP(host, ip string) {
	key := host + "|" + ip
	p.ipStateMu.Lock()
	p.badIP[key] = time.Now().Add(badIPCooldown)
	delete(p.goodIP, key)
	p.ipStateMu.Unlock()
}

func (p *ProxyManager) markGoodIP(host, ip string) {
	key := host + "|" + ip
	p.ipStateMu.Lock()
	p.goodIP[key] = time.Now().Add(90 * time.Second)
	delete(p.badIP, key)
	p.ipStateMu.Unlock()
}

func (p *ProxyManager) isGoodIP(host, ip string) bool {
	key := host + "|" + ip
	p.ipStateMu.Lock()
	defer p.ipStateMu.Unlock()
	until, ok := p.goodIP[key]
	if !ok {
		return false
	}
	if time.Now().After(until) {
		delete(p.goodIP, key)
		return false
	}
	return true
}

func (p *ProxyManager) clearBadIP(host, ip string) {
	key := host + "|" + ip
	p.ipStateMu.Lock()
	delete(p.badIP, key)
	p.ipStateMu.Unlock()
}

const (
	perIPDialTimeout = 3500 * time.Millisecond
	// preflightTimeout must be slightly longer than the scan's internal HTTPS
	// probe timeout (3.8s), otherwise an IP that passed scanning could be
	// rejected by the proxy's own preflight during a busy period.
	preflightTimeout = 4200 * time.Millisecond
	badIPCooldown    = 30 * time.Second
)

// preflightIP checks that a full HTTPS request works through the candidate IP
// before the client's tunnel is committed to it.
func (p *ProxyManager) preflightIP(parent context.Context, host, ip string) bool {
	pctx, cancel := context.WithTimeout(parent, preflightTimeout)
	defer cancel()
	_, status, err := httpsProbe(pctx, host, ip)
	if err != nil {
		return false
	}
	return status >= 200 && status < 500 && status != http.StatusTooManyRequests
}

// dialCONNECT returns a TCP tunnel to host:port plus the optimized IP that was
// used (empty when system DNS was used). For HTTPS, uncached candidate IPs are
// validated with a real HTTPS request first and skipped on any failure.
func (p *ProxyManager) dialCONNECT(ctx context.Context, host, port string) (net.Conn, string, error) {
	cleanHost := normalizeDomain(host)
	fallbackAddr := net.JoinHostPort(cleanHost, port)
	ips := p.lookupIPs(cleanHost)
	if len(ips) == 0 || port != "443" {
		conn, err := p.dialHost(ctx, cleanHost, port, fallbackAddr)
		return conn, "", err
	}
	for _, ip := range ips {
		if p.isBadIP(cleanHost, ip) {
			continue
		}
		if !p.isGoodIP(cleanHost, ip) {
			if !p.preflightIP(ctx, cleanHost, ip) {
				if ctx.Err() != nil {
					return nil, "", ctx.Err()
				}
				p.markBadIP(cleanHost, ip)
				continue
			}
			p.markGoodIP(cleanHost, ip)
		}
		attemptCtx, cancel := context.WithTimeout(ctx, perIPDialTimeout)
		conn, err := p.dialer.DialContext(attemptCtx, "tcp", net.JoinHostPort(ip, port))
		cancel()
		if err == nil {
			return conn, ip, nil
		}
		if ctx.Err() != nil {
			return nil, "", ctx.Err()
		}
		p.markBadIP(cleanHost, ip)
	}
	// Every optimized candidate failed or is cooling down. Clear their cooldown
	// markers so the next request retries the full list instead of being stuck
	// on slow system DNS for the whole cooldown period.
	for _, ip := range ips {
		p.clearBadIP(cleanHost, ip)
	}
	// Fall back to normal DNS so the proxy never does worse than a direct
	// connection when every optimized candidate is unavailable.
	conn, err := p.dialer.DialContext(ctx, "tcp", fallbackAddr)
	return conn, "", err
}

func (p *ProxyManager) dialContext(ctx context.Context, network, addr string) (net.Conn, error) {
	host, port, err := net.SplitHostPort(addr)
	if err != nil {
		return p.dialer.DialContext(ctx, network, addr)
	}
	return p.dialHost(ctx, host, port, addr)
}

// dialHost tries optimized IPs in order (each with a short timeout), skipping
// ones that recently failed, then falls back to fallbackAddr via system DNS.
func (p *ProxyManager) dialHost(ctx context.Context, host, port, fallbackAddr string) (net.Conn, error) {
	cleanHost := normalizeDomain(host)
	for _, ip := range p.lookupIPs(cleanHost) {
		if p.isBadIP(cleanHost, ip) {
			continue
		}
		attemptCtx, cancel := context.WithTimeout(ctx, perIPDialTimeout)
		conn, err := p.dialer.DialContext(attemptCtx, "tcp", net.JoinHostPort(ip, port))
		cancel()
		if err == nil {
			p.clearBadIP(cleanHost, ip)
			return conn, nil
		}
		if ctx.Err() != nil {
			return nil, ctx.Err()
		}
		p.markBadIP(cleanHost, ip)
	}
	// All optimized IPs failed or are cooling down; use system DNS so a stale
	// route can never make the proxy worse than a direct connection.
	return p.dialer.DialContext(ctx, "tcp", fallbackAddr)
}

// Start begins listening on 127.0.0.1:port. Calling Start while already
// running on the same port just refreshes the IP map.
func (p *ProxyManager) Start(port int, ips map[string][]string) error {
	if port < 1024 || port > 65535 {
		return fmt.Errorf("代理端口 %d 无效，请使用 1024–65535", port)
	}
	p.mu.Lock()
	defer p.mu.Unlock()
	if p.running && p.port == port {
		p.ips = copyIPMap(ips)
		p.ipStateMu.Lock()
		p.badIP = make(map[string]time.Time)
		p.goodIP = make(map[string]time.Time)
		p.ipStateMu.Unlock()
		p.transport.CloseIdleConnections()
		return nil
	}
	if p.running {
		p.stopLocked()
	}
	ln, err := net.Listen("tcp", net.JoinHostPort("127.0.0.1", strconv.Itoa(port)))
	if err != nil {
		return fmt.Errorf("无法监听 127.0.0.1:%d（端口可能已被占用）: %w", port, err)
	}
	p.ips = copyIPMap(ips)
	p.ipStateMu.Lock()
	p.badIP = make(map[string]time.Time)
	p.goodIP = make(map[string]time.Time)
	p.ipStateMu.Unlock()
	p.port = port
	p.addr = fmt.Sprintf("127.0.0.1:%d", port)
	p.ln = ln
	p.stats = newProxyStats()
	p.closed = false
	p.srv = &http.Server{
		Handler:           http.HandlerFunc(p.handle),
		ReadHeaderTimeout: 15 * time.Second,
		IdleTimeout:       90 * time.Second,
		MaxHeaderBytes:    1 << 20,
		ErrorLog:          log.New(io.Discard, "", 0),
	}
	p.running = true
	srv := p.srv
	go func() {
		err := srv.Serve(ln)
		if err != nil && !errors.Is(err, http.ErrServerClosed) && !errors.Is(err, net.ErrClosed) {
			log.Printf("proxy server stopped unexpectedly: %v", err)
		}
	}()
	return nil
}

func (p *ProxyManager) stopLocked() {
	if p.srv != nil {
		_ = p.srv.Close()
	}
	if p.ln != nil {
		_ = p.ln.Close()
	}
	p.tunnelsMu.Lock()
	p.closed = true
	for c := range p.tunnels {
		_ = c.Close()
	}
	p.tunnels = make(map[net.Conn]struct{})
	p.tunnelsMu.Unlock()
	p.running = false
	p.srv = nil
	p.ln = nil
	p.stats.active.Store(0)
	p.transport.CloseIdleConnections()
}

func (p *ProxyManager) Stop() {
	p.mu.Lock()
	defer p.mu.Unlock()
	if p.running {
		p.stopLocked()
	}
}

func (p *ProxyManager) Running() bool {
	p.mu.RLock()
	defer p.mu.RUnlock()
	return p.running
}

func (p *ProxyManager) Port() int {
	p.mu.RLock()
	defer p.mu.RUnlock()
	return p.port
}

func (p *ProxyManager) State() ProxyState {
	p.mu.RLock()
	running := p.running
	addr := p.addr
	port := p.port
	p.mu.RUnlock()
	st := ProxyState{Running: running}
	if !running {
		return st
	}
	st.Addr = addr
	st.PACURL = fmt.Sprintf("http://%s/pac", addr)
	st.Active = p.stats.active.Load()
	st.Total = p.stats.total.Load()
	st.Requests = p.stats.requests.Load()
	st.BytesUp = p.stats.bytesUp.Load()
	st.BytesDown = p.stats.bytesDn.Load()
	st.Since = p.stats.since.Load()
	_ = port
	return st
}

func (p *ProxyManager) trackConn(c net.Conn) bool {
	p.tunnelsMu.Lock()
	defer p.tunnelsMu.Unlock()
	if p.closed {
		return false
	}
	p.tunnels[c] = struct{}{}
	return true
}

func (p *ProxyManager) untrackConn(c net.Conn) {
	p.tunnelsMu.Lock()
	delete(p.tunnels, c)
	p.tunnelsMu.Unlock()
}

func (p *ProxyManager) handle(w http.ResponseWriter, r *http.Request) {
	if r.Method == http.MethodConnect {
		p.handleConnect(w, r)
		return
	}
	if r.Method == http.MethodGet && r.URL != nil && r.URL.Path == "/pac" && isLocalPACRequest(r) {
		p.servePAC(w, r)
		return
	}
	p.handleHTTP(w, r)
}

func isLocalPACRequest(r *http.Request) bool {
	host := r.Host
	if h, _, err := net.SplitHostPort(host); err == nil {
		host = h
	}
	host = strings.Trim(host, "[]")
	if host != "127.0.0.1" && host != "localhost" && host != "::1" {
		return false
	}
	if r.URL != nil && r.URL.Host != "" {
		uh := r.URL.Hostname()
		return uh == "127.0.0.1" || uh == "localhost" || uh == "::1"
	}
	return true
}

func (p *ProxyManager) servePAC(w http.ResponseWriter, r *http.Request) {
	port := p.Port()
	pac := fmt.Sprintf(`// GitHubGreen PAC - only GitHub traffic uses the local accelerator.
function FindProxyForURL(url, host) {
  host = host.toLowerCase();
  var domains = ["github.com", "githubusercontent.com", "githubassets.com"];
  var proxy = "PROXY 127.0.0.1:%d; DIRECT";
  for (var i = 0; i < domains.length; i++) {
    var d = domains[i];
    if (host === d || dnsDomainIs(host, "." + d)) {
      return proxy;
    }
  }
  return "DIRECT";
}
`, port)
	w.Header().Set("Content-Type", "application/x-ns-proxy-autoconfig; charset=utf-8")
	w.Header().Set("Cache-Control", "no-store")
	w.Header().Set("Content-Length", strconv.Itoa(len(pac)))
	_, _ = io.WriteString(w, pac)
}

type countingWriter struct {
	w io.Writer
	n *atomic.Int64
}

func (c countingWriter) Write(b []byte) (int, error) {
	n, err := c.w.Write(b)
	if n > 0 {
		c.n.Add(int64(n))
	}
	return n, err
}

type countingReadCloser struct {
	r io.Reader
	n *atomic.Int64
	c io.Closer
}

func (c countingReadCloser) Read(b []byte) (int, error) {
	n, err := c.r.Read(b)
	if n > 0 {
		c.n.Add(int64(n))
	}
	return n, err
}

func (c countingReadCloser) Close() error {
	if c.c != nil {
		return c.c.Close()
	}
	return nil
}

func closeWrite(c net.Conn) {
	type halfCloser interface{ CloseWrite() error }
	if hc, ok := c.(halfCloser); ok {
		_ = hc.CloseWrite()
	}
}

func (p *ProxyManager) handleConnect(w http.ResponseWriter, r *http.Request) {
	hostPort := r.Host
	if _, _, err := net.SplitHostPort(hostPort); err != nil {
		hostPort = net.JoinHostPort(strings.Trim(hostPort, "[]"), "443")
	}
	host, port, err := net.SplitHostPort(hostPort)
	if err != nil {
		http.Error(w, "bad CONNECT target", http.StatusBadRequest)
		return
	}
	cleanHost := normalizeDomain(host)
	upstream, usedIP, err := p.dialCONNECT(r.Context(), cleanHost, port)
	if err != nil {
		http.Error(w, "upstream dial failed", http.StatusBadGateway)
		return
	}
	tunnelStart := time.Now()
	var tunnelUp, tunnelDown atomic.Int64
	hj, ok := w.(http.Hijacker)
	if !ok {
		_ = upstream.Close()
		http.Error(w, "hijacking not supported", http.StatusInternalServerError)
		return
	}
	clientConn, bufrw, err := hj.Hijack()
	if err != nil {
		_ = upstream.Close()
		return
	}
	if !p.trackConn(clientConn) {
		_ = clientConn.Close()
		_ = upstream.Close()
		return
	}
	p.trackConn(upstream)
	p.stats.total.Add(1)
	p.stats.active.Add(1)
	defer func() {
		p.stats.active.Add(-1)
		p.untrackConn(clientConn)
		p.untrackConn(upstream)
		_ = upstream.Close()
		_ = clientConn.Close()
	}()

	_ = clientConn.SetDeadline(time.Now().Add(15 * time.Second))
	if _, err := io.WriteString(clientConn, "HTTP/1.1 200 Connection Established\r\nProxy-Agent: GitHubGreen\r\n\r\n"); err != nil {
		return
	}
	_ = clientConn.SetDeadline(time.Time{})

	// Relay any bytes already buffered by net/http after the CONNECT headers.
	if n := bufrw.Reader.Buffered(); n > 0 {
		buffered := make([]byte, n)
		if _, err := io.ReadFull(bufrw.Reader, buffered); err == nil {
			if _, err := upstream.Write(buffered); err != nil {
				return
			}
			p.stats.bytesUp.Add(int64(n))
			tunnelUp.Add(int64(n))
		}
	}

	done := make(chan struct{}, 2)
	go func() {
		_, _ = io.Copy(countingWriter{w: countingWriter{w: upstream, n: &p.stats.bytesUp}, n: &tunnelUp}, bufrw.Reader)
		closeWrite(upstream)
		done <- struct{}{}
	}()
	go func() {
		_, _ = io.Copy(countingWriter{w: countingWriter{w: clientConn, n: &p.stats.bytesDn}, n: &tunnelDown}, upstream)
		closeWrite(clientConn)
		done <- struct{}{}
	}()
	<-done
	select {
	case <-done:
	case <-time.After(3 * time.Second):
	}
	// If the client sent a handshake but received nothing back, the optimized
	// IP is likely blackholed for TLS/HTTP even though TCP connected. Cool it
	// down so the next tunnel immediately tries the backup IPs.
	if usedIP != "" && port == "443" && tunnelUp.Load() > 0 && tunnelDown.Load() == 0 && time.Since(tunnelStart) < 20*time.Second {
		p.markBadIP(cleanHost, usedIP)
	}
}

func stripHopHeaders(h http.Header) {
	for _, conn := range h.Values("Connection") {
		for _, field := range strings.Split(conn, ",") {
			if name := strings.TrimSpace(field); name != "" {
				h.Del(name)
			}
		}
	}
	for _, name := range []string{
		"Connection", "Proxy-Connection", "Keep-Alive", "Proxy-Authenticate",
		"Proxy-Authorization", "Te", "Trailer", "Transfer-Encoding", "Upgrade",
	} {
		h.Del(name)
	}
}

func (p *ProxyManager) handleHTTP(w http.ResponseWriter, r *http.Request) {
	if r.URL == nil || !r.URL.IsAbs() || r.URL.Host == "" {
		http.Error(w, "GitHubGreen local proxy. Configure it as an HTTP proxy, or fetch /pac.", http.StatusBadRequest)
		return
	}
	if r.URL.Scheme != "http" && r.URL.Scheme != "https" {
		http.Error(w, "unsupported proxy scheme", http.StatusBadRequest)
		return
	}
	p.stats.total.Add(1)
	p.stats.requests.Add(1)
	p.stats.active.Add(1)
	defer p.stats.active.Add(-1)

	outReq := r.Clone(r.Context())
	outReq.RequestURI = ""
	outReq.Host = r.Host
	if outReq.Host == "" {
		outReq.Host = outReq.URL.Host
	}
	stripHopHeaders(outReq.Header)
	if r.Body != nil {
		outReq.Body = countingReadCloser{r: r.Body, n: &p.stats.bytesUp, c: r.Body}
	}
	resp, err := p.transport.RoundTrip(outReq)
	if err != nil {
		http.Error(w, "upstream request failed: "+shortError(err), http.StatusBadGateway)
		return
	}
	defer resp.Body.Close()
	stripHopHeaders(resp.Header)
	for k, values := range resp.Header {
		for _, v := range values {
			w.Header().Add(k, v)
		}
	}
	w.WriteHeader(resp.StatusCode)
	_, _ = io.Copy(countingWriter{w: w, n: &p.stats.bytesDn}, resp.Body)
	if flusher, ok := w.(http.Flusher); ok {
		flusher.Flush()
	}
}

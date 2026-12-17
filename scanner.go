package main

import (
	"context"
	"crypto/tls"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net"
	"net/http"
	"net/url"
	"sort"
	"strings"
	"sync"
	"time"
)

// coreDomains are the GitHub domains needed for browsing, raw files, avatars,
// archives, API access and release downloads.
var coreDomains = []string{
	"github.com",
	"api.github.com",
	"raw.githubusercontent.com",
	"gist.githubusercontent.com",
	"codeload.github.com",
	"objects.githubusercontent.com",
	"release-assets.githubusercontent.com",
	"github.githubassets.com",
	"avatars.githubusercontent.com",
	"camo.githubusercontent.com",
	"user-images.githubusercontent.com",
	"github.blog",
}

var hostsSourceDefs = []struct {
	Name string
	URL  string
}{
	{"GitHub520 · Raw", "https://raw.githubusercontent.com/521xueweihan/GitHub520/main/hosts"},
	{"GitHub520 · jsDelivr", "https://cdn.jsdelivr.net/gh/521xueweihan/GitHub520@main/hosts"},
	{"GitHub520 · Fastly", "https://fastly.jsdelivr.net/gh/521xueweihan/GitHub520@main/hosts"},
	{"GitHub520 · gh-proxy.org", "https://gh-proxy.org/https://raw.githubusercontent.com/521xueweihan/GitHub520/main/hosts"},
	{"GitHub520 · gh-proxy.com", "https://gh-proxy.com/https://raw.githubusercontent.com/521xueweihan/GitHub520/main/hosts"},
}

var dohSourceDefs = []struct {
	Name     string
	Template string
}{
	{"AliDNS", "https://dns.alidns.com/resolve?name=%s&type=A"},
	{"DNSPod", "https://doh.pub/dns-query?name=%s&type=A"},
	{"Cloudflare", "https://cloudflare-dns.com/dns-query?name=%s&type=A"},
	{"Google", "https://dns.google/resolve?name=%s&type=A"},
}

// seedCandidateDefs are well-known GitHub edge IPs used as extra candidates.
// They are never trusted blindly: every seed must pass the same TLS and HTTPS
// validation as IPs from GitHub520 and DNS. When public resolvers return only
// unreachable or rate-limited addresses, these seeds often keep access working.
var seedCandidateDefs = []struct {
	Domain string
	IPs    []string
}{
	{"github.com", []string{
		"140.82.112.3", "140.82.113.3", "140.82.114.3", "140.82.116.3",
		"20.27.177.113", "20.200.245.247", "20.201.28.151", "20.26.156.215",
		"20.29.134.23", "20.87.245.0",
	}},
	{"api.github.com", []string{
		"140.82.112.6", "140.82.113.6", "140.82.114.6", "140.82.116.6", "20.200.245.245",
	}},
	{"codeload.github.com", []string{
		"140.82.112.9", "140.82.113.9", "140.82.114.9", "140.82.116.9",
	}},
}

const (
	probeTimeout         = 2600 * time.Millisecond
	validateTimeout      = 3800 * time.Millisecond
	maxCandidatesHost    = 20
	maxCandidateProbe    = 32
	maxValidationPerHost = 10
	maxFallbackIPs       = 8
	confirmLatencyCutoff = 250
)

type scanCandidate struct {
	IP      string
	Sources []string
}

func newHTTPClient(timeout time.Duration) *http.Client {
	transport := &http.Transport{
		Proxy: http.ProxyFromEnvironment,
		DialContext: (&net.Dialer{
			Timeout:   5 * time.Second,
			KeepAlive: 30 * time.Second,
		}).DialContext,
		ForceAttemptHTTP2:     true,
		MaxIdleConns:          100,
		MaxIdleConnsPerHost:   16,
		IdleConnTimeout:       30 * time.Second,
		TLSHandshakeTimeout:   5 * time.Second,
		ExpectContinueTimeout: time.Second,
	}
	return &http.Client{Timeout: timeout, Transport: transport}
}

func sourcePriority(name string) int {
	switch {
	case strings.HasPrefix(name, "GitHub520"):
		return 0
	case name == "已知节点":
		return 1
	case name == "AliDNS":
		return 2
	case name == "DNSPod":
		return 3
	case name == "本机 DNS":
		return 4
	case name == "Cloudflare":
		return 5
	case name == "Google":
		return 6
	default:
		return 7
	}
}

// parseHostsText extracts IPv4-to-hostname mappings from a hosts-formatted file.
func parseHostsText(text string) map[string][]string {
	out := make(map[string][]string)
	for _, line := range strings.Split(strings.ReplaceAll(text, "\r\n", "\n"), "\n") {
		if idx := strings.IndexByte(line, '#'); idx >= 0 {
			line = line[:idx]
		}
		fields := strings.Fields(line)
		if len(fields) < 2 {
			continue
		}
		ip := net.ParseIP(fields[0])
		if ip == nil || ip.To4() == nil {
			continue
		}
		for _, host := range fields[1:] {
			host = strings.ToLower(strings.TrimSuffix(strings.TrimSpace(host), "."))
			if host == "" || host == "localhost" {
				continue
			}
			out[host] = appendUnique(out[host], ip.To4().String())
		}
	}
	return out
}

func appendUnique(list []string, value string) []string {
	for _, v := range list {
		if v == value {
			return list
		}
	}
	return append(list, value)
}

func addCandidate(cands map[string][]scanCandidate, domain, ip, source string) {
	ip = strings.TrimSpace(ip)
	parsed := net.ParseIP(ip)
	if parsed == nil || parsed.To4() == nil {
		return
	}
	ip = parsed.To4().String()
	domain = strings.ToLower(domain)
	for i := range cands[domain] {
		if cands[domain][i].IP == ip {
			cands[domain][i].Sources = appendUnique(cands[domain][i].Sources, source)
			return
		}
	}
	if len(cands[domain]) >= maxCandidateProbe {
		return
	}
	cands[domain] = append(cands[domain], scanCandidate{IP: ip, Sources: []string{source}})
}

// RunScan collects candidate GitHub IPs from GitHub520, DoH resolvers and the
// system resolver, then validates each with a real TLS handshake to that IP.
// It returns the fastest verified IP per domain.
func RunScan(parent context.Context) *ScanResult {
	start := time.Now()
	ctx, cancel := context.WithTimeout(context.Background(), 55*time.Second)
	defer cancel()

	client := newHTTPClient(6 * time.Second)
	cands := make(map[string][]scanCandidate, len(coreDomains))
	for _, d := range coreDomains {
		cands[d] = nil
	}
	for _, def := range seedCandidateDefs {
		for _, ip := range def.IPs {
			addCandidate(cands, def.Domain, ip, "已知节点")
		}
	}

	var mu sync.Mutex
	statuses := make(map[string]SourceStatus)
	setStatus := func(st SourceStatus) {
		mu.Lock()
		statuses[st.Name] = st
		mu.Unlock()
	}

	var wg sync.WaitGroup
	// 1. GitHub520 hosts snapshots via several endpoints.
	for _, def := range hostsSourceDefs {
		def := def
		wg.Add(1)
		go func() {
			defer wg.Done()
			t0 := time.Now()
			st := SourceStatus{Name: def.Name, Kind: "hosts", LatencyMs: time.Since(t0).Milliseconds()}
			text, err := httpGetText(ctx, client, def.URL, 2<<20)
			if err != nil {
				st.Error = shortError(err)
				setStatus(st)
				return
			}
			parsed := parseHostsText(text)
			count := 0
			mu.Lock()
			for host, ips := range parsed {
				for _, ip := range ips {
					addCandidate(cands, host, ip, "GitHub520")
					count++
				}
			}
			mu.Unlock()
			st.LatencyMs = time.Since(t0).Milliseconds()
			st.Count = count
			if count == 0 {
				st.Error = "内容中没有有效 IP 条目"
				setStatus(st)
				return
			}
			st.OK = true
			setStatus(st)
		}()
	}

	// 2. DoH resolvers per domain.
	for _, def := range dohSourceDefs {
		def := def
		wg.Add(1)
		go func() {
			defer wg.Done()
			t0 := time.Now()
			var total int
			var lastErr error
			var inner sync.WaitGroup
			for _, domain := range coreDomains {
				domain := domain
				inner.Add(1)
				go func() {
					defer inner.Done()
					ips, err := queryDoH(ctx, client, def.Template, domain)
					if err != nil {
						mu.Lock()
						if lastErr == nil {
							lastErr = err
						}
						mu.Unlock()
						return
					}
					mu.Lock()
					for _, ip := range ips {
						addCandidate(cands, domain, ip, def.Name)
						total++
					}
					mu.Unlock()
				}()
			}
			inner.Wait()
			st := SourceStatus{Name: def.Name, Kind: "dns", LatencyMs: time.Since(t0).Milliseconds()}
			mu.Lock()
			st.Count = total
			mu.Unlock()
			if total == 0 {
				if lastErr == nil {
					lastErr = errors.New("没有解析结果")
				}
				st.Error = shortError(lastErr)
			} else {
				st.OK = true
			}
			setStatus(st)
		}()
	}

	// 3. Local system resolver. Results may be poisoned, but are still useful
	// as candidates and are verified by the TLS probe below.
	wg.Add(1)
	go func() {
		defer wg.Done()
		t0 := time.Now()
		var total int
		var inner sync.WaitGroup
		for _, domain := range coreDomains {
			domain := domain
			inner.Add(1)
			go func() {
				defer inner.Done()
				qctx, qcancel := context.WithTimeout(ctx, 2*time.Second)
				defer qcancel()
				ips, err := net.DefaultResolver.LookupIP(qctx, "ip4", domain)
				if err != nil {
					return
				}
				mu.Lock()
				for _, ip := range ips {
					addCandidate(cands, domain, ip.To4().String(), "本机 DNS")
					total++
				}
				mu.Unlock()
			}()
		}
		inner.Wait()
		st := SourceStatus{Name: "本机 DNS", Kind: "dns", LatencyMs: time.Since(t0).Milliseconds(), Count: total, OK: total > 0}
		if total == 0 {
			st.Error = "系统 DNS 未返回可用 IPv4 地址"
		}
		setStatus(st)
	}()

	wg.Wait()

	// 4. Validate candidates using TLS (certificate verification included).
	type probeJob struct {
		Domain   string
		IP       string
		Sources  []string
		Priority int
	}
	type probeOutcome struct {
		Domain  string
		IP      string
		Sources []string
		OK      bool
		Ms      int64
		Err     string
	}

	var jobs []probeJob
	for _, domain := range coreDomains {
		list := cands[domain]
		sort.SliceStable(list, func(i, j int) bool {
			pi, pj := 99, 99
			for _, s := range list[i].Sources {
				if p := sourcePriority(s); p < pi {
					pi = p
				}
			}
			for _, s := range list[j].Sources {
				if p := sourcePriority(s); p < pj {
					pj = p
				}
			}
			if pi != pj {
				return pi < pj
			}
			return list[i].IP < list[j].IP
		})
		if len(list) > maxCandidatesHost {
			list = list[:maxCandidatesHost]
		}
		for _, c := range list {
			priority := 99
			for _, s := range c.Sources {
				if p := sourcePriority(s); p < priority {
					priority = p
				}
			}
			jobs = append(jobs, probeJob{Domain: domain, IP: c.IP, Sources: c.Sources, Priority: priority})
		}
	}

	outcomes := make(chan probeOutcome, len(jobs))
	sem := make(chan struct{}, 24)
	var probeWG sync.WaitGroup
	for _, job := range jobs {
		job := job
		probeWG.Add(1)
		go func() {
			defer probeWG.Done()
			sem <- struct{}{}
			defer func() { <-sem }()
			ms, err := tlsProbe(ctx, job.Domain, job.IP)
			out := probeOutcome{Domain: job.Domain, IP: job.IP, Sources: job.Sources, OK: err == nil, Ms: ms}
			if err != nil {
				out.Err = shortError(err)
			}
			outcomes <- out
		}()
	}
	probeWG.Wait()
	close(outcomes)

	// Collect TLS-verified candidates per domain, fastest first.
	verified := make(map[string][]probeOutcome)
	attempts := make(map[string]int)
	lastErr := make(map[string]string)
	for out := range outcomes {
		attempts[out.Domain]++
		if !out.OK {
			lastErr[out.Domain] = out.Err
			continue
		}
		verified[out.Domain] = append(verified[out.Domain], out)
	}
	for domain := range verified {
		sort.SliceStable(verified[domain], func(i, j int) bool { return verified[domain][i].Ms < verified[domain][j].Ms })
	}

	// A single TLS measurement can be inflated by a transient spike. If the
	// fastest latency for a domain is not clearly quick, re-probe its two best
	// candidates and keep the lower measurement for each.
	if ctx.Err() == nil {
		type confirmTarget struct {
			Domain string
			IP     string
		}
		var targets []confirmTarget
		for _, domain := range coreDomains {
			list := verified[domain]
			if len(list) == 0 || list[0].Ms <= confirmLatencyCutoff {
				continue
			}
			n := len(list)
			if n > 2 {
				n = 2
			}
			for i := 0; i < n; i++ {
				targets = append(targets, confirmTarget{Domain: domain, IP: list[i].IP})
			}
		}
		if len(targets) > 0 {
			type confirmResult struct {
				Domain string
				IP     string
				OK     bool
				Ms     int64
			}
			ch := make(chan confirmResult, len(targets))
			sem2 := make(chan struct{}, 16)
			var wg2 sync.WaitGroup
			for _, target := range targets {
				target := target
				wg2.Add(1)
				go func() {
					defer wg2.Done()
					sem2 <- struct{}{}
					defer func() { <-sem2 }()
					ms, err := tlsProbe(ctx, target.Domain, target.IP)
					ch <- confirmResult{Domain: target.Domain, IP: target.IP, OK: err == nil, Ms: ms}
				}()
			}
			wg2.Wait()
			close(ch)
			for res := range ch {
				attempts[res.Domain]++
				if !res.OK {
					continue
				}
				list := verified[res.Domain]
				for i := range list {
					if list[i].IP == res.IP && res.Ms < list[i].Ms {
						list[i].Ms = res.Ms
					}
				}
				sort.SliceStable(list, func(i, j int) bool { return list[i].Ms < list[j].Ms })
				verified[res.Domain] = list
			}
		}
	}

	// Application-level validation: a TLS handshake alone is not enough, since
	// some addresses complete TLS but stall or reset HTTPS requests. Probe the
	// fastest candidates with a real HTTPS GET and keep only working ones.
	type validateOutcome struct {
		Domain string
		IP     string
		OK     bool
		Err    string
	}
	validated := make(map[string]map[string]validateOutcome)
	if ctx.Err() == nil {
		type validateJob struct {
			Domain string
			IP     string
		}
		var vjobs []validateJob
		for _, domain := range coreDomains {
			list := verified[domain]
			n := len(list)
			limit := maxValidationPerHost
			switch domain {
			case "github.com", "api.github.com", "codeload.github.com":
				// These domains have extra known seeds and are the most likely to
				// rotate working edge IPs; validate all of them before giving up.
				limit = 16
			}
			if n > limit {
				n = limit
			}
			for i := 0; i < n; i++ {
				vjobs = append(vjobs, validateJob{Domain: domain, IP: list[i].IP})
			}
		}
		if len(vjobs) > 0 {
			vch := make(chan validateOutcome, len(vjobs))
			vsem := make(chan struct{}, 16)
			var vwg sync.WaitGroup
			for _, job := range vjobs {
				job := job
				vwg.Add(1)
				go func() {
					defer vwg.Done()
					vsem <- struct{}{}
					defer func() { <-vsem }()
					_, status, err := httpsProbe(ctx, job.Domain, job.IP)
					out := validateOutcome{Domain: job.Domain, IP: job.IP, OK: err == nil && status >= 200 && status < 500 && status != http.StatusTooManyRequests}
					if err != nil {
						out.Err = shortError(err)
					} else if !out.OK {
						out.Err = fmt.Sprintf("HTTPS 状态 %d", status)
					}
					vch <- out
				}()
			}
			vwg.Wait()
			close(vch)
			for out := range vch {
				if validated[out.Domain] == nil {
					validated[out.Domain] = make(map[string]validateOutcome)
				}
				validated[out.Domain][out.IP] = out
			}
		}
	}

	// fallbacksFor orders runtime backup candidates: HTTPS-validated ones first,
	// then other TLS-verified ones, then remaining collected candidates. The
	// local proxy preflights every fallback with a full HTTPS request before it
	// is used, so unvalidated candidates are safe to keep as last resorts.
	fallbacksFor := func(domain, primary string, groups ...[]string) []string {
		seen := map[string]bool{primary: true}
		out := []string{}
		add := func(ip string) {
			ip = strings.TrimSpace(ip)
			if ip == "" || seen[ip] || len(out) >= maxFallbackIPs {
				return
			}
			seen[ip] = true
			out = append(out, ip)
		}
		for _, group := range groups {
			for _, ip := range group {
				add(ip)
			}
		}
		for _, c := range cands[domain] {
			add(c.IP)
		}
		return out
	}

	domains := make([]DomainResult, 0, len(coreDomains))
	for _, domain := range coreDomains {
		res := DomainResult{Domain: domain, Attempts: attempts[domain]}
		list := verified[domain]
		if len(list) == 0 {
			if res.Attempts == 0 {
				res.Error = "未获取到候选 IP"
			} else {
				msg := lastErr[domain]
				if msg == "" {
					msg = "连接失败"
				}
				res.Error = fmt.Sprintf("%d 个候选 IP 均不可用（%s）", res.Attempts, msg)
			}
			domains = append(domains, res)
			continue
		}

		var valid []probeOutcome
		for _, c := range list {
			vo, checked := validated[domain][c.IP]
			if !checked {
				continue
			}
			if vo.OK {
				valid = append(valid, c)
			}
		}
		if len(valid) == 0 {
			// No candidate passed the HTTPS probe. If some completed a verified
			// TLS handshake, keep them as "TLS-only" candidates: the local proxy
			// re-validates each IP with a real HTTPS request before using it and
			// fails over to the next one, so a transient network stall does not
			// wipe out an entire domain. Hosts entries are marked as TLS-only in
			// the UI so the lower confidence is visible.
			best := list[0]
			res.OK = true
			res.TLSOnly = true
			res.IP = best.IP
			res.LatencyMs = best.Ms
			if res.LatencyMs <= 0 {
				res.LatencyMs = 1
			}
			res.Source = strings.Join(best.Sources, "+")
			var rest []string
			for i := 1; i < len(list); i++ {
				rest = append(rest, list[i].IP)
			}
			res.FallbackIPs = fallbacksFor(domain, res.IP, rest)
			domains = append(domains, res)
			continue
		}
		sort.SliceStable(valid, func(i, j int) bool { return valid[i].Ms < valid[j].Ms })
		best := valid[0]
		res.OK = true
		res.IP = best.IP
		res.LatencyMs = best.Ms
		if res.LatencyMs <= 0 {
			res.LatencyMs = 1
		}
		res.Source = strings.Join(best.Sources, "+")
		var validatedAlternatives, tlsVerified []string
		for i := 1; i < len(valid); i++ {
			validatedAlternatives = append(validatedAlternatives, valid[i].IP)
		}
		for _, c := range list {
			tlsVerified = append(tlsVerified, c.IP)
		}
		res.FallbackIPs = fallbacksFor(domain, res.IP, validatedAlternatives, tlsVerified)
		domains = append(domains, res)
	}

	sources := make([]SourceStatus, 0, len(statuses))
	for _, st := range statuses {
		sources = append(sources, st)
	}
	sort.SliceStable(sources, func(i, j int) bool {
		if sources[i].Kind != sources[j].Kind {
			return sources[i].Kind == "hosts"
		}
		pi, pj := sourcePriority(sources[i].Name), sourcePriority(sources[j].Name)
		if pi != pj {
			return pi < pj
		}
		return sources[i].Name < sources[j].Name
	})

	return &ScanResult{
		At:         time.Now().UnixMilli(),
		DurationMs: time.Since(start).Milliseconds(),
		Domains:    domains,
		Sources:    sources,
	}
}

func tlsProbe(parent context.Context, domain, ip string) (int64, error) {
	ctx, cancel := context.WithTimeout(parent, probeTimeout)
	defer cancel()
	start := time.Now()
	dialer := &net.Dialer{Timeout: probeTimeout}
	conn, err := dialer.DialContext(ctx, "tcp", net.JoinHostPort(ip, "443"))
	if err != nil {
		return 0, err
	}
	tlsConn := tls.Client(conn, &tls.Config{
		ServerName: domain,
		MinVersion: tls.VersionTLS12,
	})
	_ = tlsConn.SetDeadline(time.Now().Add(probeTimeout))
	if err := tlsConn.HandshakeContext(ctx); err != nil {
		_ = conn.Close()
		return 0, err
	}
	ms := time.Since(start).Milliseconds()
	_ = tlsConn.Close()
	if ms < 1 {
		ms = 1
	}
	return ms, nil
}

// httpsProbe performs a real HTTPS request to domain through a specific IP,
// including certificate verification. A status code below 500 (except 429)
// counts as a reachable server; the caller decides acceptance.
func httpsProbe(parent context.Context, domain, ip string) (int64, int, error) {
	ctx, cancel := context.WithTimeout(parent, validateTimeout)
	defer cancel()
	dialer := &net.Dialer{Timeout: 2800 * time.Millisecond}
	transport := &http.Transport{
		Proxy: nil,
		DialContext: func(dctx context.Context, network, addr string) (net.Conn, error) {
			return dialer.DialContext(dctx, "tcp", net.JoinHostPort(ip, "443"))
		},
		TLSClientConfig:       &tls.Config{ServerName: domain, MinVersion: tls.VersionTLS12},
		ForceAttemptHTTP2:     true,
		DisableKeepAlives:     true,
		TLSHandshakeTimeout:   3 * time.Second,
		ResponseHeaderTimeout: 3 * time.Second,
	}
	defer transport.CloseIdleConnections()
	client := &http.Client{
		Transport: transport,
		CheckRedirect: func(req *http.Request, via []*http.Request) error {
			return http.ErrUseLastResponse
		},
	}
	req, err := http.NewRequestWithContext(ctx, http.MethodGet, "https://"+domain+"/", nil)
	if err != nil {
		return 0, 0, err
	}
	req.Header.Set("User-Agent", "GitHubGreen/"+version)
	req.Header.Set("Accept-Encoding", "identity")
	req.Header.Set("Range", "bytes=0-1023")
	start := time.Now()
	resp, err := client.Do(req)
	if err != nil {
		return 0, 0, err
	}
	ms := time.Since(start).Milliseconds()
	status := resp.StatusCode
	_ = resp.Body.Close()
	if ms < 1 {
		ms = 1
	}
	return ms, status, nil
}

func queryDoH(ctx context.Context, client *http.Client, template, domain string) ([]string, error) {
	endpoint := fmt.Sprintf(template, url.QueryEscape(domain))
	qctx, cancel := context.WithTimeout(ctx, 4500*time.Millisecond)
	defer cancel()
	req, err := http.NewRequestWithContext(qctx, http.MethodGet, endpoint, nil)
	if err != nil {
		return nil, err
	}
	req.Header.Set("Accept", "application/dns-json")
	req.Header.Set("User-Agent", "GitHubGreen/"+version)
	resp, err := client.Do(req)
	if err != nil {
		return nil, err
	}
	defer resp.Body.Close()
	if resp.StatusCode != http.StatusOK {
		_, _ = io.Copy(io.Discard, io.LimitReader(resp.Body, 4096))
		return nil, fmt.Errorf("HTTP %d", resp.StatusCode)
	}
	var payload struct {
		Status int `json:"Status"`
		Answer []struct {
			Type int    `json:"type"`
			Data string `json:"data"`
		} `json:"Answer"`
	}
	if err := json.NewDecoder(io.LimitReader(resp.Body, 1<<20)).Decode(&payload); err != nil {
		return nil, fmt.Errorf("解析 DoH 响应失败: %w", err)
	}
	if payload.Status != 0 {
		return nil, fmt.Errorf("DoH 状态码 %d", payload.Status)
	}
	var ips []string
	for _, ans := range payload.Answer {
		if ans.Type != 1 {
			continue
		}
		if ip := net.ParseIP(strings.TrimSpace(ans.Data)); ip != nil && ip.To4() != nil {
			ips = appendUnique(ips, ip.To4().String())
		}
	}
	if len(ips) == 0 {
		return nil, errors.New("没有 A 记录")
	}
	return ips, nil
}

func httpGetText(parent context.Context, client *http.Client, rawurl string, limit int64) (string, error) {
	ctx, cancel := context.WithTimeout(parent, 6*time.Second)
	defer cancel()
	req, err := http.NewRequestWithContext(ctx, http.MethodGet, rawurl, nil)
	if err != nil {
		return "", err
	}
	req.Header.Set("User-Agent", "GitHubGreen/"+version)
	resp, err := client.Do(req)
	if err != nil {
		return "", err
	}
	defer resp.Body.Close()
	if resp.StatusCode != http.StatusOK {
		_, _ = io.Copy(io.Discard, io.LimitReader(resp.Body, 4096))
		return "", fmt.Errorf("HTTP %d", resp.StatusCode)
	}
	data, err := io.ReadAll(io.LimitReader(resp.Body, limit+1))
	if err != nil {
		return "", err
	}
	if int64(len(data)) > limit {
		return "", errors.New("响应内容过大")
	}
	return string(data), nil
}

// shortError turns verbose network errors into a compact Chinese-friendly hint.
func shortError(err error) string {
	if err == nil {
		return ""
	}
	var ne net.Error
	if errors.As(err, &ne) && ne.Timeout() {
		return "连接超时"
	}
	msg := err.Error()
	var ue *url.Error
	if errors.As(err, &ue) && ue.Err != nil {
		msg = ue.Err.Error()
	}
	lower := strings.ToLower(msg)
	switch {
	case strings.Contains(lower, "certificate") || strings.Contains(lower, "x509"):
		return "TLS 证书校验失败"
	case strings.Contains(lower, "connection refused"):
		return "连接被拒绝"
	case strings.Contains(lower, "connection reset"):
		return "连接被重置"
	case strings.Contains(lower, "no such host"):
		return "域名解析失败"
	case strings.Contains(lower, "network is unreachable"):
		return "网络不可达"
	case strings.Contains(lower, "deadline exceeded") || strings.Contains(lower, "timeout"):
		return "连接超时"
	case strings.Contains(lower, "eof"):
		return "连接被断开"
	}
	if len(msg) > 70 {
		msg = msg[:70] + "…"
	}
	return msg
}

// buildIPMap returns the optimized IP list per domain: the validated primary
// address first, followed by validated backups the local proxy can fail over to.
func buildIPMap(scan *ScanResult) map[string][]string {
	out := make(map[string][]string)
	if scan == nil {
		return out
	}
	for _, d := range scan.Domains {
		if !d.OK || d.IP == "" {
			continue
		}
		ips := []string{d.IP}
		for _, fb := range d.FallbackIPs {
			if fb == "" {
				continue
			}
			dup := false
			for _, existing := range ips {
				if existing == fb {
					dup = true
					break
				}
			}
			if !dup {
				ips = append(ips, fb)
			}
		}
		out[strings.ToLower(d.Domain)] = ips
	}
	return out
}

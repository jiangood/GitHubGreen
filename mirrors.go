package main

import (
	"context"
	"fmt"
	"io"
	"net/http"
	"net/url"
	"sort"
	"strings"
	"sync"
	"time"
)

var builtinMirrorDefs = []struct {
	ID       string
	Name     string
	Template string
}{
	{"gh-proxy-org", "gh-proxy.org", "https://gh-proxy.org/{url}"},
	{"gh-proxy-com", "gh-proxy.com", "https://gh-proxy.com/{url}"},
	{"ghproxy-vip", "ghproxy.vip", "https://ghproxy.vip/{url}"},
	{"ghproxy-net", "ghproxy.net", "https://ghproxy.net/{url}"},
	{"ghfast-top", "ghfast.top", "https://ghfast.top/{url}"},
}

const mirrorTestURL = "https://github.com/octocat/Hello-World/archive/refs/heads/master.zip"
const maxCustomMirrors = 8

func normalizeMirrorTemplate(raw string) (string, error) {
	raw = strings.TrimSpace(raw)
	if raw == "" {
		return "", fmt.Errorf("镜像地址为空")
	}
	if !strings.Contains(raw, "{url}") {
		raw = strings.TrimRight(raw, "/") + "/{url}"
	}
	sample := strings.ReplaceAll(raw, "{url}", mirrorTestURL)
	u, err := url.Parse(sample)
	if err != nil || u.Host == "" {
		return "", fmt.Errorf("无效的镜像地址: %s", raw)
	}
	if u.Scheme != "https" && u.Scheme != "http" {
		return "", fmt.Errorf("镜像地址必须以 http:// 或 https:// 开头")
	}
	if u.User != nil {
		return "", fmt.Errorf("镜像地址不能包含账号或 Token")
	}
	if strings.ContainsAny(raw, " \t\r\n") {
		return "", fmt.Errorf("镜像地址不能包含空白字符")
	}
	return raw, nil
}

// buildMirrors merges built-in and custom mirrors with cached health results.
func buildMirrors(settings Settings, previous []Mirror) []Mirror {
	cache := make(map[string]Mirror)
	for _, m := range previous {
		cache[m.ID+"|"+m.Template] = m
	}
	out := make([]Mirror, 0, len(builtinMirrorDefs)+len(settings.CustomMirrors))
	for _, def := range builtinMirrorDefs {
		m := Mirror{ID: def.ID, Name: def.Name, Template: def.Template, Builtin: true}
		if cached, ok := cache[m.ID+"|"+m.Template]; ok {
			m.OK, m.LatencyMs, m.Error, m.TestedAt = cached.OK, cached.LatencyMs, cached.Error, cached.TestedAt
		}
		out = append(out, m)
	}
	seen := make(map[string]bool)
	customIdx := 0
	for _, raw := range settings.CustomMirrors {
		tpl, err := normalizeMirrorTemplate(raw)
		if err != nil || seen[tpl] {
			continue
		}
		seen[tpl] = true
		customIdx++
		id := fmt.Sprintf("custom-%d", customIdx)
		u, _ := url.Parse(strings.ReplaceAll(tpl, "{url}", ""))
		name := "自定义镜像"
		if u != nil && u.Host != "" {
			name = u.Host
		}
		m := Mirror{ID: id, Name: name, Template: tpl}
		if cached, ok := cache[id+"|"+tpl]; ok {
			m.OK, m.LatencyMs, m.Error, m.TestedAt = cached.OK, cached.LatencyMs, cached.Error, cached.TestedAt
		}
		out = append(out, m)
	}
	return out
}

func mirrorURL(template, original string) string {
	return strings.ReplaceAll(template, "{url}", original)
}

// CheckMirrors verifies every mirror by fetching the first bytes of a real
// GitHub zip archive through it and checking the ZIP magic number.
func CheckMirrors(parent context.Context, mirrors []Mirror) []Mirror {
	ctx, cancel := context.WithTimeout(context.Background(), 20*time.Second)
	defer cancel()
	client := newHTTPClient(10 * time.Second)
	results := make([]Mirror, len(mirrors))
	sem := make(chan struct{}, 8)
	var wg sync.WaitGroup
	for i, m := range mirrors {
		i, m := i, m
		wg.Add(1)
		go func() {
			defer wg.Done()
			sem <- struct{}{}
			defer func() { <-sem }()
			ok, latency, err := probeMirror(ctx, client, m.Template)
			m.OK = ok
			m.LatencyMs = latency
			m.Error = ""
			if err != nil {
				m.Error = shortError(err)
			}
			m.TestedAt = time.Now().UnixMilli()
			results[i] = m
		}()
	}
	wg.Wait()
	sort.SliceStable(results, func(i, j int) bool {
		if results[i].OK != results[j].OK {
			return results[i].OK
		}
		if results[i].OK && results[i].LatencyMs != results[j].LatencyMs {
			return results[i].LatencyMs < results[j].LatencyMs
		}
		return false
	})
	return results
}

func probeMirror(parent context.Context, client *http.Client, template string) (bool, int64, error) {
	ctx, cancel := context.WithTimeout(parent, 9*time.Second)
	defer cancel()
	target := mirrorURL(template, mirrorTestURL)
	req, err := http.NewRequestWithContext(ctx, http.MethodGet, target, nil)
	if err != nil {
		return false, 0, err
	}
	req.Header.Set("Range", "bytes=0-1023")
	req.Header.Set("Accept-Encoding", "identity")
	req.Header.Set("User-Agent", "GitHubGreen/"+version)
	start := time.Now()
	resp, err := client.Do(req)
	if err != nil {
		return false, 0, err
	}
	defer resp.Body.Close()
	if resp.StatusCode != http.StatusOK && resp.StatusCode != http.StatusPartialContent {
		_, _ = io.Copy(io.Discard, io.LimitReader(resp.Body, 2048))
		return false, 0, fmt.Errorf("HTTP %d", resp.StatusCode)
	}
	buf := make([]byte, 1024)
	n, readErr := io.ReadFull(resp.Body, buf)
	if readErr != nil && readErr != io.ErrUnexpectedEOF && readErr != io.EOF {
		return false, 0, readErr
	}
	if n < 4 || buf[0] != 'P' || buf[1] != 'K' {
		return false, 0, fmt.Errorf("返回内容不是有效的 ZIP 文件")
	}
	ms := time.Since(start).Milliseconds()
	if ms < 1 {
		ms = 1
	}
	return true, ms, nil
}

// applyMirrorResults copies fresh health results onto the current mirror list
// (which may include newly added custom mirrors) and sorts working mirrors
// first by latency.
func applyMirrorResults(current, checked []Mirror) []Mirror {
	byKey := make(map[string]Mirror, len(checked))
	for _, m := range checked {
		byKey[m.ID+"|"+m.Template] = m
	}
	out := make([]Mirror, len(current))
	copy(out, current)
	for i := range out {
		if fresh, ok := byKey[out[i].ID+"|"+out[i].Template]; ok {
			out[i].OK = fresh.OK
			out[i].LatencyMs = fresh.LatencyMs
			out[i].Error = fresh.Error
			out[i].TestedAt = fresh.TestedAt
		}
	}
	sort.SliceStable(out, func(i, j int) bool {
		if out[i].OK != out[j].OK {
			return out[i].OK
		}
		if out[i].OK && out[i].LatencyMs != out[j].LatencyMs {
			return out[i].LatencyMs < out[j].LatencyMs
		}
		return false
	})
	return out
}

// isGitHubURL reports whether the URL points to a GitHub-controlled host that
// public prefix mirrors are meant to accelerate.
func isGitHubURL(host string) bool {
	host = strings.ToLower(strings.TrimSuffix(host, "."))
	if host == "github.com" || host == "www.github.com" {
		return true
	}
	return strings.HasSuffix(host, ".github.com") || strings.HasSuffix(host, ".githubusercontent.com")
}

func normalizeUserURL(raw string) (*url.URL, error) {
	raw = strings.TrimSpace(raw)
	if raw == "" {
		return nil, fmt.Errorf("请输入 GitHub 链接")
	}
	raw = strings.Trim(raw, "\"'")
	if !strings.Contains(raw, "://") {
		raw = "https://" + raw
	}
	u, err := url.Parse(raw)
	if err != nil || u.Host == "" {
		return nil, fmt.Errorf("链接格式不正确")
	}
	if u.Scheme != "https" && u.Scheme != "http" {
		return nil, fmt.Errorf("仅支持 http/https 链接")
	}
	if u.User != nil {
		return nil, fmt.Errorf("请勿在链接中包含账号或 Token")
	}
	return u, nil
}

// convertURL builds mirror-prefixed candidates for a pasted link.
func convertURL(raw string, mirrors []Mirror) (ConvertResponse, error) {
	u, err := normalizeUserURL(raw)
	if err != nil {
		return ConvertResponse{}, err
	}
	original := u.String()
	host := strings.ToLower(u.Hostname())
	github := isGitHubURL(host)
	resp := ConvertResponse{
		Input:       original,
		TargetHost:  host,
		IsGitHub:    github,
		Candidates:  []ConvertCandidate{},
		Recommended: -1,
	}
	if github {
		for _, m := range mirrors {
			resp.Candidates = append(resp.Candidates, ConvertCandidate{
				MirrorID:  m.ID,
				Name:      m.Name,
				URL:       mirrorURL(m.Template, original),
				Available: m.OK,
				LatencyMs: m.LatencyMs,
				Error:     m.Error,
			})
		}
	}
	directIdx := len(resp.Candidates)
	resp.Candidates = append(resp.Candidates, ConvertCandidate{
		MirrorID:  "direct",
		Name:      "GitHub 直连",
		URL:       original,
		Available: true,
		Direct:    true,
	})
	for i, c := range resp.Candidates {
		if !c.Direct && c.Available {
			resp.Recommended = i
			break
		}
	}
	if resp.Recommended < 0 {
		resp.Recommended = directIdx
	}
	return resp, nil
}

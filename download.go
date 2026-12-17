package main

import (
	"context"
	"crypto/rand"
	"encoding/hex"
	"errors"
	"fmt"
	"io"
	"net"
	"net/http"
	"net/url"
	"os"
	"path"
	"path/filepath"
	"sort"
	"strconv"
	"strings"
	"sync"
	"time"
	"unicode"
)

// DownloadManager runs accelerated downloads with automatic mirror fallback.
type DownloadManager struct {
	mu        sync.Mutex
	tasks     []*DownloadTask
	cancels   map[string]context.CancelFunc
	dir       string
	mirrorsFn func() []Mirror
	onChange  func()
	client    *http.Client
}

func NewDownloadManager(dir string, mirrorsFn func() []Mirror, onChange func()) *DownloadManager {
	transport := &http.Transport{
		Proxy: http.ProxyFromEnvironment,
		DialContext: (&net.Dialer{
			Timeout:   15 * time.Second,
			KeepAlive: 30 * time.Second,
		}).DialContext,
		ForceAttemptHTTP2:     true,
		MaxIdleConns:          16,
		MaxIdleConnsPerHost:   4,
		IdleConnTimeout:       30 * time.Second,
		TLSHandshakeTimeout:   12 * time.Second,
		ResponseHeaderTimeout: 25 * time.Second,
		ExpectContinueTimeout: time.Second,
	}
	return &DownloadManager{
		cancels:   make(map[string]context.CancelFunc),
		dir:       dir,
		mirrorsFn: mirrorsFn,
		onChange:  onChange,
		client:    &http.Client{Transport: transport},
	}
}

func (d *DownloadManager) Load(tasks []*DownloadTask) {
	d.mu.Lock()
	defer d.mu.Unlock()
	for _, t := range tasks {
		if t == nil {
			continue
		}
		cp := *t
		if cp.Status == "downloading" || cp.Status == "queued" {
			cp.Status = "failed"
			cp.Error = "上次运行中断，可点击重试"
			cp.Speed = 0
			cp.FinishedAt = time.Now().UnixMilli()
			if cp.Path != "" {
				_ = os.Remove(cp.Path + ".part")
			}
		}
		d.tasks = append(d.tasks, &cp)
	}
}

func (d *DownloadManager) Snapshot() []*DownloadTask {
	d.mu.Lock()
	defer d.mu.Unlock()
	out := make([]*DownloadTask, 0, len(d.tasks))
	for _, t := range d.tasks {
		cp := *t
		out = append(out, &cp)
	}
	return out
}

func (d *DownloadManager) findLocked(id string) (*DownloadTask, int) {
	for i, t := range d.tasks {
		if t.ID == id {
			return t, i
		}
	}
	return nil, -1
}

func newTaskID() string {
	b := make([]byte, 3)
	_, _ = rand.Read(b)
	return "dl-" + strconv.FormatInt(time.Now().UnixMilli(), 36) + "-" + hex.EncodeToString(b)
}

func (d *DownloadManager) Start(rawURL, mirrorChoice string) (*DownloadTask, error) {
	u, err := normalizeUserURL(rawURL)
	if err != nil {
		return nil, err
	}
	original := u.String()
	if mirrorChoice == "" {
		mirrorChoice = "auto"
	}
	if mirrorChoice != "auto" && mirrorChoice != "direct" {
		found := false
		for _, m := range d.mirrorsFn() {
			if m.ID == mirrorChoice {
				found = true
				break
			}
		}
		if !found {
			return nil, errors.New("所选下载镜像不存在")
		}
	}
	baseName := sanitizeFilename(filenameFromURL(u))

	d.mu.Lock()
	finalPath := d.uniquePathLocked(baseName)
	task := &DownloadTask{
		ID:           newTaskID(),
		URL:          original,
		MirrorChoice: mirrorChoice,
		Filename:     filepath.Base(finalPath),
		Path:         finalPath,
		Status:       "downloading",
		CreatedAt:    time.Now().UnixMilli(),
	}
	ctx, cancel := context.WithCancel(context.Background())
	d.tasks = append([]*DownloadTask{task}, d.tasks...)
	d.cancels[task.ID] = cancel
	cp := *task
	d.mu.Unlock()

	go d.run(ctx, task.ID)
	d.notify()
	return &cp, nil
}

func (d *DownloadManager) Retry(id string) (*DownloadTask, error) {
	d.mu.Lock()
	t, _ := d.findLocked(id)
	if t == nil {
		d.mu.Unlock()
		return nil, errors.New("下载任务不存在")
	}
	if t.Status == "downloading" {
		d.mu.Unlock()
		return nil, errors.New("任务正在下载中")
	}
	u, err := normalizeUserURL(t.URL)
	if err != nil {
		d.mu.Unlock()
		return nil, err
	}
	base := sanitizeFilename(filenameFromURL(u))
	// Exclude this task's own path from collision detection so retry can reuse it
	// when the partial/failed file is not present.
	oldPath := t.Path
	t.Path = ""
	newPath := d.uniquePathLocked(base)
	if oldPath != "" {
		_ = os.Remove(oldPath + ".part")
	}
	now := time.Now().UnixMilli()
	t.Filename = filepath.Base(newPath)
	t.Path = newPath
	t.Status = "downloading"
	t.Total = 0
	t.Done = 0
	t.Speed = 0
	t.Error = ""
	t.Source = ""
	t.SourceURL = ""
	t.CreatedAt = now
	t.FinishedAt = 0
	ctx, cancel := context.WithCancel(context.Background())
	d.cancels[id] = cancel
	cp := *t
	d.mu.Unlock()

	go d.run(ctx, id)
	d.notify()
	return &cp, nil
}

func (d *DownloadManager) Cancel(id string) error {
	d.mu.Lock()
	t, _ := d.findLocked(id)
	if t == nil {
		d.mu.Unlock()
		return errors.New("下载任务不存在")
	}
	cancel := d.cancels[id]
	d.mu.Unlock()
	if cancel != nil {
		cancel()
	}
	return nil
}

func (d *DownloadManager) Remove(id string) error {
	d.mu.Lock()
	t, idx := d.findLocked(id)
	if t == nil {
		d.mu.Unlock()
		return errors.New("下载任务不存在")
	}
	cancel := d.cancels[id]
	delete(d.cancels, id)
	part := t.Path + ".part"
	d.tasks = append(d.tasks[:idx], d.tasks[idx+1:]...)
	d.mu.Unlock()
	if cancel != nil {
		cancel()
	}
	_ = os.Remove(part)
	d.notify()
	return nil
}

func (d *DownloadManager) notify() {
	if d.onChange != nil {
		d.onChange()
	}
}

func (d *DownloadManager) uniquePathLocked(filename string) string {
	ext := filepath.Ext(filename)
	stem := strings.TrimSuffix(filename, ext)
	for i := 0; i < 10000; i++ {
		name := filename
		if i > 0 {
			name = fmt.Sprintf("%s (%d)%s", stem, i, ext)
		}
		candidate := filepath.Join(d.dir, name)
		if _, err := os.Stat(candidate); err == nil {
			continue
		}
		if _, err := os.Stat(candidate + ".part"); err == nil {
			continue
		}
		used := false
		for _, t := range d.tasks {
			if t.Path == candidate && t.Status == "downloading" {
				used = true
				break
			}
		}
		if used {
			continue
		}
		return candidate
	}
	return filepath.Join(d.dir, fmt.Sprintf("%d-%s", time.Now().UnixNano(), filename))
}

type downloadCandidate struct {
	URL   string
	Label string
}

func (d *DownloadManager) candidates(rawURL, choice string) []downloadCandidate {
	direct := downloadCandidate{URL: rawURL, Label: "直连"}
	u, err := url.Parse(rawURL)
	if err != nil || u.Host == "" || !isGitHubURL(u.Hostname()) {
		return []downloadCandidate{direct}
	}
	mirrors := d.mirrorsFn()
	if choice == "direct" {
		return []downloadCandidate{direct}
	}
	var ordered []Mirror
	if choice == "auto" {
		for _, m := range mirrors {
			if m.OK {
				ordered = append(ordered, m)
			}
		}
		sort.SliceStable(ordered, func(i, j int) bool { return ordered[i].LatencyMs < ordered[j].LatencyMs })
	} else {
		for _, m := range mirrors {
			if m.ID == choice {
				ordered = append(ordered, m)
				break
			}
		}
	}
	out := make([]downloadCandidate, 0, len(ordered)+1)
	for _, m := range ordered {
		out = append(out, downloadCandidate{URL: mirrorURL(m.Template, rawURL), Label: m.Name})
	}
	out = append(out, direct)
	return out
}

func (d *DownloadManager) run(ctx context.Context, id string) {
	d.mu.Lock()
	t, _ := d.findLocked(id)
	if t == nil {
		d.mu.Unlock()
		return
	}
	rawURL, choice, finalPath := t.URL, t.MirrorChoice, t.Path
	d.mu.Unlock()

	cands := d.candidates(rawURL, choice)
	var errs []string
	for _, cand := range cands {
		if ctx.Err() != nil {
			d.finishCanceled(id, finalPath)
			return
		}
		d.mu.Lock()
		if cur, _ := d.findLocked(id); cur != nil {
			cur.Source = cand.Label
			cur.SourceURL = cand.URL
		}
		d.mu.Unlock()
		d.notify()

		err := d.downloadOnce(ctx, id, cand, finalPath)
		if ctx.Err() != nil {
			d.finishCanceled(id, finalPath)
			return
		}
		if err == nil {
			d.mu.Lock()
			if cur, _ := d.findLocked(id); cur != nil {
				if cur.Total <= 0 {
					cur.Total = cur.Done
				}
				cur.Done = cur.Total
				cur.Speed = 0
				cur.Status = "done"
				cur.Error = ""
				cur.FinishedAt = time.Now().UnixMilli()
			}
			delete(d.cancels, id)
			d.mu.Unlock()
			d.notify()
			return
		}
		errs = append(errs, cand.Label+": "+shortError(err))
		_ = os.Remove(finalPath + ".part")
	}
	msg := "所有下载通道均失败"
	if len(errs) > 0 {
		// Keep the message short enough for the UI.
		last := errs[len(errs)-1]
		if len(last) > 160 {
			last = last[:160] + "…"
		}
		msg = "下载失败（" + last + "）"
	}
	d.mu.Lock()
	if cur, _ := d.findLocked(id); cur != nil {
		cur.Status = "failed"
		cur.Speed = 0
		cur.Error = msg
		cur.FinishedAt = time.Now().UnixMilli()
	}
	delete(d.cancels, id)
	d.mu.Unlock()
	d.notify()
}

func (d *DownloadManager) finishCanceled(id, finalPath string) {
	_ = os.Remove(finalPath + ".part")
	d.mu.Lock()
	if cur, _ := d.findLocked(id); cur != nil && cur.Status == "downloading" {
		cur.Status = "canceled"
		cur.Speed = 0
		cur.Error = ""
		cur.FinishedAt = time.Now().UnixMilli()
	}
	delete(d.cancels, id)
	d.mu.Unlock()
	d.notify()
}

func (d *DownloadManager) downloadOnce(ctx context.Context, id string, cand downloadCandidate, finalPath string) error {
	req, err := http.NewRequestWithContext(ctx, http.MethodGet, cand.URL, nil)
	if err != nil {
		return err
	}
	req.Header.Set("User-Agent", "GitHubGreen/"+version)
	req.Header.Set("Accept-Encoding", "identity")
	resp, err := d.client.Do(req)
	if err != nil {
		return err
	}
	defer resp.Body.Close()
	if resp.StatusCode != http.StatusOK && resp.StatusCode != http.StatusPartialContent {
		_, _ = io.Copy(io.Discard, io.LimitReader(resp.Body, 4096))
		return fmt.Errorf("HTTP %d", resp.StatusCode)
	}
	partPath := finalPath + ".part"
	f, err := os.OpenFile(partPath, os.O_CREATE|os.O_WRONLY|os.O_TRUNC, 0o644)
	if err != nil {
		return err
	}
	closed := false
	defer func() {
		if !closed {
			_ = f.Close()
		}
	}()

	total := resp.ContentLength
	if total < 0 {
		total = 0
	}
	d.mu.Lock()
	if cur, _ := d.findLocked(id); cur != nil {
		cur.Total = total
		cur.Done = 0
		cur.Speed = 0
	}
	d.mu.Unlock()

	buf := make([]byte, 64*1024)
	var done int64
	lastTick := time.Now()
	var lastDone int64
	lastPersist := time.Now()
	for {
		n, rerr := resp.Body.Read(buf)
		if n > 0 {
			if _, werr := f.Write(buf[:n]); werr != nil {
				return werr
			}
			done += int64(n)
			now := time.Now()
			elapsed := now.Sub(lastTick)
			var speed int64
			if elapsed >= 300*time.Millisecond {
				speed = int64(float64(done-lastDone) / elapsed.Seconds())
				lastTick = now
				lastDone = done
			}
			d.mu.Lock()
			if cur, _ := d.findLocked(id); cur != nil {
				cur.Done = done
				if elapsed >= 300*time.Millisecond {
					cur.Speed = speed
				}
			}
			d.mu.Unlock()
			if now.Sub(lastPersist) >= 1200*time.Millisecond {
				lastPersist = now
				d.notify()
			}
		}
		if rerr == io.EOF {
			break
		}
		if rerr != nil {
			return rerr
		}
	}
	if err := ctx.Err(); err != nil {
		return err
	}
	if total > 0 && done != total {
		return fmt.Errorf("下载不完整（%d/%d 字节）", done, total)
	}
	if err := f.Close(); err != nil {
		closed = true
		return err
	}
	closed = true
	if err := os.Rename(partPath, finalPath); err != nil {
		return err
	}
	return nil
}

func filenameFromURL(u *url.URL) string {
	if u == nil {
		return "github-download"
	}
	p := u.EscapedPath()
	if p == "" || strings.HasSuffix(p, "/") {
		return "github-download"
	}
	base := path.Base(p)
	if base == "." || base == "/" || base == "" {
		return "github-download"
	}
	if decoded, err := url.PathUnescape(base); err == nil {
		base = decoded
	}
	return base
}

// sanitizeFilename makes a URL-derived name safe on both Windows and Linux.
func sanitizeFilename(name string) string {
	name = strings.TrimSpace(name)
	var b strings.Builder
	for _, r := range name {
		if r < 32 || r == 127 || unicode.IsControl(r) || strings.ContainsRune(`<>:"/\|?*`, r) {
			b.WriteRune('_')
		} else {
			b.WriteRune(r)
		}
	}
	name = strings.TrimSpace(b.String())
	name = strings.TrimRight(name, ". ")
	if name == "" || name == "." || name == ".." {
		return "github-download"
	}
	if len(name) > 160 {
		ext := filepath.Ext(name)
		if len(ext) > 24 {
			ext = ""
		}
		stem := strings.TrimSuffix(name, ext)
		maxStem := 160 - len(ext)
		runes := []rune(stem)
		for len(string(runes)) > maxStem && len(runes) > 1 {
			runes = runes[:len(runes)-1]
		}
		name = string(runes) + ext
	}
	upper := strings.ToUpper(name)
	reserved := map[string]bool{"CON": true, "PRN": true, "AUX": true, "NUL": true}
	for i := 1; i <= 9; i++ {
		reserved[fmt.Sprintf("COM%d", i)] = true
		reserved[fmt.Sprintf("LPT%d", i)] = true
	}
	base := upper
	if idx := strings.IndexByte(base, '.'); idx >= 0 {
		base = base[:idx]
	}
	if reserved[strings.TrimSpace(base)] {
		name = "_" + name
	}
	return name
}

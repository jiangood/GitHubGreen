package main

import (
	"archive/tar"
	"archive/zip"
	"compress/gzip"
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net/http"
	"net/url"
	"os"
	"os/exec"
	"path/filepath"
	"runtime"
	"strconv"
	"strings"
	"time"
)

const githubRepo = "jiangood/GitHubGreen"

type UpdateState struct {
	CurrentVersion string `json:"currentVersion"`
	LatestVersion  string `json:"latestVersion"`
	HasUpdate      bool   `json:"hasUpdate"`
	ReleaseURL     string `json:"releaseUrl"`
	Notes          string `json:"notes"`
	AssetName      string `json:"assetName"`
	AssetURL       string `json:"assetUrl"`
	ChecksumsURL   string `json:"checksumsUrl"`
	State          string `json:"state"` // idle|checking|available|upToDate|downloading|installing|installed|error
	Error          string `json:"error,omitempty"`
	Detail         string `json:"detail,omitempty"`
	CheckedAt      int64  `json:"checkedAt"`
	CanRestart     bool   `json:"canRestart"`
}

func parseSemver(v string) (int, int, int) {
	v = strings.TrimPrefix(strings.TrimSpace(v), "v")
	if i := strings.IndexAny(v, "-+"); i >= 0 {
		v = v[:i]
	}
	parts := strings.Split(v, ".")
	n := func(i int) int {
		if i < len(parts) {
			x, _ := strconv.Atoi(parts[i])
			return x
		}
		return 0
	}
	return n(0), n(1), n(2)
}

func versionNewer(latest, current string) bool {
	lm, ln, lp := parseSemver(latest)
	cm, cn, cp := parseSemver(current)
	if lm != cm {
		return lm > cm
	}
	if ln != cn {
		return ln > cn
	}
	return lp > cp
}

func (a *App) updateHTTPClient(timeout time.Duration) *http.Client {
	tr := &http.Transport{
		Proxy:                 http.ProxyFromEnvironment,
		ForceAttemptHTTP2:     true,
		TLSHandshakeTimeout:   12 * time.Second,
		ResponseHeaderTimeout: 25 * time.Second,
		IdleConnTimeout:       30 * time.Second,
	}
	if a.proxy != nil && a.proxy.Running() {
		if u, err := url.Parse("http://" + a.proxy.State().Addr); err == nil {
			tr.Proxy = http.ProxyURL(u)
		}
	}
	return &http.Client{Timeout: timeout, Transport: tr}
}

func (a *App) updateSet(fn func(*UpdateState)) {
	a.mu.Lock()
	fn(&a.update)
	a.mu.Unlock()
}

// CheckUpdate reads the latest GitHub Release and picks the asset for this OS.
func (a *App) CheckUpdate() error {
	a.mu.RLock()
	cur := a.update.CurrentVersion
	a.mu.RUnlock()
	a.updateSet(func(u *UpdateState) { u.CurrentVersion = cur; u.State = "checking"; u.Error = ""; u.Detail = "" })
	client := a.updateHTTPClient(20 * time.Second)
	req, _ := http.NewRequest(http.MethodGet, fmt.Sprintf("https://api.github.com/repos/%s/releases/latest", githubRepo), nil)
	req.Header.Set("Accept", "application/vnd.github+json")
	req.Header.Set("User-Agent", "GitHubGreen/"+cur)
	resp, err := client.Do(req)
	if err != nil {
		err = fmt.Errorf("检查更新失败: %s", shortError(err))
		a.updateSet(func(u *UpdateState) { u.State = "error"; u.Error = err.Error(); u.CheckedAt = time.Now().UnixMilli() })
		return err
	}
	defer resp.Body.Close()
	if resp.StatusCode != http.StatusOK {
		err = fmt.Errorf("检查更新失败: GitHub API HTTP %d", resp.StatusCode)
		a.updateSet(func(u *UpdateState) { u.State = "error"; u.Error = err.Error(); u.CheckedAt = time.Now().UnixMilli() })
		return err
	}
	var rel struct {
		TagName    string `json:"tag_name"`
		HTMLURL    string `json:"html_url"`
		Body       string `json:"body"`
		Prerelease bool   `json:"prerelease"`
		Draft      bool   `json:"draft"`
		Assets     []struct {
			Name               string `json:"name"`
			BrowserDownloadURL string `json:"browser_download_url"`
		} `json:"assets"`
	}
	if err := json.NewDecoder(io.LimitReader(resp.Body, 2<<20)).Decode(&rel); err != nil {
		err = errors.New("检查更新失败: 解析 Release 信息失败")
		a.updateSet(func(u *UpdateState) { u.State = "error"; u.Error = err.Error() })
		return err
	}
	latest := strings.TrimPrefix(strings.TrimSpace(rel.TagName), "v")
	suffix := "-" + runtime.GOOS + "-" + runtime.GOARCH
	var assetName, assetURL, sumsURL string
	for _, as := range rel.Assets {
		switch {
		case as.Name == "SHA256SUMS.txt":
			sumsURL = as.BrowserDownloadURL
		case strings.HasPrefix(as.Name, "GitHubGreen-") && strings.HasSuffix(as.Name, suffix+".tar.gz") && runtime.GOOS == "linux":
			assetName, assetURL = as.Name, as.BrowserDownloadURL
		case strings.HasPrefix(as.Name, "GitHubGreen-") && strings.HasSuffix(as.Name, suffix+".zip") && runtime.GOOS == "windows":
			assetName, assetURL = as.Name, as.BrowserDownloadURL
		}
	}
	has := latest != "" && !rel.Prerelease && !rel.Draft && assetURL != "" && versionNewer(latest, cur)
	state := "upToDate"
	if has {
		state = "available"
	} else if versionNewer(latest, cur) && assetURL == "" {
		state = "error"
	}
	var checkErr error
	if state == "error" {
		checkErr = fmt.Errorf("最新版本 v%s 没有适用于 %s/%s 的安装包", latest, runtime.GOOS, runtime.GOARCH)
	}
	a.updateSet(func(u *UpdateState) {
		u.CurrentVersion, u.LatestVersion, u.HasUpdate = cur, latest, has
		u.ReleaseURL, u.Notes, u.AssetName, u.AssetURL, u.ChecksumsURL = rel.HTMLURL, rel.Body, assetName, assetURL, sumsURL
		u.State, u.CheckedAt, u.CanRestart = state, time.Now().UnixMilli(), false
		u.Error = ""
		if checkErr != nil {
			u.Error = checkErr.Error()
		}
	})
	return checkErr
}

// ApplyUpdate downloads the matching release asset, verifies SHA256SUMS.txt and
// replaces the running executable in place.
func (a *App) ApplyUpdate() error {
	a.mu.RLock()
	st := a.update
	exe := a.paths.Executable
	dataDir := a.paths.DataDir
	a.mu.RUnlock()
	fail := func(err error) error {
		a.updateSet(func(u *UpdateState) { u.State = "error"; u.Error = err.Error(); u.CanRestart = false })
		return err
	}
	if !st.HasUpdate || st.AssetURL == "" {
		return fail(errors.New("当前没有可安装的更新，请先检查更新"))
	}
	a.updateSet(func(u *UpdateState) { u.State = "downloading"; u.Error = ""; u.Detail = "正在下载 " + u.AssetName })
	client := a.updateHTTPClient(0)
	tmpDir := filepath.Join(dataDir, "updates")
	if err := os.MkdirAll(tmpDir, 0o755); err != nil {
		return fail(err)
	}
	archivePath := filepath.Join(tmpDir, st.AssetName)
	if err := downloadToFile(client, st.AssetURL, archivePath, 200<<20); err != nil {
		return fail(fmt.Errorf("下载更新失败: %s", shortError(err)))
	}
	defer os.Remove(archivePath)
	// Verify checksum from the release's SHA256SUMS.txt.
	sums, err := fetchText(client, st.ChecksumsURL, 1<<20)
	if err != nil {
		return fail(fmt.Errorf("获取校验文件失败: %s", shortError(err)))
	}
	want := ""
	for _, line := range strings.Split(sums, "\n") {
		f := strings.Fields(line)
		if len(f) == 2 && strings.TrimPrefix(f[1], "*") == st.AssetName {
			want = strings.ToLower(f[0])
			break
		}
	}
	if want == "" {
		return fail(errors.New("SHA256SUMS.txt 中没有当前安装包的校验值，已中止更新"))
	}
	got, err := sha256File(archivePath)
	if err != nil {
		return fail(err)
	}
	if got != want {
		return fail(fmt.Errorf("更新包 SHA-256 校验失败（期望 %s…，实际 %s…）", want[:12], got[:12]))
	}
	a.updateSet(func(u *UpdateState) { u.State = "installing"; u.Detail = "校验通过，正在替换程序" })
	staged, err := extractExecutable(archivePath, tmpDir, filepath.Base(exe))
	if err != nil {
		return fail(fmt.Errorf("解压更新包失败: %w", err))
	}
	if err := replaceRunningExecutable(exe, staged); err != nil {
		return fail(fmt.Errorf("替换程序失败: %w", err))
	}
	a.updateSet(func(u *UpdateState) {
		u.State = "installed"
		u.CurrentVersion = "" // updated by restart; keep old display via LatestVersion
		u.Detail = "已安装 v" + u.LatestVersion + "，重启后生效"
		u.CanRestart = true
		u.Error = ""
	})
	return nil
}

// ScheduleRestart launches a detached helper that starts the new executable
// shortly after this process exits.
func (a *App) ScheduleRestart() error {
	exe := a.paths.Executable
	if err := relaunchAfterDelay(exe, 2*time.Second); err != nil {
		return fmt.Errorf("无法安排重启: %w", err)
	}
	go func() { time.Sleep(250 * time.Millisecond); a.RequestQuit() }()
	return nil
}

func downloadToFile(client *http.Client, rawURL, path string, limit int64) error {
	req, err := http.NewRequest(http.MethodGet, rawURL, nil)
	if err != nil {
		return err
	}
	req.Header.Set("User-Agent", "GitHubGreen/"+version)
	resp, err := client.Do(req)
	if err != nil {
		return err
	}
	defer resp.Body.Close()
	if resp.StatusCode != http.StatusOK {
		return fmt.Errorf("HTTP %d", resp.StatusCode)
	}
	f, err := os.OpenFile(path, os.O_CREATE|os.O_WRONLY|os.O_TRUNC, 0o600)
	if err != nil {
		return err
	}
	defer f.Close()
	n, err := io.Copy(f, io.LimitReader(resp.Body, limit+1))
	if err != nil {
		return err
	}
	if n > limit {
		return errors.New("更新包过大")
	}
	return f.Sync()
}

func fetchText(client *http.Client, rawURL string, limit int64) (string, error) {
	resp, err := client.Get(rawURL)
	if err != nil {
		return "", err
	}
	defer resp.Body.Close()
	if resp.StatusCode != http.StatusOK {
		return "", fmt.Errorf("HTTP %d", resp.StatusCode)
	}
	data, err := io.ReadAll(io.LimitReader(resp.Body, limit))
	return string(data), err
}

func sha256File(path string) (string, error) {
	f, err := os.Open(path)
	if err != nil {
		return "", err
	}
	defer f.Close()
	h := sha256.New()
	if _, err := io.Copy(h, f); err != nil {
		return "", err
	}
	return hex.EncodeToString(h.Sum(nil)), nil
}

func extractExecutable(archivePath, destDir, targetBase string) (string, error) {
	out := filepath.Join(destDir, ".GitHubGreen.update-"+strconv.FormatInt(time.Now().UnixNano(), 36))
	if runtime.GOOS == "windows" {
		zr, err := zip.OpenReader(archivePath)
		if err != nil {
			return "", err
		}
		defer zr.Close()
		var chosen *zip.File
		for _, f := range zr.File {
			base := filepath.Base(f.Name)
			if strings.EqualFold(base, targetBase) {
				chosen = f
				break
			}
			if chosen == nil && (strings.EqualFold(base, "GitHubGreen.exe") || strings.EqualFold(base, "GitHubGreen-Desktop.exe")) {
				chosen = f
			}
		}
		if chosen == nil {
			return "", errors.New("更新包中未找到可执行文件")
		}
		rc, err := chosen.Open()
		if err != nil {
			return "", err
		}
		defer rc.Close()
		w, err := os.OpenFile(out, os.O_CREATE|os.O_WRONLY|os.O_TRUNC, 0o755)
		if err != nil {
			return "", err
		}
		if _, err := io.Copy(w, io.LimitReader(rc, 200<<20)); err != nil {
			w.Close()
			return "", err
		}
		return out, w.Close()
	}
	f, err := os.Open(archivePath)
	if err != nil {
		return "", err
	}
	defer f.Close()
	gz, err := gzip.NewReader(f)
	if err != nil {
		return "", err
	}
	defer gz.Close()
	tr := tar.NewReader(gz)
	for {
		h, err := tr.Next()
		if err == io.EOF {
			break
		}
		if err != nil {
			return "", err
		}
		if h.Typeflag != tar.TypeReg {
			continue
		}
		if filepath.Base(h.Name) != targetBase && filepath.Base(h.Name) != "github-green" {
			continue
		}
		w, err := os.OpenFile(out, os.O_CREATE|os.O_WRONLY|os.O_TRUNC, 0o755)
		if err != nil {
			return "", err
		}
		if _, err := io.Copy(w, io.LimitReader(tr, 200<<20)); err != nil {
			w.Close()
			return "", err
		}
		return out, w.Close()
	}
	return "", errors.New("更新包中未找到可执行文件")
}

func relaunchAfterDelay(exe string, delay time.Duration) error {
	secs := int(delay.Seconds())
	if runtime.GOOS == "windows" {
		script := fmt.Sprintf(`timeout /t %d /nobreak >NUL & start "" "%s"`, secs, strings.ReplaceAll(exe, `"`, `""`))
		cmd := exec.Command("cmd", "/C", script)
		configureCmd(cmd)
		return cmd.Start()
	}
	script := fmt.Sprintf(`sleep %d; exec "$1"`, secs)
	cmd := exec.Command("sh", "-c", script, "sh", exe)
	return cmd.Start()
}

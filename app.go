package main

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"log"
	"os"
	"path/filepath"
	"runtime"
	"sort"
	"strings"
	"sync"
	"time"
)

const (
	defaultProxyPort = 17890
	defaultWebPort   = 17891
)

// App holds the shared state of the desktop console, local proxy, download
// manager and hosts/Git integrations.
type App struct {
	version string
	paths   appPaths

	mu             sync.RWMutex
	settings       Settings
	scan           *ScanResult
	mirrors        []Mirror
	hostsAppliedAt int64
	git            GitState
	scanning       bool
	accelerating   bool
	startedAt      int64

	proxy     *ProxyManager
	downloads *DownloadManager
	persistMu sync.Mutex

	quitCh   chan struct{}
	quitOnce sync.Once
	update   UpdateState
}

func defaultSettings() Settings {
	return Settings{
		ProxyPort:      defaultProxyPort,
		AutoAccelerate: false,
		CustomMirrors:  []string{},
	}
}

func normalizeSettings(in Settings) (Settings, error) {
	out := in
	if out.ProxyPort == 0 {
		out.ProxyPort = defaultProxyPort
	}
	if out.ProxyPort < 1024 || out.ProxyPort > 65535 {
		return Settings{}, fmt.Errorf("代理端口必须在 1024–65535 之间")
	}
	out.CustomMirrors = []string{}
	seen := make(map[string]bool)
	for _, raw := range in.CustomMirrors {
		line := strings.TrimSpace(raw)
		if line == "" || strings.HasPrefix(line, "#") {
			continue
		}
		tpl, err := normalizeMirrorTemplate(line)
		if err != nil {
			return Settings{}, err
		}
		if seen[tpl] {
			continue
		}
		seen[tpl] = true
		out.CustomMirrors = append(out.CustomMirrors, tpl)
		if len(out.CustomMirrors) > maxCustomMirrors {
			return Settings{}, fmt.Errorf("自定义镜像最多 %d 个", maxCustomMirrors)
		}
	}
	return out, nil
}

func proxyURLForPort(port int) string {
	return fmt.Sprintf("http://127.0.0.1:%d", port)
}

func NewApp(ver string, paths appPaths) (*App, error) {
	a := &App{
		version:   ver,
		paths:     paths,
		settings:  defaultSettings(),
		mirrors:   buildMirrors(defaultSettings(), nil),
		startedAt: time.Now().UnixMilli(),
		quitCh:    make(chan struct{}),
		update:    UpdateState{CurrentVersion: ver, State: "idle"},
	}

	var ps persistedState
	statePath := filepath.Join(paths.DataDir, "state.json")
	if data, err := os.ReadFile(statePath); err == nil {
		if err := json.Unmarshal(data, &ps); err != nil {
			corrupt := statePath + ".corrupt-" + time.Now().Format("20060102-150405")
			_ = os.Rename(statePath, corrupt)
			log.Printf("state.json 无法解析，已另存为 %s: %v", corrupt, err)
			ps = persistedState{}
		}
	} else if !os.IsNotExist(err) {
		log.Printf("读取 state.json 失败: %v", err)
	}

	if settings, err := normalizeSettings(ps.Settings); err == nil {
		a.settings = settings
	} else {
		log.Printf("保存的设置无效，使用默认设置: %v", err)
		a.settings = defaultSettings()
	}
	a.scan = ps.Scan
	a.hostsAppliedAt = ps.HostsAppliedAt
	a.mirrors = buildMirrors(a.settings, ps.Mirrors)

	a.proxy = NewProxyManager()
	a.proxy.UpdateIPs(buildIPMap(a.scan))

	a.downloads = NewDownloadManager(paths.DownloadsDir, a.mirrorsSnapshot, a.persist)
	a.downloads.Load(ps.Downloads)

	a.git = DetectGitState(paths.DataDir, proxyURLForPort(a.settings.ProxyPort))
	a.persist()
	return a, nil
}

func (a *App) mirrorsSnapshot() []Mirror {
	a.mu.RLock()
	defer a.mu.RUnlock()
	out := make([]Mirror, len(a.mirrors))
	copy(out, a.mirrors)
	return out
}

func (a *App) persist() {
	a.persistMu.Lock()
	defer a.persistMu.Unlock()

	a.mu.RLock()
	ps := persistedState{
		Settings:       a.settings,
		Scan:           a.scan,
		Mirrors:        append([]Mirror(nil), a.mirrors...),
		HostsAppliedAt: a.hostsAppliedAt,
	}
	a.mu.RUnlock()
	if ps.Settings.CustomMirrors == nil {
		ps.Settings.CustomMirrors = []string{}
	}
	if a.downloads != nil {
		ps.Downloads = a.downloads.Snapshot()
	}
	data, err := json.MarshalIndent(ps, "", "  ")
	if err != nil {
		log.Printf("序列化状态失败: %v", err)
		return
	}
	if err := atomicWriteFile(filepath.Join(a.paths.DataDir, "state.json"), data, 0o600); err != nil {
		log.Printf("写入 state.json 失败: %v", err)
	}
}

// runScan collects fresh route data and mirror health. Only one scan runs at a
// time; a concurrent request receives a friendly error.
func (a *App) runScan() (*ScanResult, error) {
	a.mu.Lock()
	if a.scanning {
		a.mu.Unlock()
		return nil, errors.New("正在测速中，请稍候")
	}
	a.scanning = true
	mirrorsSnap := append([]Mirror(nil), a.mirrors...)
	a.mu.Unlock()
	defer func() {
		a.mu.Lock()
		a.scanning = false
		a.mu.Unlock()
	}()

	ctx, cancel := context.WithTimeout(context.Background(), 45*time.Second)
	defer cancel()
	var scan *ScanResult
	var checked []Mirror
	var wg sync.WaitGroup
	wg.Add(2)
	go func() {
		defer wg.Done()
		scan = RunScan(ctx)
	}()
	go func() {
		defer wg.Done()
		checked = CheckMirrors(ctx, mirrorsSnap)
	}()
	wg.Wait()

	a.mu.Lock()
	a.scan = scan
	current := buildMirrors(a.settings, a.mirrors)
	a.mirrors = applyMirrorResults(current, checked)
	a.mu.Unlock()

	a.proxy.UpdateIPs(buildIPMap(scan))
	a.persist()
	return scan, nil
}

func countUsableDomains(domains []DomainResult) int {
	n := 0
	for _, d := range domains {
		if d.OK && d.IP != "" {
			n++
		}
	}
	return n
}

// Accelerate is the one-click workflow: optimize routes, start the local
// proxy, then point Git at it (reversibly). Hosts requires admin rights and is
// intentionally kept as a separate, explicit action.
func (a *App) Accelerate() (*AccelerateResponse, error) {
	a.mu.Lock()
	if a.accelerating {
		a.mu.Unlock()
		return nil, errors.New("正在加速中，请稍候")
	}
	a.accelerating = true
	a.mu.Unlock()
	defer func() {
		a.mu.Lock()
		a.accelerating = false
		a.mu.Unlock()
	}()

	var steps []ActionStep
	finish := func(ok bool) (*AccelerateResponse, error) {
		a.persist()
		return &AccelerateResponse{OK: ok, Steps: steps, State: a.State()}, nil
	}

	scan, err := a.runScan()
	if err != nil {
		steps = append(steps, ActionStep{Key: "scan", Label: "线路优选", OK: false, Detail: err.Error()})
		return finish(false)
	}
	good := countUsableDomains(scan.Domains)
	scanStep := ActionStep{Key: "scan", Label: "线路优选", OK: good > 0}
	if good > 0 {
		scanStep.Detail = fmt.Sprintf("已优选 %d/%d 个域名，用时 %.1f 秒", good, len(scan.Domains), float64(scan.DurationMs)/1000)
	} else {
		scanStep.Detail = "未找到可用线路，代理将回退到系统 DNS"
	}
	steps = append(steps, scanStep)

	settings := a.SettingsSnapshot()
	if err := a.proxy.Start(settings.ProxyPort, buildIPMap(scan)); err != nil {
		steps = append(steps, ActionStep{Key: "proxy", Label: "本地智能代理", OK: false, Detail: err.Error()})
		return finish(false)
	}
	steps = append(steps, ActionStep{
		Key: "proxy", Label: "本地智能代理", OK: true,
		Detail: fmt.Sprintf("已监听 127.0.0.1:%d，HTTPS 端到端加密", settings.ProxyPort),
	})

	if !gitInstalled() {
		steps = append(steps, ActionStep{Key: "git", Label: "Git 自动加速", OK: true, Skipped: true, Detail: "未检测到 Git，已跳过"})
	} else {
		gs, gerr := ApplyGitProxy(a.paths.DataDir, proxyURLForPort(settings.ProxyPort))
		if gerr != nil {
			steps = append(steps, ActionStep{Key: "git", Label: "Git 自动加速", OK: false, Detail: "配置 Git 失败: " + gerr.Error()})
		} else {
			a.mu.Lock()
			a.git = gs
			a.mu.Unlock()
			steps = append(steps, ActionStep{Key: "git", Label: "Git 自动加速", OK: true, Detail: fmt.Sprintf("已为 %d 个 GitHub 域名配置代理，可随时还原", len(gitProxyDomains))})
		}
	}
	return finish(good > 0)
}

// StopAccelerate stops the local proxy and restores Git's previous config.
// Hosts entries are managed separately because they need administrator rights.
func (a *App) StopAccelerate() (*AccelerateResponse, error) {
	var steps []ActionStep
	a.proxy.Stop()
	steps = append(steps, ActionStep{Key: "proxy", Label: "本地智能代理", OK: true, Detail: "本地智能代理已停止"})

	a.mu.RLock()
	managed := a.git.Managed
	port := a.settings.ProxyPort
	a.mu.RUnlock()
	ok := true
	if managed {
		gs, err := RevertGitProxy(a.paths.DataDir, proxyURLForPort(port))
		if err != nil {
			ok = false
			steps = append(steps, ActionStep{Key: "git", Label: "Git 自动加速", OK: false, Detail: "还原 Git 配置失败: " + err.Error()})
		} else {
			a.mu.Lock()
			a.git = gs
			a.mu.Unlock()
			steps = append(steps, ActionStep{Key: "git", Label: "Git 自动加速", OK: true, Detail: "Git 代理配置已还原为之前的设置"})
		}
	}
	a.persist()
	return &AccelerateResponse{OK: ok, Steps: steps, State: a.State()}, nil
}

func (a *App) SettingsSnapshot() Settings {
	a.mu.RLock()
	defer a.mu.RUnlock()
	s := a.settings
	s.CustomMirrors = append([]string(nil), a.settings.CustomMirrors...)
	if s.CustomMirrors == nil {
		s.CustomMirrors = []string{}
	}
	return s
}

func (a *App) ProxyStart() error {
	s := a.SettingsSnapshot()
	a.mu.RLock()
	scan := a.scan
	a.mu.RUnlock()
	return a.proxy.Start(s.ProxyPort, buildIPMap(scan))
}

func (a *App) ProxyStop() {
	a.proxy.Stop()
}

func (a *App) GitApply() error {
	s := a.SettingsSnapshot()
	a.mu.RLock()
	scan := a.scan
	a.mu.RUnlock()
	if !a.proxy.Running() {
		if err := a.proxy.Start(s.ProxyPort, buildIPMap(scan)); err != nil {
			return err
		}
	}
	gs, err := ApplyGitProxy(a.paths.DataDir, proxyURLForPort(s.ProxyPort))
	if err != nil {
		return err
	}
	a.mu.Lock()
	a.git = gs
	a.mu.Unlock()
	a.persist()
	return nil
}

func (a *App) GitRevert() error {
	s := a.SettingsSnapshot()
	gs, err := RevertGitProxy(a.paths.DataDir, proxyURLForPort(s.ProxyPort))
	if err != nil {
		return err
	}
	a.mu.Lock()
	a.git = gs
	a.mu.Unlock()
	a.persist()
	return nil
}

// UpdateSettings validates and applies new settings. If the proxy is running
// and the port changed, the listener is moved immediately. The returned
// warning is non-empty when settings were saved but a secondary sync failed.
func (a *App) UpdateSettings(in Settings) (Settings, string, error) {
	a.mu.RLock()
	old := a.settings
	scan := a.scan
	a.mu.RUnlock()

	if in.ProxyPort == 0 {
		in.ProxyPort = old.ProxyPort
	}
	newSettings, err := normalizeSettings(in)
	if err != nil {
		return old, "", err
	}
	portChanged := newSettings.ProxyPort != old.ProxyPort
	wasRunning := a.proxy.Running()
	wasManaged := a.git.Managed

	if portChanged && wasRunning {
		if err := a.proxy.Start(newSettings.ProxyPort, buildIPMap(scan)); err != nil {
			// Start stops the previous listener before binding the new port, so
			// restore the original listener if the new port is unavailable.
			_ = a.proxy.Start(old.ProxyPort, buildIPMap(scan))
			return old, "", err
		}
	}

	a.mu.Lock()
	a.settings = newSettings
	a.mirrors = buildMirrors(newSettings, a.mirrors)
	a.mu.Unlock()

	warning := ""
	if portChanged && wasManaged {
		if _, err := ApplyGitProxy(a.paths.DataDir, proxyURLForPort(newSettings.ProxyPort)); err != nil {
			warning = "设置已保存，但同步 Git 代理配置失败: " + err.Error()
		}
	}
	a.mu.Lock()
	a.git = DetectGitState(a.paths.DataDir, proxyURLForPort(newSettings.ProxyPort))
	a.mu.Unlock()
	a.persist()
	return newSettings, warning, nil
}

func (a *App) ScanNow() (*StateResponse, error) {
	if _, err := a.runScan(); err != nil {
		return nil, err
	}
	return a.State(), nil
}

func (a *App) Convert(raw string) (ConvertResponse, error) {
	return convertURL(raw, a.mirrorsSnapshot())
}

func (a *App) DownloadStart(rawURL, mirrorChoice string) (*DownloadTask, error) {
	return a.downloads.Start(rawURL, mirrorChoice)
}

func (a *App) OpenFolder(target string) error {
	switch target {
	case "data":
		return openFolderPath(a.paths.DataDir)
	case "downloads":
		return openFolderPath(a.paths.DownloadsDir)
	case "exec":
		return openFolderPath(a.paths.ExecDir)
	default:
		return errors.New("未知的目录")
	}
}

func (a *App) AutoStart() {
	if !a.SettingsSnapshot().AutoAccelerate {
		return
	}
	go func() {
		time.Sleep(500 * time.Millisecond)
		if _, err := a.Accelerate(); err != nil {
			log.Printf("自动加速失败: %v", err)
		}
	}()
}

// Quit returns a channel that is closed when the UI requests a clean exit.
func (a *App) Quit() <-chan struct{} {
	return a.quitCh
}

// RequestQuit asks the web server to shut down gracefully.
func (a *App) RequestQuit() {
	a.quitOnce.Do(func() { close(a.quitCh) })
}

// CleanupOnShutdown stops the proxy and restores Git's original configuration.
// Without restoring Git, a managed proxy URL would keep pointing at a stopped
// port after the program exits, breaking the user's git commands.
func (a *App) CleanupOnShutdown() {
	a.proxy.Stop()
	a.mu.RLock()
	managed := a.git.Managed
	port := a.settings.ProxyPort
	a.mu.RUnlock()
	if managed {
		if gs, err := RevertGitProxy(a.paths.DataDir, proxyURLForPort(port)); err != nil {
			log.Printf("退出时还原 Git 配置失败: %v", err)
		} else {
			a.mu.Lock()
			a.git = gs
			a.mu.Unlock()
		}
	}
	a.persist()
}

// State builds the JSON view consumed by the web console.
func (a *App) State() *StateResponse {
	a.mu.RLock()
	settings := a.settings
	settings.CustomMirrors = append([]string(nil), a.settings.CustomMirrors...)
	if settings.CustomMirrors == nil {
		settings.CustomMirrors = []string{}
	}
	scan := a.scan
	mirrors := append([]Mirror(nil), a.mirrors...)
	hostsAppliedAt := a.hostsAppliedAt
	gitState := a.git
	busy := BusyState{Scanning: a.scanning, Accelerating: a.accelerating}
	updateState := a.update
	updateState.CurrentVersion = a.version
	a.mu.RUnlock()
	if mirrors == nil {
		mirrors = []Mirror{}
	}

	hostsState := HostsState{
		Path:           a.paths.HostsPath,
		Writable:       hostsWritable(a.paths.HostsPath),
		Backups:        listBackups(a.paths.BackupsDir),
		NeedsElevation: !hostsWritable(a.paths.HostsPath),
	}
	if current, err := readHostsFile(a.paths.HostsPath); err == nil {
		if hasManagedBlock(current) {
			entries, updatedAt := managedBlockInfo(current)
			hostsState.Applied = true
			hostsState.Entries = entries
			if updatedAt == 0 {
				updatedAt = hostsAppliedAt
			}
			hostsState.AppliedAt = updatedAt
		}
	}

	downloads := a.downloads.Snapshot()
	if downloads == nil {
		downloads = []*DownloadTask{}
	}
	if len(gitState.Domains) == 0 {
		gitState.Domains = gitProxyDomains
	}

	sort.SliceStable(mirrors, func(i, j int) bool {
		if mirrors[i].OK != mirrors[j].OK {
			return mirrors[i].OK
		}
		if mirrors[i].OK && mirrors[i].LatencyMs != mirrors[j].LatencyMs {
			return mirrors[i].LatencyMs < mirrors[j].LatencyMs
		}
		return false
	})

	return &StateResponse{
		Version: a.version,
		Platform: PlatformInfo{
			OS:           runtime.GOOS,
			Arch:         runtime.GOARCH,
			DataDir:      a.paths.DataDir,
			DownloadsDir: a.paths.DownloadsDir,
			Executable:   a.paths.Executable,
			Portable:     a.paths.Portable,
		},
		Settings:  settings,
		Proxy:     a.proxy.State(),
		Hosts:     hostsState,
		Git:       gitState,
		Scan:      scan,
		Mirrors:   mirrors,
		Downloads: downloads,
		Busy:      busy,
		Update:    updateState,
	}
}

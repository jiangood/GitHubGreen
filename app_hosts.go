package main

import (
	"encoding/json"
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"time"
)

const maxHostsSize = 4 << 20

type elevateStatus struct {
	OK    bool   `json:"ok"`
	Error string `json:"error,omitempty"`
}

func hostsPendingPath(dataDir string) string {
	return filepath.Join(dataDir, "hosts-pending.txt")
}

func elevateStatusPath(dataDir string) string {
	return filepath.Join(dataDir, "hosts-elevate-status.json")
}

func validateHostsContent(content string) error {
	if len(content) > maxHostsSize {
		return errors.New("hosts 内容超过 4MB 限制")
	}
	if strings.IndexByte(content, 0) >= 0 {
		return errors.New("hosts 内容包含非法空字节")
	}
	if !hasManagedBlock(content) {
		return nil
	}
	lines := strings.Split(strings.ReplaceAll(content, "\r\n", "\n"), "\n")
	s, e := findManagedBlock(lines)
	if s < 0 || e >= len(lines) || strings.TrimSpace(lines[e]) != hostsEndMarker {
		return errors.New("hosts 中的 GitHubGreen 区块缺少结束标记")
	}
	block := strings.Join(lines[s:e+1], "\n")
	_, err := validateHostsBlock(block)
	return err
}

func writeElevateStatus(dataDir string, ok bool, msg string) {
	data, _ := json.Marshal(elevateStatus{OK: ok, Error: msg})
	_ = atomicWriteFile(elevateStatusPath(dataDir), data, 0o600)
}

// replaceHostsContent writes desired to the system hosts file, either directly
// when permitted or through an elevated helper process.
func (a *App) replaceHostsContent(desired string) error {
	if err := validateHostsContent(desired); err != nil {
		return err
	}
	path := a.paths.HostsPath
	if hostsWritable(path) {
		if _, err := writeHostsWithBackup(a.paths.BackupsDir, path, desired); err != nil {
			return err
		}
		check, err := readHostsFile(path)
		if err != nil {
			return fmt.Errorf("写入后无法读取 hosts: %w", err)
		}
		if check != desired {
			return errors.New("写入后校验失败，hosts 内容与预期不一致")
		}
		return nil
	}

	// Not writable: hand the already-computed content to an elevated helper.
	if err := atomicWriteFile(hostsPendingPath(a.paths.DataDir), []byte(desired), 0o600); err != nil {
		return fmt.Errorf("保存待写入 hosts 内容失败: %w", err)
	}
	_ = os.Remove(elevateStatusPath(a.paths.DataDir))
	code, output, err := runElevatedSelf(a.paths.Executable, a.paths.DataDir)
	if err != nil {
		return fmt.Errorf("无法启动管理员授权: %v", err)
	}
	var st elevateStatus
	if data, readErr := os.ReadFile(elevateStatusPath(a.paths.DataDir)); readErr == nil {
		_ = json.Unmarshal(data, &st)
	}
	if code == 0 && st.OK {
		return nil
	}
	if code == 1223 || code == 126 || code == 127 {
		return errors.New("管理员授权被取消或不可用，Hosts 未修改")
	}
	detail := st.Error
	if detail == "" {
		detail = output
	}
	if detail == "" {
		detail = fmt.Sprintf("授权程序退出码 %d", code)
	}
	manual := a.paths.Executable + " hosts apply"
	if !isWindows() {
		manual = "sudo " + manual
	}
	return fmt.Errorf("Hosts 写入失败（%s）。请在终端手动执行: %s", detail, manual)
}

// internalApplyHosts is the elevated helper entrypoint. It only ever writes
// the content prepared in hosts-pending.txt, and validates it first.
func internalApplyHosts(dataDir string) int {
	paths, err := resolvePaths(dataDir)
	if err != nil {
		return 1
	}
	writeStatus := func(ok bool, msg string) {
		writeElevateStatus(paths.DataDir, ok, msg)
	}
	data, err := os.ReadFile(hostsPendingPath(paths.DataDir))
	if err != nil {
		writeStatus(false, "读取待写入内容失败: "+err.Error())
		return 1
	}
	desired := string(data)
	if err := validateHostsContent(desired); err != nil {
		writeStatus(false, err.Error())
		return 1
	}
	if _, err := writeHostsWithBackup(paths.BackupsDir, paths.HostsPath, desired); err != nil {
		writeStatus(false, err.Error())
		return 1
	}
	writeStatus(true, "")
	_ = os.Remove(hostsPendingPath(paths.DataDir))
	return 0
}

func (a *App) ensureScanForHosts() (*ScanResult, error) {
	a.mu.RLock()
	scan := a.scan
	a.mu.RUnlock()
	if scan != nil && countUsableDomains(scan.Domains) > 0 {
		return scan, nil
	}
	scan, err := a.runScan()
	if err != nil {
		return nil, err
	}
	if countUsableDomains(scan.Domains) == 0 {
		return nil, errors.New("没有可用的优选 IP，未修改 Hosts；请检查网络后重新测速")
	}
	return scan, nil
}

// HostsApply writes the managed block built from the latest verified IPs.
func (a *App) HostsApply() error {
	scan, err := a.ensureScanForHosts()
	if err != nil {
		return err
	}
	now := time.Now().UnixMilli()
	block := buildHostsBlock(scan.Domains, now)
	entries, err := validateHostsBlock(block)
	if err != nil {
		return err
	}
	if entries == 0 {
		return errors.New("没有可写入的优选 IP")
	}
	current, err := readHostsFile(a.paths.HostsPath)
	if err != nil {
		return fmt.Errorf("读取 hosts 失败: %w", err)
	}
	desired := upsertManagedBlock(current, block)
	if err := a.replaceHostsContent(desired); err != nil {
		return err
	}
	a.mu.Lock()
	a.hostsAppliedAt = now
	a.mu.Unlock()
	a.persist()
	return nil
}

// HostsRemove deletes only the GitHubGreen block from hosts.
func (a *App) HostsRemove() error {
	current, err := readHostsFile(a.paths.HostsPath)
	if err != nil {
		return fmt.Errorf("读取 hosts 失败: %w", err)
	}
	if !hasManagedBlock(current) {
		a.mu.Lock()
		a.hostsAppliedAt = 0
		a.mu.Unlock()
		a.persist()
		return nil
	}
	desired := removeManagedBlock(current)
	if err := a.replaceHostsContent(desired); err != nil {
		return err
	}
	a.mu.Lock()
	a.hostsAppliedAt = 0
	a.mu.Unlock()
	a.persist()
	return nil
}

// HostsRestore replaces hosts with one of our automatic backups. A safety
// backup of the current file is created by writeHostsWithBackup first.
func (a *App) HostsRestore(name string) error {
	if !validBackupName(name) {
		return errors.New("备份文件名无效")
	}
	data, err := os.ReadFile(filepath.Join(a.paths.BackupsDir, name))
	if err != nil {
		if os.IsNotExist(err) {
			return errors.New("备份不存在")
		}
		return fmt.Errorf("读取备份失败: %w", err)
	}
	if err := a.replaceHostsContent(string(data)); err != nil {
		return err
	}
	appliedAt := int64(0)
	if current, err := readHostsFile(a.paths.HostsPath); err == nil {
		_, appliedAt = managedBlockInfo(current)
	}
	a.mu.Lock()
	a.hostsAppliedAt = appliedAt
	a.mu.Unlock()
	a.persist()
	return nil
}

// HostsDeleteBackup removes a single automatic backup file.
func (a *App) HostsDeleteBackup(name string) error {
	if !validBackupName(name) {
		return errors.New("备份文件名无效")
	}
	if err := os.Remove(filepath.Join(a.paths.BackupsDir, name)); err != nil {
		if os.IsNotExist(err) {
			return nil
		}
		return err
	}
	return nil
}

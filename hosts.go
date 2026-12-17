package main

import (
	"errors"
	"fmt"
	"net"
	"os"
	"path/filepath"
	"regexp"
	"sort"
	"strings"
	"time"
)

const (
	hostsStartMarker = "# GitHubGreen Start"
	hostsEndMarker   = "# GitHubGreen End"
	hostsUpdatedTag  = "# Updated:"
)

var hostnamePattern = regexp.MustCompile(`^[a-z0-9]([a-z0-9.-]*[a-z0-9])?$`)

func hasManagedBlock(content string) bool {
	s, _ := findManagedBlock(strings.Split(strings.ReplaceAll(content, "\r\n", "\n"), "\n"))
	return s >= 0
}

// findManagedBlock returns the inclusive line indexes of the managed block,
// or (-1, -1) when no start marker is present.
func findManagedBlock(lines []string) (int, int) {
	start := -1
	for i, line := range lines {
		if strings.TrimSpace(line) == hostsStartMarker {
			start = i
			break
		}
	}
	if start < 0 {
		return -1, -1
	}
	for i := start + 1; i < len(lines); i++ {
		if strings.TrimSpace(lines[i]) == hostsEndMarker {
			return start, i
		}
	}
	// Unterminated block: treat everything from the start marker onward as managed.
	return start, len(lines) - 1
}

func normalizeHostsText(s string) (body, eol string, bom bool) {
	if strings.HasPrefix(s, "\ufeff") {
		bom = true
		s = strings.TrimPrefix(s, "\ufeff")
	}
	eol = "\n"
	if strings.Contains(s, "\r\n") {
		eol = "\r\n"
	}
	if s == "" && isWindows() {
		eol = "\r\n"
	}
	body = strings.ReplaceAll(s, "\r\n", "\n")
	body = strings.ReplaceAll(body, "\r", "\n")
	return body, eol, bom
}

func stripManagedLines(lines []string) []string {
	for {
		s, e := findManagedBlock(lines)
		if s < 0 {
			break
		}
		lines = append(lines[:s], lines[e+1:]...)
	}
	for len(lines) > 0 && strings.TrimSpace(lines[len(lines)-1]) == "" {
		lines = lines[:len(lines)-1]
	}
	return lines
}

// removeManagedBlock removes only GitHubGreen's marked section and leaves all
// other hosts entries untouched.
func removeManagedBlock(original string) string {
	if !hasManagedBlock(original) {
		return original
	}
	body, eol, bom := normalizeHostsText(original)
	lines := stripManagedLines(strings.Split(body, "\n"))
	out := strings.Join(lines, eol)
	if out != "" {
		out += eol
	}
	if bom {
		out = "\ufeff" + out
	}
	return out
}

// upsertManagedBlock replaces an existing managed block, or appends a new one.
// Other hosts content is preserved and line endings are kept consistent.
func upsertManagedBlock(original, block string) string {
	body, eol, bom := normalizeHostsText(original)
	lines := stripManagedLines(strings.Split(body, "\n"))
	normalizedBlock := strings.TrimSpace(strings.ReplaceAll(strings.ReplaceAll(block, "\r\n", "\n"), "\r", "\n"))
	blockLines := strings.Split(normalizedBlock, "\n")

	rest := strings.Join(lines, eol)
	out := rest
	if rest != "" {
		out += eol + eol
	}
	out += strings.Join(blockLines, eol) + eol
	if bom {
		out = "\ufeff" + out
	}
	return out
}

// validateHostsBlock checks that block is strictly a managed block with valid
// IPv4-to-hostname entries, so pending files cannot inject arbitrary content.
func validateHostsBlock(block string) (int, error) {
	lines := strings.Split(strings.TrimSpace(strings.ReplaceAll(block, "\r\n", "\n")), "\n")
	if len(lines) < 3 {
		return 0, errors.New("hosts 区块内容不完整")
	}
	if strings.TrimSpace(lines[0]) != hostsStartMarker || strings.TrimSpace(lines[len(lines)-1]) != hostsEndMarker {
		return 0, errors.New("hosts 区块缺少起止标记")
	}
	entries := 0
	for _, line := range lines[1 : len(lines)-1] {
		t := strings.TrimSpace(line)
		if t == "" || strings.HasPrefix(t, "#") {
			continue
		}
		fields := strings.Fields(t)
		if len(fields) != 2 {
			return 0, fmt.Errorf("hosts 区块包含无效行: %q", t)
		}
		ip := net.ParseIP(fields[0])
		if ip == nil || ip.To4() == nil {
			return 0, fmt.Errorf("hosts 区块包含无效 IP: %q", fields[0])
		}
		host := strings.ToLower(fields[1])
		if !hostnamePattern.MatchString(host) {
			return 0, fmt.Errorf("hosts 区块包含无效域名: %q", fields[1])
		}
		entries++
	}
	if entries == 0 {
		return 0, errors.New("hosts 区块中没有可用条目")
	}
	return entries, nil
}

// buildHostsBlock renders the managed hosts section from scan results.
func buildHostsBlock(domains []DomainResult, now int64) string {
	seen := make(map[string]bool)
	var b strings.Builder
	b.WriteString(hostsStartMarker + "\n")
	b.WriteString(hostsUpdatedTag + " " + time.UnixMilli(now).Format(time.RFC3339) + "\n")
	b.WriteString("# Managed by GitHubGreen. Edits inside this block are overwritten.\n")
	for _, d := range domains {
		if !d.OK || d.IP == "" || seen[d.Domain] {
			continue
		}
		ip := net.ParseIP(d.IP)
		if ip == nil || ip.To4() == nil {
			continue
		}
		host := strings.ToLower(strings.TrimSpace(d.Domain))
		if !hostnamePattern.MatchString(host) {
			continue
		}
		seen[d.Domain] = true
		b.WriteString(fmt.Sprintf("%-15s %s\n", ip.To4().String(), host))
	}
	b.WriteString(hostsEndMarker + "\n")
	return b.String()
}

// managedBlockInfo reports how many entries the managed block has and when it
// says it was written.
func managedBlockInfo(content string) (entries int, updatedAt int64) {
	lines := strings.Split(strings.ReplaceAll(content, "\r\n", "\n"), "\n")
	s, e := findManagedBlock(lines)
	if s < 0 {
		return 0, 0
	}
	for _, line := range lines[s+1 : e] {
		t := strings.TrimSpace(line)
		if strings.HasPrefix(t, hostsUpdatedTag) {
			if ts, err := time.Parse(time.RFC3339, strings.TrimSpace(strings.TrimPrefix(t, hostsUpdatedTag))); err == nil {
				updatedAt = ts.UnixMilli()
			}
		}
		if t == "" || strings.HasPrefix(t, "#") {
			continue
		}
		if len(strings.Fields(t)) >= 2 {
			entries++
		}
	}
	return entries, updatedAt
}

func readHostsFile(path string) (string, error) {
	data, err := os.ReadFile(path)
	if err != nil {
		if os.IsNotExist(err) {
			return "", nil
		}
		return "", err
	}
	return string(data), nil
}

func hostsWritable(path string) bool {
	f, err := os.OpenFile(path, os.O_WRONLY|os.O_APPEND, 0)
	if err != nil {
		return false
	}
	_ = f.Close()
	return true
}

func makeHostsBackup(backupsDir, current string) (string, error) {
	if err := os.MkdirAll(backupsDir, 0o755); err != nil {
		return "", err
	}
	now := time.Now()
	base := "hosts-" + now.Format("20060102-150405.000") + ".bak"
	name := base
	for i := 1; i < 100; i++ {
		if _, err := os.Stat(filepath.Join(backupsDir, name)); os.IsNotExist(err) {
			break
		}
		name = fmt.Sprintf("hosts-%s-%d.bak", now.Format("20060102-150405.000"), i)
	}
	if err := os.WriteFile(filepath.Join(backupsDir, name), []byte(current), 0o600); err != nil {
		return "", err
	}
	return name, nil
}

// writeHostsWithBackup backs up the current hosts file, then overwrites it in
// place. Direct overwrite (instead of rename) is intentional: Docker bind
// mounts and Windows both dislike replacing the hosts file inode.
func writeHostsWithBackup(backupsDir, path, newContent string) (string, error) {
	current, err := readHostsFile(path)
	if err != nil {
		return "", fmt.Errorf("读取 hosts 失败: %w", err)
	}
	mode := os.FileMode(0o644)
	if info, statErr := os.Stat(path); statErr == nil {
		mode = info.Mode().Perm()
	}
	backupName, err := makeHostsBackup(backupsDir, current)
	if err != nil {
		return "", fmt.Errorf("备份 hosts 失败: %w", err)
	}
	if err := os.WriteFile(path, []byte(newContent), mode); err != nil {
		// Best effort rollback in case of a partial write.
		_ = os.WriteFile(path, []byte(current), mode)
		return backupName, fmt.Errorf("写入 hosts 失败: %w", err)
	}
	pruneBackups(backupsDir, 30)
	return backupName, nil
}

func listBackups(backupsDir string) []BackupInfo {
	entries, err := os.ReadDir(backupsDir)
	if err != nil {
		return []BackupInfo{}
	}
	out := make([]BackupInfo, 0, len(entries))
	for _, entry := range entries {
		if entry.IsDir() || !strings.HasSuffix(entry.Name(), ".bak") {
			continue
		}
		info, err := entry.Info()
		if err != nil {
			continue
		}
		out = append(out, BackupInfo{Name: entry.Name(), Size: info.Size(), ModTime: info.ModTime().UnixMilli()})
	}
	sort.Slice(out, func(i, j int) bool { return out[i].Name > out[j].Name })
	return out
}

func pruneBackups(backupsDir string, keep int) {
	backups := listBackups(backupsDir)
	for i := keep; i < len(backups); i++ {
		_ = os.Remove(filepath.Join(backupsDir, backups[i].Name))
	}
}

func validBackupName(name string) bool {
	return name != "" && filepath.Base(name) == name && strings.HasSuffix(name, ".bak") && !strings.ContainsAny(name, `/\`)
}

func isWindows() bool {
	return os.PathSeparator == '\\'
}

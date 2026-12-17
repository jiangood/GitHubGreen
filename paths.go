package main

import (
	"errors"
	"os"
	"os/exec"
	"path/filepath"
)

type appPaths struct {
	DataDir      string
	DownloadsDir string
	BackupsDir   string
	LogsDir      string
	HostsPath    string
	Executable   string
	ExecDir      string
	Portable     bool
}

func lookPath(name string) string {
	p, err := exec.LookPath(name)
	if err != nil {
		return ""
	}
	return p
}

func hostsPath() string {
	if p := os.Getenv("GITHUBGREEN_HOSTS_FILE"); p != "" {
		return p
	}
	return defaultHostsPath()
}

func executablePath() string {
	exe, err := os.Executable()
	if err != nil {
		return ""
	}
	if resolved, err := filepath.EvalSymlinks(exe); err == nil {
		exe = resolved
	}
	if abs, err := filepath.Abs(exe); err == nil {
		exe = abs
	}
	return exe
}

func dirWritable(dir string) bool {
	f, err := os.CreateTemp(dir, ".write-test-*")
	if err != nil {
		return false
	}
	name := f.Name()
	_ = f.Close()
	_ = os.Remove(name)
	return true
}

// resolvePaths decides where portable data lives. By default everything is
// stored in GitHubGreen-data next to the executable. If that directory is not
// writable (for example /usr/bin or a read-only USB stick), the per-user
// config directory is used instead.
func resolvePaths(flagValue string) (appPaths, error) {
	exe := executablePath()
	execDir := filepath.Dir(exe)

	var dataDir string
	portable := false
	if flagValue != "" {
		abs, err := filepath.Abs(flagValue)
		if err != nil {
			return appPaths{}, err
		}
		dataDir = abs
		if err := os.MkdirAll(dataDir, 0o755); err != nil {
			return appPaths{}, err
		}
		if !dirWritable(dataDir) {
			return appPaths{}, errors.New("指定的数据目录不可写: " + dataDir)
		}
	} else {
		candidate := filepath.Join(execDir, "GitHubGreen-data")
		if err := os.MkdirAll(candidate, 0o755); err == nil && dirWritable(candidate) {
			dataDir = candidate
			portable = true
		} else {
			base, err := os.UserConfigDir()
			if err != nil || base == "" {
				base = os.TempDir()
			}
			dataDir = filepath.Join(base, "GitHubGreen")
			if err := os.MkdirAll(dataDir, 0o755); err != nil {
				return appPaths{}, err
			}
			if !dirWritable(dataDir) {
				return appPaths{}, errors.New("数据目录不可写: " + dataDir)
			}
		}
	}

	p := appPaths{
		DataDir:      dataDir,
		DownloadsDir: filepath.Join(dataDir, "downloads"),
		BackupsDir:   filepath.Join(dataDir, "backups"),
		LogsDir:      filepath.Join(dataDir, "logs"),
		HostsPath:    hostsPath(),
		Executable:   exe,
		ExecDir:      execDir,
		Portable:     portable,
	}
	for _, dir := range []string{p.DataDir, p.DownloadsDir, p.BackupsDir, p.LogsDir} {
		if err := os.MkdirAll(dir, 0o755); err != nil {
			return appPaths{}, err
		}
	}
	return p, nil
}

//go:build windows

package main

import (
	"bytes"
	"errors"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"syscall"
)

func defaultHostsPath() string {
	root := os.Getenv("SystemRoot")
	if root == "" {
		root = `C:\Windows`
	}
	return filepath.Join(root, "System32", "drivers", "etc", "hosts")
}

func configureCmd(cmd *exec.Cmd) {
	cmd.SysProcAttr = &syscall.SysProcAttr{HideWindow: true}
}

func openBrowserURL(rawurl string) error {
	cmd := exec.Command("rundll32", "url.dll,FileProtocolHandler", rawurl)
	configureCmd(cmd)
	return cmd.Start()
}

func openFolderPath(path string) error {
	cmd := exec.Command("explorer", path)
	return cmd.Start()
}

// runElevatedSelf asks UAC to run the helper subcommand as administrator.
// PowerShell's Start-Process propagates the helper's exit code.
func runElevatedSelf(exe, dataDir string) (int, string, error) {
	if strings.Contains(dataDir, `"`) {
		return -1, "", errors.New("数据目录路径包含非法字符")
	}
	psExe := strings.ReplaceAll(exe, "'", "''")
	argLine := fmt.Sprintf(`internal-apply-hosts --data-dir "%s"`, dataDir)
	psArg := strings.ReplaceAll(argLine, "'", "''")
	script := fmt.Sprintf(
		`$ErrorActionPreference = 'Stop'; try { $p = Start-Process -FilePath '%s' -ArgumentList '%s' -Verb RunAs -Wait -PassThru -WindowStyle Hidden; if ($null -eq $p) { exit 1 }; exit $p.ExitCode } catch { exit 1223 }`,
		psExe, psArg,
	)
	cmd := exec.Command("powershell", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", script)
	configureCmd(cmd)
	var out bytes.Buffer
	cmd.Stdout = &out
	cmd.Stderr = &out
	err := cmd.Run()
	if err == nil {
		return 0, strings.TrimSpace(out.String()), nil
	}
	var exitErr *exec.ExitError
	if errors.As(err, &exitErr) {
		return exitErr.ExitCode(), strings.TrimSpace(out.String()), nil
	}
	return -1, strings.TrimSpace(out.String()), err
}

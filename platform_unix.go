//go:build !windows

package main

import (
	"bytes"
	"errors"
	"os/exec"
	"strings"
)

func defaultHostsPath() string {
	return "/etc/hosts"
}

func configureCmd(cmd *exec.Cmd) {}

func openBrowserURL(rawurl string) error {
	cmd := exec.Command("xdg-open", rawurl)
	return cmd.Start()
}

func openFolderPath(path string) error {
	cmd := exec.Command("xdg-open", path)
	return cmd.Start()
}

// runElevatedSelf launches the same executable with administrator privileges.
// It returns the helper's exit code and combined output. When no graphical
// elevation agent exists, pkexec or passwordless sudo is tried.
func runElevatedSelf(exe, dataDir string) (int, string, error) {
	args := []string{exe, "internal-apply-hosts", "--data-dir", dataDir}
	var cmd *exec.Cmd
	switch {
	case lookPath("pkexec") != "":
		cmd = exec.Command("pkexec", args...)
	case lookPath("sudo") != "":
		cmd = exec.Command("sudo", append([]string{"-n"}, args...)...)
	default:
		return -1, "", errors.New("未找到 pkexec 或 sudo")
	}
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

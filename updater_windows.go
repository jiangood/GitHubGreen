//go:build windows

package main

import (
	"fmt"
	"io"
	"os"
	"path/filepath"
	"strings"
	"time"
)

// Windows cannot overwrite a running executable, but it can rename it. The
// running image keeps working under the .old name; the next start removes it.
func replaceRunningExecutable(exe, staged string) error {
	in, err := os.Open(staged)
	if err != nil {
		return err
	}
	defer in.Close()
	tmp := filepath.Join(filepath.Dir(exe), fmt.Sprintf(".%s.new-%d", filepath.Base(exe), time.Now().UnixNano()))
	out, err := os.OpenFile(tmp, os.O_CREATE|os.O_WRONLY|os.O_TRUNC, 0o755)
	if err != nil {
		return err
	}
	if _, err := io.Copy(out, in); err != nil {
		out.Close()
		os.Remove(tmp)
		return err
	}
	if err := out.Close(); err != nil {
		os.Remove(tmp)
		return err
	}
	old := exe + ".old-" + fmt.Sprint(time.Now().UnixNano())
	if err := os.Rename(exe, old); err != nil {
		os.Remove(tmp)
		return err
	}
	if err := os.Rename(tmp, exe); err != nil {
		_ = os.Rename(old, exe)
		os.Remove(tmp)
		return err
	}
	_ = os.Remove(staged)
	return nil
}

func cleanupOldExecutables() {
	exe := executablePath()
	if exe == "" {
		return
	}
	dir := filepath.Dir(exe)
	base := filepath.Base(exe) + ".old-"
	entries, err := os.ReadDir(dir)
	if err != nil {
		return
	}
	for _, e := range entries {
		if !e.IsDir() && strings.HasPrefix(e.Name(), base) {
			_ = os.Remove(filepath.Join(dir, e.Name()))
		}
	}
}

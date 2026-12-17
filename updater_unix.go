//go:build !windows

package main

import (
	"fmt"
	"io"
	"os"
	"path/filepath"
	"time"
)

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
	_ = os.Chmod(tmp, 0o755)
	if err := os.Rename(tmp, exe); err != nil {
		os.Remove(tmp)
		return err
	}
	_ = os.Remove(staged)
	return nil
}

func cleanupOldExecutables() {}

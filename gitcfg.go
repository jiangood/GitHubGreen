package main

import (
	"encoding/json"
	"errors"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"reflect"
	"strings"
)

var gitProxyDomains = []string{
	"github.com",
	"api.github.com",
	"raw.githubusercontent.com",
	"gist.githubusercontent.com",
	"codeload.github.com",
	"objects.githubusercontent.com",
	"release-assets.githubusercontent.com",
	"github.githubassets.com",
}

func gitKeyForDomain(domain string) string {
	return "http.https://" + domain + ".proxy"
}

func gitBackupPath(dataDir string) string {
	return filepath.Join(dataDir, "git-proxy-backup.json")
}

func gitInstalled() bool {
	return lookPath("git") != ""
}

func runGit(args ...string) (string, int, error) {
	cmd := exec.Command("git", args...)
	configureCmd(cmd)
	out, err := cmd.CombinedOutput()
	text := strings.TrimSpace(string(out))
	if err == nil {
		return text, 0, nil
	}
	var ee *exec.ExitError
	if errors.As(err, &ee) {
		return text, ee.ExitCode(), nil
	}
	return text, -1, err
}

func gitConfigGetAll(key string) ([]string, error) {
	text, code, err := runGit("config", "--global", "--get-all", key)
	if err != nil {
		return nil, fmt.Errorf("执行 git 失败: %w", err)
	}
	if code == 1 {
		return nil, nil
	}
	if code != 0 {
		return nil, fmt.Errorf("读取 Git 配置失败: %s", text)
	}
	if text == "" {
		return []string{""}, nil
	}
	vals := strings.Split(text, "\n")
	for i := range vals {
		vals[i] = strings.TrimSuffix(vals[i], "\r")
	}
	return vals, nil
}

func gitConfigSet(key, value string) error {
	text, code, err := runGit("config", "--global", "--replace-all", key, value)
	if err != nil {
		return fmt.Errorf("执行 git 失败: %w", err)
	}
	if code != 0 {
		return fmt.Errorf("写入 Git 配置失败: %s", text)
	}
	return nil
}

func gitConfigUnsetAll(key string) error {
	text, code, err := runGit("config", "--global", "--unset-all", key)
	if err != nil {
		return fmt.Errorf("执行 git 失败: %w", err)
	}
	if code != 0 && code != 1 && code != 5 {
		return fmt.Errorf("清除 Git 配置失败: %s", text)
	}
	return nil
}

func gitConfigAdd(key, value string) error {
	text, code, err := runGit("config", "--global", "--add", key, value)
	if err != nil {
		return fmt.Errorf("执行 git 失败: %w", err)
	}
	if code != 0 {
		return fmt.Errorf("恢复 Git 配置失败: %s", text)
	}
	return nil
}

func loadGitBackup(dataDir string) (*gitBackup, error) {
	data, err := os.ReadFile(gitBackupPath(dataDir))
	if err != nil {
		if os.IsNotExist(err) {
			return nil, nil
		}
		return nil, err
	}
	var b gitBackup
	if err := json.Unmarshal(data, &b); err != nil {
		return nil, fmt.Errorf("解析 Git 配置备份失败: %w", err)
	}
	if b.Values == nil {
		b.Values = map[string][]string{}
	}
	return &b, nil
}

func saveGitBackup(dataDir string, b *gitBackup) error {
	data, err := json.MarshalIndent(b, "", "  ")
	if err != nil {
		return err
	}
	return atomicWriteFile(gitBackupPath(dataDir), data, 0o600)
}

func restoreGitBackup(b *gitBackup) error {
	for _, domain := range gitProxyDomains {
		key := gitKeyForDomain(domain)
		target := b.Values[key]
		if err := gitConfigUnsetAll(key); err != nil {
			return err
		}
		for _, v := range target {
			if err := gitConfigAdd(key, v); err != nil {
				return err
			}
		}
	}
	return nil
}

// ApplyGitProxy points git's global GitHub HTTP config at the local proxy. The
// previous values are backed up first and restored by RevertGitProxy.
func ApplyGitProxy(dataDir, proxyURL string) (GitState, error) {
	if !gitInstalled() {
		return GitState{}, errors.New("未检测到 Git，请先安装 Git 或直接使用代理地址")
	}
	backup, err := loadGitBackup(dataDir)
	if err != nil {
		return GitState{}, err
	}
	if backup == nil {
		backup = &gitBackup{ProxyURL: proxyURL, Values: map[string][]string{}}
		for _, domain := range gitProxyDomains {
			key := gitKeyForDomain(domain)
			vals, err := gitConfigGetAll(key)
			if err != nil {
				return GitState{}, err
			}
			backup.Values[key] = vals
		}
		if err := saveGitBackup(dataDir, backup); err != nil {
			return GitState{}, fmt.Errorf("保存 Git 配置备份失败: %w", err)
		}
	} else {
		backup.ProxyURL = proxyURL
		if err := saveGitBackup(dataDir, backup); err != nil {
			return GitState{}, fmt.Errorf("更新 Git 配置备份失败: %w", err)
		}
	}

	for _, domain := range gitProxyDomains {
		if err := gitConfigSet(gitKeyForDomain(domain), proxyURL); err != nil {
			_ = restoreGitBackup(backup)
			return GitState{}, err
		}
	}
	return DetectGitState(dataDir, proxyURL), nil
}

// RevertGitProxy restores the values captured before ApplyGitProxy. If no
// backup exists it only removes entries equal to the local proxy URL, leaving
// any unrelated user configuration untouched.
func RevertGitProxy(dataDir, proxyURL string) (GitState, error) {
	if !gitInstalled() {
		return GitState{}, errors.New("未检测到 Git")
	}
	backup, err := loadGitBackup(dataDir)
	if err != nil {
		return GitState{}, err
	}
	for _, domain := range gitProxyDomains {
		key := gitKeyForDomain(domain)
		current, err := gitConfigGetAll(key)
		if err != nil {
			return GitState{}, err
		}
		var target []string
		hasBackup := false
		if backup != nil {
			if vals, ok := backup.Values[key]; ok {
				target = vals
				hasBackup = true
			}
		}
		if !hasBackup {
			for _, v := range current {
				if v != proxyURL {
					target = append(target, v)
				}
			}
		}
		if reflect.DeepEqual(current, target) {
			continue
		}
		if err := gitConfigUnsetAll(key); err != nil {
			return GitState{}, err
		}
		for _, v := range target {
			if err := gitConfigAdd(key, v); err != nil {
				return GitState{}, err
			}
		}
	}
	_ = os.Remove(gitBackupPath(dataDir))
	return DetectGitState(dataDir, proxyURL), nil
}

// DetectGitState inspects the global git config without modifying it.
func DetectGitState(dataDir, proxyURL string) GitState {
	state := GitState{
		Installed: gitInstalled(),
		ProxyURL:  proxyURL,
		Domains:   append([]string(nil), gitProxyDomains...),
	}
	if _, err := os.Stat(gitBackupPath(dataDir)); err == nil {
		state.BackedUp = true
	}
	if !state.Installed {
		return state
	}
	vals, err := gitConfigGetAll(gitKeyForDomain("github.com"))
	if err != nil {
		return state
	}
	for _, v := range vals {
		if v == proxyURL {
			state.Managed = true
			break
		}
	}
	return state
}

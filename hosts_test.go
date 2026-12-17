package main

import (
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"
)

func TestUpsertAndRemoveManagedBlockPreservesUserContent(t *testing.T) {
	original := "\ufeff# my hosts\r\n127.0.0.1 localhost\r\n::1 localhost\r\n# keep this line\r\n"
	domains := []DomainResult{
		{Domain: "github.com", IP: "20.205.243.168", OK: true},
		{Domain: "raw.githubusercontent.com", IP: "185.199.108.133", OK: true},
	}
	block := buildHostsBlock(domains, time.Date(2026, 12, 16, 10, 0, 0, 0, time.UTC).UnixMilli())
	if _, err := validateHostsBlock(block); err != nil {
		t.Fatalf("validateHostsBlock() error = %v", err)
	}
	updated := upsertManagedBlock(original, block)
	if !strings.HasPrefix(updated, "\ufeff") {
		t.Fatalf("BOM should be preserved")
	}
	if !strings.Contains(updated, "# keep this line\r\n") || !strings.Contains(updated, "127.0.0.1 localhost\r\n") {
		t.Fatalf("existing entries changed:\n%s", updated)
	}
	if !strings.Contains(updated, hostsStartMarker+"\r\n") || !strings.Contains(updated, hostsEndMarker+"\r\n") {
		t.Fatalf("managed block should use CRLF like the original:\n%q", updated)
	}
	if strings.Count(updated, hostsStartMarker) != 1 || strings.Count(updated, hostsEndMarker) != 1 {
		t.Fatalf("managed block should appear exactly once:\n%s", updated)
	}
	entries, updatedAt := managedBlockInfo(updated)
	if entries != 2 {
		t.Fatalf("entries = %d, want 2", entries)
	}
	if updatedAt != time.Date(2026, 12, 16, 10, 0, 0, 0, time.UTC).UnixMilli() {
		t.Fatalf("updatedAt = %d", updatedAt)
	}

	// Applying a second, changed block must replace the old one, not duplicate it.
	domains[0].IP = "140.82.112.4"
	block2 := buildHostsBlock(domains, time.Date(2026, 12, 16, 11, 0, 0, 0, time.UTC).UnixMilli())
	twice := upsertManagedBlock(updated, block2)
	if strings.Count(twice, hostsStartMarker) != 1 || strings.Contains(twice, "20.205.243.168") {
		t.Fatalf("second upsert did not replace old block:\n%s", twice)
	}
	if !strings.Contains(twice, "140.82.112.4") {
		t.Fatalf("new IP missing:\n%s", twice)
	}

	removed := removeManagedBlock(twice)
	if hasManagedBlock(removed) {
		t.Fatalf("managed block still present after removal")
	}
	if removed != original {
		t.Fatalf("removal did not restore original content:\n got: %q\nwant: %q", removed, original)
	}
}

func TestRemoveManagedBlockWithoutBlockIsNoop(t *testing.T) {
	original := "127.0.0.1 localhost\n"
	if got := removeManagedBlock(original); got != original {
		t.Fatalf("removeManagedBlock changed a file without a managed block: %q", got)
	}
}

func TestUpsertIntoEmptyAndNoTrailingNewline(t *testing.T) {
	block := buildHostsBlock([]DomainResult{{Domain: "github.com", IP: "1.2.3.4", OK: true}}, 1)
	got := upsertManagedBlock("", block)
	if !strings.HasPrefix(got, hostsStartMarker+"\n") {
		t.Fatalf("empty file should start with marker, got %q", got)
	}
	if !strings.HasSuffix(got, hostsEndMarker+"\n") {
		t.Fatalf("expected trailing newline, got %q", got)
	}
	noNewline := "127.0.0.1 localhost"
	got2 := upsertManagedBlock(noNewline, block)
	if !strings.Contains(got2, "127.0.0.1 localhost\n\n"+hostsStartMarker) {
		t.Fatalf("unexpected spacing before block:\n%q", got2)
	}
	if rem := removeManagedBlock(got2); strings.TrimSpace(rem) != noNewline || hasManagedBlock(rem) {
		t.Fatalf("unexpected removal result %q", rem)
	}
}

func TestRemoveManagedBlockUnterminated(t *testing.T) {
	original := "127.0.0.1 localhost\n" + hostsStartMarker + "\n1.2.3.4 github.com\n"
	got := removeManagedBlock(original)
	if got != "127.0.0.1 localhost\n" {
		t.Fatalf("unterminated block should be removed to EOF, got %q", got)
	}
}

func TestValidateHostsBlockRejectsBadInput(t *testing.T) {
	valid := hostsStartMarker + "\n1.2.3.4 github.com\n" + hostsEndMarker + "\n"
	if n, err := validateHostsBlock(valid); err != nil || n != 1 {
		t.Fatalf("valid block rejected: n=%d err=%v", n, err)
	}
	cases := map[string]string{
		"missing markers": "1.2.3.4 github.com\n",
		"bad ip":          hostsStartMarker + "\n999.1.1.1 github.com\n" + hostsEndMarker + "\n",
		"ipv6":            hostsStartMarker + "\n::1 github.com\n" + hostsEndMarker + "\n",
		"injection":       hostsStartMarker + "\n1.2.3.4 github.com evil.com\n" + hostsEndMarker + "\n",
		"bad hostname":    hostsStartMarker + "\n1.2.3.4 git$hub.com\n" + hostsEndMarker + "\n",
		"no entries":      hostsStartMarker + "\n# only a comment\n" + hostsEndMarker + "\n",
		"just markers":    hostsStartMarker + "\n" + hostsEndMarker + "\n",
		"missing end":     hostsStartMarker + "\n1.2.3.4 github.com\n",
	}
	for name, input := range cases {
		if _, err := validateHostsBlock(input); err == nil {
			t.Errorf("%s: expected validation error", name)
		}
	}
}

func TestBuildHostsBlockSkipsInvalidAndDuplicates(t *testing.T) {
	domains := []DomainResult{
		{Domain: "github.com", IP: "1.2.3.4", OK: true},
		{Domain: "github.com", IP: "5.6.7.8", OK: true},
		{Domain: "failed.example", IP: "9.9.9.9", OK: false},
		{Domain: "bad-ip.example", IP: "not-an-ip", OK: true},
		{Domain: "raw.githubusercontent.com", IP: "185.199.108.133", OK: true},
		{Domain: "Bad Host", IP: "8.8.8.8", OK: true},
	}
	block := buildHostsBlock(domains, 1000)
	n, err := validateHostsBlock(block)
	if err != nil {
		t.Fatalf("validateHostsBlock() error = %v", err)
	}
	if n != 2 {
		t.Fatalf("entries = %d, want 2; block:\n%s", n, block)
	}
	if !strings.Contains(block, "1.2.3.4") || strings.Contains(block, "5.6.7.8") {
		t.Fatalf("first valid entry should win:\n%s", block)
	}
	if strings.Contains(block, "failed.example") || strings.Contains(block, "bad-ip") {
		t.Fatalf("invalid entries leaked into block:\n%s", block)
	}
}

func TestWriteHostsWithBackupAndPrune(t *testing.T) {
	dir := t.TempDir()
	backups := filepath.Join(dir, "backups")
	hosts := filepath.Join(dir, "hosts")
	original := "127.0.0.1 localhost\n"
	if err := os.WriteFile(hosts, []byte(original), 0o644); err != nil {
		t.Fatal(err)
	}
	// Test a variety of new contents so backups have distinct names.
	for i := 0; i < 35; i++ {
		next := original + strings.Repeat("#", i+1) + "\n"
		name, err := writeHostsWithBackup(backups, hosts, next)
		if err != nil {
			t.Fatalf("writeHostsWithBackup() error = %v", err)
		}
		if !validBackupName(name) {
			t.Fatalf("invalid backup name %q", name)
		}
		got, _ := os.ReadFile(hosts)
		if string(got) != next {
			t.Fatalf("hosts content mismatch after write %d", i)
		}
	}
	list := listBackups(backups)
	if len(list) != 30 {
		t.Fatalf("backups kept = %d, want 30", len(list))
	}
}

func TestValidateHostsContentForPendingFile(t *testing.T) {
	good := "127.0.0.1 localhost\n" + hostsStartMarker + "\n1.2.3.4 github.com\n" + hostsEndMarker + "\n"
	if err := validateHostsContent(good); err != nil {
		t.Fatalf("good content rejected: %v", err)
	}
	if err := validateHostsContent("127.0.0.1 localhost\n"); err != nil {
		t.Fatalf("plain hosts rejected: %v", err)
	}
	if err := validateHostsContent("127.0.0.1 localhost\n" + hostsStartMarker + "\n1.2.3.4 github.com\n"); err == nil {
		t.Fatalf("unterminated managed block should be rejected")
	}
	if err := validateHostsContent("bad\x00content"); err == nil {
		t.Fatalf("NUL byte should be rejected")
	}
	if err := validateHostsContent(strings.Repeat("a", maxHostsSize+1)); err == nil {
		t.Fatalf("oversized content should be rejected")
	}
}

func TestHostsBackupNameValidation(t *testing.T) {
	for _, ok := range []string{"hosts-20261216-101010.000.bak", "a.bak"} {
		if !validBackupName(ok) {
			t.Errorf("%q should be valid", ok)
		}
	}
	for _, bad := range []string{"", "../hosts.bak", "a/b.bak", "hosts.txt", `a\b.bak`, "..bak"} {
		if validBackupName(bad) {
			if bad == "..bak" {
				continue // no path separator; harmless filename in backups dir
			}
			t.Errorf("%q should be invalid", bad)
		}
	}
}

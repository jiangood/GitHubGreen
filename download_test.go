package main

import (
	"fmt"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"strings"
	"sync/atomic"
	"testing"
	"time"
)

func waitTask(t *testing.T, dm *DownloadManager, id string, timeout time.Duration, cond func(*DownloadTask) bool) *DownloadTask {
	t.Helper()
	deadline := time.Now().Add(timeout)
	var last *DownloadTask
	for time.Now().Before(deadline) {
		for _, task := range dm.Snapshot() {
			if task.ID == id {
				copyTask := *task
				last = &copyTask
				if cond(&copyTask) {
					return &copyTask
				}
			}
		}
		time.Sleep(20 * time.Millisecond)
	}
	t.Fatalf("timed out waiting for task %s; last=%+v", id, last)
	return nil
}

func TestSanitizeFilenameAndFilenameFromURL(t *testing.T) {
	cases := map[string]string{
		"app.zip":              "app.zip",
		"my file (1).tar.gz":   "my file (1).tar.gz",
		`bad<>:"/\|?*name.exe`: "bad_________name.exe",
		"  ..trimmed..  ":      "..trimmed",
		"../evil.sh":           ".._evil.sh",
		`..\..\evil.bat`:       ".._.._evil.bat",
		"CON.txt":              "_CON.txt",
		"nul":                  "_nul",
		"LPT1.log":             "_LPT1.log",
		"":                     "github-download",
		".":                    "github-download",
		"..":                   "github-download",
		"控制\x01字符.exe":         "控制_字符.exe",
	}
	for input, want := range cases {
		if got := sanitizeFilename(input); got != want {
			t.Errorf("sanitizeFilename(%q) = %q, want %q", input, got, want)
		}
	}
	long := strings.Repeat("a", 300) + ".zip"
	got := sanitizeFilename(long)
	if len(got) > 160 || !strings.HasSuffix(got, ".zip") {
		t.Errorf("long filename not truncated correctly: len=%d suffix=%q", len(got), got[len(got)-4:])
	}

	u, _ := normalizeUserURL("https://github.com/o/r/releases/download/v1.0/%E5%AE%89%E8%A3%85%E5%8C%85.exe?download=1")
	if got := filenameFromURL(u); got != "安装包.exe" {
		t.Errorf("filenameFromURL() = %q", got)
	}
	u2, _ := normalizeUserURL("https://github.com/o/r/")
	if got := filenameFromURL(u2); got != "github-download" {
		t.Errorf("trailing slash filenameFromURL() = %q", got)
	}
}

func newTestDownloadManager(t *testing.T, dir string, mirrorsFn func() []Mirror, onChange func()) *DownloadManager {
	t.Helper()
	dm := NewDownloadManager(dir, mirrorsFn, onChange)
	t.Cleanup(func() {
		for _, task := range dm.Snapshot() {
			if task.Status == "downloading" {
				_ = dm.Cancel(task.ID)
			}
		}
	})
	return dm
}

func TestDownloadManagerMirrorFallbackAndDedup(t *testing.T) {
	payload := []byte("hello green download")
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		switch {
		case strings.HasPrefix(r.URL.Path, "/bad/"):
			http.Error(w, "mirror exploded", http.StatusInternalServerError)
		case strings.HasPrefix(r.URL.Path, "/good/"):
			w.Header().Set("Content-Length", fmt.Sprintf("%d", len(payload)))
			_, _ = w.Write(payload)
		default:
			http.NotFound(w, r)
		}
	}))
	defer server.Close()

	mirrors := []Mirror{
		{ID: "bad", Name: "bad-mirror", Template: server.URL + "/bad/{url}", OK: true, LatencyMs: 10},
		{ID: "good", Name: "good-mirror", Template: server.URL + "/good/{url}", OK: true, LatencyMs: 20},
	}
	dir := filepath.Join(t.TempDir(), "downloads")
	if err := os.MkdirAll(dir, 0o755); err != nil {
		t.Fatal(err)
	}
	var changes atomic.Int64
	dm := newTestDownloadManager(t, dir, func() []Mirror { return mirrors }, func() { changes.Add(1) })

	url := "https://github.com/octocat/Hello-World/archive/refs/heads/master.zip"
	task, err := dm.Start(url, "auto")
	if err != nil {
		t.Fatalf("Start() error = %v", err)
	}
	done := waitTask(t, dm, task.ID, 5*time.Second, func(x *DownloadTask) bool { return x.Status != "downloading" })
	if done.Status != "done" {
		t.Fatalf("task failed: %+v", done)
	}
	if done.Source != "good-mirror" {
		t.Fatalf("fallback mirror = %q, want good-mirror", done.Source)
	}
	if done.Total != int64(len(payload)) || done.Done != done.Total || done.Speed != 0 {
		t.Fatalf("unexpected counters: %+v", done)
	}
	got, err := os.ReadFile(filepath.Join(dir, "master.zip"))
	if err != nil || string(got) != string(payload) {
		t.Fatalf("downloaded file wrong: %q err=%v", got, err)
	}
	if _, err := os.Stat(filepath.Join(dir, "master.zip.part")); !os.IsNotExist(err) {
		t.Fatalf("part file should be renamed away, stat err=%v", err)
	}
	if changes.Load() == 0 {
		t.Fatalf("onChange callback was not called")
	}

	// A second download with the same filename must not overwrite the first.
	task2, err := dm.Start(url, "good")
	if err != nil {
		t.Fatalf("second Start() error = %v", err)
	}
	done2 := waitTask(t, dm, task2.ID, 5*time.Second, func(x *DownloadTask) bool { return x.Status != "downloading" })
	if done2.Status != "done" || done2.Filename != "master (1).zip" {
		t.Fatalf("second download should be renamed, got %+v", done2)
	}
	if _, err := os.Stat(filepath.Join(dir, "master.zip")); err != nil {
		t.Fatalf("first file was overwritten or removed: %v", err)
	}

	// Removing a completed task keeps the downloaded file.
	if err := dm.Remove(done.ID); err != nil {
		t.Fatalf("Remove() error = %v", err)
	}
	if _, err := os.Stat(filepath.Join(dir, "master.zip")); err != nil {
		t.Fatalf("completed file should remain after removing the task: %v", err)
	}
}

func TestDownloadManagerCancelRemovesPartFile(t *testing.T) {
	chunk := []byte(strings.Repeat("x", 512))
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if !strings.HasPrefix(r.URL.Path, "/slow/") {
			http.NotFound(w, r)
			return
		}
		w.Header().Set("Content-Length", fmt.Sprintf("%d", 1<<20))
		w.WriteHeader(http.StatusOK)
		if f, ok := w.(http.Flusher); ok {
			f.Flush()
		}
		for i := 0; i < 100; i++ {
			select {
			case <-r.Context().Done():
				return
			default:
			}
			if _, err := w.Write(chunk); err != nil {
				return
			}
			if f, ok := w.(http.Flusher); ok {
				f.Flush()
			}
			time.Sleep(40 * time.Millisecond)
		}
	}))
	defer server.Close()

	mirrors := []Mirror{{ID: "slow", Name: "slow-mirror", Template: server.URL + "/slow/{url}", OK: true, LatencyMs: 1}}
	dir := filepath.Join(t.TempDir(), "downloads")
	_ = os.MkdirAll(dir, 0o755)
	dm := newTestDownloadManager(t, dir, func() []Mirror { return mirrors }, func() {})

	task, err := dm.Start("https://github.com/example/project/archive/refs/heads/main.zip", "slow")
	if err != nil {
		t.Fatalf("Start() error = %v", err)
	}
	waitTask(t, dm, task.ID, 4*time.Second, func(x *DownloadTask) bool { return x.Done > 0 })
	if err := dm.Cancel(task.ID); err != nil {
		t.Fatalf("Cancel() error = %v", err)
	}
	canceled := waitTask(t, dm, task.ID, 4*time.Second, func(x *DownloadTask) bool { return x.Status != "downloading" })
	if canceled.Status != "canceled" {
		t.Fatalf("status = %q, want canceled; task=%+v", canceled.Status, canceled)
	}
	if _, err := os.Stat(canceled.Path + ".part"); !os.IsNotExist(err) {
		t.Fatalf("part file should be removed after cancel, stat err=%v", err)
	}
	if _, err := os.Stat(canceled.Path); !os.IsNotExist(err) {
		t.Fatalf("final file should not exist after cancel, stat err=%v", err)
	}

	// Retry reuses the same task and succeeds once the server becomes healthy
	// is not simulated here; just verify validation of unknown tasks/mirrors.
	if _, err := dm.Start("https://github.com/a/b.zip", "does-not-exist"); err == nil {
		t.Fatalf("unknown mirror should be rejected")
	}
	if _, err := dm.Start("ftp://example.com/file.zip", "auto"); err == nil {
		t.Fatalf("non-http URL should be rejected")
	}
	if err := dm.Cancel("missing-id"); err == nil {
		t.Fatalf("cancel of unknown task should fail")
	}
}

func TestDownloadManagerLoadMarksInterruptedTasksFailed(t *testing.T) {
	dir := filepath.Join(t.TempDir(), "downloads")
	_ = os.MkdirAll(dir, 0o755)
	dm := newTestDownloadManager(t, dir, func() []Mirror { return nil }, func() {})
	dm.Load([]*DownloadTask{
		{ID: "a", Status: "downloading", Speed: 123, Path: filepath.Join(dir, "a.zip")},
		{ID: "b", Status: "done", Path: filepath.Join(dir, "b.zip")},
	})
	tasks := dm.Snapshot()
	if len(tasks) != 2 {
		t.Fatalf("len = %d", len(tasks))
	}
	if tasks[0].Status != "failed" || tasks[0].Speed != 0 || tasks[0].Error == "" {
		t.Fatalf("interrupted task not normalized: %+v", tasks[0])
	}
	if tasks[1].Status != "done" {
		t.Fatalf("done task should remain done: %+v", tasks[1])
	}
}

func TestDownloadManagerFailedTaskRecordsError(t *testing.T) {
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		http.Error(w, "nope", http.StatusForbidden)
	}))
	defer server.Close()
	mirrors := []Mirror{{ID: "forbidden", Name: "forbidden-mirror", Template: server.URL + "/{url}", OK: true, LatencyMs: 1}}
	dir := filepath.Join(t.TempDir(), "downloads")
	_ = os.MkdirAll(dir, 0o755)
	dm := newTestDownloadManager(t, dir, func() []Mirror { return mirrors }, func() {})
	// Use a non-GitHub URL so only the direct path is attempted; it will fail
	// immediately against an unroutable local port instead of touching the network.
	task, err := dm.Start("http://127.0.0.1:1/nope.zip", "auto")
	if err != nil {
		t.Fatalf("Start() error = %v", err)
	}
	failed := waitTask(t, dm, task.ID, 5*time.Second, func(x *DownloadTask) bool { return x.Status != "downloading" })
	if failed.Status != "failed" || failed.Error == "" {
		t.Fatalf("expected failed task with error, got %+v", failed)
	}
	if _, err := os.Stat(failed.Path + ".part"); !os.IsNotExist(err) {
		t.Fatalf("part file should be cleaned after failure")
	}
}

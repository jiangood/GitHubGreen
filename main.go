package main

import (
	"context"
	"encoding/json"
	"errors"
	"flag"
	"fmt"
	"io"
	"log"
	"net"
	"net/http"
	"os"
	"os/signal"
	"path/filepath"
	"runtime"
	"strings"
	"syscall"
	"time"
)

var version = "1.0.0"

const appName = "GitHubGreen"

func main() {
	args := os.Args[1:]
	if len(args) == 0 {
		os.Exit(cmdWeb(nil))
	}
	switch args[0] {
	case "web":
		os.Exit(cmdWeb(args[1:]))
	case "scan":
		os.Exit(cmdScan(args[1:]))
	case "hosts":
		os.Exit(cmdHosts(args[1:]))
	case "download":
		os.Exit(cmdDownload(args[1:]))
	case "internal-apply-hosts":
		fs := flag.NewFlagSet("internal-apply-hosts", flag.ContinueOnError)
		fs.SetOutput(io.Discard)
		dataDir := fs.String("data-dir", "", "")
		_ = fs.Parse(args[1:])
		os.Exit(internalApplyHosts(*dataDir))
	case "version", "--version", "-v":
		fmt.Printf("GitHubGreen %s\n", version)
	case "help", "--help", "-h":
		printUsage()
	default:
		if strings.HasPrefix(args[0], "-") {
			os.Exit(cmdWeb(args))
		}
		fmt.Fprintf(os.Stderr, "未知命令: %s\n\n", args[0])
		printUsage()
		os.Exit(2)
	}
}

func printUsage() {
	fmt.Printf(`GitHubGreen %s — 绿色便携的 GitHub 访问加速工具（Windows / Linux）

用法:
  github-green [web] [--no-open] [--no-tray] [--port 17891] [--data-dir DIR]
      启动本地控制台（默认命令），自动在浏览器打开界面并创建系统托盘图标。

  github-green scan [--json] [--data-dir DIR]
      在终端测速并输出各 GitHub 域名的优选 IP。

  github-green hosts <status|apply|remove|restore NAME|list> [--data-dir DIR]
      查看/写入/移除系统 Hosts 加速（写入与移除通常需要管理员权限）。

  github-green download [--mirror auto|direct|ID] [--out DIR] [--data-dir DIR] <url>
      使用内置下载器下载 GitHub 文件（自动选择最快可用镜像）。

  github-green version
      显示版本号。

说明:
  · 绿色版默认把配置、备份与下载保存在程序旁的 GitHubGreen-data 目录；
    若该目录不可写，则回退到当前用户的配置目录。
  · 控制台与本地代理只监听 127.0.0.1，不对外网开放。
`, version)
}

type teeWriter struct {
	file    io.Writer
	console io.Writer
}

func (t *teeWriter) Write(p []byte) (int, error) {
	if t.console != nil {
		_, _ = t.console.Write(p)
	}
	return t.file.Write(p)
}

func setupLogging(dataDir string) func() {
	logPath := filepath.Join(dataDir, "logs", "app.log")
	if info, err := os.Stat(logPath); err == nil && info.Size() > 2<<20 {
		_ = os.Rename(logPath, logPath+".1")
	}
	f, err := os.OpenFile(logPath, os.O_CREATE|os.O_WRONLY|os.O_APPEND, 0o644)
	if err != nil {
		return func() {}
	}
	log.SetOutput(&teeWriter{file: f, console: os.Stdout})
	log.SetFlags(log.LstdFlags)
	return func() { _ = f.Close() }
}

func fmtBytes(n int64) string {
	const unit = 1024
	if n < unit {
		return fmt.Sprintf("%d B", n)
	}
	div, exp := int64(unit), 0
	for v := n / unit; v >= unit; v /= unit {
		div *= unit
		exp++
	}
	return fmt.Sprintf("%.1f %ciB", float64(n)/float64(div), "KMGTPE"[exp])
}

func probeExistingApp(port int) bool {
	client := &http.Client{Timeout: 600 * time.Millisecond}
	resp, err := client.Get(fmt.Sprintf("http://127.0.0.1:%d/api/health", port))
	if err != nil {
		return false
	}
	defer resp.Body.Close()
	var payload struct {
		Name string `json:"name"`
	}
	if json.NewDecoder(io.LimitReader(resp.Body, 4096)).Decode(&payload) != nil {
		return false
	}
	return payload.Name == appName
}

func cmdWeb(args []string) int {
	fs := flag.NewFlagSet("web", flag.ContinueOnError)
	fs.SetOutput(os.Stderr)
	noOpen := fs.Bool("no-open", false, "不自动打开浏览器")
	noTray := fs.Bool("no-tray", false, "不创建系统托盘图标（无桌面环境 / 测试时使用）")
	port := fs.Int("port", defaultWebPort, "控制台起始端口（被占用时自动顺延）")
	dataDir := fs.String("data-dir", "", "数据目录（默认程序旁的 GitHubGreen-data）")
	if err := fs.Parse(args); err != nil {
		return 2
	}
	paths, err := resolvePaths(*dataDir)
	if err != nil {
		fmt.Fprintln(os.Stderr, "初始化数据目录失败:", err)
		return 1
	}
	closeLog := setupLogging(paths.DataDir)
	defer closeLog()

	app, err := NewApp(version, paths)
	if err != nil {
		fmt.Fprintln(os.Stderr, "初始化失败:", err)
		return 1
	}

	// Find a free port. If the requested port is already serving GitHubGreen,
	// just open the browser to that running instance.
	startPort := *port
	if startPort <= 0 {
		startPort = defaultWebPort
	}
	var ln net.Listener
	var actualPort int
	existing := false
	for p := startPort; p < startPort+20; p++ {
		l, err := net.Listen("tcp", fmt.Sprintf("127.0.0.1:%d", p))
		if err == nil {
			ln = l
			actualPort = p
			break
		}
		if p == startPort && probeExistingApp(p) {
			existing = true
			actualPort = p
			break
		}
	}
	if existing {
		url := fmt.Sprintf("http://127.0.0.1:%d", actualPort)
		fmt.Printf("GitHubGreen 已在运行: %s\n", url)
		if !*noOpen {
			_ = openBrowserURL(url)
		}
		return 0
	}
	if ln == nil {
		fmt.Fprintf(os.Stderr, "无法找到可用端口（%d–%d）\n", startPort, startPort+19)
		return 1
	}
	defer ln.Close()
	url := fmt.Sprintf("http://127.0.0.1:%d", actualPort)
	srv := &http.Server{
		Handler:           NewServer(app),
		ReadHeaderTimeout: 10 * time.Second,
		IdleTimeout:       120 * time.Second,
		MaxHeaderBytes:    1 << 20,
	}

	fmt.Printf("%s %s · 绿色便携 · %s/%s\n", appName, version, runtime.GOOS, runtime.GOARCH)
	fmt.Printf("控制台:   %s\n", url)
	fmt.Printf("数据目录: %s\n", paths.DataDir)
	fmt.Printf("下载目录: %s\n", paths.DownloadsDir)
	fmt.Println("按 Ctrl+C 退出")
	log.Printf("%s %s started, console=%s data=%s", appName, version, url, paths.DataDir)

	serveErr := make(chan error, 1)
	go func() {
		if err := srv.Serve(ln); err != nil && !errors.Is(err, http.ErrServerClosed) {
			serveErr <- err
		}
		close(serveErr)
	}()

	// Optional native system tray. Closing the browser tab never stops the
	// local service; the tray keeps it reachable and offers quick actions.
	var tray trayHandle
	if !*noTray {
		cb := trayCallbacks{
			onOpen: func() { _ = openBrowserURL(url) },
			onToggle: func() {
				if app.proxy.Running() {
					if _, err := app.StopAccelerate(); err != nil {
						log.Printf("托盘停止加速失败: %v", err)
					}
				} else {
					if _, err := app.Accelerate(); err != nil {
						log.Printf("托盘启动加速失败: %v", err)
					}
				}
			},
			onQuit:    func() { app.RequestQuit() },
			isRunning: func() bool { return app.proxy.Running() },
		}
		if h, err := startTray(cb); err != nil {
			log.Printf("系统托盘未启用: %v", err)
			if !*noOpen {
				fmt.Printf("系统托盘不可用（%v）；关闭浏览器后程序仍在后台运行，可在界面点击「退出程序」或按 Ctrl+C 结束。\n", err)
			}
		} else {
			tray = h
			fmt.Println("系统托盘: 已启用（打开控制台 / 启停加速 / 退出）")
			log.Printf("system tray started")
		}
	}

	cleanupOldExecutables()
	app.AutoStart()
	go func() { _ = app.CheckUpdate() }()
	if !*noOpen {
		go func() {
			time.Sleep(350 * time.Millisecond)
			_ = openBrowserURL(url)
		}()
	}

	sigCh := make(chan os.Signal, 2)
	signal.Notify(sigCh, os.Interrupt, syscall.SIGTERM)
	exitCode := 0
	select {
	case err := <-serveErr:
		if err != nil {
			fmt.Fprintln(os.Stderr, "服务异常退出:", err)
			exitCode = 1
		}
	case <-sigCh:
	case <-app.Quit():
	}
	if tray != nil {
		tray.Stop()
	}
	ctx, cancel := context.WithTimeout(context.Background(), 3*time.Second)
	defer cancel()
	_ = srv.Shutdown(ctx)
	app.CleanupOnShutdown()
	log.Printf("%s stopped", appName)
	return exitCode
}

func cmdScan(args []string) int {
	fs := flag.NewFlagSet("scan", flag.ContinueOnError)
	fs.SetOutput(os.Stderr)
	asJSON := fs.Bool("json", false, "以 JSON 输出结果")
	dataDir := fs.String("data-dir", "", "数据目录")
	if err := fs.Parse(args); err != nil {
		return 2
	}
	paths, err := resolvePaths(*dataDir)
	if err != nil {
		fmt.Fprintln(os.Stderr, "初始化数据目录失败:", err)
		return 1
	}
	closeLog := setupLogging(paths.DataDir)
	defer closeLog()
	app, err := NewApp(version, paths)
	if err != nil {
		fmt.Fprintln(os.Stderr, "初始化失败:", err)
		return 1
	}
	fmt.Fprintln(os.Stderr, "正在从 GitHub520 / DoH 收集候选 IP，并逐个进行 TLS 握手测速…")
	scan, err := app.runScan()
	if err != nil {
		fmt.Fprintln(os.Stderr, "测速失败:", err)
		return 1
	}
	if *asJSON {
		enc := json.NewEncoder(os.Stdout)
		enc.SetIndent("", "  ")
		enc.SetEscapeHTML(false)
		_ = enc.Encode(scan)
		if countUsableDomains(scan.Domains) == 0 {
			return 1
		}
		return 0
	}
	fmt.Printf("测速完成 · 用时 %.1f 秒 · 可用 %d/%d\n\n", float64(scan.DurationMs)/1000, countUsableDomains(scan.Domains), len(scan.Domains))
	fmt.Printf("%-38s %-16s %-10s %s\n", "域名", "优选 IP", "握手延迟", "来源")
	fmt.Println(strings.Repeat("-", 92))
	for _, d := range scan.Domains {
		if d.OK {
			fmt.Printf("%-38s %-16s %-10s %s\n", d.Domain, d.IP, fmt.Sprintf("%d ms", d.LatencyMs), d.Source)
		} else {
			fmt.Printf("%-38s %-16s %-10s %s\n", d.Domain, "-", "-", d.Error)
		}
	}
	fmt.Println("\n解析源:")
	for _, src := range scan.Sources {
		status := "OK"
		if !src.OK {
			status = "失败"
		}
		extra := ""
		if !src.OK && src.Error != "" {
			extra = " · " + src.Error
		}
		fmt.Printf("  - %-26s %-4s  %d 条  %d ms%s\n", src.Name, status, src.Count, src.LatencyMs, extra)
	}
	fmt.Println("\n镜像下载通道:")
	mirrors := app.mirrorsSnapshot()
	for _, m := range mirrors {
		if m.OK {
			fmt.Printf("  - %-18s 可用  %d ms\n", m.Name, m.LatencyMs)
		} else {
			errText := m.Error
			if errText == "" {
				errText = "未检测"
			}
			fmt.Printf("  - %-18s 不可用  %s\n", m.Name, errText)
		}
	}
	if countUsableDomains(scan.Domains) == 0 {
		fmt.Fprintln(os.Stderr, "\n没有找到可用的 GitHub 线路。")
		return 1
	}
	return 0
}

func cmdHosts(args []string) int {
	if len(args) == 0 {
		args = []string{"status"}
	}
	sub := args[0]
	fs := flag.NewFlagSet("hosts "+sub, flag.ContinueOnError)
	fs.SetOutput(os.Stderr)
	dataDir := fs.String("data-dir", "", "数据目录")
	asJSON := fs.Bool("json", false, "以 JSON 输出状态")
	// Allow flags before or after the subcommand's positional argument.
	rest := args[1:]
	var positional []string
	for len(rest) > 0 {
		if err := fs.Parse(rest); err != nil {
			return 2
		}
		rest = fs.Args()
		if len(rest) > 0 {
			positional = append(positional, rest[0])
			rest = rest[1:]
		}
	}
	paths, err := resolvePaths(*dataDir)
	if err != nil {
		fmt.Fprintln(os.Stderr, "初始化数据目录失败:", err)
		return 1
	}
	closeLog := setupLogging(paths.DataDir)
	defer closeLog()
	app, err := NewApp(version, paths)
	if err != nil {
		fmt.Fprintln(os.Stderr, "初始化失败:", err)
		return 1
	}
	printState := func() int {
		st := app.State()
		if *asJSON {
			enc := json.NewEncoder(os.Stdout)
			enc.SetIndent("", "  ")
			_ = enc.Encode(st.Hosts)
			return 0
		}
		h := st.Hosts
		if h.Applied {
			fmt.Printf("Hosts 加速: 已写入 %d 条\n", h.Entries)
			if h.AppliedAt > 0 {
				fmt.Printf("写入时间:   %s\n", time.UnixMilli(h.AppliedAt).Format("2006-01-02 15:04:05"))
			}
		} else {
			fmt.Println("Hosts 加速: 未写入")
		}
		fmt.Printf("Hosts 路径: %s\n", h.Path)
		writable := "可写"
		if !h.Writable {
			writable = "需要管理员权限"
		}
		fmt.Printf("写入权限:   %s\n", writable)
		fmt.Printf("自动备份:   %d 份\n", len(h.Backups))
		return 0
	}

	switch sub {
	case "status":
		return printState()
	case "apply":
		if err := app.HostsApply(); err != nil {
			fmt.Fprintln(os.Stderr, "写入 Hosts 失败:", err)
			return 1
		}
		fmt.Println("已写入 Hosts 加速区块。")
		return printState()
	case "remove":
		if err := app.HostsRemove(); err != nil {
			fmt.Fprintln(os.Stderr, "移除 Hosts 加速失败:", err)
			return 1
		}
		fmt.Println("已移除 GitHubGreen 区块，其他 Hosts 内容未改动。")
		return printState()
	case "restore":
		if len(positional) < 1 {
			fmt.Fprintln(os.Stderr, "用法: github-green hosts restore <备份文件名>")
			return 2
		}
		if err := app.HostsRestore(positional[0]); err != nil {
			fmt.Fprintln(os.Stderr, "恢复 Hosts 失败:", err)
			return 1
		}
		fmt.Println("已恢复 Hosts 备份:", positional[0])
		return printState()
	case "list":
		backups := listBackups(paths.BackupsDir)
		if len(backups) == 0 {
			fmt.Println("暂无备份")
			return 0
		}
		for _, b := range backups {
			fmt.Printf("%-36s %8s  %s\n", b.Name, fmtBytes(b.Size), time.UnixMilli(b.ModTime).Format("2006-01-02 15:04:05"))
		}
		return 0
	case "help", "-h", "--help":
		fmt.Println("用法: github-green hosts <status|apply|remove|restore NAME|list> [--data-dir DIR] [--json]")
		return 0
	default:
		fmt.Fprintf(os.Stderr, "未知 hosts 子命令: %s\n", sub)
		return 2
	}
}

func cmdDownload(args []string) int {
	fs := flag.NewFlagSet("download", flag.ContinueOnError)
	fs.SetOutput(os.Stderr)
	dataDir := fs.String("data-dir", "", "数据目录")
	outDir := fs.String("out", "", "下载保存目录（默认 <数据目录>/downloads）")
	mirror := fs.String("mirror", "auto", "镜像选择: auto、direct 或镜像 ID")
	fs.Usage = func() {
		fmt.Fprintln(os.Stderr, "用法: github-green download [--mirror auto|direct|ID] [--out DIR] [--data-dir DIR] <url>")
		fs.PrintDefaults()
	}
	if err := fs.Parse(args); err != nil {
		return 2
	}
	if fs.NArg() < 1 {
		fs.Usage()
		return 2
	}
	rawURL := fs.Arg(0)
	paths, err := resolvePaths(*dataDir)
	if err != nil {
		fmt.Fprintln(os.Stderr, "初始化数据目录失败:", err)
		return 1
	}
	if *outDir != "" {
		abs, err := filepath.Abs(*outDir)
		if err != nil {
			fmt.Fprintln(os.Stderr, "输出目录无效:", err)
			return 1
		}
		if err := os.MkdirAll(abs, 0o755); err != nil {
			fmt.Fprintln(os.Stderr, "无法创建输出目录:", err)
			return 1
		}
		paths.DownloadsDir = abs
	}
	closeLog := setupLogging(paths.DataDir)
	defer closeLog()
	app, err := NewApp(version, paths)
	if err != nil {
		fmt.Fprintln(os.Stderr, "初始化失败:", err)
		return 1
	}
	task, err := app.downloads.Start(rawURL, *mirror)
	if err != nil {
		fmt.Fprintln(os.Stderr, "创建下载任务失败:", err)
		return 1
	}
	fmt.Printf("开始下载: %s\n保存到:   %s\n", task.Filename, task.Path)
	lastLine := ""
	ticker := time.NewTicker(300 * time.Millisecond)
	defer ticker.Stop()
	for {
		var current *DownloadTask
		for _, t := range app.downloads.Snapshot() {
			if t.ID == task.ID {
				current = t
				break
			}
		}
		if current == nil {
			fmt.Fprintln(os.Stderr, "下载任务已消失")
			return 1
		}
		if current.Status != "downloading" {
			if current.Status == "done" {
				fmt.Printf("\r\033[K下载完成: %s（%s，来源: %s）\n", current.Path, fmtBytes(current.Total), current.Source)
				return 0
			}
			fmt.Printf("\r\033[K下载未完成（%s）: %s\n", current.Status, current.Error)
			return 1
		}
		line := fmt.Sprintf("进度: %s / %s  %s/s  通道: %s", fmtBytes(current.Done), fmtBytes(current.Total), fmtBytes(current.Speed), current.Source)
		if line != lastLine {
			fmt.Printf("\r\033[K%s", line)
			lastLine = line
		}
		<-ticker.C
	}
}

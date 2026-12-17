using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Brush = System.Windows.Media.Brush;
using Button = System.Windows.Controls.Button;
using Clipboard = System.Windows.Clipboard;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using GitHubGreen.Core;

namespace GitHubGreen.App;

public partial class MainWindow : Window
{
    private readonly AppCore _core;
    private readonly Func<Task> _requestQuit;
    private readonly DispatcherTimer _liveTimer;
    private readonly DispatcherTimer _toastTimer;
    private readonly ObservableCollection<DownloadVm> _downloadVms = new();
    private readonly ObservableCollection<BackupVm> _backupVms = new();
    private ConvertResult? _convertResult;
    private bool _quitting;
    private bool _trayHintShown;
    private bool _busyLocal;
    private bool _updateBusy;
    private long _lastScanAt = -1;
    private long _lastBytes;
    private long _lastBytesTick;
    private string _lastMirrorSignature = "";
    private string _lastBackupSignature = "";
    private string _selectedBackup = "";

    public MainWindow(AppCore core, Func<Task> requestQuit)
    {
        _core = core;
        _requestQuit = requestQuit;
        InitializeComponent();

        _liveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _liveTimer.Tick += (_, _) => RefreshLive();
        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4.2) };
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); ToastBorder.Visibility = Visibility.Collapsed; };

        DownloadsList.ItemsSource = _downloadVms;
        HostsBackupCombo.ItemsSource = _backupVms;
        HostsBackupCombo.SelectionChanged += (_, _) =>
        {
            if (HostsBackupCombo.SelectedItem is BackupVm vm) _selectedBackup = vm.Name;
        };

        LoadSettingsControls();
        RefreshAll();
        Loaded += (_, _) =>
        {
            _liveTimer.Start();
            RefreshAll();
        };
        Closing += OnWindowClosing;
    }

    public void PrepareForShutdown()
    {
        _quitting = true;
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (_quitting) return;
        e.Cancel = true;
        Hide();
        if (!_trayHintShown)
        {
            _trayHintShown = true;
            ShowToast("仍在后台运行", "GitHubGreen 已最小化到系统托盘，加速与下载会继续运行。");
        }
    }

    public void ShowFromTray()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    public void ShowToast(string title, string message, string type = "info")
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => ShowToast(title, message, type)));
            return;
        }
        ToastTitle.Text = title;
        ToastMessage.Text = message;
        ToastBorder.BorderBrush = type switch
        {
            "error" => Ui.BrushOf("#B4534B"),
            "warn" => Ui.BrushOf("#8A6A25"),
            "success" => Ui.BrushOf("#2A6B4E"),
            _ => Ui.BrushOf("#2A6B4E"),
        };
        ToastBorder.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    public void StartAutoAccelerateIfNeeded()
    {
        AppState st;
        try { st = _core.State; } catch { return; }
        if (!st.Settings.AutoAccelerate || st.Proxy.Running) return;
        _ = AutoAccelerateAsync();
    }

    private async Task AutoAccelerateAsync()
    {
        await Task.Delay(800);
        if (_quitting || _core.Proxy.Running) return;
        await RunActionAsync(() => _core.AccelerateAsync(), "自动加速失败");
    }

    public async Task ToggleAccelerationFromTrayAsync()
    {
        if (_busyLocal) return;
        if (_core.Proxy.Running)
        {
            _core.StopAccelerate();
            RefreshLive();
            return;
        }
        await RunActionAsync(() => _core.AccelerateAsync(), "加速失败");
    }

    // ------------------------------------------------------------------ refresh

    private void LoadSettingsControls()
    {
        var st = _core.State;
        SettingPort.Text = st.Settings.ProxyPort.ToString();
        SettingAuto.IsChecked = st.Settings.AutoAccelerate;
        SettingMirrors.Text = string.Join(Environment.NewLine, st.Settings.CustomMirrors);
        SettingsMeta.Text = $"{st.Platform.OS} · {st.Platform.Arch} · v{st.Version}";
        PortableBadgeText.Text = st.Platform.Portable ? "绿色便携模式" : "用户目录模式";
        PathData.Text = st.Platform.DataDir;
        PathDownloads.Text = st.Platform.DownloadsDir;
        FooterVersion.Text = $"v{st.Version}";
        VersionChip.Text = $"v{st.Version}";
    }

    private void RefreshAll()
    {
        try
        {
            var st = _core.State;
            RefreshSettingsMeta(st);
            RefreshRoutes(st);
            RefreshMirrors(st);
            RefreshHostsBackups(st);
            RefreshDownloads(st);
            RefreshLive();
        }
        catch (Exception ex)
        {
            ShowToast("刷新界面失败", ex.Message, "error");
        }
    }

    private void RefreshSettingsMeta(AppState st)
    {
        SettingsMeta.Text = $"{st.Platform.OS} · {st.Platform.Arch} · v{st.Version}";
        PortableBadgeText.Text = st.Platform.Portable ? "绿色便携模式" : "用户目录模式";
        PathData.Text = st.Platform.DataDir;
        PathDownloads.Text = st.Platform.DownloadsDir;
        FooterVersion.Text = $"v{st.Version}";
        VersionChip.Text = $"v{st.Version}";
    }

    private void RefreshRoutes(AppState st)
    {
        var scan = st.Scan;
        if (scan == null)
        {
            RoutesList.ItemsSource = null;
            RoutesEmpty.Visibility = Visibility.Visible;
            RoutesMeta.Text = "尚未测速";
            RoutesBadgeText.Text = "未测速";
            HeroOk.Text = "0 / 0";
            HeroFastest.Text = "最快 -- ms";
            _lastScanAt = -1;
            return;
        }
        if (scan.At != _lastScanAt)
        {
            _lastScanAt = scan.At;
            var ok = scan.Domains.Where(d => d.Ok).ToList();
            var rows = new List<RouteVm>(scan.Domains.Count);
            foreach (var d in scan.Domains)
            {
                var vm = new RouteVm
                {
                    Domain = d.Domain,
                    Source = !string.IsNullOrWhiteSpace(d.Source) ? d.Source : (d.Ok ? "已验证" : d.Error),
                    Ip = d.Ok ? d.Ip : "—",
                    LatencyText = d.Ok ? $"{d.LatencyMs} ms" : "失败",
                };
                if (d.Ok)
                {
                    vm.BarWidth = d.LatencyMs <= 0 ? 6 : Ui.Clamp(d.LatencyMs / 1200.0 * 72.0, 8, 72);
                    if (d.TlsOnly)
                    {
                        vm.LatencyBrush = Ui.BrushOf("#FBBF24");
                        vm.StatusText = "仅 TLS";
                        vm.StatusBg = Ui.BrushOf("#3A2E12");
                        vm.StatusFg = Ui.BrushOf("#FCD34D");
                    }
                    else
                    {
                        vm.LatencyBrush = d.LatencyMs <= 400 ? Ui.BrushOf("#34D399") : d.LatencyMs <= 900 ? Ui.BrushOf("#A3E635") : Ui.BrushOf("#FBBF24");
                        vm.StatusText = "可用";
                        vm.StatusBg = Ui.BrushOf("#123B2B");
                        vm.StatusFg = Ui.BrushOf("#86EFAC");
                    }
                }
                else
                {
                    vm.BarWidth = 0;
                    vm.LatencyBrush = Ui.BrushOf("#3A1717");
                    vm.StatusText = "不可用";
                    vm.StatusBg = Ui.BrushOf("#3A1717");
                    vm.StatusFg = Ui.BrushOf("#FCA5A5");
                }
                rows.Add(vm);
            }
            RoutesList.ItemsSource = rows;
            RoutesEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            RoutesMeta.Text = $"用时 {scan.DurationMs / 1000.0:0.0} 秒 · 更新于 {FormatLocalTime(scan.At)}";
            RoutesBadgeText.Text = $"{ok.Count} / {scan.Domains.Count} 可用";
            HeroOk.Text = $"{ok.Count} / {scan.Domains.Count}";
            HeroFastest.Text = ok.Count > 0 ? $"最快 {ok.Min(d => d.LatencyMs)} ms" : "最快 -- ms";
        }
    }

    private void RefreshMirrors(AppState st)
    {
        var ok = st.Mirrors.Count(m => m.Ok);
        MirrorBadgeText.Text = $"{ok} / {st.Mirrors.Count} 可用";
        var sig = string.Join("|", st.Mirrors.Select(m => $"{m.Id}:{m.Ok}:{m.LatencyMs}:{m.Error}:{m.TestedAt}"));
        if (sig == _lastMirrorSignature) return;
        _lastMirrorSignature = sig;
        MirrorChips.ItemsSource = st.Mirrors.Select(m => new MirrorChipVm
        {
            Name = m.Builtin ? m.Name : m.Name + " · 自定义",
            Value = m.Ok ? $"{m.LatencyMs} ms" : (string.IsNullOrWhiteSpace(m.Error) ? "不可用" : "不可用"),
            DotBrush = Ui.BrushOf(m.Ok ? "#34D399" : "#F87171"),
            ValueBrush = Ui.BrushOf(m.Ok ? "#86EFAC" : "#FCA5A5"),
        }).ToList();
    }

    private void RefreshHostsBackups(AppState st)
    {
        var sig = string.Join("|", st.Hosts.Backups.Select(b => $"{b.Name}:{b.ModTime}:{b.Size}"));
        if (sig == _lastBackupSignature) return;
        _lastBackupSignature = sig;
        _backupVms.Clear();
        foreach (var b in st.Hosts.Backups)
        {
            _backupVms.Add(new BackupVm { Name = b.Name, Display = $"{HostsService.FormatBackupName(b.Name)} · {FormatBytes(b.Size)}" });
        }
        HostsBackupPanel.Visibility = _backupVms.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var match = _backupVms.FirstOrDefault(b => b.Name == _selectedBackup);
        HostsBackupCombo.SelectedItem = match ?? _backupVms.FirstOrDefault();
        if (HostsBackupCombo.SelectedItem is BackupVm chosen) _selectedBackup = chosen.Name;
    }

    private void RefreshDownloads(AppState st)
    {
        var tasks = st.Downloads;
        DownloadsEmpty.Visibility = tasks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var sameSet = tasks.Count == _downloadVms.Count;
        if (sameSet)
        {
            for (int i = 0; i < tasks.Count; i++)
            {
                if (_downloadVms[i].Id != tasks[i].Id) { sameSet = false; break; }
            }
        }
        if (!sameSet)
        {
            _downloadVms.Clear();
            foreach (var t in tasks) _downloadVms.Add(DownloadVm.From(t));
            return;
        }
        for (int i = 0; i < tasks.Count; i++) _downloadVms[i].UpdateFrom(tasks[i]);
    }

    private void RefreshLive()
    {
        AppState st;
        try { st = _core.State; } catch { return; }
        RefreshSettingsMeta(st);

        var running = st.Proxy.Running;
        var busy = _busyLocal || st.Busy.Scanning || st.Busy.Accelerating;
        var port = st.Settings.ProxyPort;
        var localAddr = $"127.0.0.1:{port}";

        // Top status pill.
        if (running)
        {
            TopStatusText.Text = "加速中";
            TopStatusDot.Fill = Ui.BrushOf("#34D399");
            TopStatusPill.Background = Ui.BrushOf("#0B2419");
            TopStatusPill.BorderBrush = Ui.BrushOf("#23563F");
        }
        else if (busy)
        {
            TopStatusText.Text = st.Busy.Scanning ? "测速中…" : "加速中…";
            TopStatusDot.Fill = Ui.BrushOf("#FBBF24");
            TopStatusPill.Background = Ui.BrushOf("#201B0B");
            TopStatusPill.BorderBrush = Ui.BrushOf("#5A4A1E");
        }
        else
        {
            TopStatusText.Text = "未加速";
            TopStatusDot.Fill = Ui.BrushOf("#64748B");
            TopStatusPill.Background = Ui.BrushOf("#0B1F17");
            TopStatusPill.BorderBrush = Ui.BrushOf("#20392E");
        }

        // Hero buttons.
        BtnAccelerate.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
        BtnStop.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        BtnAccelerate.IsEnabled = !busy;
        BtnStop.IsEnabled = !busy;
        BtnRescan.IsEnabled = !busy;
        BtnAccelerate.Content = st.Busy.Accelerating ? "正在加速…" : "一键加速";
        BtnRescan.Content = st.Busy.Scanning ? "正在测速…" : "重新测速";
        HeroProxy.Text = running ? "运行中" : "未启动";
        HeroProxyAddr.Text = localAddr;

        // Throughput (updated from live snapshots).
        var proxy = st.Proxy;
        var totalBytes = proxy.BytesUp + proxy.BytesDown;
        var now = TimeUtil.TickMs();
        if (running && _lastBytesTick > 0 && now > _lastBytesTick)
        {
            var delta = Math.Max(0, totalBytes - _lastBytes);
            var rate = (long)(delta * 1000.0 / (now - _lastBytesTick));
            HeroRate.Text = $"{FormatBytes(rate)}/s";
        }
        else if (!running)
        {
            HeroRate.Text = "0 B/s";
        }
        _lastBytes = totalBytes;
        _lastBytesTick = running ? now : 0;
        HeroTotal.Text = running ? $"累计 {FormatBytes(totalBytes)}" : "累计 0 B";

        HeroDesc.Text = running
            ? $"已启用本地智能代理 {localAddr} 并接管 Git 的 GitHub 流量；HTTPS 端到端加密，不装证书、不改系统代理。"
            : "优选 GitHub 线路并启动本地智能代理，HTTPS 端到端加密，不装证书。停止或退出时自动还原 Git 配置。";

        // Proxy card.
        ProxyDot.Fill = Ui.BrushOf(running ? "#34D399" : "#64748B");
        ProxyStatus.Text = running ? "运行中" : "未启动";
        ProxyAddr.Text = localAddr;
        BtnProxyToggle.Content = running ? "停止代理" : "启动代理";
        BtnProxyToggle.IsEnabled = !busy;
        BtnCopyProxy.IsEnabled = running;
        ProxyMeta.Text = running
            ? $"仅监听 127.0.0.1 · 活动连接 {proxy.Active} · 累计连接 {proxy.Total} · 上行 {FormatBytes(proxy.BytesUp)} / 下行 {FormatBytes(proxy.BytesDown)}"
            : $"PAC 自动分流地址 http://{localAddr}/pac";

        // Git card.
        var git = st.Git;
        GitUrl.Text = $"http://127.0.0.1:{port}";
        if (!git.Installed)
        {
            GitDot.Fill = Ui.BrushOf("#FBBF24");
            GitStatus.Text = "未检测到 Git";
            BtnGitToggle.Content = "配置 Git 代理";
            BtnGitToggle.IsEnabled = false;
            GitMeta.Text = "未检测到 Git；可直接在支持 HTTP 代理的工具中使用右侧地址。";
        }
        else if (git.Managed)
        {
            GitDot.Fill = Ui.BrushOf("#34D399");
            GitStatus.Text = "已接管 Git";
            BtnGitToggle.Content = "还原 Git 配置";
            BtnGitToggle.IsEnabled = !busy;
            GitMeta.Text = $"已为 {git.Domains.Count} 个 GitHub 域名写入全局代理{(git.BackedUp ? " · 原配置已备份" : "")}";
        }
        else
        {
            GitDot.Fill = Ui.BrushOf("#64748B");
            GitStatus.Text = "未配置";
            BtnGitToggle.Content = "配置 Git 代理";
            BtnGitToggle.IsEnabled = !busy;
            GitMeta.Text = git.BackedUp ? "检测到历史备份；配置时会更新代理并保留原始值。" : "修改前自动备份原始值（含多值配置），可随时一键还原。";
        }

        // Hosts card.
        var hosts = st.Hosts;
        HostsPath.Text = hosts.Path;
        BtnHostsToggle.IsEnabled = !busy;
        BtnHostsRemove.IsEnabled = !busy;
        BtnHostsRestore.IsEnabled = !busy;
        if (hosts.Applied)
        {
            HostsDot.Fill = Ui.BrushOf("#34D399");
            HostsStatus.Text = "已写入 Hosts";
            HostsBadgeText.Text = $"{hosts.Entries} 条";
            BtnHostsToggle.Content = "更新 Hosts";
            BtnHostsRemove.Visibility = Visibility.Visible;
            var when = hosts.AppliedAt > 0 ? FormatLocalTime(hosts.AppliedAt) : "未知时间";
            HostsMeta.Text = $"{hosts.Entries} 条记录 · 更新于 {when}{(hosts.NeedsElevation ? " · 写入需管理员授权" : "")}";
        }
        else
        {
            HostsDot.Fill = Ui.BrushOf("#64748B");
            HostsStatus.Text = "未写入";
            HostsBadgeText.Text = "可选";
            BtnHostsToggle.Content = "写入 Hosts";
            BtnHostsRemove.Visibility = Visibility.Collapsed;
            HostsMeta.Text = hosts.NeedsElevation
                ? "当前非管理员权限；写入时会弹出 UAC 授权，仅改标记区块并自动备份。"
                : "仅替换 # GitHubGreen Start/End 区块，外部内容逐字节保留，自动备份（最多 30 份）。";
        }

        // Update controls.
        RefreshUpdateControls(st, busy);
    }

    private void RefreshUpdateControls(AppState st, bool busy)
    {
        var u = st.Update;
        var checkVisible = Visibility.Visible;
        var applyVisible = Visibility.Collapsed;
        var restartVisible = Visibility.Collapsed;
        var checkEnabled = !_updateBusy && !busy && u.State != "checking" && u.State != "downloading" && u.State != "installing";
        var applyEnabled = !_updateBusy && !busy;
        string text;
        switch (u.State)
        {
            case "checking":
                text = $"正在检查更新… 当前版本 v{u.CurrentVersion}";
                break;
            case "available":
                text = $"发现新版本 v{u.LatestVersion}（当前 v{u.CurrentVersion}）{(!string.IsNullOrEmpty(u.Notes) ? " · " + FirstLine(u.Notes) : "")}";
                applyVisible = Visibility.Visible;
                break;
            case "downloading":
                text = $"正在下载更新包 {u.AssetName}…";
                break;
            case "installing":
                text = "校验通过，正在替换程序…";
                break;
            case "installed":
                text = $"已安装 v{u.LatestVersion}，重启后生效。";
                restartVisible = Visibility.Visible;
                checkVisible = Visibility.Collapsed;
                break;
            case "upToDate":
                text = $"当前已是最新版本 v{u.CurrentVersion}。";
                break;
            case "error":
                text = string.IsNullOrWhiteSpace(u.Error) ? "更新失败，请稍后重试。" : u.Error;
                break;
            default:
                text = $"通过 GitHub Release 自动更新 · 当前版本 v{u.CurrentVersion}";
                break;
        }
        if (_updateBusy && u.State is not ("checking" or "downloading" or "installing" or "installed"))
            checkEnabled = false;
        UpdateText.Text = text;
        BtnCheckUpdate.Visibility = checkVisible;
        BtnCheckUpdate.IsEnabled = checkEnabled;
        BtnApplyUpdate.Visibility = applyVisible;
        BtnApplyUpdate.IsEnabled = applyEnabled;
        BtnRestartUpdate.Visibility = restartVisible;
        BtnRestartUpdate.IsEnabled = !_updateBusy;
    }

    // ------------------------------------------------------------------ async helpers

    private async Task RunActionAsync(Func<Task> action, string failureTitle)
    {
        if (_busyLocal) return;
        _busyLocal = true;
        RefreshLive();
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            ShowToast(failureTitle, ex.Message, "error");
        }
        finally
        {
            _busyLocal = false;
            RefreshAll();
        }
    }

    // ------------------------------------------------------------------ hero / channels events

    private async void BtnAccelerate_Click(object sender, RoutedEventArgs e)
    {
        await RunActionAsync(() => _core.AccelerateAsync(), "加速失败");
    }

    private void BtnStop_Click(object sender, RoutedEventArgs e)
    {
        try { _core.StopAccelerate(); RefreshAll(); }
        catch (Exception ex) { ShowToast("停止失败", ex.Message, "error"); }
    }

    private async void BtnRescan_Click(object sender, RoutedEventArgs e)
    {
        await RunActionAsync(() => _core.ScanAsync(), "测速失败");
    }

    private void BtnCopyProxy_Click(object sender, RoutedEventArgs e)
    {
        CopyText($"http://127.0.0.1:{_core.State.Settings.ProxyPort}", "代理地址已复制");
    }

    private void BtnCopyPac_Click(object sender, RoutedEventArgs e)
    {
        CopyText($"http://127.0.0.1:{_core.State.Settings.ProxyPort}/pac", "PAC 地址已复制");
    }

    private void BtnCopyGit_Click(object sender, RoutedEventArgs e)
    {
        CopyText($"http://127.0.0.1:{_core.State.Settings.ProxyPort}", "Git 代理地址已复制");
    }

    private void BtnCopyHostsPath_Click(object sender, RoutedEventArgs e)
    {
        CopyText(_core.HostsPath, "Hosts 路径已复制");
    }

    private void CopyText(string text, string successTitle)
    {
        try
        {
            Clipboard.SetText(text);
            ShowToast(successTitle, text, "success");
        }
        catch (Exception ex)
        {
            ShowToast("复制失败", ex.Message, "error");
        }
    }

    private async void BtnProxyToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_core.Proxy.Running)
        {
            await RunActionAsync(() => { _core.ProxyStop(); return Task.CompletedTask; }, "停止代理失败");
        }
        else
        {
            await RunActionAsync(() => { _core.ProxyStart(); return Task.CompletedTask; }, "启动代理失败");
        }
    }

    private async void BtnGitToggle_Click(object sender, RoutedEventArgs e)
    {
        var managed = _core.State.Git.Managed;
        if (managed)
        {
            await RunActionAsync(() => { _core.GitRevert(); return Task.CompletedTask; }, "还原 Git 配置失败");
        }
        else
        {
            await RunActionAsync(() => { _core.GitApply(); return Task.CompletedTask; }, "配置 Git 代理失败");
        }
    }

    private async void BtnHostsToggle_Click(object sender, RoutedEventArgs e)
    {
        await RunActionAsync(() => _core.HostsApplyAsync(), "写入 Hosts 失败");
    }

    private async void BtnHostsRemove_Click(object sender, RoutedEventArgs e)
    {
        await RunActionAsync(() => _core.HostsRemoveAsync(), "移除 Hosts 失败");
    }

    private async void BtnHostsRestore_Click(object sender, RoutedEventArgs e)
    {
        if (HostsBackupCombo.SelectedItem is not BackupVm backup)
        {
            ShowToast("未选择备份", "请先在下拉框中选择要恢复的备份。", "warn");
            return;
        }
        await RunActionAsync(() => _core.HostsRestoreAsync(backup.Name), "恢复 Hosts 失败");
    }

    // ------------------------------------------------------------------ convert & downloads

    private void ConvertInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            DoConvert();
        }
    }

    private void BtnConvert_Click(object sender, RoutedEventArgs e) => DoConvert();

    private void DoConvert()
    {
        ConvertError.Visibility = Visibility.Collapsed;
        try
        {
            var result = _core.Convert(ConvertInput.Text);
            _convertResult = result;
            ConvertPanel.Visibility = Visibility.Visible;
            var reco = result.Recommended >= 0 && result.Recommended < result.Candidates.Count ? result.Candidates[result.Recommended] : null;
            RecoName.Text = reco?.Name ?? "—";
            RecoMeta.Text = reco == null ? "" : reco.Direct ? "直连" : (reco.Available ? $"{reco.LatencyMs} ms" : "当前不可用");
            ConvertHost.Text = result.IsGitHub ? $"目标域名 {result.TargetHost}" : $"非 GitHub 域名 · 仅提供直连（{result.TargetHost}）";
            var links = new List<ConvertLinkVm>();
            for (int i = 0; i < result.Candidates.Count; i++)
            {
                var c = result.Candidates[i];
                var isReco = i == result.Recommended;
                links.Add(new ConvertLinkVm
                {
                    Index = i,
                    DisplayName = c.Name + (isReco ? " · 推荐" : "") + (c.Direct ? "" : (c.Available ? "" : " · 不可用")),
                    Url = c.Url,
                    CanDownload = true,
                    RowBg = Ui.BrushOf(isReco ? "#0E261C" : "#0A1812"),
                    RowBorder = Ui.BrushOf(isReco ? "#2A6B4E" : "#20392E"),
                });
            }
            ConvertLinks.ItemsSource = links;
        }
        catch (Exception ex)
        {
            _convertResult = null;
            ConvertPanel.Visibility = Visibility.Collapsed;
            ConvertError.Text = ex.Message;
            ConvertError.Visibility = Visibility.Visible;
        }
    }

    private void CopyLink_Click(object sender, RoutedEventArgs e)
    {
        if (_convertResult == null || sender is not Button { Tag: int index }) return;
        if (index < 0 || index >= _convertResult.Candidates.Count) return;
        CopyText(_convertResult.Candidates[index].Url, "链接已复制");
    }

    private async void DownloadLink_Click(object sender, RoutedEventArgs e)
    {
        if (_convertResult == null || sender is not Button { Tag: int index } btn) return;
        if (index < 0 || index >= _convertResult.Candidates.Count) return;
        var candidate = _convertResult.Candidates[index];
        try
        {
            _core.StartDownload(candidate.Url, "direct");
            ShowToast("已加入下载", candidate.Name, "success");
            RefreshLive();
        }
        catch (Exception ex)
        {
            ShowToast("创建下载任务失败", ex.Message, "error");
        }
        await Task.CompletedTask;
    }

    private void BtnDownload_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var input = ConvertInput.Text;
            var task = _core.StartDownload(input, "auto");
            ShowToast("已加入下载", task.Filename, "success");
            RefreshLive();
        }
        catch (Exception ex)
        {
            ConvertError.Text = ex.Message;
            ConvertError.Visibility = Visibility.Visible;
            ShowToast("创建下载任务失败", ex.Message, "error");
        }
    }

    private void CancelDownload_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string id }) { _core.CancelDownload(id); RefreshLive(); }
    }

    private void RetryDownload_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id }) return;
        try { _core.RetryDownload(id); RefreshLive(); }
        catch (Exception ex) { ShowToast("重试失败", ex.Message, "error"); }
    }

    private void RemoveDownload_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string id }) { _core.RemoveDownload(id); RefreshLive(); }
    }

    private void OpenDownload_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id }) return;
        var task = _core.DownloadTasks().FirstOrDefault(t => t.Id == id);
        if (task == null) return;
        if (!File.Exists(task.Path))
        {
            ShowToast("文件不存在", task.Path, "warn");
            return;
        }
        try { Process.Start(new ProcessStartInfo(task.Path) { UseShellExecute = true }); }
        catch (Exception ex) { ShowToast("打开文件失败", ex.Message, "error"); }
    }

    private void BtnOpenDownloads_Click(object sender, RoutedEventArgs e)
    {
        OpenDirectory(_core.DownloadsDir);
    }

    private void BtnOpenData_Click(object sender, RoutedEventArgs e)
    {
        OpenDirectory(_core.DataDir);
    }

    private void OpenDirectory(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowToast("打开目录失败", ex.Message, "error");
        }
    }

    // ------------------------------------------------------------------ settings & update & quit

    private async void BtnSaveSettings_Click(object sender, RoutedEventArgs e)
    {
        SettingsError.Visibility = Visibility.Collapsed;
        if (!int.TryParse(SettingPort.Text.Trim(), out var port))
        {
            SettingsError.Text = "代理端口必须是 1024–65535 之间的整数";
            SettingsError.Visibility = Visibility.Visible;
            return;
        }
        var mirrors = SettingMirrors.Text.Replace("\r\n", "\n").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        List<string> before;
        try { before = _core.State.Settings.CustomMirrors.ToList(); } catch { before = new List<string>(); }
        try
        {
            _busyLocal = true;
            RefreshLive();
            var (settings, warning) = await _core.UpdateSettingsAsync(port, SettingAuto.IsChecked == true, mirrors);
            LoadSettingsControls();
            if (!string.IsNullOrEmpty(warning)) ShowToast("设置已保存（有警告）", warning, "warn");
            else ShowToast("设置已保存", $"代理端口 {settings.ProxyPort} · 自定义镜像 {settings.CustomMirrors.Count} 个", "success");
            var mirrorsChanged = !before.SequenceEqual(settings.CustomMirrors);
            if (mirrorsChanged)
            {
                ShowToast("正在重新检测", "自定义镜像列表已更新，正在重新测速并验证镜像…");
                try { await _core.ScanAsync(); } catch (InvalidOperationException) { }
            }
        }
        catch (Exception ex)
        {
            SettingsError.Text = ex.Message;
            SettingsError.Visibility = Visibility.Visible;
            ShowToast("保存设置失败", ex.Message, "error");
        }
        finally
        {
            _busyLocal = false;
            RefreshAll();
        }
    }

    private async void BtnCheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_updateBusy) return;
        _updateBusy = true;
        RefreshLive();
        try
        {
            var ok = await _core.CheckUpdateAsync();
            var u = _core.State.Update;
            if (!ok) ShowToast("检查更新失败", u.Error, "error");
            else if (u.HasUpdate) ShowToast("发现新版本", $"v{u.LatestVersion} 已发布，可点击「下载并安装」。", "success");
            else ShowToast("已是最新版本", $"当前版本 v{u.CurrentVersion}", "success");
        }
        catch (Exception ex)
        {
            ShowToast("检查更新失败", ex.Message, "error");
        }
        finally
        {
            _updateBusy = false;
            RefreshLive();
        }
    }

    private async void BtnApplyUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_updateBusy) return;
        _updateBusy = true;
        RefreshLive();
        ShowToast("开始下载更新", "正在从 GitHub Release 下载并校验更新包…");
        try
        {
            await _core.ApplyUpdateAsync();
            var u = _core.State.Update;
            ShowToast("更新已安装", $"已安装 v{u.LatestVersion}，点击「立即重启」以新版本启动。", "success");
        }
        catch (Exception ex)
        {
            ShowToast("更新失败", ex.Message, "error");
        }
        finally
        {
            _updateBusy = false;
            RefreshLive();
        }
    }

    private async void BtnRestartUpdate_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!_core.ScheduleRestart())
            {
                ShowToast("重启失败", "无法启动新的程序进程，请手动重新打开 GitHubGreen。", "error");
                return;
            }
            await _requestQuit();
        }
        catch (Exception ex)
        {
            ShowToast("重启失败", ex.Message, "error");
        }
    }

    private async void BtnQuit_Click(object sender, RoutedEventArgs e)
    {
        await _requestQuit();
    }

    // ------------------------------------------------------------------ formatting helpers

    private static string FirstLine(string text)
    {
        var line = text.Replace("\r\n", "\n").Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";
        return line.Length > 80 ? line.Substring(0, 80) + "…" : line;
    }

    private static string FormatLocalTime(long unixMs)
    {
        try { return DateTimeOffset.FromUnixTimeMilliseconds(unixMs).ToLocalTime().ToString("MM-dd HH:mm:ss"); }
        catch { return "—"; }
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 0) bytes = 0;
        string[] units = { "B", "KiB", "MiB", "GiB", "TiB" };
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return unit == 0 ? $"{bytes} B" : $"{value:0.0} {units[unit]}";
    }
}

public static class Ui
{
    private static readonly Dictionary<string, Brush> Cache = new();

    public static double Clamp(double value, double min, double max) => value < min ? min : (value > max ? max : value);

    public static Brush BrushOf(string hex)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(hex, out var cached)) return cached;
            var brush = (Brush)new BrushConverter().ConvertFromString(hex)!;
            brush.Freeze();
            Cache[hex] = brush;
            return brush;
        }
    }
}

public sealed class RouteVm
{
    public string Domain { get; set; } = "";
    public string Source { get; set; } = "";
    public string Ip { get; set; } = "";
    public string LatencyText { get; set; } = "";
    public double BarWidth { get; set; }
    public Brush LatencyBrush { get; set; } = Ui.BrushOf("#34D399");
    public Brush StatusBg { get; set; } = Ui.BrushOf("#123B2B");
    public Brush StatusFg { get; set; } = Ui.BrushOf("#86EFAC");
    public string StatusText { get; set; } = "";
}

public sealed class MirrorChipVm
{
    public string Name { get; set; } = "";
    public string Value { get; set; } = "";
    public Brush DotBrush { get; set; } = Ui.BrushOf("#34D399");
    public Brush ValueBrush { get; set; } = Ui.BrushOf("#86EFAC");
}

public sealed class ConvertLinkVm
{
    public int Index { get; set; }
    public string DisplayName { get; set; } = "";
    public string Url { get; set; } = "";
    public bool CanDownload { get; set; } = true;
    public Brush RowBg { get; set; } = Ui.BrushOf("#0A1812");
    public Brush RowBorder { get; set; } = Ui.BrushOf("#20392E");
}

public sealed class BackupVm
{
    public string Name { get; set; } = "";
    public string Display { get; set; } = "";
    public override string ToString() => Display;
}

public sealed class DownloadVm : INotifyPropertyChanged
{
    private string _filename = "";
    private string _sub = "";
    private string _badgeText = "";
    private Brush _badgeBg = Ui.BrushOf("#0B2A2F");
    private Brush _badgeFg = Ui.BrushOf("#7DD3FC");
    private Visibility _cancelVis = Visibility.Collapsed;
    private Visibility _retryVis = Visibility.Collapsed;
    private Visibility _openVis = Visibility.Collapsed;
    private double _percent;
    private bool _indeterminate;
    private string _meta = "";
    private string _error = "";
    private Visibility _hasErrorVis = Visibility.Collapsed;

    public string Id { get; set; } = "";
    public string Filename { get => _filename; set => Set(ref _filename, value); }
    public string Sub { get => _sub; set => Set(ref _sub, value); }
    public string BadgeText { get => _badgeText; set => Set(ref _badgeText, value); }
    public Brush BadgeBg { get => _badgeBg; set => Set(ref _badgeBg, value); }
    public Brush BadgeFg { get => _badgeFg; set => Set(ref _badgeFg, value); }
    public Visibility CancelVis { get => _cancelVis; set => Set(ref _cancelVis, value); }
    public Visibility RetryVis { get => _retryVis; set => Set(ref _retryVis, value); }
    public Visibility OpenVis { get => _openVis; set => Set(ref _openVis, value); }
    public double Percent { get => _percent; set => Set(ref _percent, value); }
    public bool Indeterminate { get => _indeterminate; set => Set(ref _indeterminate, value); }
    public string Meta { get => _meta; set => Set(ref _meta, value); }
    public string Error { get => _error; set => Set(ref _error, value); }
    public Visibility HasErrorVis { get => _hasErrorVis; set => Set(ref _hasErrorVis, value); }

    public event PropertyChangedEventHandler? PropertyChanged;

    public static DownloadVm From(DownloadTask t)
    {
        var vm = new DownloadVm { Id = t.Id };
        vm.UpdateFrom(t);
        return vm;
    }

    public void UpdateFrom(DownloadTask t)
    {
        Id = t.Id;
        Filename = t.Filename;
        Sub = string.IsNullOrWhiteSpace(t.Source) ? t.Url : $"来源 {t.Source} · {t.Url}";
        switch (t.Status)
        {
            case "done":
                BadgeText = "已完成";
                BadgeBg = Ui.BrushOf("#123B2B");
                BadgeFg = Ui.BrushOf("#86EFAC");
                CancelVis = Visibility.Collapsed;
                RetryVis = Visibility.Collapsed;
                OpenVis = Visibility.Visible;
                Percent = 100;
                Indeterminate = false;
                Meta = $"{FormatSize(t.Total)} · 已保存到 {t.Path}";
                break;
            case "failed":
                BadgeText = "失败";
                BadgeBg = Ui.BrushOf("#3A1717");
                BadgeFg = Ui.BrushOf("#FCA5A5");
                CancelVis = Visibility.Collapsed;
                RetryVis = Visibility.Visible;
                OpenVis = Visibility.Collapsed;
                Percent = 0;
                Indeterminate = false;
                Meta = "可点击重试或移除";
                break;
            case "canceled":
                BadgeText = "已取消";
                BadgeBg = Ui.BrushOf("#1B2A24");
                BadgeFg = Ui.BrushOf("#B8D4C4");
                CancelVis = Visibility.Collapsed;
                RetryVis = Visibility.Visible;
                OpenVis = Visibility.Collapsed;
                Percent = 0;
                Indeterminate = false;
                Meta = "已取消，可点击重试";
                break;
            default:
                BadgeText = "下载中";
                BadgeBg = Ui.BrushOf("#0B2A2F");
                BadgeFg = Ui.BrushOf("#7DD3FC");
                CancelVis = Visibility.Visible;
                RetryVis = Visibility.Collapsed;
                OpenVis = Visibility.Collapsed;
                Percent = t.Total > 0 ? Ui.Clamp(t.Done * 100.0 / t.Total, 0, 100) : 0;
                Indeterminate = t.Total <= 0;
                Meta = $"{FormatSize(t.Done)} / {(t.Total > 0 ? FormatSize(t.Total) : "未知大小")} · {FormatSize(t.Speed)}/s";
                break;
        }
        Error = t.Error;
        HasErrorVis = string.IsNullOrWhiteSpace(t.Error) ? Visibility.Collapsed : Visibility.Visible;
    }

    private static string FormatSize(long bytes)
    {
        if (bytes < 1230) return $"{Math.Max(0, bytes)} B";
        string[] units = { "KiB", "MiB", "GiB", "TiB" };
        double value = Math.Max(0, bytes);
        int unit = -1;
        do { value /= 1024; unit++; } while (value >= 1024 && unit < units.Length - 1);
        return $"{value:0.0} {units[unit]}";
    }

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}

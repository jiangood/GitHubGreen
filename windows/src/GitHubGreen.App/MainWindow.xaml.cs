using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using Clipboard = System.Windows.Clipboard;
using GitHubGreen.Core;

namespace GitHubGreen.App;

public partial class MainWindow : Window
{
    private readonly AppCore _core;
    private readonly Func<Task> _requestQuit;
    private readonly DispatcherTimer _liveTimer;
    private readonly DispatcherTimer _toastTimer;
    private readonly ObservableCollection<BackupVm> _backupVms = new();
    private bool _quitting;
    private bool _trayHintShown;
    private bool _busyLocal;
    private bool _updateBusy;
    private long _lastScanAt = -1;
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

        HostsBackupCombo.ItemsSource = _backupVms;
        HostsBackupCombo.SelectionChanged += (_, _) =>
        {
            if (HostsBackupCombo.SelectedItem is BackupVm vm) _selectedBackup = vm.Name;
        };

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
            ShowToast("仍在后台运行", "GitHubGreen 已最小化到系统托盘，Hosts 加速会继续生效。");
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
            "error" => Brushes.Firebrick,
            "warn" => Brushes.DarkGoldenrod,
            "success" => Brushes.SeaGreen,
            _ => Brushes.SeaGreen,
        };
        ToastBorder.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    public async Task ToggleAccelerationFromTrayAsync()
    {
        if (_busyLocal) return;
        if (_core.State.Hosts.Applied)
            await RunActionAsync(() => _core.HostsRemoveAsync(), "停止加速失败");
        else
            await RunActionAsync(() => _core.AccelerateAsync(), "加速失败");
    }

    // ------------------------------------------------------------------ refresh

    private void RefreshAll()
    {
        try
        {
            var st = _core.State;
            RefreshSettingsMeta(st);
            RefreshRoutes(st);
            RefreshHostsBackups(st);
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
                rows.Add(new RouteVm
                {
                    Domain = d.Domain,
                    Source = !string.IsNullOrWhiteSpace(d.Source) ? d.Source : (d.Ok ? "已验证" : d.Error),
                    Ip = d.Ok ? d.Ip : "—",
                    LatencyText = d.Ok ? $"{d.LatencyMs} ms" : "失败",
                    StatusText = d.Ok ? (d.TlsOnly ? "仅 TLS" : "可用") : "不可用",
                });
            }
            RoutesList.ItemsSource = rows;
            RoutesEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            RoutesMeta.Text = $"用时 {scan.DurationMs / 1000.0:0.0} 秒 · 更新于 {FormatLocalTime(scan.At)}";
            RoutesBadgeText.Text = $"{ok.Count} / {scan.Domains.Count} 可用";
            HeroOk.Text = $"{ok.Count} / {scan.Domains.Count}";
            HeroFastest.Text = ok.Count > 0 ? $"最快 {ok.Min(d => d.LatencyMs)} ms" : "最快 -- ms";
        }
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

    private void RefreshLive()
    {
        AppState st;
        try { st = _core.State; } catch { return; }
        RefreshSettingsMeta(st);

        var hosts = st.Hosts;
        var applied = hosts.Applied;
        var busy = _busyLocal || st.Busy.Scanning || st.Busy.Accelerating;

        // Top status.
        if (applied)
        {
            TopStatusText.Text = "加速中";
            TopStatusDot.Fill = Brushes.SeaGreen;
        }
        else if (busy)
        {
            TopStatusText.Text = st.Busy.Scanning ? "测速中…" : "加速中…";
            TopStatusDot.Fill = Brushes.DarkGoldenrod;
        }
        else
        {
            TopStatusText.Text = "未加速";
            TopStatusDot.Fill = Brushes.Gray;
        }

        // Hero buttons and metrics.
        BtnAccelerate.Visibility = applied ? Visibility.Collapsed : Visibility.Visible;
        BtnStop.Visibility = applied ? Visibility.Visible : Visibility.Collapsed;
        BtnAccelerate.IsEnabled = !busy;
        BtnStop.IsEnabled = !busy;
        BtnRescan.IsEnabled = !busy;
        BtnAccelerate.Content = st.Busy.Accelerating ? "正在加速…" : "一键加速";
        BtnRescan.Content = st.Busy.Scanning ? "正在测速…" : "重新测速";
        HeroHosts.Text = applied ? "已生效" : "未写入";
        HeroHostsMeta.Text = applied ? $"{hosts.Entries} 条记录" : "写入后浏览器生效";
        HeroUpdated.Text = st.Scan != null ? FormatLocalTime(st.Scan.At) : "尚未测速";
        HeroDesc.Text = applied
            ? $"Hosts 已写入 {hosts.Entries} 条优选 IP；浏览器与系统应用直接生效，停止加速会移除标记区块。"
            : "优选 GitHub 线路并写入系统 Hosts；仅替换 GitHubGreen 标记区块，修改前自动备份。";

        // Hosts card.
        HostsPath.Text = hosts.Path;
        BtnHostsToggle.IsEnabled = !busy;
        BtnHostsRemove.IsEnabled = !busy;
        BtnHostsRestore.IsEnabled = !busy;
        if (applied)
        {
            HostsDot.Fill = Brushes.SeaGreen;
            HostsStatus.Text = "已写入 Hosts";
            HostsBadgeText.Text = $"{hosts.Entries} 条";
            BtnHostsToggle.Content = "更新 Hosts";
            BtnHostsRemove.Visibility = Visibility.Visible;
            var when = hosts.AppliedAt > 0 ? FormatLocalTime(hosts.AppliedAt) : "未知时间";
            HostsMeta.Text = $"{hosts.Entries} 条记录 · 更新于 {when}{(hosts.NeedsElevation ? " · 写入需管理员授权" : "")}";
        }
        else
        {
            HostsDot.Fill = Brushes.Gray;
            HostsStatus.Text = "未写入";
            HostsBadgeText.Text = "可选";
            BtnHostsToggle.Content = "写入 Hosts";
            BtnHostsRemove.Visibility = Visibility.Collapsed;
            HostsMeta.Text = hosts.NeedsElevation
                ? "当前非管理员权限；写入时会弹出 UAC 授权，仅改标记区块并自动备份。"
                : "仅替换 # GitHubGreen Start/End 区块，外部内容逐字节保留，自动备份（最多 30 份）。";
        }

        RefreshUpdateControls(st, busy);
    }

    private void RefreshUpdateControls(AppState st, bool busy)
    {
        var u = st.Update;
        var openVisible = Visibility.Collapsed;
        var checkEnabled = !_updateBusy && !busy && u.State != "checking";
        string text;
        switch (u.State)
        {
            case "checking":
                text = $"正在检查更新… 当前版本 v{u.CurrentVersion}";
                break;
            case "available":
                var url = UpdateService.GetDownloadUrl(u) ?? "";
                text = $"发现新版本 v{u.LatestVersion}（当前 v{u.CurrentVersion}）{(!string.IsNullOrEmpty(u.Notes) ? " · " + FirstLine(u.Notes) : "")}";
                if (!string.IsNullOrEmpty(url))
                {
                    text += $"\n下载地址：{url}\n请手动下载并解压覆盖当前程序，重启后生效。";
                    openVisible = Visibility.Visible;
                }
                else
                {
                    text += "\n未找到可用的下载地址，请打开 Release 页面手动下载。";
                }
                break;
            case "upToDate":
                text = $"当前已是最新版本 v{u.CurrentVersion}。";
                break;
            case "error":
                text = string.IsNullOrWhiteSpace(u.Error) ? "检查更新失败，请稍后重试。" : u.Error;
                break;
            default:
                text = $"通过 GitHub Release 提供 Windows 更新下载地址 · 当前版本 v{u.CurrentVersion}";
                break;
        }
        if (_updateBusy && u.State != "checking") checkEnabled = false;
        UpdateText.Text = text;
        BtnCheckUpdate.Visibility = Visibility.Visible;
        BtnCheckUpdate.IsEnabled = checkEnabled;
        BtnOpenDownload.Visibility = openVisible;
        BtnOpenDownload.IsEnabled = !busy && !_updateBusy;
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

    // ------------------------------------------------------------------ events

    private async void BtnAccelerate_Click(object sender, RoutedEventArgs e)
    {
        await RunActionAsync(() => _core.AccelerateAsync(), "加速失败");
    }

    private async void BtnStop_Click(object sender, RoutedEventArgs e)
    {
        await RunActionAsync(() => _core.HostsRemoveAsync(), "停止加速失败");
    }

    private async void BtnRescan_Click(object sender, RoutedEventArgs e)
    {
        await RunActionAsync(() => _core.ScanAsync(), "测速失败");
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
            else if (u.HasUpdate) ShowToast("发现新版本", $"v{u.LatestVersion} 已发布，点击「打开下载页」前往下载并手动解压覆盖。", "success");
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

    private void BtnOpenDownload_Click(object sender, RoutedEventArgs e)
    {
        var url = UpdateService.GetDownloadUrl(_core.State.Update);
        if (string.IsNullOrEmpty(url))
        {
            ShowToast("没有下载地址", "请先点击「检查更新」获取最新版本下载地址。", "error");
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            ShowToast("已打开下载页面", "请在浏览器中手动下载并解压覆盖当前程序，然后重启 GitHubGreen。", "success");
        }
        catch (Exception ex)
        {
            try { Clipboard.SetText(url); } catch { }
            ShowToast("打开浏览器失败", "下载地址已复制到剪贴板：" + url + "（" + ex.Message + "）", "error");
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

public sealed class RouteVm
{
    public string Domain { get; set; } = "";
    public string Source { get; set; } = "";
    public string Ip { get; set; } = "";
    public string LatencyText { get; set; } = "";
    public string StatusText { get; set; } = "";
}

public sealed class BackupVm
{
    public string Name { get; set; } = "";
    public string Display { get; set; } = "";
    public override string ToString() => Display;
}

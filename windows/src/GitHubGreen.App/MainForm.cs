using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using GitHubGreen.Core;
using Timer = System.Windows.Forms.Timer;

namespace GitHubGreen.App;

public sealed class MainForm : Form
{
    private readonly AppCore _core;
    private readonly Timer _liveTimer;
    private readonly Timer _noticeTimer;
    private readonly Timer _updateCheckTimer;
    private readonly bool _autoCheckUpdate;
    private readonly List<BackupVm> _backupVms = new();

    private readonly PageHeader _header = new();
    private readonly ScrollHost _scrollMain = new();
    private readonly StatusBar _statusBar = new();

    // Main page.
    private readonly PillBadge _modeBadge = new();
    private readonly Label _statusHeadline = new();
    private readonly WrappedLabel _heroDesc = new();
    private readonly PillButton _btnToggle = new();
    private readonly PillButton _btnSecondary = new();
    private readonly MetricTile _metricRoutes = new();
    private readonly MetricTile _metricHosts = new();
    private readonly MetricTile _metricTime = new();

    // Hosts details.
    private readonly PillBadge _hostsBadge = new();
    private readonly RoundedTextField _hostsPath = new();
    private readonly WrappedLabel _hostsMeta = new();
    private readonly LayoutPanel _hostsBackupRow = new();
    private readonly ThemedDropDown _hostsBackupDrop = new();
    private readonly PillButton _btnHostsRestore = new();
    private readonly WrappedLabel _hostsNote = new();

    // Routes.
    private readonly PillBadge _routesBadge = new();
    private readonly RouteListView _routesList = new();

    // Settings page.
    private readonly PillBadge _updateBadge = new();
    private readonly WrappedLabel _updateText = new();
    private readonly StackPanel _updateProgressRow = new();
    private readonly SlimProgress _updateProgress = new();
    private readonly Label _updateProgressLabel = new();
    private readonly TransparentFlow _updateButtonsRow = new();
    private readonly PillButton _btnCheckUpdate = new();
    private readonly PillButton _btnDownloadUpdate = new();
    private readonly PillButton _btnOpenDownload = new();
    private readonly PillBadge _portableBadge = new();
    private readonly RoundedTextField _dataPath = new();
    private readonly PillButton _btnOpenData = new();
    private readonly PillButton _btnQuit = new();

    private bool _busyLocal;
    private bool _autoUpdateStarted;
    private bool _updateBusy;
    private bool _downloading;
    private long _lastScanAt = -1;
    private string _lastBackupSignature = "";
    private string _selectedBackup = "";
    private long _downloadDone;
    private long _downloadTotal;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private static void ApplyDarkTitleBar(IntPtr handle)
    {
        try
        {
            int enabled = 1;
            // DWMWA_USE_IMMERSIVE_DARK_MODE (20 on Win10 2004+/Win11, 19 on older builds).
            if (DwmSetWindowAttribute(handle, 20, ref enabled, sizeof(int)) != 0)
                DwmSetWindowAttribute(handle, 19, ref enabled, sizeof(int));
        }
        catch { }
    }

    public MainForm(AppCore core, bool autoCheckUpdate = true)
    {
        _core = core;
        _autoCheckUpdate = autoCheckUpdate;

        Text = "GitHubGreen";
        Width = 900;
        Height = 740;
        MinimumSize = new Size(760, 600);
        StartPosition = FormStartPosition.CenterScreen;
        Font = AppFonts.Base;
        BackColor = Theme.Bg;
        DoubleBuffered = true;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

        BuildUi();
        // Scale the whole layout after all controls exist so WinForms scales
        // every explicit size/margin/padding together with the DPI.
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;

        _core.Notified += OnCoreNotified;
        _hostsBackupDrop.SelectedValueChanged += (_, _) =>
        {
            if (_hostsBackupDrop.SelectedValue is BackupVm vm) _selectedBackup = vm.Name;
        };

        _liveTimer = new Timer { Interval = 1000 };
        _liveTimer.Tick += (_, _) => RefreshLive();
        _noticeTimer = new Timer { Interval = 6000 };
        _noticeTimer.Tick += (_, _) =>
        {
            _noticeTimer.Stop();
            _statusBar.SetMessage("就绪", BadgeTone.Neutral);
        };
        _updateCheckTimer = new Timer { Interval = 6 * 60 * 60 * 1000 };
        _updateCheckTimer.Tick += async (_, _) => await AutoCheckUpdateAsync(manual: false);

        RefreshAll();
        Load += (_, _) =>
        {
            _liveTimer.Start();
            RefreshAll();
        };
        FormClosed += (_, _) =>
        {
            _liveTimer.Stop();
            _noticeTimer.Stop();
            _updateCheckTimer.Stop();
            _core.Notified -= OnCoreNotified;
        };
    }

    public void ShowFromExternal()
    {
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        if (!Visible) Show();
        Activate();
        BringToFront();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyDarkTitleBar(Handle);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        FitToWorkingArea();
        if (_autoCheckUpdate && !_autoUpdateStarted)
        {
            _autoUpdateStarted = true;
            _updateCheckTimer.Start();
            _ = AutoCheckUpdateAsync(manual: false);
        }
    }

    private void FitToWorkingArea()
    {
        var work = Screen.FromControl(this).WorkingArea;
        int width = Math.Min(Width, work.Width);
        int height = Math.Min(Height, work.Height);
        if (width == Width && height == Height && work.Contains(Bounds)) return;
        var min = MinimumSize;
        MinimumSize = new Size(Math.Min(min.Width, width), Math.Min(min.Height, height));
        var target = new Rectangle(
            work.Left + Math.Max(0, (work.Width - width) / 2),
            work.Top + Math.Max(0, (work.Height - height) / 2),
            width,
            height);
        Bounds = target;
    }

    private void OnCoreNotified(string title, string message, string type)
    {
        if (IsDisposed) return;
        void Show() => ShowNotice(title, message, type);
        if (InvokeRequired)
        {
            try { BeginInvoke(new Action(Show)); } catch { }
        }
        else Show();
    }

    private void ShowNotice(string title, string message, string type)
    {
        var text = string.IsNullOrWhiteSpace(message) ? title : $"{title}：{message}";
        var tone = type switch
        {
            "error" => BadgeTone.Danger,
            "warn" => BadgeTone.Warn,
            "success" => BadgeTone.Success,
            _ => BadgeTone.Info,
        };
        _statusBar.SetMessage(text, tone);
        _noticeTimer.Stop();
        _noticeTimer.Start();
    }

    // ------------------------------------------------------------------ layout helpers

    private static Label MakeLabel(string text, Font font, Color color, bool autoSize = true)
    {
        return new Label
        {
            Text = text,
            AutoSize = autoSize,
            Font = font,
            ForeColor = color,
            BackColor = Color.Transparent,
            UseMnemonic = false,
            Margin = new Padding(0),
        };
    }

    private static WrappedLabel MakeWrapped(string text, Font font, Color color)
    {
        return new WrappedLabel
        {
            Text = text,
            Font = font,
            ForeColor = color,
            Dock = DockStyle.Top,
            Margin = new Padding(0),
        };
    }

    private static LayoutPanel MakeCardHeader(string title, Control right)
    {
        var row = new LayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 2,
            RowCount = 1,
        };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var label = MakeLabel(title, AppFonts.CardTitle, Theme.Text);
        label.Anchor = AnchorStyles.Left;
        label.Margin = new Padding(0, 0, 8, 0);
        right.Anchor = AnchorStyles.Right;
        right.Margin = new Padding(0);
        row.Controls.Add(label, 0, 0);
        row.Controls.Add(right, 1, 0);
        return row;
    }

    private static PillButton MakeButton(string text, ButtonKind kind, IconKind icon, int width, int height = 38)
    {
        return new PillButton
        {
            Text = text,
            Kind = kind,
            IconKind = icon,
            Width = width,
            Height = height,
            Margin = new Padding(0, 0, 8, 0),
            AccessibleName = text,
        };
    }

    private static TransparentFlow MakeButtonRow(params Control[] controls)
    {
        var row = new TransparentFlow { Dock = DockStyle.Top };
        for (int i = 0; i < controls.Length; i++)
        {
            controls[i].Margin = new Padding(0, 0, i == controls.Length - 1 ? 0 : 8, 0);
            row.Controls.Add(controls[i]);
        }
        return row;
    }

    private static void SetButtonText(PillButton button, string text)
    {
        if (button.Text != text) button.Text = text;
        button.AccessibleName = text;
    }

    private static void SetPill(PillBadge badge, string text, BadgeTone tone, bool dot = true)
    {
        if (badge.SetBadge(text, tone, dot)) badge.Parent?.PerformLayout();
    }

    private static void SetTextSafe(Control control, string text)
    {
        if (!string.Equals(control.Text, text, StringComparison.Ordinal)) control.Text = text;
    }

    private void BuildUi()
    {
        // Header (single-page layout, no sidebar/tabs).
        _header.Dock = DockStyle.Top;
        _header.SetPage("一键加速", "优选线路并写入系统 Hosts · 自动检查更新");

        var mainStack = new StackPanel
        {
            BackColor = Theme.Bg,
            Dock = DockStyle.None,
            AutoSize = true,
        };

        var hero = new CardPanel { Padding = new Padding(22, 20, 22, 20) };
        _modeBadge.SetBadge("HOSTS 模式", BadgeTone.Success, true);
        _modeBadge.Anchor = AnchorStyles.Left;
        _statusHeadline.Text = "尚未开启 Hosts 加速";
        _statusHeadline.Font = AppFonts.Headline;
        _statusHeadline.ForeColor = Theme.Text;
        _statusHeadline.BackColor = Color.Transparent;
        _statusHeadline.AutoSize = true;
        _statusHeadline.UseMnemonic = false;
        _statusHeadline.Margin = new Padding(0);
        _heroDesc.Text = "点击「一键加速」自动测速并写入系统 Hosts。";
        _heroDesc.Font = AppFonts.Base;
        _heroDesc.ForeColor = Theme.Text2;
        _heroDesc.Dock = DockStyle.Top;
        _heroDesc.Margin = new Padding(0);

        _btnToggle.Text = "一键加速";
        _btnToggle.Kind = ButtonKind.Primary;
        _btnToggle.IconKind = IconKind.Bolt;
        _btnToggle.Width = 138;
        _btnToggle.Height = 40;
        _btnToggle.TabIndex = 2;
        _btnToggle.AccessibleName = "一键加速";
        _btnToggle.Click += BtnToggle_Click;
        _btnSecondary.Text = "仅测速";
        _btnSecondary.Kind = ButtonKind.Secondary;
        _btnSecondary.IconKind = IconKind.Refresh;
        _btnSecondary.Width = 112;
        _btnSecondary.Height = 40;
        _btnSecondary.TabIndex = 3;
        _btnSecondary.AccessibleName = "仅测速";
        _btnSecondary.Click += BtnSecondary_Click;

        var metrics = new LayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 3,
            RowCount = 1,
        };
        metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
        metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
        metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.34f));
        metrics.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _metricRoutes.Dock = DockStyle.Top;
        _metricRoutes.Margin = new Padding(0, 0, 8, 0);
        _metricRoutes.SetContent("可用线路", "0 / 0", "最快 -- ms");
        _metricHosts.Dock = DockStyle.Top;
        _metricHosts.Margin = new Padding(0, 0, 8, 0);
        _metricHosts.SetContent("Hosts 状态", "未写入", "—");
        _metricTime.Dock = DockStyle.Top;
        _metricTime.Margin = new Padding(0);
        _metricTime.SetContent("最近测速", "尚未测速", "耗时 --");
        metrics.Controls.Add(_metricRoutes, 0, 0);
        metrics.Controls.Add(_metricHosts, 1, 0);
        metrics.Controls.Add(_metricTime, 2, 0);

        hero.AddRow(_modeBadge, 8);
        hero.AddRow(_statusHeadline, 4);
        hero.AddRow(_heroDesc, 12);
        hero.AddRow(MakeButtonRow(_btnToggle, _btnSecondary), 14);
        hero.AddLastRow(metrics);
        mainStack.Add(hero, 12);

        // Hosts card.
        var hostsCard = new CardPanel();
        _hostsBadge.SetBadge("未写入", BadgeTone.Neutral, true);
        hostsCard.AddRow(MakeCardHeader("Hosts 详情与备份", _hostsBadge), 12);

        var pathRow = new LayoutPanel { Dock = DockStyle.Top, ColumnCount = 2, RowCount = 1 };
        pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        pathRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _hostsPath.Dock = DockStyle.Fill;
        _hostsPath.Height = 34;
        _hostsPath.Margin = new Padding(0, 0, 8, 0);
        _hostsPath.Box.AccessibleName = "Hosts 路径";
        var copyPathButton = MakeButton("复制路径", ButtonKind.Ghost, IconKind.Copy, 104, 34);
        copyPathButton.Margin = new Padding(0);
        copyPathButton.TabIndex = 4;
        copyPathButton.Click += BtnCopyHostsPath_Click;
        pathRow.Controls.Add(_hostsPath, 0, 0);
        pathRow.Controls.Add(copyPathButton, 1, 0);
        hostsCard.AddRow(pathRow, 8);

        _hostsMeta.Text = "写入后生效";
        _hostsMeta.Font = AppFonts.Small;
        _hostsMeta.ForeColor = Theme.Muted;
        _hostsMeta.Dock = DockStyle.Top;
        _hostsMeta.Margin = new Padding(0);
        hostsCard.AddRow(_hostsMeta, 8);

        _hostsBackupRow.Dock = DockStyle.Top;
        _hostsBackupRow.ColumnCount = 3;
        _hostsBackupRow.RowCount = 1;
        _hostsBackupRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _hostsBackupRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _hostsBackupRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _hostsBackupRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _hostsBackupRow.Visible = false;
        var backupLabel = MakeLabel("恢复历史备份", AppFonts.Small, Theme.Muted);
        backupLabel.Anchor = AnchorStyles.Left;
        backupLabel.Margin = new Padding(0, 0, 8, 0);
        _hostsBackupDrop.Width = 260;
        _hostsBackupDrop.Height = 34;
        _hostsBackupDrop.Anchor = AnchorStyles.Left;
        _hostsBackupDrop.Margin = new Padding(0, 0, 8, 0);
        _hostsBackupDrop.AccessibleName = "选择历史备份";
        _hostsBackupDrop.TabIndex = 5;
        _btnHostsRestore.Text = "恢复";
        _btnHostsRestore.Kind = ButtonKind.Secondary;
        _btnHostsRestore.IconKind = IconKind.None;
        _btnHostsRestore.Width = 76;
        _btnHostsRestore.Height = 34;
        _btnHostsRestore.Margin = new Padding(0);
        _btnHostsRestore.AccessibleName = "恢复 Hosts 备份";
        _btnHostsRestore.TabIndex = 6;
        _btnHostsRestore.Click += BtnHostsRestore_Click;
        _hostsBackupRow.Controls.Add(backupLabel, 0, 0);
        _hostsBackupRow.Controls.Add(_hostsBackupDrop, 1, 0);
        _hostsBackupRow.Controls.Add(_btnHostsRestore, 2, 0);
        hostsCard.AddRow(_hostsBackupRow, 10);

        _hostsNote.Text = "仅替换 # GitHubGreen Start/End 标记区块；不启动代理、不修改 Git；修改前自动备份（最多 30 份）。";
        _hostsNote.Font = AppFonts.Small;
        _hostsNote.ForeColor = Theme.Faint;
        _hostsNote.Dock = DockStyle.Top;
        hostsCard.AddLastRow(_hostsNote);
        mainStack.Add(hostsCard, 12);

        // Routes card.
        var routesCard = new CardPanel();
        _routesBadge.SetBadge("未测速", BadgeTone.Neutral, true);
        routesCard.AddRow(MakeCardHeader("优选线路", _routesBadge), 10);
        _routesList.Dock = DockStyle.Top;
        _routesList.Height = 304;
        _routesList.Margin = new Padding(0);
        _routesList.TabIndex = 7;
        routesCard.AddRow(_routesList, 10);
        var routesHint = MakeWrapped("延迟为 TLS 握手耗时，结果经证书与 HTTPS 校验；列表支持滚轮与键盘滚动。", AppFonts.Small, Theme.Faint);
        routesCard.AddLastRow(routesHint);
        mainStack.Add(routesCard, 12);

        var updateCard = new CardPanel();
        _updateBadge.SetBadge("未检查", BadgeTone.Neutral, true);
        updateCard.AddRow(MakeCardHeader("软件更新", _updateBadge), 10);
        _updateText.Text = "自动检查更新；同意后自动下载新版 exe 到当前目录。";
        _updateText.Font = AppFonts.Base;
        _updateText.ForeColor = Theme.Text2;
        _updateText.Dock = DockStyle.Top;
        _updateText.Margin = new Padding(0);
        updateCard.AddRow(_updateText, 10);

        _updateProgressRow.Dock = DockStyle.Top;
        _updateProgressRow.Visible = false;
        _updateProgress.Dock = DockStyle.Top;
        _updateProgress.Height = 8;
        _updateProgress.Value = 0;
        _updateProgressRow.Add(_updateProgress, 0);
        _updateProgressLabel.Text = "正在下载…";
        _updateProgressLabel.Font = AppFonts.Small;
        _updateProgressLabel.ForeColor = Theme.Muted;
        _updateProgressLabel.BackColor = Color.Transparent;
        _updateProgressLabel.AutoSize = true;
        _updateProgressLabel.UseMnemonic = false;
        _updateProgressRow.Add(_updateProgressLabel, 0);
        _updateProgressLabel.Margin = new Padding(0, 6, 0, 0);
        updateCard.AddRow(_updateProgressRow, 8);

        _btnCheckUpdate.Text = "检查更新";
        _btnCheckUpdate.Kind = ButtonKind.Secondary;
        _btnCheckUpdate.IconKind = IconKind.Refresh;
        _btnCheckUpdate.Width = 112;
        _btnCheckUpdate.Height = 38;
        _btnCheckUpdate.AccessibleName = "检查更新";
        _btnCheckUpdate.TabIndex = 2;
        _btnCheckUpdate.Click += BtnCheckUpdate_Click;
        _btnDownloadUpdate.Text = "下载新版 exe";
        _btnDownloadUpdate.Kind = ButtonKind.Primary;
        _btnDownloadUpdate.IconKind = IconKind.Download;
        _btnDownloadUpdate.Width = 156;
        _btnDownloadUpdate.Height = 38;
        _btnDownloadUpdate.Visible = false;
        _btnDownloadUpdate.AccessibleName = "下载新版 exe";
        _btnDownloadUpdate.TabIndex = 3;
        _btnDownloadUpdate.Click += BtnDownloadUpdate_Click;
        _btnOpenDownload.Text = "打开下载页";
        _btnOpenDownload.Kind = ButtonKind.Ghost;
        _btnOpenDownload.IconKind = IconKind.External;
        _btnOpenDownload.Width = 120;
        _btnOpenDownload.Height = 38;
        _btnOpenDownload.Visible = false;
        _btnOpenDownload.AccessibleName = "打开下载页";
        _btnOpenDownload.TabIndex = 4;
        _btnOpenDownload.Click += BtnOpenDownload_Click;
        _updateButtonsRow.Dock = DockStyle.Top;
        foreach (var btn in new[] { _btnCheckUpdate, _btnDownloadUpdate, _btnOpenDownload })
        {
            btn.Margin = new Padding(0, 0, 8, 0);
            _updateButtonsRow.Controls.Add(btn);
        }
        updateCard.AddRow(_updateButtonsRow, 10);
        var updateNote = MakeWrapped("检测到新版本会先询问；同意后自动下载独立 exe 到当前目录（不下载 zip），下载完成后运行新版本 exe 即可。", AppFonts.Small, Theme.Faint);
        updateCard.AddLastRow(updateNote);
        mainStack.Add(updateCard, 12);

        var dataCard = new CardPanel();
        _portableBadge.SetBadge("绿色便携", BadgeTone.Success, false);
        dataCard.AddRow(MakeCardHeader("数据与程序", _portableBadge), 10);
        var dataBody = new StackPanel { Dock = DockStyle.Top };
        var dataLabel = MakeLabel("数据目录", AppFonts.Small, Theme.Muted);
        dataBody.Add(dataLabel, 6);
        _dataPath.Dock = DockStyle.Top;
        _dataPath.Height = 34;
        _dataPath.Box.AccessibleName = "数据目录";
        dataBody.Add(_dataPath, 12);
        _btnOpenData.Text = "打开数据目录";
        _btnOpenData.Kind = ButtonKind.Ghost;
        _btnOpenData.IconKind = IconKind.Folder;
        _btnOpenData.Width = 136;
        _btnOpenData.Height = 38;
        _btnOpenData.AccessibleName = "打开数据目录";
        _btnOpenData.TabIndex = 5;
        _btnOpenData.Click += BtnOpenData_Click;
        _btnQuit.Text = "退出程序";
        _btnQuit.Kind = ButtonKind.Ghost;
        _btnQuit.IconKind = IconKind.None;
        _btnQuit.Width = 96;
        _btnQuit.Height = 38;
        _btnQuit.AccessibleName = "退出程序";
        _btnQuit.TabIndex = 6;
        _btnQuit.Click += BtnQuit_Click;
        dataBody.Add(MakeButtonRow(_btnOpenData, _btnQuit), 0);
        dataCard.AddLastRow(dataBody);
        mainStack.Add(dataCard, 0);
        _scrollMain.SetContent(mainStack);

        // Status bar.
        _statusBar.Dock = DockStyle.Bottom;
        _statusBar.SetMessage("就绪", BadgeTone.Neutral);
        _statusBar.SetFooter("关闭窗口即退出 · 不驻留托盘");

        _scrollMain.Dock = DockStyle.Fill;
        Controls.Add(_scrollMain);
        Controls.Add(_header);
        Controls.Add(_statusBar);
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
            _scrollMain.RelayoutContent();
        }
        catch (Exception ex)
        {
            ShowNotice("刷新界面失败", ex.Message, "error");
        }
    }

    private void RefreshSettingsMeta(AppState st)
    {
        var arch = st.Platform.Arch == "amd64" ? "Windows x64" : $"Windows {st.Platform.Arch}";
        _statusBar.SetFooter($"v{st.Version} · {arch} · 关闭窗口即退出 · 不驻留托盘");
        SetPill(_portableBadge, st.Platform.Portable ? "绿色便携" : "用户目录", st.Platform.Portable ? BadgeTone.Success : BadgeTone.Neutral, false);
        if (_dataPath.Box.Text != st.Platform.DataDir) _dataPath.Box.Text = st.Platform.DataDir;
    }

    private void RefreshRoutes(AppState st)
    {
        var scan = st.Scan;
        if (scan == null)
        {
            if (_lastScanAt == -1) return;
            _routesList.SetResults(null);
            SetPill(_routesBadge, "未测速", BadgeTone.Neutral, true);
            _metricRoutes.SetContent("可用线路", "0 / 0", "最快 -- ms");
            _metricTime.SetContent("最近测速", "尚未测速", "耗时 --");
            _lastScanAt = -1;
            return;
        }
        if (scan.At == _lastScanAt) return;
        _lastScanAt = scan.At;
        var ok = scan.Domains.Where(d => d.Ok).ToList();
        _routesList.SetResults(scan);
        var tone = ok.Count == 0 ? BadgeTone.Danger : (ok.Count == scan.Domains.Count ? BadgeTone.Success : BadgeTone.Warn);
        SetPill(_routesBadge, $"{ok.Count} / {scan.Domains.Count} 可用", tone, true);
        _metricRoutes.SetContent("可用线路", $"{ok.Count} / {scan.Domains.Count}", ok.Count > 0 ? $"最快 {ok.Min(d => d.LatencyMs)} ms" : "无可用线路");
        _metricTime.SetContent("最近测速", FormatClock(scan.At), $"{FormatDate(scan.At)} · 耗时 {scan.DurationMs / 1000.0:0.0} 秒");
    }

    private void RefreshHostsBackups(AppState st)
    {
        var sig = string.Join("|", st.Hosts.Backups.Select(b => $"{b.Name}:{b.ModTime}:{b.Size}"));
        if (sig == _lastBackupSignature) return;
        _lastBackupSignature = sig;
        _backupVms.Clear();
        var items = new List<DropdownItem>();
        foreach (var b in st.Hosts.Backups)
        {
            var vm = new BackupVm { Name = b.Name, Display = $"{HostsService.FormatBackupName(b.Name)} · {FormatBytes(b.Size)}" };
            _backupVms.Add(vm);
            items.Add(new DropdownItem { Value = vm, Text = vm.Display });
        }
        var selected = _backupVms.FirstOrDefault(b => b.Name == _selectedBackup) ?? _backupVms.FirstOrDefault();
        if (selected != null) _selectedBackup = selected.Name;
        _hostsBackupDrop.SetItems(items, selected);
        _hostsBackupRow.Visible = _backupVms.Count > 0;
        _hostsBackupRow.Parent?.PerformLayout();
    }

    private void RefreshLive()
    {
        AppState st;
        try { st = _core.State; } catch { return; }
        RefreshSettingsMeta(st);

        var hosts = st.Hosts;
        var applied = hosts.Applied;
        var busy = _busyLocal || st.Busy.Scanning || st.Busy.Accelerating;

        if (applied)
            _header.SetStatus("加速中", BadgeTone.Success, true);
        else if (busy)
            _header.SetStatus(st.Busy.Scanning ? "正在测速…" : "正在加速…", BadgeTone.Warn, true);
        else
            _header.SetStatus("未加速", BadgeTone.Neutral, true);

        if (applied)
        {
            _btnToggle.Kind = ButtonKind.Danger;
            _btnToggle.IconKind = IconKind.Stop;
            SetButtonText(_btnToggle, "停止加速");
        }
        else
        {
            _btnToggle.Kind = ButtonKind.Primary;
            _btnToggle.IconKind = IconKind.Bolt;
            SetButtonText(_btnToggle, st.Busy.Accelerating ? "正在加速…" : "一键加速");
        }
        _btnToggle.Enabled = !busy;
        _btnSecondary.Kind = ButtonKind.Secondary;
        _btnSecondary.IconKind = IconKind.Refresh;
        SetButtonText(_btnSecondary, st.Busy.Scanning ? "正在测速…" : (applied ? "更新 Hosts" : "仅测速"));
        _btnSecondary.Enabled = !busy;

        bool working = st.Busy.Scanning || st.Busy.Accelerating;
        SetTextSafe(_statusHeadline, working
            ? (st.Busy.Accelerating ? "正在加速 Hosts…" : "正在测速…")
            : (applied ? "Hosts 加速已开启" : "尚未开启 Hosts 加速"));
        SetTextSafe(_heroDesc, working
            ? "正在测速并优选线路，请稍候…"
            : applied
                ? "已写入系统 Hosts，浏览器与系统应用直接生效。"
                : "点击「一键加速」自动测速并写入系统 Hosts。");
        _metricHosts.SetContent("Hosts 状态", applied ? "已生效" : "未写入", applied ? $"{hosts.Entries} 条记录" : "—", applied ? Theme.Accent3 : Theme.Text);

        SetTextSafe(_hostsPath.Box, hosts.Path);
        _btnHostsRestore.Enabled = !busy;
        if (applied)
        {
            SetPill(_hostsBadge, "已写入", BadgeTone.Success, true);
            var when = hosts.AppliedAt > 0 ? FormatLocalTime(hosts.AppliedAt) : "未知时间";
            if (_hostsMeta.Text != "更新于 " + when) _hostsMeta.Text = "更新于 " + when;
        }
        else
        {
            SetPill(_hostsBadge, "未写入", BadgeTone.Neutral, true);
            SetTextSafe(_hostsMeta, hosts.NeedsElevation ? "写入时需要管理员授权（UAC）" : "写入后生效");
        }

        RefreshUpdateControls(st, busy);
    }

    private void RefreshUpdateControls(AppState st, bool busy)
    {
        var u = st.Update;
        var url = UpdateService.GetDownloadUrl(u) ?? "";
        var hasUrl = u.State == "available" && !string.IsNullOrEmpty(url);
        string text;
        string badgeText;
        BadgeTone badgeTone;
        switch (u.State)
        {
            case "checking":
                text = "正在检查更新…";
                badgeText = "检查中…";
                badgeTone = BadgeTone.Info;
                break;
            case "available":
                var lines = new List<string> { $"发现新版本 v{u.LatestVersion}（当前 v{u.CurrentVersion}）" };
                if (!string.IsNullOrWhiteSpace(u.Notes)) lines.Add(FirstLine(u.Notes));
                if (hasUrl)
                {
                    if (!string.IsNullOrEmpty(u.DownloadedPath))
                        lines.Add("已下载到：" + u.DownloadedPath);
                    else
                        lines.Add("同意后自动下载新版 exe 到当前目录（仅 exe，不下载 zip）。");
                }
                else
                {
                    lines.Add("未找到可用的 exe 下载地址，请打开 Release 页面手动下载。");
                }
                text = string.Join("\n", lines);
                badgeText = $"可更新 v{u.LatestVersion}";
                badgeTone = BadgeTone.Success;
                break;
            case "upToDate":
                text = $"当前版本 v{u.CurrentVersion} 已是最新。";
                badgeText = "已是最新";
                badgeTone = BadgeTone.Success;
                break;
            case "error":
                text = string.IsNullOrWhiteSpace(u.Error) ? "检查更新失败，请稍后重试。" : u.Error;
                badgeText = "检查失败";
                badgeTone = BadgeTone.Danger;
                break;
            default:
                text = "自动检查更新；同意后自动下载新版 exe 到当前目录。";
                badgeText = "未检查";
                badgeTone = BadgeTone.Neutral;
                break;
        }

        SetPill(_updateBadge, badgeText, badgeTone, true);
        if (_updateText.Text != text) _updateText.Text = text;

        var checkEnabled = !_updateBusy && !busy && u.State != "checking";
        if (!_btnCheckUpdate.Visible) _btnCheckUpdate.Visible = true;
        _btnCheckUpdate.Enabled = checkEnabled;
        bool buttonsChanged = false;
        if (_btnDownloadUpdate.Visible != hasUrl) { _btnDownloadUpdate.Visible = hasUrl; buttonsChanged = true; }
        _btnDownloadUpdate.Enabled = hasUrl && !busy && !_updateBusy;
        SetButtonText(_btnDownloadUpdate, _downloading ? "正在下载…" : (hasUrl && !string.IsNullOrEmpty(u.DownloadedPath) ? "重新下载 exe" : "下载新版 exe"));
        if (_btnOpenDownload.Visible != hasUrl) { _btnOpenDownload.Visible = hasUrl; buttonsChanged = true; }
        _btnOpenDownload.Enabled = hasUrl && !busy && !_updateBusy;
        if (buttonsChanged) _updateButtonsRow.PerformLayout();

        if (_updateProgressRow.Visible != _downloading)
        {
            _updateProgressRow.Visible = _downloading;
            _updateProgressRow.Parent?.PerformLayout();
        }
        if (_downloading)
        {
            int pct = _downloadTotal > 0 ? (int)Math.Min(100, _downloadDone * 100 / _downloadTotal) : 0;
            _updateProgress.Indeterminate = _downloadTotal <= 0;
            _updateProgress.Value = pct;
            _updateProgressLabel.Text = _downloadTotal > 0
                ? $"{pct}% · {FormatBytes(_downloadDone)} / {FormatBytes(_downloadTotal)}"
                : $"已下载 {FormatBytes(_downloadDone)}";
        }
    }

    // ------------------------------------------------------------------ async helpers

    private async System.Threading.Tasks.Task RunActionAsync(Func<System.Threading.Tasks.Task> action, string failureTitle)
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
            ShowNotice(failureTitle, ex.Message, "error");
        }
        finally
        {
            _busyLocal = false;
            RefreshAll();
        }
    }

    // ------------------------------------------------------------------ events

    private async void BtnToggle_Click(object? sender, EventArgs e)
    {
        if (_core.State.Hosts.Applied)
            await RunActionAsync(() => _core.HostsRemoveAsync(), "停止加速失败");
        else
            await RunActionAsync(() => _core.AccelerateAsync(), "加速失败");
    }

    private async void BtnSecondary_Click(object? sender, EventArgs e)
    {
        if (_core.State.Hosts.Applied)
            await RunActionAsync(() => _core.AccelerateAsync(), "更新 Hosts 失败");
        else
            await RunActionAsync(() => _core.ScanAsync(), "测速失败");
    }

    private void BtnCopyHostsPath_Click(object? sender, EventArgs e)
    {
        CopyText(_core.HostsPath, "Hosts 路径已复制");
    }

    private void CopyText(string text, string successTitle)
    {
        try
        {
            Clipboard.SetText(text);
            ShowNotice(successTitle, text, "success");
        }
        catch (Exception ex)
        {
            ShowNotice("复制失败", ex.Message, "error");
        }
    }

    private async void BtnHostsRestore_Click(object? sender, EventArgs e)
    {
        if (_hostsBackupDrop.SelectedValue is not BackupVm backup)
        {
            ShowNotice("未选择备份", "请先选择要恢复的备份。", "warn");
            return;
        }
        await RunActionAsync(() => _core.HostsRestoreAsync(backup.Name), "恢复 Hosts 失败");
    }

    private void BtnOpenData_Click(object? sender, EventArgs e)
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
            ShowNotice("打开目录失败", ex.Message, "error");
        }
    }

    private async Task AutoCheckUpdateAsync(bool manual)
    {
        if (_updateBusy) return;
        if (IsDisposed || !IsHandleCreated) return;
        _updateBusy = true;
        RefreshLive();
        try
        {
            var ok = await _core.CheckUpdateAsync();
            if (IsDisposed) return;
            var u = _core.State.Update;
            if (!ok)
            {
                if (manual) ShowNotice("检查更新失败", u.Error, "error");
                return;
            }
            if (u.HasUpdate)
            {
                if (manual) ShowNotice("发现新版本", $"v{u.LatestVersion} 已发布。", "success");
                await PromptAndDownloadUpdateAsync(u);
            }
            else if (manual)
            {
                ShowNotice("已是最新版本", $"当前版本 v{u.CurrentVersion}", "success");
            }
        }
        catch (Exception ex)
        {
            if (manual) ShowNotice("检查更新失败", ex.Message, "error");
        }
        finally
        {
            _updateBusy = false;
            if (!IsDisposed) RefreshLive();
        }
    }

    private async Task PromptAndDownloadUpdateAsync(UpdateInfo u)
    {
        if (IsDisposed) return;
        if (string.IsNullOrEmpty(UpdateService.GetDownloadUrl(u))) return;
        var message = $"发现新版本 v{u.LatestVersion}（当前 v{u.CurrentVersion}）。\n\n是否立即下载新版 exe 到当前程序目录？\n（仅下载独立 exe，不下载 zip 包）";
        var result = MessageBox.Show(this, message, "GitHubGreen 自动更新", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button1);
        if (result != DialogResult.Yes)
        {
            ShowNotice("已跳过更新", $"v{u.LatestVersion} 可稍后在软件更新卡片中下载。", "info");
            return;
        }
        await DownloadUpdateCoreAsync();
    }

    private async Task DownloadUpdateCoreAsync()
    {
        _downloading = true;
        _downloadDone = 0;
        _downloadTotal = 0;
        RefreshLive();
        ShowNotice("开始下载更新", "正在下载新版 exe 到当前目录…", "info");
        try
        {
            var path = await _core.DownloadUpdateAsync((done, total) =>
            {
                if (IsDisposed) return;
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        _downloadDone = done;
                        _downloadTotal = total;
                        RefreshLive();
                    }));
                }
                catch { }
            });
            if (IsDisposed) return;
            ShowNotice("下载完成", $"新版 exe 已保存到 {path}", "success");
        }
        catch (Exception ex)
        {
            if (!IsDisposed) ShowNotice("下载更新失败", ex.Message, "error");
        }
        finally
        {
            _downloading = false;
            if (!IsDisposed) RefreshLive();
        }
    }

    private async void BtnCheckUpdate_Click(object? sender, EventArgs e)
    {
        await AutoCheckUpdateAsync(manual: true);
    }

    private async void BtnDownloadUpdate_Click(object? sender, EventArgs e)
    {
        if (_updateBusy) return;
        _updateBusy = true;
        RefreshLive();
        try
        {
            await DownloadUpdateCoreAsync();
        }
        finally
        {
            _updateBusy = false;
            if (!IsDisposed) RefreshLive();
        }
    }

    private void BtnOpenDownload_Click(object? sender, EventArgs e)
    {
        var url = UpdateService.GetDownloadUrl(_core.State.Update);
        if (string.IsNullOrEmpty(url))
        {
            ShowNotice("没有下载地址", "请先检查更新。", "error");
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            ShowNotice("已打开下载页面", "请在浏览器中手动下载。", "success");
        }
        catch (Exception ex)
        {
            try { Clipboard.SetText(url); } catch { }
            ShowNotice("打开浏览器失败", "下载地址已复制到剪贴板：" + url + "（" + ex.Message + "）", "error");
        }
    }

    private void BtnQuit_Click(object? sender, EventArgs e)
    {
        Close();
    }

    internal string RunUiSmokeChecks(string? shotPath)
    {
        var sb = new System.Text.StringBuilder();
        void Line(string s) => sb.AppendLine(s);
        Line($"Form Visible={Visible} ClientSize={ClientSize.Width}x{ClientSize.Height} Bounds={Bounds}");
        Line($"ScrollMain Visible={_scrollMain.Visible} Bounds={_scrollMain.Bounds} Display={_scrollMain.DisplayRectangle}");
        Line($"Header Bounds={_header.Bounds} Status Bounds={_statusBar.Bounds} SinglePage=True");
        Line($"ScrollMain content: {( _scrollMain.Controls.Count > 0 ? _scrollMain.Controls[0].Bounds.ToString() : "none")}");
        Line($"Toggle: Text={_btnToggle.Text} Kind={_btnToggle.Kind} Enabled={_btnToggle.Enabled} Bounds={_btnToggle.Bounds} Visible={_btnToggle.Visible}");
        Line($"Secondary: Text={_btnSecondary.Text} Enabled={_btnSecondary.Enabled} Bounds={_btnSecondary.Bounds}");
        Line($"HostsBadge: Text={_hostsBadge.Text} Bounds={_hostsBadge.Bounds}");
        Line($"RoutesList: Bounds={_routesList.Bounds} Visible={_routesList.Visible}");
        Line($"RoutesBadge: Text={_routesBadge.Text} Bounds={_routesBadge.Bounds}");
        Line($"UpdateBadge: Text={_updateBadge.Text} Bounds={_updateBadge.Bounds}");
        Line($"HostsPath: Text={_hostsPath.Box.Text} Bounds={_hostsPath.Bounds}");

        int totalControls = 0, visibleZeroBounds = 0, buttons = 0, buttonsZero = 0, badButtons = 0;
        void Walk(Control parent)
        {
            foreach (Control c in parent.Controls)
            {
                totalControls++;
                if (c is PillButton || c is NavButton)
                {
                    buttons++;
                    if (c.Width <= 0 || c.Height <= 0) buttonsZero++;
                    if (c.Visible)
                    {
                        var screen = c.RectangleToScreen(c.ClientRectangle);
                        var work = Screen.FromControl(c).WorkingArea;
                        var clipped = Rectangle.Intersect(screen, work);
                        bool onScreen = screen.Width > 0 && screen.Height > 0 && clipped.Width > 0 && clipped.Height > 0;
                        if (!onScreen) badButtons++;
                    }
                    Line($"Button {c.GetType().Name} Text=\"{c.Text}\" Visible={c.Visible} Enabled={c.Enabled} Bounds={c.Bounds} Screen={c.RectangleToScreen(c.ClientRectangle)}");
                }
                if (c.Visible && (c.Width <= 0 || c.Height <= 0)) visibleZeroBounds++;
                Walk(c);
            }
        }
        Walk(this);
        Line($"Controls total={totalControls} visibleZeroBounds={visibleZeroBounds} buttons={buttons} buttonsZero={buttonsZero} buttonsOffscreen={badButtons}");

        bool SaveShot(string? path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
                using var bmp = new Bitmap(Math.Max(1, Width), Math.Max(1, Height));
                DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height));
                bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                return true;
            }
            catch (Exception ex)
            {
                Line("Screenshot error: " + ex.Message);
                return false;
            }
        }

        bool topShotOk = string.IsNullOrEmpty(shotPath) || SaveShot(shotPath);
        Line($"Screenshot saved={topShotOk}");

        // Render representative route rows (available / TLS-only / failed) in a second screenshot.
        var fakeScan = new ScanResult
        {
            At = TimeUtil.NowMs(),
            DurationMs = 1840,
            Domains = new List<DomainResult>
            {
                new() { Domain = "github.com", Ip = "140.82.112.3", Ok = true, LatencyMs = 86, Source = "GitHub520", FallbackIps = new List<string> { "140.82.113.3" } },
                new() { Domain = "api.github.com", Ip = "140.82.112.6", Ok = true, LatencyMs = 142, Source = "本机 DNS", TlsOnly = true },
                new() { Domain = "codeload.github.com", Ok = false, Error = "3 个候选 IP 均不可用（连接超时）" },
                new() { Domain = "raw.githubusercontent.com", Ip = "185.199.108.133", Ok = true, LatencyMs = 233, Source = "AliDNS" },
            },
        };
        _routesList.SetResults(fakeScan);
        SetPill(_routesBadge, "3 / 4 可用", BadgeTone.Warn, true);
        _metricRoutes.SetContent("可用线路", "3 / 4", "最快 86 ms");
        _scrollMain.RelayoutContent();
        _scrollMain.ScrollToControlTop(_routesList);
        Application.DoEvents();
        var routesShot = string.IsNullOrEmpty(shotPath) ? null : shotPath!.Replace(".png", "-routes.png");
        bool routesShotOk = string.IsNullOrEmpty(shotPath) || SaveShot(routesShot);
        Line($"Routes screenshot saved={routesShotOk}");
        _routesList.SetResults(null);
        _scrollMain.ScrollTo(0);
        Application.DoEvents();

        bool pass = Visible && _btnToggle.Enabled && _btnToggle.Width > 0 && _btnToggle.Height > 0
            && buttons > 0 && buttonsZero == 0 && visibleZeroBounds == 0
            && _scrollMain.Controls.Count > 0 && _scrollMain.Controls[0].Height > 0
            && topShotOk && routesShotOk;
        Line("RESULT: " + (pass ? "PASS" : "FAIL"));
        return sb.ToString();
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

    private static string FormatClock(long unixMs)
    {
        try { return DateTimeOffset.FromUnixTimeMilliseconds(unixMs).ToLocalTime().ToString("HH:mm:ss"); }
        catch { return "—"; }
    }

    private static string FormatDate(long unixMs)
    {
        try { return DateTimeOffset.FromUnixTimeMilliseconds(unixMs).ToLocalTime().ToString("MM-dd"); }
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

public sealed class BackupVm
{
    public string Name { get; set; } = "";
    public string Display { get; set; } = "";
    public override string ToString() => Display;
}

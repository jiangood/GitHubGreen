using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using GitHubGreen.Core;
using Timer = System.Windows.Forms.Timer;

namespace GitHubGreen.App;

public sealed class MainForm : Form
{
    private readonly AppCore _core;
    private readonly Timer _liveTimer;
    private readonly Timer _noticeTimer;
    private readonly List<BackupVm> _backupVms = new();

    // Top bar.
    private readonly Label _versionLabel = new();
    private readonly Label _topStatusLabel = new();

    // Main page.
    private readonly Label _statusHeadline = new();
    private readonly Label _heroDesc = new();
    private readonly Label _heroOk = new();
    private readonly Label _heroFastest = new();
    private readonly Label _heroHosts = new();
    private readonly Label _heroHostsMeta = new();
    private readonly Label _heroUpdated = new();
    private readonly Button _btnToggle = new();
    private readonly Button _btnSecondary = new();

    // Hosts details.
    private readonly Label _hostsStatusLabel = new();
    private readonly Label _hostsBadgeLabel = new();
    private readonly Label _hostsMetaLabel = new();
    private readonly TextBox _hostsPathBox = new();
    private readonly FlowLayoutPanel _hostsBackupPanel = new();
    private readonly ComboBox _hostsBackupCombo = new();
    private readonly Button _btnHostsRestore = new();

    // Routes.
    private readonly Label _routesMetaLabel = new();
    private readonly Label _routesBadgeLabel = new();
    private readonly Label _routesEmptyLabel = new();
    private readonly ListView _routesList = new();

    // Settings page.
    private readonly Label _updateText = new();
    private readonly Button _btnCheckUpdate = new();
    private readonly Button _btnDownloadUpdate = new();
    private readonly Button _btnOpenDownload = new();
    private readonly Label _settingsMetaLabel = new();
    private readonly Label _portableBadgeLabel = new();
    private readonly Label _pathDataLabel = new();

    // Status bar.
    private readonly StatusStrip _statusStrip = new();
    private readonly ToolStripStatusLabel _statusLabel = new();
    private readonly ToolStripStatusLabel _footerLabel = new();

    private bool _busyLocal;
    private bool _updateBusy;
    private bool _downloading;
    private long _lastScanAt = -1;
    private string _lastBackupSignature = "";
    private string _selectedBackup = "";

    public MainForm(AppCore core)
    {
        _core = core;

        Text = "GitHubGreen";
        Width = 820;
        Height = 620;
        MinimumSize = new Size(700, 520);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font(SystemFonts.MessageBoxFont.FontFamily, 8.25f);
        AutoScaleMode = AutoScaleMode.Dpi;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

        BuildUi();

        _core.Notified += OnCoreNotified;
        _hostsBackupCombo.SelectedIndexChanged += (_, _) =>
        {
            if (_hostsBackupCombo.SelectedItem is BackupVm vm) _selectedBackup = vm.Name;
        };

        _liveTimer = new Timer { Interval = 1000 };
        _liveTimer.Tick += (_, _) => RefreshLive();
        _noticeTimer = new Timer { Interval = 6000 };
        _noticeTimer.Tick += (_, _) =>
        {
            _noticeTimer.Stop();
            _statusLabel.Text = "就绪";
            _statusLabel.ForeColor = SystemColors.ControlText;
        };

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
        _statusLabel.Text = string.IsNullOrWhiteSpace(message) ? title : $"{title}：{message}";
        _statusLabel.ForeColor = type switch
        {
            "error" => Color.Firebrick,
            "warn" => Color.DarkGoldenrod,
            "success" => Color.SeaGreen,
            _ => SystemColors.ControlText,
        };
        _noticeTimer.Stop();
        _noticeTimer.Start();
    }

    // ------------------------------------------------------------------ layout

    private Font UiFont(float size, FontStyle style = FontStyle.Regular) => new Font(Font.FontFamily, size, style);

    private static Label MakeLabel(string text, bool autoSize = true, ContentAlignment align = ContentAlignment.MiddleLeft)
    {
        return new Label
        {
            Text = text,
            AutoSize = autoSize,
            TextAlign = align,
            Margin = new Padding(0, 0, 0, 3),
        };
    }

    private static Label MakeWrappedLabel(string text, int height)
    {
        return new Label
        {
            Text = text,
            AutoSize = false,
            Height = height,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.TopLeft,
            Margin = new Padding(0, 0, 0, 4),
        };
    }

    private static TableLayoutPanel MakeStack()
    {
        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = 0,
            Padding = new Padding(1),
        };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        return panel;
    }

    private static void AddRow(TableLayoutPanel panel, Control control)
    {
        panel.RowCount++;
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.Controls.Add(control, 0, panel.RowCount - 1);
    }

    private static GroupBox MakeGroup(string title)
    {
        return new GroupBox
        {
            Text = title,
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(8, 6, 8, 8),
            Margin = new Padding(0, 0, 0, 8),
        };
    }

    private static FlowLayoutPanel MakeButtonRow(params Control[] controls)
    {
        var row = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            WrapContents = false,
            Margin = new Padding(0, 3, 0, 3),
        };
        foreach (var c in controls) row.Controls.Add(c);
        return row;
    }

    private static Button MakeButton(string text, EventHandler onClick, int minHeight = 26)
    {
        var button = new Button
        {
            Text = text,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(78, minHeight),
            Padding = new Padding(6, 2, 6, 2),
            Margin = new Padding(0, 0, 6, 0),
            UseVisualStyleBackColor = true,
        };
        button.Click += onClick;
        return button;
    }

    private void BuildUi()
    {
        // Top bar.
        var top = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 4,
            RowCount = 1,
            Padding = new Padding(8, 6, 8, 4),
        };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var titleLabel = new Label { Text = "GitHubGreen", Font = UiFont(11.5f, FontStyle.Bold), AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, 6, 0) };
        _versionLabel.AutoSize = true;
        _versionLabel.ForeColor = SystemColors.GrayText;
        _versionLabel.Anchor = AnchorStyles.Left;
        _versionLabel.Margin = new Padding(0, 0, 10, 0);
        var subtitleLabel = new Label { Text = "Windows · Hosts 加速", ForeColor = SystemColors.GrayText, AutoSize = true, Anchor = AnchorStyles.Left };
        _topStatusLabel.AutoSize = true;
        _topStatusLabel.Font = UiFont(Font.Size, FontStyle.Bold);
        _topStatusLabel.Anchor = AnchorStyles.Right;
        _topStatusLabel.Text = "● 未加速";

        top.Controls.Add(titleLabel, 0, 0);
        top.Controls.Add(_versionLabel, 1, 0);
        top.Controls.Add(subtitleLabel, 2, 0);
        top.Controls.Add(_topStatusLabel, 3, 0);

        // Main page.
        var pageMain = new TabPage("一键加速") { UseVisualStyleBackColor = true, AutoScroll = true };
        var mainStack = MakeStack();
        mainStack.Dock = DockStyle.Top;
        mainStack.Padding = new Padding(6);

        // Main one-click group.
        var mainGroup = MakeGroup("Hosts 加速");
        var mainContent = MakeStack();
        _statusHeadline.Text = "尚未开启 Hosts 加速";
        _statusHeadline.Font = UiFont(11.5f, FontStyle.Bold);
        AddRow(mainContent, _statusHeadline);
        AddRow(mainContent, MakeWrappedLabel("点击「一键加速」自动优选线路并写入系统 Hosts；仅替换 GitHubGreen 标记区块，修改前自动备份，不启动代理、不修改 Git。", 36));

        _btnToggle.Text = "一键加速";
        _btnToggle.MinimumSize = new Size(132, 32);
        _btnToggle.Padding = new Padding(12, 3, 12, 3);
        _btnToggle.Font = UiFont(Font.Size + 1.25f, FontStyle.Bold);
        _btnToggle.Click += BtnToggle_Click;
        _btnSecondary.Text = "仅测速";
        _btnSecondary.MinimumSize = new Size(96, 32);
        _btnSecondary.Padding = new Padding(8, 3, 8, 3);
        _btnSecondary.Click += BtnSecondary_Click;
        AddRow(mainContent, MakeButtonRow(_btnToggle, _btnSecondary));

        var metrics = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 3,
            RowCount = 1,
            Margin = new Padding(0, 8, 0, 0),
        };
        metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
        metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
        metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.34f));
        metrics.Controls.Add(BuildMetric("可用线路", _heroOk, _heroFastest, "0 / 0", "最快 -- ms"), 0, 0);
        metrics.Controls.Add(BuildMetric("Hosts 状态", _heroHosts, _heroHostsMeta, "未写入", "写入后浏览器生效"), 1, 0);
        metrics.Controls.Add(BuildMetric("最近测速", _heroUpdated, null, "尚未测速", "一键加速会自动测速"), 2, 0);
        AddRow(mainContent, metrics);
        mainGroup.Controls.Add(mainContent);
        AddRow(mainStack, mainGroup);

        // Hosts details group.
        var hostsGroup = MakeGroup("Hosts 详情与备份");
        var hostsContent = MakeStack();
        _hostsStatusLabel.Text = "● 未写入";
        _hostsStatusLabel.AutoSize = true;
        _hostsStatusLabel.Font = UiFont(Font.Size, FontStyle.Bold);
        _hostsStatusLabel.Margin = new Padding(0, 0, 10, 0);
        _hostsBadgeLabel.AutoSize = true;
        _hostsBadgeLabel.ForeColor = SystemColors.GrayText;
        _hostsBadgeLabel.Text = "可选";
        AddRow(hostsContent, MakeButtonRow(_hostsStatusLabel, _hostsBadgeLabel));

        var pathRow = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, 4, 0, 4),
        };
        pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _hostsPathBox.Dock = DockStyle.Fill;
        _hostsPathBox.ReadOnly = true;
        _hostsPathBox.Margin = new Padding(0, 2, 8, 0);
        var copyPathButton = MakeButton("复制路径", BtnCopyHostsPath_Click);
        pathRow.Controls.Add(_hostsPathBox, 0, 0);
        pathRow.Controls.Add(copyPathButton, 1, 0);
        AddRow(hostsContent, pathRow);

        _hostsBackupPanel.AutoSize = true;
        _hostsBackupPanel.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        _hostsBackupPanel.Dock = DockStyle.Top;
        _hostsBackupPanel.WrapContents = false;
        _hostsBackupPanel.Visible = false;
        _hostsBackupPanel.Margin = new Padding(0, 4, 0, 4);
        var backupLabel = new Label { Text = "恢复历史备份：", AutoSize = true, Margin = new Padding(0, 5, 5, 0) };
        _hostsBackupCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _hostsBackupCombo.DisplayMember = "Display";
        _hostsBackupCombo.Width = 260;
        _hostsBackupCombo.Margin = new Padding(0, 2, 6, 0);
        _btnHostsRestore.Text = "恢复";
        _btnHostsRestore.AutoSize = true;
        _btnHostsRestore.MinimumSize = new Size(64, 26);
        _btnHostsRestore.Padding = new Padding(6, 2, 6, 2);
        _btnHostsRestore.UseVisualStyleBackColor = true;
        _btnHostsRestore.Click += BtnHostsRestore_Click;
        _hostsBackupPanel.Controls.Add(backupLabel);
        _hostsBackupPanel.Controls.Add(_hostsBackupCombo);
        _hostsBackupPanel.Controls.Add(_btnHostsRestore);
        AddRow(hostsContent, _hostsBackupPanel);

        _hostsMetaLabel.Text = "当前未写入 Hosts；点击「一键加速」后生效。";
        _hostsMetaLabel.ForeColor = SystemColors.GrayText;
        _hostsMetaLabel.AutoSize = false;
        _hostsMetaLabel.Height = 20;
        _hostsMetaLabel.Dock = DockStyle.Fill;
        _hostsMetaLabel.TextAlign = ContentAlignment.TopLeft;
        _hostsMetaLabel.Margin = new Padding(0, 0, 0, 4);
        AddRow(hostsContent, _hostsMetaLabel);
        var hostsNote = MakeWrappedLabel("仅替换 # GitHubGreen Start/End 标记区块，外部内容逐字节保留；修改前自动备份（最多 30 份）。", 28);
        hostsNote.ForeColor = SystemColors.GrayText;
        AddRow(hostsContent, hostsNote);
        hostsGroup.Controls.Add(hostsContent);
        AddRow(mainStack, hostsGroup);

        // Routes group.
        var routesGroup = MakeGroup("优选线路");
        var routesContent = MakeStack();
        _routesMetaLabel.Text = "尚未测速";
        _routesMetaLabel.ForeColor = SystemColors.GrayText;
        _routesMetaLabel.AutoSize = true;
        _routesMetaLabel.Margin = new Padding(0, 0, 10, 0);
        _routesBadgeLabel.Text = "未测速";
        _routesBadgeLabel.ForeColor = SystemColors.GrayText;
        _routesBadgeLabel.AutoSize = true;
        AddRow(routesContent, MakeButtonRow(_routesMetaLabel, _routesBadgeLabel));

        _routesEmptyLabel.Text = "还没有测速结果，点击「一键加速」或「仅测速」。";
        _routesEmptyLabel.ForeColor = SystemColors.GrayText;
        _routesEmptyLabel.AutoSize = false;
        _routesEmptyLabel.Height = 20;
        _routesEmptyLabel.Dock = DockStyle.Fill;
        _routesEmptyLabel.TextAlign = ContentAlignment.TopLeft;
        _routesEmptyLabel.Margin = new Padding(0, 0, 0, 4);
        AddRow(routesContent, _routesEmptyLabel);

        _routesList.View = View.Details;
        _routesList.FullRowSelect = true;
        _routesList.GridLines = true;
        _routesList.HideSelection = false;
        _routesList.Height = 150;
        _routesList.Dock = DockStyle.Fill;
        _routesList.Columns.Add("域名", 170);
        _routesList.Columns.Add("来源", 120);
        _routesList.Columns.Add("IP", 110);
        _routesList.Columns.Add("延迟", 75);
        _routesList.Columns.Add("状态", 70);
        AddRow(routesContent, _routesList);
        routesGroup.Controls.Add(routesContent);
        AddRow(mainStack, routesGroup);

        pageMain.Controls.Add(mainStack);

        // Settings page.
        var pageSettings = new TabPage("设置与更新") { UseVisualStyleBackColor = true, AutoScroll = true };
        var settingsStack = MakeStack();
        settingsStack.Padding = new Padding(6);

        var updateGroup = MakeGroup("软件更新");
        var updateContent = MakeStack();
        _updateText.Text = $"通过 GitHub Release 提供 Windows 更新下载地址 · 当前版本 v{AppInfo.Version}";
        _updateText.AutoSize = false;
        _updateText.Height = 92;
        _updateText.Dock = DockStyle.Fill;
        _updateText.TextAlign = ContentAlignment.TopLeft;
        _updateText.Margin = new Padding(0, 0, 0, 4);
        AddRow(updateContent, _updateText);
        _btnCheckUpdate.Text = "检查更新";
        _btnCheckUpdate.AutoSize = true;
        _btnCheckUpdate.MinimumSize = new Size(78, 26);
        _btnCheckUpdate.Padding = new Padding(6, 2, 6, 2);
        _btnCheckUpdate.UseVisualStyleBackColor = true;
        _btnCheckUpdate.Click += BtnCheckUpdate_Click;
        _btnDownloadUpdate.Text = "下载到当前目录";
        _btnDownloadUpdate.AutoSize = true;
        _btnDownloadUpdate.MinimumSize = new Size(108, 26);
        _btnDownloadUpdate.Padding = new Padding(6, 2, 6, 2);
        _btnDownloadUpdate.UseVisualStyleBackColor = true;
        _btnDownloadUpdate.Visible = false;
        _btnDownloadUpdate.Click += BtnDownloadUpdate_Click;
        _btnOpenDownload.Text = "打开下载页";
        _btnOpenDownload.AutoSize = true;
        _btnOpenDownload.MinimumSize = new Size(88, 26);
        _btnOpenDownload.Padding = new Padding(6, 2, 6, 2);
        _btnOpenDownload.UseVisualStyleBackColor = true;
        _btnOpenDownload.Visible = false;
        _btnOpenDownload.Click += BtnOpenDownload_Click;
        AddRow(updateContent, MakeButtonRow(_btnCheckUpdate, _btnDownloadUpdate, _btnOpenDownload));
        updateGroup.Controls.Add(updateContent);
        AddRow(settingsStack, updateGroup);

        var dataGroup = MakeGroup("数据与程序");
        var dataContent = MakeStack();
        _settingsMetaLabel.AutoSize = true;
        _settingsMetaLabel.Text = "Windows · amd64";
        AddRow(dataContent, _settingsMetaLabel);
        _portableBadgeLabel.AutoSize = true;
        _portableBadgeLabel.Text = "绿色便携模式";
        _portableBadgeLabel.ForeColor = SystemColors.GrayText;
        AddRow(dataContent, _portableBadgeLabel);

        var dataRow = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, 6, 0, 0),
        };
        dataRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        dataRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _pathDataLabel.Text = "数据目录：";
        _pathDataLabel.AutoSize = false;
        _pathDataLabel.Height = 32;
        _pathDataLabel.Dock = DockStyle.Fill;
        _pathDataLabel.TextAlign = ContentAlignment.MiddleLeft;
        var dataButtons = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            Margin = new Padding(0),
        };
        var openDataButton = MakeButton("打开数据目录", BtnOpenData_Click);
        openDataButton.MinimumSize = new Size(92, 26);
        var quitButton = MakeButton("退出程序", BtnQuit_Click);
        quitButton.MinimumSize = new Size(76, 26);
        dataButtons.Controls.Add(openDataButton);
        dataButtons.Controls.Add(quitButton);
        dataRow.Controls.Add(_pathDataLabel, 0, 0);
        dataRow.Controls.Add(dataButtons, 1, 0);
        AddRow(dataContent, dataRow);
        dataGroup.Controls.Add(dataContent);
        AddRow(settingsStack, dataGroup);

        pageSettings.Controls.Add(settingsStack);

        // Tabs.
        var tabs = new TabControl { Dock = DockStyle.Fill };
        tabs.TabPages.Add(pageMain);
        tabs.TabPages.Add(pageSettings);

        // Status bar.
        _statusStrip.Dock = DockStyle.Bottom;
        _statusStrip.Font = Font;
        _statusLabel.Text = "就绪";
        _statusLabel.Spring = true;
        _statusLabel.TextAlign = ContentAlignment.MiddleLeft;
        _footerLabel.Text = $"GitHubGreen v{AppInfo.Version} · 仅修改 Hosts 标记区块 · 关闭窗口将退出程序";
        _footerLabel.ForeColor = SystemColors.GrayText;
        _statusStrip.Items.Add(_statusLabel);
        _statusStrip.Items.Add(_footerLabel);

        Controls.Add(tabs);
        Controls.Add(top);
        Controls.Add(_statusStrip);
    }

    private static Control BuildMetric(string title, Label valueLabel, Label? metaLabel, string valueText, string metaText)
    {
        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = 3,
            Margin = new Padding(0, 0, 8, 0),
        };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        var titleLabel = new Label { Text = title, ForeColor = SystemColors.GrayText, AutoSize = true, Margin = new Padding(0, 0, 0, 2) };
        valueLabel.Text = valueText;
        valueLabel.AutoSize = true;
        valueLabel.Font = new Font(SystemFonts.MessageBoxFont.FontFamily, 10f, FontStyle.Bold);
        valueLabel.Margin = new Padding(0, 0, 0, 2);
        panel.Controls.Add(titleLabel, 0, 0);
        panel.Controls.Add(valueLabel, 0, 1);
        if (metaLabel != null)
        {
            metaLabel.Text = metaText;
            metaLabel.ForeColor = SystemColors.GrayText;
            metaLabel.AutoSize = true;
            metaLabel.Margin = new Padding(0);
            panel.Controls.Add(metaLabel, 0, 2);
        }
        else
        {
            var meta = new Label { Text = metaText, ForeColor = SystemColors.GrayText, AutoSize = true, Margin = new Padding(0) };
            panel.Controls.Add(meta, 0, 2);
        }
        return panel;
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
            ShowNotice("刷新界面失败", ex.Message, "error");
        }
    }

    private void RefreshSettingsMeta(AppState st)
    {
        _versionLabel.Text = $"v{st.Version}";
        _settingsMetaLabel.Text = $"{st.Platform.OS} · {st.Platform.Arch} · v{st.Version}";
        _portableBadgeLabel.Text = st.Platform.Portable ? "绿色便携模式" : "用户目录模式";
        _pathDataLabel.Text = "数据目录：" + st.Platform.DataDir;
        _footerLabel.Text = $"GitHubGreen v{st.Version} · 仅修改 Hosts 标记区块 · 关闭窗口将退出程序";
    }

    private void RefreshRoutes(AppState st)
    {
        var scan = st.Scan;
        if (scan == null)
        {
            _routesList.Items.Clear();
            _routesEmptyLabel.Visible = true;
            _routesMetaLabel.Text = "尚未测速";
            _routesBadgeLabel.Text = "未测速";
            _heroOk.Text = "0 / 0";
            _heroFastest.Text = "最快 -- ms";
            _lastScanAt = -1;
            return;
        }
        if (scan.At == _lastScanAt) return;
        _lastScanAt = scan.At;
        var ok = scan.Domains.Where(d => d.Ok).ToList();
        _routesList.BeginUpdate();
        try
        {
            _routesList.Items.Clear();
            foreach (var d in scan.Domains)
            {
                var source = !string.IsNullOrWhiteSpace(d.Source) ? d.Source : (d.Ok ? "已验证" : d.Error);
                var item = new ListViewItem(d.Domain);
                item.SubItems.Add(source);
                item.SubItems.Add(d.Ok ? d.Ip : "—");
                item.SubItems.Add(d.Ok ? $"{d.LatencyMs} ms" : "失败");
                item.SubItems.Add(d.Ok ? (d.TlsOnly ? "仅 TLS" : "可用") : "不可用");
                _routesList.Items.Add(item);
            }
        }
        finally { _routesList.EndUpdate(); }
        _routesEmptyLabel.Visible = false;
        _routesMetaLabel.Text = $"用时 {scan.DurationMs / 1000.0:0.0} 秒 · 更新于 {FormatLocalTime(scan.At)}";
        _routesBadgeLabel.Text = $"{ok.Count} / {scan.Domains.Count} 可用";
        _heroOk.Text = $"{ok.Count} / {scan.Domains.Count}";
        _heroFastest.Text = ok.Count > 0 ? $"最快 {ok.Min(d => d.LatencyMs)} ms" : "最快 -- ms";
    }

    private void RefreshHostsBackups(AppState st)
    {
        var sig = string.Join("|", st.Hosts.Backups.Select(b => $"{b.Name}:{b.ModTime}:{b.Size}"));
        if (sig == _lastBackupSignature) return;
        _lastBackupSignature = sig;
        _hostsBackupCombo.BeginUpdate();
        try
        {
            _backupVms.Clear();
            _hostsBackupCombo.Items.Clear();
            foreach (var b in st.Hosts.Backups)
            {
                var vm = new BackupVm { Name = b.Name, Display = $"{HostsService.FormatBackupName(b.Name)} · {FormatBytes(b.Size)}" };
                _backupVms.Add(vm);
                _hostsBackupCombo.Items.Add(vm);
            }
        }
        finally { _hostsBackupCombo.EndUpdate(); }
        _hostsBackupPanel.Visible = _backupVms.Count > 0;
        var match = _backupVms.FirstOrDefault(b => b.Name == _selectedBackup);
        _hostsBackupCombo.SelectedItem = match ?? _backupVms.FirstOrDefault();
        if (_hostsBackupCombo.SelectedItem is BackupVm chosen) _selectedBackup = chosen.Name;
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
            _topStatusLabel.Text = "● 加速中";
            _topStatusLabel.ForeColor = Color.SeaGreen;
        }
        else if (busy)
        {
            _topStatusLabel.Text = st.Busy.Scanning ? "● 测速中…" : "● 加速中…";
            _topStatusLabel.ForeColor = Color.DarkGoldenrod;
        }
        else
        {
            _topStatusLabel.Text = "● 未加速";
            _topStatusLabel.ForeColor = SystemColors.GrayText;
        }

        // Primary one-click toggle and secondary action.
        _btnToggle.Text = applied ? "停止加速" : (st.Busy.Accelerating ? "正在加速…" : "一键加速");
        _btnToggle.Enabled = !busy;
        _btnSecondary.Text = st.Busy.Scanning ? "正在测速…" : (applied ? "更新 Hosts" : "仅测速");
        _btnSecondary.Enabled = !busy;
        _statusHeadline.Text = applied
            ? "Hosts 加速已开启"
            : (st.Busy.Scanning || st.Busy.Accelerating ? "正在准备 Hosts 加速…" : "尚未开启 Hosts 加速");
        _heroHosts.Text = applied ? "已生效" : "未写入";
        _heroHostsMeta.Text = applied ? $"{hosts.Entries} 条记录" : "写入后浏览器生效";
        _heroUpdated.Text = st.Scan != null ? FormatLocalTime(st.Scan.At) : "尚未测速";
        _heroDesc.Text = applied
            ? $"已写入 {hosts.Entries} 条优选 IP，浏览器与系统应用直接生效。点击「停止加速」可移除标记区块；点击「更新 Hosts」会重新测速并写入。"
            : "点击「一键加速」自动优选线路并写入系统 Hosts；仅替换 GitHubGreen 标记区块，修改前自动备份，不启动代理、不修改 Git。";

        // Hosts details and backup.
        _hostsPathBox.Text = hosts.Path;
        _btnHostsRestore.Enabled = !busy;
        if (applied)
        {
            _hostsStatusLabel.Text = "● 已写入 Hosts";
            _hostsStatusLabel.ForeColor = Color.SeaGreen;
            _hostsBadgeLabel.Text = $"{hosts.Entries} 条";
            var when = hosts.AppliedAt > 0 ? FormatLocalTime(hosts.AppliedAt) : "未知时间";
            _hostsMetaLabel.Text = $"{hosts.Entries} 条记录 · 更新于 {when}{(hosts.NeedsElevation ? " · 写入需管理员授权" : "")}";
        }
        else
        {
            _hostsStatusLabel.Text = "● 未写入";
            _hostsStatusLabel.ForeColor = SystemColors.GrayText;
            _hostsBadgeLabel.Text = "可选";
            _hostsMetaLabel.Text = hosts.NeedsElevation
                ? "当前非管理员权限；写入时会弹出 UAC 授权，仅改标记区块并自动备份。"
                : "当前未写入 Hosts；点击「一键加速」后生效。";
        }

        RefreshUpdateControls(st, busy);
    }

    private void RefreshUpdateControls(AppState st, bool busy)
    {
        var u = st.Update;
        var openVisible = false;
        var downloadVisible = false;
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
                    text += $"\n下载地址：{url}\n可直接下载到当前目录，或打开下载页后手动下载；解压后启动带版本号的新 exe 即可，旧版本可继续保留。";
                    openVisible = true;
                    downloadVisible = true;
                }
                else
                {
                    text += "\n未找到可用的下载地址，请打开 Release 页面手动下载。";
                }
                if (!string.IsNullOrEmpty(u.DownloadedPath))
                    text += $"\n已下载到：{u.DownloadedPath}";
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
        _updateText.Text = text;
        _btnCheckUpdate.Visible = true;
        _btnCheckUpdate.Enabled = checkEnabled;
        _btnDownloadUpdate.Visible = downloadVisible;
        _btnDownloadUpdate.Enabled = !busy && !_updateBusy;
        _btnDownloadUpdate.Text = _downloading ? "正在下载…" : "下载到当前目录";
        _btnOpenDownload.Visible = openVisible;
        _btnOpenDownload.Enabled = !busy && !_updateBusy;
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
        if (_hostsBackupCombo.SelectedItem is not BackupVm backup)
        {
            ShowNotice("未选择备份", "请先在下拉框中选择要恢复的备份。", "warn");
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

    private async void BtnCheckUpdate_Click(object? sender, EventArgs e)
    {
        if (_updateBusy) return;
        _updateBusy = true;
        RefreshLive();
        try
        {
            var ok = await _core.CheckUpdateAsync();
            var u = _core.State.Update;
            if (!ok) ShowNotice("检查更新失败", u.Error, "error");
            else if (u.HasUpdate) ShowNotice("发现新版本", $"v{u.LatestVersion} 已发布，可点击「下载到当前目录」或「打开下载页」。", "success");
            else ShowNotice("已是最新版本", $"当前版本 v{u.CurrentVersion}", "success");
        }
        catch (Exception ex)
        {
            ShowNotice("检查更新失败", ex.Message, "error");
        }
        finally
        {
            _updateBusy = false;
            RefreshLive();
        }
    }

    private async void BtnDownloadUpdate_Click(object? sender, EventArgs e)
    {
        if (_updateBusy) return;
        _updateBusy = true;
        _downloading = true;
        RefreshLive();
        ShowNotice("开始下载更新", "正在将更新包下载到当前目录…", "info");
        try
        {
            var path = await _core.DownloadUpdateAsync();
            ShowNotice("下载完成", $"已保存到 {path}；解压后启动带版本号的新 exe 即可。", "success");
        }
        catch (Exception ex)
        {
            ShowNotice("下载更新失败", ex.Message, "error");
        }
        finally
        {
            _downloading = false;
            _updateBusy = false;
            RefreshLive();
        }
    }

    private void BtnOpenDownload_Click(object? sender, EventArgs e)
    {
        var url = UpdateService.GetDownloadUrl(_core.State.Update);
        if (string.IsNullOrEmpty(url))
        {
            ShowNotice("没有下载地址", "请先点击「检查更新」获取最新版本下载地址。", "error");
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            ShowNotice("已打开下载页面", "请在浏览器中手动下载并解压覆盖当前程序，然后重启 GitHubGreen。", "success");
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

public sealed class BackupVm
{
    public string Name { get; set; } = "";
    public string Display { get; set; } = "";
    public override string ToString() => Display;
}

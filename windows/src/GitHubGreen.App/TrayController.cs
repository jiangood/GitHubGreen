using System.Drawing;
using System.Windows.Forms;
using GitHubGreen.Core;

namespace GitHubGreen.App;

/// <summary>System tray icon backed by WinForms NotifyIcon (single icon, no extra window).</summary>
public sealed class TrayController : IDisposable
{
    private readonly NotifyIcon _icon;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _toggleItem;
    private readonly Func<bool> _isRunning;
    private readonly Icon _ownedIcon;
    private bool _disposed;

    public TrayController(Action onOpen, Action onToggle, Action onQuit, Func<bool> isRunning)
    {
        _isRunning = isRunning;
        _ownedIcon = LoadIcon();

        _menu = new ContextMenuStrip();
        var openItem = new ToolStripMenuItem("打开 GitHubGreen");
        openItem.Click += (_, _) => onOpen();
        _toggleItem = new ToolStripMenuItem("启动加速");
        _toggleItem.Click += (_, _) => onToggle();
        var quitItem = new ToolStripMenuItem("退出 GitHubGreen");
        quitItem.Click += (_, _) => onQuit();
        _menu.Items.Add(openItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(_toggleItem);
        _menu.Items.Add(quitItem);
        _menu.Opening += (_, _) =>
        {
            _toggleItem.Text = _isRunning() ? "停止加速" : "启动加速";
        };

        _icon = new NotifyIcon
        {
            Icon = _ownedIcon,
            Text = "GitHubGreen - GitHub 加速器",
            ContextMenuStrip = _menu,
            Visible = true,
        };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) onOpen();
        };
    }

    private static Icon LoadIcon()
    {
        try
        {
            var exe = Compat.ExecutablePath();
            if (!string.IsNullOrEmpty(exe))
            {
                var icon = Icon.ExtractAssociatedIcon(exe);
                if (icon != null) return icon;
            }
        }
        catch { /* fall back to a system icon */ }
        return SystemIcons.Application;
    }

    public void ShowBalloon(string title, string message, bool warning = false)
    {
        if (_disposed) return;
        try
        {
            _icon.BalloonTipTitle = title.Length > 63 ? title.Substring(0, 63) : title;
            _icon.BalloonTipText = message.Length > 255 ? message.Substring(0, 255) : message;
            _icon.BalloonTipIcon = warning ? ToolTipIcon.Warning : ToolTipIcon.Info;
            _icon.ShowBalloonTip(3500);
        }
        catch { /* notifications may be disabled by the OS */ }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _icon.Visible = false; _icon.Dispose(); } catch { }
        try { _menu.Dispose(); } catch { }
        try { _ownedIcon.Dispose(); } catch { }
    }
}

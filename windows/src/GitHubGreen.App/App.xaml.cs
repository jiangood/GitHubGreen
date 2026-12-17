using System.Windows;
using Application = System.Windows.Application;
using MessageBox = System.Windows.MessageBox;
using GitHubGreen.Core;

namespace GitHubGreen.App;

public partial class App : Application
{
    private Mutex? _mutex;
    private bool _hasMutex;
    private EventWaitHandle? _showEvent;
    private EventWaitHandle? _shutdownEvent;
    private Thread? _showThread;
    private AppCore? _core;
    private MainWindow? _main;
    private TrayController? _tray;
    private bool _cleanedUp;
    private bool _quitting;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        if (TryRunHostsHelper(e.Args, out var helperCode))
        {
            Environment.Exit(helperCode);
            return;
        }
        if (e.Args.Any(a => a is "--version" or "-v"))
        {
            try { Console.WriteLine($"GitHubGreen {AppInfo.Version}"); } catch { }
            Shutdown(0);
            return;
        }

        _mutex = new Mutex(true, @"Local\GitHubGreen.SingleInstance", out _hasMutex);
        if (!_hasMutex)
        {
            try
            {
                using var existing = EventWaitHandle.OpenExisting(@"Local\GitHubGreen.ShowWindow");
                existing.Set();
            }
            catch { }
            Shutdown(0);
            return;
        }

        try
        {
            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\GitHubGreen.ShowWindow");
            _shutdownEvent = new EventWaitHandle(false, EventResetMode.ManualReset, @"Local\GitHubGreen.ShowThreadStop");
            var showEvent = _showEvent;
            var stopEvent = _shutdownEvent;
            _showThread = new Thread(() =>
            {
                var handles = new WaitHandle[] { showEvent, stopEvent };
                while (true)
                {
                    var index = WaitHandle.WaitAny(handles);
                    if (index != 0) break;
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (_main != null) _main.ShowFromTray();
                    }));
                }
            })
            { IsBackground = true, Name = "GitHubGreen-SingleInstance" };
            _showThread.Start();
        }
        catch { /* single-instance activation is best effort */ }

        string? dataDir = null;
        for (int i = 0; i < e.Args.Length; i++)
        {
            if (e.Args[i] == "--data-dir" && i + 1 < e.Args.Length) dataDir = e.Args[i + 1];
        }

        try
        {
            _core = new AppCore(dataDirOverride: dataDir);
        }
        catch (Exception ex)
        {
            MessageBox.Show("GitHubGreen 启动失败：\n" + ex.Message, "GitHubGreen", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        _tray = new TrayController(
            onOpen: () => Dispatcher.BeginInvoke(new Action(() => _main?.ShowFromTray())),
            onToggle: () => Dispatcher.BeginInvoke(new Action(() => { _ = _main?.ToggleAccelerationFromTrayAsync(); })),
            onQuit: () => Dispatcher.BeginInvoke(new Action(() => { _ = RequestQuitAsync(); })),
            isRunning: () => _core?.Proxy.Running == true);

        _core.Notified += (title, message, type) => Dispatcher.BeginInvoke(new Action(() =>
        {
            _main?.ShowToast(title, message, type);
            if (_main?.IsVisible != true) _tray?.ShowBalloon(title, message, type == "warn");
        }));

        _main = new MainWindow(_core, RequestQuitAsync);
        MainWindow = _main;
        _main.Show();
        _main.StartAutoAccelerateIfNeeded();
    }

    private static bool TryRunHostsHelper(string[] args, out int exitCode)
    {
        exitCode = 0;
        if (args.Length < 5 || args[0] != "--apply-hosts") return false;
        var (ok, _) = HostsService.ApplyPendingFile(args[1], args[2], args[3], args[4]);
        exitCode = ok ? 0 : 1;
        return true;
    }

    public async Task RequestQuitAsync()
    {
        if (_quitting) return;
        _quitting = true;
        try
        {
            _main?.PrepareForShutdown();
            if (_core != null)
            {
                var core = _core;
                await Task.Run(() =>
                {
                    try { core.CleanupOnShutdown(); } catch { }
                    try { core.Dispose(); } catch { }
                });
                _cleanedUp = true;
            }
        }
        catch { }
        try { _tray?.Dispose(); } catch { }
        try { _shutdownEvent?.Set(); } catch { }
        try { _showThread?.Join(300); } catch { }
        Shutdown(0);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (!_cleanedUp && _core != null)
        {
            try { _core.CleanupOnShutdown(); } catch { }
            try { _core.Dispose(); } catch { }
            _cleanedUp = true;
        }
        try { _tray?.Dispose(); } catch { }
        try { _shutdownEvent?.Set(); } catch { }
        try { if (_hasMutex) _mutex?.ReleaseMutex(); } catch { }
        try { _mutex?.Dispose(); } catch { }
        try { _showEvent?.Dispose(); } catch { }
        try { _shutdownEvent?.Dispose(); } catch { }
        base.OnExit(e);
    }
}

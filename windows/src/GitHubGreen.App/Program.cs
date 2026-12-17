using System;
using System.Threading;
using System.Windows.Forms;
using GitHubGreen.Core;

namespace GitHubGreen.App;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        if (TryRunHostsHelper(args, out var helperCode))
        {
            Environment.Exit(helperCode);
            return;
        }
        if (Array.IndexOf(args, "--version") >= 0 || Array.IndexOf(args, "-v") >= 0)
        {
            try { Console.WriteLine($"GitHubGreen {AppInfo.Version}"); } catch { }
            return;
        }

        string? dataDir = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--data-dir" && i + 1 < args.Length) dataDir = args[i + 1];
        }

        var instanceName = "Local\\GitHubGreen.SingleInstance." + AppInfo.Version;
        var showEventName = "Local\\GitHubGreen.ShowWindow." + AppInfo.Version;
        var stopEventName = "Local\\GitHubGreen.ShowThreadStop." + AppInfo.Version;
        using var mutex = new Mutex(true, instanceName, out var hasMutex);
        if (!hasMutex)
        {
            try
            {
                using var existing = EventWaitHandle.OpenExisting(showEventName);
                existing.Set();
            }
            catch { }
            return;
        }

        EventWaitHandle? showEvent = null;
        EventWaitHandle? stopEvent = null;
        Thread? showThread = null;
        AppCore? core = null;
        MainForm? form = null;
        try
        {
            showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, showEventName);
            stopEvent = new EventWaitHandle(false, EventResetMode.ManualReset, stopEventName);
            var localShow = showEvent;
            var localStop = stopEvent;
            showThread = new Thread(() =>
            {
                var handles = new WaitHandle[] { localShow, localStop };
                while (true)
                {
                    var index = WaitHandle.WaitAny(handles);
                    if (index != 0) break;
                    var target = form;
                    if (target == null || target.IsDisposed) continue;
                    try
                    {
                        target.BeginInvoke(new Action(target.ShowFromExternal));
                    }
                    catch { }
                }
            }) { IsBackground = true, Name = "GitHubGreen-SingleInstance" };

            try
            {
                core = new AppCore(dataDirOverride: dataDir);
            }
            catch (Exception ex)
            {
                MessageBox.Show("GitHubGreen 启动失败：\n" + ex.Message, "GitHubGreen", MessageBoxButtons.OK, MessageBoxIcon.Error);
                Environment.Exit(1);
                return;
            }

            form = new MainForm(core);
            showThread.Start();
            Application.Run(form);
        }
        finally
        {
            try { core?.CleanupOnShutdown(); } catch { }
            try { stopEvent?.Set(); } catch { }
            try { showThread?.Join(300); } catch { }
            try { showEvent?.Dispose(); } catch { }
            try { stopEvent?.Dispose(); } catch { }
        }
    }

    private static bool TryRunHostsHelper(string[] args, out int exitCode)
    {
        exitCode = 0;
        if (args.Length < 5 || args[0] != "--apply-hosts") return false;
        var (ok, _) = HostsService.ApplyPendingFile(args[1], args[2], args[3], args[4]);
        exitCode = ok ? 0 : 1;
        return true;
    }
}

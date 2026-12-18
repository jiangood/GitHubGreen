using System;
using System.IO;
using System.Text;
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
        if (Array.IndexOf(args, "--ui-smoke") >= 0)
        {
            Environment.Exit(RunUiSmoke(args));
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

    private static string? ArgValue(string[] args, string name)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == name) return args[i + 1];
        }
        return null;
    }

    private static int RunUiSmoke(string[] args)
    {
        var reportPath = ArgValue(args, "--ui-smoke-report");
        var shotPath = ArgValue(args, "--ui-smoke-shot");
        string report = "";
        int exitCode = 1;
        var tempRoot = Path.Combine(Path.GetTempPath(), "GitHubGreen-UiSmoke-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempRoot);
            var hostsFile = Path.Combine(tempRoot, "hosts");
            File.WriteAllText(hostsFile, "127.0.0.1 localhost\r\n", new UTF8Encoding(false));
            Environment.SetEnvironmentVariable("GITHUBGREEN_HOSTS_FILE", hostsFile);
            var core = new AppCore(dataDirOverride: Path.Combine(tempRoot, "data"));
            var form = new MainForm(core, autoCheckUpdate: false);
            form.Shown += (_, _) =>
            {
                var timer = new System.Windows.Forms.Timer { Interval = 800 };
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    try
                    {
                        report = form.RunUiSmokeChecks(shotPath);
                        exitCode = report.IndexOf("RESULT: PASS", StringComparison.Ordinal) >= 0 ? 0 : 1;
                    }
                    catch (Exception ex)
                    {
                        report = "UiSmoke exception: " + ex;
                        exitCode = 1;
                    }
                    finally
                    {
                        try { form.Close(); } catch { }
                    }
                };
                timer.Start();
            };
            Application.Run(form);
            try { core.CleanupOnShutdown(); } catch { }
        }
        catch (Exception ex)
        {
            report = "UiSmoke launch exception: " + ex;
            exitCode = 1;
        }
        if (!string.IsNullOrEmpty(reportPath))
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!);
                File.WriteAllText(reportPath, report, new UTF8Encoding(false));
            }
            catch { }
        }
        return exitCode;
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

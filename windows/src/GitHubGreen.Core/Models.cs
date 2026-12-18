using System.Reflection;

namespace GitHubGreen.Core;

public static class AppInfo
{
    public const string Repo = "jiangood/GitHubGreen";
    public const string AppName = "GitHubGreen";

    public static string Version
    {
        get
        {
            var asm = typeof(AppInfo).Assembly;
            var raw = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                ?? asm.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version
                ?? "2.0.0";
            var plus = raw.IndexOf('+');
            if (plus >= 0) raw = raw.Substring(0, plus);
            var dash = raw.IndexOf('-');
            var core = dash >= 0 ? raw.Substring(0, dash) : raw;
            if (core.Split('.').Length < 3)
            {
                var fv = asm.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version ?? "2.0.0.0";
                var parts = fv.Split('.');
                core = parts.Length >= 3 ? $"{parts[0]}.{parts[1]}.{parts[2]}" : fv;
            }
            return dash >= 0 ? core + raw.Substring(dash) : core;
        }
    }
}

public sealed class DomainResult
{
    public string Domain { get; set; } = "";
    public string Ip { get; set; } = "";
    public List<string> FallbackIps { get; set; } = new();
    public long LatencyMs { get; set; }
    public string Source { get; set; } = "";
    public bool Ok { get; set; }
    public bool TlsOnly { get; set; }
    public int Attempts { get; set; }
    public string Error { get; set; } = "";
}

public sealed class ScanResult
{
    public long At { get; set; }
    public long DurationMs { get; set; }
    public List<DomainResult> Domains { get; set; } = new();
}

public sealed class UpdateInfo
{
    public string CurrentVersion { get; set; } = AppInfo.Version;
    public string LatestVersion { get; set; } = "";
    public bool HasUpdate { get; set; }
    public string ReleaseUrl { get; set; } = "";
    public string Notes { get; set; } = "";
    public string AssetName { get; set; } = "";
    public string AssetUrl { get; set; } = "";
    public string DownloadedPath { get; set; } = "";
    public string State { get; set; } = "idle";
    public string Error { get; set; } = "";
    public long CheckedAt { get; set; }
}

public sealed class BackupInfo
{
    public string Name { get; set; } = "";
    public long Size { get; set; }
    public long ModTime { get; set; }
}

public sealed class HostsInfo
{
    public string Path { get; set; } = "";
    public bool Applied { get; set; }
    public int Entries { get; set; }
    public long AppliedAt { get; set; }
    public bool Writable { get; set; }
    public bool NeedsElevation { get; set; }
}

public sealed class BusyInfo
{
    public bool Scanning { get; set; }
    public bool Accelerating { get; set; }
}

public sealed class PlatformInfo
{
    public string OS { get; set; } = "windows";
    public string Arch { get; set; } = "amd64";
    public string DataDir { get; set; } = "";
    public string Executable { get; set; } = "";
    public bool Portable { get; set; }
}

public sealed class AppState
{
    public string Version { get; set; } = AppInfo.Version;
    public bool AutoStart { get; set; }
    public PlatformInfo Platform { get; set; } = new();
    public HostsInfo Hosts { get; set; } = new();
    public ScanResult? Scan { get; set; }
    public BusyInfo Busy { get; set; } = new();
    public UpdateInfo Update { get; set; } = new();
}

public sealed class PersistedState
{
    public ScanResult? Scan { get; set; }
    public long HostsAppliedAt { get; set; }
    public bool AutoStart { get; set; }
}

public static class TimeUtil
{
    public static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public static long TickMs() => Compat.TickMs();
}

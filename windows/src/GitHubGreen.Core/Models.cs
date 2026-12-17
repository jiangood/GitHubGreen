using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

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
            if (plus >= 0) raw = raw[..plus];
            var dash = raw.IndexOf('-');
            var core = dash >= 0 ? raw[..dash] : raw;
            if (core.Split('.').Length < 3)
            {
                var fv = asm.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version ?? "2.0.0.0";
                var parts = fv.Split('.');
                core = parts.Length >= 3 ? $"{parts[0]}.{parts[1]}.{parts[2]}" : fv;
            }
            return dash >= 0 ? core + raw[dash..] : core;
        }
    }
}

public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}

public sealed class Settings
{
    public int ProxyPort { get; set; } = 17890;
    public bool AutoAccelerate { get; set; }
    public List<string> CustomMirrors { get; set; } = new();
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

public sealed class Mirror
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Template { get; set; } = "";
    public bool Builtin { get; set; }
    public bool Ok { get; set; }
    public long LatencyMs { get; set; }
    public long TestedAt { get; set; }
    public string Error { get; set; } = "";
}

public sealed class DownloadTask
{
    public string Id { get; set; } = "";
    public string Url { get; set; } = "";
    public string MirrorChoice { get; set; } = "auto";
    public string Filename { get; set; } = "";
    public string Path { get; set; } = "";
    public string Source { get; set; } = "";
    public string SourceUrl { get; set; } = "";
    public string Status { get; set; } = "downloading";
    public long Total { get; set; }
    public long Done { get; set; }
    public long Speed { get; set; }
    public string Error { get; set; } = "";
    public long CreatedAt { get; set; }
    public long FinishedAt { get; set; }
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
    public string ChecksumsUrl { get; set; } = "";
    public string State { get; set; } = "idle";
    public string Error { get; set; } = "";
    public string Detail { get; set; } = "";
    public long CheckedAt { get; set; }
    public bool CanRestart { get; set; }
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
    public List<BackupInfo> Backups { get; set; } = new();
}

public sealed class GitInfo
{
    public bool Installed { get; set; }
    public bool Managed { get; set; }
    public bool BackedUp { get; set; }
    public string ProxyUrl { get; set; } = "";
    public List<string> Domains { get; set; } = new();
}

public sealed class ProxyInfo
{
    public bool Running { get; set; }
    public string Addr { get; set; } = "";
    public string PacUrl { get; set; } = "";
    public long Active { get; set; }
    public long Total { get; set; }
    public long Requests { get; set; }
    public long BytesUp { get; set; }
    public long BytesDown { get; set; }
    public long Since { get; set; }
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
    public string DownloadsDir { get; set; } = "";
    public string Executable { get; set; } = "";
    public bool Portable { get; set; }
}

public sealed class AppState
{
    public string Version { get; set; } = AppInfo.Version;
    public PlatformInfo Platform { get; set; } = new();
    public Settings Settings { get; set; } = new();
    public ProxyInfo Proxy { get; set; } = new();
    public HostsInfo Hosts { get; set; } = new();
    public GitInfo Git { get; set; } = new();
    public ScanResult? Scan { get; set; }
    public List<Mirror> Mirrors { get; set; } = new();
    public List<DownloadTask> Downloads { get; set; } = new();
    public BusyInfo Busy { get; set; } = new();
    public UpdateInfo Update { get; set; } = new();
}

public sealed class ConvertCandidate
{
    public string MirrorId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    public bool Available { get; set; }
    public long LatencyMs { get; set; }
    public string Error { get; set; } = "";
    public bool Direct { get; set; }
}

public sealed class ConvertResult
{
    public string Input { get; set; } = "";
    public string TargetHost { get; set; } = "";
    public bool IsGitHub { get; set; }
    public List<ConvertCandidate> Candidates { get; set; } = new();
    public int Recommended { get; set; } = -1;
}

public sealed class PersistedState
{
    public Settings Settings { get; set; } = new();
    public ScanResult? Scan { get; set; }
    public List<Mirror> Mirrors { get; set; } = new();
    public long HostsAppliedAt { get; set; }
    public List<DownloadTask> Downloads { get; set; } = new();
}

public static class TimeUtil
{
    public static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
}

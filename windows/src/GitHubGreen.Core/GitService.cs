using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace GitHubGreen.Core;

public static class GitService
{
    public static readonly string[] Domains =
    {
        "github.com", "api.github.com", "raw.githubusercontent.com", "gist.githubusercontent.com",
        "codeload.github.com", "objects.githubusercontent.com", "release-assets.githubusercontent.com", "github.githubassets.com",
    };

    private static bool? _installed;

    public static string KeyFor(string domain) => $"http.https://{domain}.proxy";

    public static bool IsInstalled()
    {
        if (_installed.HasValue) return _installed.Value;
        try
        {
            var (_, code, _) = Run("--version");
            _installed = code == 0;
        }
        catch { _installed = false; }
        return _installed.Value;
    }

    private static (string output, int code, string error) Run(params string[] args)
    {
        var psi = new ProcessStartInfo("git")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 git");
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        p.WaitForExit(15000);
        if (!p.HasExited) { try { p.Kill(true); } catch { } throw new TimeoutException("git 命令执行超时"); }
        return (stdout.GetAwaiter().GetResult().Trim(), p.ExitCode, stderr.GetAwaiter().GetResult().Trim());
    }

    private static List<string> GetAll(string key)
    {
        var (output, code, err) = Run("config", "--global", "--get-all", key);
        if (code == 1) return new List<string>();
        if (code != 0) throw new InvalidOperationException($"读取 Git 配置失败: {err}");
        if (output.Length == 0) return new List<string> { "" };
        return output.Replace("\r\n", "\n").Split('\n').ToList();
    }

    private static void Set(string key, string value)
    {
        var (_, code, err) = Run("config", "--global", "--replace-all", key, value);
        if (code != 0) throw new InvalidOperationException($"写入 Git 配置失败: {err}");
    }

    private static void UnsetAll(string key)
    {
        var (_, code, err) = Run("config", "--global", "--unset-all", key);
        if (code != 0 && code != 1 && code != 5) throw new InvalidOperationException($"清除 Git 配置失败: {err}");
    }

    private static void Add(string key, string value)
    {
        var (_, code, err) = Run("config", "--global", "--add", key, value);
        if (code != 0) throw new InvalidOperationException($"恢复 Git 配置失败: {err}");
    }

    private sealed class Backup
    {
        public string ProxyUrl { get; set; } = "";
        public Dictionary<string, List<string>> Values { get; set; } = new();
    }

    private static string BackupPath(string dataDir) => Path.Combine(dataDir, "git-proxy-backup.json");
    private static Backup? LoadBackup(string dataDir) => File.Exists(BackupPath(dataDir)) ? JsonSerializer.Deserialize<Backup>(File.ReadAllText(BackupPath(dataDir)), Json.Options) : null;
    private static void SaveBackup(string dataDir, Backup b) => File.WriteAllText(BackupPath(dataDir), JsonSerializer.Serialize(b, Json.Options), new UTF8Encoding(false));

    public static GitInfo Detect(string dataDir, string proxyUrl)
    {
        var info = new GitInfo { Installed = IsInstalled(), ProxyUrl = proxyUrl, Domains = Domains.ToList(), BackedUp = File.Exists(BackupPath(dataDir)) };
        if (!info.Installed) return info;
        try { info.Managed = GetAll(KeyFor("github.com")).Any(v => v == proxyUrl); } catch { }
        return info;
    }

    public static GitInfo Apply(string dataDir, string proxyUrl)
    {
        if (!IsInstalled()) throw new InvalidOperationException("未检测到 Git，请先安装 Git 或直接使用代理地址");
        var backup = LoadBackup(dataDir);
        if (backup is null)
        {
            backup = new Backup { ProxyUrl = proxyUrl };
            foreach (var d in Domains) backup.Values[KeyFor(d)] = GetAll(KeyFor(d));
            SaveBackup(dataDir, backup);
        }
        else
        {
            backup.ProxyUrl = proxyUrl;
            SaveBackup(dataDir, backup);
        }
        try
        {
            foreach (var d in Domains) Set(KeyFor(d), proxyUrl);
        }
        catch
        {
            try { RestoreBackup(backup); } catch { }
            throw;
        }
        return Detect(dataDir, proxyUrl);
    }

    private static void RestoreBackup(Backup backup)
    {
        foreach (var d in Domains)
        {
            var key = KeyFor(d);
            UnsetAll(key);
            if (backup.Values.TryGetValue(key, out var vals))
                foreach (var v in vals) Add(key, v);
        }
    }

    public static GitInfo Revert(string dataDir, string proxyUrl)
    {
        if (!IsInstalled()) throw new InvalidOperationException("未检测到 Git");
        var backup = LoadBackup(dataDir);
        foreach (var d in Domains)
        {
            var key = KeyFor(d);
            var current = GetAll(key);
            List<string> target;
            if (backup != null && backup.Values.TryGetValue(key, out var old)) target = old;
            else target = current.Where(v => v != proxyUrl).ToList();
            if (current.SequenceEqual(target)) continue;
            UnsetAll(key);
            foreach (var v in target) Add(key, v);
        }
        try { File.Delete(BackupPath(dataDir)); } catch { }
        return Detect(dataDir, proxyUrl);
    }
}

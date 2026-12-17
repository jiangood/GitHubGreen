using System.Text;
using System.Text.RegularExpressions;

namespace GitHubGreen.Core;

public static class HostsService
{
    public const string StartMarker = "# GitHubGreen Start";
    public const string EndMarker = "# GitHubGreen End";
    private static readonly Regex HostRegex = new("^[a-z0-9]([a-z0-9.-]*[a-z0-9])?$", RegexOptions.Compiled);

    public static string DefaultPath()
    {
        var root = Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows";
        return Path.Combine(root, "System32", "drivers", "etc", "hosts");
    }

    public static string BuildBlock(IEnumerable<DomainResult> domains, long nowMs)
    {
        var sb = new StringBuilder();
        sb.Append(StartMarker).Append('\n');
        sb.Append("# Updated: ").Append(DateTimeOffset.FromUnixTimeMilliseconds(nowMs).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ")).Append('\n');
        sb.Append("# Managed by GitHubGreen. Edits inside this block are overwritten.\n");
        var seen = new HashSet<string>();
        foreach (var d in domains)
        {
            if (!d.Ok || string.IsNullOrEmpty(d.Ip) || !NetUtil.IsIpv4(d.Ip)) continue;
            var host = d.Domain.Trim().ToLowerInvariant();
            if (!HostRegex.IsMatch(host) || !seen.Add(host)) continue;
            sb.Append(d.Ip.PadRight(15)).Append(' ').Append(host).Append('\n');
        }
        sb.Append(EndMarker).Append('\n');
        return sb.ToString();
    }

    public static int ValidateBlock(string block)
    {
        var lines = block.Replace("\r\n", "\n").Trim().Split('\n');
        if (lines.Length < 3 || lines[0].Trim() != StartMarker || lines[^1].Trim() != EndMarker) throw new ArgumentException("hosts 区块缺少起止标记");
        int entries = 0;
        foreach (var line in lines.Skip(1).Take(lines.Length - 2))
        {
            var t = line.Trim();
            if (t.Length == 0 || t.StartsWith('#')) continue;
            var f = t.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (f.Length != 2) throw new ArgumentException($"hosts 区块包含无效行: {t}");
            if (!NetUtil.IsIpv4(f[0])) throw new ArgumentException($"hosts 区块包含无效 IP: {f[0]}");
            if (!HostRegex.IsMatch(f[1].ToLowerInvariant())) throw new ArgumentException($"hosts 区块包含无效域名: {f[1]}");
            entries++;
        }
        if (entries == 0) throw new ArgumentException("hosts 区块中没有可用条目");
        return entries;
    }

    private static (List<string> lines, string eol, bool bom) Normalize(string text)
    {
        bool bom = text.StartsWith('\uFEFF');
        if (bom) text = text[1..];
        var eol = text.Contains("\r\n") || text.Length == 0 ? "\r\n" : "\n";
        var body = text.Replace("\r\n", "\n").Replace('\r', '\n');
        return (body.Split('\n').ToList(), eol, bom);
    }

    private static (int start, int end) FindBlock(List<string> lines)
    {
        int start = -1;
        for (int i = 0; i < lines.Count; i++)
            if (lines[i].Trim() == StartMarker) { start = i; break; }
        if (start < 0) return (-1, -1);
        for (int i = start + 1; i < lines.Count; i++)
            if (lines[i].Trim() == EndMarker) return (start, i);
        return (start, lines.Count - 1);
    }

    private static List<string> StripBlock(List<string> lines)
    {
        var result = new List<string>(lines);
        while (true)
        {
            var (s, e) = FindBlock(result);
            if (s < 0) break;
            result.RemoveRange(s, e - s + 1);
        }
        while (result.Count > 0 && result[^1].Trim().Length == 0) result.RemoveAt(result.Count - 1);
        return result;
    }

    public static bool HasManagedBlock(string content)
    {
        var (lines, _, _) = Normalize(content);
        return FindBlock(lines).start >= 0;
    }

    public static (int entries, long updatedAt) ManagedInfo(string content)
    {
        var (lines, _, _) = Normalize(content);
        var (s, e) = FindBlock(lines);
        if (s < 0) return (0, 0);
        int entries = 0;
        long updated = 0;
        for (int i = s + 1; i < e; i++)
        {
            var t = lines[i].Trim();
            if (t.StartsWith("# Updated:") && DateTimeOffset.TryParse(t["# Updated:".Length..].Trim(), out var dto)) updated = dto.ToUnixTimeMilliseconds();
            if (t.Length == 0 || t.StartsWith('#')) continue;
            if (t.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length >= 2) entries++;
        }
        return (entries, updated);
    }

    public static string RemoveManagedBlock(string original)
    {
        if (!HasManagedBlock(original)) return original;
        var (lines, eol, bom) = Normalize(original);
        var rest = StripBlock(lines);
        var outText = string.Join(eol, rest);
        if (outText.Length > 0) outText += eol;
        return bom ? "\uFEFF" + outText : outText;
    }

    public static string UpsertManagedBlock(string original, string block)
    {
        var (lines, eol, bom) = Normalize(original);
        var rest = StripBlock(lines);
        var blockLines = block.Replace("\r\n", "\n").Trim().Split('\n');
        var outText = string.Join(eol, rest);
        if (outText.Length > 0) outText += eol + eol;
        outText += string.Join(eol, blockLines) + eol;
        return bom ? "\uFEFF" + outText : outText;
    }

    public static bool CanWrite(string hostsPath)
    {
        try
        {
            using var fs = new FileStream(hostsPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
            return true;
        }
        catch { return false; }
    }

    public static string ReadHosts(string path) => File.Exists(path) ? File.ReadAllText(path) : "";

    public static List<BackupInfo> ListBackups(string backupsDir)
    {
        if (!Directory.Exists(backupsDir)) return new List<BackupInfo>();
        return Directory.EnumerateFiles(backupsDir, "*.bak")
            .Select(p => new FileInfo(p))
            .OrderByDescending(f => f.Name)
            .Select(f => new BackupInfo { Name = f.Name, Size = f.Length, ModTime = new DateTimeOffset(f.LastWriteTimeUtc).ToUnixTimeMilliseconds() })
            .ToList();
    }

    public static string CreateBackup(string backupsDir, string content)
    {
        Directory.CreateDirectory(backupsDir);
        var name = $"hosts-{DateTime.Now:yyyyMMdd-HHmmss.fff}.bak";
        int i = 1;
        while (File.Exists(Path.Combine(backupsDir, name))) name = $"hosts-{DateTime.Now:yyyyMMdd-HHmmss.fff}-{i++}.bak";
        File.WriteAllText(Path.Combine(backupsDir, name), content, new UTF8Encoding(false));
        var all = ListBackups(backupsDir);
        foreach (var old in all.Skip(30)) { try { File.Delete(Path.Combine(backupsDir, old.Name)); } catch { } }
        return name;
    }

    public static string WriteWithBackup(string backupsDir, string hostsPath, string newContent)
    {
        var current = ReadHosts(hostsPath);
        var backup = CreateBackup(backupsDir, current);
        try { File.WriteAllText(hostsPath, newContent, new UTF8Encoding(false)); }
        catch
        {
            try { File.WriteAllText(hostsPath, current, new UTF8Encoding(false)); } catch { }
            throw;
        }
        return backup;
    }

    public static void ValidateContent(string content)
    {
        if (Encoding.UTF8.GetByteCount(content) > 4 << 20) throw new ArgumentException("hosts 内容超过大小限制");
        if (content.Contains('\0')) throw new ArgumentException("hosts 内容包含非法字符");
        if (!HasManagedBlock(content)) return;
        var (lines, _, _) = Normalize(content);
        var (s, e) = FindBlock(lines);
        if (s < 0 || e >= lines.Count || lines[e].Trim() != EndMarker) throw new ArgumentException("hosts 标记区块缺少结束标记");
        ValidateBlock(string.Join("\n", lines.Skip(s).Take(e - s + 1)));
    }

    public static (bool ok, string error) ApplyPendingFile(string pendingPath, string hostsPath, string backupsDir, string statusPath)
    {
        try
        {
            var content = File.ReadAllText(pendingPath);
            ValidateContent(content);
            WriteWithBackup(backupsDir, hostsPath, content);
            File.WriteAllText(statusPath, System.Text.Json.JsonSerializer.Serialize(new { ok = true }), new UTF8Encoding(false));
            try { File.Delete(pendingPath); } catch { }
            return (true, "");
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(statusPath, System.Text.Json.JsonSerializer.Serialize(new { ok = false, error = ex.Message }), new UTF8Encoding(false)); } catch { }
            return (false, ex.Message);
        }
    }

    public static string FormatBackupName(string name)
    {
        var m = Regex.Match(name, @"^hosts-(\d{4})(\d{2})(\d{2})-(\d{2})(\d{2})(\d{2})");
        return m.Success ? $"{m.Groups[1].Value}-{m.Groups[2].Value}-{m.Groups[3].Value} {m.Groups[4].Value}:{m.Groups[5].Value}:{m.Groups[6].Value}" : name;
    }
}

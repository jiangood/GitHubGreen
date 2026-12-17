using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;

namespace GitHubGreen.Core;

public sealed class DownloadManager
{
    private readonly string _dir;
    private readonly Func<List<Mirror>> _mirrorsFn;
    private readonly Action _onChange;
    private readonly object _gate = new();
    private readonly List<DownloadTask> _tasks = new();
    private readonly Dictionary<string, CancellationTokenSource> _cts = new();

    public DownloadManager(string dir, Func<List<Mirror>> mirrorsFn, Action onChange)
    {
        _dir = dir;
        _mirrorsFn = mirrorsFn;
        _onChange = onChange;
        Directory.CreateDirectory(dir);
    }

    public void Load(IEnumerable<DownloadTask> tasks)
    {
        lock (_gate)
        {
            foreach (var t in tasks)
            {
                if (t.Status is "downloading" or "queued")
                {
                    t.Status = "failed";
                    t.Error = "上次运行中断，可点击重试";
                    t.Speed = 0;
                    t.FinishedAt = TimeUtil.NowMs();
                    try { if (File.Exists(t.Path + ".part")) File.Delete(t.Path + ".part"); } catch { }
                }
                _tasks.Add(t);
            }
        }
    }

    public List<DownloadTask> Snapshot()
    {
        lock (_gate) return _tasks.Select(Clone).ToList();
    }

    private static DownloadTask Clone(DownloadTask t) => new()
    {
        Id = t.Id, Url = t.Url, MirrorChoice = t.MirrorChoice, Filename = t.Filename, Path = t.Path, Source = t.Source,
        SourceUrl = t.SourceUrl, Status = t.Status, Total = t.Total, Done = t.Done, Speed = t.Speed, Error = t.Error,
        CreatedAt = t.CreatedAt, FinishedAt = t.FinishedAt,
    };

    private DownloadTask? Find(string id) => _tasks.FirstOrDefault(t => t.Id == id);

    public DownloadTask Start(string rawInput, string mirrorInput)
    {
        var raw = MirrorLogic.NormalizeUserUrl(rawInput);
        var choice = string.IsNullOrWhiteSpace(mirrorInput) ? "auto" : mirrorInput;
        if (choice != "auto" && choice != "direct" && _mirrorsFn().All(m => m.Id != choice)) throw new ArgumentException("所选下载镜像不存在");
        var filename = FileNameFromUrl(raw);
        lock (_gate)
        {
            var path = UniquePath(filename);
            var task = new DownloadTask
            {
                Id = "dl-" + TimeUtil.NowMs().ToString("x") + "-" + Guid.NewGuid().ToString("N").Substring(0, 6),
                Url = raw, MirrorChoice = choice, Filename = Path.GetFileName(path), Path = path, Status = "downloading", CreatedAt = TimeUtil.NowMs(),
            };
            _tasks.Insert(0, task);
            var cts = new CancellationTokenSource();
            _cts[task.Id] = cts;
            var id = task.Id;
            _ = Task.Run(() => RunAsync(id, cts.Token));
            _onChange();
            return Clone(task);
        }
    }

    public void Cancel(string id)
    {
        lock (_gate) { if (_cts.TryGetValue(id, out var cts)) { try { cts.Cancel(); } catch { } } }
    }

    public DownloadTask Retry(string id)
    {
        lock (_gate)
        {
            var t = Find(id) ?? throw new ArgumentException("下载任务不存在");
            if (t.Status == "downloading") throw new InvalidOperationException("任务正在下载中");
            var canonical = MirrorLogic.NormalizeUserUrl(t.Url);
            var newPath = UniquePath(FileNameFromUrl(canonical));
            t.Filename = Path.GetFileName(newPath);
            t.Path = newPath;
            t.Status = "downloading"; t.Total = 0; t.Done = 0; t.Speed = 0; t.Error = ""; t.Source = ""; t.SourceUrl = "";
            t.CreatedAt = TimeUtil.NowMs(); t.FinishedAt = 0;
            var cts = new CancellationTokenSource();
            _cts[id] = cts;
            _ = Task.Run(() => RunAsync(id, cts.Token));
            _onChange();
            return Clone(t);
        }
    }

    public void Remove(string id)
    {
        DownloadTask? task;
        lock (_gate)
        {
            task = Find(id);
            if (task is null) return;
            if (_cts.TryGetValue(id, out var cts)) { try { cts.Cancel(); } catch { } _cts.Remove(id); }
            _tasks.Remove(task);
        }
        try { if (File.Exists(task.Path + ".part")) File.Delete(task.Path + ".part"); } catch { }
        _onChange();
    }

    private List<(string Url, string Label)> Candidates(string raw, string choice)
    {
        var direct = (raw, "直连");
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var u) || !MirrorLogic.IsGitHubHost(u.Host) || choice == "direct")
            return new List<(string, string)> { direct };
        var mirrors = _mirrorsFn();
        var ordered = choice == "auto"
            ? mirrors.Where(m => m.Ok).OrderBy(m => m.LatencyMs).ToList()
            : mirrors.Where(m => m.Id == choice).ToList();
        var list = ordered.Select(m => (m.Template.Replace("{url}", raw), m.Name)).ToList();
        list.Add(direct);
        return list;
    }

    private void Update(string id, Action<DownloadTask> fn)
    {
        lock (_gate) { var t = Find(id); if (t != null) fn(t); }
    }

    private async Task RunAsync(string id, CancellationToken ct)
    {
        string raw, choice, finalPath;
        lock (_gate)
        {
            var t = Find(id);
            if (t is null) return;
            raw = t.Url; choice = t.MirrorChoice; finalPath = t.Path;
        }
        var errors = new List<string>();
        foreach (var cand in Candidates(raw, choice))
        {
            if (ct.IsCancellationRequested) { FinishCanceled(id, finalPath); return; }
            Update(id, t => { t.Source = cand.Label; t.SourceUrl = cand.Url; t.Total = 0; t.Done = 0; t.Speed = 0; });
            _onChange();
            try
            {
                await DownloadOnceAsync(id, cand.Url, finalPath, ct).ConfigureAwait(false);
                lock (_gate)
                {
                    var t = Find(id);
                    if (t != null)
                    {
                        t.Status = "done";
                        t.Total = t.Total > 0 ? t.Total : t.Done;
                        t.Done = t.Total;
                        t.Speed = 0; t.Error = ""; t.FinishedAt = TimeUtil.NowMs();
                    }
                    _cts.Remove(id);
                }
                _onChange();
                return;
            }
            catch (Exception ex)
            {
                if (ct.IsCancellationRequested) { FinishCanceled(id, finalPath); return; }
                errors.Add(cand.Label + ": " + NetUtil.ShortError(ex));
                try { if (File.Exists(finalPath + ".part")) File.Delete(finalPath + ".part"); } catch { }
            }
        }
        var last = errors.LastOrDefault() ?? "没有可用通道";
        if (last.Length > 160) last = last.Substring(0, 160) + "…";
        lock (_gate)
        {
            var t = Find(id);
            if (t != null)
            {
                t.Status = "failed"; t.Speed = 0; t.Error = "下载失败（" + last + "）"; t.FinishedAt = TimeUtil.NowMs();
            }
            _cts.Remove(id);
        }
        _onChange();
    }

    private void FinishCanceled(string id, string finalPath)
    {
        try { if (File.Exists(finalPath + ".part")) File.Delete(finalPath + ".part"); } catch { }
        lock (_gate)
        {
            var t = Find(id);
            if (t != null && t.Status == "downloading")
            {
                t.Status = "canceled"; t.Speed = 0; t.Error = ""; t.FinishedAt = TimeUtil.NowMs();
            }
            _cts.Remove(id);
        }
        _onChange();
    }

    private async Task DownloadOnceAsync(string id, string url, string finalPath, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("User-Agent", $"GitHubGreen/{AppInfo.Version} Windows");
        req.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
        using var resp = await NetUtil.Shared.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (resp.StatusCode != HttpStatusCode.OK && resp.StatusCode != HttpStatusCode.PartialContent) throw new HttpRequestException($"HTTP {(int)resp.StatusCode}");
        var total = resp.Content.Headers.ContentLength ?? 0;
        var part = finalPath + ".part";
        using var input = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
        using var output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, true);
        var buf = new byte[64 * 1024];
        long done = 0, lastDone = 0;
        var lastTick = TimeUtil.TickMs();
        var lastPersist = lastTick;
        Update(id, t => { t.Total = total; t.Done = 0; t.Speed = 0; });
        while (true)
        {
            var n = await input.ReadAsync(buf, 0, buf.Length, ct).ConfigureAwait(false);
            if (n <= 0) break;
            await output.WriteAsync(buf, 0, n, ct).ConfigureAwait(false);
            done += n;
            var now = TimeUtil.TickMs();
            var elapsed = now - lastTick;
            long? speed = null;
            if (elapsed >= 300) { speed = (long)((done - lastDone) * 1000.0 / Math.Max(1, elapsed)); lastTick = now; lastDone = done; }
            lock (_gate) { var t = Find(id); if (t != null) { t.Done = done; if (speed.HasValue) t.Speed = speed.Value; } }
            if (now - lastPersist >= 1200) { lastPersist = now; _onChange(); }
        }
        await output.FlushAsync(ct).ConfigureAwait(false);
        if (total > 0 && done != total) throw new IOException($"下载不完整（{done}/{total} 字节）");
        output.Close();
        Compat.MoveReplace(part, finalPath);
    }

    private string UniquePath(string filename)
    {
        var ext = Path.GetExtension(filename);
        var stem = Path.GetFileNameWithoutExtension(filename);
        for (int i = 0; i < 10000; i++)
        {
            var name = i == 0 ? filename : $"{stem} ({i}){ext}";
            var candidate = Path.Combine(_dir, name);
            if (File.Exists(candidate) || File.Exists(candidate + ".part")) continue;
            if (_tasks.Any(t => t.Path == candidate && t.Status == "downloading")) continue;
            return candidate;
        }
        return Path.Combine(_dir, $"{TimeUtil.NowMs()}-{filename}");
    }

    public static string SanitizeFilename(string input)
    {
        var cleaned = new string(input.Trim().Select(ch => char.IsControl(ch) || ch < 32 || ch == 127 || "<>:\"/\\|?*".IndexOf(ch) >= 0 ? '_' : ch).ToArray());
        cleaned = cleaned.Trim().TrimEnd('.', ' ');
        if (cleaned.Length == 0 || cleaned == "." || cleaned == "..") return "github-download";
        if (cleaned.Length > 120)
        {
            var ext = Path.GetExtension(cleaned);
            if (ext.Length > 12) ext = "";
            cleaned = cleaned.Substring(0, 120 - ext.Length) + ext;
        }
        var baseName = Path.GetFileNameWithoutExtension(cleaned).ToUpperInvariant();
        if (baseName is "CON" or "PRN" or "AUX" or "NUL" || Regex.IsMatch(baseName, "^(COM|LPT)[1-9]$")) cleaned = "_" + cleaned;
        return cleaned;
    }

    public static string FileNameFromUrl(string canonicalUrl)
    {
        var path = Uri.TryCreate(canonicalUrl, UriKind.Absolute, out var u) ? u.AbsolutePath : "";
        if (string.IsNullOrEmpty(path) || path.EndsWith("/")) return "github-download";
        var seg = Uri.UnescapeDataString(path.Substring(path.LastIndexOf('/') + 1));
        return SanitizeFilename(seg);
    }
}

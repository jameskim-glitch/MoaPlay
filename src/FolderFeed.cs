namespace MoaPlay;

internal sealed record FolderPolicy(string[] Roots, string[] Excluded)
{
    internal static readonly FolderPolicy Off = new([], []);
    internal bool Watches(string path) => Roots.Any(root => Below(path, root)) && !Excluded.Any(x => Below(path, x));
    internal static bool Below(string path, string root) =>
        path.Equals(root, StringComparison.OrdinalIgnoreCase) || path.StartsWith(Library.Inside(root), StringComparison.OrdinalIgnoreCase);
    internal FolderPolicy For(IEnumerable<string> registered)
    {
        var paths = registered.Select(Library.FolderName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var roots = Roots.Where(paths.Contains).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(r => r.Length).ToArray();
        var exclude = Excluded.Where(e => roots.Any(r => Below(e, r))).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return new(roots, exclude);
    }

    internal FolderPolicy Remap(IEnumerable<FolderMove> changes)
    {
        var ordered = changes.OrderByDescending(x => x.Old.Length).ToArray();
        string Move(string path) => ordered.FirstOrDefault(m => Below(path, m.Old)) is { } m ? m.Target + path[m.Old.Length..] : path;
        return new(Roots.Select(Move).ToArray(), Excluded.Select(Move).ToArray());
    }
}

internal sealed record FolderFile(string Key, string PathName, long Bytes, long Stamp, string? Sample, bool Lost, string[] Tracks, bool Held = false);
internal sealed record FolderDelta(List<Movie> Ready, List<FolderFile> Missing, bool Retry, int Skipped);
internal sealed class FolderFeed(FolderPolicy policy) : IDisposable
{
    static readonly StringComparer Same = StringComparer.OrdinalIgnoreCase;
    static readonly HashSet<string> subtitles = new([".srt", ".vtt", ".ass", ".ssa", ".smi"], Same);
    static readonly FileAttributes Skip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System;
    readonly List<FileSystemWatcher> watchers = [];
    readonly CancellationTokenSource stop = new();
    readonly object gate = new();
    long dirty = 1, nextCheck;
    int repairs;
    volatile bool disposed;
    HashSet<string> signaled = new(Same);
    bool verifyAll;
    internal FolderPolicy Policy => policy;
    internal CancellationToken Token => stop.Token;
    internal bool Due
    {
        get
        {
            long at = Volatile.Read(ref dirty);
            return !disposed && (at > 0 ? Environment.TickCount64 >= at : Environment.TickCount64 >= nextCheck);
        }
    }
    internal void Request(int wait = 1600) => Interlocked.Exchange(ref dirty, Environment.TickCount64 + wait);

    void MarkFile(string path)
    {
        // A writer may preserve both the size and the modification time.
        // Keep its file name until the next stable read. Bound a burst of events.
        lock (gate)
        {
            if (disposed || verifyAll) return;
            if (signaled.Count >= 4096) { verifyAll = true; signaled.Clear(); }
            else signaled.Add(path);
        }
    }

    void Attach()
    {
        // Network drives may take a long time to answer. Never hold the UI's
        // disposal lock while probing, enabling or disposing a watcher.
        FileSystemWatcher[] reset = [];
        lock (gate)
        {
            if (disposed) return;
            if (Interlocked.Exchange(ref repairs, 0) != 0)
            {
                reset = [.. watchers];
                watchers.Clear();
                verifyAll = true;
            }
        }
        foreach (var watcher in reset) watcher.Dispose();
        foreach (string root in policy.Roots)
        {
            lock (gate)
            {
                if (disposed) return;
                if (watchers.Any(w => FolderPolicy.Below(root, w.Path))) continue;
            }
            if (!Directory.Exists(root) || disposed) continue;
            FileSystemWatcher? w = null;
            try
            {
                w = new FileSystemWatcher(root)
                {
                    IncludeSubdirectories = true,
                    InternalBufferSize = 32768,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.LastWrite
                };
                void Notify(object sender, FileSystemEventArgs e)
                {
                    bool movie = Scanner.Video(e.FullPath);
                    if (e.ChangeType == WatcherChangeTypes.Changed && !movie &&
                        !subtitles.Contains(Path.GetExtension(e.FullPath))) return;
                    if (policy.Watches(e.FullPath) || e is RenamedEventArgs old && policy.Watches(old.OldFullPath))
                    {
                        if (movie) MarkFile(e.FullPath);
                        Request();
                    }
                }
                w.Created += Notify;
                w.Changed += Notify;
                w.Renamed += Notify;
                w.Deleted += Notify;
                w.Error += (_, _) => { Interlocked.Exchange(ref repairs, 1); Request(3000); };
                w.EnableRaisingEvents = true;
                lock (gate)
                    if (!disposed) { watchers.Add(w); w = null; }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception)
            {
                if (!disposed) Paths.Log("folder-watch", ex);
            }
            finally { w?.Dispose(); }
        }
        lock (gate)
            nextCheck = Environment.TickCount64 + (policy.Roots.Any(r => !watchers.Any(w => FolderPolicy.Below(r, w.Path))) ? 30000 : 600000);
    }

    internal async Task<FolderDelta> Read(FolderFile[] existing, CancellationToken ct)
    {
        Interlocked.Exchange(ref dirty, 0);
        Attach();
        ct.ThrowIfCancellationRequested();
        HashSet<string> touched;
        bool verify;
        lock (gate)
        {
            touched = signaled;
            signaled = new(Same);
            verify = verifyAll;
            verifyAll = false;
        }
        var old = existing.ToDictionary(x => x.PathName, Same);
        var paths = new Stack<string>(policy.Roots.Where(Directory.Exists));
        var seen = new HashSet<string>(Same);
        var connected = new HashSet<string>(Same);
        var unreadable = new HashSet<string>(Same);
        var files = new HashSet<string>(Same);
        var candidates = new List<(FileInfo Info, long Size, long Stamp, List<SubtitleTrack> Tracks, bool Check)>();
        bool retry = false;
        int skipped = 0;
        while (paths.TryPop(out var dir))
        {
            ct.ThrowIfCancellationRequested();
            if (!policy.Watches(dir) || !seen.Add(dir)) continue;
            try
            {
                var list = new DirectoryInfo(dir).EnumerateFileSystemInfos("*", new EnumerationOptions
                {
                    IgnoreInaccessible = false, RecurseSubdirectories = false, AttributesToSkip = Skip
                }).ToArray();
                connected.Add(dir);
                var sidecars = new FolderIndex();
                bool anySubs = list.Any(f => subtitles.Contains(f.Extension));
                foreach (var info in list)
                {
                    ct.ThrowIfCancellationRequested();
                    if (info is DirectoryInfo child) { paths.Push(child.FullName); continue; }
                    if (info is not FileInfo f || !Scanner.Video(f.Name) || !files.Add(f.FullName)) continue;
                    if (f.Length == 0) { skipped++; continue; }
                    var before = old.GetValueOrDefault(f.FullName);
                    if (before?.Held == true) continue;
                    bool changed = before == null || before.Lost || before.Bytes != f.Length || before.Stamp != f.LastWriteTimeUtc.Ticks;
                    if (!changed && before!.Sample != null && (verify || touched.Contains(f.FullName)))
                    {
                        var sample = MediaIdentity.Sample(f.FullName, f.Length, f.LastWriteTimeUtc.Ticks);
                        if (sample == null) { retry = true; MarkFile(f.FullName); continue; }
                        changed = sample != before.Sample;
                    }
                    var tracks = anySubs ? sidecars.FindTracks(f.FullName) : [];
                    if (!changed && !tracks.Any(track => !before!.Tracks.Contains(track.File, Same))) continue;
                    candidates.Add((f, f.Length, f.LastWriteTimeUtc.Ticks, tracks, changed));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            { unreadable.Add(dir); skipped++; }
        }

        // An unavailable drive or an unreadable directory is not a deletion.
        var roots = policy.Roots.Where(connected.Contains).ToArray();
        var missing = old.Values.Where(x => !files.Contains(x.PathName) && policy.Watches(x.PathName) &&
            roots.Any(r => FolderPolicy.Below(x.PathName, r)) && !unreadable.Any(d => FolderPolicy.Below(x.PathName, d)) &&
            !File.Exists(x.PathName)).ToList();
        var ready = new List<Movie>();
        var index = new FolderIndex();
        if (candidates.Count > 0) await Task.Delay(1750, ct).ConfigureAwait(false);
        foreach (var (file, bytes, stamp, tracks, check) in candidates)
        {
            ct.ThrowIfCancellationRequested();
            if (ready.Count >= 80) { retry = true; if (touched.Contains(file.FullName) || verify) MarkFile(file.FullName); continue; }
            try
            {
                file.Refresh();
                if (!file.Exists || file.Length != bytes || file.LastWriteTimeUtc.Ticks != stamp || (file.Attributes & Skip) != 0)
                { retry = true; MarkFile(file.FullName); continue; }
                using var reading = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read);
                foreach (var track in tracks)
                {
                    using var sub = new FileStream(track.File, FileMode.Open, FileAccess.Read, FileShare.Read);
                    if (sub.Length == 0) throw new IOException();
                }
                Movie? m = Scanner.Collect([file.FullName], ct, index: index).Movies.SingleOrDefault();
                if (m?.FileSample == null) { retry = true; MarkFile(file.FullName); continue; }
                if (check)
                {
                    var data = await Media.Probe(m.FilePath, ct).ConfigureAwait(false);
                    if (data.Width <= 0 || data.Height <= 0 || data.Duration <= 0) { skipped++; continue; }
                    m.Width = data.Width;
                    m.Height = data.Height;
                    m.Duration = data.Duration;
                }
                ready.Add(m);
            }
            catch (IOException) { skipped++; retry = true; MarkFile(file.FullName); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { skipped++; }
            catch (Exception e) when (e is UnauthorizedAccessException or ArgumentException or InvalidDataException or System.Text.Json.JsonException) { skipped++; }
        }
        return new(ready, missing, retry, skipped);
    }

    public void Dispose()
    {
        FileSystemWatcher[] active;
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            active = [.. watchers];
            watchers.Clear();
            signaled.Clear();
        }
        stop.Cancel();
        foreach (var watcher in active) watcher.Dispose();
        stop.Dispose();
    }
}

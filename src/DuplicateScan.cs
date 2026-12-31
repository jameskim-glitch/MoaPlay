using System.Numerics;
using System.Security.Cryptography;

namespace MoaPlay;

internal sealed record ScannedVideo(string Key, string Title, string Path, long Size, long Stamp,
    double Duration, int Width, int Height)
{
    internal bool StillMatches()
    {
        try { return new FileInfo(Path) is { Exists: true } f && f.Length == Size && f.LastWriteTimeUtc.Ticks == Stamp; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
internal sealed record DuplicateGroup(ScannedVideo[] Files, bool Exact, int Matches);
internal sealed record DuplicateReport(int Checked, int Skipped, DuplicateGroup[] Groups);

internal static class DuplicateScan
{
    internal static readonly double[] Positions = [.11, .26, .39, .56, .73, .88];
    sealed record Sample(ulong Shape, byte[] Luma, int Blue, int Green, int Red);
    sealed class Clip(ScannedVideo file)
    {
        internal ScannedVideo File = file;
        internal Sample[]? Samples;
        internal bool Grouped, Bad;
    }

    // Compare a small signature first. Only matching size + sample groups
    // require a sequential full-file pass to establish byte identity.
    static async Task<string> Digest(ScannedVideo file, bool full, Action<long>? report, CancellationToken ct)
    {
        await using var stream = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536,
            FileOptions.Asynchronous | (full ? FileOptions.SequentialScan : FileOptions.RandomAccess));
        if (stream.Length != file.Size) throw new IOException("검사 중 파일 크기가 바뀌었습니다.");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        if (!full && file.Size > 3 * 65536)
        {
            var buffer = new byte[65536];
            foreach (long at in new[] { 0, (file.Size - buffer.Length) / 2, file.Size - buffer.Length })
            {
                stream.Position = at;
                await stream.ReadExactlyAsync(buffer, ct);
                hash.AppendData(buffer);
            }
        }
        else
        {
            var buffer = new byte[1024 * 1024];
            int length;
            while ((length = await stream.ReadAsync(buffer, ct)) > 0)
            {
                hash.AppendData(buffer, 0, length);
                report?.Invoke(length);
            }
        }
        if (!file.StillMatches()) throw new IOException("검사 중 파일이 바뀌었습니다.");
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    static Sample Describe(byte[] image)
    {
        var blocks = new byte[16 * 9];
        int r = 0, g = 0, b = 0;
        for (int y = 0; y < 9; y++)
            for (int x = 0; x < 16; x++)
            {
                int l = 0;
                for (int dy = 0; dy < 4; dy++)
                    for (int dx = 0; dx < 4; dx++)
                    {
                        int n = ((4 * y + dy) * VisualSamples.Width + 4 * x + dx) * 3;
                        b += image[n]; g += image[n + 1]; r += image[n + 2];
                        l += 29 * image[n] + 150 * image[n + 1] + 77 * image[n + 2];
                    }
                blocks[y * 16 + x] = (byte)(l >> 12);
            }
        ulong shape = 0;
        for (int i = 0; i < 64; i++)
        {
            int offset = i / 8 * 16 + (i % 8) * 2;
            if (blocks[offset + 1] > blocks[offset] + 3) shape |= 1UL << i;
        }
        int pixels = image.Length / 3;
        return new(shape, blocks, b / pixels, g / pixels, r / pixels);
    }

    static bool Similar(Sample a, Sample b)
    {
        if (Math.Max(Math.Abs(a.Blue - b.Blue), Math.Max(Math.Abs(a.Green - b.Green), Math.Abs(a.Red - b.Red))) > 24)
            return false;
        int difference = 0;
        for (int i = 0; i < a.Luma.Length; i++) difference += Math.Abs(a.Luma[i] - b.Luma[i]);
        return difference <= 7 * a.Luma.Length ||
            difference <= 16 * a.Luma.Length && BitOperations.PopCount(a.Shape ^ b.Shape) <= 13;
    }

    static int Matches(Sample[] a, Sample[] b)
    {
        int n = 0;
        Sample? first = null;
        bool varied = false;
        for (int i = 0; i < a.Length; i++)
        {
            if (!Similar(a[i], b[i])) continue;
            n++;
            if (first == null) first = a[i];
            else if (!Similar(first, a[i])) varied = true;
        }
        // Identical title slates, black frames or an album cover are insufficient.
        return varied ? n : 0;
    }

    static bool Recoverable(Exception ex, CancellationToken ct) => !ct.IsCancellationRequested &&
        ex is IOException or InvalidDataException or UnauthorizedAccessException or OperationCanceledException or ArgumentException;

    internal static async Task<DuplicateReport> Scan(Movie[] items, bool compareScenes, IProgress<double> progress, CancellationToken ct)
    {
        var skips = new HashSet<string>();
        var clips = new List<Clip>();
        var groups = new List<DuplicateGroup>();
        var collapsed = new HashSet<Clip>();
        long last = 0;
        void Progress(double value)
        {
            if (Environment.TickCount64 - last < 150 && value < 1) return;
            progress.Report(Math.Clamp(value, 0, 1));
            last = Environment.TickCount64;
        }
        foreach (var item in items.DistinctBy(m => m.FilePath, StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var info = new FileInfo(item.FilePath);
                if (!info.Exists || info.Length == 0) { skips.Add(item.Key); continue; }
                bool same = info.Length == item.Size && info.LastWriteTimeUtc.Ticks == item.Stamp;
                clips.Add(new(new(item.Key, item.DisplayTitle, item.FilePath, info.Length, info.LastWriteTimeUtc.Ticks,
                    same ? item.Duration : 0, same ? item.Width : 0, same ? item.Height : 0)));
            }
            catch (Exception ex) when (Recoverable(ex, ct)) { skips.Add(item.Key); }
        }
        double share = compareScenes ? .26 : 1;
        var sizes = clips.GroupBy(c => c.File.Size).Where(g => g.Count() >= 2).SelectMany(g => g).ToArray();
        var quick = new List<(Clip Clip, string Digest)>();
        foreach (var clip in sizes)
        {
            ct.ThrowIfCancellationRequested();
            try { quick.Add((clip, await Digest(clip.File, false, null, ct))); }
            catch (Exception ex) when (Recoverable(ex, ct)) { skips.Add(clip.File.Key); }
            Progress(share * .15 * quick.Count / sizes.Length);
        }
        var candidates = quick.GroupBy(q => (q.Clip.File.Size, q.Digest)).Where(g => g.Count() >= 2)
            .SelectMany(g => g).Select(x => x.Clip).ToArray();
        var exact = new List<(Clip Clip, string Digest)>();
        double total = candidates.Sum(c => (double)c.File.Size), read = 0;
        foreach (var clip in candidates)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var hash = await Digest(clip.File, true, n => { read += n; Progress(share * (.15 + .85 * read / total)); }, ct);
                exact.Add((clip, hash));
            }
            catch (Exception ex) when (Recoverable(ex, ct)) { skips.Add(clip.File.Key); }
        }
        foreach (var set in exact.GroupBy(c => c.Digest).Where(g => g.Count() > 1))
        {
            var same = set.Select(x => x.Clip).ToArray();
            groups.Add(new(same.Select(c => c.File).ToArray(), true, 0));
            collapsed.UnionWith(same.Skip(1));
        }
        if (compareScenes)
        {
            var unique = clips.Where(c => !collapsed.Contains(c)).ToArray();
            int probed = 0;
            foreach (var clip in unique)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (clip.File.Duration <= 0 || clip.File.Width <= 0)
                    {
                        var info = await Media.Probe(clip.File.Path, ct);
                        clip.File = clip.File with { Duration = info.Duration, Width = info.Width, Height = info.Height };
                    }
                    if (clip.File.Duration <= 0 || clip.File.Width <= 0) { skips.Add(clip.File.Key); clip.Bad = true; }
                }
                catch (Exception ex) when (Recoverable(ex, ct)) { skips.Add(clip.File.Key); clip.Bad = true; }
                Progress(.26 + .14 * ++probed / unique.Length);
            }
            var ordered = unique.Where(c => !c.Bad).OrderBy(c => c.File.Duration).ToArray();
            async Task<bool> SampleClip(Clip clip)
            {
                if (clip.Bad) return false;
                if (clip.Samples != null) return true;
                try
                {
                    var samples = new List<Sample>();
                    foreach (var part in Positions)
                    {
                        ct.ThrowIfCancellationRequested();
                        await foreach (var image in VisualSamples.Read(clip.File.Path, 0, clip.File.Duration * part, ct))
                            samples.Add(Describe(image));
                    }
                    if (samples.Count == Positions.Length && clip.File.StillMatches())
                    {
                        clip.Samples = samples.ToArray();
                        return true;
                    }
                }
                catch (Exception ex) when (Recoverable(ex, ct)) { }
                skips.Add(clip.File.Key);
                clip.Bad = true;
                return false;
            }
            for (int i = 0; i < ordered.Length; i++)
            {
                ct.ThrowIfCancellationRequested();
                var a = ordered[i];
                Progress(.40 + .60 * i / ordered.Length);
                if (a.Grouped || a.Bad) continue;
                double tolerance = Math.Clamp(a.File.Duration * .003, .4, 3.5);
                var similar = new List<ScannedVideo> { a.File };
                int minimum = Positions.Length;
                for (int j = i + 1; j < ordered.Length; j++)
                {
                    ct.ThrowIfCancellationRequested();
                    var b = ordered[j];
                    if (b.File.Duration - a.File.Duration > tolerance) break;
                    if (b.Grouped || b.Bad) continue;
                    if (!await SampleClip(a)) break;
                    if (!await SampleClip(b)) continue;
                    int hits = Matches(a.Samples!, b.Samples!);
                    if (hits < 4) continue;
                    b.Grouped = true;
                    minimum = Math.Min(minimum, hits);
                    similar.Add(b.File);
                }
                if (similar.Count > 1) groups.Add(new([.. similar], false, minimum));
                a.Samples = null;
            }
        }
        ct.ThrowIfCancellationRequested();
        Progress(1);
        return new(items.Length, skips.Count, [.. groups]);
    }
}

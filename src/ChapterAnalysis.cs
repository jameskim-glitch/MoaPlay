using System.Runtime.CompilerServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MoaPlay;

internal sealed record ChapterPoint(double Time, double Strength, byte[] Pixels)
{
    internal BitmapSource Picture()
    {
        var bitmap = BitmapSource.Create(VisualSamples.Width, VisualSamples.Height, 96, 96, PixelFormats.Bgr24,
            null, Pixels, VisualSamples.Width * 3);
        bitmap.Freeze();
        return bitmap;
    }
}

internal static class VisualSamples
{
    internal const int Width = 64, Height = 36;
    // Always select a video stream, never an attached album cover. Only the
    // small, fixed-size display samples travel back to managed code.
    internal static async IAsyncEnumerable<byte[]> Read(string file, int fps, double? position,
        [EnumeratorCancellation] CancellationToken token)
    {
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(token);
        var ct = timer.Token;
        ct.ThrowIfCancellationRequested();
        string[] seek = position.HasValue ? ["-ss", Media.Num(Math.Max(0, position.Value))] : [];
        string[] limit = position.HasValue ? ["-frames:v", "1"] : [];
        var rate = position.HasValue ? "" : $"fps={fps}:start_time=0:round=up,";
        using var process = Media.Launch(Paths.Ffmpeg, ["-v", "error", "-nostdin", "-threads", "2", "-filter_threads", "1",
            "-protocol_whitelist", "file,pipe,crypto,data", .. seek, "-i", file, "-map", "0:V:0", "-an", "-sn", "-dn",
            "-vf", rate + $"scale={Width}:{Height}:flags=area,setsar=1", .. limit, "-pix_fmt", "bgr24", "-f", "rawvideo", "pipe:1"]);
        using var reg = ct.Register(() => Media.Stop(process));
        try
        {
            var stream = process.StandardOutput.BaseStream;
            while (true)
            {
                timer.CancelAfter(TimeSpan.FromSeconds(40));
                var frame = new byte[Width * Height * 3];
                int n = await stream.ReadAtLeastAsync(frame, frame.Length, false, ct);
                ct.ThrowIfCancellationRequested();
                if (n != frame.Length) break;
                yield return frame;
            }
            await process.WaitForExitAsync(ct);
            if (process.ExitCode != 0) throw new InvalidDataException("영상 장면을 읽을 수 없습니다.");
        }
        finally { Media.Stop(process); }
    }
}

internal static class ChapterAnalysis
{
    internal const int MaxChapters = 500;
    static double Difference(byte[] a, byte[] b)
    {
        Span<int> histogram = stackalloc int[512];
        histogram.Clear();
        int diff = 0;
        static int Bucket(byte[] p, int i) => ((p[i] >> 5) << 6) | ((p[i + 1] >> 5) << 3) | (p[i + 2] >> 5);
        for (int i = 0; i < a.Length; i += 3)
        {
            diff += Math.Abs(a[i] - b[i]) + Math.Abs(a[i + 1] - b[i + 1]) + Math.Abs(a[i + 2] - b[i + 2]);
            histogram[Bucket(a, i)]++;
            histogram[Bucket(b, i)]--;
        }
        int mass = 0;
        foreach (var value in histogram) mass += Math.Abs(value);
        return .56 * diff / (255.0 * a.Length) + .44 * mass * 1.5 / a.Length;
    }

    internal static async Task<ChapterPoint[]> Scan(string path, double duration, IProgress<double> progress, CancellationToken ct)
    {
        if (!double.IsFinite(duration) || duration <= 0) throw new InvalidDataException("영상 길이를 확인해 주세요.");
        int rate = duration <= 600 ? 5 : 2;
        var peaks = new PriorityQueue<ChapterPoint, double>();
        byte[]? prior = null, current = null;
        double left = 0, change = 0;
        int count = 0;
        long last = 0;
        await foreach (var next in VisualSamples.Read(path, rate, null, ct))
        {
            ct.ThrowIfCancellationRequested();
            double right = current == null ? 0 : Difference(current, next);
            // Peaks between two stable views are cuts. Reject single-frame
            // flashes, sustained motion and repeated samples from a static shot.
            if (prior != null && current != null && change >= .09 && change > left && change >= right &&
                Difference(prior, next) >= change * .58)
            {
                double strength = change - .32 * (left + right);
                var point = new ChapterPoint((count - 1d) / rate, strength, current);
                if (peaks.Count < MaxChapters * 4) peaks.Enqueue(point, strength);
                else peaks.EnqueueDequeue(point, strength);
            }
            left = change;
            change = right;
            prior = current;
            current = next;
            count++;
            if (Environment.TickCount64 - last >= 150)
            {
                progress.Report(Math.Min(.995, count / (duration * rate)));
                last = Environment.TickCount64;
            }
        }
        if (count < 3) throw new InvalidDataException("장면을 비교할 수 있는 영상 구간이 부족합니다.");
        progress.Report(1);
        return peaks.UnorderedItems.Select(p => p.Element).OrderByDescending(p => p.Strength).ThenBy(p => p.Time).ToArray();
    }

    internal static ChapterPoint[] Choose(IEnumerable<ChapterPoint> results, double minGap, double threshold, double duration,
        IEnumerable<SceneMark> builtIn)
    {
        var chosen = new List<ChapterPoint>();
        var fixedTimes = builtIn.Select(m => m.Start).ToArray();
        foreach (var point in results.OrderByDescending(s => s.Strength).ThenBy(s => s.Time))
        {
            if (point.Strength < threshold || point.Time < Math.Min(1, minGap * .5) || point.Time >= duration - .35 ||
                fixedTimes.Any(start => Math.Abs(point.Time - start) < .75) ||
                chosen.Any(s => Math.Abs(point.Time - s.Time) + .0005 < minGap)) continue;
            chosen.Add(point);
            if (chosen.Count == MaxChapters) break;
        }
        return chosen.OrderBy(s => s.Time).ToArray();
    }
}

public sealed partial class Movie
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public double[]? AutoChapters { get; set; }

    internal void CheckChapters()
    {
        if (AutoChapters == null) return;
        if (AutoChapters.Length > ChapterAnalysis.MaxChapters || AutoChapters.Any(t => !double.IsFinite(t) || t < 0 || t >= 3600000))
            throw new InvalidDataException("자동 챕터 시각을 확인하세요.");
        AutoChapters = AutoChapters.Distinct().Order().ToArray();
    }
}

public sealed partial class Library
{
    internal void StoreChapters(Movie item, double[] times)
    {
        if (!ReferenceEquals(item, FindMovie(item.Key)) || times.Any(t => item.Duration > 0 && t >= item.Duration))
            throw new InvalidDataException("영상이나 길이가 변경됐습니다. 다시 분석하세요.");
        var next = item.Copy();
        next.AutoChapters = times.Length == 0 ? null : [.. times];
        next.CheckChapters();
        Save(next);
        item.AutoChapters = next.AutoChapters;
    }
}

using Whisper.net;
using Whisper.net.LibraryLoader;

namespace MoaPlay;

internal sealed record SpeechWindow(double Start, double Length, SpeechPause[] Speech)
{
    internal SpeechPause[] Noise { get; init; } = [];
}
internal sealed record SyncEstimate(double Delay, double Match, double Original, double Separation, int Segments, bool Reliable);

// Compare speech occupancy and subtitle occupancy, not the contents of the
// dialogue. Sampling several parts of a long film limits both CPU and memory.
internal static class AudioSync
{
    const int Rate = 16000, Steps = 10, Radius = 60 * Steps;

    internal static (double Start, double Length)[] Windows(Cue[] cues, double duration)
    {
        if (!double.IsFinite(duration) || duration <= 0 || cues.Length < 2)
            throw new InvalidDataException("영상 길이와 서로 다른 대사 구간을 두 개 이상 확인해 주세요.");
        if (duration <= 900) return [(0, duration)];
        var sample = cues.Where(c => c.Start < duration + 60).OrderBy(c => c.Start).ToArray();
        if (sample.Length < 2) throw new InvalidDataException("영상 시간 안에 대사가 부족합니다.");
        var ranges = new List<(double Start, double Length)>();
        for (int i = 0; i < 6; i++)
        {
            double middle = sample[(2 * i + 1) * sample.Length / 12].Start;
            var start = Math.Clamp(middle - 85, 0, duration - 170);
            if (ranges.Count > 0 && start < ranges[^1].Start + ranges[^1].Length)
                ranges[^1] = (ranges[^1].Start, start + 170 - ranges[^1].Start);
            else ranges.Add((start, 170));
        }
        return ranges.ToArray();
    }

    internal static async Task<SyncEstimate> Analyze(string file, double duration, Cue[] cues, int audio, double current,
        IProgress<double> progress, CancellationToken ct)
    {
        var data = await Detect(file, Windows(cues, duration), audio, progress, ct);
        var estimate = Estimate(cues, data, current, ct);
        progress.Report(1);
        return estimate;
    }

    internal static async Task<List<SpeechWindow>> Detect(string file, (double Start, double Length)[] windows, int audio,
        IProgress<double> progress, CancellationToken ct, CaptionGate? gate = null)
    {
        var data = new List<SpeechWindow>();
        if (!File.Exists(Paths.Vad)) throw new InvalidDataException("Engine 폴더의 말소리 감지 모델을 확인하세요.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = timeout.Token;
        RuntimeOptions.RuntimeLibraryOrder = [RuntimeLibrary.Cpu];
        using var factory = WhisperVadFactory.FromBuffer(await File.ReadAllBytesAsync(Paths.Vad, token),
            new WhisperFactoryOptions { UseGpu = false });
        using var vad = factory.CreateBuilder().WithThreads(2).WithUseGpu(false).WithThreshold(.40f)
            .WithMinSpeechDuration(TimeSpan.FromMilliseconds(160)).WithMinSilenceDuration(TimeSpan.FromMilliseconds(240))
            .WithSpeechPadding(TimeSpan.FromMilliseconds(65)).WithMaxSpeechDuration(TimeSpan.FromSeconds(26)).Build();
        double done = 0, full = windows.Sum(w => w.Length);
        var buffer = new byte[Rate * 4 * 40];
        foreach (var (start, length) in windows)
        {
            token.ThrowIfCancellationRequested();
            long samples = 0;
            var noise = new List<SpeechPause>();
            var speech = new List<SpeechPause>();
            using var ff = Media.Launch(Paths.Ffmpeg, "-v", "error", "-nostdin", "-threads", "2", "-filter_threads", "1",
                "-protocol_whitelist", "file,pipe,crypto,data", "-ss", Media.Num(start), "-i", file, "-t", Media.Num(length),
                "-map", "0:a:" + Math.Max(0, audio).ToString(CultureInfo.InvariantCulture), "-vn", "-sn", "-dn",
                "-ac", "1", "-ar", "16000", "-af", "aresample=async=1:first_pts=0", "-f", "f32le", "pipe:1");
            using var reg = token.Register(() => Media.Stop(ff));
            try
            {
                while (true)
                {
                    if (gate?.Held == true)
                    {
                        timeout.CancelAfter(Timeout.InfiniteTimeSpan);
                        await gate.Continue(ct);
                    }
                    timeout.CancelAfter(TimeSpan.FromSeconds(60));
                    int n = await ff.StandardOutput.BaseStream.ReadAtLeastAsync(buffer, buffer.Length, false, token);
                    token.ThrowIfCancellationRequested();
                    if (n < 4) break;
                    var pcm = new float[n / 4];
                    Buffer.BlockCopy(buffer, 0, pcm, 0, pcm.Length * 4);
                    double origin = start + (double)samples / Rate;
                    if (!CaptionTiming.Stationary(pcm))
                    {
                        int first = speech.Count;
                        foreach (var s in vad.DetectSpeech(pcm))
                            speech.Add(new(origin + s.Start.TotalSeconds, origin + s.End.TotalSeconds));
                        noise.AddRange(SpeechRepair.Background(pcm, origin, speech.Skip(first).ToArray()));
                    }
                    samples += pcm.Length;
                    progress.Report(.95 * (done + (double)samples / Rate) / full);
                    if (n < buffer.Length) break;
                }
                await ff.WaitForExitAsync(token);
                timeout.CancelAfter(Timeout.InfiniteTimeSpan);
                if (ff.ExitCode != 0) throw new InvalidDataException("선택한 음성 트랙을 읽을 수 없습니다.");
                if (samples > 0) data.Add(new(start, (double)samples / Rate, [.. speech]) { Noise = [.. noise] });
            }
            finally { Media.Stop(ff); }
            done += length;
        }
        token.ThrowIfCancellationRequested();
        return data;
    }

    // Store a prefix count for the detected speech. Each shift now costs one
    // interval lookup per cue, independent of the length of the film or line.
    internal static SyncEstimate Estimate(Cue[] lines, IReadOnlyList<SpeechWindow> windows, double current, CancellationToken ct = default)
    {
        var overlaps = new int[Radius * 2 + 1];
        var coverage = new int[overlaps.Length];
        int voiced = 0, length = 0, segments = 0;
        foreach (var window in windows)
        {
            int Tick(double t) => (int)Math.Round((t - window.Start) * Steps);
            int size = (int)Math.Ceiling(window.Length * Steps);
            var voice = new int[size + 1];
            foreach (var span in window.Speech)
            {
                int a = Math.Clamp(Tick(span.Start), 0, size), b = Math.Clamp(Tick(span.End), 0, size);
                if (a >= b) continue;
                Array.Fill(voice, 1, a + 1, b - a);
            }
            for (int k = size; k > 0; k--) if (voice[k] > 0 && voice[k - 1] == 0) segments++;
            for (int k = 1; k <= size; k++) voice[k] += voice[k - 1];
            voiced += voice[size];
            length += size;
            int previous = -Radius;
            foreach (var line in lines.OrderBy(c => c.Start))
            {
                ct.ThrowIfCancellationRequested();
                int a = Math.Max(previous, Tick(line.Start)), b = Math.Min(size + Radius, Tick(line.End));
                if (a >= b) continue;
                previous = b;
                for (int j = 0; j < coverage.Length; j++)
                {
                    int from = Math.Max(0, a + j - Radius), to = Math.Min(size, b + j - Radius);
                    if (from >= to) continue;
                    coverage[j] += to - from;
                    overlaps[j] += voice[to] - voice[from];
                }
            }
        }
        if (voiced < 8 || segments < 2 || length - voiced < 6)
            throw new InvalidDataException("구분할 수 있는 말소리와 쉼 구간이 부족합니다. 수동 싱크를 사용하세요.");
        var score = new double[coverage.Length];
        for (int j = 0; j < coverage.Length; j++)
        {
            double n = coverage[j], v = voiced, m = overlaps[j], all = length;
            if (n < 5 || n >= all || m < 4) continue;
            double dice = 2 * m / (n + v);
            double corr = (m * all - n * v) / Math.Sqrt(n * v * (all - n) * (all - v));
            score[j] = .45 * dice + .55 * Math.Max(0, corr);
        }
        int here = Math.Clamp(Radius + (int)Math.Round(current * Steps), 0, 2 * Radius);
        double high = score.Max();
        int best = Enumerable.Range(0, score.Length).Where(j => score[j] >= high - .002).MinBy(j => Math.Abs(j - here));
        double gap = high - score.Where((_, j) => Math.Abs(j - best) >= 14).Max();
        bool reliable = high >= .45 && gap >= .035 && best != 0 && best != 2 * Radius &&
            (Math.Abs(best - here) <= 1 || high - score[here] >= .02);
        return new((best - Radius) / (double)Steps, score[best], score[here], gap, segments, reliable);
    }
}

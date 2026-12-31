using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text;
using Whisper.net;
using Whisper.net.LibraryLoader;

namespace MoaPlay;

public record Cue(double Start, double End, string Text)
{
    public string StartLabel => Subs.Stamp(Start);
    public string EndLabel => Subs.Stamp(End);
    public string Range => $"{StartLabel}  →  {EndLabel}";
}

public static class Subs
{
    static readonly Regex Line = new(@"^\s*((?:\d+:)?\d{1,2}:\d{2}[,.]\d{1,3})\s*-->\s*((?:\d+:)?\d{1,2}:\d{2}[,.]\d{1,3})(?:\s+.*)?$", RegexOptions.Compiled);
    public static string Stamp(double sec, bool srt = false)
    {
        long t = (long)Math.Round(Math.Max(0, sec) * 1000);
        return $"{t / 3600000:00}:{t / 60000 % 60:00}:{t / 1000 % 60:00}{(srt ? ',' : '.')}{t % 1000:000}";
    }
    public static bool Seconds(string text, out double value)
    {
        value = 0;
        var s = text.Trim().Replace(',', '.');
        if (s.Length == 0 || s.Length > 20 || !Regex.IsMatch(s, @"^(?:\d+:){0,2}\d+(?:\.\d{1,3})?$"))
            return false;
        var parts = s.Split(':');
        for (int i = 0; i < parts.Length; i++)
        {
            if (!double.TryParse(parts[i], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double d) || i != 0 && d >= 60)
                return false;
            value = value * 60 + d;
        }
        return value < 3600000;
    }
    public static List<Cue> Parse(string raw)
    {
        string[] rows = raw.TrimStart('\ufeff').ReplaceLineEndings("\n").Split('\n');
        List<Cue> result = [];
        for (int i = 0; i < rows.Length; i++)
        {
            var match = Line.Match(rows[i]);
            if (!match.Success || !Seconds(match.Groups[1].Value, out var start) || !Seconds(match.Groups[2].Value, out var end) || end <= start)
                continue;
            List<string> lines = [];
            while (i + 1 < rows.Length && !string.IsNullOrWhiteSpace(rows[i + 1]) && !Line.IsMatch(rows[i + 1]))
            {
                if (i + 2 < rows.Length && int.TryParse(rows[i + 1], out _) && Line.IsMatch(rows[i + 2]))
                    break;
                lines.Add(rows[++i].Trim());
            }
            if (lines.Count > 0)
                result.Add(new(start, end, string.Join("\n", lines)));
        }
        return result.OrderBy(x => x.Start).ToList();
    }
    public static List<Cue> Read(string file)
    {
        if (new FileInfo(file).Length > 32 * 1024 * 1024)
            throw new InvalidDataException("32MB 이하의 자막을 선택하세요.");
        try
        {
            return Parse(File.ReadAllText(file, new UTF8Encoding(false, true)));
        }
        catch (DecoderFallbackException) { return Parse(File.ReadAllText(file, Encoding.GetEncoding(949))); }
    }
    public static string Format(IEnumerable<Cue> cues, bool vtt = false)
    {
        var result = new StringBuilder();
        if (vtt)
            result.AppendLine("WEBVTT").AppendLine();
        int count = 0;
        foreach (var c in cues.OrderBy(x => x.Start))
        {
            if (c.Start < 0 || c.End <= c.Start || !double.IsFinite(c.Start) || !double.IsFinite(c.End) || string.IsNullOrWhiteSpace(c.Text))
                throw new InvalidDataException("시작, 종료 시각과 내용을 확인하세요.");
            if (!vtt)
                result.AppendLine((++count).ToString());
            result.Append(Stamp(c.Start, !vtt)).Append(" --> ").AppendLine(Stamp(c.End, !vtt));
            result.AppendLine(string.Join(Environment.NewLine, c.Text.ReplaceLineEndings("\n").Split('\n').Where(t => !string.IsNullOrWhiteSpace(t)))).AppendLine();
        }
        return result.ToString();
    }
    public static void Export(string file, IEnumerable<Cue> cues, bool overwrite = false)
    {
        var ext = Path.GetExtension(file).ToLowerInvariant();
        if (ext is not ".srt" and not ".vtt")
            throw new InvalidDataException("SRT 또는 VTT 확장자를 선택하세요.");
        var temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(file))!, ".moaplay-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllText(temp, Format(cues, ext == ".vtt"), new UTF8Encoding(ext == ".srt"));
            File.Move(temp, file, overwrite);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    public static IEnumerable<Cue> Readable(Cue source, List<double> pauses) =>
        CaptionTiming.Divide(source, pauses.ConvertAll(p => new SpeechPause(p, p)));
    public static string SaveCopy(Movie movie, IEnumerable<Cue> cues, string label)
    {
        string file = Path.Combine(Paths.Captions, $"{movie.Key}.{DateTime.Now:yyyyMMdd-HHmmssfff}.{Guid.NewGuid():N}.{label}.srt");
        Export(file, cues);
        return file;
    }
}

public sealed record SpeechJob(string FilePath, string Language, bool Cpu, double Offset = 0, double Length = 0, bool Detect = true,
    Cue[]? TranslateLines = null, int Audio = 0, RecognitionMode Recognition = RecognitionMode.Fast,
    TranslationMode Translation = TranslationMode.Dialogue, int ContextRadius = 2, string? LinkedFile = null,
    Cue[]? Leading = null, Cue[]? Trailing = null, DialogueContext[]? SelectedContext = null)
{
    [System.Text.Json.Serialization.JsonIgnore] internal PassPlan? Plan { get; init; }
    [System.Text.Json.Serialization.JsonInclude] internal ResumePoint? Resume { get; init; }
    [System.Text.Json.Serialization.JsonInclude] internal SpeechPoint? AudioResume { get; init; }
    [System.Text.Json.Serialization.JsonInclude] internal TranslationStyle? Style { get; init; }
    [System.Text.Json.Serialization.JsonInclude] internal bool Enhance { get; init; }
    [System.Text.Json.Serialization.JsonInclude] internal string? RunGate { get; init; }
}
public sealed record SpeechStatus(int Percent, string Message, int Count = 0, bool Failed = false, int Untranslated = 0, int Saved = 0);

public static partial class Speech
{
    const int Rate = 16000;
    static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    public static readonly string[] Languages = ["auto", "ja", "ko", "en", "zh", "es", "fr", "de", "ru", "th", "vi"];
    public static readonly string[] LanguageLabels = ["자동 감지", "일본어", "한국어", "영어", "중국어", "스페인어", "프랑스어", "독일어", "러시아어", "태국어", "베트남어"];
    internal static int SelectAudio(SpeechJob job, IReadOnlyList<string> tracks)
    {
        if (tracks.Count == 0) throw new InvalidDataException("이 영상에는 인식할 오디오 트랙이 없습니다.");
        if (job.Audio >= 0)
        {
            if (job.Audio >= tracks.Count) throw new InvalidDataException($"음성 트랙 {job.Audio + 1}번이 없습니다.");
            return job.Audio;
        }
        for (int i = 0; i < tracks.Count; i++)
        {
            string code = tracks[i].Trim().ToLowerInvariant().Split('-', '_')[0] switch
            {
                "jpn" => "ja", "kor" => "ko", "eng" => "en", "zho" or "chi" => "zh",
                "spa" => "es", "fra" or "fre" => "fr", "deu" or "ger" => "de",
                "rus" => "ru", "tha" => "th", "vie" => "vi", var other => other
            };
            if (job.Language != "auto" && job.Language == code) return i;
        }
        return 0;
    }
    public static async Task<List<Cue>> Recognize(SpeechJob job, Action<SpeechStatus> progress, CancellationToken ct, Action? ready = null)
    {
        if (!File.Exists(job.FilePath) || !Scanner.Video(job.FilePath))
            throw new IOException("영상 파일을 찾을 수 없습니다.");
        string model = job.Recognition == RecognitionMode.Large ? CaptionModels.Large.Local : Paths.Whisper;
        if (!File.Exists(model))
            throw new InvalidDataException("음성 인식 모델이 없습니다. 자막 모델 관리에서 파일을 확인해 주세요.");
        if (!Languages.Contains(job.Language))
            throw new InvalidDataException("인식할 언어를 선택하세요.");
        var tracks = new List<string>();
        var info = await Media.Probe(job.FilePath, ct, tracks);
        int audio = SelectAudio(job, tracks);
        using var journal = job.AudioResume != null ? new SpeechJournal(job.AudioResume, job) : null;
        long consumedPrefix = journal?.Samples ?? 0;
        double skip = consumedPrefix / (double)Rate;
        double full = Math.Max(0, info.Duration - job.Offset);
        if (job.Length > 0)
            full = full > 0 ? Math.Min(full, job.Length) : job.Length;
        progress(new(1, "음성 인식 모델을 준비하고 있습니다"));
        RuntimeOptions.RuntimeLibraryOrder = job.Cpu ? [RuntimeLibrary.Cpu] : [RuntimeLibrary.Vulkan, RuntimeLibrary.Cpu];
        var factory = Weights(() => WhisperFactory.FromPath(Path.GetFileName(model), new WhisperFactoryOptions { UseGpu = !job.Cpu, UseFlashAttention = true }));
        using var releaseFactory = ReleaseAfterJob(factory);
        var builder = factory.CreateBuilder().WithThreads(Math.Clamp(Environment.ProcessorCount / 2, 2, 8)).WithNoContext().WithTemperature(0).WithTemperatureInc(.2f)
            .WithTokenTimestamps().WithMaxSegmentLength(88).SplitOnWord().WithProbabilities();
        if (job.Recognition is RecognitionMode.Detailed or RecognitionMode.Large)
            builder.WithBeamSearchSamplingStrategy(options => options.WithBeamSize(3));
        if (job.Language == "auto")
            builder.WithLanguageDetection();
        else
            builder.WithLanguage(job.Language);
        if (ready != null) builder.WithProgressHandler(_ => ready());
        using var processor = builder.Build();
        using var vadFactory = job.Detect && File.Exists(Paths.Vad) ? WhisperVadFactory.FromPath(Path.GetFileName(Paths.Vad), new WhisperFactoryOptions { UseGpu = false }) : null;
        using var vad = vadFactory?.CreateBuilder().WithThreads(2).WithUseGpu(false).WithThreshold(.36f)
            .WithMinSpeechDuration(TimeSpan.FromMilliseconds(180)).WithMinSilenceDuration(TimeSpan.FromMilliseconds(360))
            .WithSpeechPadding(TimeSpan.FromMilliseconds(200)).WithMaxSpeechDuration(TimeSpan.FromSeconds(24)).Build();
        var backend = RuntimeOptions.LoadedLibrary == RuntimeLibrary.Vulkan ? "Vulkan" : "CPU";
        var args = new List<string> { "-v", "error", "-nostdin", "-threads", "2", "-protocol_whitelist", "file,pipe,crypto,data", "-ss", (job.Offset + skip).ToString("0.#######", CultureInfo.InvariantCulture), "-i", job.FilePath };
        if (job.Length > 0)
            args.AddRange(["-t", Media.Num(Math.Max(.001, job.Length - skip))]);
        args.AddRange(["-map", "0:a:" + audio.ToString(CultureInfo.InvariantCulture), "-vn", "-sn", "-dn", "-ac", "1", "-ar", "16000", "-af", job.Enhance ? "aresample=async=1:first_pts=0,highpass=f=90,lowpass=f=7300,afftdn=nr=12:nf=-35,dynaudnorm=f=100:g=7" : "aresample=async=1:first_pts=0", "-f", "f32le", "pipe:1"]);
        using var ff = Media.Launch(Paths.Ffmpeg, args.ToArray());
        using var reg = ct.Register(() => Media.Stop(ff));
        var lines = journal?.Prefix ?? new List<Cue>();
        void Report(double t)
        {
            progress(new(full > 0 ? Math.Clamp((int)(t / full * 98) + 1, 1, 99) : 1, $"음성 인식 중   ·   {backend}   ·   {Times.Clock(t)}" + (full > 0 ? $" / {Times.Clock(full)}" : ""), lines.Count));
        }
        try
        {
            var stream = ff.StandardOutput.BaseStream;
            // Bound memory even for feature-length files, carrying a short context across cuts.
            var buffer = new byte[Rate * 4 * 92];
            int pending = 0;
            long samplesDone = consumedPrefix;
            Report(skip);
            while (true)
            {
                ready?.Invoke();
                int n = pending;
                while (n < buffer.Length)
                {
                    int read = await stream.ReadAsync(buffer.AsMemory(n), ct);
                    if (read == 0)
                        break;
                    n += read;
                }
                if (n < 4)
                    break;
                var data = new float[n / 4];
                Buffer.BlockCopy(buffer, 0, data, 0, data.Length * 4);
                double seconds = data.Length / (double)Rate;
                bool last = n < buffer.Length;
                double stop = last ? seconds : seconds - 2;
                double shift = samplesDone / (double)Rate;
                var windows = new List<(double A, double B)>();
                var pauses = CaptionTiming.Prepare(data, job.Offset + shift);
                double previous = -1;
                if (vad != null)
                {
                    var segments = vad.DetectSpeech(data);
                    foreach (var s in segments)
                    {
                        double a = Math.Max(0, s.Start.TotalSeconds - .22), b = Math.Min(seconds, s.End.TotalSeconds + .28);
                        if (b <= a)
                            continue;
                        if (previous > 0 && s.Start.TotalSeconds - previous > .10)
                        {
                            var gap = new SpeechPause(job.Offset + shift + previous, job.Offset + shift + s.Start.TotalSeconds);
                            if (!pauses.Any(p => p.Start < gap.End && p.End > gap.Start)) pauses.Add(gap);
                        }
                        previous = s.End.TotalSeconds;
                        if (windows.Count > 0 && a - windows[^1].B <= 2.4 && b - windows[^1].A < 28)
                            windows[^1] = (windows[^1].A, b);
                        else
                            windows.Add((a, b));
                    }
                    if (!last)
                    {
                        var tail = windows.FirstOrDefault(w => w.A < stop && w.B > stop);
                        if (tail.A > 48)
                            stop = tail.A;
                    }
                }
                else
                {
                    for (double a = 0; a < stop; a += 30)
                        windows.Add((a, Math.Min(stop, a + 30)));
                }
                foreach (var (a, b) in windows)
                {
                    ct.ThrowIfCancellationRequested();
                    ready?.Invoke();
                    if (a >= stop - .001)
                        break;
                    int start = Math.Max(0, (int)Math.Round(a * Rate)), end = Math.Min(data.Length, (int)Math.Round(Math.Min(stop, b) * Rate));
                    if (end - start < Rate / 5 || CaptionTiming.Stationary(data.AsSpan(start, end - start)))
                        continue;
                    Report(shift + a);
                    ReadOnlyMemory<float> piece = data.AsMemory(start, end - start);
                    await foreach (var s in processor.ProcessAsync(piece, ct))
                    {
                        ready?.Invoke();
                        string text = s.Text.Trim();
                        if (text.Length == 0 || text is "[BLANK_AUDIO]" or "[MUSIC]" or "[Music]" ||
                            s.NoSpeechProbability >= .75 && s.Probability < .48)
                            continue;
                        double origin = job.Offset + shift + a;
                        double limit = job.Offset + shift + Math.Min(stop, b);
                        var (from, to) = CaptionTiming.Align(origin + s.Start.TotalSeconds,
                            Math.Min(limit, origin + s.End.TotalSeconds), limit, pauses);
                        if (lines.Count > 0)
                        {
                            if (lines[^1].Text == text && from <= lines[^1].End + .15 && text.Length > 10)
                                continue;
                            from = Math.Max(from, lines[^1].End);
                        }
                        if (to - from >= .07)
                            lines.AddRange(CaptionTiming.Divide(new(Math.Round(from, 3), Math.Round(to, 3), text), pauses));
                    }
                }
                int consumed = Math.Clamp((int)Math.Round(stop * Rate), 1, data.Length);
                samplesDone += consumed;
                Report(samplesDone / (double)Rate);
                if (last)
                    break;
                journal?.Save(samplesDone, lines);
                pending = n - consumed * 4;
                Buffer.BlockCopy(buffer, consumed * 4, buffer, 0, pending);
            }
            await ff.WaitForExitAsync(ct);
            if (ff.ExitCode != 0)
                throw new InvalidDataException("영상에서 오디오를 읽는 중 오류가 발생했습니다.");
            if (lines.Count == 0)
                throw new InvalidDataException("대사를 찾지 못했습니다. 언어를 지정하거나 ‘말소리 구간만 인식’을 꺼 보세요.");
            CaptionTiming.Finish(lines, job.Offset, job.Offset + samplesDone / (double)Rate);
            progress(new(100, $"인식 완료   ·   {backend}", lines.Count));
            return lines;
        }
        finally { Media.Stop(ff); }
    }
    static string JobFolder(string id) => Path.Combine(Paths.Root, "Jobs", id);
    static string JsonFile(string id, string name) => Path.Combine(JobFolder(id), name + ".json");
    static void Write<T>(string id, string name, T value)
    {
        string path = JsonFile(id, name);
        string data = JsonSerializer.Serialize(value);
        for (int i = 0; ; i++)
            try
            {
                File.WriteAllText(path + ".new", data);
                File.Move(path + ".new", path, true);
                return;
            }
            catch (Exception ex) when (i < 5 && ex is IOException or UnauthorizedAccessException) { Thread.Sleep(15); }
    }
    static void PublishStatus(string id, SpeechStatus status)
    {
        // A locked progress file must not discard a finished transcript or
        // trigger a second inference. Job input and result writes stay strict.
        try { Write(id, "status", status); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
    public static async Task<int> Worker(string id, SpeechJob? input = null)
    {
        if (!Guid.TryParseExact(id, "N", out _) || !File.Exists(JsonFile(id, "job")))
            return 2;
        try
        {
            // Each model runs in its own process. Only this child changes the current directory.
            Directory.SetCurrentDirectory(Paths.Tools);
            var job = input ?? JsonSerializer.Deserialize<SpeechJob>(File.ReadAllText(JsonFile(id, "job")), JsonOptions)!;
            using var gate = CaptionGate.Open(job.RunGate);
            Action? ready = gate == null ? null : gate.Wait;
            ready?.Invoke();
            using var journal = job.Resume != null && job.TranslateLines != null
                ? new TranslationJournal(job.Resume, job.TranslateLines) : null;
            // The parent polls at 300 ms. Avoid a file rename for every cached
            // or untranslated line while retaining final and checkpoint reports.
            long lastTick = -1;
            int lastSaved = -1;
            void Report(SpeechStatus status)
            {
                long now = Environment.TickCount64;
                if (status.Percent < 100 && lastSaved == status.Saved && now - lastTick < 100) return;
                lastTick = now;
                lastSaved = status.Saved;
                PublishStatus(id, status);
            }
            var result = job.TranslateLines is { Length: > 0 } rows ?
                await Translate.Korean(rows, job.Language, job.Cpu, Report, CancellationToken.None, job.Translation,
                    job.ContextRadius, job.LinkedFile, job.Leading, job.Trailing, job.SelectedContext, journal, ready, job.Style) :
                await Recognize(job, Report, CancellationToken.None, ready);
            ready?.Invoke();
            Subs.Export(Path.Combine(JobFolder(id), "result.srt"), result);
            return 0;
        }
        catch (Exception ex)
        {
            Paths.Log("caption", ex);
            PublishStatus(id, new SpeechStatus(0, ex is IOException or InvalidDataException ? ex.Message : "자막 엔진을 시작할 수 없습니다. Engine 및 runtimes 폴더를 확인하세요.", 0, true));
            return 1;
        }
    }
    // Both caption jobs and catalog localization use a model in a separate process.
    // Share a slot to avoid competing for GPU memory on machines with smaller cards.
    static readonly SemaphoreSlim inference = new(1);
    public static async Task<List<Cue>> Run(SpeechJob job, IProgress<SpeechStatus> progress, CancellationToken token)
    {
        if (inference.CurrentCount == 0)
            progress.Report(new(0, "다른 AI 작업이 끝나기를 기다리고 있습니다"));
        await inference.WaitAsync(token);
        try
        {
            return await RunModel(job, progress, token);
        }
        finally { inference.Release(); }
    }
    static async Task<List<Cue>> RunModel(SpeechJob job, IProgress<SpeechStatus> progress, CancellationToken token)
    {
        try
        {
            return await Start(job, progress, token);
        }
        catch (Exception e) when (!job.Cpu && e is not (OperationCanceledException or InvalidDataException))
        {
            token.ThrowIfCancellationRequested();
            progress.Report(new(0, "가속 작업이 중단되어 CPU로 다시 시도합니다"));
            return await Start(job with
            {
                Cpu = true
            }, progress, token);
        }
    }
    static async Task<List<Cue>> Start(SpeechJob job, IProgress<SpeechStatus> progress, CancellationToken token)
    {
        var id = Guid.NewGuid().ToString("N");
        string folder = JobFolder(id);
        Directory.CreateDirectory(folder);
        try
        {
            Write(id, "job", job);
            var exit = RunInHost(job, id, token);
            SpeechStatus? status = null;
            while (true)
            {
                if (!exit.IsCompleted)
                    await Task.WhenAny(exit, Task.Delay(300));
                try
                {
                    var path = JsonFile(id, "status");
                    if (File.Exists(path))
                    {
                        SpeechStatus? current;
                        using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                            current = JsonSerializer.Deserialize<SpeechStatus>(f);
                        if (current != null && current != status)
                        {
                            status = current;
                            progress.Report(status);
                        }
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (JsonException) { }
                if (exit.IsCompleted)
                    break;
            }
            int code = await exit;
            token.ThrowIfCancellationRequested();
            if (code != 0)
            {
                if (status?.Failed == true && (status.Message.StartsWith("대사") || status.Message.Contains("오디오") || status.Message.StartsWith("음성 트랙")))
                    throw new InvalidDataException(status!.Message);
                throw new IOException(status?.Failed == true ? status.Message : "자막 작업이 중단됐습니다. CPU 모드로 다시 시도하세요.");
            }
            var result = Subs.Read(Path.Combine(folder, "result.srt"));
            idle.Change(15000, Timeout.Infinite);
            return result;
        }
        catch
        {
            DropHost();
            token.ThrowIfCancellationRequested();
            throw;
        }
        finally
        {
            try
            {
                foreach (string file in new[] { "job.json", "status.json", "job.json.new", "status.json.new", "result.srt" })
                    File.Delete(Path.Combine(folder, file));
                Directory.Delete(folder, false);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}


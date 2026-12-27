using System.Collections.ObjectModel;

namespace MoaPlay;

// A choice on the current queue, never a preference or a persisted request.
internal enum BatchPowerOff { Off, OnSuccess, AllowPartialFailure }
internal sealed record BatchEnd(int Id, string Summary, BatchPowerOff Choice, int Written, int Failures, bool Interrupted)
{
    internal bool CanPowerOff => Choice != BatchPowerOff.Off && !Interrupted && Written > 0 &&
        (Failures == 0 || Choice == BatchPowerOff.AllowPartialFailure);
}

public sealed class CaptionTasks
{
    sealed class TranslationProgress(IProgress<SpeechStatus> ui) : IProgress<SpeechStatus>
    {
        public int OriginalCount { get; private set; }
        public void Report(SpeechStatus current)
        {
            OriginalCount = current.Untranslated;
            ui.Report(current);
        }
    }

    readonly Library db;
    readonly Queue<CaptionTicket> waiting = new();
    readonly HashSet<string> pending = new(StringComparer.Ordinal);
    CancellationTokenSource? cancel;
    bool driving, stopping, leaving;
    int savedCount, reviewCount, failedCount, skippedCount, stoppedCount;
    internal CaptionTicket? Current { get; private set; }
    internal ObservableCollection<CaptionTicket> Items { get; } = [];
    internal bool Paused { get; private set; }
    internal bool Stopping => stopping;
    internal int BatchId { get; private set; }
    internal BatchPowerOff PowerOff { get; private set; }
    internal bool KeepingAwake => PowerOff != BatchPowerOff.Off && !stopping && !leaving &&
        InBatch && (!Paused || Current != null);
    internal bool InBatch => driving || pending.Count > 0;
    internal int Remaining => pending.Count;
    internal int Done => Items.Count - Remaining;
    internal int RetryCount => failedCount + stoppedCount;
    internal string Summary => string.Join("   ·   ", new[] {
        $"완료 {savedCount:N0}", reviewCount > 0 ? $"원문 확인 {reviewCount:N0}" : "",
        skippedCount > 0 ? $"건너뜀 {skippedCount:N0}" : "", failedCount > 0 ? $"실패 {failedCount:N0}" : "",
        stoppedCount > 0 ? $"중지 {stoppedCount:N0}" : "" }.Where(t => t != ""));
    internal Func<SpeechJob, IProgress<SpeechStatus>, CancellationToken, Task<List<Cue>>> RunSpeech = Speech.Run;
    internal Func<Movie, bool>? PreserveEditor;
    internal Task Completion { get; private set; } = Task.CompletedTask;
    public event Action? Changed;
    public event Action<Movie, string>? Finished;
    internal event Action<BatchEnd>? BatchFinished;
    public bool Busy => cancel != null || InBatch;
    public string CurrentKey { get; private set; } = "";
    public string Label { get; private set; } = "";
    public int Percent { get; private set; }

    public CaptionTasks(Library library)
    {
        db = library;
        foreach (var job in db.PendingCaptions())
            Add(new(job, db.FindMovie(job.Key)!.DisplayTitle));
        if (pending.Count > 0)
        {
            Paused = true;
            Label = $"자막 {pending.Count:N0}개 대기 중   ·   작업 목록에서 이어서 시작하세요.";
        }
    }

    public bool Applies(Movie movie) => CurrentKey == movie.Key || pending.Contains(movie.Key);
    void Add(CaptionTicket ticket)
    {
        pending.Add(ticket.Key);
        waiting.Enqueue(ticket);
        Items.Add(ticket);
    }

    internal void Clear()
    {
        if (Busy) return;
        PowerOff = BatchPowerOff.Off;
        Items.Clear();
        savedCount = reviewCount = skippedCount = failedCount = stoppedCount = 0;
        Changed?.Invoke();
    }

    internal void SetPowerOff(BatchPowerOff choice)
    {
        if (leaving || !InBatch || stopping || PowerOff == choice || !Enum.IsDefined(choice)) return;
        if (Remaining == 0 && choice != BatchPowerOff.Off) return;
        PowerOff = choice;
        Changed?.Invoke();
    }

    internal int Enqueue(IEnumerable<Movie> movies, BatchOptions options, BatchPowerOff? powerOff = null)
    {
        if (!options.Valid) throw new InvalidOperationException("자막 언어와 번역 방식을 확인하세요.");
        return Submit(movies.DistinctBy(m => m.Key)
            .Where(m => ReferenceEquals(db.FindMovie(m.Key), m)).Select(m => CaptionRequest.For(m, options)), powerOff);
    }

    internal int Retry()
    {
        if (Busy) return 0;
        return Submit(Items.Where(t => t.State is CaptionState.Failed or CaptionState.Stopped).Select(t => t.Request)
            .DistinctBy(r => r.Key));
    }

    int Submit(IEnumerable<CaptionRequest> requests, BatchPowerOff? powerOff = null)
    {
        if (leaving || stopping || Busy && !InBatch) return 0;
        var extra = requests.Where(r => db.FindMovie(r.Key) != null && !pending.Contains(r.Key)).ToArray();
        if (extra.Length == 0) return 0;
        db.QueueCaptions(extra);
        if (!Busy)
        {
            BatchId++;
            Clear();
        }
        foreach (var job in extra) Add(new(job, db.FindMovie(job.Key)!.DisplayTitle));
        if (powerOff is { } value && Enum.IsDefined(value)) PowerOff = value;
        if (PowerOff != BatchPowerOff.Off) Changed?.Invoke();
        if (!driving && !Paused) Completion = Drive();
        else UpdateWaiting();
        return extra.Length;
    }

    void UpdateWaiting()
    {
        if (Paused && Current == null) Label = $"자막 작업 일시정지   ·   {Remaining:N0}개 남음";
        Changed?.Invoke();
    }

    internal void TogglePause()
    {
        if (!InBatch || stopping || leaving) return;
        Paused = !Paused;
        if (!Paused && !driving) Completion = Drive();
        else Changed?.Invoke();
    }

    internal void SkipCurrent()
    {
        if (cancel == null) return;
        SetPowerOff(BatchPowerOff.Off);
        cancel.Cancel();
    }

    internal void RemoveWaiting(CaptionTicket ticket)
    {
        if (ticket.State != CaptionState.Waiting || !pending.Contains(ticket.Key) || leaving) return;
        db.SaveRequest(ticket.Key, null);
        if (Remaining == 1) PowerOff = BatchPowerOff.Off;
        FinishTicket(ticket, CaptionState.Skipped, "대기 목록에서 제외했습니다.");
        if (!driving && Remaining == 0) CompleteBatch();
        else UpdateWaiting();
    }

    public void Cancel()
    {
        if (InBatch && !leaving)
        {
            PowerOff = BatchPowerOff.Off;
            db.ClearCaptionQueue();
            stopping = true;
            while (waiting.TryDequeue(out var next))
                if (next.State == CaptionState.Waiting)
                    FinishTicket(next, CaptionState.Stopped, "시작 전에 중지했습니다.");
            if (!driving) CompleteBatch();
        }
        cancel?.Cancel();
        Changed?.Invoke();
    }

    internal void Shutdown()
    {
        // Do not dequeue, erase or restart outstanding work during shutdown.
        leaving = true;
        PowerOff = BatchPowerOff.Off;
        cancel?.Cancel();
    }

    void FinishTicket(CaptionTicket ticket, CaptionState state, string text)
    {
        pending.Remove(ticket.Key);
        ticket.Set(state, text);
        switch (state)
        {
            case CaptionState.Saved: savedCount++; break;
            case CaptionState.Review: reviewCount++; break;
            case CaptionState.Skipped: skippedCount++; break;
            case CaptionState.Stopped: stoppedCount++; break;
            case CaptionState.Failed: failedCount++; break;
        }
    }
    void CompleteBatch()
    {
        var end = new BatchEnd(BatchId, Summary, PowerOff, savedCount + reviewCount, failedCount, stopping || Paused || leaving);
        PowerOff = BatchPowerOff.Off;
        waiting.Clear();
        Paused = stopping = false;
        Label = "";
        Percent = 0;
        Changed?.Invoke();
        BatchFinished?.Invoke(end);
    }

    async Task Drive()
    {
        driving = true;
        try
        {
            while (!Paused && !stopping && !leaving && waiting.TryDequeue(out var ticket))
            {
                if (ticket.State != CaptionState.Waiting) continue;
                Current = ticket;
                var item = db.FindMovie(ticket.Key);
                if (item == null || !ticket.Request.Matches(item))
                {
                    db.SaveRequest(ticket.Key, null);
                    FinishTicket(ticket, CaptionState.Failed, "영상이 변경됐습니다. 목록에서 다시 선택해 주세요.");
                }
                else
                    await Process(item, ticket.Request.Options.Job(item.FilePath), ticket.Request.Options.Korean, ticket);
                Current = null;
                if (leaving) return;
                // Give input, playback and cancellation a turn between short/invalid files.
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
            }
        }
        catch (Exception ex)
        {
            Paths.Log("caption-queue", ex);
            Paused = true;
            if (Current is { } ticket && pending.Contains(ticket.Key))
            {
                ticket.Set(CaptionState.Waiting, "저장할 수 없어 멈췄습니다. 저장 공간을 확인하세요.");
                waiting.Enqueue(ticket);
            }
        }
        finally
        {
            Current = null;
            driving = false;
            if (!leaving)
            {
                if (Remaining == 0) CompleteBatch();
                else
                {
                    Paused = true;
                    UpdateWaiting();
                }
            }
        }
    }

    void Report(string text, int percent)
    {
        Label = Current is { } item ? $"{Done + 1:N0}/{Items.Count:N0}   ·   {text}   ·   {item.Title}" : text;
        Percent = percent;
        Current?.Set(CaptionState.Running, text);
        Changed?.Invoke();
    }

    public Task Start(Movie movie, SpeechJob job, bool korean, string? subtitleSource = null) =>
        Busy || leaving ? Task.CompletedTask : Process(movie, job, korean, null, subtitleSource);

    async Task Process(Movie movie, SpeechJob job, bool korean, CaptionTicket? ticket, string? subtitleSource = null)
    {
        using var operation = new CancellationTokenSource();
        cancel = operation;
        var ct = operation.Token;
        CurrentKey = movie.Key;
        var originalPath = movie.FilePath;
        var selection = (movie.Subtitle, movie.SubHidden, movie.SubDelay);
        string original = ticket?.Request.Source ?? subtitleSource ?? movie.Subtitle;
        string message = "자막 작업을 중지했습니다.";
        var state = CaptionState.Stopped;
        bool saved = false, translating = false;
        string stamp = DateTime.Now.ToString("MM/dd HH:mm");
        string range = job.Length > 0 ? $" · {Times.Clock(job.Offset)}부터 일부" : "";
        if (range == "" && (job.TranslateLines != null || ticket?.Request.Options.TranslateOnly == true) &&
            movie.Tracks.Any(t => t.File == original && t.Label.Contains("일부")))
            range = " · 일부 자막 번역";
        string language = Speech.LanguageLabels[Math.Max(0, Array.IndexOf(Speech.Languages, job.Language))];
        Movie Target()
        {
            ct.ThrowIfCancellationRequested();
            var m = db.FindMovie(movie.Key);
            if (m == null || m.FilePath != originalPath || ticket != null && !ticket.Request.Matches(m))
                throw new IOException("작업하던 영상이 목록에서 변경됐습니다.");
            return m;
        }
        void SaveTrack(IEnumerable<Cue> cues, string text, string lang, int remaining = 0)
        {
            var m = Target();
            string file = db.SaveCaptionCopy(m, cues, lang);
            bool use = (m.Subtitle, m.SubHidden, m.SubDelay) == selection && PreserveEditor?.Invoke(m) != true;
            CaptionRequest? next = !translating && korean && ticket != null
                ? ticket.Request with { Source = file, ResumeTranslation = true } : null;
            string note = remaining > 0 ? $" · 원문 잔여 {remaining:N0}줄" : "";
            db.CommitCaption(m, $"{text}   ·   {stamp}{range}{note}", file, translating ? original : null, use, ticket, next);
            if (!translating) original = file;
            if (use) selection = (m.Subtitle, m.SubHidden, m.SubDelay);
            saved = true;
        }
        try
        {
            Report("자막 작업을 시작합니다", 0);
            var rows = job.TranslateLines;
            if (ticket is { Request: var request })
            {
                var snapshot = Target().Copy();
                snapshot.Tracks = [.. snapshot.Tracks];
                var prep = await Task.Run(() =>
                {
                    ct.ThrowIfCancellationRequested();
                    if (request.AlreadyDone(snapshot.Tracks)) return (true, (Cue[]?)null);
                    if (request.Options.TranslateOnly || request.ResumeTranslation) return (false, request.ReadOriginal(snapshot));
                    var info = new FileInfo(originalPath);
                    if (!info.Exists) throw new IOException("영상 파일을 찾을 수 없습니다.");
                    if (request.Stamp > 0 && request.Stamp != info.LastWriteTimeUtc.Ticks ||
                        request.Size > 0 && request.Size != info.Length)
                        throw new IOException("영상이 변경됐습니다. 다시 스캔해 주세요.");
                    return (false, (Cue[]?)null);
                }, ct);
                ct.ThrowIfCancellationRequested();
                if (prep.Item1)
                {
                    state = CaptionState.Skipped;
                    message = "이미 완성된 자막이 있습니다.";
                    return;
                }
                rows = prep.Item2;
            }
            if (rows == null)
            {
                var progress = new Progress<SpeechStatus>(s =>
                {
                    if (ct.IsCancellationRequested || cancel != operation || translating) return;
                    int p = korean ? (int)(s.Percent * .6) : s.Percent;
                    Report($"{s.Message}   ·   {p}%   ·   {s.Count:N0}줄", p);
                });
                var lines = await Task.Run(() => RunSpeech(job, progress, ct), ct);
                ct.ThrowIfCancellationRequested();
                rows = [.. lines];
                if (rows.Length == 0) throw new InvalidDataException("인식된 대사가 없습니다.");
                SaveTrack(rows, job.Language == "auto" ? "원어 자막" : language + " 원문", job.Language == "auto" ? "original" : job.Language);
                message = $"원어 자막 {rows.Length:N0}줄을 저장했습니다.";
            }
            if (korean)
            {
                if (rows.Length == 0) throw new InvalidDataException("번역할 원문이 없습니다.");
                translating = true;
                var offset = saved ? 60 : 0;
                var progress = new Progress<SpeechStatus>(s =>
                {
                    if (ct.IsCancellationRequested || cancel != operation) return;
                    int p = offset + (int)(s.Percent * (100 - offset) / 100d);
                    Report($"{s.Message}   ·   {p}%", p);
                });
                string model = CaptionModels.Name(job.Translation);
                var linkedFile = db.ResolveTranslation(job.Translation);
                Report($"{model} 한국어 번역을 시작합니다", offset);
                var track = new TranslationProgress(progress);
                var translations = await Task.Run(() => RunSpeech(job with { TranslateLines = rows, LinkedFile = linkedFile }, track, ct), ct);
                ct.ThrowIfCancellationRequested();
                if (!SameTimes(rows, translations))
                    throw new IOException("자막 줄 수 또는 표시 시각이 일치하지 않아 번역 결과를 적용하지 않았습니다.");
                SaveTrack(translations, "한국어 번역 · " + model, "ko", track.OriginalCount);
                message = $"한국어 자막 {rows.Length:N0}줄을 저장했습니다.";
                if (track.OriginalCount > 0)
                {
                    message += $" 원문이 남은 {track.OriginalCount:N0}줄을 확인해 주세요.";
                    state = CaptionState.Review;
                }
            }
            if (state != CaptionState.Review) state = CaptionState.Saved;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            state = CaptionState.Stopped;
            message = saved ? "번역을 중지했습니다. 원문 자막은 저장했습니다." : "자막 작업을 중지했습니다.";
        }
        catch (Exception ex)
        {
            Paths.Log("subtitles", ex);
            state = CaptionState.Failed;
            message = (saved ? "원문은 저장했습니다. " : "") + (ex is OperationCanceledException ? "영상 정보를 읽는 시간이 초과됐습니다." : ex.Message);
        }
        finally
        {
            cancel = null;
            CurrentKey = "";
            Label = "";
            Percent = 0;
            if (!leaving)
            {
                if (ticket != null)
                {
                    if (state is not (CaptionState.Saved or CaptionState.Review)) db.SaveRequest(ticket.Key, null);
                    FinishTicket(ticket, state, message);
                }
                Changed?.Invoke();
                if (ticket == null || saved || state != CaptionState.Skipped)
                    Finished?.Invoke(db.FindMovie(movie.Key) ?? movie, message);
            }
        }
    }

    internal static bool SameTimes(IReadOnlyList<Cue> input, IReadOnlyList<Cue> output) =>
        input.Count == output.Count && input.Zip(output).All(p =>
            Math.Abs(p.First.Start - p.Second.Start) <= .00051 && Math.Abs(p.First.End - p.Second.End) <= .00051);
}


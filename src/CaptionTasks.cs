using System.Collections.ObjectModel;

namespace MoaPlay;

// A choice on the current queue, never a preference or a persisted request.
internal enum BatchPowerOff { Off, OnSuccess, AllowPartialFailure }
internal sealed record BatchEnd(int Id, string Summary, BatchPowerOff Choice, int Written, int Failures, bool Interrupted)
{
    internal bool CanPowerOff => Choice != BatchPowerOff.Off && !Interrupted && Written > 0 &&
        (Failures == 0 || Choice == BatchPowerOff.AllowPartialFailure);
}

public sealed partial class CaptionTasks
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
    CaptionGate? gate;
    readonly CaptionPace pace = new();
    internal bool Held => gate?.Held == true;
    internal bool CanHold => gate != null && !stopping && !leaving && cancel is { IsCancellationRequested: false };
    readonly BatchPace batchPace = new();
    internal string ClockDetail
    {
        get
        {
            if (Held) return "현재 작업을 일시정지했습니다. 계속하면 같은 위치에서 처리합니다.";
            string all = Remaining > 1 && !Paused && !stopping && Current is { } active
                ? CaptionPace.Estimate(batchPace.Remaining(active, pace.SecondsLeft)) : "";
            return all == "" ? pace.Detail : pace.Detail + "\n전체 작업   ·   " + all;
        }
    }
    bool driving, stopping, leaving;
    int savedCount, reviewCount, failedCount, skippedCount, stoppedCount;
    internal CaptionTicket? Current { get; private set; }
    internal ObservableCollection<CaptionTicket> Items { get; } = [];
    internal bool Paused { get; private set; }
    internal bool Stopping => stopping;
    internal int BatchId { get; private set; }
    internal BatchPowerOff PowerOff { get; private set; }
    internal bool KeepingAwake => PowerOff != BatchPowerOff.Off && !stopping && !leaving &&
        InBatch && !Held && (!Paused || Current != null);
    internal bool InBatch => driving || pending.Count > 0;
    internal int Remaining => pending.Count;
    internal int Done => Items.Count - Remaining;
    internal int RetryCount => failedCount + stoppedCount;
    internal string Summary => string.Join("   ·   ", new[] {
        $"완료 {savedCount:N0}", reviewCount > 0 ? $"검수 대기 {reviewCount:N0}" : "",
        skippedCount > 0 ? $"건너뜀 {skippedCount:N0}" : "", failedCount > 0 ? $"실패 {failedCount:N0}" : "",
        stoppedCount > 0 ? $"중지 {stoppedCount:N0}" : "" }.Where(t => t != ""));
    internal Func<SpeechJob, IProgress<SpeechStatus>, CancellationToken, Task<List<Cue>>> RunSpeech = Speech.Run;
    internal Func<Movie, bool>? PreserveEditor;
    internal Task Completion { get; private set; } = Task.CompletedTask;
    public event Action? Changed;
    public event Action<Movie, string>? Finished;
    internal event Action<BatchEnd>? BatchFinished;
    // Completion and a later review are separate operations. Reconcile only
    // the tickets for this film after the review's transaction has committed.
    internal event Action? HistoryChanged;
    void NotifyHistory()
    {
        try { HistoryChanged?.Invoke(); }
        catch (Exception ex) { Paths.Log("refresh-history", ex); }
    }

    internal void ReviewUpdated(string movieKey)
    {
        // UI refresh must not convert a committed write into a failed save.
        try { RefreshTickets(movieKey); }
        catch (Exception ex) { Paths.Log("refresh-tickets", ex); }
        NotifyHistory();
    }

    void RefreshTickets(string movieKey)
    {
        bool changed = false;
        foreach (var ticket in Items.Where(t => t.Key == movieKey &&
                     t.State is CaptionState.Saved or CaptionState.Review))
        {
            var latest = db.Local<CaptionReport>("reports", movieKey, ticket.Outcome.Id);
            if (latest == null) continue;
            var state = latest.HasReview ? CaptionState.Review : CaptionState.Saved;
            if (state != ticket.State)
            {
                int delta = state == CaptionState.Review ? 1 : -1;
                reviewCount += delta;
                savedCount -= delta;
            }
            ticket.Outcome = latest;
            ticket.Set(state, latest.Reviewed ? $"검수 완료   ·   전체 {latest.Total:N0}줄" :
                latest.Waiting.Length != 0 ? $"미확인 {latest.Waiting.Length:N0}줄   ·   전체 {latest.Total:N0}줄" : ticket.Detail);
            changed = true;
        }
        if (changed) Changed?.Invoke();
    }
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
        var saved = db.SavedLines(ticket.Key);
        double audio = db.SavedAudio(ticket.Key);
        if (audio > 0) ticket.Set(CaptionState.Waiting, $"음성 인식 {Times.Clock(audio)}까지 저장됨");
        ticket.Partial = audio > 0 || saved.Done > 0 || ticket.Request is { ResumeTranslation: true } or { Length: > 0 } or { Offset: > 0 };
        ticket.Duration = db.FindMovie(ticket.Key)?.Duration ?? 0;
        batchPace.Add(ticket);
        if (saved.Done > 0)
            ticket.Set(CaptionState.Waiting, $"번역 {saved.Done:N0} / {saved.Total:N0}줄 저장됨   ·   {CaptionModels.Name(ticket.Request.Options.Translation)}");
        pending.Add(ticket.Key);
        waiting.Enqueue(ticket);
        Items.Add(ticket);
    }

    internal void Clear()
    {
        if (Busy) return;
        db.PruneProgress();
        batchPace.Reset();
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
            .DistinctBy(r => r.Key), retry: true);
    }

    int Submit(IEnumerable<CaptionRequest> requests, BatchPowerOff? powerOff = null, bool retry = false)
    {
        if (leaving || stopping || Busy && !InBatch) return 0;
        var extra = requests.Where(r => db.FindMovie(r.Key) != null && !pending.Contains(r.Key)).ToArray();
        if (extra.Length == 0) return 0;
        db.QueueCaptions(extra, retry);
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

    internal void ToggleHold()
    {
        if (!CanHold) return;
        gate!.Set(!Held);
        pace.Pause(Held);
        batchPace.Pause(Held);
        Changed?.Invoke();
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
        db.DropProgress(ticket.Key);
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
        if (!ticket.Published && db.FindMovie(ticket.Key) != null)
        {
            var record = ticket.Outcome with
            {
                Request = ticket.Request,
                State = state,
                Detail = text,
                Seconds = Current == ticket ? batchPace.Elapsed : 0
            };
            db.SaveReport(record);
            ticket.Outcome = record;
            ticket.Published = true;
        }
        pending.Remove(ticket.Key);
        batchPace.End(ticket, state is CaptionState.Saved or CaptionState.Review ? batchPace.Elapsed : 0);
        ticket.Set(state, text);
        switch (state)
        {
            case CaptionState.Saved: savedCount++; break;
            case CaptionState.Review: reviewCount++; break;
            case CaptionState.Skipped: skippedCount++; break;
            case CaptionState.Stopped: stoppedCount++; break;
            case CaptionState.Failed: failedCount++; break;
        }
        NotifyHistory();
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
                    await Process(item, ticket.Request.Options.Job(item.FilePath) with
                    { Offset = ticket.Request.Offset, Length = ticket.Request.Length }, ticket.Request.Options.Korean, ticket);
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

    public Task Start(Movie movie, SpeechJob job, bool korean, string? subtitleSource = null)
    {
        if (Busy || leaving) return Task.CompletedTask;
        bool only = job.TranslateLines != null;
        string? source = only ? subtitleSource ?? movie.Subtitle : null;
        var options = new BatchOptions(job.Language, job.Cpu, job.Detect, job.Audio, job.Recognition,
            job.Translation, korean, only, false, job.ContextRadius, job.Plan);
        // Only persist jobs that can be reconstructed from a track in this library.
        if (options.Valid && ReferenceEquals(db.FindMovie(movie.Key), movie) &&
            (!only || !string.IsNullOrEmpty(source) && CaptionRequest.HasSource(movie, source) && File.Exists(source)))
        {
            var request = new CaptionRequest(movie.Key, movie.FilePath, movie.Size, movie.Stamp, options,
                source, Offset: job.Offset, Length: job.Length);
            Submit([request], BatchPowerOff.Off);
            return Completion;
        }
        return Process(movie, job, korean, null, subtitleSource);
    }

    async Task Process(Movie movie, SpeechJob job, bool korean, CaptionTicket? ticket, string? subtitleSource = null)
    {
        using var operation = new CancellationTokenSource();
        batchPace.Start();
        using var run = new CaptionGate();
        gate = run;
        job = job with { RunGate = run.Id };
        cancel = operation;
        var ct = operation.Token;
        CurrentKey = movie.Key;
        var originalPath = movie.FilePath;
        var selection = (movie.Subtitle, movie.SubHidden, movie.SubDelay);
        string original = ticket?.Request.Source ?? subtitleSource ?? movie.Subtitle;
        string message = "자막 작업을 중지했습니다.";
        var state = CaptionState.Stopped;
        bool saved = false, translating = false;
        var record = ticket?.Outcome ?? new CaptionReport(Guid.NewGuid().ToString("N"), DateTime.UtcNow,
            new(movie.Key, movie.FilePath, movie.Size, movie.Stamp, new(job.Language, job.Cpu, job.Detect, job.Audio,
                job.Recognition, job.Translation, korean, job.TranslateLines != null, false, job.ContextRadius, job.Plan), original),
            movie.DisplayTitle);
        var usedModels = new List<string>();
        var audioWarnings = ticket?.Request.SpeechWarnings ?? [];
        if (ticket?.Request.BeforeRepair is string previousSource)
            record = record with { BeforeRepair = previousSource, Repairs = ticket.Request.Repairs ?? [], Waiting = audioWarnings };
        var profile = db.Profile();
        job = job with { Style = profile.Style };
        bool refining = false;
        SubtitleTrack? primaryTrack = null;
        int initialFlags = 0;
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
        void SaveTrack(IEnumerable<Cue> cues, string text, string lang, int remaining = 0, Cue[]? revised = null, int changed = 0,
            bool automatic = false, SubtitleTrack? previous = null)
        {
            var m = Target();
            string file = primaryTrack?.File ?? db.SaveCaptionCopy(m, cues, lang);
            bool use = (m.Subtitle, m.SubHidden, m.SubDelay) == selection && PreserveEditor?.Invoke(m) != true;
            CaptionRequest? next = !translating && korean && ticket != null
                ? ticket.Request with
                {
                    Source = file,
                    ResumeTranslation = true,
                    BeforeRepair = previous?.File,
                    Repairs = record.Repairs,
                    SpeechWarnings = audioWarnings
                } : null;
            string note = remaining > 0 ? $" · 원문 잔여 {remaining:N0}줄" : "";
            var label = $"{text}   ·   {stamp}{range}{note}";
            SubtitleTrack? modelTrack = null;
            if (revised != null && (changed > 0 || automatic))
            {
                modelTrack = primaryTrack ?? new($"{text}   ·   {stamp}{range}" + (initialFlags > 0 ? $" · 원문 잔여 {initialFlags:N0}줄" : ""), file, original);
                file = db.SaveCaptionCopy(m, revised, lang);
                label = automatic ? $"한국어 번역 · 자동 검수 {changed:N0}줄 개선   ·   {stamp}{range}{note}" :
                    $"{text} · 사전 적용 {changed:N0}줄   ·   {stamp}{range}{note}";
            }
            record = record with
            {
                Request = ticket?.Request ?? record.Request,
                Total = cues.Count(),
                Track = file,
                First = modelTrack?.File ?? file,
                Models = [.. usedModels],
                Seconds = batchPace.Elapsed,
                State = remaining > 0 || record.Waiting.Length > 0 ? CaptionState.Review : CaptionState.Saved,
                BeforeRepair = previous?.File ?? record.BeforeRepair
            };
            if (ticket != null) ticket.Outcome = record;
            db.CommitCaption(m, label, file, translating ? original : null, use, ticket, next, modelTrack: modelTrack,
                report: translating || !korean ? record : null, priorOriginal: previous);
            if (!translating) original = file;
            if (use) selection = (m.Subtitle, m.SubHidden, m.SubDelay);
            saved = true;
        }
        try
        {
            string recognitionName = job.Recognition switch
            {
                RecognitionMode.Large => "Whisper large-v3",
                RecognitionMode.Detailed => "Whisper turbo 정밀",
                _ => "Whisper turbo"
            };
            pace.Begin(recognitionName, false);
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
                await run.Continue(ct);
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
                bool recheck = false;
                var progress = new Progress<SpeechStatus>(s =>
                {
                    if (ct.IsCancellationRequested || cancel != operation || translating || recheck) return;
                    pace.Update(s);
                    int p = (int)(s.Percent * (korean ? .6 : 1) * (job.Plan?.Repair == true ? .72 : 1));
                    Report($"{s.Message}   ·   {p}%   ·   {s.Count:N0}줄", p);
                });
                usedModels.Add(recognitionName);
                if (ticket != null) job = job with { AudioResume = db.BeginSpeech(ticket.Key, job) };
                var lines = await Task.Run(() => RunSpeech(job, progress, ct), ct);
                await run.Continue(ct);
                rows = [.. lines];
                if (rows.Length == 0) throw new InvalidDataException("인식된 대사가 없습니다.");
                string label = job.Language == "auto" ? "원어 자막" : language + " 원문";
                string suffix = job.Language == "auto" ? "original" : job.Language;
                SubtitleTrack? prior = null;
                if (job.Plan is { Repair: true } repair)
                {
                    recheck = true;
                    string engine = repair.FullModel ? "Whisper large-v3" : "Whisper turbo 정밀";
                    int end = korean ? 60 : 100;
                    var step = new Progress<double>(value =>
                    {
                        if (cancel == operation && !translating && !ct.IsCancellationRequested)
                            Report($"말소리 검사와 부분 재인식   ·   {engine}   ·   {value:P0}", (int)(end * (.72 + value * .28)));
                    });
                    var scan = await Task.Run(() => SpeechRecheck.Analyze(job, rows, 0, repair.FullModel,
                        step, ct, RunSpeech, run), ct);
                    await run.Continue(ct);
                    var revised = SpeechRepair.Apply(rows, SpeechRepair.Suggested(rows, scan.Choices));
                    audioWarnings = scan.Unresolved(revised);
                    record = record with { Repairs = revised.Details, Waiting = audioWarnings };
                    if (scan.Spots.Length > 0) usedModels.Add(engine + " 재인식");
                    if (revised.Details.Length != 0)
                    {
                        prior = new($"{label} · 재인식 전   ·   {stamp}{range}", db.SaveCaptionCopy(Target(), rows, suffix));
                        label += $" · 부분 재인식 {revised.Details.Length:N0}줄";
                        rows = revised.Source;
                    }
                }
                SaveTrack(rows, label, suffix, previous: prior);
                message = $"원어 자막 {rows.Length:N0}줄을 저장했습니다.";
            }
            if (korean)
            {
                if (rows.Length == 0) throw new InvalidDataException("번역할 원문이 없습니다.");
                translating = true;
                var offset = saved ? 60 : 0;
                int primaryEnd = job.Plan?.Second != null ? 80 : 100;
                var progress = new Progress<SpeechStatus>(s =>
                {
                    if (ct.IsCancellationRequested || cancel != operation || refining) return;
                    pace.Update(s);
                    int p = offset + (int)(s.Percent * (primaryEnd - offset) / 100d);
                    Report($"{s.Message}   ·   {p}%", p);
                });
                string model = CaptionModels.Name(job.Translation);
                var linkedFile = db.ResolveTranslation(job.Translation);
                usedModels.Add(model);
                var entries = db.TermsFor(movie);
                var glossary = db.Settings.MakeGlossaryCopy ? new TranslationTerms(entries) : TranslationTerms.Empty;
                var translation = job with { TranslateLines = rows, LinkedFile = linkedFile, AudioResume = null };
                ResumePoint? resume = null;
                bool changed = false;
                string signature = "";
                List<Cue>? previousFirst = null;
                if (ticket != null)
                {
                    signature = await Task.Run(() => TranslationJournal.Signature(translation), ct);
                    if (ticket.Request.Primary is { } primary && primary.Signature == signature &&
                        movie.Tracks.FirstOrDefault(t => t.File == primary.Path && t.SourceFile == original) is { } existing)
                    {
                        previousFirst = await Task.Run(() =>
                        {
                            try
                            {
                                var lines = Subs.Read(primary.Path);
                                return SameTimes(rows, lines) && ReviewIdentity.Content(rows, lines) == primary.Pair ? lines : null;
                            }
                            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { return null; }
                        }, ct);
                        if (previousFirst != null) primaryTrack = existing;
                    }
                    await run.Continue(ct);
                    int old = db.SavedLines(ticket.Key).Done;
                    resume = db.BeginTranslation(ticket.Key, signature, rows.Length);
                    changed = old > 0 && resume.Done == 0;
                }
                int done = resume?.Done ?? 0;
                pace.Begin(model, Held, done, rows.Length);
                Report(changed ? "원문이나 모델이 바뀌어 처음부터 번역합니다" :
                    done > 0 ? $"{model}   ·   저장한 {done:N0}줄부터 이어서 번역합니다" : $"{model} 한국어 번역을 시작합니다",
                    offset + (int)((primaryEnd - offset) * done / rows.Length));
                var track = new TranslationProgress(progress);
                var translations = previousFirst ?? await Task.Run(() => RunSpeech(translation with { Resume = resume }, track, ct), ct);
                await run.Continue(ct);
                if (!SameTimes(rows, translations))
                    throw new IOException("자막 줄 수 또는 표시 시각이 일치하지 않아 번역 결과를 적용하지 않았습니다.");
                refining = true;
                var first = translations.ToArray();
                async Task VerifySource()
                {
                    if (ticket == null) return;
                    var check = await Task.Run(() => Subs.Read(original), ct);
                    await run.Continue(ct);
                    if (!SameTimes(rows, check) || !rows.Select(c => c.Text.Trim().ReplaceLineEndings("\n"))
                        .SequenceEqual(check.Select(c => c.Text.Trim().ReplaceLineEndings("\n"))))
                        throw new IOException("작업 중 원문이 변경됐습니다. 원문을 확인한 뒤 다시 시도하세요.");
                }
                Refined? quality = null;
                if (job.Plan?.Second != null || glossary != TranslationTerms.Empty)
                    initialFlags = await Task.Run(() => Warnings(rows, first, ReviewIssue.Original, ct).Length, ct);
                if (job.Plan is { Second: not null } passes)
                {
                    // Commit a playable but inactive copy before switching models.
                    await VerifySource();
                    if (ticket != null && primaryTrack == null)
                    {
                        var m = Target();
                        string file = db.SaveCaptionCopy(m, first, "ko");
                        string label = $"한국어 번역 · {model}   ·   {stamp}{range}" + (initialFlags > 0 ? $" · 원문 잔여 {initialFlags:N0}줄" : "");
                        var next = ticket.Request with
                        {
                            Source = original,
                            ResumeTranslation = true,
                            Primary = new(file, signature, ReviewIdentity.Content(rows, first))
                        };
                        db.CommitCaption(m, label, file, original, false, ticket, next);
                        primaryTrack = m.Tracks[^1];
                    }
                    if (primaryTrack != null)
                        record = record with
                        {
                            Total = first.Length,
                            First = primaryTrack.File,
                            Track = primaryTrack.File,
                            Fingerprint = ReviewIdentity.Content(rows, first)
                        };
                    quality = await Refine(translation, rows, first, passes,
                        db.Settings.MakeGlossaryCopy ? entries : [], profile, run, ct, name => usedModels.Add(name));
                }
                await VerifySource();
                if (primaryTrack != null && ticket?.Request.Primary is { } checkpoint && (Target().Tracks.All(t =>
                    t.File != primaryTrack.File || t.SourceFile != original) || await Task.Run(() =>
                        ReviewIdentity.Content(rows, Subs.Read(primaryTrack.File)), ct) != checkpoint.Pair))
                    throw new IOException("부분 번역 중 최초 번역 파일이 바뀌었습니다. 원문과 번역을 확인해 주세요.");
                var edited = quality == null ? await Task.Run(() => glossary.Apply(rows, translations, ct), ct)
                    : (Copy: (Cue[]?)quality.Result, Changed: quality.Replaced);
                var final = edited.Copy ?? first;
                var issues = quality?.Waiting ?? await Task.Run(() => Warnings(rows, final, PassPlan.Default, ct), ct);
                if (audioWarnings.Length > 0)
                    issues = issues.Concat(audioWarnings).GroupBy(i => i.Index).Select(g => new ReviewLine(g.Key,
                        g.First().Issue, string.Join(" · ", g.Where(x => x.Note != "").Select(x => x.Note)))).OrderBy(i => i.Index).ToArray();
                var mark = await Task.Run(() => ReviewIdentity.Content(rows, final), ct);
                await run.Continue(ct);
                record = record with
                {
                    Total = rows.Length,
                    Waiting = issues,
                    Replaced = edited.Changed,
                    Retried = quality?.Candidates.Select(c => c.Index).Distinct().Count() ?? 0,
                    Candidates = quality?.Candidates ?? [],
                    Settings = quality?.Settings ?? [],
                    Fingerprint = mark
                };
                int remaining = issues.Count(line => line.Issue.HasFlag(ReviewIssue.Original));
                if (quality == null) remaining = Math.Max(remaining, track.OriginalCount);
                SaveTrack(first, "한국어 번역 · " + model, "ko", remaining, edited.Copy, edited.Changed, quality != null);
                message = $"한국어 자막 {rows.Length:N0}줄을 저장했습니다.";
                if (quality != null)
                    message += $" 재번역 {record.Retried:N0}줄 · 자동 개선 {record.Replaced:N0}줄 · 확인 {issues.Length:N0}줄";
                else if (edited.Changed > 0) message += $" 사전 적용본도 만들었습니다. ({edited.Changed:N0}줄)";
                if (remaining > 0) message += $" 원문이 남은 {remaining:N0}줄을 확인해 주세요.";
                if (remaining > 0 || issues.Length > 0) state = CaptionState.Review;
                Report(message, 100);
            }
            if (state != CaptionState.Review) state = record.Waiting.Length > 0 ? CaptionState.Review : CaptionState.Saved;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            state = CaptionState.Stopped;
            message = primaryTrack != null ? "부분 번역을 중지했습니다. 최초 번역을 보관했습니다." :
                saved ? "번역을 중지했습니다. 원문 자막은 저장했습니다." : "자막 작업을 중지했습니다.";
        }
        catch (Exception ex)
        {
            Paths.Log("subtitles", ex);
            state = CaptionState.Failed;
            message = (primaryTrack != null ? "최초 번역을 보관했습니다. " : saved ? "원문은 저장했습니다. " : "") + (ex is OperationCanceledException ? "영상 정보를 읽는 시간이 초과됐습니다." : ex.Message);
        }
        finally
        {
            gate = null;
            cancel = null;
            CurrentKey = "";
            Label = "";
            Percent = 0;
            if (!leaving)
            {
                if (ticket != null)
                {
                    if (state is not (CaptionState.Saved or CaptionState.Review)) db.SaveRequest(ticket.Key, null);
                    string detail = message;
                    if (state is CaptionState.Saved or CaptionState.Review && pace.Speed.Length > 0)
                        detail += "   ·   " + pace.Speed;
                    else if (state is CaptionState.Stopped or CaptionState.Failed)
                    {
                        if (db.SavedLines(ticket.Key).Done is > 0 and var n) detail += $"   ·   {n:N0}줄부터 다시 시도 가능";
                        else if (db.SavedAudio(ticket.Key) is > 0 and var audio) detail += $"   ·   음성 {Times.Clock(audio)}부터 다시 시도 가능";
                    }
                    if (!ticket.Published) ticket.Outcome = record with { Models = [.. usedModels] };
                    FinishTicket(ticket, state, detail);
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


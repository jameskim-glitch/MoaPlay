namespace MoaPlay;

// All library writes run on the dispatcher. Network and inference run asynchronously.
// Resolve by identity at commit so edits, removals, relinks and rescans during a lookup are safe.
internal sealed class CatalogTasks(Library db, IProductSource source)
{
    internal IProfileSource? Profiles => source as IProfileSource;
    internal IFilmSource? Films => source as IFilmSource;
    sealed record Target(string Id, string Path, string Code, bool Fixed, WorkInfo? Before);
    sealed record Job(ProductNumber Number, Target[] Files, bool Force, bool Translate, bool Genres, bool GenreOnly, bool Repair, string Batch);
    sealed record PendingJob(Job Job, WorkInfo Value, Dictionary<string, WorkInfo> Attached);
    readonly Queue<Job> queue = new();
    readonly HashSet<string> queued = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, WorkInfo> recent = new(StringComparer.OrdinalIgnoreCase);
    readonly List<string> problems = [];
    readonly Dictionary<string, string> learned = new(StringComparer.Ordinal);
    bool onlyGenres, onlyRepair;
    CancellationTokenSource? active;
    public bool Busy => active != null;
    public string Status { get; private set; } = "";
    public string Summary { get; private set; } = "";
    public int Total
    {
        get; private set;
    }
    public int Done
    {
        get; private set;
    }
    public int Updated
    {
        get; private set;
    }
    public int Failed
    {
        get; private set;
    }
    public int Partial
    {
        get; private set;
    }
    public int Skipped
    {
        get; private set;
    }
    public IReadOnlyList<string> Problems => problems;
    public event Action? Changed;
    public event Action<Movie>? RecordChanged;
    public event Action<string>? Finished;
    public bool Includes(Movie m) => queued.Contains(m.Key);
    public void Cancel() => active?.Cancel();
    public Task Completion { get; private set; } = Task.CompletedTask;
    public static bool Incomplete(Movie m, bool translate, bool photos, bool genres = true) => genres && m.NeedsGenres || m.Online == null || !m.Online.HasImage || m.Online.PlotJa == "" || m.Online.Cast.Length == 0 || translate && m.Online.NeedsTranslation || photos && m.Online.MissingPhotos;
    public int Submit(IEnumerable<Movie> list, bool force = false, bool allowUnrecognized = false, bool translate = true, bool genreOnly = false, bool repair = false)
    {
        if (active?.IsCancellationRequested == true)
            return 0;
        var batch = Guid.NewGuid().ToString("N");
        var plans = list.DistinctBy(m => m.Key).Where(m => !queued.Contains(m.Key))
            .Where(m => repair ? m.CanRepair : !genreOnly || m.NeedsGenres)
            .Select(m => (Item: m, Number: genreOnly || repair ? ProductIds.Input("cid=" + m.Online!.ProductId) : ProductIds.For(m)))
            .Where(p => p.Number != null && (allowUnrecognized || p.Number.Auto || p.Item.CodeFixed))
            .GroupBy(x => (x.Number!.Key, repair ? x.Item.Online?.TitleJa : null, repair ? x.Item.Online?.PlotJa : null,
                repair && db.Words.Repair(x.Item.Online!.TitleJa, x.Item.Online!.TitleKo), repair && db.Words.Repair(x.Item.Online!.PlotJa, x.Item.Online!.PlotKo))).Select(g => new Job(g.First().Number!, g.Select(p => new Target(p.Item.Key, p.Item.FilePath, p.Item.Code, p.Item.CodeFixed, p.Item.Online)).ToArray(), force, repair || translate && !genreOnly, !repair && (genreOnly || db.Settings.GenreTags), !repair && genreOnly, repair, batch)).ToArray();
        if (plans.Length == 0)
            return 0;
        if (!Busy)
        {
            Updated = Failed = Partial = Skipped = Total = Done = 0;
            onlyGenres = genreOnly;
            onlyRepair = repair;
            problems.Clear();
            learned.Clear();
            recent.Clear();
            Summary = "";
            foreach (var m in db.Items)
            {
                if (m.Online is not { } v)
                    continue;
                Learn(v);
                if (DateTime.UtcNow - v.SavedUtc > TimeSpan.FromDays(30) || ProductIds.Input(v.SourceCode) is not { } id)
                    continue;
                if (!recent.TryGetValue(id.Key, out var old) || old.SavedUtc < v.SavedUtc)
                    recent[id.Key] = v;
            }
        }
        onlyGenres &= genreOnly;
        onlyRepair &= repair;
        foreach (var job in plans)
        {
            foreach (var target in job.Files)
                queued.Add(target.Id);
            queue.Enqueue(job);
        }
        Total += plans.Length;
        if (!Busy)
        {
            active = new CancellationTokenSource();
            Completion = Run(active.Token);
        }
        Changed?.Invoke();
        return plans.Length;
    }
    void Set(string value)
    {
        Status = value;
        Changed?.Invoke();
    }
    void Problem(string code, string error)
    {
        if (problems.Count < 80)
            problems.Add(code + "   ·   " + error);
    }
    void Release(Job job)
    {
        foreach (var file in job.Files)
        {
            queued.Remove(file.Id);
            if (db.FindMovie(file.Id) is { } movie)
                RecordChanged?.Invoke(movie);
        }
    }
    Movie? Current(Target target)
    {
        var item = db.FindMovie(target.Id);
        return item != null && item.FilePath == target.Path && item.Code == target.Code && item.CodeFixed == target.Fixed && ReferenceEquals(item.Online, target.Before) ? item : null;
    }
    void Learn(WorkInfo work)
    {
        foreach (var g in work.Genres)
            if (g.Korean != "")
                learned.TryAdd(g.Original, g.Korean);
    }
    WorkInfo Reuse(WorkInfo work)
    {
        if (!work.Genres.Any(g => g.Korean == "" && learned.ContainsKey(g.Original)))
            return work;
        return work with
        {
            Genres = work.Genres.Select(g => g.Korean == "" && learned.TryGetValue(g.Original, out var ko) ? g with { Korean = ko } : g).ToArray()
        };
    }
    bool NeedLanguage(WorkInfo info, bool text, bool labels) => text && info.NeedsTranslation ||
        labels && info.Genres.Any(g => g.Waiting(db.Settings.GenreNames));
    const string GenreIssue = "장르 조회 · ";
    void Apply(Movie movie, Job job, WorkInfo data)
    {
        db.ModifyInfo(movie, m =>
        {
            if (!job.GenreOnly)
            {
                m.SetInfo(data, false, job.Number.Text);
                return;
            }
            if (m.Online is not { } current || current.ProductId != data.ProductId)
                throw new InvalidDataException("장르를 적용할 상품이 바뀌었습니다.");
            // Different cuts sharing an ID may have distinct timestamps, credits, covers and localizations.
            m.Online = current with
            {
                Genres = data.Genres
            };
            m.Online.Validate();
            if (m.MatchNote.StartsWith(GenreIssue, StringComparison.Ordinal))
                m.MatchNote = "";
        }, job.Batch);
    }
    void SetIssue(Movie movie, Job job, string error)
    {
        if (!job.GenreOnly)
            movie.MatchNote = error;
        else if (movie.MatchNote == "" || movie.MatchNote.StartsWith(GenreIssue, StringComparison.Ordinal))
            movie.MatchNote = GenreIssue + error;
    }
    async Task<WorkInfo> GetWork(Job job, CancellationToken ct, Dictionary<string, GenreTag[]?> fetched, int remaining)
    {
        var code = job.Number;
        if (job.GenreOnly)
        {
            var basis = job.Files.Select(t => t.Before!).OrderByDescending(w => w.Genres.Length).First();
            var labels = basis.Genres;
            if (labels.Length == 0)
            {
                // Group at most five existing IDs; translated-but-missing text is repaired locally.
                if (!fetched.ContainsKey(basis.ProductId))
                {
                    var ids = queue.Take(remaining).Prepend(job)
                        .Where(next => next.GenreOnly && next.Files.Any(t => Current(t) != null) && next.Files.All(t => t.Before!.Genres.Length == 0))
                        .Select(next => next.Files[0].Before!.ProductId).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                    var found = await source.FetchGenreSet(ids, ct);
                    foreach (var id in ids)
                        fetched[id] = found.GetValueOrDefault(id);
                }
                labels = fetched.GetValueOrDefault(basis.ProductId) ?? throw new LookupProblem("연결된 상품과 일치하는 장르를 확인하지 못했습니다.");
            }
            if (labels.Length == 0)
                throw new LookupProblem("공개된 장르가 없습니다.");
            return Reuse(basis with
            {
                Genres = labels
            });
        }
        WorkInfo record;
        if (!job.Force && recent.TryGetValue(code.Key, out var cached) && cached.HasImage && ProductIds.Matches(code, cached.ProductId) && cached.Cast.Length > 0 && cached.PlotJa.Length > 0 &&
           (!db.Settings.CatalogPhotos || !cached.MissingPhotos) && (!job.Genres || cached.Genres.Length != 0))
            record = cached;
        else
            record = await source.Fetch(code, ct, db.Settings.CatalogPhotos, job.Genres);
        if (recent.TryGetValue(code.Key, out var previous))
            record = record.FillFrom(previous);
        if (!job.Genres && record.Genres.Length > 0)
            record = record with
            {
                Genres = []
            };
        return Reuse(record);
    }
    public async Task<WorkInfo> Preview(ProductNumber number, bool translate, Action<string> stage, CancellationToken ct)
    {
        stage("FANZA에서 작품 정보를 찾고 있습니다");
        bool labels = db.Settings.GenreTags;
        var v = await source.Fetch(number, ct, db.Settings.CatalogPhotos, labels);
        if (labels)
        {
            if (learned.Count == 0)
                foreach (var m in db.Items)
                    if (m.Online is { } prev)
                        Learn(prev);
            v = Reuse(v);
        }
        ct.ThrowIfCancellationRequested();
        if (!ProductIds.Matches(number, v.ProductId))
            throw new LookupProblem("상품 번호가 일치하지 않습니다.");
        if (NeedLanguage(v, translate, labels))
        {
            stage("작품 정보를 이 PC에서 번역 중입니다");
            try
            {
                var values = await Localize.Batch([v], db.Settings.Cpu, n => { if (!ct.IsCancellationRequested) stage($"한국어로 번역 중   ·   {n}%"); }, ct, [translate], [labels], db.Settings.GenreNames, db.Words);
                v = values[0];
                Learn(v);
            }
            catch (Exception e) when (e is not OperationCanceledException) { Paths.Log("info-translate", e); }
        }
        ct.ThrowIfCancellationRequested();
        return v;
    }
    async Task Run(CancellationToken ct)
    {
        // Queue processing only after the scanner has returned to the message loop.
        await Task.Yield();
        string halt = "";
        try
        {
            while (queue.Count > 0)
            {
                var batch = new List<PendingJob>();
                var fetched = new Dictionary<string, GenreTag[]?>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < 5 && queue.Count > 0; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var job = queue.Dequeue();
                    var code = job.Number;
                    if (!job.Files.Any(t => Current(t) != null))
                    {
                        Skipped += job.Files.Length;
                        Done++;
                        Release(job);
                        continue;
                    }
                    int translatingBefore = batch.Count;
                    if (job.Repair)
                    {
                        // Re-translate only the affected source fields. Do not fetch or empty old translations while waiting.
                        var previous = job.Files[0].Before!;
                        var masked = previous with
                        {
                            TitleJa = db.Words.Repair(previous.TitleJa, previous.TitleKo) ? previous.TitleJa : "",
                            PlotJa = db.Words.Repair(previous.PlotJa, previous.PlotKo) ? previous.PlotJa : "",
                            TitleKo = "",
                            PlotKo = "",
                            Genres = []
                        };
                        var same = job.Files.Where(t => Current(t) is { KeepWording: false }).ToDictionary(t => t.Id, t => t.Before!);
                        Skipped += job.Files.Length - same.Count;
                        batch.Add(new(job, masked, same));
                        Done++;
                        Set($"가림말 정리   ·   {Done:N0} / {Total:N0}");
                        continue;
                    }
                    var progressLabel = job.GenreOnly ? "장르 조회" : "작품 조회";
                    var displayCode = job.GenreOnly ? job.Files[0].Before!.SourceCode : code.Text;
                    Set($"{progressLabel}   ·   {Done + 1:N0} / {Total:N0}   ·   {displayCode}");
                    try
                    {
                        var record = await GetWork(job, ct, fetched, 4 - i);
                        ct.ThrowIfCancellationRequested();
                        if (!ProductIds.Matches(code, record.ProductId))
                            throw new LookupProblem("다른 품번의 응답이라 적용하지 않았습니다.");
                        if (!job.GenreOnly)
                            recent[code.Key] = record;
                        Learn(record);
                        var assigned = new Dictionary<string, WorkInfo>();
                        foreach (var target in job.Files)
                        {
                            ct.ThrowIfCancellationRequested();
                            var movie = Current(target);
                            if (movie == null)
                            {
                                Skipped++;
                                continue;
                            }
                            if (record.JacketOnly && movie.Online != null && movie.Online.ProductId != record.ProductId)
                            {
                                Skipped++;
                                Problem(job.Number.Text, "다른 상품의 표지 대신 기존 정보를 유지했습니다.");
                                continue;
                            }
                            Apply(movie, job, record);
                            assigned[movie.Key] = movie.Online!;
                            Updated++;
                            RecordChanged?.Invoke(movie);
                        }
                        if (assigned.Count > 0)
                        {
                            if (NeedLanguage(record, job.Translate, job.Genres))
                                batch.Add(new(job, record, assigned));
                            else
                                CheckComplete(job, record);
                        }
                    }
                    catch (LookupProblem issue)
                    {
                        ct.ThrowIfCancellationRequested();
                        Failed += job.Files.Length;
                        Problem(displayCode, issue.Message);
                        foreach (var t in job.Files)
                            if (Current(t) is { } m)
                            {
                                db.ModifyInfo(m, x => SetIssue(x, job, issue.Message));
                                RecordChanged?.Invoke(m);
                            }
                        if (issue.Stop)
                            halt = issue.Message;
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        Paths.Log("info-fetch", e);
                        const string problem = "작품 정보 처리에 실패했습니다.";
                        Failed += job.Files.Length;
                        Problem(displayCode, problem);
                        foreach (var t in job.Files)
                            if (Current(t) is { } m)
                                db.ModifyInfo(m, x => SetIssue(x, job, problem));
                    }
                    if (batch.Count == translatingBefore)
                        Release(job);
                    Done++;
                    Changed?.Invoke();
                    if (halt != "")
                        break;
                    if (i % 2 == 1)
                        await Task.Yield();
                }
                if (batch.Count > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    Set($"작품 번역 준비   ·   조회 {Done:N0} / {Total:N0}");
                    WorkInfo[] results = batch.Select(x => x.Value).ToArray();
                    bool translating = true;
                    try
                    {
                        results = await Localize.Batch(results, db.Settings.Cpu, p =>
                        {
                            if (translating && !ct.IsCancellationRequested)
                                Set($"작품 번역   ·   {p}%   ·   조회 {Done:N0} / {Total:N0}");
                        }, ct, batch.Select(b => b.Job.Translate).ToArray(), batch.Select(b => b.Job.Genres).ToArray(), db.Settings.GenreNames, db.Words);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException) { Paths.Log("info-translate", ex); }
                    finally { translating = false; }
                    ct.ThrowIfCancellationRequested();
                    for (int i = 0; i < batch.Count; i++)
                    {
                        var pending = batch[i];
                        var work = results[i];
                        if (pending.Job.Repair)
                        {
                            foreach (var target in pending.Job.Files.Where(t => pending.Attached.ContainsKey(t.Id)))
                            {
                                ct.ThrowIfCancellationRequested();
                                if (Current(target) is not { KeepWording: false } movie)
                                {
                                    Skipped++;
                                    continue;
                                }
                                var before = target.Before!;
                                string t = work.TitleKo, p = work.PlotKo;
                                if (t == "" && p == "")
                                {
                                    Failed++;
                                    Problem(before.SourceCode, "다시 번역하지 못해 이전 정보를 유지했습니다.");
                                    continue;
                                }
                                db.ModifyInfo(movie, v => v.Online = before with
                                {
                                    TitleKo = db.Words.Repair(before.TitleJa, before.TitleKo) && t != "" ? t : before.TitleKo,
                                    PlotKo = db.Words.Repair(before.PlotJa, before.PlotKo) && p != "" ? p : before.PlotKo
                                }, pending.Job.Batch);
                                if (db.Words.Repair(before.TitleJa, before.TitleKo) && t == "" || db.Words.Repair(before.PlotJa, before.PlotKo) && p == "")
                                    Partial++;
                                Updated++;
                                RecordChanged?.Invoke(movie);
                            }
                            Release(pending.Job);
                            continue;
                        }
                        if (!pending.Job.GenreOnly)
                            recent[pending.Job.Number.Key] = work;
                        Learn(work);
                        if (!ReferenceEquals(work, pending.Value))
                            foreach (var target in pending.Job.Files)
                            {
                                var m = db.FindMovie(target.Id);
                                if (m == null || m.FilePath != target.Path || !pending.Attached.TryGetValue(m.Key, out var before) || !ReferenceEquals(m.Online, before))
                                    continue;
                                Apply(m, pending.Job, work);
                                RecordChanged?.Invoke(m);
                            }
                        CheckComplete(pending.Job, work);
                        Release(pending.Job);
                    }
                }
                if (halt != "")
                    break;
            }
        }
        catch (OperationCanceledException) { halt = "조회를 중지했습니다."; }
        catch (Exception ex) { Paths.Log("info-queue", ex); halt = "저장에 실패했습니다. 데이터 폴더를 확인하세요."; }
        finally
        {
            queue.Clear();
            queued.Clear();
            recent.Clear();
            Summary = (halt != "" ? halt + "  " : "") + (onlyRepair ? $"가림말 다시 번역 {Updated:N0}편" : onlyGenres ? $"장르 정보 저장 {Updated:N0}편" : $"정보 저장 {Updated:N0}편") +
                (Partial > 0 ? $"   ·   일부 정보 없음 {Partial:N0}편" : "") + (Failed > 0 ? $"   ·   실패 {Failed:N0}편" : "") +
                (Skipped > 0 ? $"   ·   변경되어 건너뜀 {Skipped:N0}편" : "");
            active?.Dispose();
            active = null;
            Status = "";
            Changed?.Invoke();
            Finished?.Invoke(Summary);
        }
    }
    void CheckComplete(Job job, WorkInfo v)
    {
        if (!job.GenreOnly && v.JacketOnly)
        {
            Partial += job.Files.Length;
            Problem(job.Number.Text, "공식 표지만 확인됨 · 공개 작품 정보 없음");
            return;
        }
        List<string> missing = [];
        if (job.Genres && v.Genres.Length == 0)
            missing.Add("장르");
        else if (job.Genres && v.Genres.Any(g => g.Waiting(db.Settings.GenreNames)))
            missing.Add("장르 번역");
        if (!job.GenreOnly && !v.HasImage)
            missing.Add("표지");
        if (!job.GenreOnly && v.Cast.Length == 0)
            missing.Add("배우");
        if (!job.GenreOnly && v.PlotJa == "")
            missing.Add("소개");
        if (!job.GenreOnly && db.Settings.CatalogPhotos && v.MissingPhotos)
            missing.Add("배우 사진");
        if (job.Translate && v.NeedsTranslation)
            missing.Add("번역");
        if (missing.Count == 0)
            return;
        Partial += job.Files.Length;
        Problem(job.Number.Text, string.Join("·", missing) + " 정보 없음");
    }
}

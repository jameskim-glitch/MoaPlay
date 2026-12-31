namespace MoaPlay;

internal sealed record RepairLine(int Index, string Previous, string Current, string Why);
internal sealed record ReviewLine(int Index, ReviewIssue Issue, string Note = "");
internal sealed record PassCandidate(int Index, TranslationMode Model, string Text, string Why = "");
internal sealed record CaptionReport(string Id, DateTime Created, CaptionRequest Request, string Title)
{
    public string Track { get; init; } = "";
    public string First { get; init; } = "";
    public string BeforeRepair { get; init; } = "";
    public CaptionState State { get; init; }
    public string Detail { get; init; } = "";
    public double Seconds { get; init; }
    public int Total { get; init; }
    public int Retried { get; init; }
    public int Replaced { get; init; }
    public bool Reviewed { get; init; }
    public ReviewLine[] Waiting { get; init; } = [];
    public RepairLine[] Repairs { get; init; } = [];
    public PassCandidate[] Candidates { get; init; } = [];
    public string Fingerprint { get; init; } = "";
    public string[] Models { get; init; } = [];
    public Dictionary<TranslationMode, string> Settings { get; init; } = [];
    internal string MovieKey => Request.Key;
    // Older workers can report untranslated segments without a line map.
    internal bool HasReview => !Reviewed && (State == CaptionState.Review || State == CaptionState.Saved && Waiting.Length != 0);
    internal string Label => State switch
    {
        CaptionState.Failed => "실패",
        CaptionState.Stopped => "중지",
        CaptionState.Skipped => "건너뜀",
        _ => Reviewed ? "검수 완료" : HasReview ? "검수 대기" : "완료"
    };
}

public sealed partial class Library
{
    internal void SaveReport(CaptionReport record, Microsoft.Data.Sqlite.SqliteTransaction? tx = null) =>
        PutLocal("reports", record, record.MovieKey, record.Id, tx);
    // Long batches can contain thousands of translations per title. Do not
    // materialize alternative text or before/after speech pairs just to list jobs.
    internal List<CaptionReport> ReportListRows()
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT json_remove(doc, '$.Candidates', '$.Repairs', '$.Request.Repairs', '$.Request.SpeechWarnings', '$.Settings')
            FROM workspace_data WHERE area='reports' AND json_valid(doc) ORDER BY stamp DESC
            """;
        using var rows = cmd.ExecuteReader();
        List<CaptionReport> reports = [];
        while (rows.Read())
            if (System.Text.Json.JsonSerializer.Deserialize<CaptionReport>(rows.GetString(0)) is { } r) reports.Add(r);
        return [.. reports.OrderByDescending(r => r.Created)];
    }
    internal List<CaptionReport> Reports(string? key = null) => [.. Recent<CaptionReport>("reports", key).OrderByDescending(r => r.Created)];
}

internal sealed record Refined(Cue[] Result, int Replaced, ReviewLine[] Waiting, PassCandidate[] Candidates, Dictionary<TranslationMode, string> Settings);

public sealed partial class CaptionTasks
{
    internal int RetryHistory(IEnumerable<CaptionReport> records)
    {
        if (Busy) return 0;
        return Submit(records.Where(r => r.State is CaptionState.Failed or CaptionState.Stopped)
            .Select(r => r.Request).Where(r => r.Options.Valid && db.FindMovie(r.Key) is { } m && r.Matches(m))
            .DistinctBy(r => r.Key), BatchPowerOff.Off, retry: true);
    }

    internal static SpeechJob Sparse(SpeechJob basis, Cue[] source, int[] indices, TranslationMode mode, string? link) =>
        basis with
        {
            TranslateLines = indices.Select(i => source[i]).ToArray(),
            Translation = mode,
            LinkedFile = link,
            Leading = null,
            Trailing = null,
            Resume = null,
            AudioResume = null,
            Plan = null,
            SelectedContext = indices.Select(i => CaptionModels.Surround(mode)
                ? CaptionTranslation.Surrounding(source, i, basis.ContextRadius) : DialogueContext.Empty).ToArray()
        };

    internal static ReviewLine[] Warnings(Cue[] original, Cue[] result, ReviewIssue check, CancellationToken ct)
    {
        var flags = SubtitleChecks.Scan(original, result, ct);
        return Enumerable.Range(0, flags.Length).Where(i => (flags[i] & check) != 0)
            .Select(i => new ReviewLine(i, flags[i] & check)).ToArray();
    }

    // Keep all candidate votes for the third pass, including a second model
    // that disagreed with the first. Context is taken from the complete timeline.
    internal async Task<Refined> Refine(SpeechJob job, Cue[] original, Cue[] first, PassPlan plan,
        TranslationTerm[] terms, TranslationProfile profile, CaptionGate run, CancellationToken ct, Action<string>? started = null)
    {
        var label = CaptionModels.Name(job.Translation);
        var draft = await Task.Run(() =>
        {
            var d = new ReviewDraft(new Movie(), new(label, "initial"), "source", original, first) { Profile = profile };
            d.SetTerms(terms);
            return d;
        }, ct);
        var result = first.ToArray();
        Dictionary<int, List<ReviewDraft.Choice>> alternatives = [];
        List<PassCandidate> candidates = [];
        Dictionary<TranslationMode, string> settings = [];
        List<int> pending = [];
        for (int i = 0; i < first.Length; i++)
        {
            if ((draft.Issues[i] & plan.Check) != 0) pending.Add(i);
            else if (draft.Suggestion(i) != null && draft.Evaluate(i, [], true).Choice is { } term)
                result[i] = first[i] with { Text = term.Text };
        }
        int pass = 1;
        foreach (var model in plan.Others)
        {
            if (pending.Count == 0) break;
            await run.Continue(ct);
            int[] indices = [.. pending];
            var task = Sparse(job, original, indices, model, db.ResolveTranslation(model));
            string name = CaptionModels.Name(model);
            settings[model] = ReviewIdentity.Model(db, model, profile.Style);
            started?.Invoke(name);
            int start = ++pass == 2 ? 80 : 92;
            int end = pass == 2 && plan.Third != null ? 92 : 99;
            string title = $"{pass}차 부분 번역   ·   {name}   ·   {indices.Length:N0}줄";
            Report(title, start);
            pace.Begin(name, Held, 0, indices.Length, checkpoint: false);
            bool complete = false;
            var progress = new Progress<SpeechStatus>(s =>
            {
                if (complete || ct.IsCancellationRequested || gate != run) return;
                pace.Update(s);
                Report($"{title}   ·   {s.Percent}%", start + s.Percent * (end - start) / 100);
            });
            List<Cue> proposals;
            try { proposals = await Task.Run(() => RunSpeech(task, progress, ct), ct); }
            finally { complete = true; }
            await run.Continue(ct);
            if (!SameTimes(task.TranslateLines!, proposals))
                throw new InvalidDataException("재번역 대사 시각이 원문과 일치하지 않습니다.");
            pending = await Task.Run(() =>
            {
                for (int n = 0; n < indices.Length; n++)
                {
                    ct.ThrowIfCancellationRequested();
                    int i = indices[n];
                    if (!alternatives.TryGetValue(i, out var choices)) alternatives[i] = choices = [];
                    choices.Add(new(name, proposals[n].Text));
                    var verdict = draft.Evaluate(i, choices);
                    result[i] = first[i] with { Text = verdict.Choice?.Text ?? first[i].Text };
                    candidates.Add(new(i, model, proposals[n].Text, verdict.Why));
                }
                var issues = SubtitleChecks.Scan(original, result, ct);
                return indices.Where(i => (issues[i] & plan.Check) != 0).ToList();
            }, ct);
        }
        return new(result, result.Where((c, i) => c.Text != first[i].Text).Count(),
            Warnings(original, result, plan.Check | ReviewIssue.Original, ct), [.. candidates], settings);
    }
}

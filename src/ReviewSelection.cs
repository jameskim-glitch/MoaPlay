using static MoaPlay.CaptionTranslation;

namespace MoaPlay;

internal sealed partial class ReviewDraft
{
    internal TranslationProfile? Profile { get; set; }
    readonly Dictionary<int, TranslationTerm[]> terms = [];
    readonly Dictionary<int, Choice> suggestions = [];
    readonly HashSet<int> paired = [], manual = [];
    readonly Dictionary<int, string> automatic = [];
    internal int AutoCount => automatic.Count;
    internal string? AutoReason(int row) => automatic.GetValueOrDefault(row);
    internal bool Matched(int row) => terms.ContainsKey(row) || paired.Contains(row);
    internal Choice? Suggestion(int row) => suggestions.GetValueOrDefault(row);
    internal string TermLabel(int row) => terms.TryGetValue(row, out var entries)
        ? string.Join("  ·  ", entries.Select(t => $"{t.Source} → {t.Preferred}")) : "";

    void LoadPaired(Movie movie, SubtitleTrack current)
    {
        if (!Guid.TryParseExact(current.GlossaryPair, "N", out _)) return;
        var other = movie.Tracks.FirstOrDefault(t => t.File != current.File && t.GlossaryPair == current.GlossaryPair &&
            t.SourceFile == SourcePath);
        if (other == null) return;
        try
        {
            var rows = Subs.Read(other.File);
            if (!CaptionTasks.SameTimes(Source, rows)) return;
            string title = current.Label.Contains("자동 검수") ? "최초 번역" : other.Label.Contains("자동 검수") ? "자동 검수본" :
                current.Label.Contains("사전 적용") ? "사전 적용 전" : "사전 적용본";
            for (int i = 0; i < rows.Count; i++)
            {
                if (!CanChoose(i, rows[i].Text)) continue;
                paired.Add(i);
                others[i] = [new(title, rows[i].Text)];
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { }
    }

    internal void SetTerms(IReadOnlyList<TranslationTerm> entries)
    {
        terms.Clear();
        suggestions.Clear();
        if (entries.Count == 0) return;
        var book = new TranslationTerms(entries);
        for (int i = 0; i < Source.Length; i++)
        {
            var matches = book.Matches(Source[i].Text);
            if (matches.Length == 0) continue;
            terms.Add(i, matches);
            var text = TranslationTerms.Suggest(Source[i].Text, Current[i].Text, matches);
            if (text != null && CanChoose(i, text))
                suggestions[i] = Saved(i).FirstOrDefault(t => t.Text == text) ?? new("사전 제안", text);
        }
    }

    internal sealed record Verdict(Choice? Choice, string Why);
    static string VoteKey(string text) => new(Clean(text).Where(char.IsLetterOrDigit).ToArray());

    // A conservative tie-breaker, not a probability of accuracy. Reject
    // visibly broken candidates, then prefer fewer warning signs, explicit
    // vocabulary and independent agreement. The current text wins ties.
    internal Verdict Evaluate(int i, IEnumerable<Choice> candidates, bool termsOnly = false)
    {
        var options = new List<Choice> { new("기존 번역", Current[i].Text) };
        // An old glossary pair stays available for manual undo. It must not
        // override an edited or deleted rule when running automatic selection.
        if (!termsOnly) options.AddRange(candidates.Concat(Saved(i).Where(c => !c.Name.StartsWith("사전") && c.Name is not ("최초 번역" or "자동 검수본")))
            .Where(c => c.Text == Current[i].Text || CanChoose(i, c.Text)));
        if (Suggestion(i) is { } suggestion) options.Add(suggestion);
        if (options.Count < 2) return new(null, "추가 후보 없음");
        var votes = options.Where(c => c.Name != "기존 번역" && !c.Name.StartsWith("사전"))
            .GroupBy(c => VoteKey(c.Text)).ToDictionary(g => g.Key,
                g => g.Select(c => c.Name.Replace("저장본 · ", "")).Distinct().Count());
        const ReviewIssue unsafeIssues = ReviewIssue.Original | ReviewIssue.Numbers | ReviewIssue.Repeat | ReviewIssue.Explanation;
        int best = int.MinValue;
        bool tied = false;
        var verdict = new Verdict(null, "기존 번역 유지");
        foreach (var c in options.DistinctBy(c => c.Text))
        {
            bool keep = c == options[0];
            var flags = keep ? Issues[i] : CheckCandidate(i, c.Text);
            if (!keep && (flags & unsafeIssues) != 0) continue;
            var matched = terms.GetValueOrDefault(i);
            bool preferred = c.Text == Suggestion(i)?.Text || matched != null && !(keep && Suggestion(i) != null) && matched.Any(t =>
                c.Text.Contains(t.Preferred, StringComparison.Ordinal) &&
                (t.Existing == "" || !c.Text.Contains(t.Existing, StringComparison.Ordinal)));
            int agreed = votes.GetValueOrDefault(VoteKey(c.Text));
            int score = ((flags & unsafeIssues) == 0 ? 0 : -100)
                - (flags.HasFlag(ReviewIssue.Length) ? 20 : 0) - (flags.HasFlag(ReviewIssue.Tone) ? 10 : 0)
                + (preferred ? 15 : 0) + (agreed >= 2 ? 6 : 0);
            int personal = Profile?.Score(Source[i].Text, c.Text, keep ? Label : c.Name) ?? 0;
            score += personal;
            if (termsOnly && !keep) score += 30;
            if (score == best && verdict.Choice != null && VoteKey(verdict.Choice.Text) != VoteKey(c.Text)) tied = true;
            if (score <= best) continue;
            best = score;
            tied = false;
            string why = preferred ? "개인 사전 일치" : agreed >= 2 ? $"{agreed}개 모델 일치" :
                personal > 0 ? "선호 말투·선택 기록" : "확인 항목 감소";
            verdict = keep ? new(null, "기존 번역 유지") : new(c, why);
        }
        return tied ? new(null, "후보가 비슷해 기존 번역 유지") : verdict;
    }

    ReviewIssue CheckCandidate(int i, string text)
    {
        int start = Math.Max(0, i - 2), end = Math.Min(Source.Length, i + 3);
        var check = Current[start..end];
        check[i - start] = check[i - start] with { Text = text };
        return SubtitleChecks.Scan(Source[start..end], check)[i - start];
    }

    internal bool AutoChoose(int i, Verdict result)
    {
        if (manual.Contains(i) || Picked(i) != null || result.Choice == null || !CanChoose(i, result.Choice.Text)) return false;
        changes.Add(i, result.Choice);
        automatic.Add(i, result.Why);
        return true;
    }

    internal void UndoAutomatic()
    {
        foreach (int i in automatic.Keys) changes.Remove(i);
        automatic.Clear();
    }
}

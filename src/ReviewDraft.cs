using static MoaPlay.CaptionTranslation;

namespace MoaPlay;

// Row numbers always refer to the unfiltered source. Screens, checked rows
// and model settings can change without changing the user's explicit picks.
internal sealed partial class ReviewDraft
{
    internal sealed record Choice(string Name, string Text);
    internal readonly Cue[] Source, Current;
    internal readonly ReviewIssue[] Issues;
    internal readonly string Label, SourcePath, CurrentPath;
    readonly string movieKey, moviePath, playing;
    readonly bool partial;
    readonly Dictionary<int, Choice> changes = [];
    readonly Dictionary<int, List<Choice>> others = [];
    readonly Dictionary<int, string> firstSuggestion = [];
    internal int Count => changes.Count;
    internal Choice? Picked(int row) => changes.GetValueOrDefault(row);
    internal IReadOnlyList<Choice> Saved(int row) => others.TryGetValue(row, out var list) ? list : [];
    internal string Final(int row) => Picked(row)?.Text ?? Current[row].Text;

    internal ReviewDraft(Movie movie, SubtitleTrack current, string source, Cue[] original, Cue[] translated)
    {
        if (original.Length == 0 || string.Equals(current.File, source, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("원문과 한국어 번역 자막을 각각 선택해 주세요.");
        movieKey = movie.Key;
        moviePath = movie.FilePath;
        playing = movie.Subtitle;
        Label = current.Label;
        SourcePath = source;
        CurrentPath = current.File;
        partial = Label.Contains("일부") || movie.Tracks.Any(t => t.File == source && t.Label.Contains("일부"));
        Source = original;
        Current = translated;
        Issues = SubtitleChecks.Scan(original, translated);
        LoadPaired(movie, current);
        // Only use a previous result if its source and entire timeline match.
        // A file that has moved or lost its link must never block a new review.
        var found = new HashSet<TranslationMode>();
        foreach (var t in movie.Tracks.AsEnumerable().Reverse())
        {
            if (t.File == current.File || !string.Equals(t.SourceFile, source, StringComparison.OrdinalIgnoreCase) ||
                !t.Label.StartsWith("한국어 번역 · ", StringComparison.Ordinal)) continue;
            var mode = CaptionModels.CompareModes.FirstOrDefault(m => t.Label.StartsWith("한국어 번역 · " +
                CaptionModels.Name(m), StringComparison.Ordinal), TranslationMode.Catalog);
            if (mode == TranslationMode.Catalog || found.Contains(mode) || Label.Contains(CaptionModels.Name(mode))) continue;
            try
            {
                var other = Subs.Read(t.File);
                if (!CaptionTasks.SameTimes(Source, other)) continue;
                found.Add(mode);
                for (int i = 0; i < other.Count; i++)
                {
                    var text = other[i].Text;
                    if (!CanChoose(i, text) || !SubtitleChecks.Diverges(Current[i].Text, text)) continue;
                    Issues[i] |= ReviewIssue.Difference;
                    if (!others.TryGetValue(i, out var list)) others[i] = list = [];
                    if (list.All(row => row.Text != text)) list.Add(new("저장본 · " + CaptionModels.Name(mode), text));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException) { }
        }
    }

    internal bool CanChoose(int i, string text) => text.Length > 0 && text.Any(Hangul) &&
        Clean(text) != Clean(Source[i].Text) && text != Current[i].Text && !text.Contains('\0');

    internal void Observe(int i, string text)
    {
        if (!CanChoose(i, text)) return;
        if (SubtitleChecks.Diverges(Current[i].Text, text) ||
            firstSuggestion.TryGetValue(i, out var prior) && SubtitleChecks.Diverges(prior, text))
            Issues[i] |= ReviewIssue.Difference;
        firstSuggestion.TryAdd(i, text);
    }

    internal void Choose(int i, Choice? choice)
    {
        if (choice != null && !CanChoose(i, choice.Text)) return;
        manual.Add(i);
        automatic.Remove(i);
        if (choice == null) { changes.Remove(i); return; }
        changes[i] = choice;
    }

    internal Cue[] Merge()
    {
        var merged = Current.Select((row, i) => row with { Text = Final(i).ReplaceLineEndings("\n") }).ToArray();
        var srt = Subs.Format(merged);
        if (System.Text.Encoding.UTF8.GetByteCount(srt) + 3 > 32 * 1024 * 1024 || !Subs.Parse(srt).SequenceEqual(merged))
            throw new InvalidDataException("저장 후 줄 수나 내용이 달라질 수 있습니다. 선택한 번역을 확인하세요.");
        return merged;
    }

    internal void Save(Library db, Movie movie, Func<string, string, Action<Microsoft.Data.Sqlite.SqliteTransaction>>? decisions = null)
    {
        if (Count == 0 && decisions == null) throw new InvalidDataException("바꿀 번역을 한 줄 이상 골라 주세요.");
        if (movie.Key != movieKey || movie.FilePath != moviePath || db.FindMovie(movieKey) != movie ||
            movie.Subtitle != playing || !File.Exists(SourcePath) || !File.Exists(CurrentPath) ||
            !Subs.Read(SourcePath).SequenceEqual(Source) || !Subs.Read(CurrentPath).SequenceEqual(Current) ||
            ReviewPath.Length != 0 && (!File.Exists(ReviewPath) || !CaptionRequest.HasSource(movie, ReviewPath) ||
                ReviewIdentity.Content(Source, Subs.Read(ReviewPath)) != OriginStamp))
            throw new InvalidDataException("검수 중에 영상 또는 자막이 바뀌었습니다. 원문과 번역을 다시 열어 주세요.");
        if (Count == 0)
        {
            db.UpdateWorkspace(decisions!(CurrentPath, Fingerprint));
            return;
        }
        var merged = Merge();
        int remaining = merged.Where((row, i) => SubtitleChecks.Inspect(Source[i], row).HasFlag(ReviewIssue.Original)).Count();
        string label = $"한국어 번역 · 검수본 {Count:N0}줄 수정  ·  {DateTime.Now:MM/dd HH:mm}" +
            (partial ? " · 일부 자막" : "") + (remaining > 0 ? $" · 원문 잔여 {remaining:N0}줄" : "");
        string path = db.SaveCaptionCopy(movie, merged, "ko");
        db.CommitCaption(movie, label, path, SourcePath, true, null, null, preserveDelay: true,
            finishReview: decisions?.Invoke(path, ReviewIdentity.Content(Source, merged)));
    }
}

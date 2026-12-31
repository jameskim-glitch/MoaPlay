using Microsoft.Data.Sqlite;
using static MoaPlay.Ui;

namespace MoaPlay;

// A pending result belongs to a particular source + translation pair.
// Carry only its own remaining rows across edits on the same timeline.
internal sealed partial class ReviewDraft
{
    internal string ReviewPath { get; private set; } = "";
    string priorStamp = "";
    internal string Origin => ReviewPath.Length == 0 ? CurrentPath : ReviewPath;
    internal string OriginStamp => ReviewPath.Length == 0 ? Fingerprint : priorStamp;
    internal bool Matches(CaptionReport r) =>
        r.State is CaptionState.Saved or CaptionState.Review &&
        string.Equals(r.Track, Origin, StringComparison.OrdinalIgnoreCase) && r.Fingerprint == OriginStamp;

    // 1.14 and earlier did not retain the parent of a manual copy. Never
    // silently attribute an edit to a sibling translation of the same film.
    internal void OfferOldReview(Viewer owner, Library db, Movie movie)
    {
        if (!Label.StartsWith("직접 편집", StringComparison.Ordinal) &&
            !Label.StartsWith("한국어 번역 · 검수본", StringComparison.Ordinal)) return;
        var reports = db.Reports(movieKey);
        if (reports.Any(Matches)) return;
        List<(SubtitleTrack Track, CaptionReport Report)> choices = [];
        foreach (var group in reports.Where(r => r.HasReview && r.Fingerprint.Length > 0 && r.Track != CurrentPath)
                     .GroupBy(r => r.Track, StringComparer.OrdinalIgnoreCase))
        {
            var track = movie.Tracks.Find(t => t.File == group.Key && t.SourceFile == SourcePath);
            if (track == null || !File.Exists(track.File)) continue;
            try
            {
                var parent = Subs.Read(track.File);
                if (!CaptionTasks.SameTimes(Source, parent)) continue;
                var stamp = ReviewIdentity.Content(Source, parent);
                if (group.FirstOrDefault(r => r.Fingerprint == stamp) is { } result) choices.Add((track, result));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
        }
        if (choices.Count == 0) return;
        var w = new Sheet(owner, "편집본에 검수 대기 연결", 560);
        w.Body.Put(Txt("원문과 대사 시각이 같은 검수 대기 작업이 있습니다. 이 편집본으로 검수를 이어갈 작업을 고르세요. 검수 결과를 저장할 때만 연결됩니다.", 14, Soft, false, true));
        var selected = w.Body.Put(Combo(choices.Select(c => c.Track.Label + $"   ·   {c.Report.Created.ToLocalTime():MM/dd HH:mm:ss}").ToArray()).Space(0, 12));
        w.Option("별도로 검수");
        w.Option("연결해서 검수", w.Finish, true);
        if (w.ShowForm() && selected.SelectedIndex >= 0)
        {
            var entry = choices[selected.SelectedIndex];
            ReviewPath = entry.Track.File;
            priorStamp = entry.Report.Fingerprint;
        }
    }
}

public sealed partial class Library
{
    static string ReviewId(CaptionReport record, string token) =>
        record.Id.StartsWith("mark-", StringComparison.Ordinal) ? "mark-" + token : record.Id;

    internal void MoveReport(CaptionReport report, string target, string stamp, ReviewLine[] waiting, bool reviewed, SqliteTransaction tx)
    {
        string id = ReviewId(report, ReviewIdentity.Track(target));
        if (id != report.Id) DeleteLocal("reports", report.MovieKey, report.Id, tx);
        SaveReport(report with
        {
            Id = id,
            Track = target,
            Fingerprint = stamp,
            Waiting = waiting,
            State = reviewed ? CaptionState.Saved : CaptionState.Review,
            Reviewed = reviewed
        }, tx);
    }

    internal Action<SqliteTransaction>? FollowReview(Movie movie, string current, string target, string? source)
    {
        if (string.IsNullOrEmpty(source) || current == "" || !File.Exists(source) || !File.Exists(current)) return null;
        var reports = Reports(movie.Key).Where(r => r.HasReview && r.Track == current).ToList();
        if (reports.Count == 0) return null;
        string before, after;
        try
        {
            var original = Subs.Read(source);
            var previous = Subs.Read(current);
            var edited = Subs.Read(target);
            if (!CaptionTasks.SameTimes(original, previous) || !CaptionTasks.SameTimes(previous, edited)) return null;
            before = ReviewIdentity.Content(original, previous);
            after = ReviewIdentity.Content(original, edited);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
        reports.RemoveAll(r => r.Fingerprint != before);
        if (reports.Count == 0) return null;
        var oldToken = ReviewIdentity.Track(current);
        var pins = Local<ReviewPins>("review-pins", movie.Key, oldToken);
        return tx =>
        {
            foreach (var item in reports) MoveReport(item, target, after, item.Waiting, false, tx);
            if (pins?.Fingerprint != before) return;
            DeleteLocal("review-pins", movie.Key, oldToken, tx);
            PutLocal("review-pins", pins with { Track = target, Fingerprint = after }, movie.Key, ReviewIdentity.Track(target), tx);
        };
    }
}

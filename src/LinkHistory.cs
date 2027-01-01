using Microsoft.Data.Sqlite;
namespace MoaPlay;

internal sealed record SavedPlace(string File, long Size, long Stamp, string? Sample, string? Detached,
    string Cover, long CoverStamp, List<SubtitleTrack> Tracks, string Subtitle, bool Check, double[]? Chapters)
{
    internal static SavedPlace Read(Movie m) => new(m.FilePath, m.Size, m.Stamp, m.FileSample, m.DetachedFrom,
        m.Cover, m.CoverStamp, m.Tracks, m.Subtitle, m.NeedsFileCheck, m.AutoChapters);
    internal void Put(Movie m)
    {
        if (m.Size != Size || m.FileSample != null && m.FileSample != Sample)
        {
            m.Width = m.Height = 0;
            m.Duration = 0;
        }
        m.AutoChapters = Chapters;
        m.FilePath = File;
        m.Size = Size;
        m.Stamp = Stamp;
        m.FileSample = Sample;
        m.DetachedFrom = Detached;
        m.Subtitle = Subtitle;
        m.Tracks = Tracks;
        m.Cover = Cover;
        m.CoverStamp = CoverStamp;
        m.NeedsFileCheck = Check;
        m.Unavailable = Check || Detached != null || !System.IO.File.Exists(File);
    }
}
internal sealed record PlaceAndMap(SavedPlace Place, Dictionary<string, string> Reversed);
internal sealed record FolderState(List<string> Folders, List<string> Pins, List<SmartList> Rules, FolderPolicy Policy)
{
    internal static FolderState Read(Preferences p, FolderPolicy policy) => new(p.Folders, p.PinnedFolders, p.SmartLists, policy);
    internal void Put(Preferences p) { p.Folders = Folders; p.PinnedFolders = Pins; p.SmartLists = Rules; }
}
public sealed partial class Library
{
    void RememberMove(string batch, Movie m, Movie next, Dictionary<string, string> files, SqliteTransaction tx)
    {
        var reverse = files.GroupBy(x => x.Value, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Key);
        RecordEdit(tx, batch, "영상 경로 복구", "path", m.Key, new PlaceAndMap(SavedPlace.Read(m), reverse),
            new PlaceAndMap(SavedPlace.Read(next), []), $"{m.DisplayTitle}\n{m.LastPath}\n→   {next.FilePath}");
    }

    bool UndoMove(EditRow row, HashSet<string> pending, SqliteTransaction tx, List<Action> actions)
    {
        if (row.Kind == "folders")
        {
            if (row.Current != Encode(FolderState.Read(Settings, LocalFolders))) throw new InvalidDataException("복구 이후 폴더 또는 스마트 재생목록이 변경되었습니다.");
            var previous = Decode<FolderState>(row.Old);
            StageSettings(tx, previous.Put);
            PutLocal("folder-detection", previous.Policy, tx: tx);
            actions.Add(() => { previous.Put(Settings); LocalFolders = previous.Policy; });
            return true;
        }
        if (row.Kind != "path") return false;
        var m = FindMovie(row.Key);
        var old = Decode<PlaceAndMap>(row.Old);
        if (m == null || pending.Contains(row.Key) || row.Current != Encode(new PlaceAndMap(SavedPlace.Read(m), [])) ||
            Items.Any(x => x != m && string.Equals(x.FilePath, old.Place.File, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("경로·자막 연결이 변경되었거나 영상이 작업 대기 중입니다.\n" + row.Summary);
        var copy = m.Copy();
        old.Place.Put(copy);
        if (File.Exists(copy.FilePath) && copy.DetachedFrom == null)
        {
            var file = new FileInfo(copy.FilePath);
            if (copy.Size > 0 && file.Length != copy.Size || (copy.FileSample != null ?
                copy.FileSample != MediaIdentity.Sample(file.FullName, file.Length, file.LastWriteTimeUtc.Ticks) :
                copy.Stamp > 0 && file.LastWriteTimeUtc.Ticks != copy.Stamp))
                throw new InvalidDataException("기존 위치의 파일이 달라져 연결을 되돌릴 수 없습니다.");
        }
        Save(copy, tx);
        MoveReviewReferences(m, copy, new(old.Reversed, StringComparer.OrdinalIgnoreCase), tx);
        actions.Add(() => { m.InvalidateCover(); old.Place.Put(m); });
        return true;
    }

    static void MergeRecord(Movie dest, Movie other, bool preferOther)
    {
        bool choose = preferOther && other.Edited || !dest.Edited && other.Edited;
        if (choose || dest.Title == "" && !dest.TitleFixed)
        {
            if (other.Title != "") { dest.Title = other.Title; dest.TitleFixed = other.TitleFixed; }
            if (other.Description != "") dest.Description = other.Description;
            if (other.Studio != "") dest.Studio = other.Studio;
            if (other.ReleaseDate != "") dest.ReleaseDate = other.ReleaseDate;
        }
        if (dest.Online == null && !dest.CodeFixed || preferOther && other.Online != null && (!dest.Edited || choose))
        {
            dest.Online = other.Online;
            if (other.Code != "") { dest.Code = other.Code; dest.CodeFixed = other.CodeFixed; }
            dest.KeepWording = other.KeepWording;
            dest.PreferOnlineCover = other.PreferOnlineCover;
            dest.MatchNote = other.MatchNote;
            dest.HiddenCredits = other.HiddenCredits;
            dest.HiddenGenres = other.HiddenGenres;
        }
        dest.Edited |= other.Edited;
        if (other.AppliedRules != null)
            dest.AppliedRules = (dest.AppliedRules ?? []).Concat(other.AppliedRules).Distinct().ToArray();
        dest.Actors = dest.Actors.Concat(other.Actors).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        dest.Tags = dest.Tags.Concat(other.Tags).Distinct(GenreTerms.TagEquality).ToArray();
        dest.Aliases = dest.Aliases.Concat(other.Aliases).GroupBy(x => x.Key)
            .ToDictionary(g => g.Key, g => g.SelectMany(x => x.Value).Distinct().ToArray());
        if (dest.Rating == 0 && !dest.Rated || preferOther && (other.Rated || other.Rating > 0)) dest.Rating = other.Rating;
        dest.Rated |= other.Rated;
        dest.Favorite |= other.Favorite;
        if (other.HasHistory && (!dest.HasHistory || other.LastPlayed > (dest.LastPlayed ?? DateTime.MinValue)))
        {
            dest.LastPlayed = other.LastPlayed;
            dest.Resume = other.Resume;
            dest.ExplicitState = other.ExplicitState;
            dest.HiddenFromWatching = other.HiddenFromWatching;
        }
        dest.Plays = (int)Math.Min(int.MaxValue, (long)dest.Plays + other.Plays);
        dest.FinishedBefore |= other.FinishedBefore;
        dest.WatchedHere |= other.WatchedHere;
        var marks = dest.Scenes.ToList();
        foreach (var mark in other.Scenes)
        {
            int i = marks.FindIndex(x => x.SameRange(mark));
            if (i < 0) marks.Add(mark);
            else
            {
                var existing = marks[i];
                var chosen = preferOther ? mark : existing;
                marks[i] = chosen with
                {
                    Tags = SceneMark.Labels(existing.Tags + ", " + mark.Tags),
                    Actors = SceneMark.Labels(existing.Actors + ", " + mark.Actors),
                    Plays = (int)Math.Min(int.MaxValue, (long)existing.Plays + mark.Plays)
                };
            }
        }
        dest.Bookmarks = marks.Count == 0 ? null : marks.OrderBy(m => m.Start).ThenBy(m => m.End).ToArray();
        dest.AutoChapters ??= other.AutoChapters;
        dest.CheckScenes();
        dest.CheckTags();
        dest.Tracks = dest.Tracks.Concat(other.Tracks).GroupBy(t => t.File, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderByDescending(t => t.SourceFile != null).First()).ToList();
        if ((dest.Subtitle == "" || !File.Exists(dest.Subtitle) || preferOther) && File.Exists(other.Subtitle))
        {
            dest.Subtitle = other.Subtitle;
            dest.SubDelay = other.SubDelay;
            dest.SubHidden = other.SubHidden;
        }
        if (!File.Exists(dest.Cover) && File.Exists(other.Cover))
        {
            dest.Cover = other.Cover;
            dest.CoverStamp = other.CoverStamp;
        }
    }

    void AbsorbRegistration(Movie other, Movie dest, SqliteTransaction tx)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.Parameters.AddWithValue("$from", other.Key);
        cmd.Parameters.AddWithValue("$to", dest.Key);
        cmd.CommandText = """
            SELECT 1 FROM workspace_data a JOIN workspace_data b ON a.area=b.area AND a.name=b.name
                WHERE a.movie=$from AND b.movie=$to LIMIT 1;
            """;
        if (cmd.ExecuteScalar() != null)
            throw new InvalidDataException("같은 자막에 양쪽 검수 초안이나 사전이 남아 있어 병합을 중지했습니다. 먼저 두 항목을 확인하세요.");
        var reports = Recent<CaptionReport>("reports", other.Key, tx: tx);
        var drafts = Recent<DraftIndex>("draft-index", other.Key, tx: tx);
        cmd.CommandText = "UPDATE workspace_data SET movie=$to WHERE movie=$from; DELETE FROM items WHERE k=$from";
        cmd.ExecuteNonQuery();
        foreach (var record in reports)
            SaveReport(record with { Request = record.Request with { Key = dest.Key, PathName = dest.FilePath, Stamp = dest.Stamp, Size = dest.Size } }, tx);
        foreach (var draft in drafts)
            PutLocal("draft-index", draft with { Movie = dest.Key }, dest.Key, ReviewIdentity.Track(draft.Current), tx);
        ForgetChanges(other.Key, tx);
    }
}

using System.Security.Cryptography;
using System.Text.Json;

namespace MoaPlay;

[Flags]
internal enum RestoreFields { None = 0, Stars = 1, Favorite = 2, Tags = 4, Actors = 8, Marks = 16, History = 32, All = 63 }

internal sealed record FieldChange(RestoreFields Field, string Title, string Before, string After);
internal sealed record RecoveryRow(Movie Live, Movie Source, string Signature, FieldChange[] Changes)
{
    internal bool Includes(RestoreFields selected) => Changes.Any(c => (selected & c.Field) != 0);
}
internal sealed record RecoveryPlan(RecoveryRow[] Rows, int Unmatched, int Conflict, int Same);

internal static class Recovery
{
    internal static readonly (RestoreFields Field, string Label)[] Fields =
    [
        (RestoreFields.Stars, "별점"), (RestoreFields.Favorite, "즐겨찾기"), (RestoreFields.Tags, "태그"),
        (RestoreFields.Actors, "배우"), (RestoreFields.Marks, "북마크"), (RestoreFields.History, "시청 기록")
    ];
    internal static string Signature<T>(T value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
    // Thumbnails may finish probing the first frame while a preview is open.
    // The file identity and user data still have to match at commit.
    internal static string FilmSignature(Movie m)
    {
        var copy = m.Copy();
        copy.Duration = copy.Width = copy.Height = 0;
        copy.FileSample = null;
        copy.Unavailable = false;
        return Signature(copy);
    }
    static object Value(Movie m, RestoreFields field) => field switch
    {
        RestoreFields.Stars => new { m.Rating, m.Rated },
        RestoreFields.Favorite => m.Favorite,
        RestoreFields.Tags => new { m.Tags, m.HiddenGenres },
        RestoreFields.Actors => new { m.Actors, m.Aliases, m.HiddenCredits },
        RestoreFields.Marks => m.Scenes.Select(s => s with { Plays = 0 }).ToArray(),
        RestoreFields.History => new { m.Plays, m.LastPlayed, m.Resume, m.ExplicitState, m.FinishedBefore, m.WatchedHere,
            m.HiddenFromWatching, Scenes = m.Scenes.Where(s => s.Plays != 0).Select(s => new { s.Start, s.End, s.Plays }) },
        _ => throw new ArgumentOutOfRangeException(nameof(field))
    };
    static string Display(Movie m, RestoreFields field)
    {
        static string Text(string[] list) => list.Length == 0 ? "없음" : string.Join(", ", list);
        return field switch
        {
            RestoreFields.Stars => m.Rating == 0 ? m.Rated ? "0점" : "미평가" : $"★ {m.Rating}",
            RestoreFields.Favorite => m.Favorite ? "등록" : "해제",
            RestoreFields.Tags => Text(m.Tags) + (m.HiddenGenres.Length > 0 ? $"  ·  숨긴 장르 {m.HiddenGenres.Length}개" : ""),
            RestoreFields.Actors => Text(m.Actors) + $"  ·  별칭 {m.Aliases.Count}개  ·  숨김 {m.HiddenCredits.Length}개",
            RestoreFields.Marks => $"{m.Scenes.Length:N0}개  " + string.Join(", ", m.Scenes.Take(3).Select(s => $"{s.Range} {s.Name}")) +
                (m.Scenes.Length > 3 ? " 외" : ""),
            _ => $"{m.Plays:N0}회  ·  {Times.Clock(m.Resume)}  ·  {m.WatchLabel}  ·  장면 {m.Scenes.Sum(x => (long)x.Plays):N0}회" +
                (m.HiddenFromWatching ? "  ·  숨김" : "") + (m.LastPlayed is DateTime t ? $"  ·  {t.ToLocalTime():yyyy-MM-dd HH:mm}" : "")
        };
    }
    internal static RecoveryPlan Compare(Library db, CollectionArchive archive)
    {
        var paths = db.Items.ToDictionary(m => m.FilePath, StringComparer.OrdinalIgnoreCase);
        var ids = archive.Movies.Select(m => m.Key).ToHashSet();
        var seen = new HashSet<string>();
        List<RecoveryRow> rows = [];
        int conflict = 0, same = 0, unmatched = 0;
        foreach (var source in archive.Movies)
        {
            var live = db.FindMovie(source.Key);
            if (live == null && paths.TryGetValue(source.FilePath, out var candidate) && !ids.Contains(candidate.Key) &&
                source.FileSample is { Length: > 0 } && source.FileSample == candidate.FileSample) live = candidate;
            if (live == null) { unmatched++; continue; }
            if (live.NeedsFileCheck || live.DetachedFrom != null || source.NeedsFileCheck || source.DetachedFrom != null ||
                MediaIdentity.Changed(live, source) ||
                !seen.Add(live.Key) || source.ExplicitState is { } state && !Enum.IsDefined(state))
            { conflict++; continue; }
            var changes = Fields.Where(f => Signature(Value(live, f.Field)) != Signature(Value(source, f.Field)))
                .Select(f => new FieldChange(f.Field, f.Label, Display(live, f.Field), Display(source, f.Field))).ToArray();
            if (changes.Length == 0) { same++; continue; }
            rows.Add(new(live, source, FilmSignature(live), changes));
        }
        return new([.. rows], unmatched, conflict, same);
    }
    internal static void VerifyFiles(IEnumerable<Movie> movies, CancellationToken token)
    {
        foreach (var movie in movies)
        {
            token.ThrowIfCancellationRequested();
            var info = new FileInfo(movie.FilePath);
            // A disconnected drive can still receive a metadata-only restore.
            // If a file is present, check the same path again even if the copy
            // tool preserved its length and time. Never open a path from a ZIP.
            if (!info.Exists) continue;
            if (movie.Size > 0 && movie.Size != info.Length || (movie.FileSample != null ?
                movie.FileSample != MediaIdentity.Sample(info.FullName, info.Length, info.LastWriteTimeUtc.Ticks) :
                movie.Stamp > 0 && movie.Stamp != info.LastWriteTimeUtc.Ticks))
                throw new InvalidDataException("파일이 변경됐거나 내용을 다시 확인하지 못했습니다. 보관함을 점검하세요.\n" + movie.FilePath);
        }
    }

    internal static void Copy(Movie target, Movie source, RestoreFields fields)
    {
        if (fields.HasFlag(RestoreFields.Stars)) { target.Rating = source.Rating; target.Rated = source.Rated; }
        if (fields.HasFlag(RestoreFields.Favorite)) target.Favorite = source.Favorite;
        if (fields.HasFlag(RestoreFields.Tags))
        {
            target.Tags = source.Tags;
            target.HiddenGenres = source.HiddenGenres;
            target.Edited = true;
        }
        if (fields.HasFlag(RestoreFields.Actors))
        {
            target.Actors = source.Actors;
            target.Aliases = source.Aliases;
            target.HiddenCredits = source.HiddenCredits;
            target.Edited = true;
        }
        bool marks = fields.HasFlag(RestoreFields.Marks), history = fields.HasFlag(RestoreFields.History);
        if (marks || history)
        {
            var positions = marks ? source.Scenes : target.Scenes;
            var plays = (history ? source : target).Scenes.ToLookup(s => (s.Start, s.End));
            target.Bookmarks = positions.Length == 0 ? null : positions.Select(s =>
                s with { Plays = plays[(s.Start, s.End)].FirstOrDefault()?.Plays ?? 0 }).ToArray();
        }
        if (history)
        {
            target.Plays = source.Plays;
            target.LastPlayed = source.LastPlayed;
            target.Resume = source.Resume;
            target.HiddenFromWatching = source.HiddenFromWatching;
            target.ExplicitState = source.ExplicitState;
            target.FinishedBefore = source.FinishedBefore;
            target.WatchedHere = source.WatchedHere;
        }
    }
}

public sealed partial class Library
{
    internal BackupFile SafetyBackup(string reason, System.Windows.Window? owner = null)
    {
        string folder = Path.Combine(Paths.Root, "Backups");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"MoaPlay-{reason}-{DateTime.Now:yyyyMMdd-HHmmssfff}-{Guid.NewGuid():N}.zip");
        SafeRemoval.CheckParents(path);
        var movies = Items.Select(m =>
        {
            var snapshot = m.Copy();
            snapshot.Tracks = [.. m.Tracks];
            return snapshot;
        }).ToList();
        var data = new CollectionArchive(1, movies, Decode<Preferences>(Encode(Settings)), Paths.Captions)
            { People = Decode<ActorBook>(Encode(Book)) };
        var copies = CaptionCopies();
        var safe = ArchiveWork.Run(owner, "작업 전 백업", ct =>
        {
            Archive.SaveContents(data, copies, path, ct);
            var file = BackupFile.Inspect(path, ct);
            var saved = Archive.Load(path);
            if (!saved.Movies.Select(m => m.Key).SequenceEqual(movies.Select(m => m.Key)))
                throw new InvalidDataException("사전 백업을 검증할 수 없습니다.");
            return file;
        });
        Run("INSERT INTO backup_exports(path,bytes,stamp,digest) VALUES($p,$b,$s,$d)",
            ("$p", safe.PathName), ("$b", safe.Bytes), ("$s", safe.Modified), ("$d", safe.Digest));
        return safe;
    }

    internal BackupFile RestoreFieldsFrom(IEnumerable<RecoveryRow> selection, RestoreFields fields, System.Windows.Window? owner = null)
    {
        var members = selection.Where(row => row.Includes(fields)).ToArray();
        if (members.Length == 0 || (fields & ~RestoreFields.All) != 0 || members.DistinctBy(r => r.Live.Key).Count() != members.Length)
            throw new InvalidDataException("복원할 영상과 변경 항목을 확인하세요.");
        var pending = PendingCaptions().Select(x => x.Key).ToHashSet();
        var updates = new Dictionary<string, Movie>();
        foreach (var row in members)
        {
            var m = row.Live;
            if (FindMovie(m.Key) != m || pending.Contains(m.Key) || Recovery.FilmSignature(m) != row.Signature ||
                m.FileSample != null && row.Source.FileSample != null && m.FileSample != row.Source.FileSample)
                throw new InvalidDataException("미리보기 이후 정보가 변경됐거나 자막 작업이 남아 있습니다. 다시 확인하세요.");
            var next = m.Copy();
            var wanted = row.Changes.Aggregate(RestoreFields.None, (set, change) => set | change.Field) & fields;
            Recovery.Copy(next, row.Source, wanted);
            next.CheckTags();
            next.CheckScenes();
            updates.Add(m.Key, next);
        }
        var shelves = Settings.Shelves.Select(s => !s.Scenes ? s : s with
        {
            Items = s.Items.Where(x => !updates.TryGetValue(x.Key, out var film) || x.Mark(film) != null).ToArray()
        }).ToList();
        bool updateShelves = shelves.Zip(Settings.Shelves).Any(p => p.First.Items.Length != p.Second.Items.Length);
        bool forget = (fields & (RestoreFields.Marks | RestoreFields.History)) != 0 && QueueContains(updates.Keys);
        var backup = SafetyBackup("before-restore", owner);
        var identities = members.Select(row =>
        {
            var m = row.Live.Copy();
            m.FileSample ??= row.Source.FileSample;
            return m;
        }).ToArray();
        ArchiveWork.Run(owner, "복원할 영상 확인", ct => { Recovery.VerifyFiles(identities, ct); return true; });
        foreach (var row in members)
        {
            var live = row.Live;
            if (FindMovie(live.Key) != live || Recovery.FilmSignature(live) != row.Signature ||
                live.FileSample != null && row.Source.FileSample != null && live.FileSample != row.Source.FileSample)
                throw new InvalidDataException("백업하는 동안 영상 정보가 바뀌었습니다. 다시 비교하세요.");
            var updated = updates[live.Key];
            updated.Width = live.Width;
            updated.Height = live.Height;
            updated.Duration = live.Duration;
            updated.Unavailable = live.Unavailable;
            updated.FileSample = live.FileSample;
        }
        UpdateWorkspace(tx =>
        {
            foreach (var film in updates.Values) Save(film, tx);
            if (updateShelves) StageSettings(tx, p => p.Shelves = shelves);
            if (forget) ClearQueue(tx);
        });
        if (updateShelves) Settings.Shelves = shelves;
        if (forget) QueueForgotten();
        foreach (var row in members)
        {
            var wanted = row.Changes.Aggregate(RestoreFields.None, (set, change) => set | change.Field) & fields;
            Recovery.Copy(row.Live, updates[row.Live.Key], wanted);
        }
        ActorsIndex.Invalidate();
        return backup;
    }
}

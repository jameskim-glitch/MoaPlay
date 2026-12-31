namespace MoaPlay;

internal sealed record VideoLocation(string PathName, long Size, long Stamp);
internal sealed record LinkMatch(string Key, string Title, string OldPath, VideoLocation? Target, bool Confident, string Reason);
internal static class LinkRepair
{
    static readonly StringComparer Same = StringComparer.OrdinalIgnoreCase;
    internal static List<LinkMatch> Find(Movie[] library, string folder, IProgress<double> progress, CancellationToken token)
    {
        var missing = new List<Movie>();
        var taken = library.Select(m => m.FilePath).ToHashSet(Same);
        for (int i = 0; i < library.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            if (!File.Exists(library[i].FilePath)) missing.Add(library[i]);
            if (i % 75 == 0) progress.Report(i * .3 / library.Length);
        }
        if (missing.Count == 0) return [];
        Dictionary<string, List<VideoLocation>> byName = new(Same);
        Dictionary<(long, long), List<VideoLocation>> byStamp = [];
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint
        };
        int count = 0;
        foreach (var path in Directory.EnumerateFiles(Path.GetFullPath(folder), "*", options))
        {
            token.ThrowIfCancellationRequested();
            if (!Scanner.Video(path) || taken.Contains(path)) continue;
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists || info.Length == 0) continue;
                var entry = new VideoLocation(info.FullName, info.Length, info.LastWriteTimeUtc.Ticks);
                if (!byName.TryGetValue(info.Name, out var group)) byName[info.Name] = group = [];
                group.Add(entry);
                var key = (entry.Size, entry.Stamp);
                if (!byStamp.TryGetValue(key, out var matches)) byStamp[key] = matches = [];
                matches.Add(entry);
                if (++count % 75 == 0) progress.Report(.3 + .45 * count / (count + 500d));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        List<LinkMatch> results = [];
        foreach (var film in missing)
        {
            token.ThrowIfCancellationRequested();
            var sameName = byName.GetValueOrDefault(Path.GetFileName(film.FilePath)) ?? [];
            var matches = sameName.Where(v => film.Size <= 0 || v.Size == film.Size).ToArray();
            bool exact = matches.Length > 0 && film.Size > 0;
            if (matches.Length > 1 && film.Stamp > 0)
            {
                var precise = matches.Where(v => v.Stamp == film.Stamp).ToArray();
                if (precise.Length == 1) matches = precise;
            }
            if (matches.Length == 0 && film.Stamp > 0 && film.Size > 0)
                matches = (byStamp.GetValueOrDefault((film.Size, film.Stamp)) ?? [])
                    .Where(v => Same.Equals(Path.GetExtension(v.PathName), Path.GetExtension(film.FilePath))).ToArray();
            string reason = matches.Length == 0 ? sameName.Count > 0 ? "용량 불일치" : "찾지 못함" :
                matches.Length > 1 ? "후보가 여러 개" : exact ? "파일명·용량 일치" :
                film.Size <= 0 ? "파일명만 일치 · 직접 확인" : "용량·수정 시각 일치 · 이름 변경";
            results.Add(new(film.Key, film.DisplayTitle, film.FilePath, matches.Length == 1 ? matches[0] : null, exact && matches.Length == 1, reason));
        }
        var conflicts = results.Where(r => r.Target != null).GroupBy(r => r.Target!.PathName, Same)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(Same);
        progress.Report(1);
        return results.Select(r => r.Target != null && conflicts.Contains(r.Target.PathName)
            ? r with { Target = null, Confident = false, Reason = "여러 영상이 같은 후보와 일치" } : r).ToList();
    }

    internal static void Validate(LinkMatch match)
    {
        if (match.Target == null || !Scanner.Video(match.Target.PathName) || File.Exists(match.OldPath))
            throw new IOException("원래 위치나 선택한 후보를 확인하세요.");
        var file = new FileInfo(match.Target.PathName);
        if (!file.Exists || file.Length != match.Target.Size || file.LastWriteTimeUtc.Ticks != match.Target.Stamp ||
            file.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("검사 후 대상이 변경됐습니다. 다시 검사하세요.");
    }

    internal static Movie Copy(Movie movie, LinkMatch match, FolderIndex index, Dictionary<string, string> remap)
    {
        string path = match.Target!.PathName;
        var result = movie.Copy();
        string previous = Path.GetDirectoryName(movie.FilePath)!;
        string current = Path.GetDirectoryName(path)!;
        string oldStem = Path.GetFileNameWithoutExtension(movie.FilePath);
        string newStem = Path.GetFileNameWithoutExtension(path);
        string Relink(string file)
        {
            if (file == "" || File.Exists(file) || Library.CopyPath(file) || !Path.IsPathFullyQualified(file)) return file;
            string relative = Path.GetRelativePath(previous, file);
            if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar)) return file;
            string candidate = Path.Combine(current, relative);
            if (File.Exists(candidate)) return remap[file] = candidate;
            if (relative.StartsWith(oldStem + ".", StringComparison.OrdinalIgnoreCase))
            {
                candidate = Path.Combine(current, newStem + relative[oldStem.Length..]);
                if (File.Exists(candidate)) return remap[file] = candidate;
            }
            return file;
        }
        result.Tracks = movie.Tracks.Select(t => t with
        {
            File = Relink(t.File),
            SourceFile = t.SourceFile == null ? null : Relink(t.SourceFile)
        })
            .Concat(index.FindTracks(path)).DistinctBy(t => t.File, Same).ToList();
        result.Subtitle = Relink(movie.Subtitle);
        if (result.Subtitle == "") result.Subtitle = result.Tracks.FirstOrDefault(t => File.Exists(t.File))?.File ?? "";
        result.Cover = Relink(movie.Cover);
        if (!Same.Equals(movie.Cover, result.Cover)) result.CoverStamp = File.GetLastWriteTimeUtc(result.Cover).Ticks;
        result.FilePath = path;
        result.Unavailable = false;
        result.Size = match.Target.Size;
        result.Stamp = match.Target.Stamp;
        return result;
    }
}

public sealed partial class Library
{
    void MoveReviewReferences(Movie before, Movie after, Dictionary<string, string> map, Microsoft.Data.Sqlite.SqliteTransaction tx)
    {
        string key = before.Key;
        string New(string path) => map.GetValueOrDefault(path, path);
        foreach (var item in Recent<CaptionReport>("reports", key, tx: tx))
        {
            string track = New(item.Track);
            string name = item.Id.StartsWith("mark-") ? "mark-" + ReviewIdentity.Track(track) : item.Id;
            if (name != item.Id) DeleteLocal("reports", key, item.Id, tx);
            SaveReport(item with
            {
                Id = name,
                Track = track,
                First = New(item.First),
                BeforeRepair = New(item.BeforeRepair),
                Request = item.Request with
                {
                    PathName = after.FilePath,
                    Size = after.Size,
                    Stamp = after.Stamp,
                    Source = item.Request.Source == null ? null : New(item.Request.Source),
                    BeforeRepair = item.Request.BeforeRepair == null ? null : New(item.Request.BeforeRepair),
                    Primary = item.Request.Primary is { } primary ? primary with { Path = New(primary.Path) } : null
                }
            }, tx);
        }
        if (map.Count == 0) return;
        foreach (var pin in Recent<ReviewPins>("review-pins", key, tx: tx))
        {
            DeleteLocal("review-pins", key, ReviewIdentity.Track(pin.Track), tx);
            PutLocal("review-pins", pin with { Track = New(pin.Track), Source = New(pin.Source) },
                key, ReviewIdentity.Track(New(pin.Track)), tx);
        }
        foreach (var draft in Recent<DraftIndex>("draft-index", key, tx: tx))
        {
            string from = ReviewIdentity.Track(draft.Current), to = ReviewIdentity.Track(New(draft.Current));
            if (from != to)
            {
                using var cmd = db.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    UPDATE workspace_data SET name=$new WHERE area='draft' AND movie=$key AND name=$old;
                    UPDATE workspace_data SET area=('review-run-'||$new) WHERE movie=$key AND area=('review-run-'||$old);
                    """;
                cmd.Parameters.AddWithValue("$key", key);
                cmd.Parameters.AddWithValue("$old", from);
                cmd.Parameters.AddWithValue("$new", to);
                cmd.ExecuteNonQuery();
                DeleteLocal("draft-index", key, from, tx);
            }
            PutLocal("draft-index", draft with { Current = New(draft.Current), Source = New(draft.Source) }, key, to, tx);
        }
    }

    internal int RelinkMany(IReadOnlyList<LinkMatch> matches, IReadOnlyCollection<FolderMove>? approved = null)
    {
        var reserved = Items.Select(m => m.FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var index = new FolderIndex();
        var movies = new List<(Movie Current, Movie Updated, Dictionary<string, string> Map)>();
        if (matches.Select(m => m.Key).Distinct().Count() != matches.Count)
            throw new InvalidDataException("같은 영상이 두 번 선택되었습니다.");
        var pending = PendingCaptions().Select(r => r.Key).ToHashSet();
        foreach (var match in matches)
        {
            LinkRepair.Validate(match);
            var current = FindMovie(match.Key);
            if (current == null || current.FilePath != match.OldPath || pending.Contains(match.Key) ||
                current.Size > 0 && current.Size != match.Target!.Size || !reserved.Add(match.Target!.PathName))
                throw new InvalidDataException("목록에서 이미 사용 중이거나 바뀐 영상이 있습니다. 다시 검사하세요.");
            var remap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            movies.Add((current, LinkRepair.Copy(current, match, index, remap), remap));
        }
        var repoint = approved is { Count: > 0 } ? RepointFolders(matches, approved) : null;
        using var tx = db.BeginTransaction();
        if (repoint != null) StageSettings(tx, repoint);
        foreach (var (current, updated, map) in movies)
        {
            Save(updated, tx);
            MoveReviewReferences(current, updated, map, tx);
        }
        tx.Commit();
        repoint?.Invoke(Settings);
        foreach (var (old, updated, _) in movies)
        {
            old.InvalidateCover();
            old.FilePath = updated.FilePath;
            old.Size = updated.Size;
            old.Stamp = updated.Stamp;
            old.Unavailable = false;
            old.Tracks = updated.Tracks;
            old.Subtitle = updated.Subtitle;
            old.Cover = updated.Cover;
            old.CoverStamp = updated.CoverStamp;
        }
        return movies.Count;
    }
}

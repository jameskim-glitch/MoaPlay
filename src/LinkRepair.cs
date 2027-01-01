namespace MoaPlay;

internal sealed record VideoLocation(string PathName, long Size, long Stamp, string? Sample = null);
internal sealed record LinkMatch(string Key, string Title, string OldPath, VideoLocation? Target, bool Confident, string Reason,
    string? RegisteredKey = null, bool? PreferRegistered = null);
internal static class LinkRepair
{
    static readonly StringComparer Same = StringComparer.OrdinalIgnoreCase;
    internal static List<LinkMatch> Find(Movie[] library, string folder, IProgress<double> progress, CancellationToken token)
    {
        var missing = new List<Movie>();
        var taken = library.ToDictionary(m => m.FilePath, Same);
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
            if (!Scanner.Video(path)) continue;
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
        var bySize = byStamp.Values.SelectMany(x => x).ToLookup(v => v.Size);
        var sampled = new Dictionary<string, string?>(Same);
        string? Fingerprint(VideoLocation location)
        {
            token.ThrowIfCancellationRequested();
            if (!sampled.TryGetValue(location.PathName, out var sample))
                sampled[location.PathName] = sample = MediaIdentity.Sample(location.PathName, location.Size, location.Stamp);
            return sample;
        }
        List<LinkMatch> results = [];
        foreach (var film in missing)
        {
            token.ThrowIfCancellationRequested();
            var sameName = byName.GetValueOrDefault(Path.GetFileName(film.LastPath)) ?? [];
            var matches = sameName.Where(v => film.Size <= 0 || v.Size == film.Size).ToArray();
            bool exact = matches.Length > 0 && film.Size > 0;
            bool verified = film.FileSample != null;
            if (verified)
            {
                matches = matches.Where(v => Fingerprint(v) == film.FileSample).ToArray();
                exact = matches.Length > 0;
                if (!exact)
                    matches = bySize[film.Size].Where(v => Fingerprint(v) == film.FileSample).ToArray();
            }
            else if (matches.Length == 0 && film.Stamp > 0 && film.Size > 0)
                matches = (byStamp.GetValueOrDefault((film.Size, film.Stamp)) ?? [])
                    .Where(v => Same.Equals(Path.GetExtension(v.PathName), Path.GetExtension(film.LastPath))).ToArray();
            if (matches.Length > 1 && film.Stamp > 0)
            {
                var precise = matches.Where(v => v.Stamp == film.Stamp).ToArray();
                if (precise.Length == 1) matches = precise;
            }
            VideoLocation? target = matches.Length == 1 ? matches[0] with { Sample = Fingerprint(matches[0]) } : null;
            var registered = target == null ? null : taken.GetValueOrDefault(target.PathName);
            string reason = matches.Length == 0 ? sameName.Count > 0 ? "내용 또는 용량 불일치" : "찾지 못함" :
                matches.Length > 1 ? "후보가 여러 개" : verified ? exact ? "파일명·내용 표본 일치" : "내용 표본 일치 · 이름 변경" :
                exact ? "파일명·용량 일치" : film.Size <= 0 ? "파일명만 일치 · 직접 확인" : "용량·수정 시각 일치 · 이름 변경";
            if (registered != null)
            {
                reason = "이미 등록됨 · 병합 확인   /   " + reason;
                if (registered.NeedsFileCheck || registered.DetachedFrom != null || target!.Sample == null ||
                    registered.FileSample != null && registered.FileSample != target.Sample)
                {
                    reason = "등록된 파일이 바뀌었습니다. 다시 스캔하세요.";
                    target = null;
                }
            }
            results.Add(new(film.Key, film.DisplayTitle, film.FilePath, target,
                (exact || verified) && target != null && registered == null, reason, registered?.Key));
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
            file.Attributes.HasFlag(FileAttributes.ReparsePoint) || match.Target.Sample != null &&
            MediaIdentity.Sample(file.FullName, file.Length, file.LastWriteTimeUtc.Ticks) != match.Target.Sample)
            throw new IOException("검사 후 대상이 변경됐습니다. 다시 검사하세요.");
    }

    internal static Movie Copy(Movie movie, LinkMatch match, FolderIndex index, Dictionary<string, string> remap)
    {
        string path = match.Target!.PathName;
        var result = movie.Copy();
        string previous = Path.GetDirectoryName(movie.FilePath)!;
        string current = Path.GetDirectoryName(path)!;
        string oldStem = Path.GetFileNameWithoutExtension(movie.LastPath);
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
        result.FileSample = match.Target.Sample;
        result.DetachedFrom = null;
        result.NeedsFileCheck = false;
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

    internal int RelinkMany(IReadOnlyList<LinkMatch> matches, IReadOnlyCollection<FolderMove>? approved = null, System.Windows.Window? owner = null)
    {
        var reserved = Items.ToDictionary(m => m.FilePath, StringComparer.OrdinalIgnoreCase);
        var claimed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var index = new FolderIndex();
        var movies = new List<(Movie Current, Movie Updated, Dictionary<string, string> Map, Movie? Other)>();
        if (matches.Select(m => m.Key).Distinct().Count() != matches.Count)
            throw new InvalidDataException("같은 영상이 두 번 선택되었습니다.");
        var pending = PendingCaptions().Select(r => r.Key).ToHashSet();
        foreach (var match in matches)
        {
            LinkRepair.Validate(match);
            var current = FindMovie(match.Key);
            var target = match.Target!;
            var registered = reserved.GetValueOrDefault(target.PathName);
            if (current == null || current.FilePath != match.OldPath || pending.Contains(match.Key) ||
                current.Size > 0 && current.Size != target.Size || !claimed.Add(target.PathName) ||
                current.FileSample != null && target.Sample != current.FileSample || registered?.Key != match.RegisteredKey ||
                registered != null && (registered.NeedsFileCheck || registered.DetachedFrom != null || registered.Key == current.Key ||
                    pending.Contains(registered.Key) || match.PreferRegistered == null || target.Sample == null ||
                    registered.Size > 0 && registered.Size != target.Size ||
                    registered.FileSample != null && target.Sample != registered.FileSample))
                throw new InvalidDataException("목록이나 영상이 바뀌었거나 병합 확인이 필요합니다. 자막 대기 항목도 확인하세요.");
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var updated = LinkRepair.Copy(current, match, index, map);
            if (registered != null) MergeRecord(updated, registered, match.PreferRegistered == true);
            movies.Add((current, updated, map, registered));
        }
        var repoint = approved is { Count: > 0 } ? RepointFolders(matches, approved) : null;
        var merged = movies.Where(x => x.Other != null).ToDictionary(x => x.Other!.Key, x => x.Current.Key);
        var groups = merged.Count == 0 ? Settings.TitleGroups : TitleGroup.Remap(Settings.TitleGroups, merged.ToDictionary(x => x.Key, x => (string?)x.Value));
        var shelves = merged.Count == 0 ? Settings.Shelves : Settings.Shelves.Select(s => s with
        {
            Items = s.Items.Select(e => e with { Key = merged.GetValueOrDefault(e.Key, e.Key) }).Distinct().ToArray()
        }).ToList();
        void Apply(Preferences p)
        {
            repoint?.Invoke(p);
            if (merged.Count != 0) { p.Shelves = shelves; p.TitleGroups = groups; }
        }
        var queue = RemapQueue(merged);
        var prior = queue == null ? null : ReadQueue();
        var nextPolicy = repoint != null ? LocalFolders.Remap(approved!) : LocalFolders;
        BackupFile? rescue = null;
        string structure = "";
        if (merged.Count > 0)
        {
            var next = Settings.Snapshot();
            Apply(next);
            next.CheckLists();
            structure = Structure(next, movies.Select(m => m.Current.Key).ToHashSet(), repoint == null ? null : nextPolicy);
            var signatures = movies.SelectMany(p => p.Other == null ? new[] { p.Current } : [p.Current, p.Other])
                .ToDictionary(m => m.Key, Recovery.FilmSignature);
            rescue = SafetyBackup("before-merge", owner);
            if (signatures.Any(p => FindMovie(p.Key) is not { } live || Recovery.FilmSignature(live) != p.Value))
                throw new InvalidDataException("백업하는 동안 영상 정보가 바뀌었습니다. 다시 확인하세요.");
            foreach (var match in matches) LinkRepair.Validate(match);
        }
        var batch = Guid.NewGuid().ToString("N");
        using var tx = db.BeginTransaction();
        if (repoint != null || merged.Count > 0) StageSettings(tx, Apply);
        if (queue != null)
        {
            var order = queue.Order;
            PutLocal("queue", order, tx: tx);
            PutLocal("queue-cursor", new QueueCursor(order.Current.Key, order.Index, queue.Position), tx: tx);
        }
        if (repoint != null) PutLocal("folder-detection", nextPolicy, tx: tx);
        if (repoint != null && merged.Count == 0)
        {
            var next = Settings.Snapshot();
            repoint(next);
            RecordEdit(tx, batch, "영상 경로 복구", "folders", "", FolderState.Read(Settings, LocalFolders), FolderState.Read(next, nextPolicy),
                "등록 폴더와 즐겨찾기, 스마트 재생목록\n" + string.Join("\n", approved!.Select(a => a.Old + "  →  " + a.Target)));
        }
        foreach (var (current, updated, map, other) in movies)
        {
            var moved = other == null || ChangeDays == 0 ? [] : Slots(other.Key, tx, out _);
            MoveReviewReferences(current, updated, map, tx);
            if (other != null) AbsorbRegistration(other, updated, tx);
            if (rescue == null) RememberMove(batch, current, updated, map, tx);
            else if (ChangeDays != 0) RememberMerge(batch, current, updated, other, map, moved, rescue,
                repoint == null ? null : LocalFolders, structure, tx);
            Save(updated, tx);
        }
        if (ChangeDays != 0 && prior != null && queue != null)
            PutLocal("merge-queue", new MergeQueue(prior, QueueHash(queue)), name: batch, tx: tx);
        tx.Commit();
        Apply(Settings);
        LocalFolders = nextPolicy;
        if (queue != null) QueueEpoch++;
        foreach (var (old, updated, _, other) in movies)
        {
            old.InvalidateCover();
            if (other == null) SavedPlace.Read(updated).Put(old);
            else
            {
                other.InvalidateCover();
                Items[Items.IndexOf(old)] = updated;
                byKey[updated.Key] = updated;
                Items.Remove(other);
                byKey.Remove(other.Key);
            }
        }
        ActorsIndex.Invalidate();
        return movies.Count;
    }
}

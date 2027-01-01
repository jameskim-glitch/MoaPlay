using Microsoft.Data.Sqlite;

namespace MoaPlay;

internal sealed record WorkspaceSlot(string Area, string Name);
internal sealed record BeforeMerge(BackupFile Archive, string? Absorbed, Dictionary<string, string> Paths,
    WorkspaceSlot[] Moved, FolderPolicy? Folders);
internal sealed record AfterMerge(string Film, string Workspace, string Structure);
internal sealed record MergeQueue(QueueSnapshot Before, string After);

public sealed partial class Library
{
    // Never put a movie, viewing history, or a copy of a draft into library_edits.
    // The verified user-visible ZIP is the source of both original registrations.
    // The journal only owns paths, identifiers and guards against later edits.
    WorkspaceSlot[] Slots(string key, SqliteTransaction tx, out string digest)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT area,name,doc FROM workspace_data WHERE movie=$m ORDER BY area,name";
        cmd.Parameters.AddWithValue("$m", key);
        using var r = cmd.ExecuteReader();
        List<WorkspaceSlot> slots = [];
        List<string> hashes = [];
        while (r.Read())
        {
            slots.Add(new(r.GetString(0), r.GetString(1)));
            hashes.Add(Recovery.Signature(r.GetString(2)));
        }
        digest = Recovery.Signature(new { slots, hashes });
        return [.. slots];
    }
    static string Structure(Preferences p, HashSet<string> keys, FolderPolicy? folders) => Recovery.Signature(new
    {
        Shelves = p.Shelves.Where(s => s.Items.Any(x => keys.Contains(x.Key))),
        Groups = p.TitleGroups.Where(g => g.Keys.Any(keys.Contains)),
        Folders = folders == null ? null : FolderState.Read(p, folders)
    });

    static string QueueHash(QueueSnapshot snapshot) => Recovery.Signature(new { snapshot.Order, snapshot.Position });

    void RememberMerge(string batch, Movie first, Movie after, Movie? absorbed, Dictionary<string, string> paths,
        WorkspaceSlot[] moved, BackupFile file, FolderPolicy? folders, string structure, SqliteTransaction tx)
    {
        var inverse = paths.GroupBy(p => p.Value, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Key);
        Slots(first.Key, tx, out string hash);
        var old = new BeforeMerge(file, absorbed?.Key, inverse, moved, folders);
        var joined = new AfterMerge(Recovery.FilmSignature(after), hash, structure);
        RecordEdit<object>(tx, batch, "영상 등록 병합", "merge", first.Key, old, joined,
            $"{first.DisplayTitle}\n{first.LastPath}\n" + (absorbed == null ? "→   " : "+   ") + after.FilePath);
    }

    void ReturnSlots(Movie from, Movie to, WorkspaceSlot[] moved, SqliteTransaction tx)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "UPDATE workspace_data SET movie=$to WHERE movie=$from AND area=$a AND name=$n";
        cmd.Parameters.AddWithValue("$from", from.Key);
        cmd.Parameters.AddWithValue("$to", to.Key);
        var area = cmd.Parameters.Add("$a", SqliteType.Text);
        var name = cmd.Parameters.Add("$n", SqliteType.Text);
        foreach (var slot in moved)
        {
            area.Value = slot.Area;
            name.Value = slot.Name;
            if (cmd.ExecuteNonQuery() != 1) throw new InvalidDataException("자막 작업 내역이 바뀌었습니다.");
        }
        foreach (var record in Recent<CaptionReport>("reports", to.Key, tx: tx))
            SaveReport(record with { Request = record.Request with { Key = to.Key, PathName = to.FilePath, Size = to.Size, Stamp = to.Stamp } }, tx);
        foreach (var draft in Recent<DraftIndex>("draft-index", to.Key, tx: tx))
            PutLocal("draft-index", draft with { Movie = to.Key }, to.Key, ReviewIdentity.Track(draft.Current), tx);
    }

    void UndoRegistrationMerge(EditBatch batch, List<EditRow> rows, System.Windows.Window? owner)
    {
        if (rows.Count == 0 || rows.Any(r => r.Kind != "merge")) throw new InvalidDataException("병합 내역을 확인하세요.");
        var changes = rows.Select(r => (r.Key, Before: Decode<BeforeMerge>(r.Old), After: Decode<AfterMerge>(r.Current))).ToArray();
        var ticket = changes[0].Before;
        if (!File.Exists(ticket.Archive.PathName)) throw new InvalidDataException("병합 직전 백업이 없습니다. 백업 ZIP을 원래 위치에 두고 다시 시도하세요.");
        if (changes.Any(c => c.Before.Archive != ticket.Archive))
            throw new InvalidDataException("병합 직전 백업이 달라져 분리를 중단했습니다.");
        var archive = ArchiveWork.Read(owner, ticket.Archive.PathName, ticket.Archive).Archive;
        if (!ChangeBatches().Contains(batch)) throw new InvalidDataException("변경 내역이 바뀌었습니다.");
        var originals = archive.Movies.ToDictionary(m => m.Key);
        var keys = changes.Select(c => c.Key).ToHashSet();
        var absorbed = changes.Select(c => c.Before.Absorbed).OfType<string>().ToHashSet();
        var pending = PendingCaptions().Select(x => x.Key).ToHashSet();
        var structure = Structure(Settings, keys, ticket.Folders != null ? LocalFolders : null);
        if (changes.Any(c => c.After.Structure != structure))
            throw new InvalidDataException("병합 후 관련 컬렉션이나 작품 묶음, 폴더 구성이 바뀌었습니다. 해당 변경을 먼저 확인하세요.");
        var reserved = Items.Where(m => !keys.Contains(m.Key)).Select(m => m.FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string key in keys.Concat(absorbed))
        {
            if (pending.Contains(key) || !originals.TryGetValue(key, out var m) || !reserved.Add(m.FilePath) ||
                absorbed.Contains(key) && FindMovie(key) != null)
                throw new InvalidDataException("분리 대상이나 경로가 바뀌었거나 자막 작업이 남아 있습니다.");
            if (!m.NeedsFileCheck && m.DetachedFrom == null && File.Exists(m.FilePath) && MediaIdentity.Replaced(m, false, out _))
                throw new InvalidDataException("이전 위치에 다른 영상이 있습니다. 파일을 확인하세요.\n" + m.FilePath);
            m.Unavailable = m.NeedsFileCheck || m.DetachedFrom != null || !File.Exists(m.FilePath);
            m.GenreNames = Settings.GenreNames;
            BindPeople(m);
        }
        foreach (var c in changes)
            if (FindMovie(c.Key) is not { } live || Recovery.FilmSignature(live) != c.After.Film)
                throw new InvalidDataException("병합 뒤 영상 정보나 시청 기록이 바뀌어 덮어쓰지 않았습니다. 백업 비교에서 일부분만 복원할 수 있습니다.");
        // Keep unrelated lists, their edits and their relative order.
        var all = keys.Union(absorbed).ToHashSet();
        var old = archive.Settings;
        var shelves = Settings.Shelves.Where(s => !s.Items.Any(x => all.Contains(x.Key))).ToList();
        for (int i = 0; i < old.Shelves.Count; i++)
            if (old.Shelves[i].Items.Any(x => all.Contains(x.Key)))
                shelves.Insert(Math.Min(i, shelves.Count), old.Shelves[i]);
        var groups = Settings.TitleGroups.Where(g => !g.Keys.Any(all.Contains)).ToList();
        for (int i = 0; i < old.TitleGroups.Count; i++)
            if (old.TitleGroups[i].Keys.Any(all.Contains))
                groups.Insert(Math.Min(i, groups.Count), old.TitleGroups[i]);
        if (groups.Any(g => g.Keys.Any(k => !all.Contains(k) && FindMovie(k) == null)))
            throw new InvalidDataException("이전 묶음에 속한 영상이 삭제되었습니다.");
        void Apply(Preferences p)
        {
            p.Shelves = shelves;
            p.TitleGroups = groups;
            if (ticket.Folders != null) FolderState.Read(old, ticket.Folders).Put(p);
        }
        var queue = RememberQueue ? Local<MergeQueue>("merge-queue", name: batch.Id) : null;
        bool restoreQueue = queue != null && ReadQueue() is { } latest && QueueHash(latest) == queue.After;
        using var tx = db.BeginTransaction();
        StageSettings(tx, Apply);
        if (ticket.Folders != null) PutLocal("folder-detection", ticket.Folders, tx: tx);
        foreach (var c in changes)
        {
            var live = FindMovie(c.Key)!;
            Slots(c.Key, tx, out string hash);
            if (hash != c.After.Workspace)
                throw new InvalidDataException("병합 후 검수나 사전 정보가 바뀌어 분리를 중단했습니다.");
            var original = originals[c.Key];
            Save(original, tx);
            if (c.Before.Absorbed is { } key)
            {
                var other = originals[key];
                Save(other, tx);
                ReturnSlots(live, other, c.Before.Moved, tx);
            }
            MoveReviewReferences(live, original, new(c.Before.Paths, StringComparer.OrdinalIgnoreCase), tx);
        }
        if (restoreQueue)
        {
            var order = queue!.Before.Order;
            PutLocal("queue", order, tx: tx);
            PutLocal("queue-cursor", new QueueCursor(order.Current.Key, order.Index, queue.Before.Position), tx: tx);
        }
        DeleteLocal("merge-queue", name: batch.Id, tx: tx);
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "DELETE FROM library_edits WHERE batch=$b";
        cmd.Parameters.AddWithValue("$b", batch.Id);
        if (cmd.ExecuteNonQuery() != batch.Count) throw new InvalidDataException("병합 내역이 변경됐습니다.");
        tx.Commit();
        Apply(Settings);
        if (ticket.Folders != null) LocalFolders = ticket.Folders;
        if (restoreQueue) QueueEpoch++;
        foreach (string key in keys)
        {
            var live = FindMovie(key)!;
            live.InvalidateCover();
            Items[Items.IndexOf(live)] = byKey[key] = originals[key];
        }
        foreach (string key in absorbed) Items.Add(byKey[key] = originals[key]);
        ActorsIndex.Invalidate();
    }
}

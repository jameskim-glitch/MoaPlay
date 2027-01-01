using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text;

namespace MoaPlay;

// Local-only opt-outs for scans. Do not retain paths, titles, bookmarks or
// viewing history in the exclusion list, or copy it to an exported backup.
internal sealed record ScanExclusion(string Token, long Bytes, long Stamp)
{
    internal static string For(string path) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant())));
}

internal sealed class ScanExclusions(IEnumerable<ScanExclusion> records)
{
    readonly Dictionary<string, ScanExclusion> byToken = records.ToDictionary(x => x.Token);
    internal bool Has(string path) => byToken.Count > 0 && byToken.ContainsKey(ScanExclusion.For(path));
    internal bool Skips(string path, long bytes, long stamp) => byToken.Count != 0 &&
        byToken.TryGetValue(ScanExclusion.For(path), out var known) && known.Bytes == bytes && known.Stamp == stamp;
}

public sealed partial class Library
{
    const string ExcludedArea = "excluded-video";
    ScanExclusions? exclusions;
    internal ScanExclusions Exclusions => exclusions ??= new(Recent<ScanExclusion>(ExcludedArea));
    internal void FilterScan(List<Movie> movies) =>
        movies.RemoveAll(m => Exclusions.Skips(m.FilePath, m.Size, m.Stamp));

    QueueSnapshot? PrunedQueue(HashSet<string> deleted, out bool changed)
    {
        changed = false;
        if (!HasQueue) return null;
        if (ReadQueue() is not { } previous) { changed = true; return null; }
        var order = previous.Order;
        // ReadQueue filters disconnected entries. Check the saved order too,
        // otherwise those stale keys could survive a missing-file cleanup.
        if (!QueueContains(deleted) && order.Blocks?.Any(b => b.Keys.Any(deleted.Contains)) != true) return previous;
        changed = true;
        var entries = order.Entries.Where(e => !deleted.Contains(e.Key)).ToArray();
        if (entries.Length == 0) return null;
        int cursor = Math.Min(order.Entries.Take(order.Index).Count(e => !deleted.Contains(e.Key)), entries.Length - 1);
        var blocks = order.Blocks?.Select(b => b with { Keys = b.Keys.Where(k => !deleted.Contains(k)).ToArray() })
            .Where(b => b.Keys.Length > 0).ToArray();
        var next = order with
        {
            Index = cursor, Entries = entries, Blocks = blocks,
            Natural = order.Natural?.Where(e => !deleted.Contains(e.Key)).ToArray()
        };
        return new(next, next.Current == order.Current ? previous.Position : next.Current.Start ?? 0, 0);
    }

    internal void AssertRemovalCurrent(RemovalCandidate[] candidates)
    {
        var pending = PendingCaptions().Select(r => r.Key).ToHashSet();
        foreach (var row in candidates)
        {
            var source = row.Source;
            if (!row.Allowed || source.Pending || pending.Contains(source.Key) || FindMovie(source.Key) is not { } movie ||
                !source.Matches(movie) || source.Grouped != (GroupFor(source.Key) != null))
                throw new InvalidOperationException("영상이나 자막 작업이 바뀌었습니다. 다시 확인하세요.");
        }
    }

    // Only successful file operations reach this commit. A single SQLite
    // transaction prunes references, including scene lists and the saved cursor.
    // The temporary table avoids a variable limit and per-film full table scans.
    internal void RemoveRecords(RemovalCandidate[] completed)
    {
        if (completed.Length == 0) return;
        AssertRemovalCurrent(completed);
        var mode = completed[0].Mode;
        var keys = completed.Select(x => x.Source.Key).ToHashSet();
        if (keys.Count != completed.Length || !Enum.IsDefined(mode) || completed.Any(r => r.Mode != mode))
            throw new InvalidOperationException("삭제 목록과 선택한 방식이 일치하지 않습니다.");
        var affected = completed.Select(r => FindMovie(r.Source.Key)!).ToArray();
        var queue = PrunedQueue(keys, out bool editQueue);
        var shelves = Settings.Shelves.Select(s => !s.Items.Any(i => keys.Contains(i.Key)) ? s :
            s with { Items = s.Items.Where(i => !keys.Contains(i.Key)).ToArray() }).ToList();
        var groups = TitleGroup.Remap(Settings.TitleGroups, keys.ToDictionary(k => k, _ => (string?)null));
        void Apply(Preferences p)
        {
            p.Shelves = shelves;
            p.TitleGroups = groups;
        }
        UpdateWorkspace(tx =>
        {
            using var cmd = db.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "CREATE TEMP TABLE removal_targets(k TEXT PRIMARY KEY) WITHOUT ROWID";
            cmd.ExecuteNonQuery();
            cmd.CommandText = "INSERT INTO temp.removal_targets(k) VALUES($key)";
            var id = cmd.Parameters.Add("$key", SqliteType.Text);
            cmd.Prepare();
            foreach (var row in completed)
            {
                var item = row.Source;
                id.Value = item.Key;
                cmd.ExecuteNonQuery();
                if (mode == RemovalMode.List && !item.Detached && item.Bytes > 0 && item.Stamp > 0)
                {
                    string token = ScanExclusion.For(item.PathName);
                    PutLocal(ExcludedArea, new ScanExclusion(token, item.Bytes, item.Stamp), name: token, tx: tx);
                }
            }
            cmd.Parameters.Clear();
            cmd.CommandText = "DELETE FROM items WHERE k IN (SELECT k FROM temp.removal_targets)";
            if (cmd.ExecuteNonQuery() != keys.Count)
                throw new InvalidDataException("저장된 영상 목록이 달라져 보관함을 변경하지 않았습니다.");
            cmd.CommandText = """
                DELETE FROM workspace_data WHERE movie IN (SELECT k FROM temp.removal_targets);
                DELETE FROM workspace_data WHERE area='merge-queue' AND name IN
                    (SELECT batch FROM library_edits WHERE target IN (SELECT k FROM temp.removal_targets));
                DELETE FROM library_edits WHERE batch IN
                    (SELECT batch FROM library_edits WHERE target IN (SELECT k FROM temp.removal_targets));
                DROP TABLE temp.removal_targets;
                """;
            cmd.ExecuteNonQuery();
            if (editQueue)
            {
                ClearQueue(tx);
                if (queue != null)
                {
                    PutLocal("queue", queue.Order, tx: tx);
                    PutLocal("queue-cursor", new QueueCursor(queue.Order.Current.Key, queue.Order.Index, queue.Position), tx: tx);
                }
            }
            StageSettings(tx, Apply);
        });
        Apply(Settings);
        if (editQueue) { QueueEpoch++; HasQueue = queue != null; }
        exclusions = null;
        Items.RemoveAll(m => keys.Contains(m.Key));
        foreach (var m in affected)
        {
            byKey.Remove(m.Key);
            fileIndex.Remove(m.Key);
            m.InvalidateCover();
        }
        ActorsIndex.Invalidate();
    }
}

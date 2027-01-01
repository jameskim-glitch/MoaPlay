using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace MoaPlay;

// Store only the fields owned by a command. In particular, never take a snapshot
// of a whole Movie: playback history, drafts and deletion operations are private.
internal sealed record SavedNames(string[] Actors, string[] Tags, string[] ExcludedActors, string[] ExcludedTags, bool Edited, string ManualFields)
{
    // A later title or synopsis edit also owns the shared Edited flag.
    // Track a digest so undo cannot silently enable overwriting it on rescan.
    internal static SavedNames Read(Movie m) => new(m.Actors, m.Tags, m.HiddenCredits, m.HiddenGenres, m.Edited,
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { m.Title, m.TitleFixed, m.Description, m.ReleaseDate, m.Studio, m.Code, m.CodeFixed }))));
    internal void Put(Movie m)
    {
        m.Actors = Actors;
        m.Tags = Tags;
        m.HiddenCredits = ExcludedActors;
        m.HiddenGenres = ExcludedTags;
        m.Edited = Edited;
    }
}
internal sealed record SavedCatalog(WorkInfo? Online, string Code, bool Fixed, string[] ExcludedActors,
    string[] ExcludedTags, bool UseCover, string Note)
{
    internal static SavedCatalog Read(Movie m) => new(m.Online, m.Code, m.CodeFixed, m.HiddenCredits, m.HiddenGenres, m.PreferOnlineCover, m.MatchNote);
    internal void Put(Movie m)
    {
        Online?.Validate();
        m.Online = Online;
        m.Code = Code;
        m.CodeFixed = Fixed;
        m.HiddenCredits = ExcludedActors;
        m.HiddenGenres = ExcludedTags;
        m.PreferOnlineCover = UseCover;
        m.MatchNote = Note;
    }
}
internal sealed record SavedActors(Dictionary<string, string> Links, Dictionary<string, LinkedName> Names)
{
    internal static SavedActors Read(ActorBook book) => new(book.Links, book.SavedNames);
    internal ActorBook Put(ActorBook book) => new() { Links = Links, SavedNames = Names, Edits = book.Edits, Profiles = book.Profiles };
}
internal sealed record SavedTags(Dictionary<string, string> Terms, TagCatalog Tags, List<SmartList> Plans)
{
    internal static SavedTags Read(Preferences p) => new(p.GenreNames, p.Tags, p.SmartLists);
    internal void Put(Preferences p) { p.GenreNames = Terms; p.Tags = Tags; p.SmartLists = Plans; }
}
internal sealed record EditBatch(string Id, string Caption, int Count, long Stamp);
internal sealed record EditRow(string Kind, string Key, string Old, string Current, string Summary);
internal sealed record EditRetention(int Days);

public sealed partial class Library
{
    internal int ChangeDays { get; private set; } = 30;

    void InitChanges()
    {
        Run("""
            CREATE TABLE IF NOT EXISTS library_edits(
              batch TEXT NOT NULL, kind TEXT NOT NULL, target TEXT NOT NULL, stamp INTEGER NOT NULL,
              caption TEXT NOT NULL, summary TEXT NOT NULL, old TEXT NOT NULL, current TEXT NOT NULL,
              PRIMARY KEY(batch,kind,target));
            CREATE INDEX IF NOT EXISTS library_edits_recent ON library_edits(stamp);
            CREATE INDEX IF NOT EXISTS library_edits_target ON library_edits(target);
            """);
        if (Local<EditRetention>("edit-retention") is { Days: 0 or 1 or 7 or 30 or 90 } retention)
            ChangeDays = retention.Days;
        UpdateWorkspace(tx => TrimChanges(tx, ChangeDays));
    }

    static string Encode<T>(T data) => JsonSerializer.Serialize(data);
    static T Decode<T>(string data) => JsonSerializer.Deserialize<T>(data) ?? throw new InvalidDataException("변경 내역이 손상됐습니다.");

    void TrimChanges(SqliteTransaction tx, int days)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            DELETE FROM library_edits WHERE batch IN (
                SELECT batch FROM library_edits GROUP BY batch HAVING max(stamp)<$cut
            );
            DELETE FROM library_edits WHERE batch IN (
                SELECT batch FROM library_edits GROUP BY batch ORDER BY max(stamp) DESC LIMIT -1 OFFSET 100
            );
            """;
        cmd.Parameters.AddWithValue("$cut", days == 0 ? long.MaxValue : DateTime.UtcNow.AddDays(-days).Ticks);
        cmd.ExecuteNonQuery();
    }

    internal void KeepChanges(int days)
    {
        if (days is not (0 or 1 or 7 or 30 or 90)) throw new ArgumentOutOfRangeException(nameof(days));
        UpdateWorkspace(tx =>
        {
            PutLocal("edit-retention", new EditRetention(days), tx: tx);
            TrimChanges(tx, days);
        });
        ChangeDays = days;
    }

    internal void PurgeChanges() => Run("DELETE FROM library_edits");
    void ForgetChanges(string key, SqliteTransaction tx)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "DELETE FROM library_edits WHERE batch IN (SELECT batch FROM library_edits WHERE target=$k)";
        cmd.Parameters.AddWithValue("$k", key);
        cmd.ExecuteNonQuery();
    }

    long nextChangeTrim;
    internal void RecordEdit<T>(SqliteTransaction tx, string batch, string label, string kind, string key, T before, T after, string summary)
    {
        if (ChangeDays == 0) return;
        string old = Encode(before), current = Encode(after);
        if (old == current) return;
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        // A single online lookup can set credits first and translated text later.
        // Coalesce only if no other edit has intervened.
        cmd.CommandText = """
            INSERT INTO library_edits(batch,kind,target,stamp,caption,summary,old,current)
            VALUES ($b,$kind,$k,$t,$label,$s,$old,$current)
            ON CONFLICT(batch,kind,target) DO UPDATE SET current=excluded.current,stamp=excluded.stamp
            WHERE library_edits.current=excluded.old;
            """;
        cmd.Parameters.AddWithValue("$b", batch);
        cmd.Parameters.AddWithValue("$kind", kind);
        cmd.Parameters.AddWithValue("$k", key);
        cmd.Parameters.AddWithValue("$t", DateTime.UtcNow.Ticks);
        cmd.Parameters.AddWithValue("$label", label);
        cmd.Parameters.AddWithValue("$s", summary.Length > 3000 ? summary[..2999] + "…" : summary);
        cmd.Parameters.AddWithValue("$old", old);
        cmd.Parameters.AddWithValue("$current", current);
        if (cmd.ExecuteNonQuery() == 0)
        {
            cmd.Parameters["$b"].Value = Guid.NewGuid().ToString("N");
            cmd.ExecuteNonQuery();
        }
        if (Environment.TickCount64 >= nextChangeTrim)
        {
            TrimChanges(tx, ChangeDays);
            nextChangeTrim = Environment.TickCount64 + 60000;
        }
    }

    internal List<EditBatch> ChangeBatches()
    {
        UpdateWorkspace(tx => TrimChanges(tx, ChangeDays));
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT batch,caption,count(*),max(stamp) FROM library_edits GROUP BY batch ORDER BY max(stamp) DESC";
        using var reader = cmd.ExecuteReader();
        List<EditBatch> all = [];
        while (reader.Read()) all.Add(new(reader.GetString(0), reader.GetString(1), reader.GetInt32(2), reader.GetInt64(3)));
        return all;
    }

    internal List<EditRow> ChangeRows(EditBatch batch, int offset = 0, int count = -1)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT kind,target,old,current,summary FROM library_edits WHERE batch=$b
            ORDER BY rowid LIMIT $count OFFSET $skip
            """;
        cmd.Parameters.AddWithValue("$b", batch.Id);
        cmd.Parameters.AddWithValue("$count", count);
        cmd.Parameters.AddWithValue("$skip", offset);
        using var reader = cmd.ExecuteReader();
        List<EditRow> rows = [];
        while (reader.Read()) rows.Add(new(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4)));
        return rows;
    }

    void WriteActors(ActorBook next, SqliteTransaction tx)
    {
        next.Check();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT OR REPLACE INTO preferences(k,doc) VALUES('actors',$d)";
        cmd.Parameters.AddWithValue("$d", Encode(next));
        cmd.ExecuteNonQuery();
    }

    internal void UndoBatch(EditBatch batch)
    {
        if (!ChangeBatches().Contains(batch)) throw new InvalidOperationException("내역이 변경되었거나 보관 기간이 지났습니다.");
        var edits = ChangeRows(batch);
        var actions = new List<Action>();
        var pending = PendingCaptions().Select(x => x.Key).ToHashSet();
        void Expect<T>(EditRow row, T value)
        {
            if (Encode(value) != row.Current)
                throw new InvalidDataException("이후에 같은 정보가 변경되었습니다. 최근 작업을 먼저 되돌리세요.\n" + row.Summary);
        }
        // All writes stay inside a single transaction. Publish to live objects
        // only after every compare-and-swap check and the commit have succeeded.
        using var tx = db.BeginTransaction();
        foreach (var row in edits)
        {
            if (row.Kind == "people")
            {
                Expect(row, SavedActors.Read(Book));
                var next = Decode<SavedActors>(row.Old).Put(Book);
                WriteActors(next, tx);
                actions.Add(() => Book = next);
                continue;
            }
            if (row.Kind == "tags")
            {
                Expect(row, SavedTags.Read(Settings));
                var next = Decode<SavedTags>(row.Old);
                CheckTerms(next.Terms);
                StageSettings(tx, next.Put);
                actions.Add(() => { next.Put(Settings); foreach (var m in Items) m.GenreNames = Settings.GenreNames; });
                continue;
            }
            if (row.Kind == "groups")
            {
                Expect(row, Settings.TitleGroups);
                var oldGroups = Decode<List<TitleGroup>>(row.Old);
                if (oldGroups.Any(g => g.Keys.Any(k => FindMovie(k) == null)))
                    throw new InvalidDataException("묶음에서 사용한 영상이 보관함에 없습니다.");
                StageSettings(tx, p => p.TitleGroups = oldGroups);
                actions.Add(() => Settings.TitleGroups = oldGroups);
                continue;
            }
            if (UndoMove(row, pending, tx, actions)) continue;
            var item = FindMovie(row.Key) ?? throw new InvalidDataException("영상이 보관함에 없습니다.");
            var copy = item.Copy();
            Action<Movie> revert;
            switch (row.Kind)
            {
                case "names":
                    Expect(row, SavedNames.Read(item));
                    revert = Decode<SavedNames>(row.Old).Put;
                    break;
                case "info":
                    Expect(row, SavedCatalog.Read(item));
                    revert = Decode<SavedCatalog>(row.Old).Put;
                    break;
                default: throw new InvalidDataException("현재 버전에서 지원하지 않는 변경입니다.");
            }
            revert(copy);
            copy.CheckTags();
            Save(copy, tx);
            actions.Add(() => { if (row.Kind == "info") item.InvalidateCover(); revert(item); });
        }
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "DELETE FROM library_edits WHERE batch=$b";
        cmd.Parameters.AddWithValue("$b", batch.Id);
        if (cmd.ExecuteNonQuery() != batch.Count) throw new InvalidDataException("작업 대상이 바뀌었습니다.");
        tx.Commit();
        foreach (var apply in actions) apply();
        ActorsIndex.Invalidate();
    }

}

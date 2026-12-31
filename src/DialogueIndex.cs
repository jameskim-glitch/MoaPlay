using Microsoft.Data.Sqlite;
namespace MoaPlay;

// The index is derived data, local to the library. Single-film search
// intentionally reads the editor's snapshot including its unsaved changes.
internal static class DialogueIndex
{
    internal sealed record Matches(List<DialogueMatch> Hits, int Omitted, int Updated, int Reused);
    sealed record Source(long Id, long Size, long Stamp, long Created);

    internal static void Ensure(SqliteConnection db)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS dialogue_files(
              id INTEGER PRIMARY KEY, movie TEXT NOT NULL, file TEXT NOT NULL COLLATE NOCASE,
              bytes INTEGER NOT NULL, stamp INTEGER NOT NULL, created INTEGER NOT NULL, UNIQUE(movie,file));
            CREATE TABLE IF NOT EXISTS dialogue_cues(
              id INTEGER PRIMARY KEY, track INTEGER NOT NULL, n INTEGER NOT NULL,
              start REAL NOT NULL, end REAL NOT NULL, line TEXT NOT NULL, normalized TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS dialogue_by_track ON dialogue_cues(track,n);
            CREATE VIRTUAL TABLE IF NOT EXISTS dialogue_fts USING fts5(
              normalized, content='dialogue_cues', content_rowid='id', tokenize='trigram');
            CREATE TRIGGER IF NOT EXISTS add_dialogue AFTER INSERT ON dialogue_cues BEGIN
              INSERT INTO dialogue_fts(rowid,normalized) VALUES(new.id,new.normalized); END;
            CREATE TRIGGER IF NOT EXISTS remove_dialogue AFTER DELETE ON dialogue_cues BEGIN
              INSERT INTO dialogue_fts(dialogue_fts,rowid,normalized) VALUES('delete',old.id,old.normalized); END;
            CREATE TRIGGER IF NOT EXISTS remove_dialogue_file AFTER DELETE ON dialogue_files BEGIN
              DELETE FROM dialogue_cues WHERE track=old.id; END;
            CREATE TRIGGER IF NOT EXISTS remove_dialogue_movie AFTER DELETE ON items BEGIN
              DELETE FROM dialogue_files WHERE movie=old.k; END;
            """;
        cmd.ExecuteNonQuery();
    }

    // New searches can start before a canceled scan has released its reader.
    static readonly SemaphoreSlim turns = new(1, 1);
    internal static Matches Find(DialogueTrack[] input, string query, IProgress<int>? progress, CancellationToken token)
    {
        turns.Wait(token);
        try { return Search(input, query, progress, token); }
        finally { turns.Release(); }
    }
    static Matches Search(DialogueTrack[] input, string query, IProgress<int>? progress, CancellationToken token)
    {
        string key = DialogueSearch.Normalize(query);
        if (key.Length == 0) return new([], 0, 0, 0);
        using var db = new SqliteConnection(Paths.ConnectionString(Paths.Db, 5));
        db.Open();
        token.ThrowIfCancellationRequested();
        Ensure(db);
        var known = new Dictionary<(string Key, string File), Source>();
        using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = "SELECT movie,file,id,bytes,stamp,created FROM dialogue_files";
            using var r = cmd.ExecuteReader();
            while (r.Read()) known[(r.GetString(0), r.GetString(1).ToUpperInvariant())] =
                new(r.GetInt64(2), r.GetInt64(3), r.GetInt64(4), r.GetInt64(5));
        }
        using var map = db.CreateCommand();
        map.CommandText = "CREATE TEMP TABLE wanted(id INTEGER PRIMARY KEY,ord INTEGER NOT NULL)";
        map.ExecuteNonQuery();
        map.CommandText = "INSERT OR IGNORE INTO wanted VALUES($id,$ord)";
        var id = map.Parameters.Add("$id", SqliteType.Integer);
        var ord = map.Parameters.Add("$ord", SqliteType.Integer);
        int updated = 0, reused = 0, omitted = 0;
        long last = Environment.TickCount64;
        for (int n = 0; n < input.Length; n++)
        {
            token.ThrowIfCancellationRequested();
            var track = input[n];
            if (Environment.TickCount64 - last > 120) { progress?.Report(n); last = Environment.TickCount64; }
            var identity = (track.Key, track.File.ToUpperInvariant());
            try
            {
                var info = new FileInfo(track.File);
                if (!info.Exists) { omitted++; continue; }
                long stamp = info.LastWriteTimeUtc.Ticks, created = info.CreationTimeUtc.Ticks, size = info.Length;
                long fileId;
                if (known.TryGetValue(identity, out var file) && file.Stamp == stamp && file.Created == created && file.Size == size)
                { fileId = file.Id; reused++; }
                else
                {
                    var lines = Subs.Read(track.File);
                    info.Refresh();
                    if (!info.Exists || info.Length != size || info.LastWriteTimeUtc.Ticks != stamp ||
                        info.CreationTimeUtc.Ticks != created) { omitted++; continue; }
                    fileId = Index(db, track, size, stamp, created, lines, token);
                    updated++;
                }
                known.Remove(identity);
                id.Value = fileId;
                ord.Value = n;
                map.ExecuteNonQuery();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException)
            { omitted++; }
        }
        // Remove only the obsolete records observed by this scan. Another
        // search may already have rebuilt the same file with a different stamp.
        foreach (var old in known.Values)
        {
            token.ThrowIfCancellationRequested();
            using var drop = db.CreateCommand();
            drop.CommandText = "DELETE FROM dialogue_files WHERE id=$id AND stamp=$stamp AND created=$created AND bytes=$bytes";
            drop.Parameters.AddWithValue("$id", old.Id);
            drop.Parameters.AddWithValue("$stamp", old.Stamp);
            drop.Parameters.AddWithValue("$created", old.Created);
            drop.Parameters.AddWithValue("$bytes", old.Size);
            drop.ExecuteNonQuery();
        }
        using var find = db.CreateCommand();
        // MATCH is a candidate selector. instr verifies the exact normalized
        // substring, including punctuation and single Korean/Japanese syllables.
        bool useFts = key.EnumerateRunes().Take(3).Count() == 3 && !key.Contains('\0');
        find.CommandText = """
            SELECT w.ord,c.n,c.start,c.end,c.line,c.normalized FROM dialogue_cues c
            JOIN wanted w ON w.id=c.track
            """ + (useFts ? " JOIN dialogue_fts ON dialogue_fts.rowid=c.id WHERE dialogue_fts MATCH $match AND " : " WHERE ") +
            "instr(c.normalized,$key)>0 ORDER BY w.ord,c.n";
        if (useFts) find.Parameters.AddWithValue("$match", "\"" + key.Replace("\"", "\"\"") + "\"");
        find.Parameters.AddWithValue("$key", key);
        List<DialogueMatch> hits = [];
        var seen = new HashSet<(string, double, string)>();
        using var interrupt = token.Register(find.Cancel);
        using var reader = find.ExecuteReader();
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            var track = input[reader.GetInt32(0)];
            if (!seen.Add((track.Key, reader.GetDouble(2), reader.GetString(5)))) continue;
            hits.Add(new(track, new Cue(reader.GetDouble(2), reader.GetDouble(3), reader.GetString(4)), reader.GetInt32(1)));
            if (hits.Count >= 3000) break;
        }
        return new(hits, omitted, updated, reused);
    }

    static long Index(SqliteConnection db, DialogueTrack track, long size, long stamp, long created,
        List<Cue> lines, CancellationToken token)
    {
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            DELETE FROM dialogue_files WHERE movie=$m AND file=$f;
            INSERT INTO dialogue_files(movie,file,bytes,stamp,created) VALUES($m,$f,$b,$s,$c);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$m", track.Key);
        cmd.Parameters.AddWithValue("$f", track.File);
        cmd.Parameters.AddWithValue("$b", size);
        cmd.Parameters.AddWithValue("$s", stamp);
        cmd.Parameters.AddWithValue("$c", created);
        long id = Convert.ToInt64(cmd.ExecuteScalar());
        cmd.Parameters.Clear();
        cmd.CommandText = "INSERT INTO dialogue_cues(track,n,start,end,line,normalized) VALUES($id,$n,$a,$b,$l,$k)";
        cmd.Parameters.AddWithValue("$id", id);
        var n = cmd.Parameters.Add("$n", SqliteType.Integer);
        var a = cmd.Parameters.Add("$a", SqliteType.Real);
        var b = cmd.Parameters.Add("$b", SqliteType.Real);
        var line = cmd.Parameters.Add("$l", SqliteType.Text);
        var normalized = cmd.Parameters.Add("$k", SqliteType.Text);
        cmd.Prepare();
        for (int i = 0; i < lines.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var cue = lines[i];
            n.Value = i;
            a.Value = cue.Start;
            b.Value = cue.End;
            line.Value = cue.Text;
            normalized.Value = DialogueSearch.Normalize(cue.Text);
            cmd.ExecuteNonQuery();
        }
        token.ThrowIfCancellationRequested();
        tx.Commit();
        return id;
    }
}

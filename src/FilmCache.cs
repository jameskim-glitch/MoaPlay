using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MoaPlay;

internal sealed record FilmShelf(string Actor, DateTime Updated, FilmEntry[] Entries)
{
    public bool Fresh => DateTime.UtcNow - Updated < TimeSpan.FromHours(24);
    public bool Valid(string id) => ActorKey.ValidId(id) && id == Actor && Updated.Kind == DateTimeKind.Utc &&
        Updated <= DateTime.UtcNow.AddMinutes(5) && Updated > DateTime.UnixEpoch &&
        Entries is { Length: <= FilmPage.MaxRows } && Entries.All(x => x != null && x.Valid(id)) &&
        Entries.DistinctBy(x => x.Id).Count() == Entries.Length;
}
internal sealed record FilmText(string Title, string Plot, GenreTag[]? Tags)
{
    public bool Valid() => Title is { Length: <= 2400 } && Plot is { Length: <= 55000 } &&
        (Tags == null || Tags.Length <= 256 && Tags.All(x => x != null && x.Valid()));
    public static string Key(FilmEntry work, Wording words)
    {
        string raw = work.Id + "\n" + words.Clean(work.Original) + "\n" + words.Clean(work.Synopsis);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
    }
}

// Disposable public catalog cache. Never add these documents to the user's library or its backups.
// Keep only complete lists. Artwork and Korean text can be evicted without changing ownership.
internal sealed class FilmCache
{
    internal static string PathName => Path.Combine(Paths.Root, "filmography.sqlite");
    readonly string path;
    readonly object gate = new();
    bool ready;
    internal bool Trouble
    {
        get; private set;
    }
    internal FilmCache(string? location = null)
    {
        path = location ?? PathName;
    }
    const int Lists = 1, Images = 2, Translations = 3;
    static int Limit(int kind) => kind switch { Lists => 64 << 20, Images => Artwork.MaxBytes, _ => 512 << 10 };
    static int Budget(int kind) => kind switch { Lists => 96 << 20, Images => 160 << 20, _ => 32 << 20 };
    SqliteConnection Connect()
    {
        var sql = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Pooling = false,
            DefaultTimeout = 3
        }.ToString());
        try
        {
            sql.Open();
            using var cmd = sql.CreateCommand();
            cmd.CommandText = "PRAGMA trusted_schema=OFF; PRAGMA busy_timeout=2000;";
            cmd.ExecuteNonQuery();
            if (!ready)
            {
                cmd.CommandText = """
                    CREATE TABLE IF NOT EXISTS cache (kind INTEGER NOT NULL,k TEXT NOT NULL,stamp INTEGER NOT NULL,
                        content BLOB NOT NULL, PRIMARY KEY(kind,k));
                    CREATE INDEX IF NOT EXISTS age ON cache(kind,stamp);
                    """;
                cmd.ExecuteNonQuery();
                ready = true;
            }
            return sql;
        }
        catch { sql.Dispose(); throw; }
    }

    T Guard<T>(Func<T> operation, T fallback)
    {
        lock (gate)
        {
            try
            {
                return operation();
            }
            catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException or JsonException or InvalidDataException or ArgumentException or NotSupportedException)
            {
                if (!Trouble)
                    Paths.Log("film-cache", e);
                Trouble = true;
                return fallback;
            }
        }
    }
    static SqliteCommand Command(SqliteConnection db, string sql, int kind, string key, SqliteTransaction? tx = null)
    {
        var query = db.CreateCommand();
        query.Transaction = tx;
        query.CommandText = sql;
        query.Parameters.AddWithValue("$kind", kind);
        query.Parameters.AddWithValue("$key", key);
        return query;
    }
    static byte[]? Read(SqliteConnection db, int kind, string key)
    {
        using var cmd = Command(db, "SELECT content FROM cache WHERE kind=$kind AND k=$key AND length(content) BETWEEN 1 AND $max", kind, key);
        cmd.Parameters.AddWithValue("$max", Limit(kind));
        return cmd.ExecuteScalar() as byte[];
    }
    void Write(int kind, string key, byte[] data, CancellationToken ct)
    {
        if (data.Length > Limit(kind))
        {
            Trouble = true;
            return;
        }
        Guard(() =>
        {
            ct.ThrowIfCancellationRequested();
            using var db = Connect();
            using var tx = db.BeginTransaction();
            using var up = Command(db, "INSERT OR REPLACE INTO cache(kind,k,stamp,content) VALUES($kind,$key,$time,$value)", kind, key, tx);
            up.Parameters.AddWithValue("$time", DateTime.UtcNow.Ticks);
            up.Parameters.AddWithValue("$value", data);
            up.ExecuteNonQuery();
            using var size = db.CreateCommand();
            size.Transaction = tx;
            size.CommandText = "SELECT IFNULL(SUM(length(content)),0) FROM cache WHERE kind=$kind";
            size.Parameters.AddWithValue("$kind", kind);
            if (Convert.ToInt64(size.ExecuteScalar()) > Budget(kind))
            {
                using var prune = db.CreateCommand();
                prune.Transaction = tx;
                prune.CommandText = """
                    DELETE FROM cache WHERE kind=$kind AND rowid IN
                    (SELECT rowid FROM (SELECT rowid, SUM(length(content)) OVER(ORDER BY stamp DESC,rowid DESC) AS used
                        FROM cache WHERE kind=$kind) WHERE used>$max);
                    """;
                prune.Parameters.AddWithValue("$kind", kind);
                prune.Parameters.AddWithValue("$max", Budget(kind) * 9 / 10);
                prune.ExecuteNonQuery();
            }
            ct.ThrowIfCancellationRequested();
            tx.Commit();
            return true;
        }, false);
    }
    internal FilmShelf? ListFor(string actor) => Guard(() =>
    {
        using var db = Connect();
        if (Read(db, Lists, actor) is not { } bytes)
            return null;
        var shelf = JsonSerializer.Deserialize<FilmShelf>(bytes);
        return shelf?.Valid(actor) == true ? shelf : null;
    }, (FilmShelf?)null);
    internal void Store(FilmShelf list, CancellationToken ct)
    {
        if (!list.Valid(list.Actor))
            throw new InvalidDataException("배우 번호와 작품 목록이 다릅니다.");
        Write(Lists, list.Actor, JsonSerializer.SerializeToUtf8Bytes(list), ct);
    }
    internal byte[]? Cover(string url) => Guard(() =>
    {
        using var db = Connect();
        return Read(db, Images, url);
    }, (byte[]?)null);
    internal void SaveCover(string url, byte[] bytes, CancellationToken ct)
    {
        if (FilmEntry.CoverUri(url) != null)
            Write(Images, url, bytes, ct);
    }
    internal Dictionary<string, FilmText> Translated(IEnumerable<string> keys, CancellationToken ct) => Guard(() =>
    {
        var output = new Dictionary<string, FilmText>(StringComparer.Ordinal);
        using var db = Connect();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT content FROM cache WHERE kind=3 AND k=$key AND length(content) BETWEEN 1 AND 524288";
        var key = cmd.Parameters.Add("$key", SqliteType.Text);
        cmd.Prepare();
        foreach (var k in keys.Distinct())
        {
            ct.ThrowIfCancellationRequested();
            key.Value = k;
            if (cmd.ExecuteScalar() is not byte[] raw)
                continue;
            try
            {
                if (JsonSerializer.Deserialize<FilmText>(raw) is { } parsed && parsed.Valid())
                    output[k] = parsed;
            }
            catch (JsonException) { }
        }
        return output;
    }, new Dictionary<string, FilmText>());
    internal void SaveText(string key, FilmText text, CancellationToken ct)
    {
        if (text.Valid())
            Write(Translations, key, JsonSerializer.SerializeToUtf8Bytes(text), ct);
    }
    internal void Clear()
    {
        lock (gate)
        {
            using var db = Connect();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "PRAGMA secure_delete=ON; DELETE FROM cache; VACUUM;";
            cmd.ExecuteNonQuery();
            Trouble = false;
        }
    }
}


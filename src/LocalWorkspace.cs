using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace MoaPlay;

public sealed partial class Library
{
    // Not part of CollectionArchive. In particular, a downloaded backup may
    // never change this PC's output directories, work queue or opt-ins.
    void InitWorkspace() => Run("""
        CREATE TABLE IF NOT EXISTS workspace_data(
          area TEXT NOT NULL, movie TEXT NOT NULL, name TEXT NOT NULL,
          stamp INTEGER NOT NULL, doc TEXT NOT NULL, PRIMARY KEY(area,movie,name));
        CREATE INDEX IF NOT EXISTS workspace_recent ON workspace_data(area,stamp DESC);
        """);

    internal void UpdateWorkspace(Action<SqliteTransaction> persist)
    {
        using var tx = db.BeginTransaction();
        persist(tx);
        tx.Commit();
    }

    internal T? Local<T>(string area, string movie = "", string name = "") where T : class
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT doc FROM workspace_data WHERE area=$a AND movie=$m AND name=$n";
        cmd.Parameters.AddWithValue("$a", area);
        cmd.Parameters.AddWithValue("$m", movie);
        cmd.Parameters.AddWithValue("$n", name);
        if (cmd.ExecuteScalar() is not string json) return null;
        return JsonSerializer.Deserialize<T>(json);
    }

    internal List<T> Recent<T>(string area, string? movie = null, int limit = -1, SqliteTransaction? tx = null) where T : class
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT doc FROM workspace_data WHERE area=$a AND ($m IS NULL OR movie=$m)
            ORDER BY stamp DESC LIMIT $n
            """;
        cmd.Parameters.AddWithValue("$a", area);
        cmd.Parameters.AddWithValue("$m", (object?)movie ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$n", limit);
        using var r = cmd.ExecuteReader();
        List<T> result = [];
        while (r.Read())
        {
            try { if (JsonSerializer.Deserialize<T>(r.GetString(0)) is { } value) result.Add(value); }
            catch (JsonException) { }
        }
        return result;
    }

    internal void PutLocal<T>(string area, T value, string movie = "", string name = "", SqliteTransaction? tx = null)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO workspace_data(area,movie,name,stamp,doc) VALUES($a,$m,$n,$s,$d)
            ON CONFLICT(area,movie,name) DO UPDATE SET stamp=excluded.stamp, doc=excluded.doc
            """;
        cmd.Parameters.AddWithValue("$a", area);
        cmd.Parameters.AddWithValue("$m", movie);
        cmd.Parameters.AddWithValue("$n", name);
        cmd.Parameters.AddWithValue("$s", DateTime.UtcNow.Ticks);
        cmd.Parameters.AddWithValue("$d", JsonSerializer.Serialize(value));
        cmd.ExecuteNonQuery();
    }

    internal void DeleteLocal(string area, string? movie = null, string? name = null, SqliteTransaction? tx = null)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            DELETE FROM workspace_data WHERE area=$a AND ($m IS NULL OR movie=$m)
              AND ($n IS NULL OR name=$n)
            """;
        cmd.Parameters.AddWithValue("$a", area);
        cmd.Parameters.AddWithValue("$m", (object?)movie ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$n", (object?)name ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    internal TranslationTerm[] TermsFor(Movie? movie)
    {
        if (movie == null) return [.. Settings.TranslationTerms];
        // Explicit per-film choices win, then the primary cast in credit order.
        var terms = new List<TranslationTerm>(Local<TranslationTerm[]>("film-terms", movie.Key) ?? []);
        foreach (var line in movie.ActorLines())
        {
            foreach (var key in line.Sources.Select(s => s.Key).Prepend(line.Key).Distinct())
                terms.AddRange(Local<TranslationTerm[]>("actor-terms", "", key) ?? []);
        }
        terms.AddRange(Settings.TranslationTerms);
        return terms.DistinctBy(t => t.Source.Normalize(System.Text.NormalizationForm.FormKC)).Take(TranslationTerms.Limit).ToArray();
    }

    internal TranslationProfile Profile()
    {
        var style = Local<TranslationStyle>("style") ?? new();
        return new(style, style.Learn ? Local<SelectionHistory>("learning") ?? new() : new());
    }
}

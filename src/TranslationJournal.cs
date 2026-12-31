using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text.Json;

namespace MoaPlay;

internal sealed record ResumePoint(string Key, string Lease, int Done, int Total);

public sealed partial class Library
{
    // The batch request and its progress live in the same WAL as the library.
    // They are deliberately absent from CollectionArchive and portable settings.
    void InitTranslationJournal() => Run("""
        CREATE TABLE IF NOT EXISTS caption_progress(
          k TEXT PRIMARY KEY, lease TEXT NOT NULL, signature TEXT NOT NULL,
          done INTEGER NOT NULL, total INTEGER NOT NULL, flags INTEGER NOT NULL);
        CREATE TABLE IF NOT EXISTS caption_blocks(
          k TEXT NOT NULL, start INTEGER NOT NULL, doc TEXT NOT NULL, PRIMARY KEY(k,start));
        CREATE TRIGGER IF NOT EXISTS drop_caption_blocks AFTER DELETE ON caption_progress
          BEGIN DELETE FROM caption_blocks WHERE k=old.k; END;
        CREATE TRIGGER IF NOT EXISTS drop_caption_queue AFTER DELETE ON items
          BEGIN DELETE FROM caption_progress WHERE k=old.k;
                DELETE FROM preferences WHERE k='batch:'||old.k; END;
        DELETE FROM caption_progress WHERE NOT EXISTS
          (SELECT 1 FROM preferences WHERE preferences.k='batch:'||caption_progress.k);
        """);

    internal void DropProgress(string key, SqliteTransaction? tx = null)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "DELETE FROM caption_progress WHERE k=$k; DELETE FROM speech_progress WHERE k=$k";
        cmd.Parameters.AddWithValue("$k", key);
        cmd.ExecuteNonQuery();
    }

    internal void PruneProgress() => Run("""
        DELETE FROM caption_progress WHERE NOT EXISTS
          (SELECT 1 FROM preferences WHERE preferences.k='batch:'||caption_progress.k);
        DELETE FROM speech_progress WHERE NOT EXISTS
          (SELECT 1 FROM preferences WHERE preferences.k='batch:'||speech_progress.k);
        """);

    internal (int Done, int Total) SavedLines(string key)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT done,total FROM caption_progress WHERE k=$k";
        cmd.Parameters.AddWithValue("$k", key);
        using var r = cmd.ExecuteReader();
        return r.Read() ? (r.GetInt32(0), r.GetInt32(1)) : (0, 0);
    }

    internal ResumePoint BeginTranslation(string key, string signature, int total)
    {
        string lease = Guid.NewGuid().ToString("N");
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.Parameters.AddWithValue("$k", key);
        cmd.Parameters.AddWithValue("$id", lease);
        cmd.Parameters.AddWithValue("$sig", signature);
        cmd.Parameters.AddWithValue("$n", total);
        cmd.CommandText = """
            DELETE FROM caption_progress WHERE k=$k AND (signature<>$sig OR total<>$n OR done<0 OR done>total);
            INSERT INTO caption_progress(k,lease,signature,done,total,flags) VALUES($k,$id,$sig,0,$n,0)
              ON CONFLICT(k) DO UPDATE SET lease=excluded.lease;
            SELECT done FROM caption_progress WHERE k=$k;
            """;
        int done = Convert.ToInt32(cmd.ExecuteScalar());
        tx.Commit();
        return new(key, lease, done, total);
    }
}

// Only the inference process that holds the current lease can append rows.
// A GPU -> CPU fallback reopens the journal, including any newer commits.
internal sealed class TranslationJournal : IDisposable
{
    internal const int Block = 50;
    readonly SqliteConnection db = new(Paths.ConnectionString(Paths.Db, 6));
    readonly ResumePoint point;
    internal int Done { get; private set; }
    internal int Flags { get; private set; }
    internal List<Cue> Prefix { get; } = [];

    internal static string Signature(SpeechJob job)
    {
        var mode = job.Translation;
        var model = CaptionModels.Linked(mode) ? CaptionLink.Inspect(mode, job.LinkedFile!) : null;
        var info = new FileInfo(model?.FileName ?? CaptionModels.Translator(mode).Local);
        var input = new
        {
            Format = 1, job.Language, mode, job.ContextRadius, model,
            Size = info.Exists ? info.Length : 0L, Stamp = info.Exists ? info.LastWriteTimeUtc.Ticks : 0L,
            Lines = job.TranslateLines!.Select(c => new { c.StartLabel, c.EndLabel, Text = c.Text.ReplaceLineEndings("\n") })
        };
        using var hash = SHA256.Create();
        using (var sink = new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write))
            JsonSerializer.Serialize(sink, input);
        var value = Convert.ToHexString(hash.Hash!);
        return job.Style is { Default: false } s ? $"{value}:{s.Tone}:{s.Wording}" : value;
    }

    internal TranslationJournal(ResumePoint point, IReadOnlyList<Cue> source)
    {
        this.point = point;
        try
        {
            if (point.Total != source.Count || !Guid.TryParseExact(point.Key, "N", out _) ||
                !Guid.TryParseExact(point.Lease, "N", out _)) throw Invalid();
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.Parameters.AddWithValue("$k", point.Key);
            cmd.Parameters.AddWithValue("$id", point.Lease);
            cmd.CommandText = "SELECT done,flags,total FROM caption_progress WHERE k=$k AND lease=$id";
            using (var reader = cmd.ExecuteReader())
            {
                if (!reader.Read() || reader.GetInt32(2) != point.Total) throw Invalid();
                Done = reader.GetInt32(0);
                Flags = reader.GetInt32(1);
            }
            if (Done < 0 || Done > point.Total || Flags < 0 || Flags > Done) throw Invalid();
            cmd.CommandText = "SELECT start,doc FROM caption_blocks WHERE k=$k ORDER BY start";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                if (r.GetInt32(0) != Prefix.Count) throw Invalid();
                var lines = JsonSerializer.Deserialize<string[]>(r.GetString(1));
                if (lines is not { Length: > 0 and <= Block } || lines.Length + Prefix.Count > Done ||
                    lines.Any(string.IsNullOrWhiteSpace)) throw Invalid();
                foreach (var text in lines) Prefix.Add(source[Prefix.Count] with { Text = text });
            }
            if (Prefix.Count != Done) throw Invalid();
        }
        catch { db.Dispose(); throw; }
    }

    static InvalidDataException Invalid() => new("저장 지점을 읽을 수 없습니다. 작업을 중지하고 새로 등록하세요.");

    internal void Save(IReadOnlyList<Cue> rows, int flags)
    {
        if (rows.Count == Done || rows.Count - Done < Block && rows.Count < point.Total) return;
        if (rows.Count <= Done || rows.Count > point.Total || rows.Count - Done > Block) throw Invalid();
        string[] lines = new string[rows.Count - Done];
        for (int i = 0; i < lines.Length; i++) lines[i] = rows[Done + i].Text;
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.Parameters.AddWithValue("$k", point.Key);
        cmd.Parameters.AddWithValue("$id", point.Lease);
        cmd.Parameters.AddWithValue("$start", Done);
        cmd.Parameters.AddWithValue("$end", rows.Count);
        cmd.Parameters.AddWithValue("$flags", flags);
        cmd.CommandText = "UPDATE caption_progress SET done=$end,flags=$flags WHERE k=$k AND lease=$id AND done=$start";
        if (cmd.ExecuteNonQuery() != 1) throw Invalid();
        cmd.CommandText = "INSERT INTO caption_blocks(k,start,doc) VALUES($k,$start,$doc)";
        cmd.Parameters.AddWithValue("$doc", JsonSerializer.Serialize(lines));
        cmd.ExecuteNonQuery();
        tx.Commit();
        Done = rows.Count;
        Flags = flags;
    }

    public void Dispose() => db.Dispose();
}

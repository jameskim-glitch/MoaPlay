using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace MoaPlay;

// A boundary is the first *unconsumed* sample in the 16 kHz stream. Save
// raw cues before CaptionTiming.Finish so a restart cannot re-time them twice.
internal sealed record SpeechPoint(string Key, string Lease, string Signature);

public sealed partial class Library
{
    void InitSpeechJournal() => Run("""
        CREATE TABLE IF NOT EXISTS speech_progress(
            k TEXT PRIMARY KEY, lease TEXT NOT NULL, signature TEXT NOT NULL, samples INTEGER NOT NULL);
        CREATE TABLE IF NOT EXISTS speech_blocks(
            k TEXT NOT NULL, at INTEGER NOT NULL, last INTEGER NOT NULL, cues TEXT NOT NULL, PRIMARY KEY(k,at));
        CREATE TRIGGER IF NOT EXISTS drop_speech_blocks AFTER DELETE ON speech_progress
            BEGIN DELETE FROM speech_blocks WHERE k=old.k; END;
        CREATE TRIGGER IF NOT EXISTS drop_speech_item AFTER DELETE ON items
            BEGIN DELETE FROM speech_progress WHERE k=old.k; END;
        DELETE FROM speech_progress WHERE NOT EXISTS
          (SELECT 1 FROM preferences WHERE preferences.k='batch:'||speech_progress.k);
        """);

    internal double SavedAudio(string key)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT samples FROM speech_progress WHERE k=$k";
        cmd.Parameters.AddWithValue("$k", key);
        return Convert.ToInt64(cmd.ExecuteScalar()) / 16000d;
    }

    internal SpeechPoint BeginSpeech(string key, SpeechJob job)
    {
        var point = new SpeechPoint(key, Guid.NewGuid().ToString("N"), SpeechJournal.Signature(job));
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            DELETE FROM speech_progress WHERE k=$k AND signature<>$s;
            INSERT INTO speech_progress(k,lease,signature,samples) VALUES($k,$l,$s,0)
            ON CONFLICT(k) DO UPDATE SET lease=excluded.lease;
            """;
        cmd.Parameters.AddWithValue("$k", key);
        cmd.Parameters.AddWithValue("$s", point.Signature);
        cmd.Parameters.AddWithValue("$l", point.Lease);
        cmd.ExecuteNonQuery();
        tx.Commit();
        return point;
    }
}

internal sealed class SpeechJournal : IDisposable
{
    readonly SqliteConnection db = new(Paths.ConnectionString(Paths.Db, 6));
    readonly SpeechPoint point;
    internal long Samples { get; private set; }
    internal List<Cue> Prefix { get; } = [];
    int written;

    internal static string Signature(SpeechJob job)
    {
        static object FileKey(string path)
        {
            var f = new FileInfo(path);
            return new { f.FullName, Size = f.Exists ? f.Length : -1, Stamp = f.LastWriteTimeUtc.Ticks };
        }
        var key = new
        {
            Version = 1, Media = FileKey(job.FilePath), job.Language, job.Recognition, job.Audio,
            job.Detect, job.Length, job.Offset, job.Enhance,
            Model = FileKey(job.Recognition == RecognitionMode.Large ? CaptionModels.Large.Local : Paths.Whisper),
            Vad = job.Detect ? FileKey(Paths.Vad) : null
        };
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(key)));
    }

    static InvalidDataException Invalid() => new("음성 저장 지점이 달라졌습니다. 영상을 다시 선택해 시작해 주세요.");
    internal SpeechJournal(SpeechPoint point, SpeechJob job)
    {
        this.point = point;
        if (point.Signature != Signature(job)) throw Invalid();
        try
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT samples FROM speech_progress WHERE k=$k AND lease=$l AND signature=$s";
            cmd.Parameters.AddWithValue("$k", point.Key);
            cmd.Parameters.AddWithValue("$l", point.Lease);
            cmd.Parameters.AddWithValue("$s", point.Signature);
            if (cmd.ExecuteScalar() is not long total || total < 0) throw Invalid();
            cmd.CommandText = "SELECT at,last,cues FROM speech_blocks WHERE k=$k ORDER BY at";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                long end = r.GetInt64(1);
                if (r.GetInt64(0) != Samples || end <= Samples || end - Samples > 92L * 16000 || end > total)
                    throw Invalid();
                var rows = JsonSerializer.Deserialize<Cue[]>(r.GetString(2)) ?? throw Invalid();
                foreach (var c in rows)
                {
                    if (c == null || !double.IsFinite(c.Start + c.End) || c.Text == null ||
                        c.Start < job.Offset + Samples / 16000d - .01 || c.End > job.Offset + end / 16000d + .01 ||
                        c.Start >= c.End || Prefix.Count > 0 && c.Start < Prefix[^1].End - .001) throw Invalid();
                    Prefix.Add(c);
                }
                Samples = end;
            }
            if (Samples != total) throw Invalid();
            written = Prefix.Count;
        }
        catch { db.Dispose(); throw; }
    }

    internal void Save(long end, List<Cue> rows)
    {
        if (end <= Samples || end - Samples > 92L * 16000 || rows.Count < written) throw Invalid();
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "UPDATE speech_progress SET samples=$b WHERE k=$k AND samples=$a AND lease=$l";
        cmd.Parameters.AddWithValue("$k", point.Key);
        cmd.Parameters.AddWithValue("$l", point.Lease);
        cmd.Parameters.AddWithValue("$a", Samples);
        cmd.Parameters.AddWithValue("$b", end);
        if (cmd.ExecuteNonQuery() != 1) throw Invalid();
        cmd.CommandText = "INSERT INTO speech_blocks(k,at,last,cues) VALUES($k,$a,$b,$c)";
        cmd.Parameters.AddWithValue("$c", JsonSerializer.Serialize(rows.GetRange(written, rows.Count - written)));
        cmd.ExecuteNonQuery();
        tx.Commit();
        Samples = end;
        written = rows.Count;
    }
    public void Dispose() => db.Dispose();
}

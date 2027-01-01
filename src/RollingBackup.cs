using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace MoaPlay;

internal sealed record BackupPolicy(bool Enabled = false, int Interval = 1, int Keep = 5, int Days = 30, string Folder = "")
{
    public int Megabytes { get; init; }
    internal string DirectoryPath => Folder == "" ? Path.Combine(Paths.Root, "Backups") : Folder;
    internal void Validate()
    {
        if (Megabytes is < 0 or > 1000000) throw new InvalidDataException("용량은 0~1,000,000MB 사이에서 입력하세요.");
        if (Interval is < 1 or > 365 || Keep is < 1 or > 100 || Days is < 1 or > 3650)
            throw new InvalidDataException("주기 1~365일, 개수 1~100개, 보관 기간 1~3,650일 안에서 입력하세요.");
        string directory = SafeRemoval.Normalize(DirectoryPath);
        if (Folder != "" && !Directory.Exists(directory))
            throw new IOException("백업 폴더가 연결되어 있는지 확인하세요.");
        string root = Path.TrimEndingDirectorySeparator(Paths.Root);
        if (directory.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase) &&
            !directory.Equals(Path.Combine(root, "Backups"), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("데이터 폴더에서는 기본 Backups 폴더를 사용하세요.");
        if (Directory.Exists(directory)) SafeRemoval.CheckParents(Path.Combine(directory, "backup.zip"));
    }
}

internal sealed record BackupRun(DateTime At, BackupFile File);
internal sealed record BackupResult(BackupRun Created, List<BackupRun> Retained, List<string> Removed, int Protected);

internal static class RollingBackup
{
    // A read-only snapshot with a short, deferred read transaction. Large
    // images and captions are copied after releasing the transaction.
    static (CollectionArchive Data, Dictionary<string, string> Digests) Snapshot(CancellationToken token)
    {
        using var db = new SqliteConnection(Paths.ConnectionString(Paths.Db, 8));
        db.Open();
        using var tx = db.BeginTransaction(deferred: true);
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        T Read<T>(string key) where T : new()
        {
            cmd.CommandText = "SELECT doc FROM preferences WHERE k=$k";
            cmd.Parameters.Clear();
            cmd.Parameters.AddWithValue("$k", key);
            return cmd.ExecuteScalar() is string text ? JsonSerializer.Deserialize<T>(text) ?? new T() : new T();
        }
        var settings = Read<Preferences>("main");
        var people = Read<ActorBook>("actors");
        cmd.Parameters.Clear();
        cmd.CommandText = "SELECT doc FROM items";
        List<Movie> movies = [];
        using (var reader = cmd.ExecuteReader())
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                movies.Add(JsonSerializer.Deserialize<Movie>(reader.GetString(0)) ?? throw new InvalidDataException());
            }
        cmd.CommandText = "SELECT name,digest FROM caption_copies";
        Dictionary<string, string> digests = new(StringComparer.OrdinalIgnoreCase);
        using (var reader = cmd.ExecuteReader())
            while (reader.Read()) digests[reader.GetString(0)] = reader.GetString(1);
        tx.Commit();
        return (new CollectionArchive(1, movies, settings, Paths.Captions) { People = people }, digests);
    }

    internal static BackupResult Save(BackupPolicy policy, BackupRun[] prior, CancellationToken token)
    {
        policy.Validate();
        var (data, digests) = Snapshot(token);
        token.ThrowIfCancellationRequested();
        string folder = SafeRemoval.Normalize(policy.DirectoryPath);
        if (policy.Folder == "") Directory.CreateDirectory(folder);
        string target = Path.Combine(folder, $"MoaPlay-auto-{DateTime.Now:yyyyMMdd-HHmmssfff}-{Guid.NewGuid():N}.zip");
        SafeRemoval.CheckParents(target);
        Archive.SaveContents(data, digests, target, token);
        // Never expire a prior backup until a verified replacement exists.
        var fresh = new BackupRun(DateTime.UtcNow, BackupFile.Inspect(target));
        var retained = new List<BackupRun> { fresh };
        List<string> removed = [];
        int protectedCount = 0;
        long retainedBytes = fresh.File.Bytes;
        long budget = policy.Megabytes == 0 ? long.MaxValue : (long)policy.Megabytes << 20;
        foreach (var entry in prior.OrderByDescending(p => p.At))
        {
            var file = entry.File;
            string path = file.PathName;
            if (!string.Equals(Path.GetDirectoryName(path), folder, StringComparison.OrdinalIgnoreCase) ||
                !Path.GetFileName(path).StartsWith("MoaPlay-auto-", StringComparison.Ordinal) ||
                path.Equals(target, StringComparison.OrdinalIgnoreCase) || token.IsCancellationRequested)
            { retained.Add(entry); continue; }
            if (!File.Exists(path)) { removed.Add(path); continue; }
            if (retained.Count(x => string.Equals(Path.GetDirectoryName(x.File.PathName), folder,
                StringComparison.OrdinalIgnoreCase)) < policy.Keep && fresh.At - entry.At <= TimeSpan.FromDays(policy.Days) &&
                retainedBytes + file.Bytes <= budget)
            { retained.Add(entry); retainedBytes += file.Bytes; continue; }
            try
            {
                var snapshot = BackupFile.Inspect(path, token);
                if (snapshot != file) throw new IOException("기존 백업이 변경됐습니다.");
                using var handle = new SafeRemoval(new(path, DataKind.Backup, file.Bytes, file.Modified, Digest: file.Digest),
                    SafeRemoval.ValidateRoot());
                handle.DeleteNow();
                removed.Add(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or
                JsonException or OperationCanceledException or NotSupportedException)
            { retained.Add(entry); protectedCount++; }
        }
        return new(fresh, retained, removed, protectedCount);
    }
}

public sealed partial class Library
{
    internal void CommitBackup(BackupResult result)
    {
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        var file = result.Created.File;
        cmd.CommandText = "INSERT OR REPLACE INTO backup_exports(path,bytes,stamp,digest) VALUES($p,$b,$s,$d)";
        var path = cmd.Parameters.AddWithValue("$p", file.PathName);
        cmd.Parameters.AddWithValue("$b", file.Bytes);
        cmd.Parameters.AddWithValue("$s", file.Modified);
        cmd.Parameters.AddWithValue("$d", file.Digest);
        cmd.ExecuteNonQuery();
        cmd.CommandText = "DELETE FROM backup_exports WHERE path=$p";
        foreach (var old in result.Removed) { path.Value = old; cmd.ExecuteNonQuery(); }
        PutLocal("rolling-backups", result.Retained, tx: tx);
        tx.Commit();
    }

    internal BackupRun[] AutomaticBackups()
    {
        var known = KnownBackups().ToHashSet();
        return (Local<BackupRun[]>("rolling-backups") ?? []).Where(run => known.Contains(run.File)).ToArray();
    }
}

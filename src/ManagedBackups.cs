using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MoaPlay;

// Kept in the local database, separate from Preferences. Restoring someone else's
// archive must never register paths on this PC for deletion.
internal sealed record BackupFile(string PathName, long Bytes, long Modified, string Digest)
{
    internal static readonly Regex Automatic = new(
        @"\A(?:업데이트전-[0-9.]+|복원전)-[0-9]{8}-[0-9]{9}\.zip\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex Member = new(
        @"\A(?:covers/[0-9a-f]{64}\.jpg|titles/[0-9a-f]{32}\.[A-Za-z0-9_.-]{1,150}\.srt)\z",
        RegexOptions.CultureInvariant);

    internal static BackupFile Inspect(string file, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        var path = SafeRemoval.Normalize(file);
        if (!System.IO.Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("모아플레이 백업 ZIP을 선택하세요.");
        SafeRemoval.CheckParents(path);
        var info = new FileInfo(path);
        if ((info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new IOException("바로가기나 연결된 파일은 백업으로 등록할 수 없습니다.");
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using (var zip = new ZipArchive(input, ZipArchiveMode.Read, true))
        {
            // Validate the container without extracting or trusting paths in its JSON.
            var entry = zip.GetEntry("MoaPlay.json");
            if (entry == null || entry.Length is < 20 or > 268435456 ||
                zip.Entries.Any(e => e != entry && !Member.IsMatch(e.FullName)))
                throw new InvalidDataException("모아플레이에서 만든 백업만 선택할 수 있습니다.");
            using var json = entry.Open();
            using var doc = JsonDocument.Parse(json);
            var data = doc.RootElement;
            if (data.ValueKind != JsonValueKind.Object ||
                !data.TryGetProperty("Version", out var version) || version.ValueKind != JsonValueKind.Number ||
                !version.TryGetInt32(out var number) || number != 1 ||
                !data.TryGetProperty("Movies", out var items) || items.ValueKind != JsonValueKind.Array ||
                !data.TryGetProperty("Settings", out var prefs) || prefs.ValueKind != JsonValueKind.Object ||
                !prefs.TryGetProperty("Folders", out var folders) || folders.ValueKind != JsonValueKind.Array ||
                !data.TryGetProperty("CaptionsRoot", out var captions) || captions.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(captions.GetString()))
                throw new InvalidDataException("모아플레이 백업 형식을 확인할 수 없습니다.");
        }
        return new(path, input.Length, info.LastWriteTimeUtc.Ticks, SafeRemoval.Digest(input.SafeFileHandle, cancel));
    }
}

public sealed partial class Library
{
    internal void RememberBackup(string path)
    {
        var backup = BackupFile.Inspect(path);
        Run("INSERT OR REPLACE INTO backup_exports(path,bytes,stamp,digest) VALUES($p,$b,$s,$d)",
            ("$p", backup.PathName), ("$b", backup.Bytes), ("$s", backup.Modified), ("$d", backup.Digest));
    }

    internal List<BackupFile> KnownBackups()
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT path,bytes,stamp,digest FROM backup_exports ORDER BY stamp DESC";
        using var records = cmd.ExecuteReader();
        var files = new List<BackupFile>();
        while (records.Read())
            files.Add(new(records.GetString(0), records.GetInt64(1), records.GetInt64(2), records.GetString(3)));
        return files;
    }

    internal void ForgetBackups(IEnumerable<string> paths)
    {
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "DELETE FROM backup_exports WHERE path=$p";
        var p = cmd.Parameters.Add("$p", Microsoft.Data.Sqlite.SqliteType.Text);
        foreach (var path in paths)
        {
            p.Value = path;
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    internal void RemoveCatalog()
    {
        var clean = Items.Select(movie =>
        {
            var copy = movie.Copy();
            copy.DropInfo();
            return copy;
        }).ToList();
        // User-entered bios, photos, links, name corrections and local tags survive.
        var keep = new ActorBook
        {
            Edits = Book.Edits,
            Links = Book.Links,
            SavedNames = Book.SavedNames.ToDictionary(p => p.Key, p => p.Value with { Picture = "" })
        };
        var pref = Settings.Snapshot();
        pref.Wishes = [];
        pref.Followed = [];
        Restore(new CollectionArchive(1, clean, pref, Paths.Captions) { People = keep }, preserveExclusions: true);
    }

    internal void EmptyLibrary()
    {
        var prefs = JsonSerializer.Deserialize<Preferences>(JsonSerializer.Serialize(Settings))!;
        prefs.Folders = [];
        prefs.SmartLists = [];
        prefs.FilingRules = [];
        prefs.Shelves = [];
        prefs.TitleGroups = [];
        prefs.Wishes = [];
        prefs.Followed = [];
        prefs.PinnedFolders = [];
        prefs.Tags = new();
        Restore(new CollectionArchive(1, [], prefs, Paths.Captions));
    }

    internal void SuspendForRemoval()
    {
        using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)";
            if (Convert.ToInt32(cmd.ExecuteScalar()) != 0)
                throw new IOException("다른 작업이 보관함을 사용 중입니다. 작업을 마친 뒤 다시 시도하세요.");
        }
        db.Close();
        CoverCache.Clear();
    }

    internal void ResumeAfterFailure()
    {
        db.Open();
        Run("PRAGMA journal_mode=WAL; PRAGMA synchronous=FULL; PRAGMA busy_timeout=5000;");
    }
}

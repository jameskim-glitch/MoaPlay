using Microsoft.Data.Sqlite;

namespace MoaPlay;

public sealed partial class Library
{
    // Only locally created copies are disposable. An imported backup is never
    // allowed to declare ownership of an arbitrary track by naming it in JSON.
    internal static bool CopyPath(string path) =>
        string.Equals(Path.GetDirectoryName(path), Paths.Captions, StringComparison.OrdinalIgnoreCase) &&
        DataInventory.Copy.IsMatch(Path.GetFileName(path));

    internal static string CaptionDigest(string path, CancellationToken cancel = default)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return SafeRemoval.Digest(input.SafeFileHandle, cancel);
    }

    internal void RegisterCopy(string path, SqliteTransaction? tx = null)
    {
        if (!CopyPath(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("앱에서 만든 자막 사본의 위치를 확인하세요.");
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT OR REPLACE INTO caption_copies(name,digest) VALUES($n,$d)";
        cmd.Parameters.AddWithValue("$n", Path.GetFileName(path));
        cmd.Parameters.AddWithValue("$d", CaptionDigest(path));
        cmd.ExecuteNonQuery();
    }

    internal string SaveCaptionCopy(Movie movie, IEnumerable<Cue> lines, string label)
    {
        var copy = Subs.SaveCopy(movie, lines, label);
        RegisterCopy(copy);
        return copy;
    }

    internal Dictionary<string, string> CaptionCopies()
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT name,digest FROM caption_copies";
        using var reader = cmd.ExecuteReader();
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read()) files[reader.GetString(0)] = reader.GetString(1);
        return files;
    }

    internal void ForgetCopies(IEnumerable<string> paths, SqliteTransaction? transaction = null)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "DELETE FROM caption_copies WHERE name=$n";
        var name = cmd.Parameters.Add("$n", SqliteType.Text);
        foreach (string path in paths)
        {
            name.Value = Path.GetFileName(path);
            cmd.ExecuteNonQuery();
        }
    }

    internal static IEnumerable<string> ExternalCopies(Movie movie) =>
        movie.Tracks.Where(t => t.Label.StartsWith("외부 자막", StringComparison.Ordinal) && CopyPath(t.File))
            .Select(t => t.File);

    // Versions through 1.5 stored copies under random, app-specific names.
    // Import that namespace once when upgrading an existing database. A clean
    // install (including a restart after erasure) does not adopt leftover files.
    void UpgradeCopies()
    {
        var ignore = Items.SelectMany(ExternalCopies).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var folder = new DirectoryInfo(Paths.Captions);
        if ((folder.Attributes & FileAttributes.ReparsePoint) != 0) return;
        using var tx = db.BeginTransaction();
        foreach (var file in folder.EnumerateFiles("*.srt"))
        {
            if (!DataInventory.Copy.IsMatch(file.Name) || ignore.Contains(file.FullName) ||
                (file.Attributes & FileAttributes.ReparsePoint) != 0) continue;
            try
            {
                // For orphan files also require the SRT header used by Subs.Export.
                using var stream = file.OpenRead();
                byte[] header = new byte[6];
                if (stream.ReadAtLeast(header, header.Length, false) != header.Length ||
                    !header.AsSpan().SequenceEqual("\uFEFF1\r\n"u8)) continue;
                RegisterCopy(file.FullName, tx);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Locked or inaccessible files stay protected.
            }
        }
        tx.Commit();
    }
}

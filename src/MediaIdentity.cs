using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace MoaPlay;

public sealed partial class Movie
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FileSample { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DetachedFrom { get; set; }
    [JsonIgnore] internal string LastPath => DetachedFrom ?? FilePath;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool NeedsFileCheck { get; set; }
}

internal static class MediaIdentity
{
    const int Block = 32768;
    // A sample is only evidence for a link suggestion. The duplicate checker
    // still uses every byte before it calls two files identical.
    internal static string? Sample(string path, long size, long stamp)
    {
        if (size <= 0) return null;
        try
        {
            using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
                1, FileOptions.RandomAccess);
            if (s.Length != size || File.GetLastWriteTimeUtc(path).Ticks != stamp) return null;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            hash.AppendData(BitConverter.GetBytes(size));
            Span<byte> data = stackalloc byte[Block];
            for (int i = 0; i < 4; ++i)
            {
                long offset = size <= 4L * Block ? i * Block : (size - Block) / 3 * i;
                if (i == 3 && size > 4L * Block) offset = size - Block;
                if (offset >= size) break;
                s.Position = offset;
                var part = data[..(int)Math.Min(Block, size - offset)];
                s.ReadExactly(part);
                hash.AppendData(part);
            }
            if (s.Length != size || File.GetLastWriteTimeUtc(path).Ticks != stamp) return null;
            return Convert.ToHexStringLower(hash.GetHashAndReset());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }
    internal static bool Changed(Movie m, Movie file)
    {
        if (m.NeedsFileCheck) return true;
        if (m.Size > 0 && file.Size > 0 && m.Size != file.Size) return true;
        if (m.FileSample != null && file.FileSample != null) return m.FileSample != file.FileSample;
        // A 1.15 library has no samples until its first scan. A different
        // timestamp at an otherwise identical path must be confirmed once.
        return m.Stamp > 0 && file.Stamp > 0 && m.Stamp != file.Stamp;
    }
    // Read old library samples lazily. A different size or timestamp with no
    // prior sample is never accepted as evidence of the same file.
    internal static bool Replaced(Movie movie, bool forCard, out string? sample)
    {
        sample = null;
        if (movie.NeedsFileCheck || movie.DetachedFrom != null) return true;
        if (movie.Size <= 0 || movie.Stamp <= 0) return false;
        try
        {
            var f = new FileInfo(movie.FilePath);
            if (!f.Exists) return false;
            if (f.Length != movie.Size) return true;
            if (f.LastWriteTimeUtc.Ticks == movie.Stamp)
            {
                if (forCard)
                {
                    if (movie.FileSample == null) sample = Sample(f.FullName, movie.Size, movie.Stamp);
                    return false;
                }
                // A copy tool can preserve both the length and the timestamp.
                // Recheck just the film about to play, even when monitoring is off.
                return movie.FileSample is { } previous &&
                    Sample(f.FullName, movie.Size, movie.Stamp) is { } now && previous != now;
            }
            return movie.FileSample == null || Sample(f.FullName, f.Length, f.LastWriteTimeUtc.Ticks) != movie.FileSample;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }
    internal static bool Unchanged(Movie m)
    {
        try
        {
            var f = new FileInfo(m.FilePath);
            return f.Exists && f.Length == m.Size && f.LastWriteTimeUtc.Ticks == m.Stamp &&
                m.FileSample != null && Sample(f.FullName, f.Length, m.Stamp) == m.FileSample;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}

using System.Windows.Media.Imaging;
namespace MoaPlay;

// Covers and in-memory video frames share one budget. Check the actual backing
// file on every hit. A frame is keyed by video path and exact bookmark time.
internal static class CoverCache
{
    const long Limit = 48L * 1024 * 1024;
    const int MaxCount = 96;
    sealed record Entry(string Path, long Stamp, long Size, BitmapSource Image, long Bytes);
    static readonly Dictionary<string, LinkedListNode<Entry>> index = new(StringComparer.OrdinalIgnoreCase);
    static readonly LinkedList<Entry> recent = [];
    static readonly object gate = new();
    static long bytes;
    static void Drop(LinkedListNode<Entry> node)
    {
        bytes -= node.Value.Bytes;
        recent.Remove(node);
        index.Remove(node.Value.Path);
    }
    internal static void Remove(string key)
    {
        lock (gate)
            if (index.TryGetValue(key, out var node))
                Drop(node);
    }
    internal static void Clear()
    {
        lock (gate)
        {
            recent.Clear();
            index.Clear();
            bytes = 0;
        }
    }
    static string Key(FileInfo file, long? frameMs) =>
        frameMs is long t ? t.ToString(CultureInfo.InvariantCulture) + "|" + file.FullName : file.FullName;
    internal static BitmapSource? Get(FileInfo file, long? frameMs = null)
    {
        lock (gate)
        {
            if (!index.TryGetValue(Key(file, frameMs), out var node))
                return null;
            if (!file.Exists || node.Value.Stamp != file.LastWriteTimeUtc.Ticks || node.Value.Size != file.Length)
            {
                Drop(node);
                return null;
            }
            recent.Remove(node);
            recent.AddFirst(node);
            return node.Value.Image;
        }
    }
    internal static void Remember(FileInfo file, BitmapSource image, long? frameMs = null)
    {
        long size = (long)image.PixelWidth * image.PixelHeight * Math.Max(4, (image.Format.BitsPerPixel + 7) / 8);
        if (!file.Exists || !image.IsFrozen || size <= 0 || size > Limit / 2)
            return;
        var entry = new Entry(Key(file, frameMs), file.LastWriteTimeUtc.Ticks, file.Length, image, size);
        lock (gate)
        {
            if (index.TryGetValue(entry.Path, out var old))
                Drop(old);
            while ((bytes + size > Limit || index.Count >= MaxCount) && recent.Last != null)
                Drop(recent.Last);
            index[entry.Path] = recent.AddFirst(entry);
            bytes += size;
        }
    }
#if AUDIT
    internal static (int Count, long Bytes) Usage
    {
        get
        {
            lock (gate)
                return (index.Count, bytes);
        }
    }
#endif
}

using System.Windows.Media.Imaging;

namespace MoaPlay;

public static partial class Media
{
    // A saved point and several A–B ranges can start on the same frame.
    // Single-flight by time and file, sharing the existing decoder limit.
    static readonly SemaphoreSlim[] frameGates = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();
    internal readonly record struct SceneResult(BitmapSource? Image, bool Missing);
    internal static async Task<SceneResult> LoadScene(string path, double start, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!double.IsFinite(start) || start < 0 || start >= 3600000)
            return default;
        long stamp = (long)Math.Round(start * 1000);
        var file = new FileInfo(path);
        if (!file.Exists)
            return new(null, true);
        if (CoverCache.Get(file, stamp) is { } cached)
            return new(cached, false);
        var gate = frameGates[HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(file.FullName), stamp) & 63];
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await slots.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                ct.ThrowIfCancellationRequested();
                file.Refresh();
                if (!file.Exists)
                    return new(null, true);
                if (CoverCache.Get(file, stamp) is { } hit)
                    return new(hit, false);
                var frame = await BookmarkStill(path, stamp, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                var now = new FileInfo(path);
                if (!now.Exists)
                    return new(null, true);
                if (now.Length != file.Length || now.LastWriteTimeUtc != file.LastWriteTimeUtc)
                    return default;
                // Keep bookmark frames in RAM. Never write them to the cover folder or backup.
                CoverCache.Remember(now, frame, stamp);
                return new(frame, false);
            }
            finally { slots.Release(); }
        }
        finally { gate.Release(); }
    }

    static async Task<BitmapSource> BookmarkStill(string path, long stamp, CancellationToken ct)
    {
        // Seeking straight to a point between two frames can show the *next*
        // scene at a cut. Take the final frame at or before the saved time.
        // Resize before reversing this short, input-limited window.
        const int width = 512;
        const string scale = "scale=512:288:force_original_aspect_ratio=decrease:force_divisible_by=2:flags=bicubic:reset_sar=1,pad=512:288:(ow-iw)/2:(oh-ih)/2,setsar=1";
        Task<BitmapSource> Pick(int window)
        {
            long first = Math.Max(0, stamp - window);
            double offset = (stamp - first) / 1000d;
            string end = (offset + .0005).ToString("0.0000", CultureInfo.InvariantCulture);
            return DecodeFrame(path, first / 1000d, width, $"select='lte(t,{end})',{scale},reverse", ct, offset + .125);
        }
        try { return await Pick(140).ConfigureAwait(false); }
        catch (InvalidDataException) when (!ct.IsCancellationRequested && stamp <= 140)
        {
            // The audio can precede the first video timestamp in a muxed file.
            return await Still(path, 0, width, ct, 288).ConfigureAwait(false);
        }
        catch (InvalidDataException) when (!ct.IsCancellationRequested && stamp > 140)
        {
            // Slideshows and very low frame-rate footage can have long gaps.
            return await Pick(1200).ConfigureAwait(false);
        }
    }
}

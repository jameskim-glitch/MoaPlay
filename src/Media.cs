using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows;

namespace MoaPlay;

public static partial class Media
{
    const int CacheSlots = 3;
    static readonly SemaphoreSlim slots = new(CacheSlots);
    // TearDownPage cancels all producers before this barrier. Await the actual
    // encoder writes too, including a thumbnail that was already being moved.
    internal static async Task WaitForThumbnails(CancellationToken cancel = default)
    {
        int held = 0;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            for (; held < CacheSlots; held++)
                await slots.WaitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            throw new IOException("썸네일 작업이 아직 끝나지 않았습니다.");
        }
        finally { if (held > 0) slots.Release(held); }
    }
    public static Process Launch(string tool, params string[] arguments)
    {
        var start = new ProcessStartInfo(tool)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Paths.Tools
        };
        foreach (var a in arguments)
            start.ArgumentList.Add(a);
        var p = Process.Start(start) ?? throw new IOException("미디어 도구를 시작할 수 없습니다.");
        p.BeginErrorReadLine();
        return p;
    }
    public static void Stop(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(true);
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }
    public static string Num(double x) => x.ToString("0.###", CultureInfo.InvariantCulture);
    public static async Task<(double Duration, int Width, int Height, bool Audio)> Probe(string path, CancellationToken ct, List<string>? audioTracks = null, List<SceneMark>? chapterList = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        string fields = "stream=codec_type,width,height,duration:stream_disposition=attached_pic:format=duration";
        if (chapterList != null) fields += ":chapter=start_time:chapter_tags=title";
        if (audioTracks != null) fields += ":stream_tags=language";
        using var child = Launch(Paths.Ffprobe, "-v", "error", "-protocol_whitelist", "file,pipe,crypto,data", "-show_entries", fields, "-of", "json", path);
        using var reg = timeout.Token.Register(() => Stop(child));
        string raw = await child.StandardOutput.ReadToEndAsync(timeout.Token);
        await child.WaitForExitAsync(timeout.Token);
        if (child.ExitCode != 0)
            throw new InvalidDataException("영상 정보를 읽지 못했습니다.");
        using var doc = JsonDocument.Parse(raw);
        double duration = 0;
        int w = 0, h = 0;
        bool audio = false;
        static double Parse(JsonElement el) => el.TryGetProperty("duration", out var d) && double.TryParse(d.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double n) && double.IsFinite(n) ? Math.Max(0, n) : 0;
        if (doc.RootElement.TryGetProperty("format", out var fmt))
            duration = Parse(fmt);
        if (doc.RootElement.TryGetProperty("streams", out var streams))
            foreach (var s in streams.EnumerateArray())
            {
                if (!s.TryGetProperty("codec_type", out var type))
                    continue;
                if (type.GetString() == "audio")
                {
                    audio = true;
                    audioTracks?.Add(s.TryGetProperty("tags", out var tags) && tags.TryGetProperty("language", out var lang)
                        ? lang.ToString() : "");
                }
                if (s.TryGetProperty("disposition", out var flags) && flags.TryGetProperty("attached_pic", out var art) && art.GetInt32() != 0)
                    continue;
                if (type.GetString() == "video" && w == 0)
                {
                    if (s.TryGetProperty("width", out var width))
                        w = width.GetInt32();
                    if (s.TryGetProperty("height", out var height))
                        h = height.GetInt32();
                    if (duration == 0)
                        duration = Parse(s);
                }
            }
        if (chapterList != null && doc.RootElement.TryGetProperty("chapters", out var sections))
            foreach (var row in sections.EnumerateArray().Take(10000))
            {
                if (!row.TryGetProperty("start_time", out var at) || !double.TryParse(at.ToString(), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out var t) || !double.IsFinite(t) || t < 0 || t >= 3600000) continue;
                string name = row.TryGetProperty("tags", out var info) && info.TryGetProperty("title", out var title)
                    ? SceneMark.Label(title.ToString()) : "";
                chapterList.Add(new(t, null, name == "" ? $"챕터 {chapterList.Count + 1}" : name));
            }
        return (duration, w, h, audio);
    }

    static BitmapSource Decode(Stream source, int maxWidth)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        image.DecodePixelWidth = maxWidth;
        image.StreamSource = source;
        image.EndInit();
        image.Freeze();
        return image;
    }
    static BitmapSource DecodeFile(string file, int maxWidth)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Decode(stream, maxWidth);
    }
    static void CacheImage(string file, BitmapSource img, CancellationToken ct)
    {
        string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var enc = new JpegBitmapEncoder { QualityLevel = 87 };
            enc.Frames.Add(BitmapFrame.Create(img));
            using (var stream = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                enc.Save(stream);
            ct.ThrowIfCancellationRequested();
            File.Move(temp, file, true);
            CoverCache.Remember(new FileInfo(file), img);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { }
        finally
        {
            try
            {
                if (File.Exists(temp))
                    File.Delete(temp);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
    public static async Task<BitmapSource> Still(string file, double at, int width, CancellationToken ct, int previewHeight = 0)
    {
        string scale = previewHeight > 0
            ? $"scale={width}:{previewHeight}:force_original_aspect_ratio=decrease:force_divisible_by=2:flags=fast_bilinear,pad={width}:{previewHeight}:(ow-iw)/2:(oh-ih)/2,setsar=1"
            : $"scale={width}:-2:flags=fast_bilinear";
        return await DecodeFrame(file, at, width, scale, ct).ConfigureAwait(false);
    }
    static async Task<BitmapSource> DecodeFrame(string file, double at, int width, string filter, CancellationToken ct, double? limit = null)
    {
        ct.ThrowIfCancellationRequested();
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timer.CancelAfter(TimeSpan.FromSeconds(16));
        string[] window = limit.HasValue ? ["-t", Num(limit.Value)] : [];
        using var child = Launch(Paths.Ffmpeg, ["-hide_banner", "-nostdin", "-loglevel", "error", "-threads", "2", "-filter_threads", "1", "-protocol_whitelist", "file,pipe,crypto,data", "-ss", Num(Math.Max(0, at)), .. window, "-i", file, "-map", "0:V:0", "-frames:v", "1", "-an", "-sn", "-vf", filter, "-q:v", "3", "-c:v", "mjpeg", "-f", "image2pipe", "pipe:1"]);
        using var reg = timer.Token.Register(() => Stop(child));
        using var memory = new MemoryStream();
        await child.StandardOutput.BaseStream.CopyToAsync(memory, timer.Token).ConfigureAwait(false);
        await child.WaitForExitAsync(timer.Token).ConfigureAwait(false);
        if (memory.Length == 0)
            throw new InvalidDataException("표시할 프레임이 없습니다.");
        memory.Position = 0;
        return Decode(memory, width);
    }

    public record Thumbnail(BitmapSource? Image, double Duration, int Width, int Height, bool Missing, string? Learned = null, bool Replaced = false);
    public static async Task<Thumbnail> LoadCard(Movie m, CancellationToken ct)
    {
        await slots.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var source = m.FilePath;
            bool exists = File.Exists(source);
            string? learned = null;
            if (exists && MediaIdentity.Replaced(m, true, out learned))
                return new(null, m.Duration, m.Width, m.Height, true, Replaced: true);
            (double duration, int width, int height, bool audio) info = (m.Duration, m.Width, m.Height, false);
            if (info.duration <= 0 && exists)
            {
                try
                {
                    info = await Probe(source, ct).ConfigureAwait(false);
                }
                catch (Exception) when (!ct.IsCancellationRequested) { }
            }
            ct.ThrowIfCancellationRequested();
            BitmapSource? img = null;
            var cacheFile = m.CacheFile;
            var disk = new FileInfo(cacheFile);
            if (disk.Exists)
                try
                {
                    img = CoverCache.Get(disk);
                    if (img == null)
                    {
                        img = DecodeFile(cacheFile, 640);
                        CoverCache.Remember(disk, img);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or FormatException or ArgumentException or System.Runtime.InteropServices.COMException)
                {
                    CoverCache.Remove(cacheFile);
                }
            if (img == null)
            {
                string selectedCover = m.DisplayCover;
                if (File.Exists(selectedCover))
                {
                    try
                    {
                        img = DecodeFile(selectedCover, 640);
                    }
                    catch { }
                }
                if (img == null && exists)
                {
                    string video = source;
                    double at = Math.Min(info.duration * .19, 300);
                    try
                    {
                        img = await Still(video, at, 640, ct).ConfigureAwait(false);
                    }
                    catch (Exception) when (!ct.IsCancellationRequested && at > 0) { img = await Still(video, 0, 640, ct).ConfigureAwait(false); }
                }
                if (img != null)
                    CacheImage(cacheFile, img, ct);
            }
            return new(img, info.duration, info.width, info.height, !exists, learned);
        }
        finally { slots.Release(); }
    }
    public const int W = 448, H = 252, Fps = 12;
    public static async Task Animate(string path, double at, Action<byte[]> onFrame, CancellationToken ct)
    {
        using var p = Launch(Paths.Ffmpeg, "-nostdin", "-v", "error", "-threads", "2", "-filter_threads", "1", "-protocol_whitelist", "file,pipe,crypto,data", "-ss", Num(at), "-i", path, "-t", "12", "-map", "0:V:0", "-an", "-sn", "-dn", "-vf", $"fps={Fps},scale={W}:{H}:force_original_aspect_ratio=increase:flags=fast_bilinear,crop={W}:{H},setsar=1", "-pix_fmt", "bgra", "-f", "rawvideo", "pipe:1");
        using var reg = ct.Register(() => Stop(p));
        try
        {
            var pixels = new byte[W * H * 4];
            var stream = p.StandardOutput.BaseStream;
            int n = 0;
            var timer = new Stopwatch();
            while (true)
            {
                try
                {
                    await stream.ReadExactlyAsync(pixels, ct);
                }
                catch (EndOfStreamException) { break; }
                if (n == 0)
                    timer.Start();
                double wait = n * 1000d / Fps - timer.Elapsed.TotalMilliseconds;
                if (wait > 0)
                    await Task.Delay((int)wait, ct);
                ct.ThrowIfCancellationRequested();
                onFrame(pixels);
                n++;
            }
            if (n == 0)
                throw new InvalidDataException("미리보기를 읽지 못했습니다.");
        }
        finally { Stop(p); }
    }
}


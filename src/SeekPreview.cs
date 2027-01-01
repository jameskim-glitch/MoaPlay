using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static MoaPlay.Ui;
namespace MoaPlay;

public partial class Viewer
{
    // Popup has its own surface above the player HWND. The decoder only receives
    // one seek at release; a preview never seeks the player or creates a file.
    readonly Dictionary<long, BitmapSource> frames = [];
    readonly LinkedList<long> frameOrder = new();
    readonly SemaphoreSlim previewSlot = new(1);
    CancellationTokenSource? requested;
    Popup? seekTip;
    internal Border? seekBubble;
    internal readonly Image thumbImage = new() { Width = 224, Height = 126, Stretch = Stretch.Uniform };
    internal readonly TextBlock hoverTime = Txt("", 13, White, true), hoverPercent = Txt("", 12, Green, true);
    bool frameErrorLogged;
    long frameKey = -1;
    double hoverX;
    const int FrameLimit = 64; // 224 x 126 x 4 x 64, below 7 MiB.
    int previewRate;
    long previousFrame = -1;
    string previewFile = "";
    double previewDuration;
#if AUDIT
    internal bool HasCachedFrame(long key) => frames.ContainsKey(key);
    internal int PreviewDecodes { get; private set; }
    internal long RequestedFrame => frameKey;
    internal long PresentedFrame { get; private set; } = -1;
#endif
    void EnsureSeekTip()
    {
        if (seekTip != null)
            return;
        var labels = GridOf("* a");
        labels.Put(hoverTime);
        labels.Put(hoverPercent, 1);
        labels.Height = 26;
        labels.Margin = new(7, 0, 7, 0);
        thumbImage.Visibility = Visibility.Collapsed;
        hoverScene.Height = 22;
        hoverScene.Margin = new(7, 0, 7, 0);
        hoverScene.ShowIf(false);
        var box = Col(thumbImage, labels, hoverScene);
        seekBubble = Box(box, "#141D25", 8, "#536372", 4);
        seekBubble.SetValue(TextElement.FontFamilyProperty, FontFamily);
        seekBubble.IsHitTestVisible = false;
        seekTip = new Popup
        {
            AllowsTransparency = true,
            StaysOpen = true,
            Focusable = false,
            IsHitTestVisible = false,
            PlacementTarget = timeline,
            Placement = PlacementMode.Relative,
            Child = seekBubble
        };
    }
    void PositionSeekTip()
    {
        if (seekTip == null || seekBubble == null || closed)
            return;
        bool show = thumbImage.Source != null;
        thumbImage.ShowIf(show);
        bool named = hoverScene.Text.Length > 0;
        hoverScene.ShowIf(named);
        double w = show || named ? 234 : 136, h = (show ? 162 : 36) + (named ? 22 : 0);
        seekBubble.Width = w;
        seekBubble.Height = h;
        seekTip.HorizontalOffset = Math.Clamp(hoverX - w * .5, 0, Math.Max(0, timeline.ActualWidth - w));
        seekTip.VerticalOffset = -h - 4;
        if (!TestQuiet && IsActive && timeline.IsVisible)
            seekTip.IsOpen = true;
    }
    void ShowSeekPreview(double x, double seconds)
    {
        if (closed || !TestQuiet && !IsActive || Movie.Duration <= 0)
            return;
        EnsureSeekTip();
        hoverX = x;
        var span = Locate(seconds);
        double local = span.Local(seconds);
        hoverTime.Text = zoomLevel > 0 || wheelTarget != null ? SceneMark.SceneTime(seconds) : Times.Clock(seconds);
        hoverScene.Text = (PartsMap != null ? $"{span.Number}부  ·  {SceneMark.SceneTime(local)}   " : "") + HoverName(seconds);
        hoverPercent.Text = $"{Math.Clamp(seconds / SpanDuration, 0, 1):P0}";
        int rate = zoomLevel > 0 || wheelTarget != null || span.Duration < 90 ? 10 : span.Duration < 900 ? 5 : 3;
        previewDuration = span.Duration;
        if (previewFile != span.Movie.FilePath || previewRate != rate)
        {
            CancelFrame();
            previewFile = span.Movie.FilePath;
            previewRate = rate;
            frameKey = previousFrame = -1;
            frames.Clear();
            frameOrder.Clear();
        }
        long key = (long)Math.Floor(Math.Clamp(local, 0, Math.Max(0, span.Duration - .1)) * rate);
        bool enabled = (Pref.TimelinePreview ?? Pref.Preview) && !span.Movie.NeedsFileCheck && span.Movie.DetachedFrom == null;
        if (!enabled)
        {
            CancelFrame();
            frameKey = -1;
            thumbImage.Source = null;
        }
        else if (key != frameKey || thumbImage.Source == null && requested == null)
        {
            previousFrame = frameKey;
            frameKey = key;
            if (frames.TryGetValue(key, out var hit)) Present(key, hit);
            else
            {
                // Do not show an unrelated scene while moving across a long file.
                thumbImage.Source = null;
                if (requested == null) FetchFrame();
            }
        }
        PositionSeekTip();
    }
    void Present(long key, BitmapSource frame)
    {
        frameOrder.Remove(key);
        frameOrder.AddLast(key);
        thumbImage.Source = frame;
#if AUDIT
        PresentedFrame = key;
#endif
    }
    void CancelFrame()
    {
        var pending = requested;
        requested = null;
        if (pending != null)
            _ = pending.CancelAsync();
    }
    internal void HideSeekPreview()
    {
        wheelTarget = null;
        CancelFrame();
        frameKey = -1;
        if (seekTip != null)
            seekTip.IsOpen = false;
        thumbImage.Source = null;
        if (finishing)
        {
            frames.Clear();
            frameOrder.Clear();
            if (seekTip != null)
                seekTip.Child = null;
        }
    }
    // One coalescing reader per hover. Decode the requested picture first,
    // then collect neighbouring samples from that very same FFmpeg process.
    async void FetchFrame()
    {
        using var pending = new CancellationTokenSource();
        requested = pending;
        var ct = pending.Token;
        string path = previewFile;
        double total = previewDuration;
        int rate = previewRate;
        bool valid() => !ct.IsCancellationRequested && requested == pending && !closed && frameKey >= 0 &&
            previewFile == path && (Pref.TimelinePreview ?? Pref.Preview);
        bool Cache(long k, BitmapSource frame)
        {
            if (!valid()) return false;
            if (frames.TryAdd(k, frame))
            {
                frameOrder.AddLast(k);
                if (frameOrder.Count > FrameLimit)
                {
                    frames.Remove(frameOrder.First!.Value);
                    frameOrder.RemoveFirst();
                }
            }
            if (k == frameKey)
            {
                Present(k, frames[k]);
                PositionSeekTip();
            }
            return Math.Abs(frameKey - k) <= 4;
        }
        try
        {
            // Throttle repeated pointer motion without restarting a dwell timer.
            await Task.Delay(seeking ? 25 : 55, ct);
            await previewSlot.WaitAsync(ct);
            try
            {
                while (valid() && !frames.ContainsKey(frameKey))
                {
                    long target = frameKey;
                    int lead = previousFrame > target ? 2 : 0;
                    long first = Math.Max(0, target - lead);
                    int count = (int)Math.Min(5, Math.Max(1, Math.Ceiling(total * rate) - first));
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeout.CancelAfter(TimeSpan.FromSeconds(4));
                    var token = timeout.Token;
#if AUDIT
                    PreviewDecodes++;
#endif
                    await Task.Run(async () =>
                    {
                        await Media.PreviewStrip(path, first, count, rate, (k, image) =>
                            Dispatcher.InvokeAsync(() => Cache(k, image)).Task, token);
                    }, token);
                    if (valid() && frameKey == target && !frames.ContainsKey(target))
                    {
                        double at = target / (double)rate;
                        if (total - at < .6) at = Math.Max(0, total - .55);
                        var still = await Task.Run(() => Media.Still(path, at, 224, token, 126), token);
                        Cache(target, still);
                    }
                }
                if (valid() && frames.TryGetValue(frameKey, out var frame) && thumbImage.Source == null)
                {
                    Present(frameKey, frame);
                    PositionSeekTip();
                }
            }
            finally { previewSlot.Release(); }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested && !frameErrorLogged)
            {
                frameErrorLogged = true;
                Paths.Log("seek-preview", ex);
            }
        }
        finally { if (requested == pending) requested = null; }
    }
}

public static partial class Media
{
    internal static async Task PreviewStrip(string path, long first, int count, int rate,
        Func<long, BitmapSource, Task<bool>> show, CancellationToken token)
    {
        const int width = 224, height = 126;
        string vf = $"fps={rate}:start_time=0:round=up,scale={width}:{height}:force_original_aspect_ratio=decrease:" +
            $"force_divisible_by=2:flags=fast_bilinear,pad={width}:{height}:(ow-iw)/2:(oh-ih)/2,setsar=1";
        using var child = Launch(Paths.Ffmpeg, "-v", "error", "-nostdin", "-threads", "2", "-filter_threads", "1",
            "-protocol_whitelist", "file,pipe,crypto,data", "-ss", Num(first / (double)rate), "-i", path,
            "-map", "0:V:0", "-an", "-sn", "-dn", "-vf", vf, "-frames:v", count.ToString(CultureInfo.InvariantCulture),
            "-pix_fmt", "bgra", "-f", "rawvideo", "pipe:1");
        using var reg = token.Register(() => Stop(child));
        try
        {
            var buffer = new byte[width * height * 4];
            var stream = child.StandardOutput.BaseStream;
            for (int i = 0; i < count; i++)
            {
                if (await stream.ReadAtLeastAsync(buffer, buffer.Length, false, token) != buffer.Length) break;
                var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, buffer, width * 4);
                image.Freeze();
                if (!await show(first + i, image)) return;
            }
            await child.WaitForExitAsync(token);
        }
        finally { Stop(child); }
    }
}

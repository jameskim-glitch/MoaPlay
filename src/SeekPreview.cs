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
    readonly Queue<long> frameOrder = [];
    readonly SemaphoreSlim previewSlot = new(1);
    CancellationTokenSource? requested;
    Popup? seekTip;
    internal Border? seekBubble;
    internal readonly Image thumbImage = new() { Width = 224, Height = 126, Stretch = Stretch.Uniform };
    internal readonly TextBlock hoverTime = Txt("", 13, White, true), hoverPercent = Txt("", 12, Green, true);
    bool frameErrorLogged;
    long frameKey = -1;
    double hoverX;
    const int FrameLimit = 16;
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
        hoverTime.Text = Times.Clock(seconds);
        hoverScene.Text = HoverName(seconds);
        hoverPercent.Text = $"{Math.Clamp(seconds / Movie.Duration, 0, 1):P0}";
        long key = (long)Math.Floor(Math.Clamp(seconds, 0, Math.Max(0, Movie.Duration - .10)) * 10);
        bool enabled = Pref.TimelinePreview ?? Pref.Preview;
        if (!enabled || key != frameKey)
        {
            CancelFrame();
            frameKey = enabled ? key : -1;
            thumbImage.Source = enabled ? frames.GetValueOrDefault(key) : null;
            if (enabled && thumbImage.Source == null)
                FetchFrame(key);
        }
        PositionSeekTip();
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
    async void FetchFrame(long key)
    {
        using var pending = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        requested = pending;
        var ct = pending.Token;
        string path = Movie.FilePath;
        double at = key / 10d, total = Movie.Duration;
        try
        {
            await Task.Delay(200, ct);
            await previewSlot.WaitAsync(ct);
            BitmapSource frame;
            try
            {
                frame = await Task.Run(async () =>
                {
                    try
                    {
                        return await Media.Still(path, at, 224, ct, 126);
                    }
                    // A low-frame-rate video may have no frame after duration - 0.1s.
                    catch (InvalidDataException) when (!ct.IsCancellationRequested && at > 0 && total - at < .5)
                    {
                        return await Media.Still(path, Math.Max(0, total - .55), 224, ct, 126);
                    }
                }, ct);
            }
            finally { previewSlot.Release(); }
            if (ct.IsCancellationRequested || requested != pending || closed || key != frameKey)
                return;
            while (frameOrder.Count >= FrameLimit)
                frames.Remove(frameOrder.Dequeue());
            frames[key] = frame;
            frameOrder.Enqueue(key);
            thumbImage.Source = frame;
            PositionSeekTip();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            // Keep the time visible; do not repeatedly log failures from the same file.
            if (!ct.IsCancellationRequested && !frameErrorLogged)
            {
                frameErrorLogged = true;
                Paths.Log("seek-preview", ex);
            }
        }
        finally { if (requested == pending) requested = null; }
    }
}

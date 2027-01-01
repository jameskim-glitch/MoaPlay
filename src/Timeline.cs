using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using static MoaPlay.Ui;
namespace MoaPlay;

public partial class Viewer
{
    readonly CancellationTokenSource seekLife = new();
    bool dragPaused;
    double? pendingSeek;
    long seekStarted;

    void BindTimeline()
    {
        // The shared Slider style enables WPF's move-to-point class handler.
        // Only the volume control should use it. It can swallow the track press
        // before our viewer receives it, leaving the native decoder at the old time.
        System.Windows.Automation.AutomationProperties.SetName(timeline, "재생 위치");
        timeline.PreviewMouseLeftButtonDown += BeginDrag;
        timeline.PreviewMouseMove += MoveOnTimeline;
        timeline.PreviewMouseLeftButtonUp += EndDrag;
        timeline.LostMouseCapture += (_, _) => { if (seeking && !timeline.IsMouseCaptured) CancelDrag(); };
        timeline.MouseLeave += (_, _) => { if (!seeking) HideSeekPreview(); };
        Deactivated += (_, _) => { CancelDrag(); HideSeekPreview(); if (IsTheater) Mouse.OverrideCursor = null; };
        LocationChanged += (_, _) => HideSeekPreview();
        timeline.SizeChanged += (_, _) => HideSeekPreview();
    }
    double PointerX(MouseEventArgs e)
    {
#if AUDIT
        if (TestQuiet && e is ITestSeekPoint p)
            return p.X;
#endif
        return e.GetPosition(timeline).X;
    }
    double TimeAt(double x)
    {
        if (Movie.Duration <= 0 || !double.IsFinite(x))
            return 0;
        var track = timeline.Template?.FindName("PART_Track", timeline) as Track;
        double thumb = track?.Thumb?.ActualWidth ?? 0;
        double span = Math.Max(1, timeline.ActualWidth - thumb);
        return timeline.Minimum + Math.Clamp((x - thumb * .5) / span, 0, 1) * (timeline.Maximum - timeline.Minimum);
    }
    void SetTimelineDuration(double duration)
    {
        Movie.Duration = double.IsFinite(duration) && duration > 0 ? duration : 0;
        BindParts();
        PaintMarks();
    }
    async void ProbeDuration()
    {
        var token = seekLife.Token;
        try
        {
            await Task.Delay(450, token);
            if (Movie.Duration > 0 || closed || engine?.Loaded != true)
                return;
            var info = await Media.Probe(Movie.FilePath, token);
            if (info.Duration <= 0 || token.IsCancellationRequested || closed || Movie.Duration > 0 || engine?.Loaded != true)
                return;
            SetTimelineDuration(info.Duration);
            Db.Save(Movie);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!token.IsCancellationRequested) Paths.Log("duration", ex); }
    }
    (double At, double Total, bool Fine)? lastReadout;
    void ShowTime(double seconds) => ShowGlobalTime(SpanOffset + seconds);
    void ShowGlobalTime(double seconds)
    {
        if (Movie.Duration > 0)
            timeline.Value = Math.Clamp(seconds, timeline.Minimum, timeline.Maximum);
        var readout = (fineTime ? Math.Round(seconds, 3) : Math.Floor(seconds), Math.Floor(SpanDuration), fineTime);
        if (lastReadout == readout)
            return;
        lastReadout = readout;
        position.Text = (fineTime ? SceneMark.SceneTime(seconds) : Times.Clock(seconds)) + "  /  " + (SpanDuration > 0 ? Times.Clock(SpanDuration) : "--:--");
    }
    bool CanScrub()
    {
        if (!initialized || engine?.Loaded != true)
            return false;
        if (Movie.Duration <= 0)
        {
            Tell("영상 길이를 확인할 수 없습니다.");
            return false;
        }
        if (engine.Get("seekable") == "no")
        {
            Tell("이 영상은 위치를 이동할 수 없습니다.");
            return false;
        }
        return true;
    }
    void BeginDrag(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (seeking || !CanScrub())
            return;
        clickTimer.Stop();
        if (IsActive && Keyboard.FocusedElement is TextBox)
            canvas.Focus();
        double x = PointerX(e);
        double at = AdjustedPoint(x);
        if (!timeline.CaptureMouse())
        {
            JumpGlobal(at);
            return;
        }
        seeking = true;
        dragPaused = engine!.Paused;
        if (!dragPaused)
            engine.Paused = true;
        view.Discontinuity();
        ShowGlobalTime(at);
        ShowSeekPreview(x, at);
        ShowControls();
    }
    void MoveOnTimeline(object sender, MouseEventArgs e)
    {
        if (!initialized || Movie.Duration <= 0 || engine?.Loaded != true)
            return;
        double x = PointerX(e);
        double at = AdjustedPoint(x);
        if (seeking)
        {
            ShowGlobalTime(at);
            e.Handled = true;
        }
        ShowSeekPreview(x, at);
    }
    void EndDrag(object sender, MouseButtonEventArgs e)
    {
        if (!seeking)
            return;
        e.Handled = true;
        // A fast flick can finish between two MouseMove events.
        FinishDrag(AdjustedPoint(PointerX(e)));
    }
    void CancelDrag()
    {
        if (seeking)
            FinishDrag(null);
    }
    void FinishDrag(double? desired)
    {
        seeking = false;
        if (timeline.IsMouseCaptured)
            timeline.ReleaseMouseCapture();
        HideSeekPreview();
        if (engine?.Loaded != true)
            return;
        try
        {
            if (desired is not double value || !JumpGlobal(value, dragPaused))
                ShowTime(pendingSeek ?? engine.Time);
        }
        finally
        {
            if (!closed)
            {
                if (!dragPaused && engine != null) engine.Paused = false;
                view.Discontinuity();
                ShowControls();
            }
        }
    }
    public void Go(double at) => SeekTo(at);
    bool SeekTo(double seconds, bool remember = true)
    {
        if (engine?.Loaded != true || !double.IsFinite(seconds))
            return false;
        double origin = pendingSeek ?? engine.Time;
        double target = Math.Clamp(seconds, 0, Movie.Duration > 0 ? Movie.Duration : double.MaxValue);
        double floor = PlayingList?.Current.Start ?? start;
        if (clipEnd is double stop && sceneSession && (target < floor || target > stop))
        {
            target = Math.Clamp(target, floor, Math.Max(floor, stop));
            Tell("장면 범위 안에서 이동합니다. 전체 영상은 연속 재생을 해제한 뒤 탐색하세요.");
        }
        HideSeekPreview();
        if (loopStart is double a && loopEnd is double b && (target < a - .001 || target >= b))
            ClearLoop(false);
        fineTime = false;
        if (engine.Get("seekable") == "no" || !engine.Seek(target))
        {
            Tell("이 영상의 재생 위치를 이동할 수 없습니다.");
            return false;
        }
        view.Discontinuity();
        if (Math.Abs(origin - target) > .01)
        {
            Trail.Previous = new(Movie.Key, origin);
            if (remember) Trail.Add(Trail.Previous.Value);
        }
        if (zoomLevel > 0 && (SpanOffset + target < timeline.Minimum || SpanOffset + target > timeline.Maximum))
            RangeZoom(zoomLevel, SpanOffset + target);
        seekStarted = Environment.TickCount64;
        pendingSeek = target;
        ShowTime(target);
        ShowControls();
        return true;
    }
    void UndoSeek()
    {
        if (Trail.Previous is not { } previous || Resolve(previous) is not double at)
        {
            Tell("되돌릴 이동이 없습니다.");
            return;
        }
        if (CanScrub() && JumpGlobal(at) && !closed)
            Tell("이전 위치  ·  " + Times.Clock(at));
    }
    // Avoid briefly painting the old decoder timestamp over the requested point.
    // The time limit also lets unusual or damaged files recover their live clock.
    bool AwaitingSeek(double time, bool moving, bool end)
    {
        if (pendingSeek is not double target)
            return false;
        long ms = Environment.TickCount64 - seekStarted;
        bool reached = Math.Abs(time - target) < .18 + ms * .004 || end && target >= Movie.Duration - .12;
        if (ms < 4000 && (moving || !reached && ms < 600))
            return true;
        pendingSeek = null;
        view.Discontinuity();
        if (!moving && !reached && Math.Abs(time - target) > 4)
            Tell("요청한 위치로 이동하지 못했습니다.");
        return false;
    }
    void Step(double change)
    {
        if (engine?.Loaded != true || seeking)
            return;
        if (Movie.Duration > 0)
        {
            if (!JumpGlobal(WorkTime + change))
                return;
        }
        else
        {
            view.Discontinuity();
            if (!engine.Step(change))
            {
                Tell("이 영상은 탐색할 수 없습니다.");
                return;
            }
        }
        if (!closed) Tell(change > 0 ? $"+{change}초" : $"{change}초");
    }
    internal void JumpToTime()
    {
        if (seeking || !CanScrub())
            return;
        clickTimer.Stop();
        HideSeekPreview();
        ShowControls();
        var player = engine!;
        bool resume = !player.Paused;
        if (resume)
            player.Paused = true;
        try
        {
            var sheet = new Sheet(this, "시간으로 이동", 430);
            string total = Times.Clock(SpanDuration);
            var field = Input(Times.Clock(WorkTime), 42);
            field.MaxLength = 20;
            field.FontSize = 18;
            field.Hint("이동할 시각");
            sheet.Body.Put(Field("이동할 시각   /   전체 " + total, field));
            sheet.Body.Put(Txt("분과 초(12:30), 시·분·초(1:02:03) 또는 초 단위(90.5)로 입력하세요.", 13, Soft, false, true).Space(0, 10));
            double destination = 0;
            sheet.Option("취소");
            sheet.Option("이동", () =>
            {
                if (!Subs.Seconds(field.Text, out double t))
                {
                    sheet.Warn("시각을 확인해 주세요. 예를 들어 1분 30초는 1:30으로 입력합니다.");
                    field.Focus();
                    field.SelectAll();
                    return;
                }
                if (t > SpanDuration)
                {
                    sheet.Warn($"영상 길이({total}) 안에서 이동할 시각을 입력하세요.");
                    field.Focus();
                    field.SelectAll();
                    return;
                }
                destination = t;
                sheet.Finish();
            }, true).IsDefault = true;
            sheet.Loaded += (_, _) => { field.Focus(); field.SelectAll(); };
            field.TextChanged += (_, _) => sheet.Warn("");
            if (sheet.ShowForm() == true && !closed)
                JumpGlobal(destination, !resume);
        }
        finally
        {
            if (resume && !closed && player.Loaded)
                player.Paused = false;
            if (!closed)
                ShowControls();
        }
    }
    bool JumpToDigit(Key key)
    {
        int digit = key switch
        {
            >= Key.D0 and <= Key.D9 => key - Key.D0,
            >= Key.NumPad0 and <= Key.NumPad9 => key - Key.NumPad0,
            _ => -1
        };
        if (digit < 0)
            return false;
        if (CanScrub() && JumpGlobal(SpanDuration * digit / 10) && !closed)
            Tell($"{digit * 10}%  ·  {Times.Clock(SpanDuration * digit / 10)}");
        return true;
    }
}


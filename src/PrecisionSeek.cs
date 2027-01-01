using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using static MoaPlay.Ui;

namespace MoaPlay;

// Store a point in its own file so a late duration probe for an earlier
// part cannot shift a return jump to the wrong scene.
internal readonly record struct SeekSpot(string Key, double Seconds);

internal sealed class SeekTrail
{
    // Shared only by consecutive parts in the same playback session.
    internal Dictionary<string, SceneMark[]> Headers { get; } = [];
    internal SeekSpot? Previous { get; set; }
    internal List<SeekSpot> Back { get; } = [];
    internal List<SeekSpot> Forward { get; } = [];
    internal static void Push(List<SeekSpot> points, SeekSpot value)
    {
        if (points.Count > 0 && points[^1].Key == value.Key && Math.Abs(points[^1].Seconds - value.Seconds) < .02) return;
        if (points.Count >= 64) points.RemoveAt(0);
        points.Add(value);
    }
    internal void Add(SeekSpot origin)
    {
        Push(Back, origin);
        Forward.Clear();
    }
}

public partial class Viewer
{
    internal SeekTrail Trail { get; private set; } = new();
    readonly Button precision = Btn("재생바 확대", null, "ghost", null, 28);
    int zoomLevel;
    double wheelAnchor;
    double? wheelTarget;
    double? Resolve(SeekSpot spot)
    {
        if (Movie.Key == spot.Key) return SpanOffset + Math.Clamp(spot.Seconds, 0, Math.Max(0, Movie.Duration - .001));
        if (PartsMap?.FirstOrDefault(s => s.Movie.Key == spot.Key) is not { } span) return null;
        return span.Offset + Math.Clamp(spot.Seconds, 0, Math.Max(0, span.Duration - .001));
    }

    internal void StepHistory(bool forward)
    {
        if (seeking || !CanScrub()) return;
        var take = forward ? Trail.Forward : Trail.Back;
        if (take.Count == 0) { Tell(forward ? "다음 탐색 위치가 없습니다." : "이전 탐색 위치가 없습니다."); return; }
        var origin = new SeekSpot(Movie.Key, Here);
        while (take.Count > 0 && Resolve(take[^1]) == null) take.RemoveAt(take.Count - 1);
        if (take.Count == 0 || Resolve(take[^1]) is not double at) { Tell("현재 대기열에 없는 위치입니다."); return; }
        if (!JumpGlobal(at, remember: false)) return;
        take.RemoveAt(take.Count - 1);
        SeekTrail.Push(forward ? Trail.Back : Trail.Forward, origin);
        if (!closed) Tell((forward ? "다음 위치  ·  " : "이전 위치  ·  ") + Times.Clock(at));
    }

    void AddTimelineControls(Grid row)
    {
        row.Put(precision.Space(4), 6);
        precision.Padding = new(7, 2, 7, 2);
        precision.Click += (_, _) =>
        {
            if (!CanScrub() || seeking) return;
            RangeZoom(zoomLevel == 0 ? 2 : 0, WorkTime);
            ShowGlobalTime(WorkTime);
        };
        precision.Hint("재생바에서 Ctrl+휠로 확대·축소, 휠로 1초씩 미리보기, 가운데 클릭으로 전체 보기");
        row.Put(versions.Space(4), 7);
        versions.Hint("같은 작품의 다른 화질로 변경   F9");
        versions.Click += (_, _) => ChooseVersion();
        UpdateVersions();
        timeline.PreviewMouseWheel += (_, e) =>
        {
            e.Handled = true;
            if (seeking || !CanScrub() || e.Delta == 0) return;
            WheelAt(PointerX(e), Math.Sign(e.Delta), Keyboard.Modifiers);
        };
        timeline.PreviewMouseDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Middle || seeking) return;
            e.Handled = true;
            RangeZoom(0, 0);
            ShowGlobalTime(WorkTime);
        };
    }

    internal void RangeZoom(int level, double anchor, double ratio = .5)
    {
        double total = SpanDuration > 0 ? SpanDuration : 1;
        int max = Math.Clamp((int)Math.Ceiling(Math.Log2(total / 2)), 0, 12);
        zoomLevel = Math.Clamp(level, 0, max);
        double span = Math.Min(total, Math.Max(2, total / (1 << zoomLevel)));
        double begin = Math.Clamp(anchor - span * Math.Clamp(ratio, 0, 1), 0, Math.Max(0, total - span));
        timeline.Minimum = 0;
        timeline.Maximum = begin + span;
        timeline.Minimum = begin;
        wheelTarget = null;
        precision.Content = zoomLevel == 0 ? "재생바 확대" : $"{total / span:0.#}×  ·  전체";
        precision.Background = Paint(zoomLevel == 0 ? "Transparent" : Deep);
        precision.Foreground = Paint(zoomLevel == 0 ? Soft : Green);
        lastReadout = null;
        PaintMarks();
    }
    internal double AdjustedPoint(double x)
    {
        if (wheelTarget.HasValue && Math.Abs(x - wheelAnchor) <= 2) return wheelTarget.Value;
        wheelTarget = null;
        return TimeAt(x);
    }
    internal void WheelAt(double x, int direction, ModifierKeys modifiers)
    {
        double at = AdjustedPoint(x);
        if (modifiers.HasFlag(ModifierKeys.Control))
        {
            double ratio = (at - timeline.Minimum) / Math.Max(.001, timeline.Maximum - timeline.Minimum);
            RangeZoom(zoomLevel + direction, at, ratio);
            at = TimeAt(x);
            ShowGlobalTime(WorkTime);
        }
        else
        {
            double step = modifiers.HasFlag(ModifierKeys.Shift) ? .1 : 1;
            wheelTarget = at = Math.Clamp(Math.Round(at + step * direction, 3), timeline.Minimum, timeline.Maximum);
            wheelAnchor = x;
        }
        ShowSeekPreview(x, at);
        ShowControls();
    }
}

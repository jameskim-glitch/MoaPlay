using System.Windows;
using System.Windows.Media;
using static MoaPlay.Ui;
namespace MoaPlay;

// One non-interactive visual for the whole timeline. Do not create a control
// per mark or intercept presses meant for the player's Slider.
internal sealed class MarkerStrip : FrameworkElement
{
    SceneMark[] marks = [], chapters = [];
    double length, thumb;
    double? a, b;
    internal void Draw(SceneMark[] saved, SceneMark[] parts, double duration, double handle, double? start, double? end)
    {
        (marks, chapters, length, thumb, a, b) = (saved, parts, duration, handle, start, end);
        InvalidateVisual();
    }
    protected override void OnRender(DrawingContext d)
    {
        if (length <= 0 || ActualWidth <= thumb || ActualHeight < 10)
            return;
        double X(double t) => thumb / 2 + Math.Clamp(t / length, 0, 1) * (ActualWidth - thumb);
        var gold = Paint(Amber);
        var blue = Paint("#8ABBFF");
        var accent = Paint(Green);
        double y = ActualHeight / 2;
        foreach (var part in chapters)
        {
            if (part.Start >= length)
                continue;
            d.DrawRoundedRectangle(blue, null, new Rect(X(part.Start) - 1, y + 4, 2, 5), 1, 1);
        }
        foreach (var m in marks)
        {
            if (m.Start >= length)
                continue;
            double x = X(m.Start);
            d.DrawRoundedRectangle(gold, null, new Rect(x - 1.5, y - 10, 3, 7), 1, 1);
            if (m.End is double last)
                d.DrawRectangle(Paint("#A3FFCB65"), null, new Rect(x, y - 10, Math.Max(1, X(last) - x), 2));
        }
        if (a is double at)
        {
            double x = X(at);
            if (b is double until)
            {
                double right = X(until);
                d.DrawRoundedRectangle(Paint("#4968E3BA"), null, new Rect(x, y - 7, Math.Max(1, right - x), 14), 3, 3);
                d.DrawRoundedRectangle(accent, null, new Rect(right - 1.5, y - 10, 3, 20), 1, 1);
            }
            d.DrawRoundedRectangle(accent, null, new Rect(x - 1.5, y - 10, 3, 20), 1, 1);
        }
    }
}

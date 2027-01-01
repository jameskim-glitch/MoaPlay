using System.Windows;
using System.Windows.Media;
using static MoaPlay.Ui;
namespace MoaPlay;

// One non-interactive visual for the whole timeline. Do not create a control
// per mark or intercept presses meant for the player's Slider.
internal sealed class MarkerStrip : FrameworkElement
{
    SceneMark[] marks = [], chapters = [];
    double length, thumb, minimum;
    double[] divisions = [];
    double? a, b;
    internal void Draw(SceneMark[] saved, SceneMark[] parts, double duration, double handle, double? start, double? end, double first, double[] cuts)
    {
        (marks, chapters, length, thumb, a, b) = (saved, parts, duration, handle, start, end);
        minimum = first;
        divisions = cuts;
        InvalidateVisual();
    }
    protected override void OnRender(DrawingContext d)
    {
        if (length <= minimum || ActualWidth <= thumb || ActualHeight < 10)
            return;
        double X(double t) => thumb / 2 + Math.Clamp((t - minimum) / (length - minimum), 0, 1) * (ActualWidth - thumb);
        var gold = Paint(Amber);
        var blue = Paint("#8ABBFF");
        var accent = Paint(Green);
        double y = ActualHeight / 2;
        foreach (double atPart in divisions)
            if (atPart > minimum && atPart < length)
            {
                double x = X(atPart);
                d.DrawRoundedRectangle(Paint("#E8D0FF"), null, new Rect(x - 1, y - 10, 2, 20), 1, 1);
                d.DrawEllipse(Paint("#DBA8FF"), null, new Point(x, y), 3, 3);
            }
        foreach (var part in chapters)
        {
            if (part.Start >= length || part.Start < minimum)
                continue;
            d.DrawRoundedRectangle(blue, null, new Rect(X(part.Start) - 1, y + 4, 2, 5), 1, 1);
        }
        foreach (var m in marks)
        {
            if (m.Start >= length || (m.End ?? m.Start) < minimum)
                continue;
            double x = X(m.Start);
            d.DrawRoundedRectangle(gold, null, new Rect(x - 1.5, y - 10, 3, 7), 1, 1);
            if (m.End is double last)
                d.DrawRectangle(Paint("#A3FFCB65"), null, new Rect(x, y - 10, Math.Max(1, X(last) - x), 2));
        }
        if (a is double at && at <= length && (b ?? at) >= minimum)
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

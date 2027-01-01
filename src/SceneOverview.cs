using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static MoaPlay.Ui;

namespace MoaPlay;

internal sealed record SceneSlice(double From, double Until, string Name = "")
{
    internal const int Count = 20;
    // Use integer milliseconds to avoid marking a point just outside the selected range.
    internal SceneSlice[] Split(IEnumerable<SceneMark>? chapters = null)
    {
        if (!double.IsFinite(From + Until) || From < 0 || Until <= From || Until > 3600000) return [];
        long start = (long)Math.Ceiling(From * 1000 - .00001);
        long end = (long)Math.Ceiling(Until * 1000 - .00001);
        if (end <= start) return [];
        var points = new SortedDictionary<long, string> { [start] = "" };
        if (chapters == null)
        {
            int n = Math.Clamp((int)Math.Min(Count, (end - start) / 40), 1, Count);
            for (int i = 1; i < n; i++) points[start + i * (end - start) / n] = "";
        }
        else
            foreach (var c in chapters.Where(c => c.Start >= From && c.Start < Until))
            {
                long at = (long)Math.Round(c.Start * 1000);
                if (at >= start && at < end) points[at] = c.Name;
            }
        var keys = points.Keys.Append(end).ToArray();
        return points.Select((pair, i) => new SceneSlice(pair.Key / 1000d, keys[i + 1] / 1000d, pair.Value)).ToArray();
    }
}

public partial class Viewer
{
    internal void OpenOverview() => WithPausedPlayer(() =>
    {
        var chosen = SceneBoard();
        if (!chosen.HasValue) return null;
        return () =>
        {
            ClearLoop(false);
            if (JumpGlobal(chosen.Value, false) && !closed && engine != null) engine.Paused = false;
        };
    });

    double? SceneBoard()
    {
        var window = new Sheet(this, "장면 한눈에 보기", Math.Min(1120, SystemParameters.WorkArea.Width - 36));
        var root = clipEnd is double limit ? new SceneSlice(PlayingList?.Current.Start ?? start, limit) : new SceneSlice(0, SpanDuration);
        var viewRange = root;
        var backStack = new Stack<(SceneSlice Range, int Page, int Mode)>();
        var header = window.Body.Put(GridOf("a * a a a a").Space(0, 0, 0, 10));
        var back = header.Put(IconBtn("back", "이전 범위", null, 33));
        var heading = header.Put(Txt("", 15, White, true).Space(7, 0, 9), 1);
        var mode = header.Put(Combo(["같은 간격", "자동·내장 챕터", "북마크"], 0, 166), 2);
        var left = header.Put(IconBtn("left", "이전 페이지", null, 32).Space(12), 3);
        var number = header.Put(Txt("", 13, Soft, true).Space(5, 0, 5), 4);
        var rightPage = header.Put(IconBtn("right", "다음 페이지", null, 32), 5);
        int columns = window.Width < 790 ? 4 : 5;
        var grid = window.Body.Put(new UniformGrid { Columns = columns });
        var footer = window.Body.Put(GridOf("* a").Space(3, 12, 3, 0));
        var note = footer.Put(Txt("", 13, Soft, false, true));
        var auto = footer.Put(Btn("자동 챕터 분석", null, "active", null, 32).Space(9), 1);
        var hover = window.Body.Put(Check("마우스를 올리면 무음 미리보기", Pref.Preview).Space(3, 6));
        double? selected = null;
        int page = 0;
        bool rebuilding = false;
        CancellationTokenSource? pictures = null, animation = null;
        void StopAnimation()
        {
            if (animation == null) return;
            var old = animation;
            animation = null;
            _ = old.CancelAsync();
        }
        void Release()
        {
            StopAnimation();
            if (pictures == null) return;
            var old = pictures;
            pictures = null;
            old.Cancel();
            old.Dispose();
        }
        async void Animate(Image layer, SceneSlice slice, CancellationToken lifetime)
        {
            if (lifetime.IsCancellationRequested || hover.IsChecked != true) return;
            StopAnimation();
            var source = animation = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            var ct = source.Token;
            layer.Tag = source;
            try
            {
                await Task.Delay(380, ct);
                if (!window.IsActive || PrivacyScreen.Hidden) return;
                source.CancelAfter(TimeSpan.FromSeconds(Math.Min(5, slice.Until - slice.From)));
                var buffer = new WriteableBitmap(Media.W, Media.H, 96, 96, PixelFormats.Bgra32, null);
                int presented = 0;
                var section = Locate(slice.From);
                if (section.Movie.NeedsFileCheck || section.Movie.DetachedFrom != null) return;
                await Media.Animate(section.Movie.FilePath, section.Local(slice.From), data =>
                {
                    if (!window.IsActive || PrivacyScreen.Hidden || presented++ >= (slice.Until - slice.From) * Media.Fps)
                        source.Cancel();
                    ct.ThrowIfCancellationRequested();
                    buffer.WritePixels(new Int32Rect(0, 0, Media.W, Media.H), data, Media.W * 4, 0);
                    layer.Source = buffer;
                }, ct);
            }
            catch (Exception ex) when (ct.IsCancellationRequested || ex is IOException or InvalidOperationException or InvalidDataException or System.ComponentModel.Win32Exception) { }
            finally
            {
                if (animation == source) animation = null;
                if (layer.Tag == source) { layer.Source = null; layer.Tag = null; }
                source.Dispose();
            }
        }

        void Draw()
        {
            Release();
            var ct = (pictures = new()).Token;
            grid.Children.Clear();
            bool byChapter = mode.SelectedIndex == 1;
            bool marksOnly = mode.SelectedIndex == 2;
            var cuts = divisions.Where(t => t >= viewRange.From && t < viewRange.Until)
                .Select(t => new SceneMark(t, null, $"{Locate(t).Number}부"));
            var slices = viewRange.Split(marksOnly ? BarMarks : byChapter ? cuts.Concat(BarChapters) : null);
            if (marksOnly) slices = slices.Where(s => s.Name != "").ToArray();
            else if (PartsMap != null && !byChapter)
                slices = viewRange.Split(cuts.Concat(slices.Select(s => new SceneMark(s.From, null, ""))));
            int total = Math.Max(1, (slices.Length + SceneSlice.Count - 1) / SceneSlice.Count);
            page = Math.Clamp(page, 0, total - 1);
            back.IsEnabled = backStack.Count > 0;
            left.IsEnabled = page > 0;
            rightPage.IsEnabled = page + 1 < total;
            number.Text = $"{page + 1} / {total}";
            string Stamp(double t) => viewRange.Until - viewRange.From < 25 ? SceneMark.SceneTime(t) : Times.Clock(t);
            heading.Text = $"{Stamp(viewRange.From)}   –   {Stamp(viewRange.Until)}     ·   {slices.Length}장면";
            note.Text = marksOnly && slices.Length == 0 ? "이 범위에 북마크가 없습니다." : byChapter && slices.Length <= 1 ? "이 범위에 챕터가 없습니다. 자동 분석하거나 같은 간격으로 보세요." :
                "클릭하면 해당 시점부터 재생합니다. 우클릭으로 북마크를 저장하고 ＋로 구간을 확대하세요.";
            auto.ShowIf(clipEnd == null);
            auto.Content = PartsMap != null ? "현재 부 챕터 분석" : "자동 챕터 분석";
            double height = Math.Clamp(Math.Min((window.Width - 84) / columns * 9 / 16, (window.MaxHeight - 328) / 4), 68, 117);
            foreach (var slice in slices.Skip(page * SceneSlice.Count).Take(SceneSlice.Count))
            {
                double point = slice.From;
                var tile = grid.Put(GridOf("*", "* a").Space(4, 3, 4, 4));
                var part = Locate(point);
                var picture = new SceneFrame(part.Movie, new(part.Local(point), null, "장면"), ct, small: true);
                var stack = GridOf();
                stack.Put(picture);
                var layer = stack.Put(new Image { Stretch = Stretch.UniformToFill, ClipToBounds = true, IsHitTestVisible = false });
                var open = tile.Put(Btn(stack, () => { selected = point; window.Finish(); }, "ghost", null, height)
                    .Hint(SceneMark.SceneTime(point) + "부터 재생  " + slice.Name));
                open.Padding = new(0);
                open.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                open.VerticalContentAlignment = VerticalAlignment.Stretch;
                open.MouseEnter += (_, _) => Animate(layer, slice, ct);
                open.MouseLeave += (_, _) => { if (animation == layer.Tag) StopAnimation(); layer.Source = null; };
                var info = tile.Put(GridOf("* a").Space(2, 0, 1), 0, 1);
                bool here = WorkTime >= point && WorkTime < slice.Until;
                var label = info.Put(Txt("", 12.5, here ? Green : Soft, true));
                void Label() => label.Text = (here ? "▶  " : "") + (BarMarks.Any(s => Math.Abs(s.Start - point) < .001) ? "★  " : "") +
                    (PartsMap == null ? "" : $"{part.Number}부  ") + Stamp(point) + (slice.Name == "" ? "" : "   " + slice.Name);
                Label();
                var zoomIn = info.Put(IconBtn("plus", "이 구간을 더 자세히 보기", () =>
                {
                    backStack.Push((viewRange, page, mode.SelectedIndex));
                    Set(slice, 0, 0);
                }, 25, Green, 14), 1);
                zoomIn.IsEnabled = slice.Until - slice.From >= .081;
                open.PreviewMouseRightButtonUp += (_, e) =>
                {
                    e.Handled = true;
                    StopAnimation();
                    bool ok = SaveGlobalPoint(point, out var error);
                    note.Text = ok ? SceneMark.SceneTime(point) + "에 북마크를 저장했습니다." : error;
                    Label();
                };
            }
        }
        void Set(SceneSlice range, int index, int modeIndex)
        {
            viewRange = range;
            page = index;
            rebuilding = true;
            mode.SelectedIndex = modeIndex;
            rebuilding = false;
            Draw();
        }
        back.Click += (_, _) => { if (backStack.TryPop(out var q)) Set(q.Range, q.Page, q.Mode); };
        left.Click += (_, _) => { page--; Draw(); };
        rightPage.Click += (_, _) => { page++; Draw(); };
        auto.Click += (_, _) => { if (AutoChapterDialog(window)) { backStack.Clear(); Set(root, 0, 1); } };
        mode.SelectionChanged += (_, _) => { if (!rebuilding) { page = 0; Draw(); } };
        hover.Unchecked += (_, _) => StopAnimation();
        window.Deactivated += (_, _) => StopAnimation();
        window.Closed += (_, _) => Release();
        window.Option("전체 범위", () => { backStack.Clear(); Set(root, 0, 0); }, false, "ghost");
        window.Option("닫기");
        Draw();
        window.ShowForm();
        return selected;
    }
}

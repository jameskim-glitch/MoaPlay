using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static MoaPlay.Ui;

namespace MoaPlay;

// Shared by the library and the player's bookmark picker. It never loads
// a movie jacket, and moving the pointer cannot change the playback target.
internal sealed class SceneFrame : Grid
{
    readonly string path;
    readonly SceneMark mark;
    readonly CancellationToken lifetime;
    readonly Action<bool>? report;
    readonly TextBlock status = Txt("장면 불러오는 중…", 12.5, Dim);
    internal readonly Image Picture = new() { Stretch = Stretch.UniformToFill };
    CancellationTokenSource? request;
    bool finished;
    internal SceneFrame(Movie movie, SceneMark item, CancellationToken lifetime, Action<bool>? report = null, bool small = false)
    {
        path = movie.NeedsFileCheck || movie.DetachedFrom != null ? "" : movie.FilePath;
        mark = item;
        this.lifetime = lifetime;
        if (path == "") { finished = true; status.Text = "파일 연결 확인"; }
        this.report = report;
        Background = Paint("#10161E");
        ClipToBounds = true;
        RenderOptions.SetBitmapScalingMode(Picture, BitmapScalingMode.HighQuality);
        if (small)
        {
            status.FontSize = 10;
            status.Text = "···";
            Loaded += (_, _) => Activate(true);
        }
        this.Put(status.At(HorizontalAlignment.Center));
        this.Put(Picture);
        SizeChanged += (_, _) =>
        {
            int r = small ? 5 : 9;
            Clip = new RectangleGeometry(new Rect(RenderSize), r, r);
        };
        Unloaded += (_, _) => Activate(false);
    }

    internal void CancelPending()
    {
        var pending = request;
        request = null;
        if (pending != null)
            _ = pending.CancelAsync();
    }
    internal void Activate(bool active)
    {
        if (!active)
        {
            CancelPending();
            if (Picture.Source != null)
            {
                Picture.Source = null;
                finished = false;
            }
            return;
        }
        if (finished || request != null || lifetime.IsCancellationRequested)
            return;
        request = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        _ = Load(request);
    }

    async Task Load(CancellationTokenSource current)
    {
        var token = current.Token;
        try
        {
            var result = await Task.Run(() => Media.LoadScene(path, mark.Start, token), token);
            if (current != request || token.IsCancellationRequested)
                return;
            Picture.Source = result.Image;
            status.Text = result.Image != null ? "" : result.Missing ? "파일 연결 필요" : "미리보기 없음";
            finished = true;
            report?.Invoke(result.Missing);
        }
        catch (Exception) when (current != request || token.IsCancellationRequested) { }
        catch (Exception)
        {
            status.Text = "미리보기 없음";
            finished = true;
        }
        finally
        {
            if (current == request)
                request = null;
            current.Dispose();
        }
    }
}

internal sealed class BookmarkTile : Border
{
    internal readonly BookmarkEntry Entry;
    internal readonly SceneFrame Frame;
    internal readonly Button Open;
    readonly bool list;
    readonly Border clock;
    public BookmarkTile(Shell owner, BookmarkEntry entry, bool asList, CancellationToken lifetime)
    {
        Entry = entry;
        list = asList;
        var (movie, mark) = entry;
        string path = movie.FilePath;
        bool loop = mark.End.HasValue;
        string action = loop ? "구간 반복 재생" : "이 장면부터 재생";
        Background = Paint(Card);
        BorderBrush = Paint("#293340");
        BorderThickness = new(1);
        CornerRadius = new(10);
        var layout = GridOf();
        Child = layout;
        var body = GridOf(list ? "184 *" : "*", list ? "*" : "a a");
        Open = layout.Put(Btn(body, () =>
        {
            if (!lifetime.IsCancellationRequested)
                owner.OpenMovie(movie, bookmark: mark);
        }, "ghost", null, double.NaN));
        Open.Padding = new(0);
        Open.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        Open.VerticalContentAlignment = VerticalAlignment.Stretch;
        Open.Hint($"{action}   ·   {mark.Range}\n{mark.Name}\n{movie.DisplayTitle}");
        AutomationProperties.SetName(this, $"{mark.Name}   {mark.Range}   {movie.DisplayTitle}");
        Frame = body.Put(new SceneFrame(movie, mark, lifetime, missing =>
        {
            if (movie.NeedsFileCheck || movie.DetachedFrom != null || movie.Unavailable == missing || movie.FilePath != path || !ReferenceEquals(owner.Db.FindMovie(movie.Key), movie))
                return;
            movie.Unavailable = missing;
            try { owner.Db.Save(movie); }
            catch (Exception ex) { Paths.Log("scene-availability", ex); }
            owner.FileStateChanged();
        }));
        var play = Frame.Put(Box(Ui.Icon("play", 23, White, true), "#C316202B", 24, null, 11).At(HorizontalAlignment.Center));
        play.IsHitTestVisible = false;
        play.ShowIf(false);
        string accent = loop ? Green : Amber;
        string symbol = loop ? "loop" : "bookmark";
        var label = Txt(mark.Range, 12, White, true);
        clock = Box(Row(Ui.Icon(symbol, 14, accent, !loop).Space(0, 0, 5), label), "#DA0B1018", 6);
        clock.Padding = new(7, 4, 7, 4);
        if (!list)
        {
            Frame.Put(clock.At(HorizontalAlignment.Right, VerticalAlignment.Bottom).Space(0, 0, 8, 8));
        }
        else
        {
            Frame.Margin = new(8, 8, 0, 8);
            Frame.Height = 99;
        }
        var lines = body.Put(Col().At(HorizontalAlignment.Stretch), list ? 1 : 0, list ? 0 : 1);
        lines.Margin = list ? new(18, 0, 98, 0) : new(13, 10, 40, 11);
        lines.Put(Txt(mark.Name, list ? 16 : 15, White, true));
        lines.Put(Txt(movie.DisplayTitle, list ? 14 : 13, Soft).Space(0, 5));
        if (mark.Note != "" || mark.Stars > 0)
            lines.Put(Txt((mark.Stars > 0 ? $"★ {mark.Stars}   " : "") + mark.Note, 12, Amber).Space(0, 4).Hint(mark.Note));
        var add = layout.Put(IconBtn("plus", "장면 목록에 담기", () =>
        {
            if (!lifetime.IsCancellationRequested) owner.ChooseShelf(true, [ShelfItem.From(movie, mark)]);
        }, 30, White).At(HorizontalAlignment.Left, VerticalAlignment.Top).Space(7, 7));
        add.Background = Paint("#D010151D");
        if (list)
        {
            clock.Background = Paint("#242E3B");
            lines.Put(clock.At(HorizontalAlignment.Left).Space(0, 9));
        }

        // Keep the image, title and movie name a single, keyboard-accessible
        // action. Only the two explicit menu buttons sit above that action.
        var tools = layout.Put((list ? Row() : Col()).At(HorizontalAlignment.Right, list ? VerticalAlignment.Center : VerticalAlignment.Bottom));
        tools.Margin = list ? new(0, 0, 14, 0) : new(0, 0, 6, 5);
        int size = list ? 36 : 27;
        tools.Put(IconBtn("bookmarklist", $"북마크 {movie.Scenes.Length}개 열기",
            () => owner.OpenMovie(movie, scenes: true), size, Soft, list ? 19 : 17));
        tools.Put(IconBtn("more", "영상 메뉴", () => owner.More(movie), size, Soft, 18));
        MouseRightButtonUp += (_, e) => { e.Handled = true; owner.More(movie); };
        void Highlight()
        {
            bool active = Open.IsMouseOver || Open.IsKeyboardFocused;
            play.ShowIf(active && Frame.Picture.Source != null);
            BorderBrush = Paint(active ? Green : "#293340");
        }
        Open.MouseEnter += (_, _) => Highlight();
        Open.MouseLeave += (_, _) => Highlight();
        Open.IsKeyboardFocusedChanged += (_, _) => Highlight();
    }

    internal void Fit(double width, bool last)
    {
        Width = Math.Max(160, width);
        Margin = new(0, 0, last || list ? 0 : 16, list ? 10 : 16);
        if (!list)
        {
            Frame.Height = Math.Round((Width - 2) * 9 / 16);
            clock.MaxWidth = Math.Max(0, Width - 18);
        }
    }
}

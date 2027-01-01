using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static MoaPlay.Ui;

namespace MoaPlay;

internal sealed partial class FilmWindow
{
    readonly List<Grid> art = [];
    readonly Dictionary<string, BitmapSource> seen = new();
    sealed record CoverRequest(CancellationTokenSource Job, Task<BitmapSource?> Data);
    readonly Dictionary<string, CoverRequest> fetching = new();
    static string ImageKey(FilmRow row) => row.Entry.Id + "|" + row.Entry.Cover + "|" +
        string.Join("/", row.Files.Select(f => f.Movie.Online?.ImageKey ?? f.Movie.Key));
    void Draw(bool top)
    {
        if (closed)
            return;
        covers?.Cancel();
        covers?.Dispose();
        covers = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        cards.Children.Clear();
        cards.ColumnDefinitions.Clear();
        cards.RowDefinitions.Clear();
        art.Clear();
        Shown = Results.Skip(Page * CountPerPage).Take(CountPerPage).ToArray();
        var keep = Shown.Select(ImageKey).ToHashSet(StringComparer.Ordinal);
        foreach (var item in fetching.Where(p => !keep.Contains(p.Key)).ToArray())
        {
            fetching.Remove(item.Key);
            item.Value.Job.Cancel();
        }
        Footer();
        if (top)
            scroll.ScrollToTop();
        if (Shown.Length == 0)
        {
            bool waiting = Busy;
            string heading = waiting ? "출연작을 확인하고 있습니다" : Search.Text != "" ? "검색 결과가 없습니다" :
                Films.Length == 0 ? notice.Text != "" ? "목록을 불러오지 못했습니다" : "공개된 출연작이 없습니다" :
                FilterBy == FilmScope.Owned ? "보관함과 일치하는 작품이 없습니다" : "미보유 작품이 없습니다";
            var panel = cards.Put(Col().At(HorizontalAlignment.Center).Space(20, 48, 20, 30));
            panel.Put(Ui.Icon(waiting ? "refresh" : Search.Text != "" ? "search" : "library", 35, waiting ? Green : Dim).At(HorizontalAlignment.Center));
            panel.Put(Head(heading, 19).At(HorizontalAlignment.Center).Space(0, 15));
            if (!waiting)
            {
                var hint = Films.Length == 0 ? "FANZA에서 이 배우 번호로 확인되는 작품만 표시합니다." :
                    "검색어나 보유 필터를 바꾸면 다른 출연작을 확인할 수 있습니다.";
                panel.Put(Txt(hint, 13.5, Soft, false, true).At(HorizontalAlignment.Center).Space(0, 8));
                if (Films.Length > 0)
                    panel.Put(Btn("전체 출연작 보기", () => { Search.Clear(); Select(FilmScope.All); }, "active").At(HorizontalAlignment.Center).Space(0, 17));
                else
                    panel.Put(Btn("다시 조회", () => _ = Load(true), "active").At(HorizontalAlignment.Center).Space(0, 17));
            }
            return;
        }
        for (int i = 0; i < columns; i++)
            cards.ColumnDefinitions.Add(new());
        for (int i = 0; i < Shown.Length; i++)
        {
            if (i % columns == 0)
                cards.RowDefinitions.Add(new()
                {
                    Height = GridLength.Auto
                });
            cards.Put(CardFor(Shown[i], covers.Token).Space(7, 6, 7, 8), i % columns, i / columns);
        }
        FitPosters();
    }
    void FitPosters()
    {
        double width = Math.Max(196, (ActualWidth - 38) / columns - 16);
        double available = Math.Max(126, (scroll.ActualHeight - 21) / 2 - 98);
        double height = Math.Round(Math.Clamp(Math.Min(available, width * 0.63), 127, 243));
        foreach (var frame in art)
            frame.Height = height;
    }
    internal static Border Marker(FilmRow row)
    {
        var b = row.Owned && !row.Offline ? Box(Row(Ui.Icon("check", 14, "#09251F").Space(0, 0, 4), Txt(row.Badge, 12, "#09251F", true)), Green, 6) :
            Box(Txt(row.Badge, 12, row.Scope == FilmScope.Check || row.Offline ? Amber : White, true), "#EB19202C", 6);
        b.Padding = new(8, 4, 8, 4);
        return b;
    }
    Grid CardFor(FilmRow row, CancellationToken ct)
    {
        var card = GridOf();
        var body = Col();
        var frame = body.Put(GridOf());
        frame.Height = 145;
        frame.Background = Paint("#10151C");
        art.Add(frame);
        frame.SizeChanged += (_, _) => frame.Clip = new RectangleGeometry(new Rect(0, 0, frame.ActualWidth, frame.ActualHeight), 8, 8);
        frame.Put(Ui.Icon("library", 31, Line).At(HorizontalAlignment.Center));
        var poster = frame.Put(new Image { Stretch = Stretch.Uniform });
        RenderOptions.SetBitmapScalingMode(poster, BitmapScalingMode.HighQuality);
        frame.Put(Marker(row).At(HorizontalAlignment.Left, VerticalAlignment.Top).Space(9, 9));
        var title = body.Put(Txt(row.Title, 14.5, White, true, true).Space(11, 8, 11, 0));
        title.LineHeight = 19;
        title.Height = 39;
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        var meta = body.Put(GridOf("* a").Space(11, 4, 11, 10));
        meta.Put(Txt(row.Code, 12.5, row.Owned ? Green : Soft, true));
        meta.Put(Txt(row.Entry.Date.Replace('-', '.'), 12.5, Soft).Space(4), 1);
        var details = card.Put(Btn(body, () => ShowFilm(row), "", null, double.NaN));
        details.Background = Paint(Card);
        details.BorderThickness = new(1);
        details.BorderBrush = Paint(row.Owned ? "#397663" : Line);
        details.Padding = new(0);
        details.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        details.VerticalContentAlignment = VerticalAlignment.Stretch;
        details.Tag = row;
        var hint = row.Code + "    ·    " + row.Badge + "\n" + row.Title;
        if (row.Entry.Studio != "")
            hint += "\n" + row.Entry.Studio;
        details.Hint(hint + "\n작품 정보 보기");
        if (row.Owned && canPlay && !row.Offline)
        {
            bool multi = row.Files.Length > 1;
            var button = card.Put(Btn(Row(Ui.Icon("play", 13, White).Space(0, 0, 6), Txt(multi ? "파일 " + row.Files.Length + "개" : "재생", 12.5, White, true)),
                () => PlayOrChoose(row), "ghost", null, 30).At(HorizontalAlignment.Right, VerticalAlignment.Top).Space(0, 105, 10));
            button.Padding = new(9, 2, 10, 3);
            button.Background = Paint("#E8101721");
            button.Hint(multi ? "재생할 파일 선택" : row.Code + " 내 영상 재생");
            void Pin() => button.Margin = new(0, Math.Max(4, frame.ActualHeight - 38), 10, 0);
            frame.SizeChanged += (_, _) => Pin();
        }
        var wish = card.Put(Btn("", null, "chip", null, 28).At(HorizontalAlignment.Right, VerticalAlignment.Top).Space(0, 8, 8));
        wish.Padding = new(8, 1, 8, 1);
        wish.FontSize = 12.5;
        wish.Background = Paint("#EF101720");
        void PaintWish()
        {
            bool saved = db.Wished(row.Entry.Id);
            wish.Content = saved ? "♥ 찜" : "♡ 찜";
            wish.Foreground = Paint(saved ? Green : White);
            wish.Hint(row.Code + (saved ? " 찜 해제" : " 찜하기"));
        }
        wish.Click += (_, _) =>
        {
            try { db.Wish(row.Entry, !db.Wished(row.Entry.Id)); PaintWish(); }
            catch (Exception ex) { WarningText(ex.Message); }
        };
        PaintWish();
        _ = Picture(row, poster, ct);
        return card;
    }

    static BitmapSource? Decode(byte[] bytes, bool checkedImage = false)
    {
        try
        {
            if (!checkedImage)
                Artwork.Save(bytes, validateOnly: true);
            using var stream = new MemoryStream(bytes, false);
            var image = new BitmapImage();
            image.BeginInit();
            image.StreamSource = stream;
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.DecodePixelWidth = 640;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch { return null; }
    }
    async Task<BitmapSource?> LoadImage(FilmRow row, CancellationToken ct)
    {
        string url = row.Entry.Cover;
        var image = await Task.Run(() =>
        {
            foreach (var link in row.Files)
            {
                ct.ThrowIfCancellationRequested();
                var localCover = link.Movie.DisplayCover;
                if (localCover != "" && Artwork.Display(localCover, 640) is { } photo)
                    return photo;
            }
            if (url != "" && cache.Cover(url) is { } bytes)
                return Decode(bytes);
            return null;
        }, ct);
        ct.ThrowIfCancellationRequested();
        if (image == null && url != "")
        {
            var bytes = await source.GetFilmCover(url, ct);
            ct.ThrowIfCancellationRequested();
            image = await Task.Run(() =>
            {
                var photo = Decode(bytes, checkedImage: true);
                if (photo != null)
                    cache.SaveCover(url, bytes, ct);
                return photo;
            }, ct);
        }
        return image;
    }
    async Task Picture(FilmRow row, Image target, CancellationToken ct)
    {
        var key = ImageKey(row);
        if (seen.TryGetValue(key, out var picture))
        {
            target.Source = picture;
            return;
        }
        // New pages of metadata should not restart transfers for covers still on screen.
        bool first = !fetching.TryGetValue(key, out var request);
        if (request == null)
        {
            var token = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            fetching[key] = request = new(token, LoadImage(row, token.Token));
        }
        try
        {
            var image = await request.Data;
            if (ct.IsCancellationRequested || closed)
                return;
            if (image == null)
            {
                target.Hint("공개된 표지가 없습니다.");
                return;
            }
            target.Source = image;
            if (seen.Count >= 36)
                seen.Remove(seen.Keys.First());
            seen[key] = image;
        }
        catch (Exception) when (ct.IsCancellationRequested) { }
        catch (Exception)
        {
            if (!closed)
                target.Hint("표지를 불러오지 못했습니다. 작품 정보는 확인할 수 있습니다.");
        }
        finally
        {
            if (first)
            {
                if (fetching.GetValueOrDefault(key) == request)
                    fetching.Remove(key);
                request.Job.Dispose();
            }
        }
    }
}


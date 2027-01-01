using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Automation;
using static MoaPlay.Ui;

namespace MoaPlay;

internal sealed class VideoTile : Border
{
    readonly Shell shell;
    internal readonly Movie Movie;
    readonly bool list;
    readonly TitleGroup? group;
    double Progress => group is { Parts: true } && PartPosition.Of(group.Resolve(shell.Db)) is { Total: > 0 } at ?
        Math.Clamp(at.Elapsed / at.Total, 0, 1) : Movie.Progress;
    internal bool Previewing => hover && (preview != null || live.Source != null);
    readonly Grid cover = GridOf();
    readonly Image photo = new() { Stretch = Stretch.UniformToFill };
    readonly Image live = new() { Stretch = Stretch.UniformToFill };
    readonly Border time = Badge(""), quality = Badge(""), watch = Badge("", Green), hoverTag = Badge("미리보기", Green);
    readonly Border played = new() { Background = Paint(Green), Height = 3, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom };
    readonly Grid seek = GridOf();
    readonly Border seekFill = new() { Height = 4, Background = Paint(Green), HorizontalAlignment = HorizontalAlignment.Left };
    readonly Button favorite;
    readonly TextBlock missing = Txt("", 13, Soft, true);
    readonly CancellationToken ct;
    CancellationTokenSource? preview;
    Point? origin;
    bool loading, hover;
    double ratio = -1;
    // Resolve at button release, never from a previous hover sample.
    internal static double? CoverPoint(Point point, double width, double height, double duration, bool enabled)
        => enabled && width > 0 && height > 0 && duration > 1 && point.Y >= height * .70 && point.Y <= height &&
           point.X >= 0 && point.X <= width ? Math.Clamp(point.X / width, 0, .99) * duration : null;

    public VideoTile(Shell owner, Movie m, bool asList, CancellationToken token)
    {
        shell = owner;
        Movie = m;
        list = asList;
        group = owner.FoldCards ? owner.Db.GroupFor(m.Key) : null;
        ct = token;
        Background = Paint(Card);
        BorderBrush = Paint("#282F3A");
        BorderThickness = new(1);
        CornerRadius = new(11);
        AutomationProperties.SetName(this, group?.Name ?? m.DisplayTitle);
        var layout = GridOf(list ? "182 * 132 a" : "*", list ? "*" : "a a");
        Child = layout;
        cover.Background = Paint("#212835");
        cover.Cursor = Cursors.Hand;
        cover.Put(Ui.Icon("library", 34, "#455368").At(HorizontalAlignment.Center));
        cover.Put(photo);
        if (m.Online is { } work)
        {
            string code = work.SourceCode.StartsWith("cid=") ? work.ProductId : work.SourceCode;
            var product = cover.Put(Badge(code, White).At(HorizontalAlignment.Left, VerticalAlignment.Bottom).Space(8, 0, 0, 8));
            product.MaxWidth = asList ? 84 : 128;
            product.Hint(work.SourceCode + "   ·   " + (m.KeepWording ? work.RawTitle : m.Words.Title(work)));
            ((TextBlock)product.Child).TextTrimming = TextTrimming.CharacterEllipsis;
        }
        cover.Put(live);
        RenderOptions.SetBitmapScalingMode(photo, BitmapScalingMode.HighQuality);
        RenderOptions.SetBitmapScalingMode(live, BitmapScalingMode.LowQuality);
        cover.Put(played);
        cover.Put(time.At(HorizontalAlignment.Right, VerticalAlignment.Bottom).Space(0, 0, 8, 8));
        cover.Put(Row(quality, watch.Space(4)).At(HorizontalAlignment.Left, VerticalAlignment.Top).Space(8, 8));
        cover.Put(hoverTag.At(HorizontalAlignment.Left, VerticalAlignment.Bottom).Space(8, 0, 0, 8));
        hoverTag.ShowIf(false);
        var sub = cover.Put(Badge("CC", White).At(HorizontalAlignment.Left, VerticalAlignment.Top).Space(owner.SelectingCaptions ? 10 : 8, owner.SelectingCaptions ? 44 : 34));
        sub.ShowIf(m.Captioned && !list);
        missing.Text = m.Unavailable ? "파일 연결 필요" : "";
        missing.HorizontalAlignment = HorizontalAlignment.Center;
        var error = cover.Put(Box(missing, "#C611151B", 6, null, 7).At(HorizontalAlignment.Center));
        error.ShowIf(m.Unavailable);
        favorite = IconBtn("heart", "즐겨찾기", () =>
        {
            shell.ToggleFavorite(m);
            UpdateHeart();
        }, 30);
        favorite.Background = Paint("#99080A0E");
        cover.Put(favorite.At(HorizontalAlignment.Right, VerticalAlignment.Top).Space(0, 8, owner.Scope == Section.Watching && m.OnWatchingList ? 43 : 8));
        UpdateHeart();
        Button? sceneBadge = null;
        if (m.Scenes.Length > 0)
        {
            sceneBadge = Btn(Row(Ui.Icon("bookmark", 13, Amber, true).Space(0, 0, 4), Txt(m.Scenes.Length.ToString("N0"), 12, White, true)),
                () => { StopPreview(); shell.OpenMovie(m, scenes: true); }, "ghost", null, 26);
            sceneBadge.Background = Paint("#DB101720");
            sceneBadge.Padding = new(7, 2, 7, 2);
            sceneBadge.Hint($"북마크 {m.Scenes.Length}개 열기");
            cover.Put(sceneBadge.At(HorizontalAlignment.Right, VerticalAlignment.Top).Space(0, 10, owner.Scope == Section.Watching && m.OnWatchingList ? 78 : 43));
        }
        Button? hideFromWatching = null;
        if (owner.Scope == Section.Watching && m.OnWatchingList)
        {
            hideFromWatching = IconBtn("x", "이어보기에서만 제거", () =>
            {
                StopPreview();
                shell.ChangeOneHistory(m, WatchChange.Hide);
            }, 30, White, 17);
            hideFromWatching.Background = Paint("#C111151B");
            cover.Put(hideFromWatching.At(HorizontalAlignment.Right, VerticalAlignment.Top).Space(0, 8, 8));
        }
        Button? groupButton = null;
        if (group != null)
        {
            string text = group.Parts ? $"총 {group.Keys.Length}부" : $"버전 {group.Keys.Length}개";
            groupButton = cover.Put(Btn(text, () => { StopPreview(); shell.OpenGroup(group); }, "active", null, 25)
                .At(HorizontalAlignment.Left, VerticalAlignment.Top).Space(!list && m.Captioned ? 54 : 8, 36));
            groupButton.FontSize = 12;
            groupButton.Padding = new(8, 2, 8, 2);
            groupButton.Background = Paint("#EC154A40");
            groupButton.Hint(group.Kind + " 선택 및 관리");
        }
        cover.Put(seek.At(HorizontalAlignment.Stretch, VerticalAlignment.Bottom));
        seek.Height = 4;
        seek.Background = Paint("#70676F78");
        seek.Put(seekFill);
        seek.ShowIf(false);
        cover.SizeChanged += (_, _) =>
        {
            var r = cover.RenderSize;
            cover.Clip = new RectangleGeometry(new Rect(0, 0, r.Width, r.Height), list ? 7 : 10, list ? 7 : 10);
            played.Width = r.Width * Progress;
        };
        cover.MouseEnter += (_, e) =>
        {
            hover = true;
            origin = e.GetPosition(cover);
            favorite.ShowIf(true);
            Schedule(-1, 360);
        };
        cover.MouseLeave += (_, _) => StopPreview();
        cover.MouseMove += (_, e) =>
        {
            if (!hover || !shell.Db.Settings.Preview || m.Duration <= 1 || m.Unavailable || !shell.IsActive)
                return;
            var p = e.GetPosition(cover);
            if (p.Y < cover.ActualHeight * .7 || cover.ActualWidth < 1)
            {
                if (ratio >= 0)
                {
                    ratio = -1;
                    seek.ShowIf(false);
                    hoverTag.ShowIf(false);
                    Schedule(-1, 240);
                }
                origin = null;
                return;
            }
            if (origin.HasValue && Math.Abs(p.X - origin.Value.X) < 8)
                return;
            var location = Math.Clamp(p.X / cover.ActualWidth, 0, .99);
            if (Math.Abs(location - ratio) < .032)
                return;
            ratio = location;
            seekFill.Width = cover.ActualWidth * location;
            seek.ShowIf(true);
            ((TextBlock)hoverTag.Child).Text = Times.Clock(m.Duration * location);
            hoverTag.ShowIf(true);
            Schedule(location, 140);
        };
        cover.MouseLeftButtonUp += (_, e) =>
        {
            if (e.Handled || favorite.IsMouseOver || hideFromWatching?.IsMouseOver == true || sceneBadge?.IsMouseOver == true || groupButton?.IsMouseOver == true)
                return;
            double? start = CoverPoint(e.GetPosition(cover), cover.ActualWidth, cover.ActualHeight, m.Duration,
                shell.Db.Settings.Preview && !m.Unavailable);
            StopPreview();
            e.Handled = true;
            shell.PlayCard(m, start);
        };
        MouseRightButtonUp += (_, e) => { e.Handled = true; StopPreview(); shell.More(m); };
        MouseEnter += (_, _) => BorderBrush = Paint("#47695F");
        MouseLeave += (_, _) => BorderBrush = Paint("#282F3A");
        Unloaded += (_, _) => StopPreview();
        layout.Put(cover);
        var name = Txt(group?.Name ?? m.DisplayTitle, list ? 16 : 15, White, true).Hint(group?.Name ?? m.DisplayTitle);
        name.Cursor = Cursors.Hand;
        name.MouseLeftButtonUp += (_, _) => shell.PlayCard(m);
        var metadata = shell.ActorLinks(m, list);
        var stars = new Stars(m.Rating, n => shell.SetRating(m, n), list ? 22 : 20);
        var views = Row(Ui.Icon("play", 12, Dim).Space(0, 0, 4), Txt($"{m.Plays:N0}회", 12.5, Soft)).Hint("재생수   ·   " + m.WatchLabel);
        var more = IconBtn("more", "영상 메뉴", () => shell.More(m), 28, Soft, 19);
        var info = IconBtn("info", "작품 정보 · FANZA 조회", () => shell.ShowWork(shell, m), 28, m.HasMatch ? Green : m.MatchNote != "" ? Amber : Soft, 17);
        if (m.TagNames.Length > 0)
            info.Hint("작품 정보 · FANZA 조회\n" + string.Join("  ", m.TagNames.Take(9).Select(s => "#" + s)));
        var detail = IconBtn("edit", "영상 정보 편집", () => shell.Edit(m), 29, Soft, 16);
        if (!list)
        {
            var meta = layout.Put(GridOf("* a a", "a a a").Space(13, 10, 6, 8), 0, 1);
            meta.Put(name.Space(0, 0, 4), 0, 0, 2);
            meta.Put(more, 2);
            meta.Put(metadata.Space(0, 2, 5, 5), 0, 1, 2);
            meta.Put(info, 2, 1);
            meta.Put(stars.Space(-2, 0, 0, 0), 0, 2);
            meta.Put(views.Space(4, 0, 7, 0).At(HorizontalAlignment.Right), 1, 2);
            meta.Put(detail, 2, 2);
        }
        else
        {
            cover.Margin = new(8, 8, 0, 8);
            cover.Height = 98;
            var meta = layout.Put(Col().Space(17, 0, 14).At(HorizontalAlignment.Stretch), 1);
            meta.Put(name);
            meta.Put(metadata.Space(0, 7, 0, 6));
            var tags = meta.Put(Txt("", 13, Green));
            foreach (var tag in m.LinkedTags())
            {
                var run = new System.Windows.Documents.Run("#" + tag.Name)
                {
                    Foreground = Paint(m.Options?.Tags.Ink(tag.Sources) ?? Green),
                    Cursor = Cursors.Hand,
                    ToolTip = "#" + tag.Name + " 태그의 영상 보기"
                };
                run.MouseLeftButtonUp += (_, e) =>
                {
                    if (shell.SelectingCaptions) return;
                    e.Handled = true;
                    shell.ClearFilters();
                    shell.ChooseIndex("태그", tag.Name);
                };
                if (tags.Inlines.Count != 0) tags.Inlines.Add("    ");
                tags.Inlines.Add(run);
            }
            var marks = layout.Put(Col().At(HorizontalAlignment.Left), 2);
            marks.Put(stars);
            marks.Put(views.Space(2, 8));
            var menu = layout.Put(Row().Space(0, 0, 12), 3);
            menu.Put(info.Space(0, 0, 4));
            menu.Put(IconBtn("cc", m.Captioned ? "자막 편집" : "자막 만들기", () => shell.OpenMovie(m, true), 33, m.Captioned ? Green : Soft, 18));
            menu.Put(detail.Space(3, 0, 4));
            menu.Put(more);
        }
        UpdateLabels();
    }
    void UpdateHeart()
    {
        if (favorite.Tag is not bool previous || previous != Movie.Favorite)
        {
            favorite.Tag = Movie.Favorite;
            favorite.Content = Ui.Icon("heart", 18, Movie.Favorite ? "#FF879B" : White, Movie.Favorite);
        }
        favorite.ShowIf(Movie.Favorite || hover);
    }
    void UpdateLabels()
    {
        ((TextBlock)time.Child).Text = Movie.LengthLabel;
        time.ShowIf(Movie.Duration > 0);
        ((TextBlock)quality.Child).Text = Movie.Quality;
        quality.ShowIf(!shell.SelectingCaptions && !list && Movie.Quality != "");
        ((TextBlock)watch.Child).Text = Movie.WatchLabel;
        watch.ShowIf(!shell.SelectingCaptions && Movie.ViewingState != WatchState.Unseen);
        watch.ToolTip = Movie.HasPosition ? "마지막 위치   " + Times.Clock(Movie.Resume) : Movie.WatchLabel;
        played.Width = cover.ActualWidth * Progress;
        if (group is { Parts: true })
        {
            var at = PartPosition.Of(group.Resolve(shell.Db));
            if (at.Total > 0)
            {
                ((TextBlock)time.Child).Text = Times.Clock(at.Total);
                time.ShowIf(true);
                time.Hint($"전체 {Times.Clock(at.Total)}   ·   {at.Part + 1}부 {Times.Clock(at.Offset)}부터");
            }
        }
    }
    public void Fit(double width, bool last)
    {
        Width = Math.Max(160, width);
        Margin = new(0, 0, last || list ? 0 : 16, list ? 10 : 16);
        if (!list)
            cover.Height = Math.Round((Width - 2) * 9 / 16);
    }
    internal async void BeginLoad()
    {
        if (Movie.NeedsFileCheck || Movie.DetachedFrom != null)
        {
            SetWarning(Movie.NeedsFileCheck ? "교체된 파일 확인" : "이전 영상 · 연결 필요");
            return;
        }
        if (loading || ct.IsCancellationRequested)
            return;
        loading = true;
        try
        {
            var snapshot = Movie.Copy();
            var result = await Task.Run(() => Media.LoadCard(snapshot, ct), ct);
            if (ct.IsCancellationRequested || !ReferenceEquals(shell.Db.FindMovie(snapshot.Key), Movie)
                || Movie.FilePath != snapshot.FilePath || Movie.Stamp != snapshot.Stamp || Movie.CoverStamp != snapshot.CoverStamp)
                return;
            if (result.Replaced || Movie.NeedsFileCheck || Movie.DetachedFrom != null)
            {
                if (!Movie.NeedsFileCheck && Movie.DetachedFrom == null)
                {
                    Movie.NeedsFileCheck = Movie.Unavailable = true;
                    shell.Db.Save(Movie);
                    shell.FileStateChanged();
                }
                SetWarning("교체된 파일 확인");
                return;
            }
            photo.Source = result.Image;
            bool changed = Movie.Unavailable != result.Missing;
            if (Movie.Duration > 0 && Movie.Duration != snapshot.Duration)
                result = result with
                {
                    Duration = Movie.Duration,
                    Width = Movie.Width,
                    Height = Movie.Height
                };
            if (result.Learned != null || Movie.Duration != result.Duration || Movie.Width != result.Width || Movie.Height != result.Height || Movie.Unavailable != result.Missing)
            {
                Movie.FileSample ??= result.Learned;
                Movie.Duration = result.Duration;
                Movie.Width = result.Width;
                Movie.Height = result.Height;
                Movie.Unavailable = result.Missing;
                shell.Db.Save(Movie);
                if (changed)
                    shell.FileStateChanged();
            }
            if (result.Missing)
                SetWarning("파일 연결 필요");
            else if (result.Image == null)
                SetWarning("미리보기 없음");
            else
                ((Border)missing.Parent).ShowIf(false);
            UpdateLabels();
        }
        catch (OperationCanceledException) { }
        catch (Exception) { if (!ct.IsCancellationRequested) SetWarning("미리보기 없음"); }
    }
    void SetWarning(string text)
    {
        missing.Text = text;
        ((Border)missing.Parent).ShowIf(true);
    }
    async void Schedule(double at, int delay)
    {
        if (!shell.Db.Settings.Preview || Movie.Unavailable || ct.IsCancellationRequested)
            return;
        if (preview != null)
            _ = preview.CancelAsync();
        var current = preview = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = current.Token;
        try
        {
            await Task.Delay(delay, token);
            if (!hover || !shell.IsActive)
                return;
            double start = Math.Clamp((at >= 0 ? at : .18) * Movie.Duration, 0, Math.Max(0, Movie.Duration - 1));
            var buffer = new WriteableBitmap(Media.W, Media.H, 96, 96, PixelFormats.Bgra32, null);
            bool first = true;
            await Media.Animate(Movie.FilePath, start, pixels =>
            {
                token.ThrowIfCancellationRequested();
                buffer.WritePixels(new Int32Rect(0, 0, Media.W, Media.H), pixels, Media.W * 4, 0);
                if (first)
                {
                    live.Source = buffer;
                    first = false;
                    ((TextBlock)hoverTag.Child).Text = at < 0 ? "미리보기" : Times.Clock(start);
                    hoverTag.ShowIf(true);
                }
            }, token);
        }
        catch (OperationCanceledException) { }
        catch (Exception) { if (!token.IsCancellationRequested) { live.Source = null; hoverTag.ShowIf(false); } }
        finally
        {
            if (preview == current)
                preview = null;
            current.Dispose();
        }
    }
    public void StopPreview()
    {
        if (!hover && preview == null && live.Source == null && ratio < 0)
            return;
        hover = false;
        origin = null;
        ratio = -1;
        if (preview != null)
            _ = preview.CancelAsync();
        live.Source = null;
        hoverTag.ShowIf(false);
        seek.ShowIf(false);
        UpdateHeart();
    }
}


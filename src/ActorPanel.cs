using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Media;
using System.Diagnostics;
using static MoaPlay.Ui;

namespace MoaPlay;

internal sealed partial class ActorPanel
{
    readonly Shell home;
    readonly Library db;
    readonly bool canGo, preview;
    internal readonly Sheet Sheet;
    readonly StackPanel view;
    readonly Button reload, edit, link, all;
    readonly TextBlock note;
    internal Performer Person
    {
        get; private set;
    }
    internal bool Changed
    {
        get; private set;
    }
    internal string ShowAll { get; private set; } = "";
    internal Movie? Play
    {
        get; private set;
    }
    CancellationTokenSource? loading;
    bool closed;
    int filmPage;
    internal ActorPanel(Shell root, Window owner, Performer person, bool canNavigate, bool draft = false)
    {
        home = root;
        db = root.Db;
        canGo = canNavigate && !draft;
        preview = draft;
        Person = person;
        Sheet = new Sheet(owner, draft ? "배우 프로필 미리보기" : "배우 프로필", Math.Min(778, SystemParameters.WorkArea.Width - 40));
        note = Sheet.Body.Put(Txt("", 13, Green, false, true).Space(0, 0, 0, 10));
        note.ShowIf(false);
        view = Sheet.Body.Put(Col());
        reload = Sheet.Option("FANZA 갱신", () => _ = Fetch(true), false, "ghost");
        edit = Sheet.Option("프로필 편집", Edit);
        link = Sheet.Option("활동명 묶기", Manage);
        Sheet.Option("닫기");
        all = Sheet.Option("출연 영상 보기", () => { ShowAll = Person.Key; Sheet.Close(); }, true);
        Sheet.Closed += (_, _) => { closed = true; loading?.Cancel(); };
        Render();
        Sheet.Loaded += (_, _) =>
        {
            if (!preview && db.Settings.AutoProfiles && db.Settings.AutoCatalog && !home.CatalogJobs.Busy &&
                home.CatalogJobs.Profiles != null && Person.Pending(db.Settings.CatalogPhotos, opening: true).Length > 0)
                _ = Fetch(false);
        };
    }
    void Status(string text, string color = Green)
    {
        note.Text = text;
        note.Foreground = Paint(color);
        note.ShowIf(text != "");
    }
    void Sync(string key)
    {
        Changed = true;
        if (db.ActorsIndex.Find(key) is not { } current)
        {
            if (Sheet.IsVisible)
                Sheet.Close();
            return;
        }
        Person = current;
        filmPage = 0;
        Render();
    }
    internal async Task Fetch(bool force)
    {
        if (preview || closed)
            return;
        if (loading != null)
        {
            loading.Cancel();
            return;
        }
        if (home.CatalogJobs.Profiles is not { } client || home.CatalogJobs.Busy || home.importing != null)
        {
            Status("스캔이나 작품 정보 조회가 끝난 뒤에 갱신할 수 있습니다.", Amber);
            return;
        }
        var ids = force ? Person.Ids.Where(db.ActorsIndex.ActiveIds.Contains).ToArray() : Person.Pending(db.Settings.CatalogPhotos, opening: true);
        if (ids.Length == 0)
            return;
        using var job = loading = new CancellationTokenSource();
        reload.Content = "조회 중지";
        edit.IsEnabled = link.IsEnabled = false;
        Sheet.Warn("");
        try
        {
            var result = await ProfileLoad.Run(db, client, ids, (i, n) =>
            {
                if (!closed)
                    Status("FANZA에서 배우 프로필을 받는 중입니다" + (n > 1 ? $"   {i:N0} / {n:N0}" : ""));
            }, job.Token);
            if (closed)
                return;
            if (result.Stored > 0)
                Sync(Person.Key);
            Status(result.Text, result.Error != "" || result.Unavailable > 0 || result.MissingPhotos > 0 ? Amber : Green);
        }
        catch (Exception ex) { Paths.Log("profile", ex); if (!closed) Status("배우 정보를 갱신하지 못했습니다. 저장된 프로필은 유지됩니다.", Amber); }
        finally
        {
            loading = null;
            if (!closed)
            {
                reload.Content = "FANZA 갱신";
                edit.IsEnabled = link.IsEnabled = true;
            }
        }
    }
    void Manage()
    {
        if (preview || loading != null)
            return;
        var manager = new ActorLinker(home, Sheet, Person);
        manager.Sheet.ShowForm();
        if (manager.Changed || !ReferenceEquals(db.ActorsIndex.Find(Person.Key), Person))
        {
            Sync(manager.Current.Key);
            Status("활동명과 출연 영상 목록을 갱신했습니다.");
        }
    }
    void Edit()
    {
        if (preview || loading != null)
            return;
        if (!ReferenceEquals(db.ActorsIndex.Find(Person.Key), Person))
            Sync(Person.Key);
        if (closed)
            return;
        var form = Editor();
        if (form.ShowForm() == true)
        {
            Sync(Person.Key);
            Status("프로필을 저장했습니다.");
        }
    }
    static void Enlarge(Window parent, string file, string title)
    {
        var s = new Sheet(parent, title, Math.Min(618, SystemParameters.WorkArea.Width - 48));
        var photo = new Image { Source = Artwork.Display(file, 1080), MaxHeight = Math.Max(180, SystemParameters.WorkArea.Height - 270), Stretch = Stretch.Uniform };
        s.Body.Put(photo);
        s.Option("닫기");
        s.ShowForm();
    }
    internal static Border Photo(Window owner, string path, double height, bool visible = true)
    {
        var holder = GridOf();
        holder.Height = height;
        var photo = visible ? Artwork.Display(path, 420) : null;
        if (photo != null)
        {
            var img = holder.Put(new Image { Source = photo, Stretch = Stretch.Uniform, Cursor = Cursors.Hand });
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            img.Hint("사진 크게 보기");
            img.MouseLeftButtonUp += (_, e) => { e.Handled = true; Enlarge(owner, path, "배우 사진"); };
            holder.Put(Box(Ui.Icon("full", 14, White), "#B3121721", 6, null, 6).At(HorizontalAlignment.Right, VerticalAlignment.Bottom).Space(0, 0, 6, 6)).IsHitTestVisible = false;
        }
        else
        {
            var fallback = holder.Put(Col().At(HorizontalAlignment.Center));
            fallback.Put(Ui.Icon("person", Math.Min(52, height / 3), Green).At(HorizontalAlignment.Center));
            if (height > 100)
                fallback.Put(Txt(visible ? "사진 없음" : "사진 표시 꺼짐", 12.5, Soft).At(HorizontalAlignment.Center).Space(0, 11));
        }
        return Box(holder, "#10151D", 11, Line, 4);
    }
    void Source(string id)
    {
        if (!ActorKey.ValidId(id))
            return;
        try
        {
            string url = "https://www.dmm.co.jp/digital/videoa/-/list/=/article=actress/id=" + id + "/";
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch { Sheet.Warn("기본 브라우저에서 배우 페이지를 열지 못했습니다."); }
    }
    void Spellings()
    {
        var s = new Sheet(Sheet, "이름과 활동명", 536);
        s.Body.Put(Txt("아래 이름으로 같은 배우의 출연 영상을 검색할 수 있습니다.", 13.5, Soft, false, true));
        foreach (var member in Person.Members)
        {
            s.Body.Put(Rule().Space(0, 16, 0, 13));
            s.Body.Put(Txt(member.Name + (member.Id == "" ? "   ·   직접 등록" : "   ·   FANZA " + member.Id), 15, Green, true, true));
            var options = s.Body.Put(new WrapPanel().Space(0, 9));
            foreach (var spell in member.Aliases.Distinct(StringComparer.OrdinalIgnoreCase).Take(400))
            {
                var text = Txt(spell, 13.5, White, false, true);
                text.MaxWidth = 404;
                var badge = Box(text, Surface, 7, null, 8);
                options.Put(badge.Space(0, 0, 6, 6));
            }
        }
        s.Option("닫기");
        s.ShowForm();
    }
    void Render()
    {
        view.Children.Clear();
        var actor = Person;
        bool photos = db.Settings.CatalogPhotos;
        all.ShowIf(canGo);
        all.Content = $"보유 영상 {actor.Films.Length:N0}개 보기";
        edit.ShowIf(!preview);
        link.ShowIf(!preview);
        reload.ShowIf(!preview && actor.Ids.Length > 0 && home.CatalogJobs.Profiles != null);
        link.Content = actor.Members.Length > 1 ? "활동명 관리" : "활동명 묶기";
        if (preview)
            Status("작품을 적용하기 전입니다. 이 화면에서는 프로필을 저장하지 않습니다.", Soft);
        var main = view.Put(GridOf("192 *").Space(0, 3));
        var photo = main.Put(Photo(Sheet, actor.Picture, 221, photos).At(HorizontalAlignment.Stretch, VerticalAlignment.Top));
        var right = main.Put(Col().Space(22, 0).At(HorizontalAlignment.Stretch, VerticalAlignment.Top), 1);
        var head = right.Put(GridOf("* a a"));
        head.Put(Head(actor.Name, 24).Hint(actor.Name));
        var alias = head.Put(Btn("모든 이름  ›", Spellings, "active", null, 30), 1);
        alias.Padding = new(11, 1, 11, 2);
        alias.FontSize = 12.5;
        if (!preview && home.CatalogJobs.Films != null)
        {
            var releases = head.Put(ActionBtn("grid", "FANZA 출연작", BrowseFilms, "primary", 32).Space(8), 2);
            releases.Padding = new(12, 1, 12, 2);
            releases.Hint("보유한 영상과 아직 없는 작품을 함께 보기");
        }
        if (!preview)
        {
            var interest = right.Put(GridOf("a *").Space(0, 9));
            var follow = interest.Put(Btn("", null, "active", null, 30));
            var status = interest.Put(Txt("", 12.5, Soft, false, true).Space(10), 1);
            void PaintInterest()
            {
                bool on = db.Follows(actor.Key);
                follow.Content = on ? "관심 배우 해제" : "관심 배우 등록";
                status.Text = on ? actor.FilmIds.Length == 0 ? "출연작 번호를 연결하면 신작을 확인할 수 있습니다." :
                    "관심 배우·찜에서 새 출연작을 모아 봅니다." : "관심 배우의 새 출연작을 한곳에서 확인하세요.";
            }
            follow.Click += (_, _) =>
            {
                try
                {
                    if (db.Follows(actor.Key)) db.Unfollow(actor.Key);
                    else db.Follow(actor);
                    PaintInterest();
                    home.WatchBadge();
                }
                catch (Exception ex) { Sheet.Warn(ex.Message); }
            };
            PaintInterest();
        }
        if (actor.InfoLine != "")
            right.Put(Txt(actor.InfoLine, 14.5, Soft, true, true).Space(0, 5));
        if (actor.Alternatives.Length > 0)
        {
            var other = right.Put(GridOf("a *").Space(0, 10));
            other.Put(Txt("다른 활동명", 12.5, Green, true).Space(0, 0, 12, 0));
            string list = string.Join("   ·   ", actor.Alternatives);
            other.Put(Txt(list, 13.5, White).Hint(list), 1);
        }
        right.Put(Rule().Space(0, 15, 0, 10));
        void LineOf(string name, string val)
        {
            if (val == "")
                return;
            var row = right.Put(GridOf("84 *").Space(0, 0, 0, 7));
            row.Put(Txt(name, 13, Dim, true));
            row.Put(Txt(val, 13.5, White, false, true), 1);
        }
        LineOf("읽는 법", actor.Official?.Ruby.Length > 0 ? Spelling.Simple(actor.Official.Ruby) : "");
        LineOf("생년월일", actor.Birthday);
        LineOf("출신지", actor.Origin);
        if (actor.Facts is { } facts)
        {
            LineOf("키", facts.Height != "" ? facts.Height + " cm" : "");
            LineOf("신체 정보", facts.Sizes);
        }
        var labels = right.Put(new WrapPanel().Space(0, 3));
        foreach (var id in actor.Ids.Take(8))
        {
            var source = labels.Put(Btn("FANZA  " + id + "  ↗", () => Source(id), "chip", null, 28).Space(0, 0, 6, 4));
            source.Padding = new(9, 2, 9, 2);
            source.FontSize = 12.5;
            source.Hint("기본 브라우저에서 FANZA 배우 페이지 열기");
        }
        if (actor.Ids.Length == 0 && !preview)
            labels.Put(Badge("직접 등록", Green, Deep).Space(0, 0, 6, 4));
        if (!preview && actor.Primary.Id == "" && home.CatalogJobs.Profiles != null && home.CatalogJobs.Films != null)
        {
            string sourceId = actor.Primary.Edit.BrowseId;
            var pick = labels.Put(Btn(sourceId == "" ? "출연작 번호 연결" : "출연작 번호  " + sourceId + "  ·  변경",
                () => SetFilmSource(), "chip", null, 28).Space(0, 0, 6, 4));
            pick.Padding = new(9, 2, 9, 2);
            pick.FontSize = 12.5;
            pick.Hint("출연작을 찾을 때 사용할 FANZA 배우 번호 설정");
        }
        if (actor.Primary.Edit.Photo != "" && photos)
            labels.Put(Badge("내 사진", Green, Deep).Space(0, 0, 6, 4));
        if (actor.Members.Length > 1)
            labels.Put(Badge($"활동명 {actor.Members.Length}개 연결", Green, Deep).Space(0, 0, 6, 4));
        if (actor.Bio != "")
        {
            var text = view.Put(Txt(actor.Bio, 14, Soft, false, true).Space(0, 13));
            text.LineHeight = 21;
        }
        if (preview)
            return;
        if (actor.Ids.Length == 0 && actor.Bio == "")
            view.Put(Txt("프로필 편집에서 사진과 소개를 넣거나 활동명 묶기로 등록된 다른 이름을 연결할 수 있습니다.", 13, Soft, false, true).Space(0, 12));
        else if (photos && actor.Picture == "" && actor.Ids.Length > 0)
            view.Put(Txt("프로필 편집에서 직접 사진을 선택할 수 있습니다.", 12.5, Dim, false, true).Space(0, 10));
        var metrics = GridOf("* * * *");
        view.Put(Box(metrics, Surface, 10).Space(0, 17));
        void Metric(int col, string label, string value)
        {
            var entry = metrics.Put(Col().Space(16, 11, 9, 12), col);
            entry.Put(Txt(label, 12.5, Soft));
            entry.Put(Txt(value, 16, col == 0 ? Green : White, true).Space(0, 4));
        }
        var films = actor.Films;
        Metric(0, "보유 영상", $"{films.Length:N0}개");
        Metric(1, "총 재생수", $"{actor.Plays:N0}회");
        Metric(2, "즐겨찾기", $"{films.Count(m => m.Favorite):N0}개");
        var rated = films.Where(m => m.Rating > 0).ToArray();
        Metric(3, "내 평균 별점", rated.Length == 0 ? "미평가" : $"★ {rated.Average(m => m.Rating):0.0} / 5");
        var filmArea = view.Put(Col().Space(0, 16));
        ListFilms(filmArea);
    }

    void ListFilms(StackPanel parent)
    {
        parent.Children.Clear();
        var films = Person.Films.OrderByDescending(m => m.Online?.Released ?? "").ThenByDescending(m => m.Added).ToArray();
        const int count = 3;
        int pages = Math.Max(1, (films.Length + count - 1) / count);
        filmPage = Math.Clamp(filmPage, 0, pages - 1);
        var title = parent.Put(GridOf("* a a a").Space(0, 0, 0, 9));
        title.Put(Txt("보유한 출연 영상", 15, White, true));
        if (pages > 1)
        {
            title.Put(IconBtn("left", "이전 영상", () => { filmPage--; ListFilms(parent); }, 26), 1).IsEnabled = filmPage > 0;
            title.Put(Txt($"{filmPage + 1} / {pages}", 12.5, Soft).Space(5, 0, 5), 2);
            title.Put(IconBtn("right", "다음 영상", () => { filmPage++; ListFilms(parent); }, 26), 3).IsEnabled = filmPage + 1 < pages;
        }
        int shown = Math.Min(count, films.Length - count * filmPage);
        if (shown < 1)
            return;
        var row = parent.Put(GridOf("* * *"));
        int i = 0;
        foreach (var m in films.Skip(filmPage * count).Take(count))
        {
            var card = Col();
            var cover = GridOf();
            cover.Height = 96;
            cover.Background = Paint("#10141D");
            cover.Put(Ui.Icon("library", 24, Dim).At(HorizontalAlignment.Center));
            var img = cover.Put(new Image { Stretch = Stretch.UniformToFill });
            cover.SizeChanged += (_, _) => cover.Clip = new RectangleGeometry(new Rect(0, 0, cover.ActualWidth, cover.ActualHeight), 7, 7);
            var path = File.Exists(m.CacheFile) ? m.CacheFile : m.DisplayCover;
            if (path != "")
                img.Source = Artwork.Display(path, 350);
            if (canGo)
                cover.Put(Box(Ui.Icon("play", 14, White), "#B3121721", 13, null, 6).At(HorizontalAlignment.Left, VerticalAlignment.Bottom).Space(6, 0, 0, 6));
            if (m.LengthLabel != "")
                cover.Put(Badge(m.LengthLabel).At(HorizontalAlignment.Right, VerticalAlignment.Bottom).Space(0, 0, 6, 6));
            card.Put(cover);
            card.Put(Txt(m.DisplayTitle, 13.5, White, true).Space(3, 7, 3));
            var asName = m.ActorLines().FirstOrDefault(l => l.Key == Person.Key)?.As ?? "";
            string date = m.Online?.Released ?? "";
            var info = string.Join("   ·   ", new[] { m.Code, asName != Person.Name ? asName : date }.Where(x => x != ""));
            card.Put(Txt(info != "" ? info : $"재생 {m.Plays:N0}회", 12, asName != Person.Name ? Green : Dim).Space(3, 3, 3));
            if (canGo)
            {
                var play = Btn(card, () => { Play = m; Sheet.Close(); }, "ghost", null, 151);
                play.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                play.Padding = new(3, 3, 3, 4);
                play.Hint(m.DisplayTitle + "\n이 작품의 활동명   " + asName + "\n영상 재생");
                row.Put(play.Space(i == 0 ? 0 : 4, 0, i == 2 ? 0 : 4), i);
            }
            else
                row.Put(card.Space(4, 0, 4), i);
            i++;
        }
    }
}


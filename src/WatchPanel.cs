using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using static MoaPlay.Ui;

namespace MoaPlay;

public partial class Shell
{
    internal void ShowWatchList()
    {
        var w = new Sheet(this, "관심 배우·찜", 910);
        var header = w.Body.Put(GridOf("* a a a"));
        header.Put(Head("관심 배우와 찜한 작품", 19));
        header.Put(Txt("신작 자동 확인", 13, Soft).Space(8, 0, 8), 1);
        int[] days = [0, 1, 3, 7, 30];
        var period = header.Put(Combo(["사용 안 함", "매일", "3일마다", "7일마다", "30일마다"], Array.IndexOf(days, Db.WatchDays), 130), 2);
        var refresh = header.Put(Btn("FANZA 새로고침", null, "active", null, 36).Space(10), 3);
        w.Body.Put(Txt("앱 실행 중 관심 배우의 FANZA 번호로만 조회합니다. 처음 받은 목록을 기준으로 이후 추가된 출연작을 알려 드립니다.",
            12.5, Soft, false, true).Space(0, 10));
        var tabs = w.Body.Put(Row().Space(0, 16));
        var filters = w.Body.Put(GridOf("* a a").Space(0, 12));
        var search = Input();
        filters.Put(search.Placeholder("배우, 제목 또는 품번 검색", true));
        var who = filters.Put(Combo(["모든 배우"], 0, 170).Space(8), 1);
        var owned = filters.Put(Combo(["보유 여부 전체", "미보유", "보유 중", "확인 필요"], 0, 150).Space(8), 2);
        var status = w.Body.Put(Txt("저장된 목록을 읽고 있습니다.", 13, Green, true, true).Space(0, 10));
        var list = Col();
        var scroll = w.Body.Put(Scroll(list).Space(0, 12));
        scroll.MaxHeight = Math.Clamp(w.MaxHeight - 448, 173, 425);
        scroll.MinHeight = Math.Min(scroll.MaxHeight, 254);
        var nav = w.Body.Put(GridOf("* a a a").Space(0, 7));
        var info = nav.Put(Txt("", 12.5, Dim, false, true).Space(0, 0, 10));
        var prev = nav.Put(IconBtn("left", "이전 페이지", null, 30), 1);
        var number = nav.Put(Txt("", 13, White, true).Space(10, 0, 10), 2);
        var next = nav.Put(IconBtn("right", "다음 페이지", null, 30), 3);
        using var lifetime = new CancellationTokenSource();
        var ct = lifetime.Token;
        int tabIndex = Db.UnreadCount() > 0 ? 1 : Pref.Wishes.Count > 0 ? 2 : Pref.Followed.Count > 0 ? 0 : 4;
        int page = 0, revision = 0;
        const int size = 20;
        WatchView? view = null;
        bool filling = false;
        string result = "";
        Action? action = null;
        void Launch(Action run) { action = run; w.Finish(); }
        string[] unread = [];
        var buttons = new List<Button>();
        var seen = w.Commands.Put(Btn("검색 결과 확인 완료", null, "active").Space(8));
        seen.Click += (_, _) =>
        {
            if (view == null || unread.Length == 0) return;
            if (unread.Length > 1 && !Sheet.Confirm(w, "새 출연작 확인", $"현재 검색 결과의 새 출연작 {unread.Length:N0}편을 모두 확인한 것으로 표시할까요? 찜과 보유 상태는 유지됩니다.", "확인 완료")) return;
            Db.Seen(unread);
            view.NewIds.ExceptWith(unread);
            WatchBadge();
            Draw(true);
        };
        seen.ShowIf(false);
        w.Option("배우 찾아보기", () => Launch(() => Browse("배우")), false, "ghost");
        w.Option("닫기");
        foreach (var (label, idx) in new[] { "전체 출연작", "새 출연작", "찜한 작품", "공개 예정", "관심 배우" }.Select((s, i) => (s, i)))
            buttons.Add(tabs.Put(Btn(label, () => { tabIndex = idx; Draw(true); }, "chip", null, 33).Space(0, 0, 6)));
        void ShowMovie(Movie movie)
        {
            if (Db.FindMovie(movie.Key) is not { } current) { w.Warn("파일이 목록에서 빠졌습니다."); return; }
            Launch(() => OpenMovie(current));
        }
        void Unfollow(Following actor)
        {
            if (!Sheet.Confirm(w, "관심 배우 해제", actor.Name + " 배우의 새 출연작 확인을 중단할까요? 찜한 작품은 유지됩니다.", "해제")) return;
            Db.Unfollow(actor.Key);
            if (Pref.Followed.Count == 0) period.SelectedIndex = 0;
            WatchBadge();
            _ = LoadList();
        }
        void Artist(Following a)
        {
            var row = GridOf("a * a a a");
            row.Put(new Portrait(Pref.CatalogPhotos ? a.Profile?.Picture ?? "" : "", 45).Space(0, 0, 12));
            var body = row.Put(Col(), 1);
            body.Put(Txt(a.Name, 15, White, true));
            string label = a.Ids.Length == 0 ? "프로필에서 출연작 번호를 연결하세요." : $"연결된 번호 {a.Ids.Length:N0}개";
            body.Put(Txt($"{label}   ·   보유 영상 {a.Profile?.Films.Length ?? 0:N0}개", 12.5, Soft).Space(0, 4));
            row.Put(Btn("프로필", () => Launch(() => OpenActor(a.Key)), "ghost", null, 32), 2).IsEnabled = a.Profile != null;
            row.Put(Btn("출연작", () =>
            {
                tabIndex = 0; search.Clear(); owned.SelectedIndex = 0;
                who.SelectedIndex = Array.IndexOf(view!.Actors, a) + 1; Draw(true);
            }, "active", null, 32).Space(7), 3).IsEnabled = a.Ids.Length > 0;
            row.Put(IconBtn("x", "관심 배우 해제", () => Unfollow(a), 32).Space(7), 4);
            list.Put(Box(row, Card, 9, Line, 12).Space(0, 0, 8, 7));
        }
        void Entry(FilmRow entry, bool fresh, bool wished)
        {
            var row = GridOf("116 * a a a");
            var stamp = row.Put(Col().Space(0, 0, 10));
            stamp.Put(Txt(entry.Code, 14, White, true).Hint(entry.Code));
            stamp.Put(Txt(entry.Entry.Date == "" ? "공개일 미정" : entry.Entry.Date.Replace('-', '.'), 12.5,
                view!.Upcoming(entry) ? Amber : Dim).Space(0, 3));
            var summary = Col();
            var upper = summary.Put(GridOf("a *"));
            if (fresh) upper.Put(Badge("신규", Green, Deep).Space(0, 0, 6));
            upper.Put(Txt(entry.Title, 14.5, White, true).Hint(entry.Title), 1);
            summary.Put(Txt(string.Join("    ·    ", new[] { view.Cast(entry), entry.Entry.Studio }.Where(s => s != "")), 12.5, Soft).Space(0, 4));
            void Detail() => WatchDetail(w, view!, entry, ShowMovie);
            var detail = row.Put(Btn(summary, Detail, "ghost", null, double.NaN).Space(0, 0, 10), 1);
            detail.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            detail.Padding = new(0, 3, 3, 3);
            detail.Hint(entry.Code + " 작품 정보");
            row.Put(FilmWindow.Marker(entry).Space(0, 0, 9), 2);
            var wish = row.Put(Btn(wished ? "찜 해제" : "찜하기", null, wished ? "active" : "chip", 74, 31), 3);
            wish.Padding = new(5, 1, 5, 2);
            wish.Hint(entry.Code + (wished ? " 찜 해제" : " 찜하기"));
            wish.Click += (_, _) =>
            {
                try { Db.Wish(entry.Entry, !wished); Draw(false); }
                catch (Exception ex) { w.Warn(ex.Message); }
            };
            var playable = entry.Files.Where(f => !f.Movie.Unavailable).ToArray();
            if (playable.Length == 1)
                row.Put(IconBtn("play", entry.Code + " 바로 재생", () => ShowMovie(playable[0].Movie), 34, Green).Space(5), 4);
            else row.Put(IconBtn("right", entry.Code + (playable.Length > 1 ? " 재생할 파일 선택" : " 자세히"), Detail, 34).Space(5), 4);
            list.Put(Box(row, Card, 9, Line, 12).Space(0, 0, 8, 7));
        }
        void Draw(bool reset)
        {
            if (view == null || ct.IsCancellationRequested || filling) return;
            if (reset) page = 0;
            list.Children.Clear();
            var wished = Pref.Wishes.Select(f => f.Id).ToHashSet();
            var names = new[] { "전체 출연작", $"새 출연작 {view.NewIds.Count:N0}", $"찜한 작품 {wished.Count:N0}", "공개 예정", $"관심 배우 {view.Actors.Length:N0}" };
            for (int i = 0; i < buttons.Count; i++)
            {
                buttons[i].Content = names[i];
                buttons[i].Hint(new[] { "전체 출연작", "새 출연작", "찜한 작품", "공개 예정", "관심 배우" }[i]);
                buttons[i].Background = Paint(i == tabIndex ? Green : Card);
                buttons[i].Foreground = Paint(i == tabIndex ? "#09251F" : Soft);
            }
            bool actorPage = tabIndex == 4;
            who.ShowIf(!actorPage);
            owned.ShowIf(!actorPage);
            var words = Times.Normal(search.Text).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var artists = view.Actors.Where(a => words.All(t => (a.Profile?.Search ?? Times.Normal(a.Name)).Contains(t))).ToArray();
            var chosen = who.SelectedIndex > 0 ? view.Actors[who.SelectedIndex - 1] : null;
            var source = view.Rows.Where(r => chosen == null || r.Actors.Intersect(chosen.Ids).Any())
                .Where(r => owned.SelectedIndex <= 0 || r.Scope == (FilmScope)owned.SelectedIndex)
                .Where(r => tabIndex switch
                {
                    1 => view.NewIds.Contains(r.Entry.Id), 2 => wished.Contains(r.Entry.Id),
                    3 => view.Upcoming(r), 4 => false, _ => true
                }).Where(r => words.All(t => r.Search.Contains(t) || Times.Normal(view.Cast(r)).Contains(t)));
            var rows = FilmRoster.Filter(source, FilmScope.All, tabIndex == 3 ? FilmOrder.Oldest : FilmOrder.Newest, "");
            unread = rows.Where(r => view.NewIds.Contains(r.Entry.Id)).Select(r => r.Entry.Id).ToArray();
            seen.ShowIf(unread.Length > 0);
            seen.Content = $"새 출연작 {unread.Length:N0}편 확인 완료";
            int count = actorPage ? artists.Length : rows.Length;
            int pages = Math.Max(1, (count + size - 1) / size);
            page = Math.Clamp(page, 0, pages - 1);
            number.Text = $"{page + 1:N0} / {pages:N0}";
            prev.IsEnabled = page > 0;
            next.IsEnabled = page + 1 < pages;
            if (actorPage) foreach (var a in artists.Skip(page * size).Take(size)) Artist(a);
            else foreach (var row in rows.Skip(page * size).Take(size)) Entry(row, view.NewIds.Contains(row.Entry.Id), wished.Contains(row.Entry.Id));
            if (count == 0)
            {
                string hint = search.Text != "" || !actorPage && (who.SelectedIndex > 0 || owned.SelectedIndex > 0) ? "검색어나 보유 조건을 바꿔 보세요." :
                    tabIndex == 2 ? "배우 프로필의 FANZA 출연작에서 ♡ 찜을 눌러 보세요." :
                    view.Actors.Length == 0 ? "배우 프로필에서 관심 배우 등록을 눌러 보세요." :
                    view.Names.Count == 0 ? "배우 프로필에서 출연작 번호를 먼저 연결하세요." :
                    view.Cached == 0 ? "FANZA 새로고침으로 첫 목록을 받아 보세요." :
                    tabIndex == 1 ? "모든 새 출연작을 확인했습니다." : "조건에 맞는 작품이 없습니다.";
                list.Put(Txt(hint, 14, Soft, true, true).At(HorizontalAlignment.Center).Space(0, 64));
            }
            if (reset) scroll.ScrollToTop();
            info.Text = $"저장한 출연작 목록 {view.Cached:N0} / {view.Names.Count:N0}개" +
                (view.Oldest == default ? "" : $"   ·   가장 오래된 확인 {view.Oldest.ToLocalTime():yyyy.MM.dd HH:mm}");
            if (watchRefresh == null)
                status.Text = $"{(actorPage ? $"배우 {count:N0}명" : $"작품 {count:N0}편   ·   보유 {rows.Count(r => r.Owned):N0}편   ·   미보유 {rows.Count(r => r.Scope == FilmScope.Missing):N0}편")}" +
                    (result == "" ? "" : "    |    " + result);
            period.IsEnabled = view.Actors.Length > 0;
            refresh.IsEnabled = view.Names.Count > 0 && CatalogJobs.Films != null || watchRefresh != null;
        }
        async Task LoadList()
        {
            int request = ++revision;
            try
            {
                var data = await WatchView.Read(Db, ct);
                if (ct.IsCancellationRequested || request != revision) return;
                string? key = who.SelectedIndex > 0 ? view?.Actors[who.SelectedIndex - 1].Key : null;
                view = data;
                filling = true;
                who.ItemsSource = new[] { "모든 배우" }.Concat(data.Actors.Select(a => a.Name)).ToArray();
                who.SelectedIndex = Array.FindIndex(data.Actors, a => a.Key == key) + 1;
                filling = false;
                Draw(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception ex) { if (!ct.IsCancellationRequested) { status.Text = "목록을 열 수 없습니다."; w.Warn(ex.Message); } }
        }
        var debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(175) };
        debounce.Tick += (_, _) => { debounce.Stop(); Draw(true); };
        search.TextChanged += (_, _) => { debounce.Stop(); debounce.Start(); };
        who.SelectionChanged += (_, _) => Draw(true);
        owned.SelectionChanged += (_, _) => Draw(true);
        prev.Click += (_, _) => { page--; scroll.ScrollToTop(); Draw(false); };
        next.Click += (_, _) => { page++; scroll.ScrollToTop(); Draw(false); };
        period.SelectionChanged += (_, _) =>
        {
            if (period.SelectedIndex < 0) return;
            Db.SetWatchDays(days[period.SelectedIndex]);
            if (period.SelectedIndex == 0) watchRefresh?.Cancel();
            else watchTimer.Interval = TimeSpan.FromSeconds(20);
        };
        void Checking()
        {
            refresh.Content = watchRefresh != null ? "조회 중지" : "FANZA 새로고침";
            if (watchRefresh != null) status.Text = "새 출연작을 확인하고 있습니다.";
            else _ = LoadList();
        }
        refresh.Click += async (_, _) =>
        {
            if (watchRefresh != null) { watchRefresh.Cancel(); return; }
            refresh.Content = "조회 중지";
            try
            {
                result = await CheckWatches(true, text => status.Text = text, ct);
                if (!ct.IsCancellationRequested) Draw(false);
            }
            catch (Exception ex) { if (!ct.IsCancellationRequested) w.Warn(ex.Message); }
        };
        WatchChanged += Checking;
        w.Loaded += (_, _) => { if (watchRefresh == null) Checking(); else { Checking(); _ = LoadList(); } };
        w.Closed += (_, _) => { WatchChanged -= Checking; debounce.Stop(); lifetime.Cancel(); };
        w.ShowForm();
        action?.Invoke();
    }
}

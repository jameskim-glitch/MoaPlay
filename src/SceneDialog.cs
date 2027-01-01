using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using static MoaPlay.Ui;
namespace MoaPlay;

public partial class Viewer
{
    internal bool TryMark(SceneMark value, SceneMark? previous, out string issue)
    {
        issue = "";
        if (!value.Valid || value.Start >= Movie.Duration || value.End > Movie.Duration + .001)
        {
            issue = "영상 길이 안에서 이름과 시각을 확인하세요. 반복은 0.25초 이상으로 지정합니다.";
            return false;
        }
        if (Movie.Scenes.Any(m => !ReferenceEquals(m, previous) && m.SameRange(value)))
        {
            issue = "이 위치 또는 구간에는 이미 북마크가 있습니다.";
            return false;
        }
        return ReplaceMark(previous, value, out issue);
    }
    internal bool ReplaceMark(SceneMark? previous, SceneMark? value, out string issue)
    {
        issue = "";
        try
        {
            var rows = Movie.Scenes.ToList();
            if (previous != null && !rows.Remove(previous))
            {
                issue = "북마크가 변경됐습니다. 목록을 다시 열어 주세요.";
                return false;
            }
            if (value != null)
                rows.Add(value);
            Db.StoreScenes(Movie, rows, previous, value);
        }
        catch (Exception ex) { Paths.Log("bookmark", ex); issue = "북마크를 저장하지 못했습니다. 데이터 폴더를 확인하세요."; return false; }
        RefreshScenes();
        return true;
    }
    internal void QuickMark(double at)
    {
        if (!CanScrub())
            return;
        double t = Math.Round(at, 3);
        var m = new SceneMark(t, null, "북마크 " + SceneMark.SceneTime(t)) { Saved = DateTime.UtcNow };
        Tell(TryMark(m, null, out var error) ? $"북마크 저장  ·  {Times.Clock(t)}" : error);
    }
    internal void SaveLoop()
    {
        if (loopStart is not double a || loopEnd is not double b)
        {
            Tell("반복할 구간을 먼저 지정하세요.");
            return;
        }
        WithPausedPlayer(() =>
        {
            if (EditScene(this, null, a, b))
                Tell("구간 저장 완료");
            return null;
        });
    }
    // The dialog never resumes playback while the user is still deciding.
    // A chosen command executes only after the owner is enabled again.
    void WithPausedPlayer(Func<Action?> choose)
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
        Action? next;
        try
        {
            next = choose();
        }
        finally { if (resume && player.Loaded && !closed) player.Paused = false; }
        if (!closed)
            next?.Invoke();
    }
    internal bool EditScene(Window owner, SceneMark? previous, double at, double? end)
    {
        var form = new Sheet(owner, previous != null ? "북마크 편집" : end.HasValue ? "반복 구간 저장" : "북마크 추가", 480);
        var name = Input(previous?.Name ?? ((end.HasValue ? "구간 " : "북마크 ") + SceneMark.SceneTime(at)));
        name.MaxLength = 100;
        form.Body.Put(Field("이름", name));
        var time = form.Body.Put(GridOf("* *").Space(0, 14));
        var startBox = Input(SceneMark.SceneTime(at));
        var endBox = Input(end is double b ? SceneMark.SceneTime(b) : "");
        startBox.MaxLength = endBox.MaxLength = 20;
        time.Put(Field("시작 시각", startBox).Space(0, 0, 5));
        time.Put(Field("종료 시각  ·  선택", endBox).Space(5), 1);
        var note = Input(previous?.Note ?? "");
        note.MaxLength = 500;
        var stars = Combo(["미평가", "★ 1", "★ 2", "★ 3", "★ 4", "★ 5"], previous?.Stars ?? 0);
        var detail = form.Body.Put(GridOf("* 106").Space(0, 12));
        detail.Put(Field("장면 메모", note).Space(0, 0, 8));
        detail.Put(Field("장면 별점", stars), 1);
        var tags = Input(previous?.Tags ?? "");
        var actors = Input(previous?.Actors ?? "");
        tags.MaxLength = actors.MaxLength = 1000;
        form.Body.Put(Field("장면 태그", tags.Placeholder("예시   바다, 일몰")).Space(0, 12));
        form.Body.Put(Field("장면에 등장하는 배우", actors.Placeholder("여러 이름은 쉼표로 구분")).Space(0, 12));
        form.Body.Put(Txt("한 장면만 저장할 때는 종료 시각을 비워 두세요. 종료 시각을 입력하면 해당 구간을 반복할 수 있습니다.", 13, Soft, false, true).Space(0, 12));
        form.Body.Put(Txt("영상 길이   " + SceneMark.SceneTime(Movie.Duration) + "    ·    예시   12:30, 1:02:03, 90.5", 12.5, Dim, false, true).Space(0, 8));
        form.Option("취소");
        form.Option("저장", () =>
        {
            if (string.IsNullOrWhiteSpace(name.Text))
            {
                form.Warn("북마크 이름을 입력하세요.");
                name.Focus();
                return;
            }
            if (!Subs.Seconds(startBox.Text, out var a))
            {
                form.Warn("시작 시각을 확인하세요.");
                startBox.Focus();
                return;
            }
            double? until = null;
            if (!string.IsNullOrWhiteSpace(endBox.Text))
            {
                if (!Subs.Seconds(endBox.Text, out double t))
                {
                    form.Warn("종료 시각을 확인하세요.");
                    endBox.Focus();
                    return;
                }
                until = t;
            }
            if (!TryMark(new(a, until, SceneMark.Label(name.Text)) { Note = SceneMark.Label(note.Text), Stars = stars.SelectedIndex,
                Actors = SceneMark.Labels(actors.Text), Tags = SceneMark.Labels(tags.Text), Plays = previous?.Plays ?? 0, Saved = previous?.Saved ?? DateTime.UtcNow }, previous, out string message))
            {
                form.Warn(message);
                return;
            }
            form.Finish();
        }, true).IsDefault = true;
        form.Loaded += (_, _) => { name.Focus(); name.SelectAll(); };
        return form.ShowForm() == true;
    }
    void TimelineOptions(object sender, MouseButtonEventArgs e)
    {
        if (seeking)
            return;
        e.Handled = true;
        double point = AdjustedPoint(PointerX(e));
        var span = Locate(point);
        if (span.Movie == Movie) OpenScenes(false, span.Local(point));
        else WithPausedPlayer(() =>
        {
            var w = new Sheet(this, $"{span.Number}부  ·  {SceneMark.SceneTime(span.Local(point))}", 460);
            w.Body.Put(Txt($"{span.Movie.DisplayTitle}   ·   작품 시각 {SceneMark.SceneTime(point)}", 14, White, true, true));
            Action? run = null;
            w.Option("닫기");
            w.Option("북마크 추가", () =>
            {
                if (SaveGlobalPoint(point, out var why)) w.Finish();
                else w.Warn(why);
            }, false, "active");
            w.Option("이동", () => { run = () => JumpGlobal(point); w.Finish(); }, true);
            w.ShowForm();
            return run;
        });
    }
    internal void OpenScenes(bool playSelection = false, double? pointer = null)
    {
        WithPausedPlayer(() =>
        {
            double at = Math.Min(Math.Round(pointer ?? Here, 3), Math.Max(0, Math.Round(Movie.Duration - .001, 3)));
            var win = new Sheet(this, "북마크와 챕터", 682);
            int page = 0;
            var search = Input("", 36);
            var top = win.Body.Put(GridOf("* a a"));
            var point = top.Put(Col());
            point.Put(Txt(pointer.HasValue ? "선택한 위치" : "현재 위치", 12.5, Dim));
            point.Put(Txt(SceneMark.SceneTime(at), 20, Green, true).Space(0, 2));
            Action? chosen = null;
            void Choose(Action next)
            {
                chosen = next;
                win.Finish();
            }
            string action = Looping ? "반복 해제" : loopStart.HasValue ? "여기까지 반복" : "반복 시작점";
            var ab = top.Put(ActionBtn("loop", action, () =>
            {
                if (Looping)
                {
                    Choose(() => ClearLoop());
                    return;
                }
                if (loopStart is double a)
                {
                    if (at - a < .249999)
                    {
                        win.Warn("반복 시작점보다 0.25초 이상 뒤를 선택하세요.");
                        return;
                    }
                    Choose(() => PlayLoop(a, at, true));
                }
                else
                {
                    if (Movie.Duration - at < .25)
                    {
                        win.Warn("영상이 끝나기 0.25초 이상 전부터 반복할 수 있습니다.");
                        return;
                    }
                    Choose(() => { if (pointer.HasValue) SeekTo(at); BeginLoop(at); });
                }
            }, "active", 36), 1);
            ab.Hint(action + "   R");
            var add = top.Put(ActionBtn("plus", "북마크 추가", null!, "primary", 36).Space(8), 2);
            add.Hint("이름과 위치 지정  ·  재생 중 B로 바로 추가");
            var tools = win.Body.Put(GridOf("* a a a").Space(0, 14, 0, 12));
            tools.Put(search.Placeholder("북마크 이름, 챕터, 시각 검색", true).Space(0, 0, 10));
            tools.Put(IconBtn("prevframe", "현재 장면에서 이전 프레임으로   ,", () => Choose(() => StepFrame(false)), 35), 1);
            tools.Put(IconBtn("nextframe", "현재 장면에서 다음 프레임으로   .", () => Choose(() => StepFrame(true)), 35), 2);
            var automatic = tools.Put(Btn("자동 챕터", null, "active", null, 35).Space(7)
                .Hint("장면 전환을 분석하고 자동 챕터를 관리합니다."), 3);
            var bar = win.Body.Put(GridOf("* a a a").Space(0, 0, 0, 6));
            var count = bar.Put(Txt("", 13, Soft, true));
            var back = bar.Put(IconBtn("left", "이전 페이지", null, 28), 1);
            var number = bar.Put(Txt("", 12.5, Dim).Space(6, 0, 6), 2);
            var more = bar.Put(IconBtn("right", "다음 페이지", null, 28), 3);
            var rows = win.Body.Put(Col());
            const int perPage = 6;
            CancellationTokenSource? pictures = null;
            void ReleaseFrames()
            {
                pictures?.Cancel();
                pictures?.Dispose();
                pictures = null;
            }
            win.Closed += (_, _) => ReleaseFrames();
            void Render()
            {
                win.Warn("");
                ReleaseFrames();
                pictures = new();
                rows.Children.Clear();
                var query = Times.Normal(search.Text.Trim());
                var list = Movie.Scenes.Select(x => (item: x, own: true)).Concat(chapters.Select(x => (item: x, own: false)))
                    .Where(x => query == "" || Times.Normal(x.item.SearchLabel).Contains(query) || x.item.Range.Contains(query))
                    .OrderBy(x => x.item.Start).ToList();
                int pages = Math.Max(1, (list.Count + perPage - 1) / perPage);
                page = Math.Clamp(page, 0, pages - 1);
                back.IsEnabled = page > 0;
                more.IsEnabled = page < pages - 1;
                back.ShowIf(pages > 1);
                number.ShowIf(pages > 1);
                more.ShowIf(pages > 1);
                number.Text = $"{page + 1} / {pages}";
                count.Text = query == "" ? $"북마크 {Movie.Scenes.Length:N0}개   ·   챕터 {chapters.Length:N0}개" : $"검색 결과 {list.Count:N0}개";
                if (list.Count == 0)
                {
                    var empty = Col(Txt(query == "" ? "다시 보고 싶은 장면을 저장하세요" : "일치하는 장면이 없습니다.", 15, White, true),
                        Txt(query == "" ? "재생 중 B를 누르거나 위의 북마크 추가를 선택하세요." : "다른 이름이나 시각을 입력해 보세요.", 13, Soft, false, true).Space(0, 7));
                    rows.Put(Box(empty.Space(16, 20, 16, 20), "#10161D", 8, Line));
                }
                foreach (var entry in list.Skip(page * perPage).Take(perPage))
                {
                    var item = entry.item;
                    bool own = entry.own;
                    bool interval = item.End.HasValue;
                    string ink = own ? Amber : "#8ABBFF";
                    var row = GridOf("92 * a a");
                    void SelectScene(bool play)
                    {
                        if (item.Start >= Movie.Duration || item.End > Movie.Duration + .001)
                        {
                            win.Warn("지금 연결된 영상의 범위를 벗어납니다. 시각을 편집해 주세요.");
                            return;
                        }
                        Choose(() =>
                        {
                            if (own && (play || item.End.HasValue)) countOnPlay = ShelfItem.From(Movie, item);
                            if (item.End is double b)
                                PlayLoop(item.Start, b, true);
                            else
                            {
                                ClearLoop(false);
                                if (SeekTo(item.Start) && play && engine != null)
                                    engine.Paused = false;
                            }
                        });
                    }
                    var frame = new SceneFrame(Movie, item, pictures.Token, small: true) { Width = 80, Height = 45 };
                    var preview = row.Put(Btn(frame, () => SelectScene(true), "ghost", 80, 45)
                        .Hint((interval ? "썸네일로 구간 반복  " : "썸네일로 바로 재생  ") + item.Name));
                    preview.Padding = new(0);
                    var glyph = frame.Put(Box(Ui.Icon("play", 13, White, true), "#BA0D1520", 15, null, 5).At(HorizontalAlignment.Center));
                    glyph.ShowIf(false);
                    preview.MouseEnter += (_, _) => glyph.ShowIf(true);
                    preview.MouseLeave += (_, _) => glyph.ShowIf(false);
                    var main = GridOf("a * a");
                    main.Put(Ui.Icon(own ? (interval ? "loop" : "bookmark") : "panel", 16, ink, own && !interval).Space(0, 0, 8));
                    var labels = main.Put(Col(), 1);
                    labels.Put(Txt(item.Name + (item.Stars > 0 ? $"   ★ {item.Stars}" : ""), 14, White, true).Hint(item.Name + "\n" + item.Detail));
                    labels.Put(Txt((own ? (interval ? "구간" : "북마크") : "챕터") + "   ·   " + item.Range, 12.5, ink).Space(0, 2));
                    main.Put(Txt(interval ? "반복 재생" : playSelection ? "재생" : "이동", 12.5, Green, true).Space(10, 0, 7), 2);
                    var open = row.Put(Btn(main, () => SelectScene(playSelection), "ghost", null, 55)
                        .Hint((interval ? "반복 재생  " : "이동  ") + item.Name), 1);
                    open.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                    open.Padding = new(5, 5, 4, 5);
                    if (own)
                    {
                        row.Put(IconBtn("edit", "북마크 편집", () => { if (EditScene(win, item, item.Start, item.End)) Render(); }, 32, Soft, 16), 2);
                        row.Put(IconBtn("trash", "북마크 삭제", () =>
                        {
                            if (!Sheet.Confirm(win, "북마크 삭제", "‘" + item.Name + "’ 북마크만 지울까요? 영상 파일과 시청 기록은 유지됩니다.", "삭제", true))
                                return;
                            if (!ReplaceMark(item, null, out var error))
                            {
                                win.Warn(error);
                                return;
                            }
                            Render();
                        }, 32, Rose, 16).Space(0, 0, 6), 3);
                    }
                    else
                        row.Put(Txt(generated.Contains(item) ? "자동" : "내장", 12, Dim).Space(16, 0, 22), 2);
                    rows.Put(Box(row, "#1D2631", 8).Space(0, 0, 0, 5));
                }
            }
            add.Click += (_, _) =>
            {
                if (EditScene(win, null, at, null))
                {
                    page = 0;
                    search.Clear();
                    Render();
                }
            };
            back.Click += (_, _) => { page--; Render(); };
            automatic.Click += (_, _) =>
            {
                if (!AutoChapterDialog(win)) return;
                page = 0;
                search.Clear();
                Render();
            };
            more.Click += (_, _) => { page++; Render(); };
            search.TextChanged += (_, _) => { page = 0; Render(); };
            win.Body.Put(Txt("썸네일 클릭  바로 재생     B  빠른 저장     Ctrl+← / →  이전·다음 북마크     R  구간 반복", 12.5, Dim, false, true).Space(2, 11));
            win.Option("장면 한눈에 보기   T", () => Choose(OpenOverview), false, "active");
            win.Option("닫기");
            Render();
            win.ShowForm();
            return chosen;
        });
    }
}


using System.Windows;
using System.Windows.Controls;
using static MoaPlay.Ui;

namespace MoaPlay;

public partial class Shell
{
    internal void PlayCard(Movie movie, double? point = null)
    {
        if (FoldCards && Db.GroupFor(movie.Key) is { Parts: true } set)
        {
            if (activeSmart != null)
            {
                var allowed = VisibleItems.Select(m => m.Key).ToHashSet();
                var keys = set.Keys.Where(allowed.Contains).ToArray();
                set = set with { Keys = keys };
            }
            if (point.HasValue) PlayParts(set, Array.IndexOf(set.Keys, movie.Key), point.Value);
            else PlayParts(set);
            return;
        }
        OpenMovie(movie, start: point);
    }

    internal void PlayParts(TitleGroup set, int? first = null, double? offset = null)
    {
        var files = set.Resolve(Db);
        if (files.Length != set.Keys.Length) { Toast("묶음에 없는 파일이 있습니다. 구성을 확인하세요."); return; }
        var progress = PartPosition.Of(files);
        int index = first ?? (Pref.Resume ? progress.Part : 0);
        if (index < 0 || index >= files.Length) return;
        var plan = new ListPlayback(set.Name, files.Select(m => new ShelfItem(m.Key)).ToArray(), index - 1)
            { Parts = true, Blocks = [new(set.Keys, true)], Epoch = Db.QueueEpoch };
        double start = offset ?? (first == null && Pref.Resume ? progress.Offset : 0);
        var result = MoveList(plan, 1, initial: start);
        if (result == AdvanceResult.Wait) Toast("진행 중인 작업을 마친 뒤 다시 시도하세요.");
        if (result == AdvanceResult.Finished) Toast("이어서 재생할 파일의 위치를 확인하세요.");
    }

    internal void GroupForMovie(Movie m)
    {
        if (Db.GroupFor(m.Key) is { } existing) { OpenGroup(existing); return; }
        var others = Db.Items.Where(x => x != m && Db.GroupFor(x.Key) == null).Select(x => new ShelfItem(x.Key));
        if (PickRows(this, false, others, true, "같이 묶기") is not { } selected) return;
        OpenNewGroup([m, .. selected.Select(x => Db.FindMovie(x.Key)).OfType<Movie>()]);
    }
    void OpenNewGroup(Movie[] films)
    {
        if (films.Length is < 2 or > 500) { Toast("한 작품에 넣을 파일을 2~500개 선택하세요."); return; }
        OpenGroup(GroupSuggestions.New(films, films.All(m => GroupSuggestions.Part(m) != 0)));
    }

    internal void ManageGroups()
    {
        var w = new Sheet(this, "작품 묶음", 814);
        var header = w.Body.Put(GridOf("* a a"));
        header.Put(Head("한 작품에 여러 파일 담기", 17));
        var scan = header.Put(Btn("후보 찾기", null, "active", null, 35), 1);
        var select = header.Put(ActionBtn("plus", "직접 묶기", null, "primary", 35).Space(7), 2);
        w.Body.Put(Txt("화질별 버전은 대표 파일로, 분할 영상은 정한 순서로 재생합니다. 파일마다 자막과 북마크를 유지합니다.", 13, Soft, false, true).Space(0, 10));
        var fold = w.Body.Put(Check("라이브러리에서 한 작품을 표지 하나로 표시", Pref.CollapseGroups).Space(0, 12));
        fold.Click += (_, _) => { Pref.CollapseGroups = fold.IsChecked == true; Db.SaveSettings(); };
        var filter = Input();
        w.Body.Put(filter.Placeholder("작품 이름이나 파일 이름으로 검색").Space(0, 14));
        var status = w.Body.Put(Txt("", 13, Green, true, true).Space(0, 10));
        var body = Col();
        var scroll = w.Body.Put(Scroll(body).Space(0, 11));
        scroll.MaxHeight = Math.Clamp(w.MaxHeight - 390, 164, 462);
        TitleGroup[]? found = null;
        var picked = new HashSet<string>();
        int max = 25;
        Action? launch = null;
        void Finish(Action a) { launch = a; w.Finish(); }
        var commit = w.Option("선택한 후보 묶기", () =>
        {
            if (found == null || picked.Count == 0) return;
            if (!Sheet.Confirm(w, "작품 묶음 확인", $"선택한 {picked.Count:N0}개 묶음을 저장할까요? 내용이 다른 영상도 비슷한 파일 이름을 쓸 수 있습니다. 원본은 변경되지 않습니다.", "묶기")) return;
            try
            {
                Db.SaveGroups(found.Where(x => picked.Contains(x.Id)));
                w.Finish();
            }
            catch (Exception ex) { w.Warn(ex.Message); }
        }, true);
        void Draw()
        {
            body.Children.Clear();
            string q = Times.Normal(filter.Text);
            var groups = (found ?? Pref.TitleGroups.ToArray()).Where(g => q == "" || Times.Normal(g.Name).Contains(q) ||
                g.Resolve(Db).Any(m => Times.Normal(m.Name).Contains(q))).ToArray();
            scan.Content = found == null ? "후보 찾기" : "저장한 묶음";
            void Update()
            {
                commit.ShowIf(found != null);
                commit.IsEnabled = picked.Count > 0;
                status.Text = found == null ? $"저장한 묶음 {groups.Length:N0}개" :
                    $"후보 {groups.Length:N0}개   ·   선택 {picked.Count:N0}개   ·   품번과 파일명으로 찾은 후보입니다. 내용을 확인하세요.";
            }
            Update();
            foreach (var set in groups.Take(max))
            {
                var files = set.Resolve(Db);
                var row = GridOf("a * a");
                if (found != null)
                {
                    var check = row.Put(Check("", picked.Contains(set.Id)).Space(0, 0, 8));
                    check.Click += (_, _) => { if (check.IsChecked == true) picked.Add(set.Id); else picked.Remove(set.Id); Update(); };
                }
                var info = row.Put(Col().Space(0, 0, 10), 1);
                info.Put(Txt(set.Name, 14.5, White, true));
                info.Put(Txt($"{set.Kind}   ·   파일 {files.Length}개", 12.5, Green, true).Space(0, 4));
                if (found != null)
                    foreach (var m in files.Take(5)) info.Put(Txt(Path.GetFileName(m.FilePath), 12.5, Soft).Hint(m.FilePath).Space(0, 3));
                else info.Put(Txt(string.Join("   /   ", files.Take(5).Select(x => x.Quality)), 12.5, Dim).Space(0, 4));
                if (files.Length > 5) info.Put(Txt($"외 {files.Length - 5}개   ·   자세히에서 확인", 12, Dim));
                row.Put(Btn("자세히", () => Finish(() => OpenGroup(set)), "active", null, 32), 2);
                body.Put(Box(row, Card, 8, Line, 13).Space(0, 0, 7, 7));
            }
            if (groups.Length == 0)
                body.Put(Txt(found == null ? "저장한 묶음이 없습니다. 후보를 찾거나 직접 선택하세요." :
                    "일치하는 후보가 없습니다. 파일을 직접 선택해 묶을 수 있습니다.", 14, Soft, false, true).Space(0, 20, 0, 24));
            if (groups.Length > max) body.Put(Btn("더 보기", () => { max += 25; Draw(); }, "ghost"));
        }
        scan.Click += (_, _) =>
        {
            found = found == null ? GroupSuggestions.Find(Db.Items.Where(m => Db.GroupFor(m.Key) == null)) : null;
            max = 25;
            picked.Clear();
            scroll.ScrollToTop();
            Draw();
        };
        select.Click += (_, _) =>
        {
            var entries = Db.Items.Where(m => Db.GroupFor(m.Key) == null).Select(m => new ShelfItem(m.Key));
            var selected = PickRows(w, false, entries, true, "구성 확인");
            if (selected == null) return;
            if (selected.Length is < 2 or > 500) { w.Warn("파일을 2~500개 선택하세요."); return; }
            Finish(() => OpenNewGroup(selected.Select(e => Db.FindMovie(e.Key)).OfType<Movie>().ToArray()));
        };
        filter.TextChanged += (_, _) => { max = 25; Draw(); };
        w.Option("닫기");
        Draw();
        w.ShowForm();
        Refresh(false);
        launch?.Invoke();
    }
}

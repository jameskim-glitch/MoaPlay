using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using static MoaPlay.Ui;

namespace MoaPlay;

internal sealed class ActorLinker
{
    readonly Shell home;
    Library Db => home.Db;
    internal Performer Current
    {
        get; private set;
    }
    internal readonly Sheet Sheet;
    internal bool Changed
    {
        get; private set;
    }
    readonly StackPanel linked, results;
    readonly TextBlock summary, heading;
    internal readonly TextBox Search;
    readonly DispatcherTimer debounce = new() { Interval = TimeSpan.FromMilliseconds(140) };
    int page;
    public ActorLinker(Shell shell, Window owner, Performer current)
    {
        home = shell;
        Current = current;
        Sheet = new Sheet(owner, "활동명 관리", Math.Min(674, SystemParameters.WorkArea.Width - 44));
        heading = Sheet.Body.Put(Txt("", 16.5, White, true, true));
        Sheet.Body.Put(Txt("같은 FANZA 배우 번호는 자동으로 모입니다. 다른 이름으로 등록된 항목은 사진과 출연 영상을 비교한 뒤 연결하세요.", 13, Soft, false, true).Space(0, 7)).LineHeight = 20;
        linked = Sheet.Body.Put(Col());
        Sheet.Body.Put(Rule().Space(0, 15, 0, 16));
        Search = Input("", 40);
        Sheet.Body.Put(Search.Placeholder("연결할 이름, 별칭 또는 FANZA 배우 번호 검색", true));
        summary = Sheet.Body.Put(Txt("", 13, Green, true, true).Space(0, 12, 0, 9));
        results = Sheet.Body.Put(Col());
        Sheet.Option("완료", null, true);
        Search.TextChanged += (_, _) => { debounce.Stop(); debounce.Start(); };
        debounce.Tick += (_, _) => { debounce.Stop(); page = 0; List(); };
        Sheet.Closed += (_, _) => debounce.Stop();
        Draw();
    }
    void Update(string key, string message)
    {
        Changed = true;
        if (Db.ActorsIndex.Find(key) is not { } live)
        {
            Sheet.Close();
            return;
        }
        Current = live;
        page = 0;
        Search.Clear();
        Sheet.Warn("");
        Draw();
        summary.Text = message + "     " + summary.Text;
    }
    void Draw()
    {
        linked.Children.Clear();
        heading.Text = Current.Name + "   ·   보유 영상 " + Current.Films.Length.ToString("N0") + "개";
        if (Current.Members.Length > 1)
        {
            var group = Col();
            var scroll = linked.Put(Scroll(group).Space(0, 13));
            scroll.MaxHeight = 172;
            foreach (var node in Current.Members)
            {
                var row = group.Put(GridOf("48 * a a").Space(0, 3, 3, 6));
                row.Put(SmallFace(home, node.Picture, 38));
                var label = row.Put(Col(), 1);
                label.Put(Txt(node.Name, 14, White, true).Hint(node.Name));
                label.Put(Txt((node.Id != "" ? "FANZA " + node.Id : "직접 등록") + $"   ·   영상 {node.Films.Count:N0}개", 12, Dim).Space(0, 3));
                if (node == Current.Primary)
                    row.Put(Badge("대표 활동명", Green, Deep).At(HorizontalAlignment.Right), 2);
                else
                {
                    row.Put(Btn("대표로 설정", () => MakePrimary(node), "ghost", null, 32), 2);
                    row.Put(Btn("분리", () => Separate(node), "chip", null, 32).Space(5), 3);
                }
            }
        }
        List();
    }
    void MakePrimary(ActorNode member)
    {
        try
        {
            Db.MakePrimary(Current, member.Key);
            Update(member.Key, "대표 활동명을 바꿨습니다.");
        }
        catch (Exception ex) { Sheet.Warn(ex.Message); }
    }
    void Separate(ActorNode node)
    {
        if (!MoaPlay.Sheet.Confirm(Sheet, "활동명 분리", node.Name + "의 영상 " + node.Films.Count.ToString("N0") + "개를 원래 배우 항목으로 분리할까요? 각 활동명의 사진과 프로필, 영상의 출연 기록은 유지됩니다.", "분리"))
            return;
        try
        {
            Db.SplitPerson(Current, node.Key);
            Update(Current.Key, "분리했습니다.");
        }
        catch (Exception ex) { Sheet.Warn(ex.Message); }
    }
    static Portrait SmallFace(Shell shell, string path, int size)
    {
        var face = new Portrait(shell.Db.Settings.CatalogPhotos ? path : "", size);
        face.Loaded += (_, _) => face.Start();
        return face;
    }
    void List()
    {
        results.Children.Clear();
        var index = Db.ActorsIndex;
        var suggested = index.Suggestions(Current);
        string needle = Times.Normal(Search.Text);
        var hits = index.All.Where(p => p.Key != Current.Key && (needle == "" ? suggested.ContainsKey(p.Key) : p.Search.Contains(needle)))
            .OrderByDescending(p => suggested.ContainsKey(p.Key)).ThenByDescending(p => p.Films.Length).ThenBy(p => p.Name).ToList();
        summary.Text = needle == "" ? $"이름과 별칭이 겹치는 후보 {hits.Count:N0}명" : $"검색 결과 {hits.Count:N0}명";
        if (hits.Count == 0)
        {
            results.Put(Txt(needle == "" ? "다른 활동명을 검색하세요. 목록에 없는 이름은 프로필 편집에서 별칭으로 추가할 수 있습니다." : "다른 이름이나 배우 번호로 검색하세요.", 13, Soft, false, true));
            return;
        }
        const int size = 5;
        int pages = (hits.Count + size - 1) / size;
        page = Math.Clamp(page, 0, pages - 1);
        foreach (var p in hits.Skip(page * size).Take(size))
        {
            var row = GridOf("52 * a");
            row.Put(SmallFace(home, p.Picture, 40));
            var info = row.Put(Col(), 1);
            string common = suggested.GetValueOrDefault(p.Key) ?? "";
            string context = string.Join("   ·   ", new[] { p.Name, p.Original == p.Name ? "" : p.Original }.Where(s => s != ""));
            info.Put(Txt(context, 14, White, true).Hint(context));
            string id = p.FilmIds.Length > 0 ? "FANZA " + p.FilmIds[0] : "직접 등록";
            info.Put(Txt($"{id}   ·   영상 {p.Films.Length:N0}개" + (common == "" ? "" : "   ·   일치한 이름  " + common), 12.5, Soft).Space(0, 4));
            row.Put(Txt("비교하기   ›", 13, Green, true).Space(12), 2);
            var button = results.Put(Btn(row, () => OpenCompare(p, common), "", null, 65).Space(0, 0, 0, 6));
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.Padding = new(12, 5, 15, 5);
            button.Hint(p.Name + " 활동명 비교");
        }
        if (pages > 1)
        {
            var nav = results.Put(Row().At(HorizontalAlignment.Center));
            nav.Put(IconBtn("left", "이전", () => { page--; List(); }, 26)).IsEnabled = page > 0;
            nav.Put(Txt($"{page + 1}  /  {pages}", 13, Soft).Space(8, 0, 8));
            nav.Put(IconBtn("right", "다음", () => { page++; List(); }, 26)).IsEnabled = page + 1 < pages;
        }
    }
    void OpenCompare(Performer p, string common)
    {
        var comp = Compare(home, Sheet, Current, p, common);
        if (comp.ShowForm() == true)
            Update(Current.Key, "활동명을 묶었습니다.");
    }

    internal static Sheet Compare(Shell shell, Window parent, Performer left, Performer right, string shared)
    {
        var db = shell.Db;
        var s = new Sheet(parent, "활동명 비교", Math.Min(752, SystemParameters.WorkArea.Width - 40));
        s.Body.Put(Txt(shared == "" ? "두 기록의 사진과 이름, 출연 영상을 확인하세요." : "겹치는 이름   " + shared, 14, Green, true, true));
        var both = s.Body.Put(GridOf("* *").Space(0, 14));
        void Add(Performer p, int col)
        {
            var box = Col();
            var panel = both.Put(Box(box, Card, 10, Line, 13).Space(col == 0 ? 0 : 6, 0, col == 1 ? 0 : 6), col);
            panel.VerticalAlignment = VerticalAlignment.Stretch;
            var top = box.Put(GridOf("90 *"));
            top.Put(ActorPanel.Photo(s, p.Picture, 102, db.Settings.CatalogPhotos));
            var lines = top.Put(Col().Space(13), 1);
            lines.Put(Txt(p.Name, 17, White, true, true));
            if (p.Original != "" && p.Original != p.Name)
                lines.Put(Txt(p.Original, 13.5, Soft, false, true).Space(0, 5));
            if (p.Roman != "" && p.Roman != p.Name)
                lines.Put(Txt(p.Roman, 13, Soft, false, true).Space(0, 4));
            var ids = string.Join(", ", p.FilmIds);
            lines.Put(Txt(ids != "" ? "FANZA " + ids : "직접 등록", 12.5, Dim, false, true).Space(0, 6));
            var brief = string.Join("   ·   ", new[] { p.Birthday, p.Origin, p.Facts?.Height is { Length: > 0 } h ? h + " cm" : "" }.Where(x => x != ""));
            if (brief != "")
                box.Put(Txt(brief, 13.5, White, false, true).Space(0, 10));
            if (p.Alternatives.Length > 0)
                box.Put(Txt(string.Join("   ·   ", p.Alternatives.Take(6)), 13, Green, false, true).Space(0, 9));
            if (p.Bio != "")
                box.Put(Txt(p.Bio, 12.5, Soft).Hint(p.Bio).Space(0, 8));
            box.Put(Rule().Space(0, 12, 0, 11));
            box.Put(Txt($"영상 {p.Films.Length:N0}개   ·   재생 {p.Plays:N0}회", 13.5, White, true));
            foreach (var m in p.Films.OrderByDescending(m => m.Added).Take(3))
            {
                var label = (m.Code == "" ? "" : m.Code + "    ") + m.DisplayTitle;
                box.Put(Txt(label, 12.5, Soft).Hint(label).Space(0, 5));
            }
        }
        Add(left, 0);
        Add(right, 1);
        var films = left.Films.Concat(right.Films).DistinctBy(m => m.Key).OrderByDescending(m => m.Added).ToArray();
        int total = films.Length;
        int overlap = left.Films.Length + right.Films.Length - total;
        var pick = Combo(["왼쪽  ·  " + left.Name, "오른쪽  ·  " + right.Name]);
        var choose = s.Body.Put(GridOf("1* 1.1*").Space(0, 16));
        choose.Put(Field("대표로 표시할 배우", pick).Space(0, 0, 7));
        choose.Put(Txt($"묶은 뒤 영상 {total:N0}개\n기존 이름과 사진은 보관되며 다시 분리할 수 있습니다.", 13, Soft, false, true).Space(14, 15), 1);
        var preview = s.Body.Put(GridOf("* a").Space(0, 13));
        preview.Put(Txt($"겹치는 영상 {overlap:N0}편  ·  활동명 {left.Members.Count() + right.Members.Count():N0}개  ·  묶기 전에 ZIP 백업", 13, Green, true, true));
        preview.Put(Btn("영향 받는 영상", () =>
        {
            var detail = new Sheet(s, "활동명 병합 미리보기", 698);
            var first = left.Films.Select(f => f.Key).ToHashSet();
            var second = right.Films.Select(f => f.Key).ToHashSet();
            string after = pick.SelectedIndex == 0 ? left.Name : right.Name;
            detail.Body.Put(Head($"대표 이름  {after}   ·   {total:N0}편", 16));
            Shell.ShowDifferences(detail, total, (skip, n) => films.Skip(skip).Take(n).Select(m =>
            {
                string names = string.Join(", ", new[] { first.Contains(m.Key) ? left.Name : "", second.Contains(m.Key) ? right.Name : "" }.Where(x => x != ""));
                return $"{m.DisplayTitle}\n{names}  →  {after}";
            }));
            detail.Option("닫기");
            detail.ShowForm();
        }, "active", null, 32).Space(8), 1);
        bool mismatch = left.NumberConflict(right), blocked = left.BirthConflict(right);
        CheckBox? confirm = null, extra = null;
        if (blocked)
            s.Body.Put(Txt("생년월일이 서로 다릅니다. 프로필을 먼저 바로잡아야 묶을 수 있습니다.", 13.5, Rose, true, true).Space(0, 15));
        else
        {
            if (mismatch)
            {
                s.Body.Put(Txt("FANZA 배우 번호가 다릅니다. 동명이인일 수 있으니 두 프로필을 확인하세요. 번호별 기록은 별도로 유지합니다.", 13, Amber, true, true).Space(0, 14));
                extra = s.Body.Put(Check("서로 다른 번호의 출연 기록을 대조했습니다.", false).Space(0, 10));
            }
            confirm = s.Body.Put(Check("같은 배우가 사용한 활동명임을 확인했습니다.", false).Space(0, 12));
        }
        s.Option("취소");
        var accept = s.Option("한 명으로 묶기", () =>
        {
            try
            {
                db.JoinPeople(pick.SelectedIndex == 0 ? left : right, pick.SelectedIndex == 0 ? right : left,
                    confirm?.IsChecked == true, extra?.IsChecked == true, s);
                s.Finish();
            }
            catch (Exception e) { s.Warn(e.Message); }
        }, true);
        void Allow() => accept.IsEnabled = !blocked && confirm?.IsChecked == true && (!mismatch || extra?.IsChecked == true);
        foreach (var check in new[] { confirm, extra })
            if (check != null)
            {
                check.Checked += (_, _) => Allow();
                check.Unchecked += (_, _) => Allow();
            }
        Allow();
        return s;
    }
    internal static void Review(Shell shell)
    {
        if (shell.importing != null || shell.CatalogJobs.Busy)
        {
            shell.Toast("스캔과 작품 조회가 끝난 뒤에 확인할 수 있습니다.");
            return;
        }
        var s = new Sheet(shell, "활동명 후보", Math.Min(692, SystemParameters.WorkArea.Width - 40));
        s.Body.Put(Txt("원어 이름, 괄호 속 활동명, 한글 표기와 영문 이름 순서가 겹치는 배우입니다. 이름이 전혀 다르면 배우 프로필에서 ‘활동명 묶기’를 선택하세요.", 13.5, Soft, false, true)).LineHeight = 21;
        var container = s.Body.Put(Col().Space(0, 14));
        int page = 0;
        bool changed = false;
        void Refresh()
        {
            container.Children.Clear();
            const int size = 6;
            var pairs = shell.Db.ActorsIndex.Pairs().Skip(size * page).Take(size + 1).ToArray();
            if (pairs.Length == 0 && page > 0)
            {
                page = 0;
                Refresh();
                return;
            }
            if (pairs.Length == 0)
                container.Put(Txt("현재 비교할 후보가 없습니다.", 14, Green, true, true));
            foreach (var pair in pairs.Take(size))
            {
                void CompareRow()
                {
                    var compare = Compare(shell, s, pair.Left, pair.Right, pair.Shared);
                    if (compare.ShowForm() == true)
                        changed = true;
                    Refresh();
                }
                var row = GridOf("46 * 46 * a");
                void Add(Performer p, int col)
                {
                    row.Put(SmallFace(shell, p.Picture, 36), col);
                    var label = row.Put(Col().Space(0, 0, 10), col + 1);
                    label.Put(Txt(p.Name, 14, White, true).Hint(p.Name));
                    label.Put(Txt(p.FilmIds.Length == 0 ? "직접 등록" : "FANZA " + p.FilmIds[0], 12.5, Dim).Space(0, 3));
                }
                Add(pair.Left, 0);
                Add(pair.Right, 2);
                row.Put(Txt("비교   ›", 13, Green, true), 4);
                var btn = container.Put(Btn(row, CompareRow, "", null, 66).Space(0, 0, 0, 7));
                btn.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                btn.Padding = new(11, 6, 14, 6);
                btn.Hint("겹치는 이름   " + pair.Shared);
            }
            if (page > 0 || pairs.Length > size)
            {
                var nav = container.Put(Row().At(HorizontalAlignment.Center));
                nav.Put(IconBtn("left", "이전 후보", () => { page--; Refresh(); }, 26)).IsEnabled = page > 0;
                nav.Put(Txt($"{page + 1}쪽", 13, Soft).Space(9, 0, 9));
                nav.Put(IconBtn("right", "다음 후보", () => { page++; Refresh(); }, 26)).IsEnabled = pairs.Length > size;
            }
        }
        Refresh();
        s.Option("닫기", null, true);
        s.ShowForm();
        if (changed)
            shell.Refresh(false);
    }
}


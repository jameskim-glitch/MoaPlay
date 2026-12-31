using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static MoaPlay.Ui;

namespace MoaPlay;

internal sealed record ShelfRow(ShelfItem Entry, string Title, string Detail, string Number, string Length, string Match);

public partial class Shell
{
    readonly Button shelfTool = ActionBtn("plus", "담기", null, "ghost", 36);
    internal ShelfRow DescribeEntry(ShelfItem item, int index)
    {
        var movie = Db.FindMovie(item.Key);
        if (movie == null) return new(item, "목록에서 제외된 영상", "연결 없음", "–", "", "");
        var mark = item.Mark(movie);
        string title = item.Describe(movie);
        string caption = mark == null ? string.Join("   ·   ", new[] { movie.DisplayStudio, movie.WatchLabel, movie.Quality,
            string.Join(", ", movie.TagNames.Take(4)) }.Where(x => x != "")) : movie.DisplayTitle;
        if (movie.Unavailable) caption = "연결 필요   ·   " + caption;
        double length = mark == null ? movie.Duration : Math.Max(0, item.Until(movie) - mark.Start);
        return new(item, title, caption, (index + 1).ToString("N0"), length > 0 ? mark == null ? Times.Clock(length) : SceneMark.SceneTime(length) : "–",
            Times.Normal(title + "\n" + caption + "\n" + movie.Name + "\n" + string.Join(" ", movie.AllActorNames)));
    }

    internal static ListBox SelectRows(double height, bool multiple = false)
    {
        var box = new ListBox
        {
            BorderThickness = new(0),
            Background = Paint("#10151C"),
            Padding = new(5),
            SelectionMode = multiple ? SelectionMode.Multiple : SelectionMode.Single,
            Height = height,
            ItemContainerStyle = (Style)Application.Current.FindResource("CaptionRow"),
            ItemTemplate = (DataTemplate)Application.Current.FindResource(multiple ? "ShelfSelect" : "ShelfRow")
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(box, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetIsVirtualizing(box, true);
        VirtualizingPanel.SetVirtualizationMode(box, VirtualizationMode.Recycling);
        return box;
    }

    IEnumerable<ShelfItem> ScreenRows(bool scenes) => scenes ?
        VisibleBookmarks.Select(x => ShelfItem.From(x.Movie, x.Mark)) : VisibleItems.Select(m => new ShelfItem(m.Key));
    IEnumerable<ShelfItem> AllRows(bool scenes) => scenes ?
        Db.Items.SelectMany(m => m.Scenes.Select(b => ShelfItem.From(m, b))) : Db.Items.Select(m => new ShelfItem(m.Key));

    internal ShelfItem[]? PickRows(Window owner, bool scenes, IEnumerable<ShelfItem> source, bool allowAll, string command)
    {
        var w = new Sheet(owner, scenes ? "장면 선택" : "영상 선택", Math.Min(735, SystemParameters.WorkArea.Width - 40));
        var filters = w.Body.Put(GridOf("* a a"));
        var search = Input();
        filters.Put(search.Placeholder(scenes ? "장면 이름, 메모, 영상으로 검색" : "제목, 배우, 태그로 검색"));
        var all = filters.Put(Btn("검색 결과 전체 선택", null, "active", null, 34).Space(8), 1);
        var none = filters.Put(Btn("선택 해제", null, "ghost", null, 34).Space(6), 2);
        var total = w.Body.Put(Txt("", 13, Green, true).Space(0, 12, 0, 8));
        var box = w.Body.Put(SelectRows(Math.Clamp(w.MaxHeight - 356, 145, 395), true));
        var rows = source.Distinct().Select(DescribeEntry).ToArray();
        var selected = new HashSet<ShelfItem>();
        ShelfItem[]? result = null;
        bool setting = false;
        void Count() => total.Text = $"검색 {box.Items.Count:N0}개   ·   선택 {selected.Count:N0}개";
        void Draw()
        {
            setting = true;
            string q = Times.Normal(search.Text.Trim());
            var filtered = q == "" ? rows : rows.Where(t => t.Match.Contains(q)).ToArray();
            box.ItemsSource = filtered;
            foreach (var row in filtered.Where(r => selected.Contains(r.Entry))) box.SelectedItems.Add(row);
            setting = false;
            Count();
        }
        box.SelectionChanged += (_, e) =>
        {
            if (setting) return;
            foreach (ShelfRow item in e.RemovedItems) selected.Remove(item.Entry);
            foreach (ShelfRow item in e.AddedItems) selected.Add(item.Entry);
            Count();
        };
        all.Click += (_, _) => box.SelectAll();
        none.Click += (_, _) => { selected.Clear(); box.UnselectAll(); Count(); };
        search.TextChanged += (_, _) => Draw();
        if (allowAll) w.Body.Put(Txt("선택은 검색어를 바꿔도 유지됩니다. 같은 항목은 한 번만 담습니다.", 12.5, Dim, false, true).Space(0, 10));
        w.Option("취소");
        w.Option(command, () =>
        {
            if (selected.Count == 0) { w.Warn("항목을 하나 이상 선택하세요."); return; }
            result = rows.Where(x => selected.Contains(x.Entry)).Select(x => x.Entry).ToArray();
            w.Finish();
        }, true);
        Draw();
        w.ShowForm();
        return result;
    }

    void PickForShelf()
    {
        if (browse != "" || HasPrompt || importing != null) return;
        bool scenes = Scope == Section.Bookmarks;
        var items = PickRows(this, scenes, ScreenRows(scenes), true, "담을 목록 선택");
        if (items != null) ChooseShelf(scenes, items);
    }

    internal void ChooseShelf(bool scenes, ShelfItem[] selection)
    {
        if (selection.Length == 0 || HasPrompt || MaintenanceActive) return;
        var w = new Sheet(this, scenes ? "장면 목록에 담기" : "내 컬렉션에 담기", 498);
        w.Body.Put(Txt($"선택한 {(scenes ? "장면" : "영상")} {selection.Length:N0}개", 15, Green, true));
        var sets = Pref.Shelves.Where(s => s.Scenes == scenes).ToList();
        var dest = Combo([scenes ? "새 장면 재생목록" : "새 컬렉션", .. sets.Select(s => s.Name)]);
        w.Body.Put(Field("담을 곳", dest).Space(0, 17));
        var name = Input();
        name.MaxLength = 64;
        var field = w.Body.Put(Field("새 이름", name).Space(0, 13));
        dest.SelectionChanged += (_, _) => field.ShowIf(dest.SelectedIndex == 0);
        if (PlayerWindow?.PlayingList?.Scenes == scenes)
            w.Body.Put(ActionBtn("playlist", "현재 목록에서 바로 다음에 재생", () =>
            {
                if (PlayerWindow?.PlayingList?.Scenes != scenes) { w.Warn("재생 중인 목록이 바뀌었습니다."); return; }
                PlayerWindow.InsertNext(selection);
                w.Finish();
            }, "active", 36).Space(0, 14));
        if (scenes)
            w.Body.Put(ActionBtn("play", "선택한 장면만 바로 재생", () => { w.Finish(); StartOrder("선택한 장면", selection); }, "ghost", 36).Space(0, 8));
        w.Option("취소");
        w.Option("담기", () =>
        {
            try
            {
                var set = dest.SelectedIndex == 0 ? new LibraryShelf(Guid.NewGuid().ToString("N"), name.Text.Trim(), scenes, []) : sets[dest.SelectedIndex - 1];
                var updated = set with { Items = set.Items.Concat(selection).Distinct().ToArray() };
                PutShelf(updated);
                w.Finish();
                Toast($"‘{set.Name}’에 {updated.Items.Length - set.Items.Length:N0}개 추가   ·   총 {updated.Items.Length:N0}개");
            }
            catch (Exception ex) { w.Warn(ex.Message); }
        }, true);
        if (w.ShowForm() == true) Refresh(false);
    }
    internal void PutShelf(LibraryShelf set)
    {
        if (set.Items.Any(x => Db.FindMovie(x.Key) is not { } film || set.Scenes && x.Mark(film) == null))
            throw new InvalidDataException("목록이 변경됐습니다. 최신 항목을 확인하세요.");
        var next = Pref.Shelves.ToList();
        int pos = next.FindIndex(x => x.Id == set.Id);
        if (pos == -1) next.Insert(0, set);
        else next[pos] = set;
        Db.SaveShelves(next);
    }
    internal static LibraryShelf MoveEntry(LibraryShelf shelf, int from, int to)
    {
        var items = shelf.Items.ToList();
        if (from < 0 || to < 0 || from >= items.Count || to >= items.Count || from == to) return shelf;
        var current = items[from];
        items.RemoveAt(from);
        items.Insert(to, current);
        return shelf with { Items = [.. items] };
    }
    internal void OpenShelves(bool scenes = false)
    {
        if (HasPrompt || MaintenanceActive) return;
        var w = new Sheet(this, "내 컬렉션", Math.Min(852, SystemParameters.WorkArea.Width - 32));
        var top = w.Body.Put(GridOf("a a * a"));
        var movies = top.Put(Btn("영상 컬렉션", null, "active", null, 37));
        var marks = top.Put(Btn("장면 재생목록", null, "ghost", null, 37).Space(6), 1);
        var create = top.Put(ActionBtn("plus", "새 목록", null, "primary", 36), 3);
        var area = w.Body.Put(Col().Space(0, 15));
        var status = w.Body.Put(Txt("", 12.5, Dim, false, true).Space(0, 10));
        Action? after = null;
        void Finish(Action action) { after = action; w.Finish(); }
        void Title(LibraryShelf? original)
        {
            var form = new Sheet(w, original == null ? (scenes ? "새 장면 재생목록" : "새 컬렉션") : "이름 변경", 420);
            var input = Input(original?.Name ?? "");
            input.MaxLength = 64;
            form.Body.Put(Field("목록 이름", input.Placeholder(scenes ? "다시 볼 장면" : "주말에 볼 영상")));
            form.Option("취소");
            form.Option("저장", () =>
            {
                var item = (original ?? new LibraryShelf(Guid.NewGuid().ToString("N"), "", scenes, [])) with { Name = input.Text.Trim() };
                try { PutShelf(item); form.Finish(); Draw(item.Id); }
                catch (Exception ex) { form.Warn(ex.Message); }
            }, true);
            form.Loaded += (_, _) => { input.Focus(); input.SelectAll(); };
            form.ShowForm();
        }
        void Draw(string? id = null, int row = 0)
        {
            w.Warn("");
            area.Children.Clear();
            movies.Background = Paint(scenes ? "Transparent" : Deep);
            marks.Background = Paint(scenes ? Deep : "Transparent");
            movies.Foreground = Paint(scenes ? Soft : Green);
            marks.Foreground = Paint(scenes ? Green : Soft);
            var sets = Pref.Shelves.Where(x => x.Scenes == scenes).ToArray();
            status.Text = scenes ? "구간은 한 번씩 재생합니다. 지점은 다음 북마크 또는 최대 10초까지입니다. 원래 영상의 이어보기 위치와 재생수는 바뀌지 않습니다." :
                "원본 영상은 한 곳에 두고 여러 컬렉션에 담을 수 있습니다. 순서를 바꾸려면 항목을 끌거나 위아래 버튼을 사용하세요.";
            if (sets.Length == 0)
            {
                var welcome = Col(Head(scenes ? "좋아하는 장면만 모아 보세요" : "첫 컬렉션을 만들어 보세요", 18),
                    Txt(scenes ? "북마크에 저장한 구간을 골라 한 번씩 차례로 감상할 수 있습니다." :
                        "목록을 만든 뒤 ‘영상 추가’에서 작품을 선택하거나, 라이브러리 검색 결과에서 ‘담기’를 누르세요.", 14, Soft, false, true).Space(0, 12));
                area.Put(Box(welcome, Card, 10, Line, 24));
                return;
            }
            var set = sets.FirstOrDefault(x => x.Id == id) ?? sets[0];
            var selector = area.Put(GridOf("* a a a"));
            var combo = selector.Put(Combo(sets.Select(x => $"{x.Name}    ·    {x.Items.Length:N0}개").ToArray(), Array.IndexOf(sets, set)));
            combo.SelectionChanged += (_, _) => { if (combo.SelectedIndex >= 0) Draw(sets[combo.SelectedIndex].Id); };
            selector.Put(IconBtn("edit", "목록 이름 변경", () => Title(set), 34).Space(6), 1);
            selector.Put(IconBtn("trash", "목록 삭제", () =>
            {
                if (!Sheet.Confirm(w, "목록 삭제", $"‘{set.Name}’ 목록만 지울까요? 영상과 북마크는 유지됩니다.", "목록 삭제", true)) return;
                try { Db.SaveShelves(Pref.Shelves.Where(s => s.Id != set.Id).ToList()); Draw(); }
                catch (Exception ex) { w.Warn(ex.Message); }
            }, 34, Rose).Space(3), 2);
            void Save(LibraryShelf changed, int focus = 0)
            {
                try { PutShelf(changed); Draw(changed.Id, focus); }
                catch (Exception ex) { w.Warn(ex.Message); }
            }
            selector.Put(ActionBtn("plus", scenes ? "장면 추가" : "영상 추가", () =>
            {
                var taken = set.Items.ToHashSet();
                var pick = PickRows(w, scenes, AllRows(scenes).Where(x => !taken.Contains(x)), true, "목록에 추가");
                if (pick != null) Save(set with { Items = [.. set.Items, .. pick] }, set.Items.Length);
            }, "active", 36).Space(8), 3);
            var tools = area.Put(GridOf("* a a a a a a").Space(0, 12, 0, 8));
            double seconds = set.Items.Sum(x => Db.FindMovie(x.Key) is { } m ? x.Start is double a ? Math.Max(0, x.Until(m) - a) : m.Duration : 0);
            tools.Put(Txt($"{set.Items.Length:N0}개   ·   {(scenes ? SceneMark.SceneTime(seconds) : Times.Clock(seconds))}", 13.5, Green, true).Hint("길이를 알고 있는 항목의 합계"));
            var repeat = tools.Put(Check("전체 반복", set.Repeat).Space(5, 0, 10), 1);
            var shuffle = tools.Put(Check("무작위", set.Shuffle).Space(4, 0, 12), 2);
            var box = area.Put(SelectRows(Math.Clamp(w.MaxHeight - 415, 165, 363)));
            box.ItemsSource = set.Items.Select(DescribeEntry).ToArray();
            if (set.Items.Length > 0) { box.SelectedIndex = Math.Clamp(row, 0, set.Items.Length - 1); box.ScrollIntoView(box.SelectedItem); }
            repeat.Click += (_, _) => Save(set with { Repeat = repeat.IsChecked == true }, box.SelectedIndex);
            shuffle.Click += (_, _) => Save(set with { Shuffle = shuffle.IsChecked == true }, box.SelectedIndex);
            void Move(int target)
            {
                var changed = MoveEntry(set, box.SelectedIndex, target);
                if (changed != set) Save(changed, target);
            }
            var up = tools.Put(Btn("위로", () => Move(box.SelectedIndex - 1), "ghost", null, 31), 3);
            var down = tools.Put(Btn("아래로", () => Move(box.SelectedIndex + 1), "ghost", null, 31), 4);
            var del = tools.Put(Btn("목록에서 빼기", () =>
            {
                int n = box.SelectedIndex;
                if (n < 0) return;
                Save(set with { Items = [.. set.Items.Where((_, i) => i != n)] }, n);
            }, "ghost", null, 31), 5);
            var next = tools.Put(Btn("다음에 재생", () =>
            {
                if (PlayerWindow?.PlayingList?.Scenes != scenes || box.SelectedIndex < 0) { w.Warn("같은 종류의 재생목록을 먼저 시작하세요."); return; }
                PlayerWindow.InsertNext([set.Items[box.SelectedIndex]]);
                w.Finish();
            }, "active", null, 31).Space(5), 6);
            void State()
            {
                up.IsEnabled = box.SelectedIndex > 0;
                down.IsEnabled = box.SelectedIndex >= 0 && box.SelectedIndex + 1 < set.Items.Length;
                del.IsEnabled = box.SelectedIndex >= 0;
                next.ShowIf(PlayerWindow?.PlayingList?.Scenes == scenes && box.SelectedIndex >= 0);
            }
            box.SelectionChanged += (_, _) => State();
            State();
            var foot = area.Put(GridOf("* a a a").Space(0, 12));
            foot.Put(Txt("드래그로 순서 변경   ·   더블클릭으로 재생", 12.5, Dim));
            void Start(int index, bool mix)
            {
                if (index >= 0 && set.Items.Length > 0) Finish(() => StartOrder(set.Name, set.Items, index, set.Repeat, mix));
            }
            foot.Put(Btn("목록 보기", () => Finish(() => ShowShelfCards(set)), "ghost", null, 35), 1).IsEnabled = set.Items.Length > 0;
            foot.Put(Btn("선택부터", () => Start(box.SelectedIndex, false), "active", null, 35).Space(7), 2).IsEnabled = set.Items.Length > 0;
            foot.Put(ActionBtn("play", scenes ? "장면만 재생" : "전체 재생", () => Start(0, set.Shuffle), "primary", 35).Space(7), 3).IsEnabled = set.Items.Length > 0;
            ListBoxItem? Item(object source) => source is DependencyObject d ? ItemsControl.ContainerFromElement(box, d) as ListBoxItem : null;
            int origin = -1;
            Point press = default;
            box.PreviewMouseLeftButtonDown += (_, e) =>
            {
                origin = Item(e.OriginalSource) is { } tile ? box.ItemContainerGenerator.IndexFromContainer(tile) : -1;
                press = e.GetPosition(box);
            };
            box.MouseDoubleClick += (_, e) => { if (Item(e.OriginalSource) != null) Start(box.SelectedIndex, false); };
            box.PreviewMouseMove += (_, e) =>
            {
                if (origin < 0 || e.LeftButton != MouseButtonState.Pressed || (e.GetPosition(box) - press).Length < 7) return;
                int from = origin;
                origin = -1;
                box.SelectedIndex = from;
                DragDrop.DoDragDrop(box, new DataObject("MoaPlay.ShelfRow", box), DragDropEffects.Move);
            };
            box.AllowDrop = true;
            box.DragOver += (_, e) =>
            {
                e.Effects = ReferenceEquals(e.Data.GetData("MoaPlay.ShelfRow"), box) ? DragDropEffects.Move : DragDropEffects.None;
                e.Handled = true;
            };
            box.Drop += (_, e) =>
            {
                if (ReferenceEquals(e.Data.GetData("MoaPlay.ShelfRow"), box) && Item(e.OriginalSource) is { } tile)
                    Move(box.ItemContainerGenerator.IndexFromContainer(tile));
                e.Handled = true;
            };
        }
        movies.Click += (_, _) => { scenes = false; Draw(); };
        marks.Click += (_, _) => { scenes = true; Draw(); };
        create.Click += (_, _) => Title(null);
        w.Option("닫기");
        Draw();
        w.ShowForm();
        Refresh(false);
        after?.Invoke();
    }
}

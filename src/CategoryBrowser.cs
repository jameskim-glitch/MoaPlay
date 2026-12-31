using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using static MoaPlay.Ui;

namespace MoaPlay;

internal sealed class CategoryNode(string key, string title)
{
    internal string Key = key, Title = title, Sub = "", Tone = Green;
    internal long Size, Plays;
    internal double Duration;
    internal int Count, Depth, Measured;
    internal bool HasManual, HasGenre;
    internal readonly List<CategoryNode> Children = [];
    internal readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase);
    internal void Add(Movie m)
    {
        Count++;
        Plays += m.Plays;
        Size += m.Size;
        if (m.Duration > 0) { Duration += m.Duration; Measured++; }
    }
    internal void Include(CategoryNode other)
    {
        Count += other.Count; Plays += other.Plays; Duration += other.Duration; Size += other.Size; Measured += other.Measured;
    }
}
public partial class Shell
{
    readonly HashSet<string> openFolders = new(StringComparer.OrdinalIgnoreCase);
    bool pinnedOnly;
    internal List<CategoryNode> categories = [];
    internal List<CategoryNode> FolderRows(string search)
    {
        var nodes = new Dictionary<string, CategoryNode>(StringComparer.OrdinalIgnoreCase);
        CategoryNode Node(string path)
        {
            if (nodes.TryGetValue(path, out var existing)) return existing;
            string name = Path.GetFileName(path);
            var created = new CategoryNode(path, name.Length == 0 ? path : name) { Sub = path };
            nodes.Add(path, created);
            return created;
        }
        foreach (var m in Db.Items)
        {
            if (Path.GetDirectoryName(m.FilePath) is not { Length: > 0 } dir) continue;
            Node(Library.FolderName(dir)).Add(m);
        }
        // Add intermediate directories only when they lead to a registered or
        // populated parent. Do not accidentally expose the whole drive as a root.
        var anchors = new HashSet<string>(nodes.Keys, StringComparer.OrdinalIgnoreCase);
        foreach (string path in Pref.Folders.Concat(Pref.PinnedFolders)) anchors.Add(Library.FolderName(path));
        foreach (string path in nodes.Keys.ToArray())
        {
            string? parent = Path.GetDirectoryName(path);
            var pending = new List<string>();
            while (!string.IsNullOrEmpty(parent))
            {
                pending.Add(parent);
                if (anchors.Contains(parent))
                {
                    foreach (string p in pending) Node(p);
                    break;
                }
                parent = Path.GetDirectoryName(parent);
            }
        }
        var roots = new List<CategoryNode>();
        foreach (var n in nodes.Values.OrderByDescending(n => n.Key.Length))
        {
            if (Path.GetDirectoryName(n.Key) is { } parent && nodes.TryGetValue(parent, out var group))
            {
                group.Children.Add(n);
                if (Pref.IncludeSubfolders) group.Include(n);
            }
            else roots.Add(n);
        }
        var pins = Pref.PinnedFolders.ToHashSet(StringComparer.OrdinalIgnoreCase);
        IEnumerable<CategoryNode> Sorted(IEnumerable<CategoryNode> rows) => rows.OrderByDescending(n => pins.Contains(n.Key))
            .ThenBy(n => n.Title, StringComparer.CurrentCultureIgnoreCase).ThenBy(n => n.Key, StringComparer.OrdinalIgnoreCase);
        if (search != "" || pinnedOnly)
            return [.. Sorted(nodes.Values.Where(n => (!pinnedOnly || pins.Contains(n.Key)) && Times.Normal(n.Key).Contains(search)))];
        var result = new List<CategoryNode>();
        var stack = new Stack<(CategoryNode Row, int Level)>();
        foreach (var n in Sorted(roots).Reverse()) stack.Push((n, 0));
        while (stack.TryPop(out var item))
        {
            item.Row.Depth = item.Level;
            result.Add(item.Row);
            if (openFolders.Contains(item.Row.Key))
                foreach (var n in Sorted(item.Row.Children).Reverse()) stack.Push((n, item.Level + 1));
        }
        return result;
    }
    internal List<CategoryNode> GroupRows(string type, string search)
    {
        if (type == "폴더") return FolderRows(search);
        var groups = new Dictionary<string, CategoryNode>(type == "태그" ? GenreTerms.TagEquality : StringComparer.OrdinalIgnoreCase);
        CategoryNode Entry(string label)
        {
            if (!groups.TryGetValue(label, out var row)) groups[label] = row = new(label, label);
            return row;
        }
        foreach (var m in Db.Items)
        {
            if (type == "태그")
            {
                foreach (var tag in m.LinkedTags())
                {
                    if (tag.Sources.All(Pref.Tags.IsHidden)) continue;
                    var row = Entry(tag.Name);
                    row.Add(m);
                    foreach (string alias in tag.Aliases) row.Names.Add(alias);
                    row.HasManual |= tag.Local.Any(x => !Pref.Tags.IsHidden(TagCatalog.Manual(x)));
                    row.HasGenre |= tag.Genres.Any(x => !Pref.Tags.IsHidden(x.Key));
                    row.Sub = row.HasManual ? (row.HasGenre ? "수동 + FANZA" : "수동") : "FANZA";
                    if (Pref.Tags.Ink(tag.Sources) is { } color) row.Tone = color;
                }
            }
            else
            {
                var key = type switch { "제작사" => m.Maker, "출시 연도" => m.Year, _ => m.Tier };
                if (key != "") Entry(key).Add(m);
            }
        }
        var found = groups.Values.Where(g => search == "" || Times.Normal(g.Key).Contains(search) || g.Names.Any(x => Times.Normal(x).Contains(search)));
        return type == "출시 연도" ? [.. found.OrderByDescending(n => n.Key)] :
            [.. found.OrderByDescending(n => n.Count).ThenBy(n => n.Key, StringComparer.CurrentCultureIgnoreCase)];
    }
    void ShowIndex()
    {
        var needle = Times.Normal(QueryBox.Text).TrimStart('#');
        categories = GroupRows(browse, needle);
        chipList.Children.Clear();
        void Tool(string label, Action what, bool on = false)
        {
            var button = chipList.Put(Btn(label, what, on ? "active" : "ghost", null, 31).Space(0, 0, 7, 3));
            button.Padding = new(11, 2, 11, 2);
        }
        if (browse == "폴더")
        {
            Tool(Pref.IncludeSubfolders ? "하위 폴더 포함" : "이 폴더만", () =>
            {
                bool include = !Pref.IncludeSubfolders;
                try { Db.CommitSettings(p => p.IncludeSubfolders = include); Refresh(); }
                catch (Exception ex) { Sheet.Info(this, "하위 폴더 설정", ex.Message); }
            }, Pref.IncludeSubfolders);
            Tool($"즐겨찾는 폴더  {Pref.PinnedFolders.Count}", () => { pinnedOnly = !pinnedOnly; Refresh(); }, pinnedOnly);
            Tool("모두 접기", () => { openFolders.Clear(); pinnedOnly = false; Refresh(); });
        }
        else if (browse == "태그")
            Tool("태그 관리", ManageTags, true);
        else
        {
            foreach (var name in new[] { "제작사", "출시 연도", "화질" })
                Tool(name, () => Browse(name), browse == name);
            if (browse == "화질") Tool("길이·화질 확인", () => FillVideoInfo(this));
        }
        chips.ShowIf(true);
        subtitle.Text = $"{categories.Count:N0}개";
        page = Math.Clamp(page, 0, PageCount - 1);
        ShowIndexPage();
    }
    void ShowIndexPage()
    {
        TearDownPage();
        Scroller.ScrollToTop();
        paginator.ShowIf(PageCount > 1);
        paging.Text = $"{page + 1}  /  {PageCount}";
        previous.IsEnabled = page > 0;
        next.IsEnabled = page + 1 < PageCount;
        bool folders = browse == "폴더";
        notice.Text = folders ? "폴더 이름을 누르면 영상 보기   ·   화살표로 펼치기   ·   길이가 확인된 영상만 시간 집계" :
            browse == "태그" ? "태그 이름을 누르면 해당 영상을 표시합니다." : "정보가 있는 영상만 표시합니다.";
        if (categories.Count == 0)
        {
            MessagePanel("표시할 항목이 없습니다", folders && pinnedOnly ? "폴더의 별을 누르면 즐겨찾기에 등록됩니다." :
                browse == "태그" ? "태그 관리에서 숨긴 태그를 확인하거나 검색어를 바꿔 보세요." :
                "검색어를 바꾸거나 영상의 작품 정보를 확인하세요.", QueryBox.Text != "");
            return;
        }
        string type = browse;
        var pins = Pref.PinnedFolders.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in categories.Skip(page * PageSize).Take(PageSize))
        {
            if (folders)
            {
                var line = GridOf("a * a");
                bool opened = openFolders.Contains(entry.Key);
                var toggle = line.Put(IconBtn(opened ? "down" : "right", opened ? "하위 폴더 접기" : "하위 폴더 펼치기", () =>
                {
                    if (!openFolders.Remove(entry.Key)) openFolders.Add(entry.Key);
                    Refresh(false);
                }, 33).Space(Math.Min(10, entry.Depth) * 17, 0, 4));
                if (entry.Children.Count == 0 || QueryBox.Text.Trim() != "" || pinnedOnly) toggle.Visibility = Visibility.Hidden;
                var grid = GridOf("36 * a");
                grid.Put(Ui.Icon("folder", 20, Green).At(HorizontalAlignment.Left));
                var detail = grid.Put(Col(), 1);
                detail.Put(Txt(entry.Title, 15, White, true));
                detail.Put(Txt(entry.Key, 12, Dim).Space(0, 4));
                var counts = grid.Put(Col().Space(12, 0, 8), 2);
                counts.Put(Txt($"영상 {entry.Count:N0}개   ·   재생 {entry.Plays:N0}회", 13, Soft, true).At(HorizontalAlignment.Right));
                string duration = entry.Measured > 0 ? Times.Clock(entry.Duration) + (entry.Measured < entry.Count ? "+" : "") : "길이 미확인";
                counts.Put(Txt($"{duration}   ·   {Times.Bytes(entry.Size)}", 12.5, Dim).At(HorizontalAlignment.Right).Space(0, 4));
                var button = line.Put(Btn(grid, () => ChooseIndex(type, entry.Key), "ghost", null, 65).Hint(entry.Key), 1);
                button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                bool favorite = pins.Contains(entry.Key);
                var pin = line.Put(IconBtn("star", favorite ? "즐겨찾는 폴더에서 빼기" : "즐겨찾는 폴더에 추가", () =>
                {
                    var updated = Pref.PinnedFolders.Where(x => !StringComparer.OrdinalIgnoreCase.Equals(x, entry.Key)).ToList();
                    if (!favorite) updated.Insert(0, entry.Key);
                    try { Db.CommitSettings(p => p.PinnedFolders = updated); Refresh(false); }
                    catch (Exception ex) { Sheet.Info(this, "폴더 즐겨찾기", ex.Message); }
                }, 35, favorite ? Amber : Dim).Space(0, 0, 9), 2);
                if (favorite) pin.Content = Ui.Icon("star", 18, Amber, true);
                Tiles.Put(Box(line, Card, 9, Line, 4).Space(0, 0, 8, 7));
                continue;
            }
            var section = GridOf("43 * 18");
            string symbol = type == "태그" ? "tag" : "library";
            section.Put(Box(Ui.Icon(symbol, 20, entry.Tone), Deep, 10, null, 9).At(HorizontalAlignment.Center));
            var info = section.Put(Col().At(HorizontalAlignment.Stretch), 1);
            info.Put(Txt(entry.Title, 15, White, true));
            var sub = entry.Sub == "" ? "" : $"   ·   {entry.Sub}";
            info.Put(Txt($"영상 {entry.Count:N0}개   ·   재생 {entry.Plays:N0}회" + sub, 12, Dim).Space(0, 5));
            section.Put(Ui.Icon("right", 16, Dim), 2);
            var pick = Btn(section, () => ChooseIndex(type, entry.Key), "", null, 78);
            pick.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            pick.Background = Paint(Card);
            Tiles.Put(pick.Space(0, 0, 12, 12).Hint(string.Join("\n", entry.Names.Prepend(entry.Title).Distinct().Take(10))));
        }
        FitTiles();
    }
}

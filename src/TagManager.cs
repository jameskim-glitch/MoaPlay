using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using static MoaPlay.Ui;

namespace MoaPlay;

internal sealed record ManagedTag(TagInfo Info, string[] Keys)
{
    public string Label => Info.Name;
    public Brush Ink => Paint(TagCatalog.Colors[Info.Color]);
    public string Source => Info.Kind + (Info.Hidden ? "   ·   숨김" : "");
    public string Films => $"{Info.Movies:N0}편";
    public string Plays => $"재생 {Info.Plays:N0}회";
    public string Stars => Info.Stars == 0 ? "미평가" : $"★ {Info.Stars:F1}";
    public string Description => string.Join("   ·   ", Info.Aliases.Where(x => x != Label).Take(5));
}

public partial class Shell
{
    internal void ManageTags() => TagPanel(this, false);
    bool PreviewTagMerge(Window editor, string[] sources, string target, SavedTags next)
    {
        var draft = Pref.Snapshot();
        next.Put(draft);
        draft.CheckLists();
        var keys = sources.ToHashSet();
        var affected = Db.Items.Where(m => m.LinkedTags().Any(t => t.Sources.Any(keys.Contains) ||
            GenreTerms.TagEquality.Equals(t.Name, target))).ToArray();
        var plans = Pref.SmartLists.Zip(next.Plans).Where(p => Recovery.Signature(p.First.Criteria) != Recovery.Signature(p.Second.Criteria))
            .Select(p => p.First.Name).ToArray();
        string Describe(Movie m)
        {
            var after = m.Copy();
            after.Options = draft;
            string Tags(Movie film) => string.Join(", ", film.LinkedTags().Where(t => t.Sources.Any(keys.Contains) ||
                GenreTerms.TagEquality.Equals(t.Name, target)).Select(t => t.Name));
            return $"{m.DisplayTitle}\n{Tags(m)}  →  {Tags(after)}";
        }
        var w = new Sheet(editor, "태그 병합 확인", 692);
        w.Body.Put(Head($"‘{target}’    ·    영상 {affected.Length:N0}편    ·    저장 조건 {plans.Length:N0}개", 16));
        w.Body.Put(Txt("병합 직전에 ZIP으로 백업합니다. 원래 장르 번호와 수동 태그, 북마크에 직접 붙인 태그는 유지됩니다." +
            (Db.ChangeDays == 0 ? " 현재 변경 기록이 꺼져 있습니다." : " 최근 변경 내역에서 병합을 되돌릴 수 있습니다."), 13, Soft, false, true).Space(0, 9));
        if (plans.Length > 0)
            w.Body.Put(Txt("함께 변경할 스마트 재생목록    " + string.Join(", ", plans), 13, Amber, true, true).Space(0, 9));
        ShowDifferences(w, affected.Length, (skip, n) => affected.Skip(skip).Take(n).Select(Describe));
        w.Option("취소");
        w.Option("병합", w.Finish, true);
        return w.ShowForm() == true;
    }
    ManagedTag? TagPanel(Window parent, bool picking)
    {
        if (!picking && (HasPrompt || MaintenanceActive || importing != null || CatalogJobs.Busy))
        { Toast("영상 스캔이나 작품 조회를 마친 뒤 태그를 관리하세요."); return null; }
        var w = new Sheet(parent, picking ? "목록에 연결할 태그" : "태그 관리", Math.Min(808, SystemParameters.WorkArea.Width - 40));
        ManagedTag? chosen = null;
        var top = w.Body.Put(GridOf("* 175"));
        var search = Input();
        top.Put(search.Placeholder("태그명, 원래 이름 또는 일본어 검색").Space(0, 0, 9));
        var source = top.Put(Combo(["모든 출처", "수동 태그만", "FANZA 장르만", "숨긴 태그"]), 1);
        var head = w.Body.Put(GridOf("* a").Space(0, 12, 0, 7));
        var stats = head.Put(Txt("", 13, Green, true));
        head.Put(Txt(picking ? "연결할 태그 한 개를 선택하세요" : "Ctrl 또는 Shift로 여러 태그 선택", 12.5, Dim), 1);
        var list = w.Body.Put(SelectRows(Math.Clamp(w.MaxHeight - 400, 170, 381)));
        list.SelectionMode = picking ? SelectionMode.Single : SelectionMode.Extended;
        list.ItemTemplate = (DataTemplate)Application.Current.FindResource("TagAdmin");
        var footer = w.Body.Put(GridOf("a a a * a").Space(0, 13));
        footer.ShowIf(!picking);
        var style = footer.Put(Btn("이름·색상 변경", null, "active", null, 35));
        var merge = footer.Put(Btn("태그 병합", null, "active", null, 35).Space(6), 1);
        var hide = footer.Put(Btn("숨기기", null, "ghost", null, 35).Space(6), 2);
        var remove = footer.Put(Btn("선택 영상에서 제거", null, "ghost", null, 35), 4);
        remove.Foreground = Paint(Rose);
        w.Body.Put(Txt(picking ? "같은 이름이라도 수동 태그와 FANZA 장르를 따로 선택할 수 있습니다. 위에서 출처를 선택하세요." : "숨긴 태그는 태그 목록에서만 가려지며 검색과 영상 정보에는 남습니다. 같은 이름의 자동·수동 태그는 출처를 고른 뒤 변경하세요.",
            12.5, Dim, false, true).Space(0, 11));
        TagInfo[] rows = [];
        ManagedTag[] Selection() => list.SelectedItems.Cast<ManagedTag>().ToArray();
        string[] Keys() => Selection().SelectMany(x => x.Keys).Distinct().ToArray();
        void State()
        {
            int count = list.SelectedItems.Count;
            style.IsEnabled = count == 1;
            merge.IsEnabled = count >= 2;
            hide.IsEnabled = remove.IsEnabled = count > 0;
            hide.Content = count > 0 && Keys().All(Pref.Tags.IsHidden) ? "다시 표시" : "숨기기";
            stats.Text = $"태그 {list.Items.Count:N0}개   ·   선택 {count:N0}개";
        }
        void Draw(bool refresh)
        {
            if (refresh) rows = Db.TagIndex(source.SelectedIndex);
            w.Warn("");
            string query = GenreTerms.Key(search.Text);
            var entries = rows.Where(r => query == "" || r.Aliases.Any(x => GenreTerms.Key(x).Contains(query)))
                .Select(r => new ManagedTag(r, r.Sources)).ToArray();
            list.ItemsSource = entries;
            State();
        }
        void Change(bool combine)
        {
            var selected = Selection();
            if (selected.Length == 0 || !combine && selected.Length != 1) return;
            var ids = Keys();
            var editor = new Sheet(w, combine ? "태그 병합" : "이름과 색상 변경", 524);
            editor.Body.Put(Txt(string.Join("  ·  ", selected.Select(x => x.Label)), 15, Green, true, true));
            var label = Input(selected[0].Label);
            label.MaxLength = 64;
            editor.Body.Put(Field(combine ? "모을 태그 이름" : "표시 이름", label).Space(0, 14));
            var colors = editor.Body.Put(GridOf("* 42").Space(0, 13));
            var color = Combo(TagCatalog.Palette, selected[0].Info.Color);
            colors.Put(Field("태그 색상", color));
            var swatch = colors.Put(Box(null, TagCatalog.Colors[color.SelectedIndex], 6, null, 0).Space(10, 19, 0, 0), 1);
            color.SelectionChanged += (_, _) => swatch.Background = Paint(TagCatalog.Colors[color.SelectedIndex]);
            var reset = editor.Body.Put(Check("원래 표시 이름으로 되돌리기", false).Space(0, 14));
            reset.ShowIf(!combine);
            reset.Click += (_, _) => label.IsEnabled = reset.IsChecked != true;
            editor.Body.Put(Txt("저장한 작품 정보와 원어는 유지됩니다. 같은 표시 이름은 태그 목록에서 한 줄로 합쳐집니다.", 13, Soft, false, true).Space(0, 13));
            editor.Option("취소");
            editor.Option(combine ? "병합 저장" : "변경 저장", () =>
            {
                string next = label.Text.Trim().TrimStart('#').Trim();
                if (reset.IsChecked != true && !GenreTerms.ValidText(next, 64))
                { editor.Warn("태그 이름은 쉼표나 줄바꿈 없이 1~64자로 입력하세요."); return; }
                try
                {
                    string? newName = reset.IsChecked == true ? "" : !combine && next == selected[0].Label ? null : next;
                    SavedTags? preview = null;
                    if (reset.IsChecked != true && (combine || !GenreTerms.TagEquality.Equals(next, selected[0].Label) && Db.TagKeys(next) != null))
                    {
                        preview = Db.PlanStyles(ids, newName, color.SelectedIndex, null);
                        if (!PreviewTagMerge(editor, ids, next, preview)) return;
                    }
                    Db.StyleTags(ids, newName, color.SelectedIndex, null, preview, editor);
                    editor.Finish();
                }
                catch (Exception ex) { editor.Warn(ex.Message); }
            }, true);
            if (editor.ShowForm() == true) { search.Clear(); Draw(true); }
        }
        list.SelectionChanged += (_, _) => State();
        void Choose()
        {
            if (list.SelectedItem is not ManagedTag item) { w.Warn("먼저 태그를 선택하세요."); return; }
            chosen = item;
            w.Finish();
        }
        list.MouseDoubleClick += (_, _) => { if (picking) Choose(); else if (style.IsEnabled) Change(false); };
        search.TextChanged += (_, _) => Draw(false);
        source.SelectionChanged += (_, _) => Draw(true);
        style.Click += (_, _) => Change(false);
        merge.Click += (_, _) => Change(true);
        hide.Click += (_, _) =>
        {
            var ids = Keys();
            try { Db.StyleTags(ids, null, null, !ids.All(Pref.Tags.IsHidden)); Draw(true); }
            catch (Exception ex) { w.Warn(ex.Message); }
        };
        remove.Click += (_, _) =>
        {
            var ids = Keys().ToHashSet(StringComparer.Ordinal);
            var choices = Db.Items.Where(m => m.LinkedTags().Any(g => g.Sources.Any(ids.Contains))).Select(m => new ShelfItem(m.Key));
            var chosen = PickRows(w, false, choices, true, "제거할 영상 확인");
            if (chosen == null || !Sheet.Confirm(w, "태그 제거", $"선택한 영상 {chosen.Length:N0}편에서 지정한 태그를 뺄까요? 수동 태그는 삭제하고 자동 장르는 해당 영상에서만 숨깁니다. 원본 파일은 유지됩니다.", "태그 제거", true)) return;
            try { Db.RemoveTags(chosen.Select(x => Db.FindMovie(x.Key)!), ids); Draw(true); }
            catch (Exception ex) { w.Warn(ex.Message); }
        };
        w.Option(picking ? "취소" : "닫기");
        if (picking) w.Option("이 태그 연결", Choose, true);
        Draw(true);
        w.ShowForm();
        if (!picking) Refresh(false);
        return chosen;
    }
}

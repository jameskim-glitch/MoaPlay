using System.Windows;
using System.Windows.Controls;
using static MoaPlay.Ui;

namespace MoaPlay;

public partial class Shell
{
    static readonly string[] Scopes = ["전체 영상", "이어보기", "안 본 영상", "즐겨찾기", "자막 있는 영상",
        "별점 준 영상", "자막 없는 영상", "연결 끊긴 영상", "북마크", "시청 완료", "최근 추가 · 30일"];
    internal SmartList? activeSmart;
    string shelfId = "";
    string[]? tagSources;
    SavedTag[]? savedTerms;
    internal void ShowShelfCards(LibraryShelf set)
    {
        Navigate(set.Scenes ? Section.Bookmarks : Section.All);
        shelfId = set.Id;
        suppress = true;
        Sort.SelectedIndex = (int)Order.Manual;
        suppress = false;
        Refresh();
    }

    static int? PlayBound(string text) => string.IsNullOrWhiteSpace(text) ? null :
        int.TryParse(text, out int n) && n >= 0 ? n : -1;
    internal Filter SmartCriteria() => browse == "" ? new(QueryBox.Text, ActorBox.Text, TagBox.Text,
        PlayBound(MinBox.Text), PlayBound(MaxBox.Text), RatingBox.SelectedIndex, Scope, (Order)Sort.SelectedIndex,
        folderChoice, actorChoice, tagChoice, (WorkState)WorkBox.SelectedIndex, personKey)
    { Scene = sceneCriteria, ShelfId = shelfId, More = advanced, TagSources = tagSources, BoundTerms = savedTerms } : new();

    string SummarizeList(Filter f)
    {
        var parts = new List<string> { Scopes[(int)f.Scope] };
        if (f.Query.Trim() != "") parts.Add("검색  " + f.Query.Trim());
        if (f.Actor.Trim() != "") parts.Add("배우  " + f.Actor.Trim());
        if (f.Tag.Trim() != "") parts.Add("태그  " + f.Tag.Trim());
        if (f.ExactActor != "") parts.Add("배우  " + f.ExactActor);
        if (f.PersonKey != "") parts.Add("배우  " + (Db.ActorsIndex.Find(f.PersonKey)?.Name ?? "연결된 영상 없음"));
        if (f.ExactTag != "") parts.Add("#" + f.ExactTag + " (" + TagInfo.Origin(f.TagSources) + ")");
        if (f.TagChanges() is { Length: > 0 } renamed) parts.Add(renamed);
        if (f.ShelfId != "") parts.Add("컬렉션  " + (Pref.Shelves.Find(x => x.Id == f.ShelfId)?.Name ?? "삭제됨"));
        if (f.Folder != "") parts.Add("폴더  " + Path.GetFileName(f.Folder.TrimEnd('\\')));
        if (f.More != AdvancedRules.Empty) parts.Add(f.More.Describe());
        if (f.Stars > 0) parts.Add($"영상 ★ {f.Stars}점 이상");
        if (f.Scene != new SceneCriteria()) parts.Add(f.Scene.Describe());
        if (f.Min != null || f.Max != null) parts.Add(f.Min == f.Max ? $"재생 {f.Min}회" :
            f.Min == null ? $"재생 {f.Max}회 이하" : f.Max == null ? $"재생 {f.Min}회 이상" : $"재생 {f.Min}~{f.Max}회");
        if (f.Work != WorkState.All) parts.Add(WorkBox.Items[(int)f.Work].ToString()!);
        parts.Add(Sort.Items[(int)f.Sort].ToString()!);
        return string.Join("   ·   ", parts);
    }

    internal void ApplySmartList(SmartList list)
    {
        LoadCriteria(list.Criteria, list);
        Refresh();
    }
    void LoadCriteria(Filter f, SmartList? list)
    {
        suppress = true;
        try
        {
            browse = "";
            Scope = f.Scope;
            filters.ShowIf(false);
            QueryBox.Text = f.Query;
            ActorBox.Text = f.Actor;
            TagBox.Text = f.Tag;
            MinBox.Text = f.Min?.ToString() ?? "";
            MaxBox.Text = f.Max?.ToString() ?? "";
            RatingBox.SelectedIndex = f.Stars;
            WorkBox.SelectedIndex = (int)f.Work;
            Sort.SelectedIndex = (int)f.Sort;
            advanced = f.More;
            sceneCriteria = f.Scene;
            shelfId = f.ShelfId;
            personKey = f.PersonKey;
            actorChoice = f.ExactActor;
            tagChoice = f.ExactTag;
            tagSources = f.TagSources;
            savedTerms = f.BoundTerms;
            folderChoice = f.Folder;
            activeSmart = list;
            healthFilter = null;
        }
        finally { suppress = false; }
    }

    internal void OpenSmartLists()
    {
        if (HasPrompt || closing || MaintenanceActive) return;
        var w = new Sheet(this, "스마트 재생목록", Math.Min(754, SystemParameters.WorkArea.Width - 34));
        var top = w.Body.Put(GridOf("* a"));
        top.Put(Txt("배우, 태그, 별점 등 조건을 저장하면 새 영상과 시청 기록을 자동으로 반영합니다.",
            14, Soft, false, true).Space(0, 0, 18)).LineHeight = 21;
        var add = top.Put(Btn("새 재생목록", null, "primary", null, 36), 1);
        var current = SmartCriteria();
        bool available = healthFilter == null && browse == "" && !(current.Min < 0 || current.Max < 0 || current.Min > current.Max);
        var capture = w.Body.Put(GridOf("* a").Space(0, 16, 0, 14));
        capture.Put(Txt(available ? SummarizeList(current) : "영상 목록에서 검색한 조건을 저장할 수 있습니다.",
            13, Green, true, true).Space(0, 0, 12));
        var save = capture.Put(Btn("현재 조건 저장", null, "active", null, 34), 1);
        save.IsEnabled = available;
        w.Body.Put(Rule().Space(0, 0, 0, 12));
        var rows = Col();
        var scroll = w.Body.Put(Scroll(rows));
        scroll.MaxHeight = 384;
        SmartList? selected = null;
        bool play = false, edited = false;
        void Choose(SmartList list, bool start)
        {
            selected = list;
            play = start;
            w.Finish();
        }
        void Edit(SmartList? existing, Filter preset)
        {
            if (!EditSmartList(w, existing, preset)) return;
            edited = true;
            Draw();
        }
        void Draw()
        {
            rows.Children.Clear();
            if (Pref.SmartLists.Count == 0)
                rows.Put(Box(Col(Head("첫 재생목록을 만들어 보세요", 16),
                    Txt("예를 들어 ‘여행’ 태그가 있고 별점이 4점 이상인 영상만 모아 둘 수 있습니다.",
                        13.5, Soft, false, true).Space(0, 8)), Card, 9, Line, 20));
            foreach (var plan in Pref.SmartLists.OrderByDescending(p => p.Pinned))
            {
                List<Movie> films = [];
                int scenes = plan.Criteria.Scope == Section.Bookmarks
                    ? plan.Criteria.ApplyBookmarks(Db.Items, out films, false).Count : -1;
                if (scenes < 0) films = plan.Movies(Db.Items, false);
                int playable = films.Count(m => !m.Unavailable);
                string counts = scenes < 0 ? plan.ByWork ? $"{Db.FoldGroups(films).Count:N0}작품" : $"{films.Count:N0}파일" : $"{scenes:N0}장면  ·  {films.Count:N0}편";
                var row = GridOf("* a a a");
                var text = Col(Txt($"{(plan.Pinned ? "고정  ·  " : "")}{plan.Name}    ·    {counts}{(plan.Shuffle ? "  ·  섞기" : "")}", 15, White, true).Hint(plan.Name),
                    Txt(SummarizeList(plan.Criteria), 12.5, Soft, false, true).Space(0, 6));
                var open = row.Put(Btn(text, () => Choose(plan, false), "ghost", null, double.NaN).Hint(plan.Name + " 목록 보기"));
                open.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                open.Padding = new(11, 9, 12, 9);
                row.Put(ActionBtn("play", scenes < 0 ? "연속 재생" : "장면만 재생", () => Choose(plan, true), "active", 35).Space(6, 0, 8), 1).IsEnabled = playable > 0;
                row.Put(IconBtn("edit", "재생목록 수정", () => Edit(plan, plan.Criteria), 33), 2);
                row.Put(IconBtn("trash", "재생목록 삭제", () =>
                {
                    if (!Sheet.Confirm(w, "재생목록 삭제", $"‘{plan.Name}’의 조건만 지울까요? 영상과 자막은 유지됩니다.", "삭제", true)) return;
                    try
                    {
                        Db.SaveSmartLists(Pref.SmartLists.Where(item => item.Id != plan.Id).ToList());
                        edited = true;
                        Draw();
                    }
                    catch (Exception ex) { w.Warn(ex.Message); }
                }, 33, Rose).Space(0, 0, 7), 3);
                rows.Put(Box(row, Card, 9, Line, 5).Space(0, 0, 3, 7));
            }
        }
        save.Click += (_, _) => Edit(null, current);
        add.Click += (_, _) => Edit(null, new());
        w.Body.Put(Txt("이름을 누르면 목록이 열립니다. 북마크 목록에서는 장면만 재생하거나 영상 단위로 볼 수 있습니다. 연결이 끊긴 파일은 건너뜁니다.",
            12.5, Dim, false, true).Space(0, 10)).LineHeight = 20;
        w.Option("닫기");
        Draw();
        w.ShowForm();
        if (selected != null)
        {
            ApplySmartList(selected);
            if (play) StartList(selected);
        }
        else if (edited && activeSmart == null) Refresh(false);
        else if (edited && activeSmart != null)
        {
            var updated = Pref.SmartLists.Find(l => l.Id == activeSmart.Id);
            if (updated == null) Navigate(Section.All);
            else ApplySmartList(updated);
        }
    }

    internal bool EditSmartList(Window owner, SmartList? existing, Filter f)
    {
        var w = new Sheet(owner, existing == null ? "새 스마트 재생목록" : "재생목록 수정", 644);
        var id = existing?.Id ?? Guid.NewGuid().ToString("N");
        var name = Input(existing?.Name ?? "");
        name.MaxLength = 64;
        w.Body.Put(Field("재생목록 이름", name.Placeholder("예시   별점 높은 여행 영상")));
        var fields = w.Body.Put(GridOf("* *", "a a a a").Space(0, 13));
        var actor = Input(f.Actor);
        var tag = Input(f.Tag);
        var query = Input(f.Query);
        var min = Input(f.Min?.ToString() ?? "");
        var max = Input(f.Max?.ToString() ?? "");
        var stars = Combo(RatingBox.Items.Cast<string>().ToArray(), f.Stars);
        var section = Combo(Scopes, (int)f.Scope);
        var order = Combo(Sort.Items.Cast<string>().ToArray(), (int)f.Sort);
        var work = Combo(WorkBox.Items.Cast<string>().ToArray(), (int)f.Work);
        fields.Put(Field("배우", actor.Placeholder("여러 이름은 쉼표로 구분")).Space(0, 0, 6));
        fields.Put(Field("태그", tag.Placeholder("여러 태그를 모두 포함")).Space(6), 1);
        fields.Put(Field("영상 별점", stars).Space(0, 12, 6), 0, 1);
        var counts = GridOf("* a *");
        counts.Put(min.Placeholder("최소"));
        counts.Put(Txt("–", 14, Dim).Space(5, 0, 5), 1);
        counts.Put(max.Placeholder("최대"), 2);
        fields.Put(Field("영상 재생수", counts).Space(6, 12), 1, 1);
        fields.Put(Field("대상", section).Space(0, 12, 6), 0, 2);
        fields.Put(Field("재생 순서", order).Space(6, 12), 1, 2);
        fields.Put(Field("검색어", query.Placeholder("제목, 품번, 북마크 등")).Space(0, 12, 6), 0, 3);
        fields.Put(Field("작품 정보", work).Space(6, 12), 1, 3);
        var switches = w.Body.Put(new WrapPanel().Space(0, 13));
        var unit = switches.Put(Check("작품 단위로 재생", existing?.ByWork ?? true).Space(0, 0, 18));
        unit.Hint("해제하면 파일별로 재생합니다. 작품 단위에서는 검색에 맞는 대표 버전 하나 또는 정렬된 분할 영상만 재생합니다.");
        var shuffle = switches.Put(Check("시작할 때 섞기", existing?.Shuffle == true).Space(0, 0, 18));
        var pin = switches.Put(Check("상단에 고정", existing?.Pinned == true));
        var scene = f.Scene;
        Action updateScene = () => { };
        var clipFilter = w.Body.Put(ActionBtn("filter", "장면 필터와 정렬", () =>
        {
            if (EditSceneCriteria(w, scene) is { } next) { scene = next; updateScene(); }
        }, "active", 34).Space(0, 10));
        bool locked = (f.ShelfId + f.Folder + f.ExactActor + f.ExactTag + f.PersonKey).Length > 0;
        var keep = w.Body.Put(Check("선택한 컬렉션·배우·태그·폴더의 정확한 일치 조건 유지", locked).Space(0, 13));
        keep.ShowIf(locked);
        var status = Txt("", 13, Green, true, true).Space(0, 16);
        var extras = f.More;
        var selectedLabel = f.ExactTag;
        var selectedKeys = f.TagSources;
        var bound = f.BoundTerms;
        if (f.ExactTag != "")
        {
            var row = w.Body.Put(GridOf("* a").Space(0, 11));
            var detail = row.Put(Txt("#" + selectedLabel + "   ·   " + TagInfo.Origin(selectedKeys), 13, Soft, true, true).Space(0, 0, 8));
            if (selectedKeys == null && Db.TagKeys(f.ExactTag) == null)
                detail.Text += "   ·   이전 이름에 맞는 태그가 없습니다. 연결할 태그를 고르세요.";
            else if (selectedKeys is { Length: > 1 })
                detail.Text += "   ·   여러 출처가 함께 연결되어 있습니다.";
            row.Put(Btn("태그 다시 연결", () =>
            {
                if (TagPanel(w, true) is not { } picked) return;
                selectedLabel = picked.Label;
                selectedKeys = picked.Keys;
                keep.IsChecked = true;
                detail.Text = "#" + picked.Label + "   ·   " + picked.Info.Kind;
                Preview();
            }, "active", null, 33), 1);
        }
        if (f.TagChanges() is { Length: > 0 } updates)
        {
            var line = w.Body.Put(GridOf("* a").Space(0, 10));
            line.Put(Txt("연결된 태그  " + updates, 13, Soft, true, true).Space(0, 0, 8));
            line.Put(Btn("입력한 이름으로 다시 찾기", () =>
            {
                bound = null;
                line.ShowIf(false);
                Preview();
            }, "ghost", null, 33), 1);
        }
        w.Body.Put(ActionBtn("filter", "고급 검색 조건 편집", () =>
        {
            if (EditAdvanced(w, extras, f.Folder != "", actor, tag) is not { } changed) return;
            extras = changed;
            Preview();
        }, "active", 34).Space(0, 13));
        w.Body.Put(status);
        Filter Get() => new(query.Text.Trim(), actor.Text.Trim(), tag.Text.Trim(), PlayBound(min.Text), PlayBound(max.Text),
            stars.SelectedIndex, (Section)section.SelectedIndex, (Order)order.SelectedIndex,
            keep.IsChecked == true ? f.Folder : "", keep.IsChecked == true ? f.ExactActor : "",
            keep.IsChecked == true ? selectedLabel : "", (WorkState)work.SelectedIndex, keep.IsChecked == true ? f.PersonKey : "")
        { Scene = (Section)section.SelectedIndex == Section.Bookmarks ? scene : new(), TagSources = keep.IsChecked == true ? selectedKeys : null, BoundTerms = bound, ShelfId = keep.IsChecked == true ? f.ShelfId : "", More = keep.IsChecked == true ? extras : extras with { DirectOnly = false } };
        void Preview()
        {
            var rule = Get();
            clipFilter.ShowIf(rule.Scope == Section.Bookmarks);
            int Count()
            {
                var found = rule.Apply(Db.Items, false);
                return unit.IsChecked == true ? Db.FoldGroups(found).Count : found.Count;
            }
            status.Text = rule.Min < 0 || rule.Max < 0 || rule.Min > rule.Max ? "재생수 범위를 확인하세요." :
                rule.Scope == Section.Bookmarks ? $"일치하는 장면 {rule.ApplyBookmarks(Db.Items, out var found, false).Count:N0}개  ·  영상 {found.Count:N0}편    ·    {SummarizeList(rule)}" :
                $"지금 일치하는 {Count():N0}{(unit.IsChecked == true ? "작품" : "파일")}    ·    {SummarizeList(rule)}";
        }
        var wait = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(230) };
        wait.Tick += (_, _) => { wait.Stop(); Preview(); };
        w.Closed += (_, _) => wait.Stop();
        foreach (var input in new[] { query, actor, tag, min, max }) input.TextChanged += (_, _) => { wait.Stop(); wait.Start(); };
        foreach (var select in new[] { stars, section, order, work }) select.SelectionChanged += (_, _) => Preview();
        updateScene = Preview;
        unit.Click += (_, _) => Preview();
        keep.Click += (_, _) => Preview();
        Preview();
        w.Loaded += (_, _) => name.Focus();
        w.Option("취소");
        w.Option("목록 저장", () =>
        {
            try
            {
                var next = new SmartList(id, name.Text.Trim(), Get()) { ByWork = unit.IsChecked == true, Pinned = pin.IsChecked == true, Shuffle = shuffle.IsChecked == true };
                var lists = new List<SmartList>(Pref.SmartLists);
                if (existing == null) lists.Insert(0, next);
                else lists[lists.IndexOf(existing)] = next;
                Db.SaveSmartLists(lists);
                w.Finish();
            }
            catch (Exception ex) { w.Warn(ex.Message); }
        }, true);
        return w.ShowForm();
    }
}

using System.Windows;
using System.Windows.Controls;
using static MoaPlay.Ui;

namespace MoaPlay;

public partial class Shell
{
    async Task PrimeRuleHeaders(List<Movie> movies, CancellationToken ct)
    {
        if (!Pref.NeedsRuleProbe || movies.Count == 0) return;
        var existing = Db.Items.Select(m => m.FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var film in movies.Where(m => !existing.Contains(m.FilePath) && (m.Duration <= 0 || m.Height == 0)))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (PlayerWindow != null) await Task.Delay(150, ct);
                var info = await Task.Run(() => Media.Probe(film.FilePath, ct), ct);
                if (info.Duration > 0) film.Duration = info.Duration;
                if (info.Width > 0) { film.Width = info.Width; film.Height = info.Height; }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested) { Paths.Log("rule-probe", ex); }
        }
    }

    internal void ClassificationPanel()
    {
        if (HasPrompt || MaintenanceActive || importing != null) return;
        var w = new Sheet(this, "자동 분류", 784);
        var head = w.Body.Put(GridOf("* a"));
        head.Put(Head("위에서부터 조건을 확인합니다", 17));
        var add = head.Put(ActionBtn("plus", "규칙 추가", null, "primary", 35), 1);
        w.Body.Put(Txt("새 영상과 작품 정보 조회 결과에 자동 적용할 규칙을 고르세요. 기존 영상은 미리보기에서 적용하며 직접 등록한 정보는 유지합니다.",
            13, Soft, false, true).Space(0, 9, 0, 12));
        var rows = Col();
        var scroller = w.Body.Put(Scroll(rows));
        scroller.MaxHeight = Math.Clamp(w.MaxHeight - 304, 178, 424);
        var target = w.Body.Put(Combo(["보관함 전체", $"현재 검색 결과  ·  {VisibleItems.Count:N0}편", $"선택한 영상  ·  {captionSelection.Count:N0}편"],
            captionSelection.Count == 0 ? 0 : 2).Space(0, 13));
        var count = w.Body.Put(Txt("", 13, Green, true, true).Space(0, 10));
        bool changed = false;
        Movie[] Films() => target.SelectedIndex switch
        {
            1 => [..VisibleItems], 2 => captionSelection.Select(Db.FindMovie).OfType<Movie>().ToArray(), _ => [..Db.Items]
        };
        void Store(List<FilingRule> list)
        {
            try { Db.CommitSettings(p => p.FilingRules = list); w.Warn(""); Draw(); }
            catch (Exception ex) { w.Warn(ex.Message); }
        }
        void Edit(FilingRule? old)
        {
            if (RuleEditor(w, old) is not { } result) return;
            var next = Pref.FilingRules.ToList();
            if (old == null) next.Add(result); else next[next.IndexOf(old)] = result;
            Store(next);
        }
        void Stats()
        {
            var items = Films();
            int pending = Pref.FilingRules.Any(r => r.Enabled && r.NeedsHeader) ? items.Count(m => m.Height <= 0 || m.Duration <= 0) : 0;
            count.Text = $"사용 중 {Pref.FilingRules.Count(r => r.Enabled):N0}개   ·   대상 {items.Length:N0}편" +
                (pending > 0 ? $"   ·   길이·화질 미확인 {pending:N0}편" : "");
        }
        void Draw()
        {
            rows.Children.Clear();
            if (Pref.FilingRules.Count == 0)
                rows.Put(Box(Col(Head("첫 번째 규칙을 만들어 보세요", 16), Txt("예를 들어 ‘여행’ 폴더 안에 있는 1080p 이상 영상에 ‘여행’, ‘고화질’ 태그를 추가할 수 있습니다.",
                    13, Soft, false, true).Space(0, 8)), Card, 9, Line, 19));
            foreach (var rule in Pref.FilingRules)
            {
                int i = Pref.FilingRules.IndexOf(rule);
                var line = GridOf("a * a a a a");
                var toggle = line.Put(Check("", rule.Enabled).Space(3, 0, 7)).Hint("규칙 사용");
                toggle.Click += (_, _) => Store(Pref.FilingRules.Select(r => r == rule ? r with { Enabled = toggle.IsChecked == true } : r).ToList());
                string title = $"{i + 1:00}   {rule.Name}   ·   {(rule.Automatic ? "자동" : "수동")}" + (rule.Stop ? "   ·   일치 시 중지" : "");
                string scope = string.Join(rule.Any ? " 또는 " : " 그리고 ", rule.Conditions.Select(t => t.Summary)) +
                    (rule.Except.Length == 0 ? "" : "   /   제외  " + string.Join(" 또는 ", rule.Except.Select(t => t.Summary)));
                var shelf = Pref.Shelves.Find(s => !s.Scenes && s.Id == rule.Shelf);
                string apply = string.Join("   ·   ", new[] { rule.Tags == "" ? "" : "태그  " + rule.Tags, rule.Actors == "" ? "" : "배우  " + rule.Actors,
                    rule.Shelf == "" ? "" : "컬렉션  " + (shelf?.Name ?? "삭제됨") }.Where(t => t != ""));
                line.Put(Col(Txt(title, 14.5, rule.Enabled ? White : Dim, true).Hint(title),
                    Txt(scope, 12.5, Soft).Hint(scope).Space(0, 4), Txt(apply, 12.5, rule.Shelf != "" && shelf == null ? Amber : Green).Hint(apply).Space(0, 4)).Space(0, 0, 8), 1);
                void Move(int direction)
                {
                    var next = Pref.FilingRules.ToList();
                    (next[i + direction], next[i]) = (next[i], next[i + direction]);
                    Store(next);
                }
                line.Put(Btn("↑", () => Move(-1), "ghost", 31, 31), 2).IsEnabled = i > 0;
                line.Put(Btn("↓", () => Move(1), "ghost", 31, 31), 3).IsEnabled = i + 1 < Pref.FilingRules.Count;
                line.Put(IconBtn("edit", "규칙 편집", () => Edit(rule), 33), 4);
                line.Put(IconBtn("trash", "규칙 삭제", () =>
                {
                    if (Sheet.Confirm(w, "자동 분류 규칙 삭제", $"‘{rule.Name}’ 규칙만 지울까요? 이미 분류한 결과는 유지됩니다.", "삭제", true))
                        Store(Pref.FilingRules.Where(r => r != rule).ToList());
                }, 32, Rose), 5);
                rows.Put(Box(line, Card, 9, Line, 11).Space(0, 0, 5, 6));
            }
            Stats();
        }
        add.Click += (_, _) => Edit(null);
        target.SelectionChanged += (_, _) => Stats();
        w.Option("길이·화질 확인", () => FillVideoInfo(w), false, "ghost");
        w.Option("닫기");
        w.Option("적용 미리보기", () =>
        {
            try
            {
                var plan = Db.Classify(Films());
                if (PreviewRules(w, plan)) { changed = true; Stats(); }
            }
            catch (Exception ex) { w.Warn(ex.Message); }
        }, true);
        Draw();
        w.ShowForm();
        if (changed) Refresh(false);
    }

    bool PreviewRules(Window owner, RulePreview review)
    {
        var w = new Sheet(owner, "자동 분류 미리보기", 727);
        int n = review.Changes.Length;
        w.Body.Put(Head($"{review.Films.Length:N0}편 중 {n:N0}편이 바뀝니다", 17));
        w.Body.Put(Txt(Db.ChangeDays == 0 ? "변경 내역 보관이 꺼져 있어 적용 후 되돌릴 수 없습니다." :
            "표시한 항목만 추가합니다. 최근 변경 내역에서 한 번에 되돌릴 수 있습니다.", 13, Db.ChangeDays == 0 ? Amber : Soft, false, true).Space(0, 9, 0, 12));
        var rows = Col();
        w.Body.Put(Scroll(rows)).MaxHeight = Math.Clamp(w.MaxHeight - 245, 170, 520);
        int limit = 0;
        void More()
        {
            if (limit > 0) rows.Children.RemoveAt(rows.Children.Count - 1);
            foreach (var c in review.Changes.Skip(limit).Take(50))
                rows.Put(Box(Txt(c.Text, 13.5, White, false, true), Card, 8, Line, 13).Space(0, 0, 4, 6));
            limit += 50;
            if (n > limit) rows.Put(Btn("더 보기", More));
        }
        More();
        w.Option("취소");
        w.Option("분류 적용", () =>
        {
            try { Db.ApplyClassification(review); w.Finish(); }
            catch (Exception ex) { w.Warn(ex.Message); }
        }, true).IsEnabled = n > 0;
        return w.ShowForm();
    }

    FilingRule? RuleEditor(Window owner, FilingRule? old)
    {
        var w = new Sheet(owner, old == null ? "자동 분류 규칙 추가" : "자동 분류 규칙 편집", 690);
        var name = Input(old?.Name ?? "");
        name.MaxLength = 64;
        w.Body.Put(Field("이름", name.Placeholder("예시   여행 영상 모으기")));
        var mode = w.Body.Put(Combo(["모든 조건과 일치  ·  AND", "조건 하나 이상 일치  ·  OR"], old?.Any == true ? 1 : 0).Space(0, 14));
        var include = new List<Func<RuleTerm>>();
        var except = new List<Func<RuleTerm>>();
        var controls = Col();
        w.Body.Put(Scroll(controls).Space(0, 6)).MaxHeight = 229;
        var positive = controls.Put(Col());
        var negative = controls.Put(Col());
        void Add(RuleTerm? item, bool omit)
        {
            var collection = omit ? except : include;
            if (collection.Count >= 20) { w.Warn("조건은 종류별로 20개까지 추가할 수 있습니다."); return; }
            var parent = omit ? negative : positive;
            var row = parent.Put(GridOf("44 157 108 * a").Space(0, 5, 3));
            row.Put(Txt(omit ? "제외" : "조건", 13, omit ? Amber : Green, true));
            var field = row.Put(Combo(RuleTerm.Fields, (int)(item?.Field ?? RuleField.Title)).Space(0, 0, 6), 1);
            var op = row.Put(Combo(["포함"]).Space(0, 0, 6), 2);
            var value = Input(item?.Text ?? "");
            value.MaxLength = 500;
            row.Put(value.Placeholder("비교할 값"), 3);
            RuleCompare[] choices = [];
            void Reset(RuleCompare? selected)
            {
                choices = RuleTerm.Modes((RuleField)field.SelectedIndex);
                op.ItemsSource = choices.Select(c => RuleTerm.Operations[(int)c]).ToArray();
                op.SelectedIndex = Math.Max(0, Array.IndexOf(choices, selected ?? choices[0]));
            }
            field.SelectionChanged += (_, _) => Reset(null);
            op.SelectionChanged += (_, _) => value.IsEnabled = op.SelectedIndex >= 0 && choices[op.SelectedIndex] is not (RuleCompare.Has or RuleCompare.Missing);
            Reset(item?.Compare);
            RuleTerm Read() => new((RuleField)field.SelectedIndex, choices[op.SelectedIndex], value.IsEnabled ? value.Text.Trim() : "");
            collection.Add(Read);
            row.Put(IconBtn("x", "조건 지우기", () => { collection.Remove(Read); parent.Children.Remove(row); }, 30).Space(5), 4);
        }
        foreach (var item in old?.Conditions ?? [new(RuleField.Title, RuleCompare.Contains, "")]) Add(item, false);
        foreach (var item in old?.Except ?? []) Add(item, true);
        w.Body.Put(Row(Btn("＋ 조건", () => Add(null, false), "active", null, 30),
            Btn("＋ 제외 조건", () => Add(null, true), "chip", null, 30).Space(7),
            Txt("제외 조건 중 하나라도 맞으면 건너뜁니다.", 12.5, Soft).Space(10)).Space(0, 8));
        var tags = Input(old?.Tags ?? "");
        var actors = Input(old?.Actors ?? "");
        tags.MaxLength = actors.MaxLength = 1000;
        var actions = w.Body.Put(GridOf("* *").Space(0, 12));
        actions.Put(Field("추가할 태그", tags.Placeholder("쉼표로 구분")).Space(0, 0, 6));
        actions.Put(Field("추가할 배우", actors.Placeholder("쉼표로 구분")).Space(6), 1);
        var shelves = Pref.Shelves.Where(s => !s.Scenes).ToList();
        var target = Combo(["추가하지 않음", ..shelves.Select(s => s.Name)], 1 + shelves.FindIndex(x => x.Id == old?.Shelf));
        w.Body.Put(Field("영상 컬렉션에 추가", target).Space(0, 12));
        var auto = w.Body.Put(Check("새 영상과 작품 정보 조회 결과에 자동 적용", old?.Automatic ?? true).Space(0, 12));
        var stop = w.Body.Put(Check("이 규칙이 맞으면 이 영상의 다음 규칙은 건너뛰기", old?.Stop == true).Space(0, 9));
        FilingRule? result = null;
        w.Option("취소");
        w.Option("규칙 저장", () =>
        {
            var candidate = new FilingRule(old?.Id ?? Guid.NewGuid().ToString("N"), name.Text.Trim(),
                include.Select(f => f()).ToArray(), except.Select(f => f()).ToArray(), SceneMark.Labels(tags.Text), SceneMark.Labels(actors.Text),
                target.SelectedIndex == 0 ? "" : shelves[target.SelectedIndex - 1].Id, mode.SelectedIndex == 1,
                stop.IsChecked == true, auto.IsChecked == true, old?.Enabled ?? true);
            try { FilingRule.Check([candidate]); }
            catch (Exception ex) { w.Warn(ex.Message); return; }
            result = candidate;
            w.Finish();
        }, true);
        w.ShowForm();
        return result;
    }
}

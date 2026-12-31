using System.Windows;
using System.Windows.Controls;
using static MoaPlay.Ui;

namespace MoaPlay;

internal sealed partial class TranslationCompare
{
    internal const int Suspicious = 0, All = 1, Changed = 2, Range = 3, FirstReason = 4, PageSize = 20;
    internal readonly ComboBox? Filter;
    readonly StackPanel startField, countField;
    readonly HashSet<int> flaggedTargets = [], rangeTargets = [];
    HashSet<int> Targets => Filter?.SelectedIndex == Range ? rangeTargets :
        Filter?.SelectedIndex == TermsFilter ? termTargets : flaggedTargets;
    readonly TextBlock pageLabel = Txt("", 13, Soft, true);
    readonly TextBlock changed = Txt("", 13, Green, true);
    Button allRows = null!, clearRows = null!, previous = null!, next = null!;
    bool changingFilter;
    int page;
    string grid = "";
    int[] VisibleRows => Draft == null ? scope : scope.Skip(page * PageSize).Take(PageSize).ToArray();

    string[] FilterLabels()
    {
        var issues = Draft!.Issues;
        return [$"의심 구간  {issues.Count(f => f != 0):N0}", $"전체 자막  {issues.Length:N0}",
            $"바꾼 줄  {Draft.Count:N0}", "현재 구간",
            ..SubtitleChecks.Reasons.Select(r => $"{r.Name}  {issues.Count(f => (f & r.Flag) != 0):N0}"),
            $"사전 일치  {Enumerable.Range(0, issues.Length).Count(Draft.Matched):N0}",
            $"자동 선택  {Draft.AutoCount:N0}", $"미확인  {pendingRows.Count(i => !Draft.Confirmed(i)):N0}",
            $"직접 표시  {pinned.Count:N0}"];
    }

    void UpdateFilterLabels()
    {
        if (Filter == null) return;
        int index = Filter.SelectedIndex;
        changingFilter = true;
        Filter.ItemsSource = FilterLabels();
        Filter.SelectedIndex = index;
        changingFilter = false;
    }

    void BuildReviewBar()
    {
        var tools = controls.Put(GridOf("a a * a a a a").Space(0, 4, 0, 9));
        allRows = tools.Put(Btn("범위 전체 선택", () => SelectScope(true), "chip", null, 30)
            .Hint("현재 검수 범위의 모든 페이지를 체크합니다."));
        clearRows = tools.Put(Btn("선택 해제", () => SelectScope(false), "", null, 30).Space(6)
            .Hint("현재 검수 범위에서 재번역 체크를 풉니다. 고른 번역은 유지합니다."), 1);
        tools.Put(summary.Space(12, 0, 10), 2);
        tools.Put(changed.Space(0, 0, 10), 3);
        previous = tools.Put(Btn("이전", () => MovePage(-1), "", 55, 30).Hint("이전 20줄"), 4);
        tools.Put(pageLabel.Space(9, 0, 9), 5);
        next = tools.Put(Btn("다음", () => MovePage(1), "", 55, 30).Hint("다음 20줄"), 6);
        foreach (var b in new[] { previous, next, allRows, clearRows }) b.Padding = new(9, 2, 9, 2);
    }

    void MovePage(int delta)
    {
        if (Busy) return;
        page = Math.Clamp(page + delta, 0, Math.Max(0, scope.Length - 1) / PageSize);
        if (VisibleRows.FirstOrDefault(-1) is var line && line >= 0) lastLine = line;
        RenderRows();
        scroll.ScrollToTop();
        Buttons();
    }

    void SelectScope(bool value)
    {
        if (Busy) return;
        if (value) Targets.UnionWith(scope);
        else Targets.ExceptWith(scope);
        RenderRows();
        Buttons();
    }

    void Buttons()
    {
        controls.IsEnabled = rows.IsEnabled = !Busy;
        cancel.ShowIf(Busy);
        compare.ShowIf(!Busy);
        copy.ShowIf(!Busy && (Draft is { Count: > 0 } || columns.Values.Any(c => scope.Any(c.Values.ContainsKey))));
        bool editable = Draft != null;
        int count = editable ? scope.Count(Targets.Contains) : scope.Length;
        compare.IsEnabled = count > 0 && columns.Count > 0;
        UpdateReviewTools(count);
        save.IsEnabled = !Busy && Draft != null && (HasDecisions || CanKeepAll);
        if (editable)
        {
            int pages = Math.Max(1, (scope.Length + PageSize - 1) / PageSize);
            pageLabel.Text = $"{page + 1:N0} / {pages:N0}";
            previous.IsEnabled = page > 0;
            next.IsEnabled = page < pages - 1;
            allRows.IsEnabled = count < scope.Length;
            clearRows.IsEnabled = count > 0;
            summary.Text = $"범위 {scope.Length:N0}줄 중 {count:N0}줄 체크";
            changed.Text = $"전체 변경 {Draft!.Count:N0}줄";
            if (!stale)
                progressText.Text = $"확인 {Draft.Reviewed:N0} / {original.Length:N0}줄  ·  " +
                    (unmapped.Count > 0 ? "미확인 줄 번호 없음" : $"미확인 {pendingRows.Count(i => !Draft.Confirmed(i)):N0}줄") + "  ·  자동 저장";
            changed.ToolTip = "다른 페이지와 범위에서 고른 번역도 모두 새 자막에 저장됩니다.";
            compare.Content = count > 0 ? $"{count:N0}줄 재번역" : "선택 재번역";
            compare.ToolTip = "현재 검수 범위에서 체크한 줄만 번역합니다. 같은 조건으로 완료한 결과는 다시 씁니다.";
            save.Content = Draft.Count > 0 ? "새 자막 저장 및 적용" : Draft.Reviewed > 0 ? "확인 결과 저장" :
                CanKeepAll ? "기존 번역으로 검수 완료" : "새 자막 저장 및 적용";
            save.ToolTip = Draft.Count > 0 ? $"고른 {Draft.Count:N0}줄을 바꾼 새 자막을 적용합니다. 남은 미확인 줄은 검수 대기에 남습니다.   Ctrl+S" :
                Draft.Reviewed > 0 ? "새 자막 사본 없이 확인한 줄만 기록합니다.   Ctrl+S" :
                CanKeepAll ? "현재 검수의 미확인 대사를 기존 번역으로 승인합니다. 사본을 만들지 않습니다.   Ctrl+S" :
                "기존 번역을 눌러 확인하거나 다른 번역을 골라 주세요.";
            compare.Background = Paint(save.IsEnabled ? Deep : Green);
            compare.Foreground = Paint(save.IsEnabled ? Green : "#09251F");
            save.Background = Paint(save.IsEnabled ? Green : Deep);
            save.Foreground = Paint(save.IsEnabled ? "#09251F" : Green);
        }
        foreach (var (mode, column) in columns)
        {
            column.Select.ShowIf(!Blind && (!editable || Filter!.SelectedIndex == Range) && !Busy && Results.ContainsKey(mode));
            bool current = mode == db.Settings.Translation && (!CaptionModels.Surround(mode) ||
                db.Settings.ContextRadius == Context.SelectedIndex);
            column.Select.Content = current ? "기본 모델 ✓" : "기본으로 지정";
            column.Select.IsEnabled = !current;
        }
        if (!Busy) SaveDraft();
    }

    void Preview(bool resetPage = false)
    {
        if (Busy || changingFilter) return;
        MaskScreen();
        Results.Clear();
        columns.Clear();
        rows.Children.Clear();
        header.Child = null;
        if (resetPage) { page = 0; scroll.ScrollToTop(); }
        bar.Value = 0;
        scope = [];
        summary.Text = "";
        int filter = Filter?.SelectedIndex ?? Range;
        startField.ShowIf(filter == Range);
        countField.ShowIf(filter == Range);
        if (filter == Range)
        {
            if (!int.TryParse(First.Text.Trim(), out int number) || number < 1 || number > original.Length)
            {
                SetStatus($"시작 줄은 1부터 {original.Length:N0}까지 입력하세요.", true);
                Buttons();
                return;
            }
            scope = Enumerable.Range(number - 1, Math.Min(original.Length - number + 1,
                Counts[Math.Max(0, Count.SelectedIndex)])).ToArray();
            if (Draft != null && resetPage)
            {
                rangeTargets.Clear();
                rangeTargets.UnionWith(scope);
            }
        }
        else
        {
            scope = Enumerable.Range(0, original.Length).Where(i => filter switch
            {
                Suspicious => Draft!.Issues[i] != ReviewIssue.None,
                All => true,
                Changed => Draft!.Picked(i) != null,
                _ when filter == TermsFilter => Draft!.Matched(i),
                _ when filter == AutoFilter => Draft!.AutoReason(i) != null,
                _ when filter == PendingFilter => pendingRows.Contains(i) && !Draft!.Confirmed(i),
                _ when filter == MarkFilter => pinned.Contains(i),
                _ => (Draft!.Issues[i] & SubtitleChecks.Reasons[filter - FirstReason].Flag) != 0
            }).ToArray();
        }
        page = Math.Min(page, Math.Max(0, scope.Length - 1) / PageSize);
        foreach (var mode in displayOrder)
            if (Choices[mode].IsChecked == true && Choices[mode].IsEnabled) columns.Add(mode, LoadColumn(mode));
        if (Draft == null)
            summary.Text = $"{scope[0] + 1:N0}–{scope[^1] + 1:N0}줄   ·   {original[scope[0]].StartLabel}  →  {original[scope[^1]].EndLabel}     /     모델 {columns.Count}개";
        if (columns.Count == 0) SetStatus("비교할 모델을 선택하세요. 자막 모델 관리에서 파일을 연결할 수 있습니다.", true);
        else if (Draft == null) SetStatus("한 번에 한 모델씩 이 PC에서 번역합니다. 이 창에서 완료된 결과는 유지됩니다.");
        else if (filter == TermsFilter) SetStatus("사전 제안 또는 적용 전 번역을 눌러 한 줄씩 고를 수 있습니다.");
        else if (reviewedBefore && !HasDecisions && filter == Suspicious)
            SetStatus("이미 검수를 마친 자막입니다. 의심 구간은 자동 검사에서 참고용으로 표시한 대사입니다.");
        else if (CanKeepAll && !HasDecisions) SetStatus("기존 번역을 눌러 확인하거나 새 번역을 고르세요. 체크는 재번역할 줄을 선택합니다.");
        else SetStatus("체크한 줄만 재번역합니다. 직접 고른 번역은 자동 선택해도 유지합니다.");
        grid = (Draft == null ? "1.16*" : "1.42* 1.13*") + string.Concat(columns.Keys.Select(_ => " *"));
        var headings = GridOf(grid);
        header.Child = headings;
        static StackPanel Heading(string label, string hint, string color = White) =>
            Col(Txt(label, 14, color, true, true).Hint(label), Txt(hint, 12.5, Soft).Space(0, 4).Hint(hint)).Space(11, 9, 7, 9);
        headings.Put(Heading("원문", Draft == null ? "시작 시각 · 대사" : "체크한 줄만 재번역"));
        int col = 1;
        if (Draft != null) headings.Put(Heading("기존 번역", "눌러서 확인 또는 되돌리기"), col++);
        foreach (var (mode, column) in columns)
        {
            var top = headings.Put(Heading(VisibleName(mode), "", Green), col++);
            column.Info = (TextBlock)top.Children[1];
            column.Select = top.Put(Btn("", () => Use(mode), "active", null, 29).Space(0, 8));
            column.Select.HorizontalAlignment = HorizontalAlignment.Left;
            Summarize(mode, column);
        }
        RenderRows();
        Buttons();
    }

    void RenderRows()
    {
        rows.Children.Clear();
        if (scope.Length == 0)
        {
            if (Filter?.SelectedIndex == PendingFilter && HasDecisions)
            {
                rows.Put(Col(Head("미확인 대사를 모두 검토했습니다.", 16),
                    Txt("아래 저장 버튼을 누르면 검수 결과가 작업 목록에 반영됩니다.", 14, Soft).Space(0, 6),
                    Btn("전체 자막 보기", () => Filter.SelectedIndex = All, "active").Space(0, 14).At(HorizontalAlignment.Left))
                    .At(HorizontalAlignment.Center).Space(0, 24));
                return;
            }
            string message = Filter?.SelectedIndex switch
            {
                Suspicious => "자동 검사에서 의심 구간을 찾지 못했습니다.",
                Changed => "아직 바꾼 줄이 없습니다.",
                _ => "이 조건과 일치하는 대사가 없습니다."
            };
            rows.Put(Col(Head(message, 16), Txt("전체 자막에서 원하는 대사를 직접 체크할 수 있습니다.", 14, Soft).Space(0, 6),
                Btn("전체 자막 보기", () => Filter!.SelectedIndex = All, "active").Space(0, 14).At(HorizontalAlignment.Left))
                .At(HorizontalAlignment.Center).Space(0, 24));
            return;
        }
        int n = 0;
        foreach (int i in VisibleRows)
            rows.Put(Box(RenderRow(i), n++ % 2 == 0 ? Card : Bar, 0));
    }

    Grid RenderRow(int i)
    {
        var cue = original[i];
        var row = GridOf(grid);
        row.MinHeight = 66;
        var source = row.Put(Col().Space(11, 11, 9, 11));
        var detail = source.Put(GridOf("a *"));
        if (Draft != null)
        {
            var tick = detail.Put(Check("", Targets.Contains(i)).Hint($"{i + 1}번 줄 재번역"));
            tick.Click += (_, _) =>
            {
                if (tick.IsChecked == true) Targets.Add(i);
                else Targets.Remove(i);
                lastLine = i;
                Buttons();
            };
        }
        detail.Put(Txt($"{i + 1:N0}    {cue.StartLabel}", 12.5, Soft, true, true).Hint(cue.Range), 1);
        source.Put(Txt(cue.Text, 14, White, false, true).Space(0, 5)).LineHeight = 21;
        string rule = Draft?.TermLabel(i) ?? string.Join("  ·  ", sampleBook.Matches(cue.Text).Select(t => $"{t.Source} → {t.Preferred}"));
        if (rule.Length > 0) source.Put(Txt("사전   " + rule, 12.5, Green, true, true).Space(0, 5).Hint(rule));
        int c = 1;
        if (Draft != null)
        {
            var flags = Draft.Issues[i];
            if (pinned.Contains(i)) source.Put(Txt("직접 표시", 12.5, Green, true).Space(0, 4));
            if (rowNotes.TryGetValue(i, out var note)) source.Put(Txt(note, 12, Amber, true, true).Space(0, 4));
            if (!Blind && Draft.Profile?.Recommend(TranslationProfile.Group(cue.Text)) is { } fav)
                source.Put(Txt("선호 모델  " + CaptionModels.Name(fav), 12, Green, true, true).Space(0, 5));
            var hints = source.Put(new WrapPanel().Space(0, 5));
            if (flags != 0) hints.Put(Txt(SubtitleChecks.Describe(flags), 12.5, Amber, true, true)
                .Hint(SubtitleChecks.Describe(flags, true)).Space(0, 2, 9, 2));
            var nearby = hints.Put(Btn("앞뒤 보기", () => Nearby(i), "chip", null, 23)
                .Hint($"{i + 1}번 줄 앞뒤 대사 보기"));
            nearby.Padding = new(6, 1, 6, 1);
            nearby.FontSize = 11.5;
            if (Owner is Viewer)
            {
                var scene = hints.Put(Btn("장면 듣기", () => Listen(i), "active", null, 23).Space(4).Hint("3초 전부터 재생 · 반복 · 원문과 번역"));
                scene.Padding = new(6, 1, 6, 1);
                scene.FontSize = 11.5;
            }
            var edit = hints.Put(Btn("직접 수정", () =>
            {
                var window = new Sheet(this, "번역 직접 수정", 520);
                window.Body.Put(Txt(cue.Text, 15, Soft, true, true));
                var text = window.Body.Put(Input(Draft.Final(i).ReplaceLineEndings(" ")).Space(0, 12));
                text.MaxLength = 600;
                window.Option("취소");
                window.Option("이 표현 선택", () =>
                {
                    if (Draft.CanChoose(i, text.Text.Trim()) || text.Text.Trim() == Draft.Current[i].Text) window.Finish();
                    else window.Warn("한국어 표현을 입력하세요.");
                }, true);
                if (window.ShowForm()) Choose(i, text.Text.Trim() == Draft.Current[i].Text ? null : new("직접 수정", text.Text.Trim()));
            }, "chip", null, 23).Space(4));
            edit.Padding = new(6, 1, 6, 1);
            edit.FontSize = 11.5;
            var keep = hints.Put(Btn(Draft.Confirmed(i) ? "확인됨" : "확인", () => Choose(i, Draft.Picked(i)), "chip", null, 23).Space(4));
            keep.Padding = new(6, 1, 6, 1);
            keep.FontSize = 11.5;
            keep.IsEnabled = !Draft.Confirmed(i);
            var current = row.Put(Col().Space(3, 5, 3, 5), c++);
            current.Put(Offer(i, Draft.Current[i].Text, null));
            foreach (var item in Draft.Saved(i))
                current.Put(Offer(i, item.Text, item.Name));
            if (Draft.Suggestion(i) is { } suggestion && !Draft.Saved(i).Contains(suggestion))
                current.Put(Offer(i, suggestion.Text, suggestion.Name));
            if (Draft.AutoReason(i) is { } reason)
                source.Put(Txt("자동 선택   ·   " + Mask(reason), 12, Green, true, true).Space(0, 5));
            var pick = Draft.Picked(i);
            if (pick != null && pick != Draft.Suggestion(i) && !Draft.Saved(i).Contains(pick) &&
                !columns.Any(kv => CaptionModels.Name(kv.Key) == pick.Name && kv.Value.Values.GetValueOrDefault(i)?.Text == pick.Text))
                current.Put(Offer(i, pick.Text, pick.Name));
        }
        foreach (var (mode, column) in columns)
        {
            if (column.Values.TryGetValue(i, out var result))
            {
                if (Draft != null) row.Put(Offer(i, result.Text, CaptionModels.Name(mode)).Space(3, 5, 3, 5), c);
                else
                {
                    bool kept = IsOriginal(i, result);
                    var text = row.Put(Txt(result.Text, 14, kept ? Amber : White, false, true).Space(10, 12, 10, 12), c);
                    text.LineHeight = 21;
                    if (kept) text.ToolTip = "번역되지 않아 원문을 표시합니다.";
                }
            }
            else
            {
                string pending = column.Error != null && (Draft == null || Targets.Contains(i)) ? "번역 실패" : "—";
                var cell = row.Put(Txt(pending, 13, pending == "—" ? Dim : Amber).Space(10, 8, 10, 8), c);
                cell.ToolTip = column.Error == null ? null : Mask(column.Error);
            }
            c++;
        }
        return row;
    }

    int[] Concerns()
    {
        IEnumerable<int> review = Filter!.SelectedIndex == MarkFilter ? pinned : Filter.SelectedIndex == PendingFilter
            ? pendingRows : pendingRows.Concat(Enumerable.Range(0, original.Length).Where(i => Draft!.Issues[i] != 0));
        return [.. review.Distinct().Where(i => !Draft!.Confirmed(i)).Order()];
    }

    void NextConcern()
    {
        if (Busy || Draft == null) return;
        var pending = Concerns();
        if (pending.Length == 0) { SetStatus("남은 의심 대사가 없습니다."); return; }
        lastLine = pending.FirstOrDefault(i => i > lastLine, pending[0]);
        pendingRows.UnionWith(pending);
        Filter!.SelectedIndex = PendingFilter;
        page = Array.IndexOf(pending, lastLine) / PageSize;
        Preview();
        int index = Array.IndexOf(VisibleRows, lastLine);
        if (index >= 0) ((Border)rows.Children[index]).BringIntoView();
    }

    void Nearby(int selected)
    {
        if (Draft == null || Busy) return;
        var dialog = new Sheet(this, $"{selected + 1:N0}번 줄 앞뒤 대사", Math.Min(720, Width - 40));
        for (int i = Math.Max(0, selected - 2); i < Math.Min(selected + 3, original.Length); i++)
        {
            var text = Col(Txt($"{i + 1:N0}    {original[i].Range}", 12.5, i == selected ? Green : Dim, true),
                Txt(original[i].Text, 14, Soft, false, true).Space(0, 5),
                Txt(Draft.Final(i), 15, White, true, true).Space(0, 5));
            dialog.Body.Put(Box(text, i == selected ? Deep : Card, 7, null, 11).Space(0, 0, 0, 5));
        }
        dialog.Option("닫기");
        dialog.ShowForm();
    }

    Button Offer(int i, string text, string? name)
    {
        var draft = Draft!;
        var choice = name == null ? null : new ReviewDraft.Choice(name, text);
        bool same = text == draft.Current[i].Text;
        bool selected = same ? draft.Picked(i) == null && draft.Confirmed(i) :
            draft.Picked(i) == choice;
        bool canPick = same || draft.CanChoose(i, text);
        bool savedChoice = choice != null && (name!.StartsWith("저장본") || !columns.Any(kv =>
            CaptionModels.Name(kv.Key) == name && kv.Value.Values.GetValueOrDefault(i)?.Text == text));
        string label = selected ? (same ? "✓ 기존 번역 확인" : savedChoice ? "✓ " + name : "✓ 선택함") :
            choice == null ? draft.Picked(i) == null ? "기존 번역 확인" : "기존 번역으로 되돌리기" :
            same ? "기존과 동일 · 눌러 확인" : !canPick ? "원문 남음" : savedChoice ? name! : "이 번역 선택";
        label = Mask(label);
        var body = Col(Txt(label, 12, selected || same ? Green : !canPick ? Amber : Dim, true));
        body.Put(Txt(text, 14, canPick || same ? White : Amber, false, true).Space(0, 4)).LineHeight = 21;
        bool selectable = canPick && (!selected || !draft.Confirmed(i));
        var button = Btn(body, () => { if (selectable) Choose(i, same ? null : choice); }, "ghost", null, double.NaN);
        button.VerticalAlignment = VerticalAlignment.Top;
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.Padding = new(9, 7, 9, 8);
        button.BorderThickness = new(1);
        button.Background = Paint(selected ? Deep : "Transparent");
        button.BorderBrush = Paint(selected ? Green : canPick ? Line : "Transparent");
        button.Focusable = selectable;
        if (!button.Focusable) button.Cursor = System.Windows.Input.Cursors.Arrow;
        button.Hint($"{i + 1}번 줄 · {Mask(name ?? "기존 번역")} · {label}\n{text}");
        return button;
    }

    internal void Choose(int i, ReviewDraft.Choice? choice)
    {
        if (Busy || Draft == null) return;
        lastLine = i;
        var models = columns.Where(c => c.Value.Values.ContainsKey(i)).Select(c => c.Key).ToList();
        models.AddRange(Draft.Saved(i).Select(c => TranslationProfile.Model(c.Name)).OfType<TranslationMode>());
        if (TranslationProfile.Model(Draft.Label) is { } primary) models.Add(primary);
        Draft.Manual(i, choice, [.. models.Distinct()]);
        UpdateFilterLabels();
        if (Filter!.SelectedIndex == Changed && Draft.Picked(i) == null || Filter.SelectedIndex == AutoFilter || Filter.SelectedIndex == PendingFilter) Preview();
        else
        {
            int index = Array.IndexOf(VisibleRows, i);
            if (index >= 0) ((Border)rows.Children[index]).Child = RenderRow(i);
            Buttons();
        }
        SetStatus(Draft.Count == 0 ? $"기존 번역을 확인했습니다. 총 {Draft.Reviewed:N0}줄" :
            $"전체 {original.Length:N0}줄 중 {Draft.Count:N0}줄 변경  ·  고르지 않은 줄은 기존 번역을 유지합니다.");
    }
}

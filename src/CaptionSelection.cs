using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static MoaPlay.Ui;

namespace MoaPlay;

public partial class Shell
{
    readonly Button batchMode = ActionBtn("cc", "일괄 자막", null, "active", 42);
    readonly Button configureBatch = Btn("자막 설정", null, "primary", null, 34);
    readonly TextBlock selectionTotal = Txt("", 14, Green, true);
    readonly Border selectionPanel = Box(null, "#182928", 9, "#2D5149", 8);
    readonly HashSet<string> captionSelection = new(StringComparer.Ordinal);
    readonly List<(Movie Movie, Button Overlay, Border Border, Border Check)> selectionBadges = [];
    string? anchor;
    bool selectingCaptions, selectingForRemoval;
    readonly Button removeMany = ActionBtn("trash", "일괄 삭제", null, "danger");
    readonly Button reviewRemoval = Btn("삭제 검토", null, "danger", null, 34);
    readonly Button selectPage = Btn("이 페이지", null, "ghost", null, 33);
    readonly Button noCaptions = Btn("자막 없음", null, "ghost", null, 33);
    internal bool SelectingCaptions => selectingCaptions;
    internal int SelectedCount => captionSelection.Count;

    void BuildCaptionSelection(Grid parent)
    {
        batchMode.Padding = new(12, 4, 12, 4);
        toolbar.Put(batchMode.Space(10), 5);
        batchMode.Hint("여러 영상의 자동 자막 만들기와 한국어 번역   Ctrl+Shift+C");
        AutomationProperties.SetName(batchMode, "일괄 자막");
        batchMode.Click += (_, _) => ToggleCaptionSelection();
        removeMany.Click += (_, _) => ChooseRemoval();
        removeMany.Hint("영상 선택 후 목록에서만 제거, 연결 끊긴 항목 정리 또는 원본 휴지통 이동");
        AutomationProperties.SetName(removeMany, "일괄 삭제");
        reviewRemoval.Click += (_, _) => ReviewSelected();
        selectPage.Click += (_, _) =>
        {
            foreach (var m in CardItems.Skip(page * PageSize).Take(PageSize)) captionSelection.Add(m.Key);
            anchor = null;
            UpdateCaptionSelection();
        };
        var row = GridOf("* a a a a a");
        selectionPanel.Child = row;
        parent.Put(selectionPanel.Space(0, 12), 0, 1);
        selectionPanel.ShowIf(false);
        row.Put(selectionTotal.Space(7, 0, 5));
        row.Put(Btn("결과 전체", () => SelectResults(false), "ghost", null, 33)
            .Hint("현재 검색 결과의 모든 페이지 선택   Ctrl+A"), 1);
        noCaptions.Click += (_, _) => SelectResults(true);
        row.Put(noCaptions.Hint("현재 검색 결과에서 자막이 연결되지 않은 영상만 선택"), 2);
        row.Put(selectPage.Hint("현재 페이지의 영상을 선택에 추가"), 2);
        row.Put(Btn("선택 해제", () =>
        {
            captionSelection.Clear();
            anchor = null;
            UpdateCaptionSelection();
        }, "ghost", null, 33), 3);
        row.Put(configureBatch.Space(6, 0, 3), 4);
        row.Put(reviewRemoval.Space(6, 0, 3), 4);
        configureBatch.Click += (_, _) => ConfigureCaptionBatch();
        row.Put(IconBtn("x", "선택 모드 닫기   Esc", () => ToggleCaptionSelection(close: true), 32), 5);
    }

    void ResetCaptionSelection()
    {
        selectingCaptions = selectingForRemoval = false;
        anchor = null;
        captionSelection.Clear();
    }

    internal void ToggleCaptionSelection(bool removal = false, bool close = false)
    {
        if (close || selectingCaptions && selectingForRemoval == removal) ResetCaptionSelection();
        else
        {
            if (browse != "" || Db.Items.Count == 0) return;
            selectingCaptions = true;
            selectingForRemoval = removal;
        }
        if (Pref.TitleGroups.Count != 0) Refresh(false);
        else ShowPage(false);
    }

    internal bool CaptionShortcut(Key key, ModifierKeys modifiers)
    {
        if (browse != "" || Db.Items.Count == 0) return false;
        if (key == Key.C && modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            ToggleCaptionSelection();
            return true;
        }
        if (!selectingCaptions) return false;
        if (key == Key.Escape) { ToggleCaptionSelection(close: true); return true; }
        if (key == Key.A && modifiers == ModifierKeys.Control && Keyboard.FocusedElement is not TextBox)
        {
            SelectResults(false);
            return true;
        }
        return false;
    }

    void SelectResults(bool onlyEmpty)
    {
        // These commands describe the current result, including off-page rows.
        // Replace the selection so that hidden items cannot be added by mistake.
        captionSelection.Clear();
        foreach (var m in VisibleItems)
            if (!onlyEmpty || !m.Captioned) captionSelection.Add(m.Key);
        anchor = null;
        UpdateCaptionSelection();
    }

    internal void PickCaption(Movie movie, bool range)
    {
        if (!selectingCaptions || !ReferenceEquals(Db.FindMovie(movie.Key), movie)) return;
        int first = range && anchor != null ? VisibleItems.FindIndex(m => m.Key == anchor) : -1;
        int last = first >= 0 ? VisibleItems.IndexOf(movie) : -1;
        if (last >= 0)
        {
            for (int i = Math.Min(first, last); i <= Math.Max(first, last); i++)
                captionSelection.Add(VisibleItems[i].Key);
        }
        else
        {
            if (!captionSelection.Add(movie.Key)) captionSelection.Remove(movie.Key);
            anchor = movie.Key;
        }
        UpdateCaptionSelection();
    }

    void UpdateCaptionSelection()
    {
        if (Db.Items.Count == 0 || selectingForRemoval && Scope == Section.Bookmarks) ResetCaptionSelection();
        bool films = browse == "" && Db.Items.Count > 0;
        batchMode.ShowIf(films);
        removeMany.ShowIf(films && Scope != Section.Bookmarks);
        selectionPanel.ShowIf(films && selectingCaptions);
        batchMode.Background = Paint(selectingCaptions && !selectingForRemoval ? "#295A50" : Deep);
        if (!selectingCaptions) return;
        captionSelection.RemoveWhere(k => Db.FindMovie(k) == null);
        int n = SelectedCount, outside = n == 0 ? 0 : n - VisibleItems.Count(m => captionSelection.Contains(m.Key));
        configureBatch.ShowIf(!selectingForRemoval);
        noCaptions.ShowIf(!selectingForRemoval);
        reviewRemoval.ShowIf(selectingForRemoval);
        selectPage.ShowIf(selectingForRemoval);
        reviewRemoval.IsEnabled = n > outside;
        selectionPanel.Background = Paint(selectingForRemoval ? "#281F26" : "#182928");
        selectionPanel.BorderBrush = Paint(selectingForRemoval ? "#5A353D" : "#2D5149");
        selectionTotal.Foreground = Paint(selectingForRemoval ? Rose : Green);
        selectionTotal.Text = selectingForRemoval
            ? n == 0 ? "삭제할 영상을 선택하세요" : $"{n - outside:N0}개 선택" + (outside > 0 ? $" · 숨김 {outside:N0}개 제외" : "")
            : n == 0 ? "영상을 선택하세요" : $"{n:N0}개 선택" + (outside > 0 ? $"  ·  다른 결과 {outside:N0}개" : "");
        selectionTotal.Hint(selectionTotal.Text + "\nShift를 누르고 클릭하면 연속 선택합니다. 같은 영상의 북마크는 한 편으로 계산합니다.");
        configureBatch.IsEnabled = n > 0;
        foreach (var item in selectionBadges)
        {
            bool selected = captionSelection.Contains(item.Movie.Key);
            item.Border.BorderBrush = Paint(selected ? Green : "Transparent");
            item.Border.Background = Paint(selected ? "#212AD6AC" : "#03000000");
            item.Check.Background = Paint(selected ? Green : "#ED141B24");
            item.Check.BorderBrush = Paint(selected ? Green : "#CBDEE6EE");
            item.Check.Child.Visibility = selected ? Visibility.Visible : Visibility.Hidden;
            AutomationProperties.SetName(item.Overlay, (selected ? "선택 해제  " : selectingForRemoval ? "삭제 대상 선택  " : "자막 작업 선택  ") + item.Movie.DisplayTitle);
        }
    }

    void CaptionTile(Border tile, Movie movie)
    {
        if (!selectingCaptions)
        {
            tile.PreviewMouseLeftButtonDown += (_, e) =>
            {
                if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control) || selectingCaptions) return;
                e.Handled = true;
                ToggleCaptionSelection();
                PickCaption(movie, false);
            };
            return;
        }
        // One button covers the film, including embedded rating, menu and bookmark
        // buttons. Entering the selection mode cannot start playback or a preview.
        var original = (Grid)tile.Child;
        original.IsHitTestVisible = false;
        KeyboardNavigation.SetTabNavigation(original, KeyboardNavigationMode.None);
        tile.Child = null;
        var layer = GridOf();
        tile.Child = layer;
        layer.Put(original);
        var badge = Box(Ui.Icon("check", 16, "#0A3027"), Bg, 7, White, 3);
        badge.Width = badge.Height = 26;
        badge.BorderThickness = new(1.5);
        var surface = Box(badge.At(HorizontalAlignment.Left, VerticalAlignment.Top).Space(10, 10), "Transparent", 10, Green);
        surface.BorderThickness = new(2);
        var pick = layer.Put(Btn(surface, () => PickCaption(movie, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)), "ghost", null, double.NaN));
        pick.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        pick.VerticalContentAlignment = VerticalAlignment.Stretch;
        pick.Background = Brushes.Transparent;
        pick.Padding = new(0);
        pick.Hint(movie.DisplayTitle + "\n" + movie.FilePath + "\n클릭하여 선택 · Shift로 범위 선택");
        tile.PreviewMouseRightButtonUp += (_, e) => e.Handled = true;
        selectionBadges.Add((movie, pick, surface, badge));
    }

    internal void ConfigureCaptionBatch()
    {
        if (!selectingCaptions || selectingForRemoval || HasPrompt || MaintenanceActive || SelectedCount == 0) return;
        if (importing != null) { Toast("영상 확인을 마친 후 시작하세요."); return; }
        if (Jobs.Stopping || Jobs.Busy && !Jobs.InBatch) { Toast("현재 자막 작업을 마친 후 시작하세요."); return; }
        var chosen = VisibleItems.Where(m => captionSelection.Contains(m.Key))
            .Concat(captionSelection.Select(Db.FindMovie).OfType<Movie>()).DistinctBy(m => m.Key)
            .Where(m => !Jobs.Applies(m)).ToArray();
        if (chosen.Length == 0) { Toast("이미 모두 자막 작업 목록에 있습니다."); return; }
        var options = new CaptionOptions(this, Pref, true, [], 0, chosen, Jobs.InBatch, Jobs.PowerOff);
        if (!options.Window.ShowForm() || closing) return;
        try
        {
            Db.SaveSettings();
            // The previous batch may have ended, or its shutdown choice may
            // have been edited in the queue while this sheet was open.
            int count = Jobs.Enqueue(chosen, options.Batch(),
                options.Power is { Touched: true } power ? power.Choice : null);
            if (count == 0) { Toast("추가할 수 있는 영상이 없습니다."); return; }
            ResetCaptionSelection();
            if (Pref.TitleGroups.Count != 0) Refresh(false);
            else ShowPage(false);
            ShowCaptionQueue();
        }
        catch (Exception ex)
        {
            Paths.Log("queue-add", ex);
            Toast("자막 작업 목록을 저장할 수 없습니다. 데이터 폴더를 확인하세요.");
        }
    }
}

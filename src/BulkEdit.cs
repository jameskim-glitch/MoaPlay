using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static MoaPlay.Ui;

namespace MoaPlay;

public partial class Shell
{
    readonly Button bulk = ActionBtn("edit", "일괄 편집", null, "ghost");
    void BulkEdit()
    {
        if (VisibleItems.Count == 0 || browse != "")
            return;
        if (importing != null)
        {
            Toast("스캔 후에 다시 시도하세요.");
            return;
        }
        var initial = VisibleItems.ToArray();
        var w = new Sheet(this, "배우와 태그 일괄 편집", 730);
        var heading = w.Body.Put(GridOf("* a a").Space(0, 0, 0, 8));
        var total = heading.Put(Txt("", 14, Green, true));
        var all = heading.Put(Btn("검색 결과 전체 선택", null, "active", null, 31), 1);
        var none = heading.Put(Btn("선택 해제", null, "ghost", null, 31).Space(6), 2);
        var list = new ListBox { SelectionMode = SelectionMode.Multiple, ItemsSource = initial, Height = Math.Clamp(SystemParameters.WorkArea.Height * .28, 145, 320), BorderThickness = new(0), Background = Paint("#11151C"), Padding = new(5), ItemTemplate = (DataTemplate)Application.Current.FindResource("BulkLine"), ItemContainerStyle = (Style)Application.Current.FindResource("CaptionRow") };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetIsVirtualizing(list, true);
        VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
        void Count() => total.Text = $"{initial.Length:N0}개 중 {list.SelectedItems.Count:N0}개 선택";
        Count();
        list.SelectionChanged += (_, _) => Count();
        all.Click += (_, _) => list.SelectAll();
        none.Click += (_, _) => list.UnselectAll();
        w.Body.Put(Box(list, "#11151C", 8, Line, 2));
        var options = w.Body.Put(GridOf("* a").Space(0, 14, 0, 4));
        var mode = options.Put(Combo(["추가", "선택한 이름 제거", "일치하는 이름만 교체"]));
        options.Put(ActionBtn("history", "변경 내역", () => ShowChanges(w), "ghost", 35).Space(9), 1);
        var actors = Input();
        var tags = Input();
        var current = w.Body.Put(GridOf("* *").Space(0, 9));
        current.Put(Field("배우", actors.Placeholder("여러 명은 쉼표로 구분")).Space(0, 0, 6));
        current.Put(Field("태그", tags.Placeholder("여러 태그는 쉼표로 구분")).Space(6), 1);
        var replacement = w.Body.Put(GridOf("* *").Space(0, 11));
        var newCast = Input();
        var newTags = Input();
        replacement.Put(Field("새 배우", newCast).Space(0, 0, 6));
        replacement.Put(Field("새 태그", newTags).Space(6), 1);
        var help = w.Body.Put(Txt("", 13, Soft, false, true).Space(0, 13));
        void Update()
        {
            replacement.ShowIf(mode.SelectedIndex == 2);
            help.Text = mode.SelectedIndex switch
            {
                0 => "이미 있는 이름은 유지합니다. 선택한 영상의 변경 전후를 먼저 확인할 수 있습니다.",
                1 => "입력한 이름만 제거합니다. FANZA 원본은 유지하고 해당 영상에서 숨깁니다.",
                _ => "입력한 배우나 태그가 있는 영상에서만 교체합니다. 비워 둔 종류와 다른 이름은 유지합니다."
            };
        }
        mode.SelectionChanged += (_, _) => Update();
        Update();
        w.Option("취소");
        w.Option("변경 미리보기", () =>
        {
            try
            {
                var selected = list.SelectedItems.Cast<Movie>().ToArray();
                if (selected.Length == 0) { w.Warn("영상을 하나 이상 선택하세요."); return; }
                var request = new NameRequest((NameMode)mode.SelectedIndex, Times.Names(actors.Text),
                    Times.Names(tags.Text), Times.Names(newCast.Text), Times.Names(newTags.Text));
                var changes = Db.PlanNames(selected, request);
                if (changes.Count == 0) { w.Warn("변경할 항목이 없습니다. 이름과 선택한 영상을 확인하세요."); return; }
                var preview = new Sheet(w, request.Caption, 750);
                preview.Body.Put(Head($"선택 {selected.Length:N0}편 중 {changes.Count:N0}편 변경", 16));
                preview.Body.Put(Txt(Db.ChangeDays == 0 ? "변경 기록이 꺼져 있어 이 작업은 되돌릴 수 없습니다." :
                    "변경 내역에서 되돌릴 수 있습니다. 시청 기록과 원본 파일은 유지됩니다.", 13,
                    Db.ChangeDays == 0 ? Amber : Soft, false, true).Space(0, 9));
                ShowDifferences(preview, changes.Count, (first, n) => changes.Skip(first).Take(n).Select(c => c.Summary));
                preview.Option("돌아가기");
                preview.Option("변경 적용", () =>
                {
                    try { Db.ApplyNames(changes, request.Caption); preview.Finish(); }
                    catch (Exception ex) { preview.Warn(ex.Message); }
                }, true);
                if (preview.ShowForm() != true) return;
                w.Finish();
                Toast($"{changes.Count:N0}개 영상의 정보를 변경했습니다.");
            }
            catch (Exception ex) { w.Warn(ex.Message); }
        }, true);
        if (w.ShowForm() == true) Refresh(false);
    }
}


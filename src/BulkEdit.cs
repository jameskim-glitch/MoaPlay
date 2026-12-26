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
        var w = new Sheet(this, "배우와 태그 일괄 추가", 616);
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
        var actors = Input();
        var tags = Input();
        w.Body.Put(Field("추가할 배우", actors.Placeholder("여러 명은 쉼표로 구분")).Space(0, 17));
        w.Body.Put(Field("추가할 태그", tags.Placeholder("여러 태그는 쉼표로 구분")).Space(0, 13));
        w.Body.Put(Txt("선택한 영상에만 추가합니다. 이미 있는 이름과 태그는 그대로 유지합니다.", 13, Soft, false, true).Space(0, 14));
        w.Option("취소");
        w.Option("선택한 영상에 추가", () =>
        {
            var a = Times.Names(actors.Text);
            var t = Times.Names(tags.Text);
            var items = list.SelectedItems.Cast<Movie>().ToArray();
            if (items.Length == 0)
            {
                w.Warn("영상을 하나 이상 선택하세요.");
                return;
            }
            if (a.Length + t.Length == 0)
            {
                w.Warn("추가할 배우 이름이나 태그를 입력하세요.");
                return;
            }
            if (items.Length > 1 && !Sheet.Confirm(w, $"{items.Length:N0}개 영상에 일괄 추가",
                string.Join("\n", new[] { a.Length != 0 ? "배우   " + string.Join(", ", a) : "", t.Length != 0 ? "태그   " + string.Join(", ", t) : "" }.Where(x => x != "")), "추가"))
                return;
            try
            {
                int changes = Db.AddNames(items, a, t);
                w.Finish();
                Toast($"{changes:N0}개 영상의 정보를 추가했습니다.");
            }
            catch (Exception ex) { w.Warn(ex.Message); }
        }, true);
        if (w.ShowDialog() == true)
            Refresh(false);
    }
}


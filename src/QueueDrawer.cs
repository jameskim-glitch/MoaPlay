using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using static MoaPlay.Ui;

namespace MoaPlay;

internal sealed record QueueLine(Library Db, ListPlayback Plan, int Index)
{
    ShelfItem Entry => Plan.Entries[Index];
    Movie? Film => Db.FindMovie(Entry.Key);
    public string Number => Index == Plan.Index ? "▶" : (Index + 1).ToString("00");
    public string Name => Film is { } film ? Entry.Describe(film) : "목록에서 제외된 항목";
    public string Detail => Film is not { } m ? "재생할 수 없음" :
        (m.Unavailable ? "연결 확인   ·   " : "") + (Plan.Scenes ? m.DisplayTitle : m.Quality + "   ·   " + m.LengthLabel);
    public string Ink => Index == Plan.Index ? Green : Index < Plan.Index ? Dim : White;
}

public partial class Viewer
{
    internal readonly Grid queueDrawer = GridOf("*", "a a * a a");
    internal bool QueueOpen => queueDrawer.Visibility == Visibility.Visible;
    internal void ToggleQueue()
    {
        if (closed || HasPrompt) return;
        if (QueueOpen) { queueDrawer.ShowIf(false); canvas.Focus(); return; }
        if (Mini) ToggleMini();
        if (IsTheater) ToggleFullscreen();
        if (right.IsVisible)
        {
            if (HasCaptionDraft) { Tell("자막 편집을 마친 뒤 대기열을 열어 주세요."); return; }
            TogglePanel();
        }
        if (PlayingList == null)
        {
            if (sceneSession) { Tell("새 장면 목록을 열어 주세요."); return; }
            ConfigureList(new ListPlayback("현재 재생", [new(Movie.Key)], 0) { Epoch = Db.QueueEpoch });
        }
        queueDrawer.ShowIf(true);
        DrawQueue();
    }

    internal void DrawQueue(int? selected = null)
    {
        queueDrawer.Children.Clear();
        if (PlayingList is not { } plan) { queueDrawer.ShowIf(false); return; }
        if (!QueueOpen) return;
        queueDrawer.Width = 314;
        queueDrawer.Background = Paint(Bar);
        var head = queueDrawer.Put(GridOf("* a").Space(15, 12, 9, 2));
        head.Put(Head("재생 대기열", 17));
        head.Put(IconBtn("x", "대기열 접기   Q", ToggleQueue, 30), 1);
        queueDrawer.Put(Txt($"{plan.Index + 1:N0} / {plan.Entries.Length:N0}   ·   {plan.Name}", 13, Green, true)
            .Hint(plan.Name).Space(16, 0, 14, 11), 0, 1);
        var box = queueDrawer.Put(new ListBox
        {
            BorderThickness = new(0), Background = Paint(Bar),
            ItemContainerStyle = (Style)Application.Current.FindResource("CaptionRow"),
            ItemTemplate = (DataTemplate)Application.Current.FindResource("QueueTemplate"),
            ItemsSource = Enumerable.Range(0, plan.Entries.Length).Select(i => new QueueLine(Db, plan, i)).ToArray(),
            AllowDrop = true
        }.Space(7, 0, 7), 0, 2);
        ScrollViewer.SetHorizontalScrollBarVisibility(box, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetIsVirtualizing(box, true);
        VirtualizingPanel.SetVirtualizationMode(box, VirtualizationMode.Recycling);
        var tools = queueDrawer.Put(GridOf("* * *").Space(12, 10, 12, 8), 0, 3);
        Button Tool(int index, string text, Action run)
        {
            var b = tools.Put(Btn(text, run, "chip", null, 32).Space(2), index);
            b.Padding = new(3, 2, 3, 2);
            return b;
        }
        void Start(int at)
        {
            if (at < 0 || at == plan.Index || PlayingList != plan) return;
            if (shell.MoveList(plan, 1, at) != AdvanceResult.Moved)
                Tell("선택한 항목을 열 수 없습니다. 연결 상태와 진행 중인 작업을 확인하세요.");
        }
        void Apply(ListPlayback updated, int at)
        {
            if (closed || PlayingList != plan || updated == plan) return;
            ConfigureList(updated, at);
        }
        var playNow = Tool(0, "재생", () => Start(box.SelectedIndex));
        var next = Tool(1, "바로 다음", () => { if (box.SelectedIndex >= 0) InsertNext([plan.Entries[box.SelectedIndex]]); });
        var remove = Tool(2, "제외", () => Apply(plan.Edit(box.SelectedIndex, -1), Math.Min(box.SelectedIndex, plan.Entries.Length - 2)));
        remove.Hint("재생 대기열에서만 제외합니다. 원래 컬렉션과 파일은 유지됩니다.");
        box.SelectionChanged += (_, _) =>
        {
            bool enabled = box.SelectedIndex >= 0 && box.SelectedIndex != plan.Index;
            playNow.IsEnabled = next.IsEnabled = remove.IsEnabled = enabled;
        };
        box.SelectedIndex = Math.Clamp(selected ?? plan.Index, 0, plan.Entries.Length - 1);
        box.ScrollIntoView(box.SelectedItem);
        var bottom = queueDrawer.Put(Col().Space(14, 0, 14, 15), 0, 4);
        bottom.Put(Txt(plan.Blocks?.Any(b => b.Parts) == true ? "끌어서 작품 단위로 이동합니다. 분할 영상은 차례대로 재생합니다." : "다음 항목은 끌어서 순서를 바꿀 수 있습니다.", 12, Dim, false, true).Space(0, 2, 0, 9));
        bottom.Put(ActionBtn("plus", plan.Scenes ? "다음 장면 추가" : "다음 영상 추가", () => WithPausedPlayer(() =>
        {
            var pool = Db.Items.Where(m => !m.Unavailable);
            IEnumerable<ShelfItem> pick = plan.Scenes ? pool.SelectMany(m => m.Scenes.Select(s => ShelfItem.From(m, s))) :
                pool.Select(m => new ShelfItem(m.Key));
            var chosen = shell.PickRows(this, plan.Scenes, pick.Where(e => e != plan.Current), true, "바로 다음에 추가");
            if (chosen == null || PlayingList != plan) return null;
            return () => InsertNext(chosen);
        }), "active", 36).Space(0, 0, 0, 6));
        bottom.Put(ActionBtn("library", plan.Scenes ? "장면 재생목록으로 저장" : "컬렉션으로 저장", () => SaveQueue(plan), "chip", 36));
        int RowAt(object source) => source is DependencyObject d &&
            ItemsControl.ContainerFromElement(box, d) is ListBoxItem { DataContext: QueueLine line } ? line.Index : -1;
        Point origin = default;
        int drag = -1;
        const string format = "MoaPlay.PendingRow";
        box.PreviewMouseLeftButtonDown += (_, e) => { drag = RowAt(e.OriginalSource); origin = e.GetPosition(box); };
        box.MouseDoubleClick += (_, e) => { drag = -1; Start(RowAt(e.OriginalSource)); };
        box.PreviewMouseMove += (_, e) =>
        {
            if (drag <= plan.Index || e.LeftButton != MouseButtonState.Pressed || (origin - e.GetPosition(box)).Length < 7) return;
            box.SelectedIndex = drag;
            drag = -1;
            DragDrop.DoDragDrop(box, new DataObject(format, box), DragDropEffects.Move);
        };
        box.DragOver += (_, e) =>
        {
            e.Effects = RowAt(e.OriginalSource) > plan.Index && ReferenceEquals(e.Data.GetData(format), box) ?
                DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
        };
        box.Drop += (_, e) =>
        {
            int to = RowAt(e.OriginalSource);
            if (to > plan.Index && ReferenceEquals(e.Data.GetData(format), box))
                Apply(plan.Edit(box.SelectedIndex, to), to);
            e.Handled = true;
        };
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) Start(box.SelectedIndex);
            else if (e.Key == Key.Delete && remove.IsEnabled) Apply(plan.Edit(box.SelectedIndex, -1), box.SelectedIndex);
            else return;
            e.Handled = true;
        };
    }

    void SaveQueue(ListPlayback plan)
    {
        var w = new Sheet(this, "현재 순서 저장", 440);
        var name = Input();
        name.MaxLength = 64;
        w.Body.Put(Field(plan.Scenes ? "새 장면 재생목록 이름" : "새 컬렉션 이름", name));
        w.Body.Put(Txt("현재 보이는 순서로 저장합니다. 원래 목록은 유지됩니다.", 13, Soft, false, true).Space(0, 12));
        w.Option("취소");
        w.Option("저장", () =>
        {
            try
            {
                shell.PutShelf(new(Guid.NewGuid().ToString("N"), name.Text.Trim(), plan.Scenes, plan.Entries, plan.Repeat));
                w.Finish();
                Tell("내 컬렉션에 저장했습니다.");
            }
            catch (Exception ex) { w.Warn(ex.Message); }
        }, true);
        w.Loaded += (_, _) => name.Focus();
        w.ShowForm();
    }
}

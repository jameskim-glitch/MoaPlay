using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Automation;
using static MoaPlay.Ui;
namespace MoaPlay;

internal sealed record HistoryRow(Movie Movie)
{
    public string State => Movie.HiddenFromWatching ? "이어보기 숨김" : Movie.InProgress ? "이어보기" : "시청 기록";
    public Brush Ink => Paint(Movie.HiddenFromWatching ? Amber : Movie.InProgress ? Green : Soft);
    public string Count => $"재생 {Movie.Plays:N0}회";
    public string Detail => string.Join("   ·   ", new[]{
        Movie.LastPlayed?.ToLocalTime().ToString("yyyy.MM.dd  HH:mm") ?? "재생일 미기록",
        Movie.InProgress ? Times.Clock(Movie.Resume) + (Movie.Duration>0 ? " / "+Movie.LengthLabel : "") : "",
        Movie.DisplayTitle!=Movie.Name ? Movie.Name : ""
    }.Where(x => x != ""));
}

internal sealed class HistoryDialog
{
    internal readonly Sheet Window;
    internal readonly TextBox Query = Input("", 38);
    internal readonly ListBox List;
    internal readonly Dictionary<HistoryScope, Button> Tabs = [];
    internal readonly Button SelectAll, ClearSelection, Hide, Show, Delete;
    readonly TextBlock total = Txt("", 13, Soft, true), hint = Txt("", 13, Soft, false, true), empty = Txt("", 14, Dim, true, true);
    readonly Shell home;
    HistoryScope scope;
    Movie[] records = [];
    HistoryRow[] visible = [];
    bool updating;

    internal HistoryDialog(Shell shell, HistoryScope initial)
    {
        home = shell;
        scope = initial;
        Window = new Sheet(shell, "시청 기록", Math.Min(738, SystemParameters.WorkArea.Width - 46));
        var body = Window.Body;
        var bar = body.Put(GridOf("a a a *").Space(0, 1, 0, 15));
        foreach (var tab in Enum.GetValues<HistoryScope>())
        {
            var btn = bar.Put(Btn("", () => ChangeScope(tab), "ghost", null, 35).Space(0, 0, 5), (int)tab);
            btn.Padding = new(13, 0, 13, 0);
            Tabs.Add(tab, btn);
        }
        var search = body.Put(Query.Placeholder("제목, 배우, 태그, 품번 검색", true));
        var reset = search.Put(IconBtn("x", "검색어 지우기", () => { Query.Clear(); Query.Focus(); }, 30).At(HorizontalAlignment.Right).Space(0, 0, 6));
        reset.ShowIf(false);
        AutomationProperties.SetName(Query, "시청 기록 검색");
        Query.TextChanged += (_, _) => { reset.ShowIf(Query.Text.Length != 0); Render(); };
        var toolbar = body.Put(GridOf("* a a").Space(0, 13, 0, 9));
        toolbar.Put(total);
        SelectAll = toolbar.Put(Btn("전체 선택", null, "active", null, 30), 1);
        ClearSelection = toolbar.Put(Btn("선택 해제", null, "ghost", null, 30).Space(5), 2);
        var grid = GridOf();
        List = grid.Put(new ListBox
        {
            SelectionMode = SelectionMode.Multiple,
            Height = Math.Clamp(SystemParameters.WorkArea.Height - 440, 166, 346),
            BorderThickness = new(0),
            Background = Paint("#11151C"),
            Padding = new(5),
            ItemTemplate = (DataTemplate)Application.Current.FindResource("HistoryLine"),
            ItemContainerStyle = (Style)Application.Current.FindResource("CaptionRow")
        });
        AutomationProperties.SetName(List, "영상별 시청 기록");
        ScrollViewer.SetHorizontalScrollBarVisibility(List, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetIsVirtualizing(List, true);
        VirtualizingPanel.SetVirtualizationMode(List, VirtualizationMode.Recycling);
        SelectAll.Click += (_, _) => List.SelectAll();
        ClearSelection.Click += (_, _) => List.UnselectAll();
        List.SelectionChanged += (_, _) => { if (!updating) UpdateSelection(); };
        grid.Put(empty.At(HorizontalAlignment.Center).Space(18, 0, 18)).TextAlignment = TextAlignment.Center;
        empty.IsHitTestVisible = false;
        body.Put(Box(grid, "#11151C", 9, Line, 2));
        body.Put(hint.Space(0, 13, 0, 1)).LineHeight = 20;
        Window.Option("닫기");
        Hide = Window.Option("이어보기에서만 제거", () => Apply(WatchChange.Hide), false, "active");
        Show = Window.Option("이어보기에 다시 표시", () => Apply(WatchChange.Show), false, "active");
        Delete = Window.Option("시청 기록 삭제", () => Apply(WatchChange.Clear), false, "danger");
        Hide.Hint("이어볼 위치와 재생수는 그대로 두고 이어보기에서만 숨기기");
        Show.Hint("원래 시청 위치로 이어보기 목록에 복귀");
        Delete.Hint("선택한 영상의 재생수, 마지막 재생일, 이어볼 위치 삭제");
        Reload();
    }
    void Reload()
    {
        records = home.Db.Items.Where(m => m.HasHistory).OrderByDescending(m => m.LastPlayed)
            .ThenByDescending(m => m.Added).ThenBy(m => m.FilePath, StringComparer.OrdinalIgnoreCase).ToArray();
        Tabs[HistoryScope.All].Content = $"전체 기록  {records.Length:N0}";
        Tabs[HistoryScope.Watching].Content = $"이어보기  {records.Count(m => m.OnWatchingList):N0}";
        Tabs[HistoryScope.Hidden].Content = $"숨긴 영상  {records.Count(m => m.HiddenFromWatching):N0}";
        Render();
    }
    void ChangeScope(HistoryScope next)
    {
        if (scope == next)
            return;
        scope = next;
        Render();
    }
    void Render()
    {
        foreach (var (kind, btn) in Tabs)
        {
            btn.Background = Paint(scope == kind ? Deep : "Transparent");
            btn.Foreground = Paint(scope == kind ? Green : Soft);
        }
        string[] tokens = Query.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(x => Times.Normal(x).TrimStart('#')).Where(x => x.Length != 0).ToArray();
        visible = records.Where(m => scope switch
            {
                HistoryScope.Watching => m.OnWatchingList,
                HistoryScope.Hidden => m.HiddenFromWatching,
                _ => true
            }).Where(m => tokens.Length == 0 || tokens.All(m.SearchText().Contains)).Select(m => new HistoryRow(m)).ToArray();
        updating = true;
        List.UnselectAll();
        List.ItemsSource = visible;
        updating = false;
        if (visible.Length > 0)
            List.ScrollIntoView(visible[0]);
        empty.Text = tokens.Length != 0 ? "검색 조건에 맞는 기록이 없습니다." : scope switch
        {
            HistoryScope.Watching => "이어볼 영상이 없습니다.",
            HistoryScope.Hidden => "이어보기에서 숨긴 영상이 없습니다.",
            _ => "아직 시청 기록이 없습니다."
        };
        empty.ShowIf(visible.Length == 0);
        SelectAll.Content = tokens.Length > 0 ? "검색 결과 전체 선택" : "전체 선택";
        hint.Foreground = Paint(Soft);
        hint.Text = scope == HistoryScope.Hidden ? "이어보기에서 숨긴 영상입니다. 다시 표시하거나 영상을 재생하면 저장된 위치에서 이어볼 수 있습니다."
          : "이어보기에서만 제거하면 보던 위치와 재생수는 유지됩니다. 시청 기록을 삭제하면 위치와 재생수, 마지막 재생일이 초기화됩니다.";
        UpdateSelection();
    }
    Movie[] Selected() => List.SelectedItems.Cast<HistoryRow>().Select(r => r.Movie).ToArray();
    void UpdateSelection()
    {
        var chosen = Selected();
        int hide = chosen.Count(m => m.CanChangeHistory(WatchChange.Hide));
        int show = chosen.Count(m => m.CanChangeHistory(WatchChange.Show));
        total.Text = $"{visible.Length:N0}편 중 {chosen.Length:N0}편 선택";
        SelectAll.IsEnabled = visible.Length > chosen.Length;
        ClearSelection.IsEnabled = chosen.Length > 0;
        Hide.ShowIf(hide > 0 || chosen.Length == 0 && scope != HistoryScope.Hidden);
        Show.ShowIf(show > 0 || chosen.Length == 0 && scope == HistoryScope.Hidden);
        Hide.IsEnabled = hide > 0;
        Show.IsEnabled = show > 0;
        Hide.Content = "이어보기에서만 제거" + (hide > 0 && hide != chosen.Length ? $" ({hide:N0})" : "");
        Show.Content = "이어보기에 다시 표시" + (show > 0 && show != chosen.Length ? $" ({show:N0})" : "");
        Delete.IsEnabled = chosen.Length > 0;
    }
    void Apply(WatchChange change)
    {
        var targets = Selected().Where(m => m.CanChangeHistory(change)).ToArray();
        if (targets.Length == 0)
            return;
        int count = home.ApplyHistory(Window, targets, change);
        if (count == 0)
            return;
        Reload();
        home.Refresh(false);
        hint.Foreground = Paint(Green);
        hint.Text = Shell.HistoryNotice(change, count);
    }
}

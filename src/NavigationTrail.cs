using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using static MoaPlay.Ui;

namespace MoaPlay;

// Do not persist browsing history. Keep film IDs, never references to mutable
// records from before a rescan, and drop a branch as soon as the user diverges.
internal sealed record BrowseLocation(Filter Criteria, string Index, string? List, string Minimum, string Maximum, bool PinnedFolders, HealthFilter? Health);
internal sealed record BrowseVisit(BrowseLocation Location, int Page, double Offset, bool Panel, bool Selecting, bool Removing, string? Anchor,
    string[] Selection, string[] Folders, bool Rows, bool Fold);

public partial class Shell
{
    readonly Button priorVisit = IconBtn("left", "뒤로 가기   Alt+←", null, 32);
    readonly Button laterVisit = IconBtn("right", "앞으로 가기   Alt+→", null, 32);
    readonly StackPanel quickSearch = Row();
    readonly List<BrowseVisit> behind = [], ahead = [];
    BrowseLocation? location;
    long lastTyping;
    bool restoringVisit, lastPanel;
    int scrollRevision;
    internal int CurrentPage => page;
    internal bool CanBrowseBack => behind.Count != 0;
    internal bool CanBrowseForward => ahead.Count != 0;

    void BuildTravel(StackPanel tools)
    {
        priorVisit.Click += (_, _) => Visit(false);
        laterVisit.Click += (_, _) => Visit(true);
        priorVisit.IsEnabled = laterVisit.IsEnabled = false;
        tools.Put(priorVisit);
        tools.Put(laterVisit.Space(2, 0, 7));
        PreviewMouseDown += (_, e) =>
        {
            if (HasPrompt || e.ChangedButton is not (MouseButton.XButton1 or MouseButton.XButton2)) return;
            e.Handled = true;
            Visit(e.ChangedButton == MouseButton.XButton2);
        };
    }

    void PinnedSearches()
    {
        quickSearch.Children.Clear();
        var pins = Pref.SmartLists.Where(x => x.Pinned).ToArray();
        quickSearch.ShowIf(pins.Length > 0);
        if (pins.Length == 0) return;
        quickSearch.Put(Txt("고정 검색", 12.5, Dim, true).Space(0, 0, 10));
        foreach (var list in pins.Take(3))
        {
            var label = Txt(list.Name, 13, list.Id == activeSmart?.Id ? Green : Soft, true);
            label.MaxWidth = 129;
            var button = quickSearch.Put(Btn(label, () => ApplySmartList(list), list.Id == activeSmart?.Id ? "active" : "chip", null, 29)
                .Hint(list.Name + "\n" + SummarizeList(list.Criteria)).Space(0, 0, 6));
            button.Padding = new(10, 2, 10, 2);
            button.MouseRightButtonUp += (_, e) => { e.Handled = true; PinSearch(list); };
        }
        quickSearch.Put(Btn(pins.Length > 3 ? $"외 {pins.Length - 3}개  ·  관리" : "관리", OpenSmartLists, "ghost", null, 29));
    }

    void PinSearch(SmartList list)
    {
        if (Pref.SmartLists.Find(l => l.Id == list.Id) is not { } live) return;
        try
        {
            Db.SaveSmartLists(Pref.SmartLists.Select(l => l.Id == live.Id ? l with { Pinned = !live.Pinned } : l).ToList());
            Refresh(false);
            Toast(live.Pinned ? "상단 고정을 해제했습니다." : "검색 조건을 상단에 고정했습니다.");
        }
        catch (Exception ex) { Sheet.Info(this, "검색 고정", ex.Message); }
    }

    void ClearVisits()
    {
        scrollRevision++;
        behind.Clear();
        ahead.Clear();
        location = null;
        lastTyping = 0;
        priorVisit.IsEnabled = laterVisit.IsEnabled = false;
    }

    BrowseVisit Snapshot(BrowseLocation current) => new(current, page, Scroller.VerticalOffset, lastPanel, selectingCaptions, selectingForRemoval, anchor,
        captionSelection.ToArray(), current.Index == "폴더" ? openFolders.ToArray() : [], Pref.List, Pref.CollapseGroups);
    static void PushVisit(List<BrowseVisit> stack, BrowseVisit visit)
    {
        if (stack.Count >= 64) stack.RemoveAt(0);
        stack.Add(visit);
    }
    void RecordLocation()
    {
        var f = browse == "" ? SmartCriteria() : new Filter(QueryBox.Text, Sort: (Order)Sort.SelectedIndex);
        var current = new BrowseLocation(f, browse, activeSmart?.Id, MinBox.Text, MaxBox.Text, browse == "폴더" && pinnedOnly, healthFilter);
        if (!restoringVisit && location is { } previous && current != previous)
        {
            scrollRevision++;
            long now = Environment.TickCount64;
            // Multiple debounced keystrokes in the same field form one visit.
            bool typing = Keyboard.FocusedElement is TextBox && previous.Index == current.Index && previous.List == current.List &&
                previous.Criteria with { Query = f.Query, Actor = f.Actor, Tag = f.Tag, Min = f.Min, Max = f.Max } == f;
            if (!typing || now - lastTyping > 1200 || behind.Count == 0) PushVisit(behind, Snapshot(previous));
            lastTyping = typing ? now : 0;
            ahead.Clear();
        }
        location = current;
        lastPanel = filters.Visibility == Visibility.Visible;
        ahead.RemoveAll(v => v.Location.List is { } id && Pref.SmartLists.All(l => l.Id != id));
        priorVisit.IsEnabled = CanBrowseBack;
        laterVisit.IsEnabled = CanBrowseForward;
    }

    internal void Visit(bool forward)
    {
        if (!ready || closing || restoringVisit || HasPrompt || MaintenanceActive || RestartRequired || location == null) return;
        var source = forward ? ahead : behind;
        if (source.Count == 0) return;
        searchDelay.Stop();
        int revision = ++scrollRevision;
        var visit = source[^1];
        source.RemoveAt(source.Count - 1);
        PushVisit(forward ? behind : ahead, Snapshot(location));
        restoringVisit = true;
        lastTyping = 0;
        try
        {
            var state = visit.Location;
            var criteria = state.Criteria;
            var list = Pref.SmartLists.Find(l => l.Id == state.List && l.Criteria == criteria);
            LoadCriteria(criteria, list);
            healthFilter = state.Health;
            suppress = true;
            browse = state.Index;
            MinBox.Text = state.Minimum;
            MaxBox.Text = state.Maximum;
            filters.ShowIf(visit.Panel && browse == "");
            if (browse == "폴더")
            {
                pinnedOnly = state.PinnedFolders;
                openFolders.Clear();
                openFolders.UnionWith(visit.Folders);
            }
            Pref.List = visit.Rows;
            Pref.CollapseGroups = visit.Fold;
            selectingCaptions = visit.Selecting;
            selectingForRemoval = visit.Removing;
            captionSelection.Clear();
            captionSelection.UnionWith(visit.Selection.Where(k => Db.FindMovie(k) != null));
            anchor = visit.Anchor != null && Db.FindMovie(visit.Anchor) != null ? visit.Anchor : null;
            page = visit.Page;
            suppress = false;
            Refresh(false);
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (closing || revision != scrollRevision) return;
                Scroller.UpdateLayout();
                Scroller.ScrollToVerticalOffset(visit.Offset);
                LoadVisible();
            }));
        }
        finally { suppress = false; restoringVisit = false; }
    }
}

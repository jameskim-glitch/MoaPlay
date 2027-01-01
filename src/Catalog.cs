using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using static MoaPlay.Ui;

namespace MoaPlay;

public partial class Shell
{
    internal void Refresh(bool reset = true)
    {
        if (!ready || closing || MaintenanceActive || RestartRequired)
            return;
        if (!ReferenceEquals(watching, Db.LocalFolders)) { ResetFolderFeed(); WatchBadge(); }
        QueueStatus();
        searchDelay.Stop();
        VisibleBookmarks = [];
        if (activeSmart is { } old && old.Criteria == SmartCriteria() && Pref.SmartLists.Find(x => x.Id == old.Id) is { } current && current != old)
        {
            activeSmart = current;
            tagChoice = current.Criteria.ExactTag;
            tagSources = current.Criteria.TagSources;
            savedTerms = current.Criteria.BoundTerms;
        }
        if (activeSmart != null && (browse != "" || !Pref.SmartLists.Contains(activeSmart) ||
            activeSmart.Criteria != SmartCriteria())) activeSmart = null;
        RecordLocation();
        PinnedSearches();
        if (reset) page = 0;
        shelfTool.ShowIf(browse == "" && Db.Items.Count > 0);
        bulk.ShowIf(browse == "" && Db.Items.Count > 0);
        UpdateCaptionSelection();
        historyManage.ShowIf(browse == "" && Scope == Section.Watching && Db.Items.Count > 0);
        historyCount.Text = Db.Items.Count(m => m.HasHistory).ToString("N0");
        actorTools.ShowIf(browse == "배우" && Db.Items.Count > 0);
        if (browse != "배우")
            indexPeople = [];
        UpdateButtons();
        UpdateStoreButton();
        clear.ShowIf(QueryBox.Text.Length != 0);
        foreach (var (id, p) in pages)
        {
            bool active = browse == "" && id == Scope;
            int count = id == Section.Bookmarks ? Db.Items.Sum(m => m.Scenes.Length) : Db.Items.Count(m => Filter.InSection(m, id));
            p.Count.Text = count.ToString("N0");
            p.Count.Foreground = Paint(active ? Green : Dim);
            p.Button.Background = Paint(active ? Deep : "Transparent");
            p.Text.Foreground = Paint(active ? Green : Soft);
            ((Grid)p.Button.Content).Children[0].SetValue(OpacityProperty, active ? 1d : .88);
            p.Button.ShowIf(id != Section.Offline || count > 0 || active);
        }
        foreach (var (name, btn) in indexBtns)
            btn.Background = Paint(name == browse ? Deep : "Transparent");
        string title = pages.TryGetValue(Scope, out var activePage) ? activePage.Text.Text : "전체 영상";
        heading.Text = browse == "" ? title : browse;
        if (browse == "" && Scope == Section.Inbox) heading.Text = "최근 추가 · 30일";
        if (activeSmart != null) heading.Text = "스마트 재생목록";
        chipList.Children.Clear();
        void Chip(string label, Action reset)
        {
            var b = Btn(Row(Txt(label, 12, Green, true).Space(0, 0, 6), Ui.Icon("x", 13, Green)), reset, "active", null, 29);
            ((StackPanel)b.Content).Children[0].SetValue(MaxWidthProperty, 220d);
            b.Padding = new(10, 4, 9, 4);
            chipList.Put(b.Hint(label + " 해제").Space(0, 0, 6, 4));
        }
        if (healthFilter is { } health)
            Chip("점검  ·  " + health.Label, () => { healthFilter = null; Refresh(); });
        if (activeSmart is { } smart)
        {
            Chip(smart.Name, () => Navigate(Section.All));
            chipList.Put(Btn(smart.Pinned ? "고정 해제" : "상단 고정", () => PinSearch(smart), "ghost", null, 30).Space(0, 0, 7, 4));
            bool scenes = smart.Criteria.Scope == Section.Bookmarks;
            chipList.Put(ActionBtn("play", scenes ? "장면만 재생" : "연속 재생", () => StartList(smart), "active", 30)
                .Space(0, 0, 7, 4)).Padding = new(8, 2, 8, 2);
            if (scenes)
                chipList.Put(Btn("영상 단위로 재생", () => StartList(smart, true), "ghost", null, 30)
                    .Hint("같은 영상의 장면은 한 편으로 묶어 재생합니다.").Space(0, 0, 7, 4)).Padding = new(8, 2, 8, 2);
        }
        if (advanced != AdvancedRules.Empty && browse == "")
        {
            var btn = ActionBtn("filter", "고급 검색", AdvancedSearch, "active", 30);
            chipList.Put(btn.Hint("고급 검색 조건 편집").Space(0, 0, 6, 4));
            Chip(advanced.Describe(), () => { advanced = AdvancedRules.Empty; Refresh(); });
        }
        if (shelfId != "")
        {
            var set = Pref.Shelves.Find(s => s.Id == shelfId);
            Chip(set?.Name ?? "삭제된 컬렉션", () => Navigate(Section.All));
            if (set != null && activeSmart == null)
                chipList.Put(ActionBtn("play", set.Scenes ? "장면만 재생" : "연속 재생",
                    () => StartOrder(set.Name, ScreenRows(set.Scenes), 0, set.Repeat, set.Shuffle), "active", 30).Space(0, 0, 7, 4));
        }
        if (Scope == Section.Bookmarks && activeSmart == null && shelfId == "")
        {
            chipList.Put(ActionBtn("play", "장면만 재생", () => StartOrder("북마크", ScreenRows(true)), "active", 30).Space(0, 0, 7, 4));
            chipList.Put(ActionBtn("playlist", "장면 목록", () => OpenShelves(true), "ghost", 30).Space(0, 0, 7, 4));
        }
        if (browse == "" && Scope == Section.Bookmarks)
        {
            chipList.Put(ActionBtn("filter", "장면 필터와 정렬", () =>
            {
                if (EditSceneCriteria(this, sceneCriteria) is { } next) { sceneCriteria = next; Refresh(); }
            }, "active", 30).Space(0, 0, 7, 4));
            chipList.Put(Btn("장면 일괄 편집", BatchScenes, "ghost", null, 30).Space(0, 0, 7, 4));
            if (sceneCriteria != new SceneCriteria()) Chip(sceneCriteria.Describe(), () => { sceneCriteria = new(); Refresh(); });
        }
        if (personKey != "")
        {
            var person = Db.ActorsIndex.Find(personKey);
            Chip("배우  " + (person?.Name ?? "연결된 영상 없음"), () => { personKey = ""; Refresh(); });
            if (person != null)
            {
                var detail = ActionBtn("person", "프로필", () => OpenActor(personKey), "ghost", 29);
                detail.Padding = new(7, 2, 8, 3);
                chipList.Put(detail.Space(0, 0, 5, 4));
            }
        }
        if (actorChoice != "")
            Chip("배우  " + actorChoice, () => { actorChoice = ""; Refresh(); });
        if (tagChoice != "")
        {
            Chip("#" + tagChoice + "  ·  " + TagInfo.Origin(tagSources), () => { tagChoice = ""; tagSources = null; Refresh(); });
            if (tagSources is not { Length: 1 })
                chipList.Put(Btn("태그 다시 연결", () =>
                {
                    if (activeSmart is { } saved)
                    {
                        if (EditSmartList(this, saved, saved.Criteria)) ApplySmartList(Pref.SmartLists.Single(p => p.Id == saved.Id));
                    }
                    else if (TagPanel(this, true) is { } tag)
                    {
                        tagChoice = tag.Label;
                        tagSources = tag.Keys;
                        Refresh();
                    }
                }, "ghost", null, 29).Space(0, 0, 6, 4)).Padding = new(9, 2, 9, 2);
        }
        if (folderChoice != "")
            Chip("폴더  " + Path.GetFileName(folderChoice), () => { folderChoice = ""; advanced = advanced with { DirectOnly = false }; Refresh(); });
        if (ActorBox.Text.Trim() != "")
            Chip("배우  " + ActorBox.Text, ActorBox.Clear);
        if (TagBox.Text.Trim() != "")
            Chip("태그  " + TagBox.Text, TagBox.Clear);
        bool okay = true;
        int? Read(TextBox box)
        {
            if (string.IsNullOrWhiteSpace(box.Text))
                return null;
            if (int.TryParse(box.Text, out var n) && n >= 0)
                return n;
            okay = false;
            return null;
        }
        var min = Read(MinBox);
        var max = Read(MaxBox);
        if (min.HasValue || max.HasValue)
            Chip(min == max ? $"재생 {min}회" : max == null ? $"{min}회 이상" : min == null ? $"{max}회 이하" : $"{min}~{max}회", () => { MinBox.Clear(); MaxBox.Clear(); });
        if (RatingBox.SelectedIndex > 0)
            Chip("★ " + RatingBox.SelectedItem, () => RatingBox.SelectedIndex = 0);
        if (WorkBox.SelectedIndex > 0)
            Chip(WorkBox.SelectedItem.ToString()!, () => WorkBox.SelectedIndex = 0);
        if (browse == "" && (WorkState)WorkBox.SelectedIndex is WorkState.SolidMark or WorkState.RemainingSolidMark)
        {
            var dictionary = Btn("가림말 사전", () =>
            {
                if (CatalogJobs.Busy)
                {
                    Toast("진행 중인 작품 조회나 번역을 마친 후에 사전을 열어 주세요.");
                    return;
                }
                if (WordEditor.Create(this, this).ShowForm() == true)
                    Refresh(false);
            }, "ghost", null, 29);
            var again = Btn("가림말 다시 번역", () => StoreSettings(5), "ghost", null, 29);
            dictionary.Hint("직접 지정한 표현을 기존 제목과 소개에 적용");
            again.Hint("현재 검색 결과에서 저장된 일본어 원문으로 다시 번역할 항목 확인");
            foreach (var action in new[] { dictionary, again })
            {
                action.FontSize = 12.5;
                action.Padding = new(9, 2, 9, 3);
                chipList.Put(action.Space(0, 0, 5, 4));
            }
        }
        chips.ShowIf(chipList.Children.Count > 0);
        if (browse != "")
        {
            if (browse == "배우")
                ShowPeople(reset);
            else
                ShowIndex();
            return;
        }
        if (!okay || min > max)
        {
            TearDownPage();
            CardItems = VisibleItems = [];
            UpdateCaptionSelection();
            subtitle.Text = "";
            paginator.ShowIf(false);
            MessagePanel("재생수를 확인하세요", "0 이상의 숫자를 입력하세요. 최댓값은 최솟값과 같거나 커야 합니다.", true);
            return;
        }
        var filter = SmartCriteria();
        IEnumerable<Movie> input = healthFilter is { } scope ? Db.Items.Where(m => scope.Keys.Contains(m.Key)) : Db.Items;
        if (Scope == Section.Bookmarks)
            VisibleBookmarks = filter.ApplyBookmarks(input, out VisibleItems);
        else
            VisibleItems = filter.Apply(input);
        CardItems = FoldCards ? Db.FoldGroups(VisibleItems) : VisibleItems;
        if (!selectingCaptions && Scope is not (Section.Bookmarks or Section.Offline) && activeSmart == null && shelfId == "" &&
            Pref.TitleGroups.Count > 0 && VisibleItems.Any(m => Db.GroupFor(m.Key) != null))
            chipList.Put(Btn(FoldCards ? "파일별 보기" : "작품별 보기", () =>
            {
                Pref.CollapseGroups = !Pref.CollapseGroups;
                Db.SaveSettings();
                Refresh();
            }, "active", null, 30).Space(0, 0, 7, 4));
        chips.ShowIf(chipList.Children.Count > 0);
        page = Math.Clamp(page, 0, PageCount - 1);
        subtitle.Text = Scope == Section.Bookmarks
            ? $"장면 {ResultCount:N0}개  ·  영상 {VisibleItems.Count:N0}개"
            : CardItems.Count != VisibleItems.Count ? $"{CardItems.Count:N0}작품  ·  파일 {VisibleItems.Count:N0}개" : $"{VisibleItems.Count:N0}개";
        ShowPage(reset);
    }
    void TearDownPage()
    {
        selectionBadges.Clear();
        // Stop child processes outside the input event while dropping stale page data.
        foreach (var tile in Tiles.Children.OfType<BookmarkTile>())
            tile.Frame.CancelPending();
        tilesLife.Cancel();
        tilesLife.Dispose();
        tilesLife = new();
        foreach (var t in Tiles.Children.OfType<VideoTile>())
            t.StopPreview();
        Tiles.Children.Clear();
        while (content.Children.Count > 1)
            content.Children.RemoveAt(1);
        Scroller.ShowIf(true);
    }
    void ShowPage(bool top = true)
    {
        if (closing || browse != "")
            return;
        double y = top ? 0 : Scroller.VerticalOffset;
        TearDownPage();
        UpdateCaptionSelection();
        paginator.ShowIf(PageCount > 1);
        paging.Text = $"{page + 1}  /  {PageCount}";
        previous.IsEnabled = page > 0;
        next.IsEnabled = page + 1 < PageCount;
        int first = page * PageSize, last = Math.Min(ResultCount, first + PageSize);
        string hint = selectingCaptions ? "Shift+클릭  범위 선택     ·     Ctrl+A  결과 전체     ·     Esc  닫기" :
            Scope == Section.Bookmarks ? "장면 클릭  바로 재생     ·     Ctrl+F  검색" : "Ctrl+F  검색     ·     F5  다시 스캔";
        notice.Text = ResultCount > 0 ? $"{first + 1:N0}–{last:N0}  /  {ResultCount:N0}개     ·     {hint}" : "";
        UpdateJob();
        if (ResultCount == 0)
        {
            if (Db.Items.Count == 0)
                Welcome();
            else if ((WorkState)WorkBox.SelectedIndex == WorkState.RemainingSolidMark && QueryBox.Text == "" && Scope == Section.All && !Db.Items.Any(m => m.RemainingSolidMark))
                MessagePanel("확인할 표시가 없습니다", "현재 표시되는 제목과 소개에 남은 ●가 없습니다.", true);
            else if (QueryBox.Text != "" || chipList.Children.Count > 0)
                MessagePanel("검색 결과가 없습니다", "배우, 태그, 재생수, 작품 정보 등 검색 조건을 확인하세요.", true);
            else
            {
                var text = Scope switch
                {
                    Section.Watching => "숨긴 영상은 왼쪽 ‘시청 기록’에서 다시 표시할 수 있습니다.",
                    Section.Favorites => "표지의 하트를 클릭해 즐겨찾기에 추가하세요.",
                    Section.Bookmarks => "재생 중 B를 누르거나 재생바를 오른쪽 클릭해 장면을 저장하세요.",
                    Section.Rated => "영상 아래의 별을 클릭하면 여기에 모입니다.",
                    Section.Captioned => "재생 화면에서 자막을 만들거나 SRT 파일을 열 수 있습니다.",
                    Section.Unwatched => "새 영상 파일을 추가하면 여기에 나타납니다.",
                    Section.Offline => "모든 영상이 연결되어 있습니다.",
                    Section.Inbox => "최근 30일 동안 추가한 영상이 없습니다.",
                    _ => "라이브러리에서 영상을 찾아보세요."
                };
                MessagePanel(Scope == Section.Bookmarks ? "저장한 북마크가 없습니다" : "표시할 영상이 없습니다", text, false);
            }
            return;
        }
        var token = tilesLife.Token;
        if (Scope == Section.Bookmarks)
        {
            foreach (var entry in VisibleBookmarks.Skip(first).Take(PageSize))
                CaptionTile(Tiles.Put(new BookmarkTile(this, entry, Pref.List, token)), entry.Movie);
        }
        else
            foreach (var m in CardItems.Skip(first).Take(PageSize))
                CaptionTile(Tiles.Put(new VideoTile(this, m, Pref.List, token)), m);
        if (selectingCaptions) UpdateCaptionSelection();
        FitTiles();
        Scroller.ScrollToVerticalOffset(y);
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => { if (!token.IsCancellationRequested) { FitTiles(); LoadVisible(); } }));
    }
    void Welcome()
    {
        Scroller.ShowIf(false);
        var welcome = Col().At(HorizontalAlignment.Center);
        welcome.Put(new GalleryArt());
        welcome.Put(Head("내 영상, 한곳에서", 28).At(HorizontalAlignment.Center).Space(0, 10));
        var hint = welcome.Put(Txt("폴더나 영상 파일을 여기로 끌어다 놓으세요.\n원본은 그대로 두고 이 PC에 목록만 저장합니다.", 15, Soft, false, true)
            .At(HorizontalAlignment.Center).Space(0, 13));
        hint.LineHeight = 23;
        hint.TextAlignment = TextAlignment.Center;
        welcome.Put(Row(ActionBtn("plus", "폴더 추가", ChooseFolder, "primary", 44).Space(0, 0, 10),
                        ActionBtn("library", "영상 파일 선택", ChooseFiles, "", 44)).At(HorizontalAlignment.Center).Space(0, 24, 0, 9));
        string sample = Path.Combine(AppContext.BaseDirectory, "Sample", "바다로 가는 기차.mp4");
        if (File.Exists(sample))
        {
            var trial = welcome.Put(ActionBtn("spark", "일본어 자막 예제 추가", () => Add([sample]), "ghost", 36).At(HorizontalAlignment.Center));
            trial.Hint("합성 일본어 음성이 든 짧은 영상을 목록에 추가합니다. 재생 화면에서 자막 → 자동 자막을 선택해 보세요.");
        }
        var view = content.Put(Scroll(welcome));
        view.VerticalContentAlignment = VerticalAlignment.Center;
        view.VerticalAlignment = VerticalAlignment.Center;
        var privacy = welcome.Put(Btn(Pref.AutoCatalog ? "새 영상의 품번으로 FANZA 자동 조회 켜짐   ·   설정" : "FANZA 자동 조회 꺼짐   ·   설정", StoreSettings, "ghost", null, 32).At(HorizontalAlignment.Center).Space(0, 8));
        privacy.Foreground = Paint(Soft);
        privacy.FontSize = 12.5;
        privacy.Hint("작품은 품번, 프로필은 배우 번호로 조회합니다. 영상 파일과 경로는 전송하지 않습니다.");
        notice.Text = "Ctrl+L  폴더 추가     ·     Ctrl+I  작품 정보     ·     F1  사용 안내";
    }
    void MessagePanel(string title, string message, bool reset)
    {
        Scroller.ShowIf(false);
        var box = Col().At(HorizontalAlignment.Center);
        box.Put(Ui.Icon(reset ? "search" : "library", 38, Dim).At(HorizontalAlignment.Center));
        box.Put(Head(title, 21).At(HorizontalAlignment.Center).Space(0, 15));
        box.Put(Txt(message, 14, Soft).Space(0, 10));
        box.Put(Btn(reset ? "검색 조건 초기화" : "전체 영상 보기", reset ? ClearFilters : () => Navigate(Section.All), "active").At(HorizontalAlignment.Center).Space(0, 20));
        content.Put(box);
        notice.Text = "";
    }
    void FitTiles()
    {
        if (!ready || closing)
            return;
        double width = Math.Floor(Math.Max(0, content.ActualWidth - 14));
        if (Scroller.ViewportWidth > 20)
            width = Math.Min(width, Math.Floor(Scroller.ViewportWidth) - 5);
        if (width <= 0)
            return;
        if (browse != "")
        {
            int columns = browse == "폴더" ? 1 : Math.Max(1, (int)Math.Floor(width / 270));
            foreach (FrameworkElement t in Tiles.Children)
                t.Width = Math.Floor(width / columns) - 12;
            return;
        }
        int count = Pref.List ? 1 : Math.Clamp((int)Math.Floor((width + 16) / (Pref.GridSize switch
        {
            0 => 228,
            2 => 365,
            _ => 260
        })), 1, 9);
        double cell = Pref.List ? width : Math.Floor((width + 16) / count) - 16;
        for (int i = 0; i < Tiles.Children.Count; i++)
            if (Tiles.Children[i] is VideoTile t)
                t.Fit(cell, i % count == count - 1);
            else if (Tiles.Children[i] is BookmarkTile scene)
                scene.Fit(cell, i % count == count - 1);
        LoadVisible();
    }
    bool fileStateQueued;
    internal void FileStateChanged()
    {
        if (closing || fileStateQueued)
            return;
        fileStateQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            fileStateQueued = false;
            if (closing)
                return;
            if (Scope == Section.Offline && browse == "")
            {
                Refresh(false);
                return;
            }
            int count = Db.Items.Count(v => v.Unavailable);
            var page = pages[Section.Offline];
            page.Count.Text = count.ToString("N0");
            page.Button.ShowIf(count > 0);
        }));
    }
    void LoadVisible()
    {
        if (!ready || MaintenanceActive || RestartRequired || !IsVisible || Scroller.Visibility != Visibility.Visible)
            return;
        if (browse != "")
        {
            if (browse == "배우" && Pref.CatalogPhotos)
                foreach (var b in Tiles.Children.OfType<Button>())
                {
                    if (b.Tag is not Portrait face || !b.IsLoaded)
                        continue;
                    var position = b.TranslatePoint(new Point(0, 0), Scroller).Y;
                    if (position + b.ActualHeight >= -120 && position < Scroller.ActualHeight + 120)
                        face.Start();
                }
            return;
        }
        if (Scope == Section.Bookmarks)
        {
            foreach (var tile in Tiles.Children.OfType<BookmarkTile>())
            {
                if (!tile.IsLoaded || tile.ActualHeight <= 0)
                    continue;
                var top = tile.TranslatePoint(new Point(), Scroller).Y;
                tile.Frame.Activate(top + tile.ActualHeight >= -155 && top < Scroller.ActualHeight + 155);
            }
            return;
        }
        foreach (var t in Tiles.Children.OfType<VideoTile>())
        {
            if (!t.IsLoaded)
                continue;
            var y = t.TranslatePoint(new Point(0, 0), Scroller).Y;
            if (y + t.ActualHeight >= -210 && y < Scroller.ActualHeight + 210)
                t.BeginLoad();
            else
                t.StopPreview();
        }
    }
    internal void SetRating(Movie m, int n)
    {
        m.Rating = n;
        m.Rated = true;
        Db.Save(m);
        if (RatingBox.SelectedIndex > 0 || Scope == Section.Rated || Sort.SelectedIndex == (int)Order.Stars)
            Refresh(false);
        else
            pages[Section.Rated].Count.Text = Db.Items.Count(x => x.Rating > 0).ToString("N0");
    }
    internal void ToggleFavorite(Movie m)
    {
        m.Favorite = !m.Favorite;
        Db.Save(m);
        if (Scope == Section.Favorites)
            Refresh(false);
        else
            pages[Section.Favorites].Count.Text = Db.Items.Count(x => x.Favorite).ToString("N0");
    }
}


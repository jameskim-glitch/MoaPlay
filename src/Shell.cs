using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Automation;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using static MoaPlay.Ui;

namespace MoaPlay;

public partial class Shell : FrameWindow
{
    internal readonly Library Db;
    Preferences Pref => Db.Settings;
    internal readonly Grid Home = GridOf("196 *");
    readonly Grid main = GridOf("*", "a a a a * a");
    readonly StackPanel nav = Col();
    readonly Dictionary<Section, (Button Button, TextBlock Text, TextBlock Count, string Icon)> pages = [];
    readonly Dictionary<string, Button> indexBtns = [];
    internal readonly TextBox QueryBox = Input("", 42), ActorBox = Input(), TagBox = Input(), MinBox = Input(), MaxBox = Input();
    internal readonly ComboBox RatingBox = Combo(["모든 별점", "1점 이상", "2점 이상", "3점 이상", "4점 이상", "5점"]);
    internal readonly ComboBox WorkBox = Combo(["작품 정보 전체", "FANZA 저장됨", "FANZA 미조회", "조회 실패", "받은 표지 없음", "받은 배우 없음", "받은 소개 없음", "품번 입력 필요", "장르 태그 보완 필요", "● 가림말 포함", "● 확인 필요", "공식 표지만 받음"], 0, 158);
    readonly TextBlock heading = Head("전체 영상", 27), subtitle = Txt("", 14, Dim);
    readonly TextBlock notice = Txt("", 13, Soft), jobInfo = Txt("", 13, Green, true);
    readonly StackPanel leftStatus = Row();
    readonly Grid content = GridOf(), toolbar = GridOf("* a a a a a"), chips = GridOf("* a");
    readonly WrapPanel chipList = new();
    internal readonly WrapPanel Tiles = new();
    internal readonly ScrollViewer Scroller;
    internal readonly ComboBox Sort;
    readonly Button filterButton, gridBtn, listBtn, clear, previous, next, stop;
    readonly TextBlock filterHint = Txt("", 12.5, Dim, false, true);
    readonly TextBlock paging = Txt("", 13, Soft, true);
    readonly StackPanel paginator = Row();
    readonly Border filters;
    readonly DispatcherTimer searchDelay = new() { Interval = TimeSpan.FromMilliseconds(150) };
    readonly DispatcherTimer resizeDelay = new() { Interval = TimeSpan.FromMilliseconds(90) };
    readonly DispatcherTimer noticeDelay = new() { Interval = TimeSpan.FromSeconds(3.5) };
    readonly Border banner;
    readonly TextBlock bannerText = Txt("", 14, White, true, true);
    string browse = "", personKey = "", actorChoice = "", tagChoice = "", folderChoice = "";
    internal Section Scope = Section.All;
    bool suppress, ready, closing;
    internal bool RestartRequired { get; private set; }
    internal bool MaintenanceActive { get; private set; }
    internal bool CanMaintain => !SavingBackup && !closing && !RestartRequired && PendingInstall == null && importing == null && !Jobs.Busy && !CatalogJobs.Busy && watchRefresh == null && PlayerWindow == null;
    internal string MaintenanceHint => SavingBackup ? "자동 백업을 마친 뒤 다시 시도하세요." : PlayerWindow != null ? "재생 창을 닫고 다시 시도해 주세요." :
        "폴더 스캔, 자막 작업과 작품 정보 조회를 마치거나 중지한 후 다시 시도해 주세요.";
    int page;
    internal List<Movie> VisibleItems = [];
    internal List<BookmarkEntry> VisibleBookmarks = [];
    internal List<Movie> CardItems = [];
    internal bool FoldCards => (activeSmart?.ByWork ?? (Pref.CollapseGroups && shelfId == "")) && !selectingCaptions && Scope is not (Section.Offline or Section.Bookmarks);
    int ResultCount => Scope == Section.Bookmarks ? VisibleBookmarks.Count : CardItems.Count;
    internal CancellationTokenSource? importing;
    CancellationTokenSource tilesLife = new();
    internal CaptionTasks Jobs;
    internal readonly CatalogTasks CatalogJobs;
    int PageSize => Math.Clamp(Pref.PageSize, 24, 120);
    int PageCount => Math.Max(1, ((browse == "배우" ? indexPeople.Length : browse != "" ? categories.Count : ResultCount) + PageSize - 1) / PageSize);
    public Shell(Library library) : this(library, new Fanza()) { }
    internal Shell(Library library, IProductSource source) : base("모아플레이")
    {
        Db = library;
        Jobs = new CaptionTasks(Db);
        CatalogJobs = new CatalogTasks(Db, source);
        Width = Math.Min(SystemParameters.WorkArea.Width * .9, 1472);
        Height = Math.Min(SystemParameters.WorkArea.Height * .91, 956);
        MinWidth = 960;
        MinHeight = 630;
        Caption.Height = 50;
        var brand = Row(Logo(32).Space(19, 0, 8), Head("Moa", 21), Txt("Play", 21, Green, true)).At(HorizontalAlignment.Left);
        HeaderContent.Put(brand);
        var homeTools = HeaderContent.Put(Row().Space(210).At(HorizontalAlignment.Left));
        BuildTravel(homeTools);
        homeTools.Put(ActionBtn("folder", "이동 파일 복구", RecoverPaths, "ghost", 33));
        homeTools.Put(ActionBtn("star", "추천 및 통계", ShowInsights, "ghost", 33).Space(4));
        BuildWindowLinks();
        var sep = HeaderContent.Put(Box(null, Line, 0).Space(196, 13, 0, 13).At(HorizontalAlignment.Left, VerticalAlignment.Stretch));
        sep.Width = 1;
        Stage.Put(Home);
        var side = GridOf("*", "* a");
        side.Background = Paint(Bar);
        Home.Put(side);
        var navigationArea = side.Put(Scroll(nav));
        nav.Margin = new(13, 15, 13, 0);
        var sideHeader = nav.Put(Txt("라이브러리", 12, Dim, true).Space(12, 6, 0, 11));
        Nav(Section.All, "전체 영상", "grid");
        Nav(Section.Inbox, "최근 추가", "plus");
        Nav(Section.Watching, "이어보기", "clock");
        AddHistoryButton();
        Nav(Section.Unwatched, "안 본 영상", "new");
        Nav(Section.Completed, "시청 완료", "check");
        Nav(Section.Favorites, "즐겨찾기", "heart");
        Nav(Section.Bookmarks, "북마크", "bookmark");
        Nav(Section.Rated, "별점 준 영상", "star");
        Nav(Section.Captioned, "자막 있는 영상", "cc");
        AddTool("자막 작업 기록", "clock", ReportList);
        var pairs = new List<System.Windows.Controls.Primitives.UniformGrid>();
        var originalButtons = new Dictionary<Button, object>();
        void Pair(Button first, Button second)
        {
            nav.Children.Remove(first);
            nav.Children.Remove(second);
            var row = nav.Put(new System.Windows.Controls.Primitives.UniformGrid { Columns = 1 });
            pairs.Add(row);
            foreach (var button in new[] { first, second })
            {
                originalButtons.Add(button, button.Content);
                row.Put(button);
            }
        }
        Pair(AddTool("작품 묶음", "copies", ManageGroups),
            AddTool("내 컬렉션", "library", () => OpenShelves(Scope == Section.Bookmarks)));
        Pair(AddTool("스마트 재생목록", "playlist", OpenSmartLists),
            AddTool("자동 분류", "filter", ClassificationPanel));
        var sideDivider = nav.Put(Rule().Space(10, 18, 10, 17));
        var browseLabel = nav.Put(Txt("찾아보기", 12, Dim, true).Space(12, 0, 0, 10));
        watchTool = AddTool("관심 배우·찜", "heart", ShowWatchList);
        Pair(watchTool, AddTool("보관함 점검", "check", ShowHealth));
        Pair(IndexButton("배우", "person"), IndexButton("태그", "tag"));
        Pair(IndexButton("폴더", "folder"), IndexButton("제작사", "library"));
        Pair(AddTool("대사 검색", "search", SearchDialogue), AddTool("중복 영상 검사", "copies", FindDuplicates));
        Nav(Section.Offline, "연결 끊긴 영상", "alert");
        void ArrangeNavigation()
        {
            // Keep tags and folders accessible alongside history at the minimum window height.
            double space = navigationArea.ActualHeight;
            int count = nav.Children.OfType<Button>().Count(b => b.Visibility == Visibility.Visible);
            if (space <= 0 || count == 0)
                return;
            bool twoColumns = space < 48 + 26 * (count + 2 * pairs.Count);
            count += pairs.Count * (twoColumns ? 1 : 2);
            foreach (var pair in pairs) pair.Columns = twoColumns ? 2 : 1;
            foreach (var (button, original) in originalButtons)
            {
                if (button == watchTool)
                {
                    watchCompact = twoColumns;
                    WatchBadge();
                    button.Padding = twoColumns ? new(1, 0, 1, 0) : new(12, 0, 12, 0);
                    button.HorizontalContentAlignment = twoColumns ? HorizontalAlignment.Center : HorizontalAlignment.Left;
                }
                else if (twoColumns && button.Content == original)
                {
                    string name = AutomationProperties.GetName(button);
                    button.Content = Txt(name switch { "중복 영상 검사" => "중복 검사", "스마트 재생목록" => "스마트 목록", _ => name }, 13.5, Soft, true);
                    button.Hint(name);
                    button.Padding = new(1, 0, 1, 0);
                    button.HorizontalContentAlignment = HorizontalAlignment.Center;
                }
                else if (!twoColumns && button.Content != original)
                {
                    button.Content = original;
                    button.Padding = new(12, 0, 12, 0);
                    button.HorizontalContentAlignment = HorizontalAlignment.Left;
                }
            }
            bool compact = space < 116 + 44 * count;
            bool tight = space < 72 + 26 * count;
            sideHeader.ShowIf(!tight);
            browseLabel.ShowIf(!tight);
            nav.Margin = new(13, tight ? 3 : compact ? 6 : 15, 13, 0);
            sideHeader.Margin = compact ? new(12, 3, 0, 5) : new(12, 6, 0, 11);
            sideDivider.Margin = tight ? new(10, 2, 10, 2) : compact ? new(10, 8, 10, 8) : new(10, 18, 10, 17);
            browseLabel.Margin = new(12, 0, 0, compact ? 6 : 10);
            double gap = compact ? space < 72 + 28 * count ? 0 : 2 : 3;
            double row = compact ? Math.Clamp(Math.Floor((space - (tight ? 9 : 72)) / count) - gap, 25, 41) : 41;
            foreach (var entry in nav.Children.OfType<Button>().Concat(originalButtons.Keys))
            {
                entry.Height = row;
                bool paired = twoColumns && originalButtons.ContainsKey(entry);
                entry.Margin = paired ? new(1, 0, 1, gap) : new(0, 0, 0, gap);
                if (paired) entry.BorderThickness = new(0);
            }
        }
        navigationArea.SizeChanged += (_, _) => ArrangeNavigation();
        pages[Section.Offline].Button.IsVisibleChanged += (_, _) => ArrangeNavigation();
        var foot = side.Put(Col().Space(13, 0, 13, 14), 0, 1);
        var footRule = foot.Put(Rule().Space(9, 10, 9, 10));
        BuildStoreButton(foot);
        SetupUpdates(foot);
        var rescan = foot.Put(ActionBtn("refresh", "다시 스캔", Rescan, "ghost", 39));
        rescan.HorizontalContentAlignment = HorizontalAlignment.Left;
        var settings = foot.Put(ActionBtn("settings", "설정 및 백업", Settings, "ghost", 39));
        settings.HorizontalContentAlignment = HorizontalAlignment.Left;
        // Size the footer from the whole sidebar, avoiding a feedback loop
        // between the scroll viewport and the space occupied by the footer.
        side.SizeChanged += (_, _) =>
        {
            bool small = side.ActualHeight < 660;
            foot.Margin = new(13, 0, 13, small ? 5 : 14);
            footRule.Margin = small ? new(9, 4, 9, 4) : new(9, 10, 9, 10);
            foreach (var b in foot.Children.OfType<Button>())
            {
                b.Height = small ? 27 : 39;
                b.Padding = new(12, 0, 10, 0);
            }
        };
        var sideLine = Home.Put(Box(null, "#232933", 0).At(HorizontalAlignment.Right, VerticalAlignment.Stretch));
        sideLine.Width = 1;
        Home.Put(main, 1);
        main.Margin = new(26, 0, 24, 0);
        var titleRow = main.Put(GridOf("* a a a").Space(0, 22, 0, 19));
        var titles = titleRow.Put(GridOf("a *"));
        titles.Put(heading);
        titles.Put(subtitle.Space(12, 5, 8, 0), 1);
        bulk.Click += (_, _) => BulkEdit();
        historyManage.Click += (_, _) => OpenHistory(HistoryScope.Watching);
        shelfTool.Click += (_, _) => PickForShelf();
        shelfTool.Hint("현재 결과에서 골라 컬렉션이나 장면 목록에 담기");
        titleRow.Put(Row(historyManage.Space(0, 0, 6), shelfTool.Space(0, 0, 4), bulk.Space(0, 0, 4), removeMany.Space(0, 0, 9)), 1);
        titleRow.Put(PeopleTools().Space(0, 0, 8), 1);
        var addFiles = titleRow.Put(ActionBtn("library", "파일 추가", ChooseFiles).Space(0, 0, 8), 2);
        titleRow.SizeChanged += (_, _) =>
        {
            bool compact = titleRow.ActualWidth < 876;
            foreach (var button in new[] { historyManage, shelfTool, bulk, addFiles })
            {
                var parts = (StackPanel)button.Content;
                // Keep action names readable even at the 960 px minimum.
                // Only the decorative icon disappears in the compact header.
                parts.Children[0].ShowIf(!compact);
                if (compact) button.Padding = new(10, 2, 10, 2);
                else button.ClearValue(PaddingProperty);
            }
        };
        titleRow.Put(ActionBtn("plus", "폴더 추가", ChooseFolder, "primary"), 3);
        var searchTools = main.Put(GridOf("*", "a a a"), 0, 1);
        searchTools.Put(quickSearch.Space(0, 9), 0, 2);
        quickSearch.ShowIf(false);
        searchTools.Put(toolbar);
        BuildCaptionSelection(searchTools);
        var q = toolbar.Put(QueryBox.Placeholder("제목, 배우, 태그, 품번, 북마크 검색", true));
        clear = q.Put(IconBtn("x", "검색어 지우기", () => QueryBox.Clear(), 30).At(HorizontalAlignment.Right).Space(0, 0, 6));
        clear.ShowIf(false);
        filterButton = toolbar.Put(ActionBtn("filter", "필터", ToggleFilter, "", 42).Space(10), 1);
        Sort = toolbar.Put(Combo(["최근 추가순", "최근 재생순", "재생수 높은순", "재생수 낮은순", "별점 높은순", "제목순", "재생시간순", "컬렉션 순서"], Pref.Sort, 140).Space(10), 2);
        Sort.Height = 42;
        gridBtn = toolbar.Put(IconBtn("grid", "카드 보기", () => ChangeMode(false), 40).Space(10), 3);
        listBtn = toolbar.Put(IconBtn("list", "목록 보기", () => ChangeMode(true), 40).Space(3), 4);
        filters = main.Put(BuildFilters().Space(0, 12, 0, 0), 0, 2);
        filters.ShowIf(false);
        main.Put(chips.Space(0, 11, 0, 0), 0, 3);
        chips.Put(chipList);
        chips.Put(Btn("조건 초기화", ClearFilters, "ghost", null, 30).At(HorizontalAlignment.Right), 1);
        chips.ShowIf(false);
        main.Put(content.Space(0, 17, 0, 0), 0, 4);
        Scroller = Scroll(Tiles);
        Scroller.Margin = new(0, 0, -11, 0);
        content.Put(Scroller);
        var bottom = main.Put(GridOf("* a a").Space(0, 5, 0, 6), 0, 5);
        bottom.MinHeight = 35;
        var status = GridOf("a *");
        bottom.Put(status);
        stop = IconBtn("x", "작업 중지", CancelTask, 28, Rose).Space(0, 0, 4);
        stop.ShowIf(false);
        status.Put(stop);
        var statusBody = status.Put(GridOf(), 1);
        statusBody.Put(notice);
        statusBody.Put(jobInfo);
        jobInfo.ShowIf(false);
        bottom.Put(paginator, 1);
        previous = paginator.Put(IconBtn("left", "이전 페이지", () => Turn(-1), 30));
        paginator.Put(paging.Space(10, 0, 10));
        next = paginator.Put(IconBtn("right", "다음 페이지", () => Turn(1), 30));
        var msg = Row(Ui.Icon("check", 18, Green).Space(0, 0, 10), bannerText);
        bannerText.MaxWidth = 550;
        banner = Stage.Put(Box(msg, "#F829353E", 10, "#374957", 14).At(HorizontalAlignment.Center, VerticalAlignment.Bottom).Space(0, 0, 0, 55));
        banner.IsHitTestVisible = false;
        banner.ShowIf(false);
        noticeDelay.Tick += (_, _) => { noticeDelay.Stop(); banner.ShowIf(false); };
        foreach (var b in new[] { QueryBox, ActorBox, TagBox, MinBox, MaxBox })
            b.TextChanged += (_, _) => { if (!suppress) RequestSearch(); };
        Sort.SelectionChanged += (_, _) => { if (!suppress) { if (Sort.SelectedIndex != (int)Order.Manual) { Pref.Sort = Sort.SelectedIndex; Db.SaveSettings(); } Refresh(); } };
        RatingBox.SelectionChanged += (_, _) => { if (!suppress) RequestSearch(); };
        WorkBox.SelectionChanged += (_, _) => { if (!suppress) RequestSearch(); };
        searchDelay.Tick += (_, _) => { searchDelay.Stop(); Refresh(); };
        resizeDelay.Tick += (_, _) => { resizeDelay.Stop(); FitTiles(); };
        Scroller.SizeChanged += (_, _) => { resizeDelay.Stop(); resizeDelay.Start(); };
        Scroller.ScrollChanged += (_, _) => LoadVisible();
        PreviewKeyDown += Shortcuts;
        AllowDrop = true;
        DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        Drop += (_, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] input) Add(input); };
        folderTick.Tick += PollFolders;
        Loaded += (_, _) => { ready = true; Refresh(); WatchBadge(); StartWatchTimer(); };
        Closing += (_, e) =>
        {
            if (Countdown != null) CancelPowerOff("모아플레이 종료를 선택해 PC 종료를 취소했습니다.");
            if (makingBackup != null)
            {
                e.Cancel = closeAfterBackup = true;
                makingBackup.Cancel();
                return;
            }
            if (queueWindow is { HasPrompt: true })
            {
                queueWindow.BringBack();
                e.Cancel = true;
                return;
            }
            if (MaintenanceActive)
            {
                e.Cancel = true;
                return;
            }
            if ((Jobs.Busy || CatalogJobs.Busy || importing != null) && !Sheet.Confirm(this, "진행 중인 작업 중지",
                Jobs.InBatch ? $"진행 중인 작업을 중지하고 종료할까요? 남은 자막 작업 {Jobs.Remaining:N0}개는 다음 실행 때 작업 목록에서 이어갈 수 있습니다. 번역은 50줄마다 저장합니다. 음성 인식은 마지막 저장 구간부터 이어집니다."
                    : "현재 작업을 중지하고 모아플레이를 종료할까요? 이미 저장한 자막과 작품 정보는 유지됩니다.", "중지 후 종료"))
            {
                e.Cancel = true;
                return;
            }
            if (!ClosePlayback()) { e.Cancel = true; return; }
            closing = true;
            watchTimer.Stop();
            watchRefresh?.Cancel();
            ResetFolderFeed();
            SetAwake(false);
            StopUpdates();
            importing?.Cancel();
            Jobs.Shutdown();
            queueWindow?.Close();
            CatalogJobs.Cancel();
            storeRefresh.Stop();
            tilesLife.Cancel();
            if (!RestartRequired) Db.SaveSettings();
            searchDelay.Stop();
            resizeDelay.Stop();
            noticeDelay.Stop();
        };
        ScheduleBackups();
        SetupStore();
        Jobs.PreserveEditor = m => PlayerWindow is { } v && v.Movie == m && v.HasCaptionDraft;
        Jobs.Changed += PowerChanged;
        Jobs.Changed += UpdateJob;
        Jobs.BatchFinished += EndBatch;
        Jobs.Finished += (m, message) =>
        {
            if (closing)
                return;
            UpdateJob();
            if (Jobs.InBatch)
            {
                pages[Section.Captioned].Count.Text = Db.Items.Count(x => x.Captioned).ToString("N0");
                return;
            }
            Toast(message);
            if (IsEnabled)
                Refresh(false);
        };
    }
    void Nav(Section id, string text, string icon)
    {
        var line = GridOf("25 * a");
        line.Put(Ui.Icon(icon, 18).At(HorizontalAlignment.Left));
        var title = line.Put(Txt(text, 14, Soft, true), 1);
        var num = line.Put(Txt("0", 12.5, Dim), 2);
        var b = nav.Put(Btn(line, () => Navigate(id), "ghost", null, 41).Space(0, 0, 0, 3));
        b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        b.Padding = new(12, 0, 12, 0);
        pages[id] = (b, title, num, icon);
        AutomationProperties.SetName(b, text);
    }
    Button IndexButton(string text, string icon)
    {
        var b = nav.Put(ActionBtn(icon, text, () => Browse(text), "ghost", 41).Space(0, 0, 0, 3));
        b.HorizontalContentAlignment = HorizontalAlignment.Left;
        b.Padding = new(12, 0, 12, 0);
        indexBtns[text] = b;
        return b;
    }
    Button AddTool(string text, string icon, Action action)
    {
        var b = nav.Put(ActionBtn(icon, text, action, "ghost", 41).Space(0, 0, 0, 3));
        b.HorizontalContentAlignment = HorizontalAlignment.Left;
        b.Padding = new(12, 0, 12, 0);
        return b;
    }
    Border BuildFilters()
    {
        var form = GridOf("1.4* 1.3* * 1.1*", "a a");
        form.Put(Field("배우", ActorBox.Placeholder("이름 입력")).Space(0, 0, 12));
        form.Put(Field("태그", TagBox.Placeholder("쉼표로 구분")).Space(0, 0, 12), 1);
        var limits = GridOf("* a *");
        limits.Put(MinBox.Placeholder("최소"));
        limits.Put(Txt("–", 14, Dim).Space(4, 0, 4), 1);
        limits.Put(MaxBox.Placeholder("최대"), 2);
        form.Put(Field("재생수", limits).Space(0, 0, 12), 2);
        form.Put(Field("별점", RatingBox), 3);
        var footer = form.Put(GridOf("a * a a a").Space(0, 12), 0, 1, 4);
        footer.Put(WorkBox.Hint("작품 정보나 제목·소개에 남아 있는 ● 기호로 필터").Space(0, 0, 16));
        footer.Put(filterHint.Space(0, 0, 14), 1);
        footer.Put(Btn("고급 검색", AdvancedSearch, "active", null, 33), 2);
        footer.Put(Btn("초기화", ClearFilters, "ghost", null, 33), 3);
        footer.Put(Btn("접기", ToggleFilter, "active", null, 33), 4);
        return Box(form, Bar, 11, Line, 16);
    }
    internal void ToggleFilter()
    {
        filters.ShowIf(filters.Visibility != Visibility.Visible);
        lastPanel = filters.Visibility == Visibility.Visible;
        UpdateButtons();
        if (filters.Visibility == Visibility.Visible)
            ActorBox.Focus();
    }
    internal void ChangeMode(bool list)
    {
        Pref.List = list;
        Db.SaveSettings();
        UpdateButtons();
        ShowPage();
    }
    void UpdateButtons()
    {
        filterHint.Text = (WorkState)WorkBox.SelectedIndex switch
        {
            WorkState.SolidMark => "원문이나 번역에 ●가 있는 영상입니다. 이미 정리된 표현도 포함합니다.",
            WorkState.RemainingSolidMark => "지금 표시되는 제목이나 소개에 ●가 남은 영상입니다.",
            _ => "여러 배우나 태그는 쉼표로 구분하면 모두 포함된 영상만 찾습니다."
        };
        bool narrow = browse != "";
        filterButton.ShowIf(!narrow);
        Sort.ShowIf(!narrow);
        gridBtn.ShowIf(!narrow);
        listBtn.ShowIf(!narrow);
        gridBtn.Background = Paint(!Pref.List ? Deep : "Transparent");
        gridBtn.Content = Ui.Icon("grid", 18, !Pref.List ? Green : Soft);
        listBtn.Background = Paint(Pref.List ? Deep : "Transparent");
        listBtn.Content = Ui.Icon("list", 19, Pref.List ? Green : Soft);
        filterButton.Background = Paint(advanced != AdvancedRules.Empty || filters.Visibility == Visibility.Visible || ActorBox.Text + TagBox.Text + MinBox.Text + MaxBox.Text != "" || RatingBox.SelectedIndex > 0 || WorkBox.SelectedIndex > 0 ? Deep : Surface);
    }
    void Shortcuts(object sender, KeyEventArgs e)
    {
        if (HasPrompt) return;
        var navKey = e.Key == Key.System ? e.SystemKey : e.Key;
        if (Keyboard.Modifiers == ModifierKeys.Alt && navKey is Key.Left or Key.Right)
        {
            if (!e.IsRepeat) Visit(navKey == Key.Right);
            e.Handled = true;
            return;
        }
        if (CaptionShortcut(e.Key, Keyboard.Modifiers)) { e.Handled = true; return; }
        if (e.Key == Key.F && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            e.Handled = true;
            if (!e.IsRepeat) SearchDialogue();
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (e.Key == Key.F)
            {
                QueryBox.Focus();
                QueryBox.SelectAll();
                e.Handled = true;
            }
            if (e.Key == Key.O)
            {
                ChooseFiles();
                e.Handled = true;
            }
            if (e.Key == Key.I)
            {
                StoreSettings();
                e.Handled = true;
            }
            if (e.Key == Key.L)
            {
                ChooseFolder();
                e.Handled = true;
            }
        }
        else if (e.Key == Key.Escape)
        {
            if (filters.Visibility == Visibility.Visible)
                ToggleFilter();
            else if (browse != "")
                Navigate(Section.All);
            else
                ClearFilters();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && Keyboard.FocusedElement is TextBox)
        {
            searchDelay.Stop();
            Refresh();
            e.Handled = true;
        }
        else if (e.Key == Key.F1)
        {
            Help();
            e.Handled = true;
        }
        else if (e.Key == Key.F5)
        {
            Rescan();
            e.Handled = true;
        }
        else if (e.Key == Key.PageDown && page + 1 < PageCount && Scroller.VerticalOffset >= Scroller.ScrollableHeight - 1)
        {
            Turn(1);
            e.Handled = true;
        }
        else if (e.Key == Key.PageUp && page > 0 && Scroller.VerticalOffset < 1)
        {
            Turn(-1);
            e.Handled = true;
        }
    }
    void RequestSearch()
    {
        clear.ShowIf(QueryBox.Text != "");
        searchDelay.Stop();
        searchDelay.Start();
    }
    internal void ClearFilters()
    {
        suppress = true;
        if (activeSmart != null || shelfId != "") Sort.SelectedIndex = Pref.Sort;
        shelfId = "";
        advanced = AdvancedRules.Empty;
        sceneCriteria = new();
        tagSources = null;
        savedTerms = null;
        activeSmart = null;
        healthFilter = null;
        QueryBox.Clear();
        ActorBox.Clear();
        TagBox.Clear();
        MinBox.Clear();
        MaxBox.Clear();
        RatingBox.SelectedIndex = 0;
        WorkBox.SelectedIndex = 0;
        personKey = actorChoice = tagChoice = folderChoice = "";
        suppress = false;
        searchDelay.Stop();
        Refresh();
    }
    internal void Navigate(Section section)
    {
        browse = "";
        Scope = section;
        filters.ShowIf(false);
        ClearFilters();
    }
    internal void Browse(string section)
    {
        browse = section;
        if (section == "폴더") pinnedOnly = false;
        Scope = Section.All;
        filters.ShowIf(false);
        ClearFilters();
    }
    internal void ChooseIndex(string type, string entry)
    {
        bool tagIndex = browse == "태그";
        Scope = Section.All;
        browse = "";
        suppress = true;
        QueryBox.Clear();
        suppress = false;
        if (type == "배우")
        {
            personKey = "";
            actorChoice = entry;
        }
        if (type == "태그")
        {
            tagChoice = entry;
            tagSources = Db.TagKeys(entry, visibleOnly: tagIndex);
        }
        if (type == "폴더")
        {
            folderChoice = entry;
            advanced = advanced with { DirectOnly = !Pref.IncludeSubfolders };
        }
        if (type == "제작사") advanced = advanced with { Studios = entry, ExactStudio = true };
        if (type == "출시 연도") advanced = advanced with { From = entry, To = entry };
        if (type == "화질") advanced = advanced with { Quality = entry };
        Refresh();
    }
    internal void Turn(int change)
    {
        if (page + change < 0 || page + change >= PageCount)
            return;
        scrollRevision++;
        page += change;
        if (browse == "배우")
            ShowPeoplePage();
        else if (browse != "") ShowIndexPage();
        else
            ShowPage();
    }
    public void Toast(string message)
    {
        if (closing)
            return;
        bannerText.Text = message;
        banner.ShowIf(true);
        noticeDelay.Stop();
        noticeDelay.Start();
    }
    void UpdateJob()
    {
        if (closing)
            return;
        UpdateQueueLink();
        bool active = importing != null || Jobs.Busy || CatalogJobs.Busy;
        notice.ShowIf(!active);
        jobInfo.ShowIf(active);
        stop.ShowIf(active);
        if (Jobs.Busy && importing == null)
            jobInfo.Text = Jobs.Held ? "자막 작업 일시정지   ·   작업 목록에서 계속할 수 있습니다." : Jobs.Label;
        else if (CatalogJobs.Busy && importing == null)
            jobInfo.Text = CatalogJobs.Status;
        stop.ToolTip = importing != null ? "스캔 중지" : Jobs.InBatch ? "일괄 자막 작업 중지" : Jobs.Busy ? "자막 작업 중지" : "작품 조회 중지";
    }
    void CancelTask()
    {
        if (importing != null)
            importing.Cancel();
        else if (Jobs.InBatch)
            StopBatch(this);
        else if (Jobs.Busy)
            Jobs.Cancel();
        else
            CatalogJobs.Cancel();
    }
}


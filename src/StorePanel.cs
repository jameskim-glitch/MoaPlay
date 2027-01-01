using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using static MoaPlay.Ui;

namespace MoaPlay;

public partial class Shell
{
    readonly DispatcherTimer storeRefresh = new() { Interval = TimeSpan.FromMilliseconds(1550) };
    readonly TextBlock storeMode = Txt("", 11.5, Green, true);
    Button? storeButton;
    void BuildStoreButton(StackPanel foot)
    {
        var content = GridOf("24 * a");
        content.Put(Ui.Icon("download", 17, Green).At(HorizontalAlignment.Left));
        content.Put(Txt("FANZA 조회", 14, Soft, true), 1);
        content.Put(storeMode, 2);
        storeButton = foot.Put(Btn(content, StoreSettings, "ghost", null, 39));
        storeButton.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        storeButton.Padding = new(12, 0, 10, 0);
        storeButton.Hint("FANZA / DMM 작품 정보 조회 및 자동 설정   Ctrl+I");
        System.Windows.Automation.AutomationProperties.SetName(storeButton, "FANZA 조회");
        UpdateStoreButton();
    }
    void UpdateStoreButton()
    {
        if (storeButton == null)
            return;
        storeMode.Text = CatalogJobs.Busy ? "진행 중" : Pref.AutoCatalog ? "자동" : "수동";
        storeMode.Foreground = Paint(Pref.AutoCatalog || CatalogJobs.Busy ? Green : Dim);
        storeButton.Background = Paint(CatalogJobs.Busy ? Deep : "Transparent");
    }
    void SetupStore()
    {
        storeRefresh.Tick += (_, _) =>
        {
            if (!closing && IsEnabled && Tiles.Children.OfType<VideoTile>().Any(t => t.Previewing))
                return;
            storeRefresh.Stop();
            if (IsEnabled && !closing)
                Refresh(false);
        };
        CatalogJobs.Changed += () => { if (!closing) { UpdateJob(); UpdateStoreButton(); } };
        CatalogJobs.RecordChanged += m =>
        {
            if (closing || !IsEnabled || storeRefresh.IsEnabled)
                return;
            if (browse != "" || Tiles.Children.OfType<VideoTile>().Any(t => t.Movie == m) ||
                Tiles.Children.OfType<BookmarkTile>().Any(t => t.Entry.Movie == m) || QueryBox.Text != "" ||
                ActorBox.Text != "" || TagBox.Text != "" || tagChoice != "" || personKey != "" ||
                WorkBox.SelectedIndex > 0 || Sort.SelectedIndex == (int)Order.Title)
                storeRefresh.Start();
        };
        CatalogJobs.Finished += s =>
        {
            if (closing)
                return;
            storeRefresh.Stop();
            UpdateJob();
            UpdateStoreButton();
            if (IsEnabled)
            {
                if (Tiles.Children.OfType<VideoTile>().Any(t => t.Previewing))
                    storeRefresh.Start();
                else
                    Refresh(false);
                Toast(s);
            }
        };
    }
    internal void StoreSettings() => StoreSettings(0);
    void StoreSettings(int initialRange)
    {
        if (importing != null)
        {
            Toast("스캔이 끝난 후에 열어 주세요.");
            return;
        }
        var panel = BuildStorePanel(initialRange);
        panel.ShowForm();
        UpdateStoreButton();
        Refresh(false);
    }
    internal static bool NeedsRecovery(Movie m) => !m.HasMatch || m.MatchNote != "" || m.Online?.JacketOnly == true;
    internal Sheet BuildStorePanel(int initialRange = 0)
    {
        var sheet = new Sheet(this, "FANZA / DMM 작품 정보", 628);
        var jobs = CatalogJobs;
        var stats = sheet.Body.Put(GridOf("* * 1.22* 1.14*").Space(0, 3));
        TextBlock Metric(string label, int col)
        {
            var v = Txt("0", 22, col == 1 ? Green : White, true);
            stats.Put(Box(Col(Txt(label, 12.5, Soft).Space(0, 0, 0, 4), v), Card, 9, Line, 14).Space(col == 0 ? 0 : 5, 0, col == 3 ? 0 : 5), col);
            return v;
        }
        var total = Metric("전체 영상", 0);
        var stored = Metric("정보 저장됨", 1);
        var possible = Metric("미조회 · 품번 확인", 2);
        var pendingGenres = Metric("장르 보완 대상", 3);
        var all = Db.Items.ToArray();
        var current = browse == "" ? VisibleItems.ToArray() : all;
        var identified = all.Select(m => (Movie: m, Id: ProductIds.For(m))).Where(x => x.Id != null).ToDictionary(x => x.Movie.Key, x => x.Id!);
        total.Text = all.Length.ToString("N0") + "편";
        bool Recognized(Movie m) => identified.TryGetValue(m.Key, out var n) && (m.CodeFixed || n.Auto);
        void Metrics()
        {
            pendingGenres.Text = all.Count(m => m.NeedsGenres).ToString("N0") + "편";
            stored.Text = all.Count(m => m.HasMatch).ToString("N0") + "편";
            possible.Text = all.Count(m => !m.HasMatch && Recognized(m)).ToString("N0") + "편";
        }
        Metrics();
        var headSettings = sheet.Body.Put(GridOf("* a a").Space(0, 17));
        headSettings.Put(Txt("자동 설정", 14, Green, true));
        var clearReleases = headSettings.Put(Btn("출연작 캐시 비우기", null, "ghost", null, 30).Space(0, 0, 8), 1);
        clearReleases.FontSize = 12.5;
        clearReleases.Padding = new(10, 2, 10, 2);
        clearReleases.Hint("조회한 출연작 목록과 임시 표지 및 번역만 지우기");
        clearReleases.Click += async (_, _) =>
        {
            if (watchRefresh != null) { sheet.Warn("관심 배우·찜에서 신작 조회를 중지한 뒤 다시 시도하세요."); return; }
            if (!File.Exists(FilmCache.PathName) && Db.Digests().Length == 0)
            {
                clearReleases.Content = "저장된 캐시 없음";
                return;
            }
            if (!Sheet.Confirm(sheet, "출연작 캐시 비우기", "배우별 출연작 목록, 신작 확인 기록, 임시 표지와 번역을 지웁니다. 관심 배우와 찜한 작품은 유지됩니다. 보관함의 영상 정보와 표지, 배우 프로필은 유지됩니다. 다음에 열 때 목록을 다시 받습니다.", "비우기"))
                return;
            clearReleases.IsEnabled = false;
            try
            {
                var store = new FilmCache();
                await Task.Run(store.Clear);
                Db.DeleteLocal("actor-releases");
                WatchBadge();
                clearReleases.Content = "캐시를 비웠습니다";
            }
            catch (Exception ex) { Paths.Log("film-clear", ex); sheet.Warn("출연작 캐시를 지우지 못했습니다. 다시 시도하세요."); clearReleases.IsEnabled = true; }
        };
        var words = headSettings.Put(Btn("가림말 사전", null, "active", null, 30), 2);
        var automatic = sheet.Body.Put(Check("폴더나 파일을 추가하면 새 영상의 작품 정보 자동 조회", Pref.AutoCatalog).Space(0, 14));
        var translate = sheet.Body.Put(Check("제목과 소개를 이 PC에서 한국어로 번역", Pref.LocalizeCatalog).Space(0, 14));
        var genres = sheet.Body.Put(Check("FANZA 장르를 한국어 태그로 자동 등록", Pref.GenreTags).Space(0, 14));
        genres.Hint("제목·소개 번역과 별도로 동작합니다. 꺼도 이미 저장한 장르 태그는 유지됩니다.");
        var photos = sheet.Body.Put(Check("제공되는 배우 사진 받기 및 표시", Pref.CatalogPhotos).Space(0, 14));
        var profiles = sheet.Body.Put(Check("자동 조회가 켜져 있으면 프로필을 열 때 누락된 배우 정보 받기", Pref.AutoProfiles).Space(0, 14));
        var note = sheet.Body.Put(Txt("작품은 상품 번호로, 배우 프로필은 배우 번호로 FANZA에서 조회합니다. 영상, 경로, 직접 입력한 이름과 시청 기록은 보내지 않습니다.", 13, Soft, false, true).Space(0, 12));
        note.LineHeight = 20;
        sheet.Body.Put(Rule().Space(0, 18, 0, 16));
        sheet.Body.Put(Txt("기존 영상 일괄 조회", 14, Green, true));
        var opts = sheet.Body.Put(GridOf("* 1.14*").Space(0, 12));
        var scope = Combo(browse == "" ? ["현재 검색 결과", "라이브러리 전체"] : ["라이브러리 전체"]);
        if (browse != "")
            scope.Hint("배우나 폴더를 먼저 선택하면 해당 영상만 조회할 수 있습니다.");
        var kind = Combo(["미조회만", "누락된 정보 보완", "실패한 영상 다시 시도", "모두 새로 조회", "장르 태그만 보완", "가림말 다시 번역", "미조회·실패·표지만 다시 찾기"], initialRange);
        opts.Put(Field("대상", scope).Space(0, 0, 6));
        opts.Put(Field("조회 범위", kind).Space(6), 1);
        var genreHint = sheet.Body.Put(Txt("저장한 작품 중 장르가 없거나 번역이 덜 된 영상만 처리합니다. 기존 표지와 소개는 그대로 둡니다.", 12.5, Green, false, true).Space(0, 10));
        var extra = sheet.Body.Put(Check("자동 분류하지 못한 품번 후보도 포함", false).Space(0, 12));
        var extraCodes = sheet.Body.Put(Txt("", 12.5, Amber, false, true).Space(0, 8));
        var targets = sheet.Body.Put(Txt("", 13.5, White, true, true).Space(0, 12));
        var ids = sheet.Body.Put(Txt("", 12.5, Dim, false, true).Space(0, 7));
        var meter = sheet.Body.Put(new ProgressBar { Height = 5, Minimum = 0, Maximum = 100, IsIndeterminate = false, Foreground = Paint(Green), Background = Paint(Line), BorderThickness = new(0) }.Space(0, 17));
        var progress = sheet.Body.Put(Txt("", 13.5, Green, true, true).Space(0, 10));
        var issues = sheet.Body.Put(Txt("", 12.5, Amber, false, true).Space(0, 8));
        Movie[] selection = [];
        void Save()
        {
            Pref.AutoProfiles = profiles.IsChecked == true;
            Pref.AutoCatalog = automatic.IsChecked == true;
            Pref.LocalizeCatalog = translate.IsChecked == true;
            Pref.CatalogPhotos = photos.IsChecked == true;
            Pref.GenreTags = genres.IsChecked == true;
            Db.SaveSettings();
            UpdateStoreButton();
        }
        var cancel = sheet.Option("조회 중지", jobs.Cancel, false, "danger");
        sheet.Option("닫기");
        sheet.Option("설정 저장", () => { Save(); sheet.Finish(); });
        var go = sheet.Option("조회 시작", () =>
        {
            if (jobs.Busy || selection.Length == 0)
                return;
            if (kind.SelectedIndex == 3 && !Sheet.Confirm(sheet, "작품 정보 다시 조회", $"선택한 영상 {selection.Length:N0}편의 정보를 새로 받습니다. 직접 입력한 정보와 원본 파일은 유지합니다.", "조회 시작"))
                return;
            if (kind.SelectedIndex == 5 && !Sheet.Confirm(sheet, "가림말 다시 번역", $"선택한 영상 {selection.Length:N0}편 중 원문에 가림말이 있거나 한국어 번역에 ●가 있는 제목과 소개만 이 PC에서 다시 번역합니다. 성공한 항목의 자동 번역만 교체합니다. 직접 적은 내용과 원문은 유지합니다.", "다시 번역"))
                return;
            Save();
            jobs.Submit(selection, kind.SelectedIndex is 2 or 3 or 6, extra.IsChecked == true, Pref.LocalizeCatalog, genreOnly: kind.SelectedIndex == 4, repair: kind.SelectedIndex == 5);
            sheet.Finish();
        }, true);
        void Choices()
        {
            var input = scope.SelectedIndex == 0 ? current : all;
            bool repair = kind.SelectedIndex == 5;
            bool only = kind.SelectedIndex == 4 || repair;
            genreHint.Text = repair ? "원문에서 가림말을 찾았거나 한국어 번역에 ●가 남은 제목과 소개를 저장된 일본어 원문으로 다시 번역합니다. FANZA에 접속하지 않습니다." : "저장한 작품 중 장르가 없거나 번역이 덜 된 영상만 처리합니다. 기존 표지와 소개는 그대로 둡니다.";
            go.Content = repair ? "다시 번역" : "조회 시작";
            if (kind.SelectedIndex == 6)
                genreHint.Text = "품번이 확인된 미조회 영상, 이전 조회가 실패한 영상, 공식 표지만 받은 영상을 다시 찾습니다. 직접 쓴 정보는 유지합니다.";
            genreHint.ShowIf(only || kind.SelectedIndex == 6);
            bool Need(Movie m) => kind.SelectedIndex switch
            {
                0 => !m.HasMatch,
                1 => CatalogTasks.Incomplete(m, translate.IsChecked == true, photos.IsChecked == true, genres.IsChecked == true),
                4 => m.NeedsGenres,
                5 => m.CanRepair,
                2 => m.MatchNote != "",
                6 => NeedsRecovery(m),
                _ => true
            };
            var options = input.Where(m => (only || identified.ContainsKey(m.Key)) && Need(m)).ToArray();
            var unknown = options.Where(m => !only && !Recognized(m)).Select(m => identified[m.Key].Text).Distinct().ToArray();
            extra.ShowIf(unknown.Length > 0);
            extraCodes.ShowIf(unknown.Length > 0);
            extraCodes.Text = unknown.Length > 0 ? "후보 " + string.Join(", ", unknown.Take(6)) + (unknown.Length > 6 ? $" 외 {unknown.Length - 6:N0}개" : "") : "";
            selection = options.Where(m => only || extra.IsChecked == true || Recognized(m)).ToArray();
            var batch = only ? selection.GroupBy(m => m.Online!.ProductId).Select(g => g.First().Online!.SourceCode).ToArray() : selection.GroupBy(m => identified[m.Key].Key).Select(g => identified[g.First().Key].Text).ToArray();
            targets.Text = $"대상 {selection.Length:N0}편    ·    품번 {batch.Length:N0}개";
            ids.Text = batch.Length > 0 ? string.Join("  ·  ", batch.Take(6)) + (batch.Length > 6 ? "  …" : "") :
                input.Length == 0 ? "영상을 추가한 뒤 조회할 수 있습니다." : repair ? "저장한 제목과 소개에 다시 번역할 가림말이 없습니다." : only ? "선택한 범위에 보완할 장르가 없습니다. 처음 조회하는 영상은 ‘미조회만’을 선택하세요." : "이 범위에 조회할 영상이 없습니다. 카드의 ⓘ에서 품번을 직접 지정할 수 있습니다.";
            go.IsEnabled = selection.Length > 0 && !jobs.Busy;
        }
        void Status()
        {
            bool live = jobs.Busy;
            words.IsEnabled = !live;
            cancel.ShowIf(live);
            go.ShowIf(!live);
            meter.ShowIf(live);
            meter.Value = 100d * jobs.Done / Math.Max(1, jobs.Total);
            progress.Text = live ? jobs.Status : jobs.Summary;
            progress.ShowIf(progress.Text != "");
            issues.Text = string.Join("\n", jobs.Problems.Take(6));
            issues.ShowIf(jobs.Problems.Count > 0);
            if (!live)
            {
                Metrics();
                Choices();
            }
        }
        words.Click += (_, _) => { if (WordEditor.Create(this, sheet).ShowForm() == true) Choices(); };
        scope.SelectionChanged += (_, _) => Choices();
        kind.SelectionChanged += (_, _) => Choices();
        extra.Click += (_, _) => Choices();
        translate.Click += (_, _) => Choices();
        photos.Click += (_, _) => Choices();
        genres.Click += (_, _) => Choices();
        Choices();
        Status();
        jobs.Changed += Status;
        sheet.Closed += (_, _) => jobs.Changed -= Status;
        return sheet;
    }
    internal void ShowWork(Window owner, Movie item)
    {
        if (importing != null)
        {
            Toast("스캔이 끝난 후에 열어 주세요.");
            return;
        }
        foreach (var video in Tiles.Children.OfType<VideoTile>())
            video.StopPreview();
        var detail = new WorkDialog(this, owner, item);
        detail.Open();
        if (owner == this)
        {
            if (detail.StartFilm is Movie target)
            {
                Refresh(false);
                OpenMovie(target);
            }
            else if (!string.IsNullOrWhiteSpace(detail.Actor))
                ChooseActor(detail.Actor);
            else if (!string.IsNullOrWhiteSpace(detail.Tag))
            {
                ClearFilters();
                ChooseIndex("태그", detail.Tag);
            }
            else
                Refresh(false);
        }
    }
}

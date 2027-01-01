using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using static MoaPlay.Ui;

namespace MoaPlay;

public partial class Shell
{
    void ChooseFolder()
    {
        var dlg = new OpenFolderDialog { Title = "영상 폴더 선택", Multiselect = true };
        if (dlg.ShowDialog(this) == true)
            Add(dlg.FolderNames);
    }
    void ChooseFiles()
    {
        var dlg = new OpenFileDialog { Title = "영상 추가", Filter = "영상 파일|" + Scanner.Pattern, Multiselect = true };
        if (dlg.ShowDialog(this) == true)
            Add(dlg.FileNames);
    }
    void Rescan()
    {
        if (Db.Items.Count == 0 && Pref.Folders.Count == 0)
        {
            ChooseFolder();
            return;
        }
        var inputs = Pref.Folders.Concat(Db.Items.Where(m => !Pref.Folders.Any(p => m.FilePath.StartsWith(p.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))).Select(m => m.FilePath)).ToArray();
        Add(inputs, true);
    }
    internal async void Add(string[] paths, bool rescan = false)
    {
        if (HasPrompt || MaintenanceActive || RestartRequired) return;
        if (importing != null)
        {
            Toast("이미 영상을 확인하고 있습니다.");
            return;
        }
        if (paths.Length == 0)
            return;
        importing = new();
        var ct = importing.Token;
        UpdateJob();
        jobInfo.Text = "영상 파일을 확인하고 있습니다";
        try
        {
            var progress = new Progress<string>(s => { if (!ct.IsCancellationRequested && importing != null) jobInfo.Text = s; });
            var previous = Db.Items.Select(m => (m.Key, m.FilePath)).ToArray();
            var result = await Task.Run(() => Scanner.Collect(paths, ct, progress), ct);
            if (rescan) Db.FilterScan(result.Movies);
            await PrimeRuleHeaders(result.Movies, ct);
            var missing = rescan ? await Task.Run(() => previous.Where(x => !File.Exists(x.FilePath)).Select(x => x.Key).ToHashSet(), ct) : null;
            ct.ThrowIfCancellationRequested();
            foreach (var path in paths.Where(Directory.Exists))
            {
                string absolute = Path.GetFullPath(path);
                if (!Pref.Folders.Contains(absolute, StringComparer.OrdinalIgnoreCase))
                    Pref.Folders.Add(absolute);
            }
            Db.SaveSettings();
            if (Pref.FolderTag)
                foreach (var v in result.Movies)
                {
                    string folder = Path.GetFileName(Path.GetDirectoryName(v.FilePath)) ?? "";
                    if (folder != "" && !v.Tags.Contains(folder, StringComparer.OrdinalIgnoreCase))
                        v.Tags = [.. v.Tags, folder];
                }
            int firstNew = Db.Items.Count;
            var changes = Db.ChangedFiles(result.Movies);
            if (changes.Count > 0)
            {
                var pathsToReview = changes.Select(x => x.Candidate.FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
                result.Movies.RemoveAll(x => pathsToReview.Contains(x.FilePath));
                var choices = ChooseChanges(changes);
                ct.ThrowIfCancellationRequested();
                Db.ResolveFiles(choices);
            }
            var stats = Db.Import(result.Movies);
            stats.Added = Db.Items.Count - firstNew;
            PlayerWindow?.RebindAfterScan();
            if (Pref.AutoCatalog && stats.Added > 0)
                CatalogJobs.Submit(Db.Items.Skip(firstNew), translate: Pref.LocalizeCatalog);
            if (missing != null)
            {
                foreach (var m in Db.Items)
                {
                    bool lost = m.NeedsFileCheck || m.DetachedFrom != null || missing.Contains(m.Key);
                    if (lost != m.Unavailable)
                    {
                        m.Unavailable = lost;
                        Db.Save(m);
                    }
                }
            }
            if (!rescan)
                Navigate(Section.All);
            else
                Refresh(false);
            if (changes.Count > 0)
                Toast($"파일 변경 확인 {changes.Count:N0}편   ·   새 영상 {stats.Added:N0}편   ·   보류 {Db.Items.Count(x => x.NeedsFileCheck):N0}편");
            else if (result.Movies.Count == 0)
                Toast(rescan ? "읽을 수 있는 영상이 없습니다. 폴더 위치를 확인하세요." : "추가할 영상 파일이 없습니다. 폴더와 파일 형식을 확인하세요.");
            else
                Toast($"새 영상 {stats.Added:N0}개   ·   기존 {stats.Existing:N0}개" + (result.Skipped > 0 ? $"   ·   건너뜀 {result.Skipped:N0}개" : "") + (missing?.Count > 0 ? $"   ·   연결 끊김 {missing.Count:N0}개" : ""));
        }
        catch (OperationCanceledException) { Toast("스캔을 중지했습니다."); }
        catch (Exception ex) { Paths.Log("scan", ex); if (!closing) Sheet.Info(this, "영상을 추가하지 못했습니다", ex.Message); }
        finally { importing?.Dispose(); importing = null; UpdateJob(); }
    }
    internal void Edit(Movie m)
    {
        if (Editing.Metadata(this, Db, m))
            Refresh(false);
    }
    bool Connect(Movie movie)
    {
        if (ProtectedMovie(movie)) return false;
        var file = new OpenFileDialog { Title = "이 영상의 새 위치 선택", Filter = "영상 파일|" + Scanner.Pattern };
        if (file.ShowDialog(this) != true)
            return false;
        try
        {
            var info = new FileInfo(file.FileName);
            var sample = MediaIdentity.Sample(info.FullName, info.Length, info.LastWriteTimeUtc.Ticks);
            if (sample == null) { Sheet.Info(this, "영상 연결", "파일을 읽을 수 없습니다. 복사를 마친 뒤 다시 시도하세요."); return false; }
            if ((movie.Size > 0 && movie.Size != info.Length || movie.FileSample != null && sample != movie.FileSample) &&
                !Sheet.Confirm(this, "기존 영상과 크기 또는 내용이 다릅니다", "현재 배우와 태그, 별점, 재생 기록을 선택한 영상에 연결할까요?\n\n" + file.FileName, "연결"))
                return false;
            Db.Reconnect(movie, file.FileName, sample);
            Refresh(false);
            return true;
        }
        catch (Exception ex) { Sheet.Info(this, "영상 연결", ex.Message); return false; }
    }
    internal void OpenMovie(Movie movie, bool captions = false, double? start = null, bool scenes = false, SceneMark? bookmark = null,
        ListPlayback? playlist = null, PlayerTransfer? transfer = null)
    {
        if (closing || HasPrompt || MaintenanceActive || RestartRequired || PendingInstall != null || switchingPlayer) return;
        if (!ReferenceEquals(Db.FindMovie(movie.Key), movie))
        {
            Refresh(false);
            Toast("목록이 변경됐습니다. 영상을 다시 선택하세요.");
            return;
        }
        if (bookmark != null && (!ReferenceEquals(Db.FindMovie(movie.Key), movie) || !movie.Scenes.Contains(bookmark)))
        {
            Refresh(false);
            Toast("북마크가 변경되어 목록을 새로 고쳤습니다.");
            return;
        }
        if (importing != null)
        {
            Toast("스캔이 끝나면 재생할 수 있습니다.");
            return;
        }
        if (movie.NeedsFileCheck || movie.DetachedFrom == null && MediaIdentity.Replaced(movie, false, out _))
        {
            if (!movie.NeedsFileCheck)
            {
                movie.NeedsFileCheck = movie.Unavailable = true;
                Db.Save(movie);
                FileStateChanged();
            }
            if (playlist == null) CheckReplacement(movie);
            else Toast("영상 파일이 바뀌었습니다. 연결 끊긴 영상에서 교체 여부를 확인하세요.");
            return;
        }
        if (movie.DetachedFrom != null || !File.Exists(movie.FilePath))
        {
            movie.Unavailable = true;
            Db.Save(movie);
            if (!Sheet.Confirm(this, "영상의 위치가 바뀌었나요?", "이 경로에서 영상을 찾을 수 없습니다.\n\n" + movie.LastPath + "\n\n새 위치를 지정하면 현재 정보가 유지됩니다.", "다시 연결") || !Connect(movie))
            {
                Refresh(false);
                return;
            }
        }
        if (movie.Unavailable)
        {
            movie.Unavailable = false;
            Db.Save(movie);
            FileStateChanged();
        }
        foreach (var t in Tiles.Children.OfType<VideoTile>())
            t.StopPreview();
        foreach (var t in Tiles.Children.OfType<BookmarkTile>())
            t.Frame.CancelPending();
        ShowPlayback(movie, captions, start, scenes, bookmark, playlist, transfer);
    }
    internal void More(Movie movie)
    {
        var w = new Sheet(this, "영상 메뉴", 440);
        w.Body.Put(Txt(movie.DisplayTitle, 16, White, true, true).Space(0, 0, 0, 6));
        w.Body.Put(Txt(movie.LastPath, 12, Dim, false, true).Space(0, 0, 0, 14));
        Action? selected = null;
        void LineButton(string icon, string label, Action callback, string style = "ghost")
        {
            var btn = w.Body.Put(ActionBtn(icon, label, () => { selected = callback; w.Finish(); }, style, 40));
            btn.HorizontalContentAlignment = HorizontalAlignment.Left;
        }
        if (movie.NeedsFileCheck)
            LineButton("alert", "교체된 파일 확인", () => CheckReplacement(movie), "active");
        if (movie.DetachedFrom != null)
            w.Body.Put(Txt("다른 영상으로 교체된 위치입니다. 원본이 있는 폴더에서 이동 파일 복구를 사용하세요.", 13, Amber, false, true));
        if (!movie.Unavailable)
        {
            if (movie.HasPosition)
                LineButton("clock", Times.Clock(movie.Resume) + (movie.InProgress ? "부터 이어보기" : "부터 재생  ·  마지막 위치"), () => OpenMovie(movie, false, movie.Resume));
            LineButton("play", "처음부터 재생", () => OpenMovie(movie, false, 0));
            if (PlayerWindow is { IsSceneSession: false } playing && playing.Movie.Key != movie.Key)
                LineButton("playlist", "재생 중인 영상 바로 다음에 추가", () =>
                {
                    if (PlayerWindow != playing || playing.HasPrompt) { Toast("재생 창을 확인하세요."); return; }
                    playing.InsertNext([new ShelfItem(movie.Key)]);
                    Toast("재생 대기열에 추가했습니다.");
                }, "active");
            LineButton("bookmark", $"북마크와 챕터   ·   북마크 {movie.Scenes.Length}개", () => OpenMovie(movie, scenes: true));
            LineButton("cc", "자막 만들기 및 편집", () => OpenMovie(movie, true));
        }
        if (movie.InProgress)
            LineButton("clock", movie.HiddenFromWatching ? "이어보기에 다시 표시" : "이어보기에서만 제거",
                () => ChangeOneHistory(movie, movie.HiddenFromWatching ? WatchChange.Show : WatchChange.Hide));
        if (movie.CanChangeHistory(WatchChange.Finish))
            LineButton("check", "시청 완료로 표시", () => ChangeOneHistory(movie, WatchChange.Finish));
        if (movie.CanChangeHistory(WatchChange.Unseen))
            LineButton("new", "안 본 영상으로 표시  ·  이어볼 위치 초기화", () => ChangeOneHistory(movie, WatchChange.Unseen));
        if (movie.HasHistory)
            LineButton("history", "시청 기록 삭제", () => ChangeOneHistory(movie, WatchChange.Clear));
        LineButton("copies", Db.GroupFor(movie.Key) == null ? "다른 영상과 묶기" : "작품 묶음 · 버전 및 순서", () => GroupForMovie(movie));
        LineButton("plus", "내 컬렉션에 담기", () => ChooseShelf(false, [new ShelfItem(movie.Key)]));
        LineButton("info", "작품 정보 · FANZA 조회", () => ShowWork(this, movie));
        LineButton("edit", "영상 정보 편집", () => Edit(movie));
        LineButton("heart", movie.Favorite ? "즐겨찾기 해제" : "즐겨찾기 추가", () => { ToggleFavorite(movie); Refresh(false); });
        if (File.Exists(movie.FilePath))
            LineButton("folder", "파일 위치 열기", () => Reveal(movie.FilePath));
        LineButton("refresh", "다른 위치로 연결", () => { if (Jobs.Applies(movie)) Toast("자막 작업을 먼저 마쳐 주세요."); else Connect(movie); });
        w.Body.Put(Rule().Space(4, 8, 4, 8));
        LineButton("trash", "목록에서 제외", () =>
        {
            if (ProtectedMovie(movie)) return;
            if (!Sheet.Confirm(this, "목록에서 제외", "이 영상의 목록 정보와 재생 기록을 지울까요? 원본 영상과 자막 파일은 보존됩니다. 등록 폴더를 다시 스캔하면 빈 정보로 추가될 수 있습니다.", "제외", true))
                return;
            Db.Remove(movie);
            Refresh(false);
        }, "danger");
        if (w.ShowForm() == true)
            selected?.Invoke();
    }
    void Help()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "사용법.html");
        try
        {
            if (!File.Exists(path))
                throw new FileNotFoundException("프로그램 폴더에서 사용법.html을 찾지 못했습니다.");
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) { Sheet.Info(this, "사용 안내", ex.Message); }
    }
    internal void Settings()
    {
        var w = new Sheet(this, "설정 및 백업", 568);
        UpdateSettingsRow(w);
        var models = w.Body.Put(GridOf("* a a a").Space(0, 0, 0, 16));
        models.Put(Col(Txt("자동 자막과 번역", 15, White, true),
            Txt("번역 표현과 모델 선택", 13, Soft).Space(0, 5)));
        models.Put(Btn("번역 사전", () => new TermEditor(w, Db).View.ShowForm()).Space(0, 0, 7), 1);
        models.Put(Btn("예문 비교", () => TranslationCompare.Sample(w, Db)).Space(0, 0, 7), 2);
        models.Put(ActionBtn("cc", "자막 모델 관리", () => CaptionModelDialog.Show(w), "active"), 3);
        w.Body.Put(Btn("번역 선호 설정 · 모델별 채택률", () => TranslationPreferences.Show(w, Db), "chip", null, 34).Space(0, 0, 0, 14));
        w.Body.Put(Rule().Space(0, 0, 0, 16));
        var manage = w.Body.Put(GridOf("* a").Space(0, 0, 0, 15));
        manage.Put(Col(Txt("개인정보 및 데이터 관리", 15, White, true),
            Txt("시청 기록, 이미지, 백업 정리와 전체 초기화", 13, Soft).Space(0, 5)));
        manage.Put(ActionBtn("settings", "데이터 관리", () => ManageData(w), "active"), 1);
        w.Body.Put(Rule().Space(0, 0, 0, 16));
        w.Body.Put(Txt("재생 및 목록", 14, Green, true));
        var preview = w.Body.Put(Check("표지에 마우스를 올리면 무음 미리보기", Pref.Preview).Space(0, 16));
        var timelinePreview = w.Body.Put(Check("재생바 위에서 장면 미리보기", Pref.TimelinePreview ?? Pref.Preview).Space(0, 15));
        var normalize = w.Body.Put(Check("음량 자동 평준화로 영상마다 다른 소리 크기 완화", Pref.NormalizeVolume).Space(0, 15));
        var resume = w.Body.Put(Check("마지막 위치에서 이어보기", Pref.Resume).Space(0, 15));
        var remember = w.Body.Put(Check("마지막 재생 환경 기억하기", Pref.RememberPlayer).Space(0, 15));
        var rememberQueue = w.Body.Put(Check("지난 재생 대기열과 위치 기억하기", Db.RememberQueue).Space(0, 12));
        w.Body.Put(Txt("이 PC에만 저장합니다. 재생 창을 닫으면 상단에 ‘대기열 이어보기’가 표시됩니다. 해제하면 저장한 대기열을 지웁니다.", 12.5, Dim, false, true).Space(24, 5));
        w.Body.Put(Txt("창 위치와 크기, 작은 화면·전체 화면, 배속, 확대 위치, 선택한 음성을 이 PC에 기억합니다. 연속 재생 중에는 항상 유지됩니다.", 12.5, Dim, false, true).Space(0, 6));
        int[] thresholds = [100, 98, 95, 90];
        var finishPercent = Combo(["영상 끝까지 재생", "98% 이상", "95% 이상", "90% 이상"], Math.Max(0, Array.IndexOf(thresholds, Pref.FinishPercent)));
        w.Body.Put(Field("시청 완료 기준", finishPercent).Space(0, 13));
        w.Body.Put(Txt("끝부분에서 닫은 위치는 영상 메뉴에서 다시 선택할 수 있습니다.", 12.5, Dim, false, true).Space(0, 6));
        var folderTag = w.Body.Put(Check("새 영상에 바로 위 폴더 이름을 태그로 추가", Pref.FolderTag).Space(0, 15));
        var cpu = w.Body.Put(Check("자막 생성과 작품 정보 번역에 CPU만 사용", Pref.Cpu).Space(0, 15));
        var cardSize = Combo(["작게", "보통", "크게"], Pref.GridSize);
        var pageSize = Combo(["24개", "48개", "72개", "96개"], Pref.PageSize / 24 - 1);
        var opts = w.Body.Put(GridOf("* *").Space(0, 21));
        opts.Put(Field("카드 크기", cardSize).Space(0, 0, 6));
        opts.Put(Field("페이지당 항목", pageSize).Space(6), 1);
        w.Body.Put(Rule().Space(0, 21, 0, 17));
        var foldersTitle = w.Body.Put(GridOf("* a"));
        foldersTitle.Put(Txt("등록 폴더", 14, Green, true));
        foldersTitle.Put(Btn("폴더 변경 자동 감지", () => FolderOptions(w), "active", null, 33), 1);
        var folders = Pref.Folders.ToList();
        var rows = w.Body.Put(Col().Space(0, 9));
        void Redraw()
        {
            rows.Children.Clear();
            if (folders.Count == 0)
                rows.Put(Txt("등록한 폴더가 없습니다.", 13, Dim));
            foreach (var path in folders.ToArray())
            {
                var line = rows.Put(GridOf("* a"));
                line.Put(Txt(path, 13, Soft).Hint(path));
                line.Put(IconBtn("x", "다시 스캔할 폴더에서 제외", () => { folders.Remove(path); Redraw(); }, 30), 1);
            }
        }
        Redraw();
        w.Body.Put(Txt("폴더를 제외해도 기존 목록과 파일은 유지됩니다.", 12, Dim, true, true).Space(0, 7));
        w.Body.Put(Rule().Space(0, 21, 0, 17));
        w.Body.Put(Txt("작품 정보   ·   FANZA / DMM", 14, Green, true));
        var automatic = w.Body.Put(Check("새 영상의 품번으로 표지·배우·소개 자동 조회", Pref.AutoCatalog).Space(0, 14));
        var translate = w.Body.Put(Check("내 PC에서 제목과 소개를 한국어로 번역", Pref.LocalizeCatalog).Space(0, 14));
        var genres = w.Body.Put(Check("FANZA 장르를 한국어 태그로 자동 등록", Pref.GenreTags).Space(0, 14));
        var photos = w.Body.Put(Check("제공되는 배우 사진 받기 및 표시", Pref.CatalogPhotos).Space(0, 14));
        var profiles = w.Body.Put(Check("자동 조회가 켜져 있으면 프로필을 열 때 누락된 배우 정보 받기", Pref.AutoProfiles).Space(0, 14));
        w.Body.Put(Txt("작품은 상품 번호로, 프로필은 배우 번호로 FANZA에서 조회합니다. 파일명·경로, 영상과 직접 입력한 이름은 보내지 않습니다.", 13, Soft, false, true).Space(0, 10));
        w.Body.Put(Rule().Space(0, 21, 0, 17));
        w.Body.Put(ActionBtn("history", "최근 변경 내역과 실행 취소", () => ShowChanges(w), "active", 36).Space(0, 0, 0, 14));
        var backupRow = w.Body.Put(GridOf("* a a"));
        backupRow.Put(Txt("백업 및 복원", 14, Green, true));
        backupRow.Put(Btn("백업 비교·선택 복원", () => ChooseRestore(w), "active", null, 32).Space(0, 0, 6), 1);
        backupRow.Put(Btn("자동 백업 설정", () => AutomaticBackupOptions(w), "active", null, 32), 2);
        w.Body.Put(Txt("백업에 작품 정보, 북마크와 구간, 배우 프로필과 활동명 연결, 이미지와 앱에서 만든 자막을 포함합니다. 영상 원본과 외부 파일은 직접 보관하세요.", 13, Soft, false, true).Space(0, 10));
        w.Body.Put(Row(ActionBtn("download", "백업 저장", () => SaveBackup(w)).Space(0, 0, 6), ActionBtn("refresh", "백업 복원", () => RestoreBackup(w)).Space(0, 0, 6), ActionBtn("folder", "데이터 폴더", () => Reveal(Paths.Root))).Space(0, 13));
        var footer = w.Body.Put(GridOf("* a").Space(0, 16));
        footer.Put(Txt($"MoaPlay {UpdateFeed.Installed}   ·   Windows x64", 12, Dim));
        footer.Put(Btn("사용 안내   F1", Help, "ghost", null, 30), 1);
        w.Option("닫기");
        w.Option("설정 저장", () =>
        {
            Pref.AutoProfiles = profiles.IsChecked == true;
            Pref.CatalogPhotos = photos.IsChecked == true;
            Pref.GenreTags = genres.IsChecked == true;
            Pref.AutoCatalog = automatic.IsChecked == true;
            Pref.LocalizeCatalog = translate.IsChecked == true;
            Pref.Folders = folders;
            Db.SaveFolderPolicy(Db.LocalFolders);
            Pref.Cpu = cpu.IsChecked == true;
            Pref.Resume = resume.IsChecked == true;
            Pref.FinishPercent = thresholds[finishPercent.SelectedIndex];
            Pref.RememberPlayer = remember.IsChecked == true;
            if (Db.RememberQueue != (rememberQueue.IsChecked == true)) Db.SetQueueChoice(rememberQueue.IsChecked == true);
            if (!Pref.RememberPlayer) Db.DeleteLocal("playback-pose");
            Pref.GridSize = cardSize.SelectedIndex;
            Pref.PageSize = (pageSize.SelectedIndex + 1) * 24;
            Pref.FolderTag = folderTag.IsChecked == true;
            Pref.Preview = preview.IsChecked == true;
            Pref.TimelinePreview = timelinePreview.IsChecked == true;
            bool enabled = normalize.IsChecked == true;
            if (enabled != Pref.NormalizeVolume && PlayerWindow?.ApplyLevel(enabled) != false) Pref.NormalizeVolume = enabled;
            Db.SaveSettings();
            w.Finish();
        }, true);
        w.ShowForm();
        if (RestartRequired || PendingInstall != null)
        {
            Close();
            return;
        }
        UpdateStoreButton();
        Refresh(false);
    }
    internal void ManageData(Sheet settings)
    {
        if (!CanMaintain || MaintenanceActive)
        {
            Sheet.Info(settings, "진행 중인 작업", MaintenanceHint);
            return;
        }
        MaintenanceActive = true;
        var dialog = new DataManager(this, settings);
        try
        {
            searchDelay.Stop();
            storeRefresh.Stop();
            resizeDelay.Stop();
            tilesLife.Cancel();
            foreach (var tile in Tiles.Children.OfType<VideoTile>()) tile.StopPreview();
            foreach (var tile in Tiles.Children.OfType<BookmarkTile>()) tile.Frame.CancelPending();
            dialog.Window.ShowForm();
        }
        finally
        {
            RestartRequired = dialog.Restart;
            MaintenanceActive = false;
        }
        if (RestartRequired || dialog.LibraryCleared)
        {
            // Do not save the settings sheet's old folder list on the way out.
            settings.Close();
            previousScan = null;
            ResetCaptionSelection();
            ClearVisits();
            if (!RestartRequired)
            {
                Jobs.Clear();
                Navigate(Section.All);
            }
            return;
        }
        Refresh(false);
    }
}


using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Interop;
using System.Runtime.InteropServices;
using static MoaPlay.Ui;

namespace MoaPlay;

public partial class Viewer : FrameWindow
{
    readonly Shell shell;
    internal Library Db => shell.Db;
    CaptionTasks Jobs => shell.Jobs;
    Preferences Pref => Db.Settings;
    internal Movie Movie { get; private set; }
    internal Player? engine;
    readonly VideoHost video = new() { Focusable = false, IsHitTestVisible = false };
    readonly Grid canvas = GridOf("*", "* a");
    internal readonly Grid right = GridOf();
    readonly Grid screen = GridOf();
    readonly Border transport;
    readonly TextBlock title, position = Txt("00:00  /  00:00", 13.5, Soft, true), state = Txt("", 12.5, Green, true), playCount = Txt("", 13, Soft);
    readonly TextBlock technical = Txt("", 13, Dim);
    readonly TextBlock compactNotice = Txt("", 12.5, Green, true);
    readonly Grid playerControls = GridOf("a * a");
    double messageWidth;
    internal readonly Slider timeline = new() { IsMoveToPointEnabled = false, Minimum = 0, Maximum = 1, SmallChange = 1, LargeChange = 5, Focusable = false };
    readonly Slider volume = new() { Minimum = 0, Maximum = 100, SmallChange = 1, LargeChange = 5, Width = 86, Focusable = false };
    readonly Button play, mute, theater, ccButton, editSubs, heart;
    readonly Button level = Btn("음량 평준화", null, "ghost", null, 33);
    readonly Border statusBar;
    readonly ComboBox speeds;
    internal readonly ComboBox audioChoices = new() { Width = 128, Height = 28, MinHeight = 28, Padding = new(7, 3, 26, 3), FontSize = 12, Visibility = Visibility.Collapsed };
    readonly List<string> audioIds = [];
    readonly StackPanel ratingHolder;
    readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromMilliseconds(165) };
    readonly DispatcherTimer clickTimer = new() { Interval = TimeSpan.FromMilliseconds(225) };
    readonly Viewing view = new();
    double start;
    readonly SceneMark? initialBookmark;
    bool invalidInitialBookmark;
    readonly bool captionAtOpen, openedForScenes;
    bool initialized, seeking, finishing, closed, wasEnd, ignoreVolume;
    bool beforeMax;
    double lastSaved = -1;
    DateTime lastWrite = DateTime.UtcNow, lastMove = DateTime.UtcNow, stateEnd = DateTime.UtcNow;
    const double Jump = 5;
    internal bool TestQuiet = false;
    static readonly double[] SpeedValues = [.5, .75, 1, 1.25, 1.5, 1.75, 2, 2.5, 3, 4];
    public Viewer(Shell home, Movie movie, bool captions = false, double? from = null, bool scenes = false, SceneMark? bookmark = null) : base(movie.DisplayTitle + "  ·  모아플레이")
    {
        shell = home;
        Movie = movie;
        hadFinished = Movie.ViewingState is WatchState.Completed or WatchState.Rewatching;
        captionAtOpen = captions;
        openedForScenes = showScenesOnOpen = scenes;
        initialBookmark = bookmark;
        if (bookmark != null) countOnPlay = ShelfItem.From(movie, bookmark);
        start = bookmark?.Start ?? from ?? (Pref.Resume && movie.InProgress ? movie.Resume : 0);
        MinWidth = 900;
        MinHeight = 610;
        Width = Math.Max(1010, Math.Min(SystemParameters.WorkArea.Width - 16, home.ActualWidth));
        Height = Math.Max(640, Math.Min(SystemParameters.WorkArea.Height - 14, home.ActualHeight));
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (home.WindowState == WindowState.Normal && double.IsFinite(home.Left) && double.IsFinite(home.Top) && home.ActualWidth > 0)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = home.Left + (home.ActualWidth - Width) / 2;
            Top = home.Top + (home.ActualHeight - Height) / 2;
        }
#if AUDIT
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("MOAPLAY_TEST_ROOT")))
        {
            ShowActivated = ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -8400;
            Top = -8000;
            TestQuiet = true;
        }
#endif
        if (home.WindowState == WindowState.Maximized)
            WindowState = WindowState.Maximized;
        Caption.Height = 53;
        Caption.Background = Paint("#131720");
        var top = HeaderContent.Put(GridOf("a a * a a a a a a"));
        var back = top.Put(ActionBtn("back", "라이브러리", () => shell.BringBack(), "ghost", 36).Space(8));
        back.Hint("재생을 계속하며 라이브러리로 전환");
        back.FontSize = 13;
        top.Put(Box(null, Line, 0).Space(3, 16, 18, 16), 1).Width = 1;
        title = top.Put(Txt(movie.DisplayTitle, 15, White, true).Hint(movie.DisplayTitle).Space(0, 0, 12), 2);
        heart = top.Put(IconBtn("heart", "즐겨찾기", () => { shell.ToggleFavorite(Movie); UpdateInfo(); }), 5);
        top.Put(ActionBtn("info", "작품 정보", OpenWork, "ghost", 34).Space(0, 0, 2), 6);
        top.Put(IconBtn("edit", "영상 정보 편집", EditInfo).Space(3), 7);
        PictureControls(top);
        level.Click += (_, _) => ToggleLevel();
        level.Padding = new(9, 2, 9, 2);
        top.Put(level.Space(0, 0, 6), 3);
        top.Put(Btn("대사 검색", FindDialogue, "active", null, 33).Hint("원문과 번역 자막에서 찾기   Ctrl+F").Space(0, 0, 6), 4)
            .Padding = new(9, 2, 9, 2);
        LevelLabel();
        var layout = Stage.Put(GridOf("* a"));
        layout.Put(canvas);
        layout.Put(right, 1);
        layout.Put(queueDrawer, 1);
        queueDrawer.ShowIf(false);
        queueDrawer.IsVisibleChanged += (_, _) => FitPlayer();
        right.Background = Paint(Bar);
        right.Width = 382;
        right.ShowIf(false);
        canvas.Background = Paint("#07080B");
        canvas.Focusable = true;
        canvas.FocusVisualStyle = null;
        screen.Background = Brushes.Black;
        canvas.Put(screen);
        screen.Put(Txt("영상을 여는 중…", 15, Soft).At(HorizontalAlignment.Center));
        screen.Put(video);
        screen.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount >= 2)
            {
                clickTimer.Stop();
                ToggleFullscreen();
            }
            else
            {
                clickTimer.Stop();
                clickTimer.Start();
            }
            e.Handled = true;
        };
        clickTimer.Tick += (_, _) => { clickTimer.Stop(); TogglePlay(); };
        var tray = GridOf("*", "a a a a a").Space(16, 4, 16, 8);
        tray.Put(playlistBar.Space(0, 4), 0, 4);
        playlistBar.ShowIf(false);
        transport = canvas.Put(Box(tray, "#141921", 0), 0, 1);
        tray.Put(timeline);
        BindTimeline();
        BuildSceneTools(tray);
        var controls = tray.Put(playerControls.Space(0, 0, 0, 3), 0, 1);
        play = IconBtn("play", "재생 / 일시정지   Space", TogglePlay, 40, White, 24);
        mute = IconBtn("volume", "음소거   M", Mute, 34, White, 19);
        var previous = IconBtn("rewind", "5초 뒤로   ←", () => Step(-Jump), 33, Soft, 19);
        var next = IconBtn("forward", "5초 앞으로   →", () => Step(Jump), 33, Soft, 19);
        var timeButton = Btn(position, JumpToTime, "ghost", null, 34).Hint("시간으로 이동   Ctrl+G");
        timeButton.Padding = new(8, 0, 6, 0);
        controls.Put(Row(play, previous, next, timeButton, loopButton.Space(3)));
        controls.Put(state.At(HorizontalAlignment.Center).Space(6, 0, 6), 1);
        speeds = Combo(SpeedValues.Select(n => Media.Num(n) + "×").ToArray(), 2, 79);
        speeds.Hint("재생 속도   [ / ]");
        speeds.MinHeight = 31;
        speeds.Height = 33;
        speeds.FontSize = 13;
        speeds.Padding = new(10, 3, 24, 3);
        speeds.SelectionChanged += (_, _) => { if (speeds.SelectedIndex >= 0) engine?.Set("speed", Media.Num(SpeedValues[speeds.SelectedIndex])); };
        volume.Value = Pref.Muted ? 0 : Pref.Volume;
        volume.ValueChanged += (_, _) => { if (!ignoreVolume) ApplyVolume(volume.Value); };
        theater = IconBtn("full", "전체 화면   F", ToggleFullscreen, 35, White, 20);
        ccButton = IconBtn("cc", "자막 켜기 / 끄기   V", ToggleSubtitles, 35, White, 20);
        editSubs = ActionBtn("spark", "자막", TogglePanel, "active", 34).Hint("자막 만들기 · 번역 · 편집   C");
        editSubs.Padding = new(10, 5, 10, 5);
        controls.Put(Row(mute, volume.Space(0, 0, 9), speeds.Space(0, 0, 6), sceneButton.Space(0, 0, 3), ccButton, editSubs.Space(4, 0, 5), theater).At(HorizontalAlignment.Right), 2);
        var statistics = GridOf("* a a a a a a a");
        AddTimelineControls(statistics);
        statusBar = tray.Put(Box(statistics, "Transparent", 0).Space(2, 0, 0, 2), 0, 3);
        statistics.Put(technical);
        statistics.Put(IconBtn("grid", "장면 한눈에 보기   T", OpenOverview, 29, Soft, 16).Space(3), 5);
        statistics.Put(IconBtn("playlist", "재생 대기열   Q", ToggleQueue, 29, Soft, 16).Space(5), 4);
        compactNotice.ShowIf(false);
        statistics.Put(compactNotice);
        playerControls.SizeChanged += (_, _) => PlaceNotice();
        statistics.Put(audioChoices.Hint("재생 및 자막 인식에 사용할 음성 트랙"), 1);
        audioChoices.SelectionChanged += (_, _) =>
        {
            int i = audioChoices.SelectedIndex;
            if (i >= 0 && i < audioIds.Count && engine?.Loaded == true)
            {
                engine.Set("aid", audioIds[i]);
                if (!loadingAudio && i < tracksForPlayback.Count) wantedAudio = tracksForPlayback[i];
            }
        };
        statistics.Put(playCount.Space(9, 0, 12), 2);
        ratingHolder = statistics.Put(Row(), 3);
        UpdateInfo();
        UpdateVolume();
        BuildCaptions();
        if (captions)
            right.ShowIf(true);
        Loaded += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(StartPlayback));
        SizeChanged += (_, _) => FitPlayer();
        canvas.SizeChanged += (_, _) => FitPlayer();
        clock.Tick += (_, _) => Tick();
        PreviewKeyDown += Keys;
        PreviewMouseMove += (_, _) => ShowControls();
        Deactivated += (_, _) =>
        {
            clickTimer.Stop();
            CancelDrag();
            HideSeekPreview();
            Mouse.OverrideCursor = null;
        };
        Activated += (_, _) => { if (!closed) { ShowControls(); UpdateInfo(); } };
        Closing += (_, e) =>
        {
            if (!finishing && !GuardEditor())
            {
                e.Cancel = true;
                return;
            }
            finishing = true;
            CancelDrag();
            HideSeekPreview();
            seekLife.Cancel();
            seekLife.Dispose();
            closed = true;
            Jobs.Changed -= OnProgress;
            Jobs.Finished -= OnCompleted;
            clickTimer.Stop();
            clock.Stop();
            CheckpointQueue(true);
            SavePosition(true);
            if (Pref.RememberPlayer && initialized && !captionAtOpen && !openedForScenes)
                Db.PutLocal("playback-pose", SnapshotPlayer());
            if (engine != null)
            {
                engine.Dispose();
                engine = null;
            }
            Mouse.OverrideCursor = null;
            Db.SaveSettings();
        };
        Jobs.Changed += OnProgress;
        Jobs.Finished += OnCompleted;
        OnProgress();
    }
    void StartPlayback()
    {
        if (closed || engine != null)
            return;
        try
        {
            if (video.Handle == 0)
                throw new InvalidOperationException("영상 표시 영역이 준비되지 않았습니다.");
            engine = new Player(video.Handle, TestQuiet);
            engine.Set("volume", Media.Num(Pref.Volume));
            engine.Set("mute", Pref.Muted ? "yes" : "no");
            engine.Set("speed", Media.Num(SpeedValues[speeds.SelectedIndex]));
            if (Pref.NormalizeVolume && !engine.Normalize(true)) Tell("음량 평준화를 켤 수 없습니다.");
            Db.Local<SubtitleLook>("subtitle-style")?.Apply(engine);
            picture.Apply(engine);
            engine.Open(Movie.FilePath, start, startPaused || PrivacyScreen.Hidden || captionAtOpen || showScenesOnOpen || initialBookmark?.End != null, clipEnd);
            clock.Start();
            FitPlayer();
        }
        catch (Exception ex) { Fault(ex.Message); }
    }
    void Fault(string message)
    {
        clock.Stop();
        CancelDrag();
        HideSeekPreview();
        engine?.Dispose();
        engine = null;
        if (TestQuiet)
            throw new InvalidOperationException(message);
        Sheet.Info(this, "재생할 수 없습니다", message);
        Close();
    }
    void FitPlayer()
    {
        volume.ShowIf(canvas.ActualWidth >= 835);
        speeds.ShowIf(canvas.ActualWidth >= 690);
        SizeSceneTools(canvas.ActualWidth);
        if (canvas.ActualWidth < 470 && right.Visibility == Visibility.Visible)
            right.Width = 342;
        else if (ActualWidth > 1000)
            right.Width = 382;
    }
    void OpenWork()
    {
        if (engine != null)
            engine.Paused = true;
        shell.ShowWork(this, Movie);
        UpdateInfo();
    }
    void EditInfo()
    {
        if (engine != null)
            engine.Paused = true;
        if (Editing.Metadata(this, Db, Movie))
            UpdateInfo();
    }
    void UpdateInfo()
    {
        title.Text = Movie.DisplayTitle;
        title.ToolTip = Movie.DisplayTitle;
        Title = Movie.DisplayTitle + "  ·  모아플레이";
        heart.Content = Ui.Icon("heart", 19, Movie.Favorite ? "#FF89A1" : Soft, Movie.Favorite);
        technical.Text = Movie.Details;
        playCount.Text = $"재생 {Movie.Plays:N0}회";
        if (ratingHolder.Children.OfType<Stars>().FirstOrDefault() is { } stars)
            stars.Sync(Movie.Rating);
        else
            ratingHolder.Put(new Stars(Movie.Rating, n => shell.SetRating(Movie, n), 22));
        UpdateCc();
    }
    void TogglePlay()
    {
        if (engine?.Loaded != true)
            return;
        if (seeking)
            return;
        if (engine.AtEnd && pendingSeek == null)
        {
            view.Reset();
            wasEnd = false;
            if (SeekTo(PlayingList?.Current.Start ?? 0))
                engine.Paused = false;
        }
        else
            engine.Paused = !engine.Paused;
        ShowControls();
    }
    void Tick()
    {
        if (closed || engine == null)
            return;
        try
        {
            engine.Pump();
            if (engine.Error != "")
            {
                Fault(engine.Error);
                return;
            }
            if (!engine.Loaded)
                return;
            if (PrivacyScreen.Hidden)
            {
                if (!engine.Paused) engine.Paused = true;
                return;
            }
            if (!initialized)
            {
                initialized = true;
                screen.Children[0].Visibility = Visibility.Collapsed;
                SetTimelineDuration(engine.Duration > 0 ? engine.Duration : Movie.Duration);
                if (Movie.Duration <= 0)
                    ProbeDuration();
                Movie.Width = (int)engine.Number("width");
                Movie.Height = (int)engine.Number("height");
                ApplyPicturePosition();
                ReadAudioTracks();
                ReadChapters();
                ApplyTrack();
                UpdateInfo();
                Db.Save(Movie);
                if (initialBookmark is { } mark)
                {
                    if (Movie.Duration > 0 && (mark.Start >= Movie.Duration || mark.End > Movie.Duration + .001))
                    {
                        invalidInitialBookmark = true;
                        engine.Paused = true;
                        Tell("영상 길이가 바뀌었습니다. Ctrl+B에서 북마크 시각을 확인하세요.");
                    }
                    else if (mark.End is double endAt)
                    {
                        if (Movie.Duration <= 0)
                        {
                            engine.Paused = false;
                            Tell("영상 길이를 알 수 없어 구간 시작점부터 재생합니다.");
                        }
                        else if (PlayLoop(mark.Start, endAt, true))
                            Tell(mark.Name);
                    }
                    else
                        Tell(mark.Name);
                }
                else if (start > 0)
                    Tell(Times.Clock(start) + "부터 재생");
                if (showScenesOnOpen)
                {
                    showScenesOnOpen = false;
                    Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => { if (!closed) OpenScenes(true); }));
                }
            }
            if (Movie.Duration <= 0 && engine.Duration > 0)
                SetTimelineDuration(engine.Duration);
            double time = engine.Time;
            bool paused = engine.Paused;
            bool end = engine.AtEnd;
            if (Mini)
            {
                miniTime.Text = Times.Clock(time) + "   /   " + Times.Clock(Movie.Duration);
                if (miniPlay.Tag is not bool prior || prior != paused)
                {
                    miniPlay.Tag = paused;
                    miniPlay.Content = Ui.Icon(paused ? "play" : "pause", 18, White);
                }
            }
            if (!paused)
                fineTime = false;
            if (end && !wasEnd)
                ShowControls();
            bool moving = engine.Get("seeking") == "yes";
            bool waiting = AwaitingSeek(time, moving, end);
            if (!seeking && !waiting)
                ShowTime(time);
            if (play.Tag is not bool p || p != paused)
            {
                play.Tag = paused;
                play.Content = Ui.Icon(paused ? "play" : "pause", 24, White);
            }
            if (seeking || waiting)
                return;
            if (!paused && !moving || end && !wasEnd) CountScene();
            if (wasEnd && !end)
            {
                hadFinished = Movie.ViewingState == WatchState.Completed || hadFinished;
                view.Reset();
            }
            if (!historySuppressed && !sceneSession && view.Tick(time, Movie.Duration, paused, moving, end))
            {
                Movie.Plays++;
                Movie.TrackPosition(time, false, hadFinished);
                Movie.LastPlayed = DateTime.UtcNow;
                playCount.Text = $"재생 {Movie.Plays:N0}회";
                Db.Save(Movie);
            }
            if (!historySuppressed && !sceneSession && !wasEnd && end && view.Advanced)
            {
                hadFinished = true;
                Movie.TrackPosition(0, true, true);
                Db.Save(Movie);
            }
            TrackListEnd(end, paused);
            wasEnd = end;
            CheckpointQueue(false);
            SavePosition(false);
            if (state.Text.Length > 0 && DateTime.UtcNow > stateEnd)
            {
                ResetNotice();
            }
            else if (state.Text.Length > 0)
                PlaceNotice();
            if (IsTheater && IsActive && !paused && !seeking && (loopStart == null || Looping) && transport.IsVisible && !transport.IsMouseOver && (DateTime.UtcNow - lastMove).TotalSeconds > 2.6)
            {
                HideSeekPreview();
                transport.ShowIf(false);
                Mouse.OverrideCursor = Cursors.None;
            }
            if (!moving)
                FollowCaption(time);
        }
        catch (Exception ex) { Paths.Log("playback", ex); if (!closed) Fault(ex.Message); }
    }
    void ReadAudioTracks()
    {
        if (engine == null)
            return;
        var labels = new List<string>();
        loadingAudio = true;
        tracksForPlayback.Clear();
        audioIds.Clear();
        for (int i = 0; i < (int)engine.Number("track-list/count"); i++)
        {
            string p = $"track-list/{i}/";
            if (engine.Get(p + "type") != "audio" || engine.Get(p + "external") == "yes")
                continue;
            string id = engine.Get(p + "id");
            audioIds.Add(id);
            string lang = engine.Get(p + "lang").ToLowerInvariant() switch
            {
                "ja" or "jpn" => "일본어",
                "ko" or "kor" => "한국어",
                "en" or "eng" => "영어",
                "chi" or "zho" or "zh" => "중국어",
                string raw => raw
            };
            string label = engine.Get(p + "title");
            tracksForPlayback.Add(new(lang, label.Length > 150 ? label[..150] : label, labels.Count));
            if (lang != "")
                label = lang;
            if (label.Length > 15)
                label = label[..14] + "…";
            labels.Add($"음성 {labels.Count + 1}  {label}".TrimEnd());
        }
        audioChoices.ItemsSource = labels;
        if (labels.Count > 0)
            audioChoices.SelectedIndex = AudioIndex();
        loadingAudio = false;
        audioChoices.ShowIf(labels.Count > 1);
    }
    void SavePosition(bool force)
    {
        if (engine?.Loaded != true || !initialized || seeking || historySuppressed || sceneSession)
            return;
        if (!force && ((DateTime.UtcNow - lastWrite).TotalSeconds < 3 || pendingSeek.HasValue || engine.Get("seeking") == "yes"))
            return;
        lastWrite = DateTime.UtcNow;
        // A close immediately after releasing the thumb can precede the next clock tick.
        // Prefer the accepted target over a stale decoder position during that interval.
        double t = force && pendingSeek is double target && Environment.TickCount64 - seekStarted < 900
            ? target : engine.AtEnd ? 0 : engine.Time;
        if (Movie.Duration > 0 && t >= Movie.Duration)
            t = 0;
        if (Math.Abs(lastSaved - t) < .25 && !force)
            return;
        if (!Movie.WatchedHere && engine.Paused && Math.Abs(t - start) < .4)
            return;
        // Opening the caption editor, pausing or moving a seek bar must not undo a deliberate hide.
        if (!view.Advanced && (invalidInitialBookmark || Movie.HiddenFromWatching || captionAtOpen && engine.Paused))
            return;
        if (engine.AtEnd && t == 0)
        {
            if (!view.Advanced) return;
            Movie.TrackPosition(0, true, true);
        }
        else
        {
            if (t < 1 && !view.Advanced) return;
            Movie.TrackPosition(t, false, hadFinished);
            if (view.Advanced) Movie.LastPlayed = DateTime.UtcNow;
        }
        lastSaved = t;
        Db.Save(Movie);
    }
    void UpdateVolume() => mute.Content = Ui.Icon(Pref.Muted || Pref.Volume == 0 ? "mute" : "volume", 19, White);
    void LevelLabel()
    {
        level.Content = Pref.NormalizeVolume ? "평준화 켜짐" : "음량 평준화";
        level.Foreground = Paint(Pref.NormalizeVolume ? Green : Soft);
        level.Background = Paint(Pref.NormalizeVolume ? Deep : "Transparent");
        level.Hint("음량 자동 평준화   Ctrl+N\n영상과 대사 사이의 음량 차이를 줄입니다. 앱 안에서만 적용됩니다.");
    }
    internal bool ApplyLevel(bool enabled)
    {
        if (engine != null && !engine.Normalize(enabled)) { Tell("음량 평준화를 변경하지 못했습니다."); return false; }
        Pref.NormalizeVolume = enabled;
        LevelLabel();
        return true;
    }
    void ToggleLevel()
    {
        if (!ApplyLevel(!Pref.NormalizeVolume)) return;
        Db.SaveSettings();
        Tell(Pref.NormalizeVolume ? "음량 자동 평준화 켬" : "음량 자동 평준화 끔");
    }
    void ApplyVolume(double n)
    {
        n = Math.Clamp(n, 0, 100);
        Pref.Muted = n == 0;
        if (n > 0)
            Pref.Volume = n;
        engine?.Set("volume", Media.Num(Pref.Volume));
        engine?.Set("mute", Pref.Muted ? "yes" : "no");
        UpdateVolume();
    }
    void Mute()
    {
        Pref.Muted = !Pref.Muted;
        ignoreVolume = true;
        volume.Value = Pref.Muted ? 0 : Pref.Volume;
        ignoreVolume = false;
        engine?.Set("mute", Pref.Muted ? "yes" : "no");
        UpdateVolume();
    }
    void ChangeVolume(double delta)
    {
        volume.Value = Math.Clamp(volume.Value + delta, 0, 100);
        Tell($"볼륨  {volume.Value:0}%");
    }
    void Tell(string message)
    {
        state.Text = compactNotice.Text = message;
        state.ToolTip = compactNotice.ToolTip = message;
        messageWidth = new FormattedText(message, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(state.FontFamily, state.FontStyle, state.FontWeight, state.FontStretch), state.FontSize,
            state.Foreground, VisualTreeHelper.GetDpi(this).PixelsPerDip).Width + 16;
        PlaceNotice();
        stateEnd = DateTime.UtcNow.AddSeconds(3);
        ShowControls();
    }
    void ResetNotice()
    {
        state.Text = compactNotice.Text = "";
        state.ToolTip = compactNotice.ToolTip = null;
        PlaceNotice();
    }
    void PlaceNotice()
    {
        bool compact = !IsTheater && state.Text.Length != 0 && playerControls.ColumnDefinitions[1].ActualWidth < messageWidth;
        state.ShowIf(!compact);
        technical.ShowIf(!compact);
        compactNotice.ShowIf(compact);
    }
    void ShowControls()
    {
        lastMove = DateTime.UtcNow;
        if (!IsTheater)
            return;
        transport.ShowIf(true);
        Mouse.OverrideCursor = null;
    }
    bool wasPanel;
    WindowStyle savedStyle;
    ResizeMode savedResize;
    internal void ToggleFullscreen()
    {
        if (Mini) ToggleMini();
        CancelDrag();
        HideSeekPreview();
        if (!IsTheater)
        {
            theaterBounds = CurrentBounds();
            beforeMax = WindowState == WindowState.Maximized;
            queueDrawer.ShowIf(false);
            wasPanel = right.Visibility == Visibility.Visible;
            savedStyle = WindowStyle;
            savedResize = ResizeMode;
            IsTheater = true;
            right.ShowIf(false);
            Caption.ShowIf(false);
            statusBar.ShowIf(false);
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
#if AUDIT
            // Keep the test viewer off the user's monitor while exercising theater layout.
            if (!TestQuiet)
#endif
            WindowState = WindowState.Maximized;
        }
        else
        {
            IsTheater = false;
            Caption.ShowIf(true);
            statusBar.ShowIf(true);
            WindowState = WindowState.Normal;
            WindowStyle = savedStyle;
            ResizeMode = savedResize;
            if (beforeMax)
                WindowState = WindowState.Maximized;
            right.ShowIf(wasPanel);
            transport.ShowIf(true);
            Mouse.OverrideCursor = null;
        }
        SetMargin();
        ShowControls();
        theater.Content = Ui.Icon(IsTheater ? "shrink" : "full", 20, White);
    }
    void TogglePanel()
    {
        queueDrawer.ShowIf(false);
        if (Mini) { ToggleMini(); if (right.IsVisible) return; }
        CancelDrag();
        HideSeekPreview();
        if (IsTheater)
        {
            ToggleFullscreen();
            right.ShowIf(true);
        }
        else
            right.ShowIf(right.Visibility != Visibility.Visible);
        if (right.Visibility == Visibility.Visible)
        {
            EnsureCaptionData();
            FitPlayer();
            OnProgress();
        }
    }
    void Keys(object sender, KeyEventArgs e)
    {
        if (HasPrompt) return;
        // A held Escape must not close the player after cancelling a drag.
        if (e.Key == Key.Escape && e.IsRepeat)
        {
            e.Handled = true;
            return;
        }
        if (seeking)
        {
            if (e.Key == Key.Escape)
                CancelDrag();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control && (dirty || right.Visibility == Visibility.Visible))
        {
            if (!e.IsRepeat)
                SaveEditor();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape)
        {
            if (Mini) ToggleMini();
            else if (IsTheater)
                ToggleFullscreen();
            else if (Keyboard.FocusedElement is TextBox)
                Keyboard.ClearFocus();
            else if (QueueOpen) ToggleQueue();
            else if (right.Visibility == Visibility.Visible)
                TogglePanel();
            else
                Close();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            if (!e.IsRepeat) FindDialogue();
            return;
        }
        if (IsKeyboardFocusWithin && (Keyboard.FocusedElement is TextBox || Keyboard.FocusedElement is ComboBox { IsDropDownOpen: true }))
            return;
        if (e.Key == Key.T && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            if (!e.IsRepeat) OpenOverview();
            return;
        }
        if (e.Key == Key.Q && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            if (!e.IsRepeat) ToggleQueue();
            return;
        }
        if (e.Key is Key.F7 or Key.F8 && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            if (!e.IsRepeat) { if (e.Key == Key.F7) ViewSettings(); else ToggleMini(); }
            return;
        }
        if (e.Key is Key.D0 or Key.NumPad0 && Keyboard.Modifiers == ModifierKeys.Control)
        { Zoom(0); e.Handled = true; return; }
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (Keyboard.Modifiers == ModifierKeys.Alt && key is Key.Left or Key.Right)
        {
            e.Handled = true;
            if (!e.IsRepeat) StepHistory(key == Key.Right);
            return;
        }
        if (e.Key == Key.F9 && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            if (!e.IsRepeat) ChooseVersion();
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.Alt && key is Key.Q or Key.W or Key.E or Key.R)
        {
            e.Handled = true;
            if (!e.IsRepeat) _ = ReviewKey(key);
            return;
        }
        if (e.Key == Key.N && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            if (!e.IsRepeat) ToggleLevel();
            return;
        }
        if (PlayingList != null && e.Key is Key.PageUp or Key.PageDown && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            if (!e.IsRepeat) SkipList(e.Key == Key.PageUp ? -1 : 1);
            return;
        }
        if (e.IsRepeat && e.Key is Key.Space or Key.K or Key.F or Key.F11 or Key.C or Key.V or Key.M or Key.I or Key.Back or Key.G or Key.F1)
        {
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Back && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            UndoSeek();
            return;
        }
        if (e.Key == Key.G && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            JumpToTime();
            return;
        }
        if (SceneKey(e.Key, Keyboard.Modifiers, e.IsRepeat))
        {
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.None && JumpToDigit(e.Key))
        {
            e.Handled = true;
            return;
        }
        switch (e.Key)
        {
            case Key.F1:
                PlaybackHelp();
                break;
            case Key.Space:
            case Key.K:
                TogglePlay();
                break;
            case Key.Left:
                Step(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -30 : -5);
                break;
            case Key.Right:
                Step(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 30 : 5);
                break;
            case Key.J:
                Step(-10);
                break;
            case Key.L:
                Step(10);
                break;
            case Key.Home:
                JumpGlobal(0);
                break;
            case Key.End:
                if (CanScrub())
                    JumpGlobal(SpanDuration);
                break;
            case Key.Up:
                ChangeVolume(5);
                break;
            case Key.Down:
                ChangeVolume(-5);
                break;
            case Key.M:
                Mute();
                break;
            case Key.OemOpenBrackets:
                speeds.SelectedIndex = Math.Max(0, speeds.SelectedIndex - 1);
                break;
            case Key.OemCloseBrackets:
                speeds.SelectedIndex = Math.Min(speeds.Items.Count - 1, speeds.SelectedIndex + 1);
                break;
            case Key.F:
            case Key.F11:
                ToggleFullscreen();
                break;
            case Key.I:
                OpenWork();
                break;
            case Key.V:
                ToggleSubtitles();
                break;
            case Key.C:
                TogglePanel();
                break;
            default:
                return;
        }
        ShowControls();
        e.Handled = true;
    }
}


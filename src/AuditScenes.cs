#if AUDIT
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Text;
using System.Windows.Media;
using System.Diagnostics;
using Microsoft.Data.Sqlite;
namespace MoaPlay;

public static partial class UiAudit
{
    static async Task RunSceneFF(params string[] args)
    {
        using var p = Media.Launch(Paths.Ffmpeg, ["-nostdin", "-v", "error", "-y", .. args]);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            await p.WaitForExitAsync(limit.Token);
        }
        catch { Media.Stop(p); throw; }
        if (p.ExitCode != 0)
            throw new InvalidOperationException("Fixture failed " + p.ExitCode);
    }
    static async Task<Movie> SceneFilm(Library db)
    {
        string example = Path.Combine(AppContext.BaseDirectory, "Sample", "바다로 가는 기차.mp4");
        string file = Path.Combine(outdir, "바다로 가는 기차.mkv");
        string chapters = Path.Combine(outdir, "chapters.txt");
        File.WriteAllText(chapters, ";FFMETADATA1\n[CHAPTER]\nTIMEBASE=1/1000\nSTART=0\nEND=4700\ntitle=기차에 오르다\n[CHAPTER]\nTIMEBASE=1/1000\nSTART=4700\nEND=10500\ntitle=다음 역에 도착\n", new UTF8Encoding(false));
        await RunSceneFF("-i", example, "-f", "ffmetadata", "-i", chapters, "-map", "0:v:0", "-map", "0:a:0", "-map_chapters", "1", "-c", "copy", file);
        var film = new Movie { FilePath = file, Title = "바다로 가는 기차", Actors = ["모리 하나", "서현"], Tags = ["여행", "기차"], Favorite = true, Rating = 4 };
        Cue[] ko = [new(.4, 1.4, "안녕하세요."), new(2, 4.1, "오늘은 기차로 바다에 갑니다."), new(5, 7.25, "다음 역에서 내리세요.")];
        Cue[] ja = [new(.4, 1.4, "おはようございます。"), new(2, 4.1, "今日は電車で海に行きます。"), new(5, 7.25, "次の駅で降りてください。")];
        string first = db.SaveCaptionCopy(film, ja, "ja"), second = db.SaveCaptionCopy(film, ko, "ko");
        film.Attach("일본어 원문", first);
        film.Attach("한국어 번역", second, first);
        return film;
    }
    public static async void SceneRun(App app)
    {
        if (string.IsNullOrWhiteSpace(outdir))
        {
            app.Shutdown(2);
            return;
        }
        int code = 1;
        Shell? shell = null;
        Library? db = null;
        Viewer? viewer = null;
        try
        {
            Paths.Init();
            await CheckExtendedPlayback();
            db = new Library();
            db.Settings.AutoCatalog = false;
            db.Settings.Preview = false;
            db.Settings.TimelinePreview = true;
            var film = await SceneFilm(db);
            db.Import([film]);
            shell = new Shell(db);
            Hide(shell);
            shell.Show();
            viewer = new Viewer(shell, film, true) { TestQuiet = true };
            Hide(viewer);
            viewer.Show();
            await Until(() => viewer.engine?.Loaded == true && viewer.timeline.Maximum > 10, "chaptered sample ready", 16000);
            await Task.Delay(320);
            await SceneControls(viewer, db);
            await CheckActiveCaptionEdit(shell, viewer);
            viewer.Close();
            viewer = null;
            await CheckSceneStore(shell, db, film);
            await CheckBookmarkShelf(shell, db);
            await CheckMediaCache(db);
            await LockedCaptionProgress();
            Log("PASS");
            code = 0;
        }
        catch (Exception ex) { Log("FAILED " + ex); }
        finally
        {
            if (viewer?.IsVisible == true)
                viewer.Close();
            if (shell?.IsVisible == true)
                shell.Close();
            db?.Dispose();
            app.Shutdown(code);
        }
    }
    static async Task CheckExtendedPlayback()
    {
        string dir = Path.Combine(outdir, "긴 재생 경로");
        while (dir.Length < 264) dir = Path.Combine(dir, "경로에 공백이 있는 영상 폴더");
        Directory.CreateDirectory(dir);
        string movie = Path.Combine(dir, "기차.mp4"), sub = Path.Combine(dir, "기차.ko.srt");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Sample", "바다로 가는 기차.mp4"), movie);
        File.WriteAllText(sub, "1\n00:00:00,000 --> 00:00:02,000\n바다로 가는 기차\n");
        var prefix = Player.NativePath(movie);
        Check(prefix == Player.NativePath(prefix) && Player.NativePath(@"\\host\share\" + new string('x', 250) + ".srt")
            .StartsWith(@"\\?\UNC\host\share\", StringComparison.Ordinal), "extended path and UNC format");
        using var player = new Player(0, true);
        player.Open(movie, 0, true);
        await Until(() => { player.Pump(); return player.Loaded; }, "play video with extended Windows path");
        Check(player.SelectSubs(sub) && player.Get("sid") is not "" and not "auto" and not "no", "select long external subtitle path");
    }
    sealed class RightAt(double x) : MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Right), ITestSeekPoint
    {
        public double X => x;
    }
    static Button FindSceneButton(DependencyObject root, string hint) => Children<Button>(root).First(b => b.ToolTip is string t && t.StartsWith(hint, StringComparison.Ordinal));
    static async Task SceneControls(Viewer w, Library db)
    {
        var m = w.Movie;
        var p = w.engine!;
        async Task At(double expected, string label)
        {
            await Task.Delay(330);
            await Until(() => Math.Abs(p.Time - expected) < .125 && Math.Abs(w.timeline.Value - p.Time) < .13, label, 3500);
        }
        Check(w.chapters.Length == 2 && w.chapters[1].Name == "다음 역에 도착" && Math.Abs(w.chapters[1].Start - 4.7) < .05, "chapters read without changing file");
        Check(w.HoverName(5).Contains("다음 역"), "chapter name over timeline");
        Check(p.Paused && w.cues.Count == 3, "caption mode begins paused");
        w.JumpMark(true);
        await At(4.7, "jump across chapter boundary before bookmarking");
        w.Go(2);
        await At(2, "paused location ready for bookmark");
        SendSeekKey(w, Key.Back);
        await At(4.7, "Backspace returns to seek origin");
        SendSeekKey(w, Key.Back);
        await At(2, "second Backspace toggles to the second position");
        Check(p.Paused && m.Plays == 0, "reverting accidental seeks is neutral");
        SendSeekKey(w, Key.F1);
        var sheet = w.OwnedWindows.OfType<Sheet>().Single(s => s.Title == "재생 단축키");
        await Task.Delay(100);
        Check(Children<TextBlock>(sheet.Body).Any(t => t.Text == "Backspace"), "keyboard guide is reachable from F1");
        Snap(sheet, "56-keys");
        sheet.Close();
        SendSeekKey(w, Key.B);
        Check(m.Scenes.Length == 1 && Math.Abs(m.Scenes[0].Start - 2) < .12 && m.Plays == 0, "B saves one point without starting playback");
        SendSeekKey(w, Key.B);
        Check(m.Scenes.Length == 1 && p.Paused, "double B cannot create a duplicate");
        Check(!w.TryMark(new(1, 1.12, "짧은 구간"), null, out _) && !w.TryMark(new(12, null, "잘못된 위치"), null, out _) && !w.TryMark(new(4, null, "  "), null, out _), "bad ranges and empty names rejected");
        Check(w.TryMark(new(2, null, "창밖으로 바다가 보이는 순간"), m.Scenes[0], out _), "edit name and timestamp");
        Check(new Filter(Query: "창밖으로").Apply(db.Items).Count == 1 && new Filter(Scope: Section.Bookmarks).Apply(db.Items).Count == 1, "bookmarks indexed in main search and library");
        Check(w.TryMark(new(7.5, null, "마지막 인사"), null, out _) && w.HoverName(7.5).Contains("마지막 인사"), "named bookmark wins over chapter title");
        w.JumpMark(true);
        await At(7.5, "jump to next saved point");
        w.JumpMark(false);
        await At(2, "jump to previous saved point");
        SeekPointer(w, "move", 2 / m.Duration);
        await Until(() => w.thumbImage.Source != null && w.hoverScene.Text.Contains("창밖으로"), "preview names the hovered mark while playback is paused");
        var bubble = w.seekBubble!;
        var sz = new Size(bubble.Width, bubble.Height);
        bubble.Measure(sz);
        bubble.Arrange(new Rect(sz));
        Snap(bubble, "50-mark-tip");
        w.HideSeekPreview();
        WithDialog(w, "북마크와 챕터", () =>
        {
            var e = new RightAt(w.timeline.ActualWidth * .5) { RoutedEvent = Mouse.PreviewMouseUpEvent };
            w.timeline.RaiseEvent(e);
            Check(e.Handled, "right click is consumed by timeline");
        }, sheet =>
        {
            Check(Children<TextBlock>(sheet.Body).Any(t => t.Text == SceneMark.SceneTime(Math.Round(m.Duration * .5, 3))), "context menu uses clicked time instead of current time");
            WithDialog(sheet, "북마크 추가", () => Press(FindSceneButton(sheet, "이름과 위치 지정")), dialog =>
            {
                var boxes = Children<TextBox>(dialog.Body).ToArray();
                boxes[0].Text = "임시 북마크";
                boxes[1].Text = "0:06.25";
                boxes[2].Text = "0:06";
                Press(dialog.Commands.Children.OfType<Button>().Last());
                Check(dialog.IsVisible && dialog.Warning.Text.Length > 0, "form rejects reversed interval");
                boxes[2].Text = "";
                Press(dialog.Commands.Children.OfType<Button>().Last());
            });
            Check(m.Scenes.Length == 3 && m.Scenes[1].Name == "임시 북마크", "nested add dialog updates the list");
            var search = Children<TextBox>(sheet.Body).Single();
            search.Text = "임시";
            sheet.UpdateLayout();
            WithDialog(sheet, "북마크 편집", () => Press(FindSceneButton(sheet, "북마크 편집")), dialog =>
            {
                var fields = Children<TextBox>(dialog.Body).ToArray();
                fields[0].Text = "임시 수정";
                fields[1].Text = "6.75";
                Press(dialog.Commands.Children.OfType<Button>().Last());
            });
            Check(m.Scenes[1].Name == "임시 수정" && m.Scenes[1].Start == 6.75, "edit bookmark time from UI");
            sheet.UpdateLayout();
            WithDialog(sheet, "북마크 삭제", () => Press(FindSceneButton(sheet, "북마크 삭제")), confirm => Press(confirm.Commands.Children.OfType<Button>().Last()));
            Check(m.Scenes.Length == 2 && m.Scenes.All(s => !s.Name.StartsWith("임시")), "confirming removes only chosen bookmark");
        });
        double original = p.Time;
        SendSeekKey(w, Key.OemPeriod);
        await Until(() => p.Paused && p.Time > original + .01 && p.Time < original + .1, "single frame forward while remaining paused", 4000);
        double stepped = p.Time;
        SendSeekKey(w, Key.OemComma);
        await Until(() => p.Paused && p.Time < stepped - .01 && Math.Abs(p.Time - original) < .055, "single frame backward", 4000);
        Check(m.Plays == 0, "frame review does not count as a play");
        w.Go(2);
        await At(2, "repeat start");
        SendSeekKey(w, Key.R);
        Check(w.loopStart is > 1.9 and < 2.1 && !w.Looping && w.loopPanel.IsVisible, "first R marks A");
        w.Go(3.2);
        await At(3.2, "seek while setting A");
        SendSeekKey(w, Key.R);
        await At(2, "second R resets to start");
        Check(w.Looping && p.Paused && Math.Abs(p.Number("ab-loop-b") - 3.2) < .12, "native AB loop set without losing pause");
        WithDialog(w, "반복 구간 저장", w.SaveLoop, s =>
        {
            var fields = Children<TextBox>(s.Body).ToArray();
            Check(fields.Length == 6 && fields[1].Text.Length > 0 && fields[2].Text.Length > 0, "save dialog has A/B times, tags and cast");
            fields[0].Text = "기차 창밖 풍경";
            fields[1].Text = "00:02.0";
            fields[2].Text = "00:03.2";
            fields[4].Text = "바다, 노을";
            fields[5].Text = "윤하늘";
            Snap(s, "51-loop-editor");
            Press(s.Commands.Children.OfType<Button>().Last());
        });
        Check(m.Scenes.Length == 3 && m.Scenes.Any(s => s.End == 3.2 && s.Tags == "바다, 노을" && s.Actors == "윤하늘"), "loop saved as a named range");
        await Task.Delay(200);
        Snap(w, "52-loop-view");
        var tray = (Border)((Grid)w.timeline.Parent).Parent;
        var origin = tray.TranslatePoint(new Point(), w);
        var frame = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(w.ActualWidth), (int)Math.Ceiling(w.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        frame.Render(w);
        var controls = new System.Windows.Media.Imaging.CroppedBitmap(frame,
            new Int32Rect((int)origin.X, (int)origin.Y, (int)tray.ActualWidth, (int)tray.ActualHeight));
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(controls));
        using (var shot = File.Create(Path.Combine(outdir, "57-loop-controls.png")))
        {
            encoder.Save(shot);
            Check(shot.Length > 4000, "transport screenshot includes active controls");
        }
        await VerifyNativeLoop(w, 2, 3.2);
        SendSeekKey(w, Key.R);
        Log($"loop release: modifiers={Keyboard.Modifiers} A={w.loopStart} B={w.loopEnd} visible={w.loopPanel.IsVisible} engine={p.Get("ab-loop-b")}");
        Check(!w.Looping && w.loopStart == null && !w.loopPanel.IsVisible && p.Get("ab-loop-b") == "no", "third R releases repeat in the engine");
        w.PlayLoop(2.5, 4);
        await At(2.5, "restore range");
        w.Go(6);
        await At(6, "manual seek outside loop releases it");
        Check(!w.Looping && p.Get("ab-loop-a") == "no", "both endpoints cleared when leaving range");
        w.SetEditor(1);
        Press(FindSceneButton(w, "자막을 0.1초 늦추기"));
        w.RepeatCaption(true);
        await Until(() => w.Looping && !p.Paused && Math.Abs(p.Time - 2.1) < .6, "subtitle row repeats with sync offset", 4000);
        Check(w.loopStart == 2.1 && w.loopEnd == 4.2, "subtitle loop uses displayed cue boundaries");
        w.RepeatCaption(true);
        p.Paused = true;
        Check(!w.Looping, "repeat subtitle toggles off");
        w.Go(4);
        await At(4, "go to fourth second");
        WithDialog(w, "북마크와 챕터", () => Press(w.sceneButton), s =>
        {
            var search = Children<TextBox>(s.Body).Single();
            search.Text = "마지막";
            s.UpdateLayout();
            Check(Children<Button>(s.Body).Count(b => b.ToolTip is string title && title.StartsWith("이동  ")) == 1, "bookmark search filters by name");
            Press(FindSceneButton(s, "이동  마지막 인사"));
        });
        await At(7.5, "dialog selection lands on saved time");
        Check(p.Paused, "bookmark selection keeps pause");
        WithDialog(w, "북마크와 챕터", () => Press(w.sceneButton), s => Press(FindSceneButton(s, "반복 재생  기차 창밖")));
        await Until(() => w.Looping && !p.Paused && p.Time > 1.95 && p.Time < 3.3, "play saved range from list");
        w.ClearLoop();
        p.Paused = true;
        w.Width = 900;
        w.Height = 610;
        await Task.Delay(250);
        w.BeginLoop(2);
        await Task.Delay(250);
        Snap(w, "54-minimum");
        var full = FindSceneButton(w, "전체 화면   F");
        var atRight = full.TranslatePoint(new Point(full.ActualWidth, 0), w);
        Check(atRight.X <= w.ActualWidth - w.right.ActualWidth + 1 && w.sceneButton.ActualWidth >= 25, "narrow layout keeps full screen and bookmarks visible");
        w.ClearLoop();
        w.SetEditor(0);
        w.RemoveLine();
        Check(w.reference.Text.Contains("電車") && w.reference.Visibility == Visibility.Visible, "Japanese original follows Korean time after deleting first line");
        w.SetEditor(1);
        Check(w.reference.Text.Contains("次の駅"), "later line stays aligned after deletion");
        w.SaveEditor();
        Check(w.cues.Count == 2 && Math.Abs(m.SubDelay - .1) < .01, "edited copy saved with subtitle delay");
    }

    static async Task CheckActiveCaptionEdit(Shell shell, Viewer w)
    {
        var m = w.Movie;
        var saved = m.Subtitle;
        int total = m.Tracks.Count;
        SendSeekKey(w, Key.V);
        Check(m.SubHidden && Math.Abs(m.SubDelay - .1) < .01, "edited subtitle hidden with custom delay");
        var task = shell.Jobs.Start(m, new SpeechJob(m.FilePath, "ja", false), false);
        w.words.Text = "저장하지 않은 편집 내용";
        await task;
        Check(m.Tracks.Count > total, "background recognition finished during edit");
        Check(w.words.Text == "저장하지 않은 편집 내용" && m.Subtitle == saved && m.SubHidden &&
             Math.Abs(m.SubDelay - .1) < .01, "automatic subtitles keep draft, selected file, visibility and delay while editing");
        SendSeekKey(w, Key.V);
        w.SaveEditor();
        Check(w.cues.Count == 2 && w.cues.Any(c => c.Text.Contains("저장하지 않은")), "draft can still be committed after recognition");
    }
    static async Task VerifyNativeLoop(Viewer w, double a, double b)
    {
        var p = w.engine!;
        p.Paused = false;
        var sw = Stopwatch.StartNew();
        double prev = a, max = a;
        int loops = 0;
        while (sw.ElapsedMilliseconds < 5700 && loops < 3)
        {
            await Task.Delay(65);
            double t = p.Time;
            if (prev - t > .55)
                loops++;
            max = Math.Max(max, t);
            prev = t;
        }
        p.Paused = true;
        Log("AB cycles " + loops + " maximum " + Media.Num(max) + " plays " + w.Movie.Plays);
        Check(loops >= 2 && max <= b + .16 && max >= b - .35, "real mpv passes B and loops back to A repeatedly");
        Check(w.Movie.Plays <= 1, "repeat does not count each lap as a new play");
    }
    static async Task CheckSceneStore(Shell shell, Library db, Movie m)
    {
        string file = m.FilePath;
        string mark = m.Scenes.Last().Name;
        var saved = m.Scenes.ToArray();
        using (var reopened = new Library())
        {
            var x = reopened.FindMovie(m.Key)!;
            Check(x.Scenes.SequenceEqual(saved), "points, labels and ranges survive reopen");
        }
        m.Plays = 4;
        m.Resume = 2.4;
        m.WatchedHere = true;
        db.Save(m);
        db.ChangeHistory([m], WatchChange.Clear);
        Check(!m.HasHistory && m.Scenes.SequenceEqual(saved), "clear history does not clear bookmarks");
        Check(new Filter(Actor: "모리", Tag: "여행", ExactActor: "서현", ExactTag: "기차").Apply(db.Items).Count == 1, "normalized filters combine exact and partial matches");
        var copy = m.Copy();
        copy.Tags = ["하늘"];
        copy.Actors = ["은하"];
        copy.Aliases = new();
        Check(new Filter(Actor: "모리", Tag: "여행").Apply([copy]).Count == 0 && new Filter(Actor: "은하", Tag: "하늘", ExactTag: "하늘").Apply([copy]).Count == 1, "cached tag and actor keys expire on edit");
        Check(new Filter(Actor: "모리", Tag: "여행").Apply([m]).Count == 1, "an edited snapshot does not invalidate the original");
        db.Import([new Movie { FilePath = file, Duration = 10.5 }]);
        var current = db.FindMovie(m.Key)!;
        Check(current.Scenes.SequenceEqual(saved), "rescan keeps scenes");
        if (!Path.GetFullPath(Paths.Db).StartsWith(Path.GetFullPath(outdir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("disposable fixture required");
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Paths.Db, Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TRIGGER test_scene_failure BEFORE UPDATE OF doc ON items BEGIN SELECT RAISE(ABORT,'test rollback'); END;";
            command.ExecuteNonQuery();
            bool interrupted = false;
            try
            {
                db.StoreScenes(current, []);
            }
            catch (SqliteException) { interrupted = true; }
            finally { command.CommandText = "DROP TRIGGER test_scene_failure"; command.ExecuteNonQuery(); }
            Check(interrupted && current.Scenes.SequenceEqual(saved), "database failure preserves in-memory marks");
        }
        bool stale = false;
        try
        {
            db.StoreScenes(m, []);
        }
        catch (InvalidOperationException) { stale = true; }
        Check(stale && current.Scenes.Length == 3, "cannot overwrite rescan with stale movie");
        string dest = Path.Combine(outdir, "scenes.zip");
        Archive.Save(db, dest);
        var restored = Archive.Load(dest);
        Check(restored.Movies.Single().Scenes.SequenceEqual(saved), "portable backup carries saved ranges and points");
        shell.Navigate(Section.Bookmarks);
        await Until(() => shell.Tiles.Children.OfType<BookmarkTile>().Count(t => t.Frame.Picture.Source != null) == 3,
            "sidebar gallery decodes all three bookmarks");
        Snap(shell, "55-scene-library");
        Check(shell.VisibleItems.Count == 1 && shell.VisibleItems.Single().Key == m.Key, "bookmarks in sidebar select marked movies");
        Check(Children<Button>(shell).Any(b => b.ToolTip?.ToString() == "북마크 3개 열기"), "card badge opens scene list");
        await CheckSceneEntry(shell, current);
        var viewer = new Viewer(shell, current) { TestQuiet = true };
        Hide(viewer, 1024, 700);
        viewer.Show();
        try
        {
            await Until(() => viewer.engine?.Loaded == true && viewer.engine.Get("sid") is not "" and not "no" and not "auto", "normal playback renders attached subtitles", 15000);
            viewer.engine!.Paused = true;
            Check(viewer.cues.Count == 0, "normal playback defers editor parsing");
            SendSeekKey(viewer, Key.C);
            Check(viewer.cues.Count == 2, "caption data loads when opening editor");
            Check(new Filter(Query: mark).Apply(db.Items).Count == 1, "mark searchable before rename");
            Check(viewer.TryMark(current.Scenes.Last() with
            {
                Name = "새 장면 이름"
            }, current.Scenes.Last(), out _), "rename bookmark");
            Check(new Filter(Query: mark).Apply(db.Items).Count == 0 && new Filter(Query: "새장면이름").Apply(db.Items).Count == 1, "search invalidated after rename");
            foreach (var row in current.Scenes.ToArray())
                Check(viewer.ReplaceMark(row, null, out _), "remove individual mark");
            Check(!Filter.InSection(current, Section.Bookmarks) && current.Bookmarks == null && current.Favorite && current.Rating == 4, "removing last bookmark keeps favorite and rating");
        }
        finally { viewer.Close(); }
        db.Restore(restored);
        Check(db.FindMovie(m.Key)!.Scenes.SequenceEqual(saved), "restore imports bookmarks into library");
    }
    static async Task CheckSceneEntry(Shell shell, Movie current)
    {
        var player = new Viewer(shell, current, scenes: true) { TestQuiet = true };
        Hide(player, 1120, 740);
        player.Show();
        Sheet? Picker() => player.OwnedWindows.OfType<Sheet>().FirstOrDefault(s => s.IsVisible && s.Title == "북마크와 챕터");
        try
        {
            await Until(() => Picker() != null, "opening through a library badge presents saved scenes", 13000);
            await Until(() => Children<SceneFrame>(Picker()!).Count(f => f.Picture.Source != null) == 5, "all bookmarked and embedded chapter thumbnails ready");
            Snap(Picker()!, "53-bookmarks");
            Check(player.engine!.Paused && current.Plays == 0, "badge does not start unwanted playback");
            Press(FindSceneButton(Picker()!, "이동  마지막 인사"));
            await Until(() => !player.engine.Paused && player.engine.Time >= 7.47 && player.engine.Time < 9, "badge selection plays from chosen point", 5000);
            player.engine.Paused = true;
        }
        finally { Picker()?.Close(); player.Close(); }
    }
    static async Task CheckMediaCache(Library db)
    {
        string art = Path.Combine(outdir, "캐시 시험.png");
        string sample = Path.Combine(AppContext.BaseDirectory, "Sample", "바다로 가는 기차.mp4");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Guide", "seek-tip.png"), art);
        var original = new Movie { FilePath = sample, Duration = 10.5, Cover = art, CoverStamp = File.GetLastWriteTimeUtc(art).Ticks };
        var a = await Media.LoadCard(original, default);
        var b = await Media.LoadCard(original, default);
        Check(a.Image?.IsFrozen == true && ReferenceEquals(a.Image, b.Image), "reused immutable thumbnail on warm read");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Guide", "seek-dialog.png"), art, true);
        File.SetLastWriteTimeUtc(art, new DateTime(original.CoverStamp, DateTimeKind.Utc).AddMinutes(1));
        original.Combine(new Movie { FilePath = sample, Cover = art, CoverStamp = File.GetLastWriteTimeUtc(art).Ticks, Duration = 10.5 });
        var c = await Media.LoadCard(original, default);
        Check(c.Image != null && c.Image.PixelHeight != a.Image!.PixelHeight && !ReferenceEquals(a.Image, c.Image), "same-path cover replacement invalidates disk and memory cache on rescan");
        File.WriteAllText(original.CacheFile, "damaged test image");
        var d = await Media.LoadCard(original, default);
        Check(d.Image != null && !ReferenceEquals(d.Image, c.Image) && d.Image.PixelHeight == c.Image!.PixelHeight, "corrupt disk cache falls back to original");
        Check(CoverCache.Usage.Bytes > 0 && CoverCache.Usage.Bytes <= 48L * 1024 * 1024, "bounded cover cache");
        for (int i = 0; i < 110; i++)
        {
            var file = new FileInfo(Path.Combine(outdir, $"cache-marker-{i}.dat"));
            File.WriteAllText(file.FullName, i.ToString());
            CoverCache.Remember(file, d.Image!);
        }
        Check(CoverCache.Usage.Count <= 96 && CoverCache.Usage.Bytes <= 48L * 1024 * 1024 && CoverCache.Get(new FileInfo(Path.Combine(outdir, "cache-marker-0.dat"))) == null &&
            CoverCache.Get(new FileInfo(Path.Combine(outdir, "cache-marker-109.dat"))) != null, "LRU evicts oldest and retains latest within both quotas");
        CoverCache.Clear();
        Check(CoverCache.Usage == (0, 0L), "closing a library can release cached covers");
        string mp4 = Path.Combine(outdir, "앨범 표지.mp4");
        await RunSceneFF("-i", sample, "-i", art, "-map", "0:v:0", "-map", "1:v:0", "-map", "0:a:0", "-c", "copy", "-disposition:v:1", "attached_pic", mp4);
        var probe = await Media.Probe(mp4, default);
        var actual = await Media.Probe(sample, default);
        Check(probe.Width == actual.Width && probe.Height == actual.Height && probe.Audio, "video dimensions ignore attached artwork");
        var still = await Media.Still(mp4, 4, 320, default);
        Check(still.PixelWidth == 320 && Math.Abs(still.PixelHeight - 180) < 2, "still uses movie track, not embedded poster");
    }

    static async Task LockedCaptionProgress()
    {
        if (!Path.GetFullPath(Paths.Root).StartsWith(Path.GetFullPath(outdir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("disposable test profile required");
        var id = Guid.NewGuid().ToString("N");
        string folder = Directory.CreateDirectory(Path.Combine(Paths.Root, "Jobs", id)).FullName;
        string film = Path.Combine(AppContext.BaseDirectory, "Sample", "바다로 가는 기차.mp4");
        var job = new SpeechJob(film, "ja", false);
        string status = Path.Combine(folder, "status.json");
        File.WriteAllText(Path.Combine(folder, "job.json"), System.Text.Json.JsonSerializer.Serialize(job));
        File.WriteAllText(status, "{}");
        using var locked = new FileStream(status, FileMode.Open, FileAccess.Read, FileShare.Read);
        var start = new ProcessStartInfo(Environment.ProcessPath!) { CreateNoWindow = true, UseShellExecute = false };
        start.ArgumentList.Add("--caption-worker");
        start.ArgumentList.Add(id);
        using var worker = Process.Start(start) ?? throw new InvalidOperationException("worker failed to start");
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        try { await worker.WaitForExitAsync(limit.Token); }
        catch { Media.Stop(worker); throw; }
        Check(worker.ExitCode == 0 && File.ReadAllText(status) == "{}", "locked status file does not restart or terminate transcription");
        var text = File.ReadAllText(Path.Combine(folder, "result.srt"));
        Check(text.Contains("駅") && text.Contains("海"), "real caption result survives blocked progress updates");
    }
}
#endif


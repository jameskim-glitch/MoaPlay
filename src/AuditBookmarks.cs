#if AUDIT
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows.Automation;

namespace MoaPlay;

public static partial class UiAudit
{
    static async Task<Movie> ScenicMovie()
    {
        var directory = Path.Combine(outdir, "호숫가의 하루");
        Directory.CreateDirectory(directory);
        int[] tones = [2, 1, 5, 3];
        for (int i = 0; i < tones.Length; i++)
            MakeCover(Path.Combine(directory, $"take{i}.jpg"), tones[i]);
        string film = Path.Combine(directory, "아침부터 밤까지.mp4");
        string art = Path.Combine(directory, "표지.jpg");
        MakeCover(art, 7);
        // One silent movie, four two-second shots, cuts inside one long GOP.
        await RunSceneFF("-framerate", "1/2", "-i", Path.Combine(directory, "take%d.jpg"),
            "-vf", "fps=24,format=yuv420p", "-c:v", "libx264", "-g", "240", "-sc_threshold", "0", "-bf", "2", "-threads", "2", film);
        var info = await Media.Probe(film, default);
        Check(info.Duration == 8 && !info.Audio, "silent test film with four scenes is exactly eight seconds");
        return new()
        {
            FilePath = film, Title = "호숫가의 하루", Actors = ["하늘"], Tags = ["산책", "풍경"], Rating = 5,
            Cover = art, Duration = info.Duration, Width = info.Width, Height = info.Height, Plays = 6,
            Resume = 4.75, WatchedHere = true, LastPlayed = DateTime.UtcNow,
            Bookmarks = [new(0, null, "아침 햇살"), new(2.375, 3.875, "숲길을 걷는 시간"),
                new(4.25, null, "물결에 비친 노을"), new(6.5, null, "밤하늘과 소나무")]
        };
    }

    static Color Sky(ImageSource image)
    {
        var pixels = new FormatConvertedBitmap((BitmapSource)image, PixelFormats.Bgra32, null, 0);
        var bytes = new byte[4];
        pixels.CopyPixels(new Int32Rect(pixels.PixelWidth / 2, pixels.PixelHeight / 12, 1, 1), bytes, 4, 0);
        return Color.FromRgb(bytes[2], bytes[1], bytes[0]);
    }
    static int Distance(Color first, Color other) => Math.Abs(first.R - other.R) + Math.Abs(first.G - other.G) + Math.Abs(first.B - other.B);
    static async Task CheckBookmarkFrames(Movie m)
    {
        string path = m.FilePath;
        string[] oldCache = Directory.GetFiles(Paths.Cache, "*", SearchOption.AllDirectories);
        async Task<BitmapSource> At(double t) => (await Media.LoadScene(path, t, default)).Image ?? throw new InvalidDataException("frame missing " + t);
        var first = await At(0);
        var before = await At(1.999);
        var edge = await At(2);
        var after = await At(2.001);
        var last = await At(7.999);
        Check(first.IsFrozen && first.PixelWidth == 512 && first.PixelHeight == 288, "bounded immutable scene frame dimensions");
        Check(Distance(Sky(first), Sky(before)) < 15 && Distance(Sky(before), Sky(edge)) > 60 &&
            Distance(Sky(edge), Sky(after)) < 15, "1.999, 2.000 and 2.001 seconds select the correct sides of a hard cut");
        Check(Distance(Sky(last), Sky(await At(6.5))) < 15 && Distance(Sky(last), Sky(first)) > 80,
            "last playable frame at 7.999 seconds is from the final shot");
        Check(ReferenceEquals(first, await At(0)), "time zero is cached separately from a film cover");
        var simultaneous = await Task.WhenAll(At(2.375), At(2.375), At(2.375));
        Check(simultaneous.All(x => ReferenceEquals(x, simultaneous[0])), "matching bookmark times share one decode");
        Check(Directory.GetFiles(Paths.Cache, "*", SearchOption.AllDirectories).Order().SequenceEqual(oldCache.Order()), "viewing frames creates no files in the thumbnail folder");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        bool stopped = false;
        try { await Media.LoadScene(path, 0, cancelled.Token); }
        catch (OperationCanceledException) { stopped = true; }
        Check(stopped, "cancelled request never publishes a cached image");
        File.SetLastWriteTimeUtc(path, File.GetLastWriteTimeUtc(path).AddMinutes(1));
        Check(!ReferenceEquals(first, await At(0)), "file timestamp change invalidates a cached scene");
        var poster = await Media.LoadCard(m, default);
        Check(poster.Image != null && Distance(Sky(poster.Image), Sky(first)) > 90, "normal movie jacket remains distinct from the video frame");
        var unavailable = await Media.LoadScene(Path.Combine(outdir, "미연결 영상.mkv"), 2, default);
        Check(unavailable.Missing && unavailable.Image == null, "no substitute movie jacket for an unavailable file");
    }

    static bool Hits(FrameworkElement target, Button expected)
    {
        var point = new Point(target.ActualWidth * .5, target.ActualHeight * .5);
        for (var hit = target.InputHitTest(point) as DependencyObject; hit != null; hit = VisualTreeHelper.GetParent(hit))
            if (ReferenceEquals(hit, expected))
                return true;
        return false;
    }
    static async Task ClickBookmark(Shell shell, BookmarkTile tile, bool dialog = false)
    {
        SceneMark mark = tile.Entry.Mark;
        int views = tile.Entry.Movie.Plays;
        Check(Hits(tile.Frame, tile.Open) && Children<TextBlock>(tile.Open).Where(t => t.Text == mark.Name || t.Text == tile.Entry.Movie.DisplayTitle)
            .Count(t => Hits(t, tile.Open)) == 2, "frame, mark name and movie title share the direct playback button");
        async Task InspectPlayback()
        {
            await Dispatcher.Yield(DispatcherPriority.Normal);
            var viewer = shell.PlayerWindow ?? throw new InvalidOperationException("missing independent player");
            viewer.TestQuiet = true;
            try
            {
                await Until(() => viewer.engine?.Loaded == true && !viewer.engine.Paused && viewer.engine.Time >= mark.Start - .1,
                    "single click starts playback directly from " + mark.Name, 15000);
                var player = viewer.engine!;
                Check(player.Time < mark.Start + .92 && viewer.OwnedWindows.Count == 0 && viewer.Movie == tile.Entry.Movie,
                    "saved time beats resume and no picker appears");
                Check(viewer.Looping == mark.End.HasValue && viewer.loopEnd == mark.End, "saved interval has its own native loop state");
                if (mark.End.HasValue)
                {
                    Check(viewer.loopStart == mark.Start && Math.Abs(player.Number("ab-loop-b") - mark.End.Value) < .002, "range loads A and B in the player");
                    double prev = player.Time;
                    bool cycle = false;
                    for (int i = 0; i < 55 && !cycle; i++)
                    {
                        await Task.Delay(60);
                        cycle = player.Time < prev - .4 && player.Time >= mark.Start - .1;
                        prev = player.Time;
                    }
                    Check(cycle, "gallery range returns to its saved start automatically");
                }
                player.Paused = true;
                if (dialog)
                {
                    WithDialog(viewer, "북마크와 챕터", () => Press(viewer.sceneButton), sheet =>
                    {
                        var preview = FindSceneButton(sheet, "썸네일로 바로 재생  밤하늘");
                        Press(preview);
                    });
                    await Until(() => !player.Paused && player.Time >= 6.48 && player.Time < 7.45, "clicking a thumbnail in Ctrl+B plays even from pause", 5000);
                    player.Paused = true;
                }
            }
            finally { viewer.Close(); }
        }
        var task = InspectPlayback();
        Press(tile.Open);
        await task;
        Check(shell.Scope == Section.Bookmarks && tile.Entry.Movie.Plays == views, "return to gallery without an extra play count");
    }

    static async Task CheckBookmarkShelf(Shell shell, Library db)
    {
        var first = db.Items.Single();
        var movie = await ScenicMovie();
        await CheckBookmarkFrames(movie);
        db.Import([movie]);
        db.Settings.Muted = true;
        db.Settings.Resume = true;
        shell.Navigate(Section.Bookmarks);
        BookmarkTile[] Cards() => shell.Tiles.Children.OfType<BookmarkTile>().ToArray();
        async Task Ready(int n, string name) => await Until(() => Cards().Length == n && Cards().All(t => t.Frame.Picture.Source != null), name);
        await Ready(7, "seven scene entries render across two movies");
        Check(shell.VisibleBookmarks.Count == 7 && shell.VisibleItems.Count == 2 && shell.VisibleItems.Distinct().Count() == 2,
            "bulk operations keep distinct movies while gallery counts individual marks");
        var nav = Children<Button>(shell).Single(b => AutomationProperties.GetName(b) == "북마크");
        Check(Children<TextBlock>(nav).Any(t => t.Text == "7"), "sidebar displays the number of bookmarks");
        var filmCards = Cards().Where(t => t.Entry.Movie == movie).ToArray();
        Check(filmCards.Select(t => t.Entry.Mark).SequenceEqual(movie.Scenes) && filmCards.Select(t => Sky(t.Frame.Picture.Source)).Distinct().Count() == 4,
            "four different actual frames from one film in time order");
        Check(Cards().Where(t => t.Entry.Movie == first && t.Entry.Mark.Start == 2).Select(t => t.Frame.Picture.Source).Distinct().Count() == 1,
            "point and repeat starting together share the image");
        Check(movie.Resume == 4.75 && movie.Plays == 6 && !first.HasHistory, "browsing does not change resume or history");
        Check(new Filter("하늘 물결", Tag: "산책", Min: 6).ApplyBookmarks(db.Items, out var found).Count == 1 && found.Single() == movie,
            "combine actor, tag, play count and bookmark name");
        Check(new Filter("햇살 숲길").ApplyBookmarks(db.Items, out _).Count == 0, "search never combines two separate bookmark names");
        Check(new Filter("00:02.375").ApplyBookmarks(db.Items, out _).Single().Mark == movie.Scenes[1],
            "fractional time lookup selects only its own scene");
        shell.QueryBox.Text = "숲길";
        shell.Refresh();
        await Ready(1, "search by name keeps just the selected scene");
        Check(Cards().Single().Entry.Mark == movie.Scenes[1], "no unrelated marks from matching movie");
        shell.QueryBox.Text = "호숫가";
        shell.Refresh();
        await Ready(4, "movie title finds all of its marks");
        var strip = new RenderTargetBitmap((int)Math.Ceiling(Cards().Sum(t => t.ActualWidth) + 3 * 16),
            (int)Math.Ceiling(Cards()[0].ActualHeight), 96, 96, PixelFormats.Pbgra32);
        strip.Render(shell.Tiles);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(strip));
        using (var file = File.Create(Path.Combine(outdir, "58-scene-cards.png")))
            png.Save(file);
        await ClickBookmark(shell, Cards()[0], true);
        Check(shell.QueryBox.Text == "호숫가", "query survives closing a scene");
        await Ready(4, "scene images appear again after playback");
        await ClickBookmark(shell, Cards()[1]);
        shell.Width = 975;
        shell.Height = 756;
        shell.ChangeMode(true);
        await Ready(4, "compact list also displays each frame");
        await Task.Delay(240);
        Snap(shell, "59-scene-list");
        Check(Cards().All(t => t.ActualWidth > 620 && t.Frame.ActualWidth >= 170 && t.Frame.ActualHeight >= 96), "list keeps a full-size 16:9 thumbnail at narrow width");
        await ClickBookmark(shell, Cards()[3]);
        shell.Width = 1310;
        shell.Height = 820;
        shell.ChangeMode(false);
        shell.ClearFilters();
        await Ready(7, "card mode resumes after list playback");
        await Task.Delay(300);
        Snap(shell, "60-scene-library");
        shell.Navigate(Section.All);
        await Until(() => shell.Tiles.Children.OfType<VideoTile>().Count() == 2, "ordinary library still renders two video covers");
        Check(shell.VisibleBookmarks.Count == 0 && Children<Button>(shell).Any(b => b.ToolTip?.ToString() == "북마크 4개 열기"),
            "regular movie card keeps bookmark manager shortcut");
        await CheckBookmarkPages(shell, db, movie);
    }
    static async Task CheckBookmarkPages(Shell shell, Library db, Movie movie)
    {
        int oldSize = db.Settings.PageSize;
        var saved = movie.Scenes;
        db.Settings.PageSize = 24;
        db.StoreScenes(movie, Enumerable.Range(0, 31).Select(i => new SceneMark(i * .25, null, $"장면 {i:00}")));
        shell.Navigate(Section.Bookmarks);
        shell.ChangeMode(true);
        BookmarkTile[] Tiles() => shell.Tiles.Children.OfType<BookmarkTile>().ToArray();
        await Until(() => Tiles().Length == 24 && Tiles()[0].Frame.Picture.Source != null && shell.Scroller.ScrollableHeight > 1500,
            "one movie can span multiple pages");
        var head = Tiles()[0];
        Check(shell.VisibleBookmarks.Count == 34 && Tiles()[23].Entry.Mark.Name == "장면 23" && Tiles()[23].Frame.Picture.Source == null,
            "offscreen list items wait until their viewport is near");
        shell.Scroller.ScrollToBottom();
        await Until(() => head.Frame.Picture.Source == null && Tiles()[23].Frame.Picture.Source != null,
            "scroll releases distant images and fetches the last row");
        var last = Tiles()[23];
        Press(FindSceneButton(shell, "다음 페이지"));
        await Until(() => Tiles().Length == 10 && Tiles()[0].Frame.Picture.Source != null && shell.Scroller.VerticalOffset < 1, "next page starts at the top and contains the remaining bookmarks");
        Check(Tiles()[0].Entry.Mark.Name == "장면 24" && Tiles()[6].Entry.Mark.Name == "장면 30",
            "no duplicate or skipped marks when a movie spans pages");
        Press(last.Open);
        Check(shell.OwnedWindows.Count == 0 && shell.PlayerWindow == null, "detached cards cannot open outdated positions");
        Press(FindSceneButton(shell, "이전 페이지"));
        await Until(() => Tiles().Length == 24 && Tiles()[0].Entry.Mark.Name == "장면 00", "previous page returns to the first saved scene");
        for (int i = 0; i < 5; i++)
        {
            shell.Scroller.ScrollToVerticalOffset(i % 2 == 0 ? shell.Scroller.ScrollableHeight : 0);
            await Task.Delay(25);
        }
        shell.QueryBox.Text = "장면 27";
        shell.Refresh();
        await Until(() => Tiles().Length == 1 && Tiles()[0].Frame.Picture.Source != null, "filtering interrupts prior page reads");
        var wanted = Tiles().Single();
        var expected = (await Media.LoadScene(movie.FilePath, 6.75, default)).Image;
        Check(wanted.Entry.Mark.Start == 6.75 && ReferenceEquals(wanted.Frame.Picture.Source, expected), "fast scroll cannot replace filtered picture with a stale result");
        db.StoreScenes(movie, [new(.5, null, "장면 27")]);
        shell.Refresh(false);
        await Until(() => Tiles().Length == 1 && Tiles()[0].Frame.Picture.Source != null, "edited time reloads the frame");
        Check(Tiles()[0].Entry.Mark.Start == .5 && Distance(Sky(Tiles()[0].Frame.Picture.Source), Sky(expected!)) > 75,
            "frame follows edited time under the same name");
        db.StoreScenes(movie, saved);
        shell.Refresh(false);
        Check(Tiles().Length == 0 && shell.VisibleItems.Count == 0, "deleted bookmark drops out of active search");
        shell.ClearFilters();
        shell.ChangeMode(false);
        db.Settings.PageSize = oldSize;

        string absent = Path.Combine(outdir, "오프라인", "옮겨진 영상.mp4");
        var lost = new Movie { FilePath = absent, Title = "연결 확인", Cover = movie.Cover, Bookmarks = [new(.5, null, "비어 있는 위치")] };
        db.Import([lost]);
        shell.QueryBox.Text = "연결 확인";
        shell.Refresh();
        await Until(() => lost.Unavailable && Tiles().Length == 1 && Children<TextBlock>(Tiles().Single()).Any(x => x.Text == "파일 연결 필요"),
            "missing original keeps a labeled bookmark in place of an unrelated poster");
        Check(Tiles().Single().Frame.Picture.Source == null && !lost.HasHistory && lost.Scenes.Length == 1, "unavailable bookmark keeps metadata and history untouched");
        Directory.CreateDirectory(Path.GetDirectoryName(absent)!);
        File.Copy(movie.FilePath, absent);
        shell.Refresh(false);
        await Until(() => !lost.Unavailable && Tiles()[0].Frame.Picture.Source != null, "returning media restores the actual scene picture");
        Check(new Filter(Scope: Section.Offline).Apply(db.Items).Count == 0, "restored movie leaves offline section");
        // A reconnected copy can be shorter than the original. Never turn the
        // paused warning into a new resume point or an unsolicited replay.
        lost.WatchedHere = true;
        lost.Resume = 4;
        lost.Plays = 9;
        db.StoreScenes(lost, [new(1, 20, "짧아진 영상")]);
        db.Save(lost);
        var view = new Viewer(shell, lost, bookmark: lost.Scenes[0]) { TestQuiet = true };
        Hide(view, 1024, 700);
        view.Show();
        try
        {
            await Until(() => view.engine?.Loaded == true && view.timeline.Maximum >= 8, "shorter replacement file finishes loading");
            Check(view.engine!.Paused && !view.Looping && Children<TextBlock>(view).Any(t => t.Text.StartsWith("영상 길이가 바뀌었습니다")),
                "invalid saved range pauses with an edit hint");
        }
        finally { view.Close(); }
        Check(lost.Plays == 9 && lost.Resume == 4 && lost.Scenes[0].End == 20, "out-of-bounds bookmark preserves the old viewing position and saved interval");
        shell.Navigate(Section.All);
    }
}
#endif

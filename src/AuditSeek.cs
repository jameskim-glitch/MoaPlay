#if AUDIT
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
namespace MoaPlay;

// Route mouse events through the real template and class handlers. Synthetic
// coordinates keep the test independent of the desktop cursor on a hidden window.
internal interface ITestSeekPoint
{
    double X
    {
        get;
    }
}
public static partial class UiAudit
{
    sealed class ButtonAt(double x) : MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left), ITestSeekPoint
    {
        public double X => x;
    }
    sealed class MoveAt(double x) : MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount), ITestSeekPoint
    {
        public double X => x;
    }

    static bool SeekPointer(Viewer player, string action, double fraction, double y = .5)
    {
        var bar = player.timeline;
        var track = (Track)bar.Template.FindName("PART_Track", bar);
        double width = track.Thumb.ActualWidth;
        double x = width * .5 + (bar.ActualWidth - width) * fraction;
        UIElement? hit = bar.IsMouseCaptured ? bar : bar.InputHitTest(new Point(x, bar.ActualHeight * y)) as UIElement;
        if (hit == null)
            throw new InvalidOperationException("missing timeline hit target " + fraction);
        MouseEventArgs input = action switch
        {
            "down" => new ButtonAt(x) { RoutedEvent = Mouse.PreviewMouseDownEvent },
            "up" => new ButtonAt(x) { RoutedEvent = Mouse.PreviewMouseUpEvent },
            _ => new MoveAt(x) { RoutedEvent = Mouse.PreviewMouseMoveEvent }
        };
        hit.RaiseEvent(input);
        return input.Handled;
    }
    static void SendSeekKey(Viewer player, Key key)
    {
        var e = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(player), Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        player.RaiseEvent(e);
        if (!e.Handled)
            throw new InvalidOperationException("key not handled " + key);
    }
    public static async void SeekRun(App app)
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
            db = new Library();
            db.Settings.AutoCatalog = false;
            db.Settings.Preview = false;
            db.Settings.TimelinePreview = true;
            var film = new Movie { FilePath = Path.Combine(AppContext.BaseDirectory, "Sample", "바다로 가는 기차.mp4"), Title = "바다로 가는 기차", Duration = 0 };
            db.Import([film]);
            shell = new Shell(db);
            Hide(shell);
            shell.Show();
            viewer = new Viewer(shell, film, true) { TestQuiet = true };
            Hide(viewer);
            viewer.Show();
            await Until(() => viewer.engine?.Loaded == true && viewer.engine.Duration > 9, "sample loaded for seek checks", 14000);
            await Task.Delay(380);
            await TestTimeline(viewer, db);
            viewer.Close();
            viewer = null;
            await LongSeek(shell, db);
            using (var verify = new Library())
            {
                Check(verify.Settings.TimelinePreview == true && !verify.Settings.Preview,
                    "scene preview preference survives reload independently of card previews");
                var saved = verify.Items.Single(m => m.FilePath.EndsWith("01h.mkv", StringComparison.OrdinalIgnoreCase));
                Check(Math.Abs(saved.Resume - 3724 * .68) < .55 && saved.Plays <= 1 && saved.WatchedHere,
                    "resume position survives reloading the database");
            }
            Check(!File.Exists(Path.Combine(Paths.Root, "errors.log")), "no unexpected timeline or thumbnail errors");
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
    static async Task LongSeek(Shell shell, Library db)
    {
        const double expected = 3724;
        string videoFile = Path.Combine(outdir, "긴 탐색 시험 01h.mkv");
        using (var process = Media.Launch(Paths.Ffmpeg, "-nostdin", "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=96x54:rate=4", "-t", "3724", "-threads", "1", "-c:v", "mpeg4", "-g", "40", "-q:v", "7", "-an", "-y", videoFile))
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            try
            {
                await process.WaitForExitAsync(deadline.Token);
            }
            catch { Media.Stop(process); throw; }
            if (process.ExitCode != 0)
                throw new InvalidOperationException("test pattern failed with code " + process.ExitCode);
        }
        var film = new Movie { FilePath = videoFile, Duration = 0, Title = "긴 탐색 시험" };
        db.Import([film]);
        db.Settings.TimelinePreview = true;
        var window = new Viewer(shell, film, true) { TestQuiet = true };
        Hide(window, 1280, 820);
        window.Show();
        try
        {
            var bar = window.timeline;
            await Until(() => window.engine?.Loaded == true && bar.Maximum > 3600, "open hour-long MKV without pre-scanned duration", 14000);
            var p = window.engine!;
            double d = p.Duration;
            Check(Math.Abs(d - expected) < .35 && Math.Abs(bar.Maximum - d) < .1, "timeline matches long movie duration");
            async Task At(double fraction, string name)
            {
                await Task.Delay(430);
                Log(name + " / engine " + Media.Num(p.Time) + "s / UI " + Media.Num(bar.Value) + "s");
                await Until(() => Math.Abs(p.Time - d * fraction) < .55 && Math.Abs(bar.Value - p.Time) < .55 && !bar.IsMouseCaptured, name, 4400);
            }
            SeekPointer(window, "move", .112);
            await Task.Delay(220);
            SeekPointer(window, "move", .985);
            await Until(() => window.thumbImage.Source != null && window.hoverTime.Text == Times.Clock(d * .985), "hour-long preview replaces previous request and formats hours", 6000);
            SeekPointer(window, "move", 1);
            await Until(() => window.thumbImage.Source != null && window.hoverTime.Text == Times.Clock(d), "end preview works on a four-frame-per-second movie", 6000);
            SeekPointer(window, "down", .6);
            SeekPointer(window, "move", .91);
            SeekPointer(window, "up", .985);
            await At(.985, "seek into the second hour");
            Check(p.Paused && Math.Abs(p.Time - d * .985) < .35 && window.thumbImage.Source == null, "pause preserved after long drag and thumbnail dismissed");
            SendSeekKey(window, Key.D1);
            await At(.1, "seek back to ten percent");
            var timeButton = Children<Button>(window).Single(b => b.ToolTip?.ToString()?.Contains("Ctrl+G") == true);
            WithDialog(window, "시간으로 이동", () => Press(timeButton), sheet =>
            {
                var input = Children<TextBox>(sheet.Body).Single();
                var go = sheet.Commands.Children.OfType<Button>().Last();
                Check(go.IsDefault && p.Paused && input.Text == Times.Clock(p.Time), "time entry opens at the current point and accepts Enter");
                Snap(sheet, "45-seek-dialog");
                input.Text = "10:65";
                Press(go);
                Check(sheet.IsVisible && sheet.Warning.Text.Length > 0, "reject invalid seconds without moving");
                input.Text = "1:02:05";
                Press(go);
                Check(sheet.IsVisible && sheet.Warning.Text.Length > 0, "reject timestamp beyond movie length");
                input.Text = "1:01:07.5";
                Press(go);
            });
            await At(3667.5 / d, "typed time seeks to hours, minutes and fractional seconds");
            Check(p.Paused, "typed seek stays paused");
            var hourFrame = await Media.LoadScene(videoFile, 3667.5, default);
            var endFrame = await Media.LoadScene(videoFile, 3723.999, default);
            Check(hourFrame.Image?.IsFrozen == true && endFrame.Image?.IsFrozen == true && !ReferenceEquals(hourFrame.Image, endFrame.Image),
                "low frame rate MKV returns different scene frames in hour two and at its final millisecond");
            WithDialog(window, "시간으로 이동", () => Press(timeButton), sheet =>
            {
                Children<TextBox>(sheet.Body).Single().Text = "90";
                Press(sheet.Commands.Children.OfType<Button>().Last());
            });
            await At(90 / d, "typed seconds as an absolute position");
            SendSeekKey(window, Key.End);
            await At(1, "End reaches last frame of long movie");
            SendSeekKey(window, Key.Home);
            await At(0, "Home works after end of long movie");
            Check(film.Plays == 0 && !film.WatchedHere && p.Paused, "scrubbing in caption editor does not create viewing history");
            p.Paused = false;
            await Until(() => p.Time >= 2.25, "real playback advances after paused scrub", 6500);
            WithDialog(window, "시간으로 이동", () => Press(timeButton), sheet =>
            {
                Check(p.Paused, "time dialog pauses running playback");
                Children<TextBox>(sheet.Body).Single().Text = "12:30";
                Press(sheet.Commands.Children.OfType<Button>().First());
            });
            Check(!p.Paused && p.Time < 15, "cancel restores running state without jumping");
            WithDialog(window, "시간으로 이동", () => Press(timeButton), sheet =>
            {
                Children<TextBox>(sheet.Body).Single().Text = "12:30";
                Press(sheet.Commands.Children.OfType<Button>().Last());
            });
            await Until(() => !p.Paused && p.Time >= 749.9 && p.Time < 755, "typed minutes and seconds restore playback", 5000);
            SeekPointer(window, "down", .5);
            SeekPointer(window, "up", .68);
            window.Close();
            Check(Math.Abs(film.Resume - d * .68) < .55 && film.WatchedHere && film.Plays <= 1, "close immediately after seek saves the chosen resume point without another play");
            var reopened = new Viewer(shell, film, true) { TestQuiet = true };
            Hide(reopened, 960, 640);
            reopened.Show();
            try
            {
                await Until(() => reopened.engine?.Loaded == true && Math.Abs(reopened.engine.Time - d * .68) < .55 && Math.Abs(reopened.timeline.Value - d * .68) < .55, "reopened player actually resumes at released position", 12000);
                Check(reopened.engine!.Paused && film.Plays <= 1, "reopen does not inflate play count");
                Snap(reopened, "44-long-seek");
            }
            finally { reopened.Close(); }
        }
        finally { if (window.IsVisible) window.Close(); }
    }
    static async Task TestTimeline(Viewer window, Library db)
    {
        var p = window.engine!;
        var bar = window.timeline;
        double duration = p.Duration;
        async Task At(double fraction, string name)
        {
            await Task.Delay(400);
            Log(name + " / engine " + Media.Num(p.Time) + "s / UI " + Media.Num(bar.Value) + "s");
            await Until(() => Math.Abs(p.Time - duration * fraction) < .16 && Math.Abs(bar.Value - p.Time) < .15 && !bar.IsMouseCaptured, name, 3500);
        }
        void Click(double ratio, double y = .5)
        {
            if (!SeekPointer(window, "down", ratio, y) || !bar.IsMouseCaptured)
                throw new InvalidOperationException("press did not reach the player");
            if (!SeekPointer(window, "up", ratio, y))
                throw new InvalidOperationException("release did not reach the player");
        }
        var vol = Children<Slider>(window).Single(s => s != bar);
        Check(!bar.IsMoveToPointEnabled && vol.IsMoveToPointEnabled && p.Paused && Math.Abs(bar.Maximum - duration) < .01,
            "playback and volume controls have independent click ownership");
        Click(.63);
        await At(.63, "paused click on unfilled track");
        Check(p.Paused && window.Movie.Plays == 0, "seek preserves pause and play count");
        Click(.22);
        await At(.22, "click on filled track");
        Click(.67, .1);
        await At(.67, "wide hit target above the thin track");
        SeekPointer(window, "down", .67);
        SeekPointer(window, "move", .40);
        await Task.Delay(340);
        Check(bar.IsMouseCaptured && Math.Abs(bar.Value - .40 * duration) < .13 && Math.Abs(p.Time - .67 * duration) < .13,
            "dragging the thumb previews without committing or snapping back");
        SeekPointer(window, "up", .18);
        await At(.18, "mouse release coordinate wins over last move");
        SeekPointer(window, "down", .81);
        SeekPointer(window, "move", .95);
        SendSeekKey(window, Key.Escape);
        await At(.18, "Escape during drag cancels and keeps the viewer open");
        SeekPointer(window, "down", .51);
        bar.ReleaseMouseCapture();
        await At(.18, "lost capture cancels without unexpected jump");
        SeekPointer(window, "down", .46);
        SeekPointer(window, "up", -.2);
        await At(0, "release past the start clamps to zero");
        Click(.25);
        Click(.51);
        Click(.79);
        Click(.39);
        await At(.39, "last rapid click wins");
        SendSeekKey(window, Key.D5);
        await At(.5, "row digit jumps to half");
        SendSeekKey(window, Key.NumPad2);
        await At(.2, "keypad digit jumps to twenty percent");
        SendSeekKey(window, Key.Home);
        await At(0, "Home returns to zero");
        SendSeekKey(window, Key.Right);
        await At(5 / duration, "keyboard still steps five seconds forward");
        SendSeekKey(window, Key.Left);
        await At(0, "keyboard five seconds backward");
        Check(p.Paused && window.Movie.Plays == 0, "mouse and keyboard seeks never inflate watch count");
        int beforeHover = window.PreviewDecodes;
        SeekPointer(window, "move", .62);
        await Until(() => window.thumbImage.Source != null, "dwell decodes a preview frame", 6000);
        var frame = window.thumbImage.Source!;
        Check(frame.Width > 0 && window.hoverTime.Text == Times.Clock(duration * .62) && p.Paused && p.Time < .12, "preview is independent of playback");
        var bubble = window.seekBubble!;
        var size = new Size(bubble.Width, bubble.Height);
        bubble.Measure(size);
        bubble.Arrange(new Rect(size));
        Snap(bubble, "43-seek-tip");
        // The earlier drag may already have filled the cache at 40%. Wait
        // for this strip, including the exact next sample, before testing a hit.
        long startKey = window.RequestedFrame;
        await Until(() => Enumerable.Range(0, 4).All(i => window.HasCachedFrame(startKey + i)),
            "hover warms four consecutive frames at the requested position", 6000);
        Check(window.PreviewDecodes == beforeHover + 1, "one decode warms adjacent timeline samples");
        int requests = window.PreviewDecodes;
        SeekPointer(window, "move", .62 + .105 / duration);
        Check(window.thumbImage.Source != null && window.PreviewDecodes == requests &&
            window.PresentedFrame == window.RequestedFrame, "nearby hover is an exact in-memory hit");
        for (int i = 0; i < 40; i++) SeekPointer(window, "move", .12 + i * .007);
        await Until(() => window.thumbImage.Source != null && window.PresentedFrame == window.RequestedFrame,
            "rapid motion coalesces to the last requested frame", 6000);
        Check(window.PreviewDecodes <= requests + 2 && p.Time < .12 && p.Paused,
            "bounded decode starts with no changes to playback");
        window.HideSeekPreview();
        SeekPointer(window, "move", .62);
        Check(ReferenceEquals(frame, window.thumbImage.Source), "same preview uses memory cache");
        db.Settings.TimelinePreview = false;
        SeekPointer(window, "move", .41);
        await Task.Delay(400);
        Check(window.thumbImage.Source == null && window.hoverTime.Text == Times.Clock(duration * .41), "preview off keeps timestamp available");
        window.HideSeekPreview();

        double panelWidth = bar.ActualWidth;
        SendSeekKey(window, Key.F11);
        await Task.Delay(250);
        Check(window.right.Visibility == Visibility.Collapsed && bar.ActualWidth > panelWidth, "theater mode expands timeline");
        Click(.32);
        await At(.32, "seek after toggling theater mode");
        SeekPointer(window, "down", .32);
        SeekPointer(window, "move", .54);
        SeekPointer(window, "up", .48);
        await At(.48, "drag with theater layout");
        SendSeekKey(window, Key.Escape);
        await Task.Delay(250);
        Check(window.right.Visibility == Visibility.Visible && Math.Abs(bar.ActualWidth - panelWidth) < 2, "leaving theater restores caption panel and track");
        window.Width = 960;
        window.Height = 630;
        await Task.Delay(240);
        Click(.75);
        await At(.75, "seek when the subtitle editor narrows the player");
        SendSeekKey(window, Key.C);
        await Task.Delay(260);
        Click(.35);
        await At(.35, "seek after closing subtitle panel");
        p.Paused = false;
        await Task.Delay(320);
        Click(.66);
        await Until(() => !p.Paused && p.Time > .64 * duration, "click while playing resumes from requested time");
        SeekPointer(window, "down", .56);
        SeekPointer(window, "move", .37);
        await Task.Delay(280);
        Check(p.Paused, "drag pauses transport during preview");
        double last = p.Time;
        SendSeekKey(window, Key.Escape);
        Check(!p.Paused && !bar.IsMouseCaptured && Math.Abs(p.Time - last) < .4, "cancelling a running drag restores the original state");
        SeekPointer(window, "down", .56);
        SeekPointer(window, "up", .15);
        await Until(() => !p.Paused && p.Time >= duration * .14 && p.Time < duration * .3, "drag release restores playing state at new point");
        p.Paused = true;
        await Task.Delay(260);
        SeekPointer(window, "down", .61);
        SeekPointer(window, "up", 1.5);
        await At(1, "release beyond end clamps to final frame");
        Click(.49);
        await At(.49, "can seek backwards after reaching end");
    }
}
#endif

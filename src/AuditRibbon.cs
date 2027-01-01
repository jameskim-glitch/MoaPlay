#if AUDIT
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
namespace MoaPlay;

public static partial class UiAudit
{
    public static async void RibbonRun(App app)
    {
        if (!Path.IsPathFullyQualified(outdir) || Directory.Exists(Paths.Root)) { app.Shutdown(2); return; }
        app.DispatcherUnhandledException += (_, e) => { Log("UNHANDLED " + e.Exception); e.Handled = true; app.Shutdown(4); };
        int code = 1;
        try
        {
            Paths.Init();
            using var db = new Library();
            var pref = db.Settings;
            pref.AutoUpdates = pref.AutoCatalog = pref.AutoProfiles = pref.Preview = pref.FolderTag = false;
            pref.Resume = pref.Muted = true;
            Check(VideoTile.CoverPoint(new(70, 50), 100, 100, 60, true) == null &&
                VideoTile.CoverPoint(new(75, 91), 100, 100, 60, true) == 45 &&
                VideoTile.CoverPoint(new(75, 60), 100, 100, 60, true) == null &&
                VideoTile.CoverPoint(new(75, 93), 100, 100, 60, false) == null, "only a release inside the enabled lower band seeks");
            var a = DemoClip("기차 여행_CD1", outdir, 1);
            var b = DemoClip("기차 여행_CD2", outdir, 2);
            var c = DemoClip("기차 여행_CD3", outdir, 3);
            var d = DemoClip("산책_720p", outdir, 4);
            var e = DemoClip("산책_1080p", outdir, 5);
            e.Height = 1080;
            d.Height = 720;
            a.Bookmarks = [new(1, null, "출발") { Stars = 2, Saved = DateTime.Today }, new(3, 4, "갈림길") { Stars = 4, Saved = DateTime.Today.AddDays(-1) }];
            b.AutoChapters = [1.5, 6.2];
            c.Bookmarks = [new(2, null, "다시 만난 바다") { Stars = 5, Tags = "해변", Actors = "윤하늘", Saved = DateTime.Today.AddDays(-2) }];
            db.Import([a, b, c, d, e]);
            db.SaveGroups([GroupSuggestions.New([b, c, a], true), GroupSuggestions.New([d, e], false)]);
            var clips = new Filter(Scope: Section.Bookmarks) { Scene = new(Order: SceneOrder.Stars) };
            var pick = clips.ApplyBookmarks(db.Items, out _);
            Check(pick.Select(x => x.Mark.Stars).SequenceEqual([5, 4, 2]) &&
                (clips with { Scene = new(Order: SceneOrder.Newest) }).ApplyBookmarks(db.Items, out _)[0].Mark.Name == "출발", "independent scene order");
            var targets = pick.Take(2).Select(x => ShelfItem.From(x.Movie, x.Mark)).ToArray();
            Check(db.LabelScenes(targets, "풍경, 바다, 풍경", "이하늘", false) == 2 && a.Scenes[0].Tags == "" && a.Tags.Length == 0 && c.Actors.Length == 0, "batch labels respect scope");
            Check((clips with { Query = "#풍경" }).ApplyBookmarks(db.Items, out _).Count == 2 &&
                (clips with { Scene = new(Tags: "해변, 풍경", Actors: "윤하늘") }).ApplyBookmarks(db.Items, out _).Single().Movie == c &&
                (clips with { Query = "출발 #풍경" }).ApplyBookmarks(db.Items, out _).Count == 0, "one mark must meet every term");
            var batch = db.ChangeBatches()[0];
            var shell = new Shell(db);
            Hide(shell);
            shell.Show();
            try
            {
                await Until(() => shell.VisibleItems.Count == 5, "ready");
                shell.Navigate(Section.Bookmarks);
                var search = await OpenTestSheet(shell, "장면 필터와 정렬", () => Press(BatchButton(shell, "장면 필터와 정렬")));
                Children<TextBox>(search).First().Text = "풍경";
                Children<ComboBox>(search).First().SelectedIndex = 4;
                Children<ComboBox>(search).Skip(1).First().SelectedIndex = 1;
                Snap(search, "mark-filter");
                Press(BatchButton(search, "적용"));
                await Until(() => shell.VisibleBookmarks.Count == 2 && shell.VisibleBookmarks.All(m => m.Mark.Stars >= 4), "apply scene filters");
                var smart = new SmartList(Guid.NewGuid().ToString("N"), "좋아하는 풍경", shell.SmartCriteria());
                db.SaveSmartLists([smart]);
                shell.StartList(smart);
                await Until(() => c.Scenes[0].Plays == 1, "scene starts exactly once");
                shell.PlayerWindow!.SkipList(1);
                await Until(() => a.Scenes[1].Plays == 1, "second scene starts once");
                shell.PlayerWindow!.Close();
                Check(c.Plays + a.Plays == 0 && a.Resume + c.Resume == 0, "scene playlist never changes video history");
                db.UndoBatch(batch);
                Check(a.Scenes[1].Tags == "" && c.Scenes[0].Tags == "해변" && a.Scenes[1].Plays == 1, "label undo preserves new play count");
                db.ChangeHistory([a, c], WatchChange.Clear);
                Check(a.Scenes[1].Plays + c.Scenes[0].Plays == 0 && c.Scenes[0].Actors == "윤하늘", "clear plays without labels");
                shell.Navigate(Section.All);
                shell.PlayCard(a);
                await Until(() => shell.PlayerWindow is { engine.Loaded: true, PartsMap.Length: 3, timeline.Maximum: > 30 }, "unified three part bar");
                var p = shell.PlayerWindow!;
                p.engine!.Paused = true;
                await Until(() => p.Trail.Headers.Count == 3 && Math.Abs(p.PartsMap![1].Duration - a.Duration) < .1,
                    "refresh stale durations before mapping later files");
                var spans = p.PartsMap!;
                Check(p.Locate(spans[1].Offset).Movie == b && p.Locate(spans[1].Offset - .001).Movie == a, "boundary belongs to next part");
                Check(p.HoverName(spans[2].Offset + 2).Contains("다시 만난 바다") && p.BarChapters.Any(x => Math.Abs(x.Start - spans[1].Offset - 1.5) < .01), "bookmarks and chapters translated to work time");
                double width = p.timeline.ActualWidth;
                p.WheelAt(width / 2, 1, ModifierKeys.Control);
                double half = p.SpanDuration / 2;
                Check(p.timeline.Minimum > 0 && Math.Abs(p.timeline.Maximum - p.timeline.Minimum - half) < .01, "anchor zoom");
                p.WheelAt(width / 2, 1, ModifierKeys.Shift);
                Check(Math.Abs(p.AdjustedPoint(width / 2) - half - .1) < .005 && p.engine.Time < 1, "fine preview does not move decoder");
                p.RangeZoom(0, 0);
                p.Go(2);
                p.Go(4);
                p.Go(6);
                p.StepHistory(false);
                p.StepHistory(false);
                await Until(() => Math.Abs(p.engine.Time - 2) < .12, "multi-step back");
                p.StepHistory(true);
                await Until(() => Math.Abs(p.engine.Time - 4) < .12, "step forward");
                p.UpdateLayout();
                Snap(p, "unified");
                var fraction = (spans[2].Offset + 2) / p.SpanDuration;
                Check(SeekPointer(p, "down", fraction) && SeekPointer(p, "up", fraction), "real drag from part 1 to part 3");
                await Until(() => shell.PlayerWindow is { engine.Loaded: true, engine.Paused: true } next && next.Movie == c && Math.Abs(next.engine.Time - 2) < .2, "preserve pause and local time");
                p = shell.PlayerWindow!;
                await Until(() => p.PartsMap?.Length == 3, "new part maps");
                p.StepHistory(false);
                await Until(() => shell.PlayerWindow is { engine.Loaded: true, engine.Paused: true } next && next.Movie == a && Math.Abs(next.engine.Time - 4) < .2, "back across files");
                p = shell.PlayerWindow!;
                var board = await OpenTestSheet(p, "장면 한눈에 보기", p.OpenOverview);
                var mode = Children<ComboBox>(board).First();
                mode.SelectedIndex = 2;
                await Until(() => Children<SceneFrame>(board).Count(t => t.Picture.Source != null) == 3, "frames across parts");
                Snap(board, "marks");
                Press(Children<Button>(board).First(bn => bn.ToolTip is string s && s.Contains("다시 만난 바다")));
                await Until(() => shell.PlayerWindow is { engine.Loaded: true, engine.Paused: false } next && next.Movie == c, "overview jumps into third file playing");
                shell.PlayerWindow!.Close();
                shell.PlayCard(e);
                await Until(() => shell.PlayerWindow is { engine.Loaded: true } next && next.Movie == e, "open version");
                p = shell.PlayerWindow!;
                p.engine!.Paused = true;
                p.Go(3.2);
                await Until(() => Math.Abs(p.engine.Time - 3.2) < .12, "version source time");
                var versions = await OpenTestSheet(p, "재생 버전 변경", p.ChooseVersion);
                Snap(versions, "versions");
                var option = Children<Button>(versions).Single(btn => btn.ToolTip?.ToString() == d.Name);
                if (Viewer.DifferentCut(e.Duration, d.Duration))
                {
                    var confirmation = await OpenTestSheet(versions, "재생 길이 확인", () => Press(option));
                    Press(BatchButton(confirmation, "전환"));
                }
                else Press(option);
                await Until(() => shell.PlayerWindow is { engine.Loaded: true, engine.Paused: true } next && next.Movie == d && Math.Abs(next.engine.Time - 3.2) < .18, "quality switch keeps time and pause");
                Check(db.GroupFor(d.Key)!.Primary == e.Key && Viewer.DifferentCut(10, 14) && !Viewer.DifferentCut(95, 95.1), "warn about different cuts and preserve primary");
            }
            finally { shell.PlayerWindow?.Close(); shell.Close(); }
            Log("PASS");
            code = 0;
        }
        catch (Exception ex) { Log("FAILED " + ex); }
        finally { app.Shutdown(code); }
    }

}
#endif

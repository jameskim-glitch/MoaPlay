#if AUDIT
using System.Windows;
using System.Windows.Controls;
using System.Diagnostics;
namespace MoaPlay;

public partial class Viewer
{
    internal void TestSpeed(double speed) => speeds.SelectedIndex = Array.IndexOf(SpeedValues, speed);
    internal double StartAt => start;
    internal bool WaitingForNext => dueNext;
}
public static partial class UiAudit
{
    public static async void PlaybackOrderRun(App app)
    {
        if (!Path.IsPathFullyQualified(outdir) || Directory.Exists(Paths.Root)) { app.Shutdown(2); return; }
        app.DispatcherUnhandledException += (_, e) => { Log("UNHANDLED " + e.Exception); e.Handled = true; app.Shutdown(4); };
        int code = 1;
        try
        {
            Paths.Init();
            using var db = new Library();
            var prefs = db.Settings;
            prefs.AutoUpdates = prefs.AutoCatalog = prefs.AutoProfiles = prefs.Preview = false;
            prefs.Resume = prefs.Muted = true;
            var a = DemoClip("01 하늘 열차", outdir, 1);
            var b = DemoClip("02 바다로 가는 기차", outdir, 2);
            var d = DemoClip("03 호숫가의 아침", outdir, 3);
            a.Bookmarks = [new(1, 2, "첫 터널") { Stars = 5, Note = "첫 장면" }, new(4, 5, "두 번째 터널"), new(8, 9.4, "세 번째 터널")];
            b.Bookmarks = [new(2, null, "호숫가의 산책"), new(3.75, 5, "저녁노을")];
            db.Import([a, b, d]);
            var plan = new SmartList(Guid.NewGuid().ToString("N"), "주말 영화", new Filter(Sort: Order.Title));
            var clips = new SmartList(Guid.NewGuid().ToString("N"), "열차의 터널", new Filter(Query: "터널", Scope: Section.Bookmarks, Sort: Order.Title));
            db.SaveSmartLists([plan, clips]);
            var shell = new Shell(db);
            Hide(shell);
            shell.Show();
            await Until(() => shell.VisibleItems.Count == 3, "library ready");
            try
            {
                async Task<Viewer> At(int n)
                {
                    await Until(() => shell.PlayerWindow is { engine.Loaded: true } p && p.PlayingList?.Index == n, "play item " + n, 12000);
                    return shell.PlayerWindow!;
                }
                shell.StartList(plan);
                var p = await At(0);
                p.engine!.Paused = true;
                p.ToggleMini();
                p.TestSpeed(1.5);
                p.Zoom(.75);
                p.Width = 495;
                p.Height = 355;
                p.SkipList(1);
                p = await At(1);
                p.engine!.Paused = true;
                Check(p.Mini && p.Topmost && p.Width == 495 && p.Height == 355 && p.engine.Number("speed") == 1.5 &&
                    p.engine.Number("video-zoom") == .75, "manual next retains mini window, speed and zoom");
                p.Go(8);
                await Until(() => p.engine.Time >= 7.8, "prepare auto end");
                var sheet = await OpenTestSheet(shell, "스마트 재생목록", shell.OpenSmartLists);
                p.engine.Paused = false;
                await Until(() => p.WaitingForNext, "defer while library dialog open");
                await Task.Delay(420);
                Check(shell.PlayerWindow == p && p.PlayingList?.Index == 1, "preserve list under prompt");
                sheet.Close();
                p = await At(2);
                p.engine!.Paused = true;
                Check(p.Mini && p.Topmost && p.engine.Number("speed") == 1.5 && p.Movie == d, "deferred next exactly once with mini view");
                p.ToggleMini();
                p.TestSpeed(1.75);
                p.ToggleFullscreen();
                p.SkipList(-1);
                p = await At(1);
                p.engine!.Paused = true;
                Check(p.InTheater && p.engine.Number("speed") == 1.75, "full screen retained with speed");
                p.ToggleFullscreen();
                prefs.RememberPlayer = true;
                p.Close();
                shell.OpenMovie(d, start: 0);
                await Until(() => shell.PlayerWindow?.engine?.Loaded == true, "manual open");
                p = shell.PlayerWindow!;
                p.engine!.Paused = true;
                Check(p.engine.Number("speed") == 1.75 && p.engine.Number("video-zoom") == .75, "opt-in restore independent from playlist");
                prefs.RememberPlayer = false;
                p.Close();
                shell.StartList(plan);
                p = await At(0);
                Check(!p.Mini && p.engine!.Number("speed") == 1, "opt out independent opening");
                p.Go(8);
                await Until(() => p.engine!.Time > 7.8, "queue cancellation near end");
                var stats = await OpenTestSheet(shell, "추천 및 통계", () => Press(BatchButton(shell, "추천 및 통계")));
                await Until(() => p.WaitingForNext, "second deferred advance");
                Press(BatchButton(p, "연속 재생 해제"));
                stats.Close();
                await Task.Delay(620);
                Check(p.PlayingList == null && shell.PlayerWindow == p, "cancel pending advance while library dialog is open");
                p.Close();

                async Task<Movie> MultiAudio(int n, string first, string second)
                {
                    string file = Path.Combine(outdir, $"언어 {n}.mkv");
                    await RunSceneFF("-i", a.FilePath, "-map", "0:v:0", "-map", "0:a:0", "-map", "0:a:0",
                        "-c", "copy", "-metadata:s:a:0", "language=" + first, "-metadata:s:a:1", "language=" + second, file);
                    return new Movie { FilePath = file, Title = "언어 " + n };
                }
                var original = await MultiAudio(1, "eng", "jpn");
                var swapped = await MultiAudio(2, "jpn", "eng");
                db.Import([original, swapped]);
                shell.StartOrder("언어 선택", [new(original.Key), new(swapped.Key)]);
                p = await At(0);
                p.engine!.Paused = true;
                p.audioChoices.SelectedIndex = 1;
                await Until(() => p.engine.Get("aid") == "2", "select second voice track");
                p.SkipList(1);
                p = await At(1);
                p.engine!.Paused = true;
                await Until(() => p.engine.Get("aid") == "1" && p.audioChoices.SelectedItem?.ToString()?.Contains("일본어") == true,
                    "follow the preferred language even when the track order changes");
                p.Close();
                db.Remove(original);
                db.Remove(swapped);
                db.ChangeHistory([a, b, d], WatchChange.Clear);
                shell.OpenMovie(a, start: 0);
                await Until(() => shell.PlayerWindow?.engine is { Loaded: true, Time: >= 1.25 }, "short play");
                p = shell.PlayerWindow!;
                p.engine!.Paused = true;
                p.Close();
                Check(a.Plays == 0 && a.OnWatchingList && !Filter.InSection(a, Section.Unwatched), "short play does not appear in both sections");
                var longFile = Path.Combine(outdir, "두 시간.mkv");
                await RunSceneFF("-f", "lavfi", "-i", "color=c=black:size=160x100:rate=2", "-t", "7200", "-c:v", "mpeg4", "-threads", "1", longFile);
                var longMovie = new Movie { FilePath = longFile, Title = "긴 영상", Duration = 7200 };
                db.Import([longMovie]);
                shell.OpenMovie(longMovie, start: 7078);
                await Until(() => shell.PlayerWindow?.engine is { Loaded: true, Time: >= 7080 }, "last two minutes");
                p = shell.PlayerWindow!;
                p.engine!.Paused = true;
                p.Close();
                Check(longMovie.Resume >= 7080 && longMovie.OnWatchingList, "final 2 percent still watchable");
                shell.OpenMovie(longMovie);
                await Until(() => shell.PlayerWindow?.engine is { Loaded: true, Time: >= 7080 }, "resume at 118 minutes");
                p = shell.PlayerWindow!;
                p.engine!.Paused = true;
                p.Close();
                prefs.FinishPercent = 98;
                Check(longMovie.HasPosition && Filter.InSection(longMovie, Section.Completed) && !longMovie.OnWatchingList, "optional percentage preserves last position");
                prefs.FinishPercent = 100;
                var previous = longMovie.Plays;
                db.ChangeHistory([longMovie], WatchChange.Finish);
                Check(longMovie.ViewingState == WatchState.Completed && previous == longMovie.Plays, "manual viewed does not increment");
                longMovie.TrackPosition(12, false, true);
                Check(longMovie.ViewingState == WatchState.Rewatching, "rewatch is distinct");
                db.ChangeHistory([longMovie], WatchChange.Unseen);
                Check(longMovie.ViewingState == WatchState.Unseen && longMovie.Resume == 0 && longMovie.Plays == previous, "manual unseen keeps play history");
                shell.ApplySmartList(clips);
                await Until(() => shell.VisibleBookmarks.Count == 3, "three scene matches on one video");
                await Until(() => shell.Tiles.Children.OfType<BookmarkTile>().Count(t => t.Frame.Picture.Source != null) == 3, "all scene images loaded");
                Snap(shell, "scene-search");
                int plays = a.Plays;
                double saved = a.Resume;
                var matches = clips.Criteria.ApplyBookmarks(db.Items, out _).Select(t => ShelfItem.From(t.Movie, t.Mark)).ToArray();
                shell.StartList(clips);
                p = await At(0);
                Check(p.IsSceneSession && p.PlayingList!.Entries.Length == 3 && !p.Looping && p.StartAt == 1 && p.engine!.Time < 2.15,
                    "three distinct intervals and no native loop");
                var initialPlayer = p;
                p = await At(1);
                await Until(() => p.engine!.Time >= 3.9 && p.engine.Time < 5.15, "second scene reached");
                Check(ReferenceEquals(initialPlayer, p) && p.engine!.Number("end") == 5, "same movie reuses the decoder and changes its end");
                Check(p.StartAt == 4 && p.engine!.Time >= 3.9 && p.engine.Time < 5.15, "second scene starts from mark");
                p = await At(2);
                Check(p.StartAt == 8 && ReferenceEquals(initialPlayer, p), "third scene ordered without reopening the window");
                p.engine!.Paused = true;
                p.Go(0);
                await Until(() => p.engine!.Time >= 7.95 && p.engine.Time < 8.22, "manual seeking stays in the clip");
                p.engine.Paused = false;
                await Until(() => p.PlayingList == null && p.engine!.AtEnd, "stop at final range once");
                Check(p.engine!.Time <= 9.65, "stop before file end");
                p.Close();
                Check(a.Resume == saved && a.Plays == plays, "scene queue preserves full-movie resume and count");
                var another = ShelfItem.From(b, b.Scenes[0]);
                Check(another.Until(b) == 3.75, "point ends at next mark");
                var shelf = new LibraryShelf(Guid.NewGuid().ToString("N"), "여름에 본 장면", true, [.. matches, another], true);
                var films = new LibraryShelf(Guid.NewGuid().ToString("N"), "다시 볼 여행 영상", false, [new(d.Key), new(a.Key)]);
                shell.PutShelf(shelf);
                shell.PutShelf(films);
                shell.PutShelf(films with { Id = Guid.NewGuid().ToString("N"), Name = "다른 모음" });
                shell.ShowShelfCards(films);
                Check(shell.VisibleItems.SequenceEqual(new[] { d, a }), "manual shelf order and no duplicate files");
                Check((shell.SmartCriteria() with { Scope = Section.Bookmarks }).ApplyBookmarks(db.Items, out _).Count == 3,
                    "bookmarks inside a movie collection are searchable");
                shelf = Shell.MoveEntry(shelf, 3, 0);
                shell.PutShelf(shelf);
                shell.ShowShelfCards(shelf);
                await Until(() => shell.VisibleBookmarks.Count == 4 && shell.VisibleBookmarks[0].Movie == b, "manual scene order");
                var panel = await OpenTestSheet(shell, "내 컬렉션", () => shell.OpenShelves(true));
                Snap(panel, "scene-collection");
                Press(BatchButton(panel, "영상 컬렉션"));
                Snap(panel, "video-collection");
                panel.Close();
                await Task.Delay(200);
                shell.StartOrder(shelf.Name, shelf.Items, 3, true);
                p = await At(3);
                p = await At(0);
                Check(p.Movie == b && p.StartAt == 2, "repeat across files");
                p.engine!.Paused = true;
                p.InsertNext([shelf.Items[3]]);
                Check(p.PlayingList!.Entries[1] == shelf.Items[3] && p.PlayingList.Entries.Length == 4, "move queued scene to next");
                p.SkipList(1);
                p = await At(1);
                p.engine!.Paused = true;
                var originalCurrent = p.PlayingList!.Current;
                p.InsertNext([p.PlayingList.Entries[0], originalCurrent]);
                Check(p.PlayingList.Current == originalCurrent && p.PlayingList.Index == 0 && p.PlayingList.Entries.Length == 4 &&
                    p.PlayingList.Entries.Distinct().Count() == 4, "insert from history without duplicates");
                var mixed = p.PlayingList.Mix(true);
                Check(mixed.Current == p.PlayingList.Current && mixed.Entries.ToHashSet().SetEquals(shelf.Items), "shuffle preserves current and all clips");
                p.Close();
                var old = a.Scenes[0];
                var changed = old with { Start = 1.25, Note = "기억할 휴가", Stars = 4 };
                db.StoreScenes(a, [changed, .. a.Scenes.Skip(1)], old, changed);
                Check(prefs.Shelves.Single(x => x.Id == shelf.Id).Items[1].Start == 1.25 && new Filter(Query: "기억할 휴가").ApplyBookmarks(db.Items, out _).Count == 1,
                    "renaming and moving a scene updates picks and notes");
                string zip = Path.Combine(outdir, "collection.zip");
                Archive.Save(db, zip);
                using var reopened = new Library();
                Check(reopened.Settings.Shelves.Count == 3 && reopened.FindMovie(a.Key)?.Scenes[0].Stars == 4, "shelves survive reopen");
                db.Remove(b);
                Check(!prefs.Shelves.Any(x => x.Items.Any(m => m.Key == b.Key)) && File.Exists(b.FilePath), "remove stale shelf references only");
                db.Restore(Archive.Load(zip, db));
                Check(db.Settings.Shelves.Single(x => x.Id == shelf.Id).Items.Length == 4 && db.FindMovie(a.Key)?.Scenes[0].Note == changed.Note, "backup preserves annotations, order and collections");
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

#if AUDIT
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;

namespace MoaPlay;

public static partial class UiAudit
{
    public static async void LibraryToolsRun(App app)
    {
        if (!Path.IsPathFullyQualified(outdir) || Directory.Exists(Paths.Root)) { app.Shutdown(2); return; }
        app.DispatcherUnhandledException += (_, e) => { Log("UNHANDLED " + e.Exception); e.Handled = true; app.Shutdown(4); };
        int code = 1;
        Library? db = null;
        try
        {
            db = new Library();
            db.Settings.Preview = db.Settings.AutoCatalog = false;
            db.Settings.Muted = true;
            db.Settings.PageSize = 24;
            var film = await ScenicMovie();
            string folder = Path.GetDirectoryName(film.FilePath)!;
            string same = Path.Combine(folder, "다른 이름으로 보관.mp4");
            string smaller = Path.Combine(folder, "호숫가 산책 SD.mkv");
            string different = Path.Combine(folder, "다른 풍경.mp4");
            File.Copy(film.FilePath, same);
            await RunSceneFF("-i", film.FilePath, "-vf", "scale=320:180", "-c:v", "mpeg4", "-q:v", "6", "-threads", "2", smaller);
            await RunSceneFF("-f", "lavfi", "-i", "testsrc2=size=320x180:rate=12", "-t", "8", "-c:v", "mpeg4", "-threads", "1", different);
            Movie Add(string title, string path, int rating = 5) => new Movie
            {
                FilePath = path,
                Title = title,
                Duration = 8,
                Actors = ["하늘"],
                Tags = ["산책", "풍경"],
                Rating = rating
            };
            var all = new[] { Add("01 호숫가의 하루", film.FilePath), Add("02 오래된 사본", same),
                Add("03 호수로 가는 길", smaller, 4), Add("04 다른 풍경", different, 2) };
            db.Import(all);
            all = all.Select(m => db.FindMovie(m.Key)!).ToArray();
            await CheckDuplicates(all);
            var shell = new Shell(db);
            Hide(shell);
            shell.Show();
            await Until(() => shell.VisibleItems.Count == 4, "new library tool entries");
            shell.UpdateLayout();
            Snap(shell, "library-tools");
            shell.Width = 960;
            shell.Height = 630;
            await Task.Delay(350);
            Snap(shell, "library-small");
            var last = BatchButton(shell, "중복 영상 검사");
            Check(BatchButton(shell, "스마트 재생목록").ActualHeight >= 25 &&
                last.ActualHeight >= 25 && last.TranslatePoint(new Point(0, last.ActualHeight), shell).Y <
                BatchButton(shell, "FANZA 조회").TranslatePoint(new Point(), shell).Y,
                "library actions remain visible and legible at minimum size");
            shell.Width = 1310;
            shell.Height = 820;
            await Task.Delay(300);
            var scan = await OpenTestSheet(shell, "중복 영상 검사", () => Press(BatchButton(shell, "중복 영상 검사")));
            Press(BatchButton(scan, "검사 시작"));
            await Until(() => Children<TextBlock>(scan.Body).Any(t => t.Text.Contains("장면 유사 1묶음")), "two kinds of matches displayed", 30000);
            Snap(scan, "duplicate-groups");
            Check(Children<Button>(scan.Body).All(b => !AutomationProperties.GetName(b).Contains("삭제")), "no destructive action in duplicate results");
            scan.Close();
            await TestSmartLists(shell, all);
            shell.Close();
            Check(all.All(m => File.Exists(m.FilePath)), "all test files still exist");
            string backup = Path.Combine(outdir, "lists.zip");
            Archive.Save(db, backup);
            using (var reopened = new Library())
                Check(reopened.Settings.SmartLists.Count == 1 && reopened.Settings.SmartLists[0].Criteria.Stars == 4,
                    "saved condition survives database reopen");
            string original = Paths.Root;
            Paths.Root = Path.Combine(outdir, "restored");
            using (var target = new Library())
            {
                target.Restore(Archive.Load(backup, target));
                Check(target.Settings.SmartLists.Count == 1 &&
                    target.Settings.SmartLists.Single().Movies(target.Items).Count == 2, "restored smart list recalculates using watch history");
                target.SaveSmartLists([]);
                Check(target.Items.Count == 4 && all.All(m => File.Exists(m.FilePath)), "deleting a list removes only its conditions");
            }
            Paths.Root = original;
            Log("PASS");
            code = 0;
        }
        catch (Exception ex) { Log("FAILED " + ex); }
        finally { app.Shutdown(code); if (code == 0) db?.Dispose(); }
    }

    static async Task CheckDuplicates(Movie[] all)
    {
        var state = all.Select(m => (new FileInfo(m.FilePath).Length, File.GetLastWriteTimeUtc(m.FilePath))).ToArray();
        var report = await Task.Run(() => DuplicateScan.Scan(all, true, new Progress<double>(), default));
        Check(report.Skipped == 0 && report.Groups.Length == 2 &&
            report.Groups.Single(g => g.Exact).Files.Select(f => f.Key).ToHashSet().SetEquals(all.Take(2).Select(m => m.Key)),
            "renamed byte-identical copies in a separate exact group");
        var near = report.Groups.Single(g => !g.Exact);
        Check(near.Matches == 6 && near.Files.Length == 2 && near.Files.Any(f => f.Key == all[2].Key) &&
            near.Files.All(f => f.Key != all[3].Key), "transcode at different resolution found, unrelated same-duration movie excluded");
        var exact = await DuplicateScan.Scan([.. all, new Movie { FilePath = Path.Combine(outdir, "missing.mp4") }],
            false, new Progress<double>(), default);
        Check(exact.Groups.Length == 1 && exact.Skipped == 1, "exact-only mode reports unavailable file");
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        try { await DuplicateScan.Scan(all, true, new Progress<double>(), stop.Token); Check(false, "cancel ignored"); }
        catch (OperationCanceledException) { Check(true, "duplicate cancellation"); }
        Check(state.SequenceEqual(all.Select(m => (new FileInfo(m.FilePath).Length, File.GetLastWriteTimeUtc(m.FilePath)))),
            "sizes and timestamps unchanged after both scans");
    }

    static async Task TestSmartLists(Shell shell, Movie[] all)
    {
        shell.ActorBox.Text = "하늘";
        shell.TagBox.Text = "산책, 풍경";
        shell.RatingBox.SelectedIndex = 4;
        shell.MaxBox.Text = "0";
        shell.Sort.SelectedIndex = (int)Order.Title;
        shell.Refresh();
        var filter = shell.SmartCriteria();
        Check(filter.Apply(all).Count == 3, "capture existing filter");
        var smart = await OpenTestSheet(shell, "스마트 재생목록", shell.OpenSmartLists);
        WithDialog(smart, "새 스마트 재생목록", () => Press(BatchButton(smart, "현재 조건 저장")), form =>
        {
            Children<TextBox>(form.Body).First().Text = "아직 안 본 산책 영상";
            form.UpdateLayout();
            Snap(form, "smart-list-editor");
            Press(BatchButton(form, "목록 저장"));
        });
        var list = shell.Db.Settings.SmartLists.Single();
        Check(list.Criteria == filter && list.Movies(all).Count == 3, "conditions including sort, plays and multiple tags retained");
        smart.UpdateLayout();
        Snap(smart, "smart-lists");
        Press(BatchButton(smart, list.Name + " 목록 보기"));
        await Until(() => shell.activeSmart == list && shell.VisibleItems.SequenceEqual(all.Take(3)), "open saved criteria in main library");
        all[3].Rating = 5;
        shell.Refresh();
        Check(shell.VisibleItems.Count == 4, "new rating enters existing smart list");
        all[3].Rating = 2;
        shell.Refresh();
        Check(shell.VisibleItems.Count == 3, "ineligible film leaves smart list");
        try { SmartList.Validate([list, list with { Id = Guid.NewGuid().ToString("N") }]); Check(false, "duplicate names accepted"); }
        catch (InvalidDataException) { Check(true, "duplicate names rejected"); }
        try { SmartList.Validate([list with { Criteria = filter with { Stars = 9 } }]); Check(false, "unsafe rule accepted"); }
        catch (InvalidDataException) { Check(true, "invalid filter rejected"); }
        shell.StartList(list);
        await Until(() => shell.PlayerWindow?.engine?.Loaded == true && shell.PlayerWindow.PlayingList?.Index == 0,
            "first movie opened in sequence");
        var first = shell.PlayerWindow!;
        Snap(first, "smart-playback");
        string middle = all[1].FilePath;
        try
        {
            // Simulate an unplugged disk without touching the fixture on disk.
            all[1].FilePath = Path.Combine(outdir, "not-present.mp4");
            await Until(() => shell.PlayerWindow is { PlayingList.Index: 2, engine.Loaded: true } &&
                shell.PlayerWindow.Movie == all[2], "natural end advances once and skips missing item", 20000);
            var player = shell.PlayerWindow!;
            player.engine!.Paused = true;
            Check(!first.IsVisible && all[0].Plays == 1 && list.Movies(all).Count == 2 && player.PlayingList!.Entries.Length == 3,
                "frozen play order while live filter removes watched item");
            player.SkipList(-1);
            await Until(() => shell.PlayerWindow is { PlayingList.Index: 0, engine.Loaded: true }, "manual previous skips missing item");
            var previous = shell.PlayerWindow!;
            Press(BatchButton(previous, "연속 재생 해제"));
            Check(previous.PlayingList == null && previous.engine!.Loaded, "leave sequence without stopping current movie");
            previous.Close();
        }
        finally { all[1].FilePath = middle; }
    }
}
#endif

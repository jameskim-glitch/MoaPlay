#if AUDIT
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
namespace MoaPlay;

public static partial class UiAudit
{
    public static async void RemovalRun(App app)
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
            var root = Path.Combine(outdir, "여행 보관함");
            Directory.CreateDirectory(root);
            var probe = DemoClip("모아플레이 재활용 시험 " + Guid.NewGuid().ToString("N"), root, 11);
            probe.FileSample = MediaIdentity.Sample(probe.FilePath, probe.Size, probe.Stamp);
            db.Import([probe]);
            var fresh = RemovalBatch.Capture(db, [probe,probe]);
            var sample = RemovalBatch.Inspect(fresh, RemovalMode.Recycle).Single();
            Check(sample.Allowed && sample.File != null, "verify only one registered local video " + sample.Skip);
            Check(RecoSpaceTest(sample), "volume total larger than custom bin limit blocked");
            Check(WindowsRecycle.RefusesPermanent(sample), "reject shell transfer without a recycle flag");
            if (Environment.GetEnvironmentVariable("MOAPLAY_TEST_RECYCLE") == "1")
            {
                // Only the new, unique copy above can ever be used here.
                var bytes = File.ReadAllBytes(probe.FilePath);
                await WindowsRecycle.OnShellThread(() => WindowsRecycle.TestRoundTrip(sample, root));
                Check(bytes.SequenceEqual(File.ReadAllBytes(probe.FilePath)), "Windows shell receipt and restore exact sample");
            }
            db.Remove(probe);
            await VerifyRemoval(db, root);
            await RemovalUi(db, root);
            Log("PASS");
            code = 0;
        }
        catch (Exception ex) { Log("FAILED " + ex); }
        finally { app.Shutdown(code); }
    }

    static bool RecoSpaceTest(RemovalCandidate sample)
    {
        string root = Path.GetPathRoot(sample.Source.PathName)!;
        var simulated = sample with { Space = new(root, sample.Source.Bytes) };
        return RecycleSpace.Used(root) >= 0 && RecycleSpace.Problem([simulated]) == "" &&
            RecycleSpace.Problem([simulated, simulated with { Source = sample.Source with { Key = "another" } }]) != "";
    }

    static async Task VerifyRemoval(Library db, string root)
    {
        var many = Enumerable.Range(1, 1207).Select(i => new Movie
        {
            Title = $"보관함 {i}", FilePath = Path.Combine(root, $"대량 {i}.mp4"), Size = i + 200L, Stamp = DateTime.UtcNow.Ticks
        }).ToArray();
        db.Import(many);
        var rows = RemovalBatch.Inspect(RemovalBatch.Capture(db, many), RemovalMode.List);
        using (var other = new Microsoft.Data.Sqlite.SqliteConnection(Paths.ConnectionString(Paths.Db)))
        {
            other.Open();
            using var test = other.CreateCommand();
            test.CommandText = "CREATE TRIGGER audit_fail BEFORE DELETE ON items BEGIN SELECT RAISE(ABORT,'audit refusal'); END";
            test.ExecuteNonQuery();
            bool aborted = false;
            try { db.RemoveRecords(rows); }
            catch (Microsoft.Data.Sqlite.SqliteException) { aborted = true; }
            test.CommandText = "DROP TRIGGER audit_fail";
            test.ExecuteNonQuery();
            Check(aborted && db.Items.Count == many.Length && db.Recent<ScanExclusion>("excluded-video").Count == 0,
                "transaction rollback leaves every registration and no scan exclusion");
        }
        db.RemoveRecords(rows);
        Check(db.Items.Count == 0 && db.FindMovie(many[0].Key) == null && db.Recent<ScanExclusion>("excluded-video").Count == many.Length,
            "1207 registrations in one transaction, no SQL parameter limit");
        var left = DemoClip("오전 햇살", root, 12);
        var middle = DemoClip("여름 산책", root, 13);
        var last = DemoClip("파도 소리", root, 14);
        var absent = new Movie { FilePath = Path.Combine(root, "어제.mp4"), Unavailable = true };
        var uncheckedFile = new Movie { FilePath = Path.Combine(root, "다시 확인.mp4"), NeedsFileCheck = true };
        db.Import([left, middle, last, absent, uncheckedFile]);
        var group = new TitleGroup(Guid.NewGuid().ToString("N"), "기록", false, [left.Key, middle.Key, last.Key], left.Key);
        var entries = new[] { new ShelfItem(left.Key), new(middle.Key), new(last.Key) };
        db.Settings.TitleGroups = [group];
        db.Settings.Shelves = [new(Guid.NewGuid().ToString("N"), "모음", false, entries),
            new(Guid.NewGuid().ToString("N"), "장면", true, [new(left.Key, 1, 3), new(last.Key, 2)])];
        db.SaveSettings();
        db.SetQueueChoice(true);
        Check(db.StoreQueue(new("산책", entries, 1), 4, true), "queue prepared");
        db.PutLocal("audit", group, left.Key);
        db.PutLocal("audit", group, last.Key);
        var candidates = RemovalBatch.Capture(db, db.Items);
        var missing = RemovalBatch.Inspect(candidates, RemovalMode.Missing).Where(c => c.Allowed).ToArray();
        Check(missing.Length == 1 && missing[0].Source.Key == absent.Key, "exclude present files and unresolved replacements from missing cleanup");
        var network = candidates[0] with { PathName = @"\\offline.invalid\archive\item.mp4" };
        var guard = RemovalBatch.Inspect([network], RemovalMode.Missing);
        Check(!guard.Single().Allowed && !RemovalBatch.Inspect([network], RemovalMode.Recycle).Single().Allowed,
            "no UNC probes or removal on disconnected network");
        File.Copy(middle.FilePath, absent.FilePath);
        var returned = RemovalBatch.Execute(missing, RemovalMode.Missing, null, default);
        Check(returned.Completed.Length == 0 && returned.Failed.Length == 1, "reappeared video protected after preview");
        var first = candidates[0];
        Check(!RemovalBatch.Inspect([first with { Detached = true }], RemovalMode.Recycle).Single().Allowed &&
            !RemovalBatch.Inspect([first with { LinkedElsewhere = true }], RemovalMode.Recycle).Single().Allowed &&
            !RemovalBatch.Inspect([first with { Stamp = first.Stamp + 1 }], RemovalMode.Recycle).Single().Allowed &&
            !RemovalBatch.Inspect([first with { Sample = "different" }], RemovalMode.Recycle).Single().Allowed,
            "detached, cross-linked, modified timestamp and sample excluded");
        using (File.Open(left.FilePath, FileMode.Open, FileAccess.Read, FileShare.None))
            Check(!RemovalBatch.Inspect([first], RemovalMode.Recycle).Single().Allowed, "locked original protected");
        var hard = DemoClip("연결 파일", root, 15);
        var link = Path.Combine(root, "같은 내용.mp4");
        if (CreateHardLinkW(@"\\?\" + link, @"\\?\" + hard.FilePath, IntPtr.Zero))
            Check(!RemovalBatch.Inspect([first with { PathName = hard.FilePath, Stamp = hard.Stamp }], RemovalMode.Recycle).Single().Allowed,
                "hard linked file protected");
        var request = CaptionRequest.For(left, new("ja", true, true, -1, db.Settings.Recognition, db.Settings.Translation, false, false, false));
        db.SaveRequest(left.Key, request);
        bool rejected = false;
        try { db.AssertRemovalCurrent(RemovalBatch.Inspect([first], RemovalMode.List)); }
        catch (InvalidOperationException) { rejected = true; }
        Check(rejected && !RemovalBatch.Inspect(RemovalBatch.Capture(db, [left]), RemovalMode.List).Single().Allowed,
            "late caption task invalidates preview");
        db.SaveRequest(left.Key, null);
        var eligible = RemovalBatch.Inspect(candidates[..3], RemovalMode.Recycle);
        Check(eligible.All(x => x.Allowed), "three independent originals with equal content");
        var bytes = File.ReadAllBytes(last.FilePath);
        bytes[0] ^= 1;
        File.WriteAllBytes(last.FilePath, bytes);
        File.SetLastWriteTimeUtc(last.FilePath, new(last.Stamp, DateTimeKind.Utc));
        var changed = RemovalBatch.Execute([eligible[2]], RemovalMode.Recycle, null, default, (_, _) => throw new Exception("unsafe file callback"));
        Check(changed.Completed.Length == 0 && changed.Failed.Single().Reason.Contains("변경"),
            "same size and timestamp replacement checked again before transfer");
        var external = Path.ChangeExtension(left.FilePath, "ko.srt");
        var untouched = Path.ChangeExtension(left.FilePath, "nfo");
        File.WriteAllText(external, "예제 자막");
        File.WriteAllText(untouched, "예제 메타데이터");
        var moved = Path.Combine(root, "시험용 보관.tmp");
        using var stop = new CancellationTokenSource();
        var result = RemovalBatch.Execute(eligible, RemovalMode.Recycle, null, stop.Token, (row, token) =>
        {
            if (row.Source.Key == middle.Key) { stop.Cancel(); return false; }
            File.Move(row.Source.PathName, moved);
            return true;
        });
        Check(result.Completed.Length == 1 && result.Failed.Length == 1 && result.Stopped, "record success, refusal and cancellation separately");
        db.RemoveRecords(result.Completed);
        Check(db.Items.Count == 4 && db.FindMovie(left.Key) == null && db.FindMovie(middle.Key) == middle &&
            File.Exists(moved) && File.Exists(middle.FilePath) && File.Exists(last.FilePath) &&
            File.ReadAllText(external) == "예제 자막" && File.ReadAllText(untouched) == "예제 메타데이터", "commit only success, sidecars intact");
        Check(db.GroupFor(middle.Key)?.Primary == middle.Key && db.Settings.Shelves[0].Items.SequenceEqual(entries[1..]) &&
            db.Settings.Shelves[1].Items.Single().Key == last.Key && db.Local<TitleGroup>("audit", left.Key) == null &&
            db.Local<TitleGroup>("audit", last.Key) != null && db.ReadQueue() is { Position: 4, Order.Index: 0 } q && q.Order.Current.Key == middle.Key,
            "repair primary, history, two shelf types and queue cursor");
        var otherRows = RemovalBatch.Inspect(RemovalBatch.Capture(db, db.Items), RemovalMode.List);
        db.RemoveRecords(otherRows);
        Check(!db.HasQueue && db.Settings.TitleGroups.Count == 0 && db.Settings.Shelves.All(s => s.Items.Length == 0),
            "remove last queue and group member without dropping empty shelves");
        using (var reopened = new Library())
        {
            var scan = new List<Movie> { left, middle, last };
            reopened.FilterScan(scan);
            Check(scan.SequenceEqual([left]) && !reopened.Exclusions.Skips(middle.FilePath, middle.Size + 1, middle.Stamp),
                "ignore unchanged list-only paths across restart, never exclude restored recycled file or a replacement");
            using var feed = new FolderFeed(new([root], []));
            var auto = await feed.Read([], default, omitted: reopened.Exclusions);
            Check(auto.Ready.All(m => m.FilePath != middle.FilePath && m.FilePath != last.FilePath),
                "same scan exclusions used by automatic feed");
        }
        db.Import([middle]);
        Check(!db.Exclusions.Has(middle.FilePath) && db.FindMovie(middle.Key) == middle, "explicit reimport clears path exclusion");
        db.Remove(middle);
        db.SetQueueChoice(false);
        db.Settings.Shelves = [];
        db.SaveSettings();
    }

    static async Task RemovalUi(Library db, string root)
    {
        string[] names = ["창가에 비친 여름", "파도가 머문 자리", "겨울 산책", "밤 기차의 창문", "고요한 오후",
            "붉은 노을 아래", "섬으로 가는 길", "새벽의 정원", "하루의 끝", "마지막 역", "낯선 거리의 풍경", "달빛 아래"];
        var films = Enumerable.Range(0, 26).Select(i =>
        {
            var m = DemoClip(i < names.Length ? names[i] : $"여행 일기 {i + 1}", root, i + 20);
            m.Actors = [new[] { "한하늘", "이해솔", "윤서진", "박시우" }[i % 4]];
            m.Added = DateTime.UtcNow.AddDays(-i);
            m.Favorite = i == 2;
            m.Rating = i % 5 + 1;
            m.Cover = Path.ChangeExtension(m.FilePath, "jpg");
            MakeCover(m.Cover, i);
            m.CoverStamp = File.GetLastWriteTimeUtc(m.Cover).Ticks;
            return m;
        }).ToArray();
        films[0].Bookmarks = [new(1, null, "출발"), new(3, 4, "바람")];
        var side = Path.ChangeExtension(films[0].FilePath, "ko.srt");
        Subs.Export(side, SampleKo);
        var before = File.ReadAllBytes(side);
        films[0].Attach("한국어", side);
        var lost = new Movie { Title = "지난 계절", FilePath = Path.Combine(root, "지난 계절.mp4"), Unavailable = true, Added = DateTime.UtcNow.AddDays(-35) };
        db.Settings.PageSize = 24;
        db.Import([.. films, lost]);
        var shell = new Shell(db);
        Hide(shell);
        shell.Show();
        try
        {
            await Until(() => shell.Tiles.Children.Count == 24, "show first 24 films");
            Press(BatchButton(shell, "일괄 삭제"));
            Press(BatchButton(shell, "이 페이지"));
            Check(shell.SelectedCount == 24 && shell.RemovalSelection().Length == 24, "select just the first page");
            Press(BatchButton(shell, "결과 전체"));
            Check(shell.SelectedCount == 27, "result-wide action crosses pages");
            shell.QueryBox.Text = "겨울 산책";
            shell.Refresh();
            Check(shell.RemovalSelection().SequenceEqual([films[2]]), "hidden selections excluded");
            shell.QueryBox.Clear();
            shell.Refresh();
            Press(BatchButton(shell, "선택 해제"));
            shell.PickCaption(films[0], false);
            shell.PickCaption(films[2], true);
            shell.PickCaption(films[5], false);
            Check(shell.SelectedCount == 4, "contiguous range plus individual choice");
            shell.UpdateLayout();
            await Task.Delay(650);
            Snap(shell, "remove-select");
            shell.Width = 960;
            shell.Height = 630;
            await Task.Delay(220);
            var button = BatchButton(shell, "일괄 삭제");
            Check(button.ActualWidth > 72 && button.TranslatePoint(new Point(button.ActualWidth, 0), shell).X < 960,
                "full delete action at minimum width");
            Check(new[] { "담기", "일괄 편집", "일괄 삭제", "파일 추가", "폴더 추가" }.All(label =>
                Children<TextBlock>(shell).Any(t => t.IsVisible && t.Text == label && t.ActualWidth > 0)),
                "visible action labels at minimum width");
            Snap(shell, "remove-narrow");
            shell.PickCaption(lost, false);
            var dialog = await OpenTestSheet(shell, "일괄 삭제", () => Press(BatchButton(shell, "삭제 검토")));
            bool Enabled(string s) => Children<Button>(dialog).Any(b => b.IsVisible && b.IsEnabled && b.Content as string == s);
            await Until(() => Enabled("목록 제거 확인"), "list-only by default");
            dialog.UpdateLayout();
            Check(shell.MaintenanceActive && Children<ListBox>(dialog).Single().Items.OfType<RemovalLine>().Count(x => x.Chosen) == 5,
                "all visible previews selected");
            Press(BatchButton(dialog, RemovalBatch.Titles[2]));
            await Until(() => Enabled("휴지통 이동 확인"), "inspect originals");
            dialog.UpdateLayout();
            var options = Children<CheckBox>(dialog).Where(b => b.IsVisible && b.IsEnabled).ToArray();
            Check(options.Length == 4, "offline path protected");
            options[1].IsChecked = false;
            dialog.UpdateLayout();
            foreach (var text in Children<TextBlock>(dialog).Where(t => t.Text.Contains(outdir)))
                text.Text = text.Text.Replace(outdir, @"D:\보관함");
            Snap(dialog, "remove-review");
            var confirm = await OpenTestSheet(dialog, "일괄 삭제 확인", () => Press(BatchButton(dialog, "휴지통 이동 확인")));
            var transfer = BatchButton(confirm, "휴지통으로 이동");
            var phrase = Children<TextBox>(confirm).Single();
            Check(!transfer.IsEnabled && !transfer.IsDefault && Children<TextBlock>(confirm).Any(t => t.Text.Contains("원본 영상 3개")),
                "explicit recycle confirmation and count");
            phrase.Text = "이동";
            Check(!transfer.IsEnabled, "incorrect phrase cannot proceed");
            phrase.Text = "휴지통";
            Check(transfer.IsEnabled, "exact phrase enables transfer");
            Snap(confirm, "remove-confirm");
            Press(BatchButton(confirm, "취소"));
            await Until(() => !dialog.HasPrompt && db.Items.Count == 27 && films.All(m => File.Exists(m.FilePath)), "cancel without touching originals");
            Press(BatchButton(dialog, RemovalBatch.Titles[0]));
            await Until(() => Enabled("목록 제거 확인"), "switch back to list-only");
            dialog.UpdateLayout();
            Check(Children<CheckBox>(dialog).Count(b => b.IsChecked == true) == 4, "preserve explicit exclusions across modes");
            Press(BatchButton(dialog, "선택 해제"));
            Check(!Enabled("목록 제거 확인"), "empty selection blocked");
            var offered = Children<CheckBox>(dialog).Where(c => c.IsVisible).ToArray();
            offered[0].IsChecked = true;
            offered[2].IsChecked = true;
            var remove = await OpenTestSheet(dialog, "일괄 삭제 확인", () => Press(BatchButton(dialog, "목록 제거 확인")));
            Press(BatchButton(remove, "목록에서 제거"));
            await Until(() => db.Items.Count == 25 && Enabled("닫기"), "committed after verified backup");
            Check(Enabled("백업 위치 열기"), "locate verified backup from receipt");
            var save = db.KnownBackups().Single();
            var archive = Archive.Load(save.PathName);
            Check(archive.Movies.Count == 27 && archive.Movies.Single(m => m.Key == films[0].Key).Scenes.Length == 2 &&
                db.FindMovie(films[0].Key) == null && db.FindMovie(films[1].Key) != null &&
                films.All(m => File.Exists(m.FilePath) && File.Exists(m.Cover)) && before.SequenceEqual(File.ReadAllBytes(side)),
                "backup contains previous bookmarks, sidecars, covers and originals intact");
            dialog.Close();
            await Until(() => !shell.MaintenanceActive && !shell.SelectingCaptions && shell.VisibleItems.Count == 25, "refresh after confirmed removal");
            var missing = await OpenTestSheet(shell, "일괄 삭제", () => shell.OpenRemoval([lost, films[1]], true));
            await Until(() => Children<Button>(missing).Any(b => b.IsVisible && b.IsEnabled && b.Content as string == "목록 제거 확인"), "missing files only");
            missing.UpdateLayout();
            Check(Children<CheckBox>(missing).Count(t => t.IsEnabled) == 1 &&
                !Children<Button>(missing).Any(b => b.IsVisible && b.Content as string == RemovalBatch.Titles[2]), "health shortcut cannot switch to recycle");
            var clean = await OpenTestSheet(missing, "일괄 삭제 확인", () => Press(BatchButton(missing, "목록 제거 확인")));
            Press(BatchButton(clean, "목록에서 제거"));
            await Until(() => db.FindMovie(lost.Key) == null && db.Items.Count == 24, "remove strictly missing registration only");
            missing.Close();
            await Until(() => !shell.MaintenanceActive && shell.VisibleItems.Count == 24 && db.KnownBackups().Count == 2,
                "second backup tracked and disconnected count refreshed");
            shell.Navigate(Section.Bookmarks);
            Check(shell.RemovalSelection().Length == 0, "no original deletion from a scene");
            db.Restore(archive);
            shell.Refresh();
            Check(db.Items.Count == 27 && db.FindMovie(films[0].Key)?.Scenes.Length == 2 && db.FindMovie(films[2].Key)?.Favorite == true &&
                db.FindMovie(lost.Key) != null && !db.Exclusions.Has(films[0].FilePath) && before.SequenceEqual(File.ReadAllBytes(side)),
                "restore both deleted records and previous metadata, no stale scan exclusions");
        }
        finally { shell.Close(); }
    }
}
#endif

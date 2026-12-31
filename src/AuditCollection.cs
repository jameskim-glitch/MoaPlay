#if AUDIT
using System.Windows;
using System.Windows.Controls;
namespace MoaPlay;

public static partial class UiAudit
{
    public static async void CollectionRun(App app)
    {
        if (!Path.IsPathFullyQualified(outdir) || Directory.Exists(Paths.Root)) { app.Shutdown(2); return; }
        app.DispatcherUnhandledException += (_, e) => { Log("UNHANDLED " + e.Exception); e.Handled = true; app.Shutdown(4); };
        int code = 1;
        try
        {
            Paths.Init();
            using var db = new Library();
            db.Settings.AutoCatalog = db.Settings.Preview = false;
            db.Settings.Muted = true;
            var originals = Directory.CreateDirectory(Path.Combine(outdir, "산책")).FullName;
            var relocated = Directory.CreateDirectory(Path.Combine(outdir, "다른 위치")).FullName;
            var first = DemoClip("호수의 하루", originals, 1);
            var second = DemoClip("안개 낀 아침", originals, 2);
            var third = DemoClip("여름 여행", originals, 3);
            var last = DemoClip("기차역에서", originals, 4);
            var lost = DemoClip("연결이 끊긴 영상", originals, 5);
            first.Rating = 5;
            first.Favorite = true;
            first.Plays = 3;
            first.Resume = 2;
            first.Bookmarks = [new(2, 3, "호숫가")];
            first.Actors = ["윤서진"];
            second.Actors = ["윤서진", "이하늘"];
            third.Actors = ["김민재"];
            last.Actors = ["윤서진"];
            last.Rating = 2;
            first.Tags = ["여행", "호수"];
            second.Tags = ["호수"];
            third.Tags = ["여행"];
            string source = Path.ChangeExtension(first.FilePath, "ja.srt");
            string caption = Path.ChangeExtension(first.FilePath, "ko.srt");
            Subs.Export(source, SampleJa);
            Subs.Export(caption, SampleKo);
            first.Attach("일본어 원문", source);
            first.Attach("한국어 번역", caption, source);
            first.SubDelay = .5;
            db.Import([first, second, third, last, lost]);
            first = db.FindMovie(first.Key)!;
            second = db.FindMovie(second.Key)!;
            string key = first.Key;
            var mark = ReviewIdentity.Track(caption);
            var fp = ReviewIdentity.Content(SampleJa, SampleKo);
            db.PutLocal("review-pins", new ReviewPins(caption, source, fp, [0]), key, mark);
            db.PutLocal("draft-index", new DraftIndex(key, caption, source, fp, DateTime.UtcNow, 0, 1, 1, 2), key, mark);
            db.SaveReport(new CaptionReport("mark-" + mark, DateTime.UtcNow, CaptionRequest.For(first, JapaneseBatch with { TranslateOnly = true }), first.DisplayTitle)
                { State = CaptionState.Review, Track = caption, Total = 2, Waiting = [new(0, ReviewIssue.None)], Fingerprint = fp });
            string Move(string old, string? name = null)
            {
                string target = Path.Combine(relocated, name ?? Path.GetFileName(old));
                File.Move(old, target);
                return target;
            }
            var newFile = Move(first.FilePath);
            var newSource = Move(source);
            var newCaption = Move(caption);
            var changed = Move(second.FilePath, "아침 산책.mp4");
            var missing = Path.Combine(outdir, "다른 드라이브.mp4");
            File.Move(lost.FilePath, missing);
            var inventory = db.Items.ToArray();
            List<LinkMatch> Scan() => LinkRepair.Find(inventory, relocated, new Progress<double>(), default);
            var matches = Scan();
            Check(matches.Count == 3 && matches.Count(m => m.Target != null) == 2 &&
                matches.Single(m => m.Key == key).Confident && matches.Single(m => m.Key == second.Key) is { Confident: false, Target: not null },
                "relocation separates one exact, one renamed and one missing video");
            var duplicate = Directory.CreateDirectory(Path.Combine(relocated, "다른 사본"));
            string twin = Path.Combine(duplicate.FullName, Path.GetFileName(newFile));
            File.Copy(newFile, twin);
            Check(Scan().Single(r => r.Key == key).Target == null, "ambiguous path never selected");
            File.Move(twin, Path.Combine(outdir, "보존할 사본.mp4"));
            var valid = matches.Where(m => m.Target != null).OrderByDescending(t => t.Confident).ToArray();
            File.SetLastWriteTimeUtc(changed, new DateTime(2020, 5, 3, 11, 1, 4, DateTimeKind.Utc));
            bool refused = false;
            try { db.RelinkMany(valid); }
            catch (IOException) { refused = true; }
            Check(refused && first.FilePath != newFile, "stale target aborts entire operation");
            File.SetLastWriteTimeUtc(changed, new DateTime(second.Stamp, DateTimeKind.Utc));
            Check(db.RelinkMany(valid) == 2 && first.FilePath == newFile && second.FilePath == changed &&
                first.Key == key && first.Subtitle == newCaption && first.Tracks.Single(t => t.File == newCaption).SourceFile == newSource &&
                first.Rating == 5 && first.Resume == 2 && first.Plays == 3 && first.SubDelay == .5 && first.Bookmarks!.Single().Name == "호숫가",
                "multi-relink preserves identity, metadata, cue files, bookmarks and playback");
            var newToken = ReviewIdentity.Track(newCaption);
            Check(db.Local<ReviewPins>("review-pins", key, newToken)?.Source == newSource &&
                db.Local<DraftIndex>("draft-index", key, newToken)?.Current == newCaption &&
                db.Reports().Single().Request.Source == newSource && db.Reports().Single().Id == "mark-" + newToken,
                "draft, history and playback marker follow moved sidecars");
            await CheckDialogueIndex(first, newCaption);
            var rows = db.Items.Select(LibraryEntry.Capture).ToArray();
            var stats = await Task.Run(() => LibraryInsights.Scan(rows, null, default));
            Check(stats.Connected.Length == 4 && stats.Missing == 1 && stats.Played == 1 && stats.Plays == 3 &&
                stats.Duration == 48 && stats.Korean == 1 && stats.Captioned == 1 && stats.Bytes == first.Size * 4 &&
                stats.Counts.Single(t => t.Fact.Name == "윤서진").Count == 3, "collection totals exclude missing files and count available caption pairs once");
            Check(stats.Picks(1, true).Single().Entry.Film.Key == second.Key &&
                stats.Picks(2, true).Any(p => p.Entry.Film.Key == third.Key) &&
                stats.Picks(0, false).All(p => p.Entry.Film.Key != last.Key),
                "recommendations respect actor matches, localized tags, unwatched and low ratings");
            var shell = new Shell(db);
            Hide(shell, 960, 630);
            shell.Show();
            await Until(() => shell.VisibleItems.Count >= 4, "collection UI loaded");
            await Task.Delay(260);
            Snap(shell, "collection-small");
            var insight = await OpenTestSheet(shell, "추천 및 통계", () => Press(BatchButton(shell, "추천 및 통계")));
            await Until(() => Children<ComboBox>(insight.Body).Any(), "recommendations rendered");
            Snap(insight, "recommendations");
            Children<ComboBox>(insight.Body).First().SelectedIndex = 3;
            Snap(insight, "collection-stats");
            insight.Close();
            var relink = await OpenTestSheet(shell, "이동한 영상 일괄 복구", () => Press(BatchButton(shell, "이동 파일 복구")));
            Snap(relink, "collection-relink");
            relink.Close();
            await TestAutoBackup(shell);
            shell.Close();
            using (var reopened = new Library())
                Check(reopened.FindMovie(key)?.Subtitle == newCaption && reopened.AutomaticBackups().Length > 0,
                    "relinked copy and verified backup survive database reopen");
            Log("PASS");
            code = 0;
        }
        catch (Exception ex) { Log("FAILED " + ex); }
        finally { app.Shutdown(code); }
    }

    static async Task CheckDialogueIndex(Movie film, string caption)
    {
        var tracks = DialogueTrack.For(film).ToArray();
        DialogueIndex.Matches Find(string query, CancellationToken token = default) => DialogueIndex.Find(tracks, query, null, token);
        var first = Find("기차로 바다");
        Check(first.Hits.Single().Index == 1 && first.Updated == 2 && first.Reused == 0, "FTS trigram with normalized Korean substring");
        var repeated = Find("電車");
        Check(repeated.Hits.Single().Index == 1 && repeated.Reused == 2 && repeated.Updated == 0 && Find("朝").Reused == 2 &&
            Find("海").Hits.Single().Index == 1, "short Japanese substring falls back to indexed exact match");
        Subs.Export(caption, SampleKo.Select((line, index) => index == 0 ? line with { Text = "꽃이 활짝 피었습니다." } : line), true);
        var changed = Find("활짝피");
        Check(changed.Updated == 1 && changed.Reused == 1 && changed.Hits.Single().Index == 0 && Find("아침입니다").Hits.Count == 0,
            "update one changed track and remove its old text");
        var all = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => Find("꽃이"))));
        Check(all.All(t => t.Reused == 2 && t.Hits.Count == 1), "overlapping queries do not evict each other");
        bool stopped = false;
        try { Find("기차", new CancellationToken(true)); }
        catch (OperationCanceledException) { stopped = true; }
        string hidden = caption + ".missing";
        File.Move(caption, hidden);
        var missing = Find("꽃이");
        Check(stopped && missing.Hits.Count == 0 && missing.Omitted == 1, "cancellation and missing files never return stale dialogue");
        File.Move(hidden, caption);
        Check(Find("꽃이").Updated == 1, "reappearing file is reindexed");
        Cue[] lines = [new(1, 2, "첫 장면"), new(5, 6, "가운데 장면"), new(9, 10, "마지막 장면")];
        var adjusted = DriftSync.Adjust(lines, [new(1, 0), new(5, .5), new(9, 1.5)]);
        Check(adjusted[0].End == 2.125 && adjusted[1].Start == 5.5 && adjusted[2].End == 11.5 &&
            lines[2].End == 10, "three anchors interpolate both boundaries without touching originals");
        bool invalid = false;
        try { DriftSync.Adjust(lines, [new(3, 1), new(4, -1)]); }
        catch (InvalidDataException) { invalid = true; }
        Check(invalid, "inverted warp refused");
    }

    static async Task TestAutoBackup(Shell shell)
    {
        var db = shell.Db;
        var dlg = await OpenTestSheet(shell, "자동 백업 설정", () => shell.AutomaticBackupOptions(shell));
        // The guide only shows an example destination. Never publish a local profile path.
        var destination = Children<TextBlock>(dlg).Single(t => t.Text == new BackupPolicy().DirectoryPath);
        destination.Text = @"D:\MoaPlay\Backups";
        dlg.UpdateLayout();
        Snap(dlg, "scheduled-backup");
        dlg.Close();
        string dir = Directory.CreateDirectory(Path.Combine(outdir, "내 백업")).FullName;
        var policy = new BackupPolicy(true, 1, 2, 15, dir);
        string manual = Path.Combine(dir, "MoaPlay-auto-내가 만든 파일.zip");
        Archive.Save(db, manual);
        await shell.RunBackup(policy);
        var first = db.AutomaticBackups().Single();
        await shell.RunBackup(policy);
        var second = db.AutomaticBackups()[0];
        await shell.RunBackup(policy);
        Check(!File.Exists(first.File.PathName) && File.Exists(second.File.PathName) &&
            db.AutomaticBackups().Length == 2 && File.Exists(manual), "count retention removes only recorded automatic copies");
        var current = db.AutomaticBackups()[0];
        File.AppendAllText(second.File.PathName, "changed");
        var old = db.AutomaticBackups().Select(r => r with { At = r.At.AddDays(-40) }).ToArray();
        var outcome = await Task.Run(() => RollingBackup.Save(policy with { Keep = 10 }, old, default));
        db.CommitBackup(outcome);
        Check(outcome.Protected == 1 && File.Exists(second.File.PathName) && !File.Exists(current.File.PathName) && File.Exists(manual),
            "age retention preserves edited and manual archives");
        Check(Archive.Load(outcome.Created.File.PathName, db).Movies.Count == db.Items.Count,
            "newest automatic archive decodes and contains the library");
    }
}
#endif

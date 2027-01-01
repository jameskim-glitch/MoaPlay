#if AUDIT
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
namespace MoaPlay;

public static partial class UiAudit
{
    public static async void ChangesRun(App app)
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
            string original = Directory.CreateDirectory(Path.Combine(outdir, "이전 폴더")).FullName;
            string target = Directory.CreateDirectory(Path.Combine(outdir, "새 폴더")).FullName;
            var source = DemoClip("바다 여행", original, 1).FilePath;
            var a = Scanner.Collect([source], default).Movies.Single();
            a.Plays = 2;
            a.Rating = 5;
            a.Resume = 3;
            a.Bookmarks = [new(1, null, "기존 장면")];
            a.Tags = ["바다"];
            a.Actors = ["김하늘"];
            db.Import([a]);
            Check(a.FileSample?.Length == 64, "local file sample stored");
            var oldLibrary = a.Copy();
            oldLibrary.FileSample = null;
            Check(!MediaIdentity.Replaced(oldLibrary, true, out var sample) && sample == a.FileSample, "learn visible files from old installations");
            var suspect = a.Copy();
            suspect.Size++;
            Check(MediaIdentity.Replaced(suspect, false, out _), "replace guard before rescan");
            string path = Path.Combine(target, Path.GetFileName(source));
            File.Move(source, path);
            var b = Scanner.Collect([path], default).Movies.Single();
            b.Plays = 1;
            b.Rating = 3;
            b.Bookmarks = [new(1, null, "새 장면"), new(3, 5, "추가 장면")];
            b.Tags = ["기차"];
            b.Actors = ["이바다"];
            b.Favorite = true;
            db.Import([b]);
            db.SaveShelves([new(Guid.NewGuid().ToString("N"), "두 여행", false, [new(a.Key), new(b.Key)])]);
            LinkMatch Find(Movie m) => LinkRepair.Find([.. db.Items], target, new Progress<double>(), default).Single(x => x.Key == m.Key);
            var found = Find(a);
            Check(found.RegisteredKey == b.Key && !found.Confident && found.Target?.PathName == path, "rescan before recovery still finds registered entry");
            bool blocked = false;
            try { db.RelinkMany([found]); } catch (InvalidDataException) { blocked = true; }
            Check(blocked && db.Items.Count == 2, "registered conflict needs affirmative selection");
            db.PutLocal("film-terms", new TranslationTerm[] { new("東京", "도쿄") }, b.Key);
            db.SetQueueChoice(true);
            var queue = new ListPlayback("검사 대기열", [new(a.Key), new(b.Key)], 1) { Epoch = db.QueueEpoch };
            Check(db.StoreQueue(queue.ToggleMix(), 2.75, true), "store a shuffled queue before merging");
            db.RelinkMany([found with { PreferRegistered = true }]);
            Check(db.ReadQueue() is { Order.Index: 0, Order.Entries.Length: 1, Position: 2.75 } q &&
                q.Order.Current.Key == a.Key && q.Order.ToggleMix().Entries.Single().Key == a.Key &&
                !db.StoreQueue(queue, 0, true), "merge keeps queue cursor and both orders, invalidates stale checkpoint");
            using (var reopened = new Library())
                Check(reopened.ReadQueue() is { Order.Index: 0, Position: 2.75 } saved && saved.Order.Current.Key == a.Key,
                    "merged registration queue survives reopen");
            a = db.FindMovie(a.Key)!;
            Check(db.FindMovie(b.Key) == null && db.Items.Count == 1 && a.Rating == 3 && a.Plays == 3 && a.Resume == 3 && a.Favorite &&
                a.Scenes.Length == 2 && a.Scenes[0].Name == "새 장면" && a.Tags.Length == 2 && a.Actors.Length == 2 &&
                pref.Shelves.Single().Items.Single().Key == a.Key && db.Local<TranslationTerm[]>("film-terms", a.Key)?.Length == 1,
                "merge preferences, marks, credits, terms, collections and history");
            var separate = DemoClip("강가의 휴일", original, 2);
            // Different sample despite identical file size.
            void Flip(string file)
            {
                using var stream = File.Open(file, FileMode.Open, FileAccess.ReadWrite);
                stream.Position = 1000;
                int value = stream.ReadByte();
                stream.Position--;
                stream.WriteByte((byte)(value ^ 1));
            }
            Flip(separate.FilePath);
            var c = Scanner.Collect([separate.FilePath], default).Movies.Single();
            db.Import([c]);
            var moved = Path.Combine(target, "아침 산책.mp4");
            File.Move(c.FilePath, moved);
            File.SetLastWriteTimeUtc(moved, DateTime.UtcNow.AddHours(-5));
            var match = Find(c);
            Check(match.Confident && match.Target?.PathName == moved, "sample finds renamed movie with changed timestamp");
            var stamp = File.GetLastWriteTimeUtc(moved);
            Flip(moved);
            File.SetLastWriteTimeUtc(moved, stamp);
            bool stale = false;
            try { db.RelinkMany([match]); } catch (IOException) { stale = true; }
            Check(stale && c.FilePath != moved && Find(c).Target == null, "same timestamps and sizes cannot mask changed sample");
            Flip(moved);
            File.SetLastWriteTimeUtc(moved, stamp);
            db.RelinkMany([Find(c)]);
            Check(c.FilePath == moved && !c.Unavailable, "plain recovery");
            db.UndoBatch(db.ChangeBatches().First());
            Check(c.FilePath == separate.FilePath && c.Unavailable && File.Exists(moved), "undo recovery changes only link");
            db.RelinkMany([Find(c)]);
            c.Rating = 5;
            c.Plays = 8;
            c.Bookmarks = [new(2, null, "첫 장면")];
            db.Save(c);
            Flip(moved);
            File.SetLastWriteTimeUtc(moved, stamp);
            Check(MediaIdentity.Replaced(c, false, out _), "direct playback detects replacement with identical size and timestamp");
            var scan = Scanner.Collect([moved], default).Movies;
            var candidate = db.ChangedFiles(scan).Single();
            db.ResolveFiles([candidate]);
            c = db.FindMovie(c.Key)!;
            Check(c.NeedsFileCheck && c.Unavailable && c.Rating == 5, "postpone protects old metadata");
            var fresh = db.ResolveFiles([db.ChangedFiles(scan).Single() with { Decision = ChangedChoice.Separate }]).Single();
            c = db.FindMovie(c.Key)!;
            Check(c.Unavailable && c.DetachedFrom == moved && c.Rating == 5 && c.Plays == 8 && c.Scenes.Length == 1 &&
                fresh.Rating == 0 && fresh.Plays == 0 && fresh.Scenes.Length == 0 && !File.Exists(c.FilePath) && File.Exists(moved), "register replacement separately, no file rename");
            Flip(moved);
            var current = db.ChangedFiles(Scanner.Collect([moved], default).Movies).Single();
            db.ResolveFiles([current with { Decision = ChangedChoice.Keep }]);
            fresh = db.FindMovie(fresh.Key)!;
            Check(!fresh.NeedsFileCheck && fresh.FileSample == c.FileSample && !fresh.Unavailable, "explicit keep for reencoded file");
            var zip = Path.Combine(outdir, "시작.zip");
            Archive.Save(db, zip);
            var tag = TagCatalog.Manual("바다");
            db.StyleTags([tag], "파도", 2, false);
            Check(a.TagNames.Contains("파도"), "tag display changed");
            db.UndoBatch(db.ChangeBatches().First());
            Check(a.TagNames.Contains("바다"), "undo tag label and color");
            var main = ActorKey.Local("김하늘");
            var alt = ActorKey.Local("이바다");
            db.JoinPeople(db.ActorsIndex.Find(main)!, db.ActorsIndex.Find(alt)!, true);
            db.UndoBatch(db.ChangeBatches().First());
            Check(db.Book.Group(alt) == alt && a.CastNames.Length == 2, "undo actor links");
            db.ModifyInfo(a, x => x.SetInfo(new WorkInfo { SourceCode = "MOA-017", ProductId = "moa00017", TitleJa = "海へ" }, true));
            db.UndoBatch(db.ChangeBatches().First());
            Check(a.Online == null && a.Code == "", "undo product metadata");
            var apply = new NameRequest(NameMode.Replace, ["김하늘"], ["기차"], ["김봄"], ["철도"]);
            var preview = db.PlanNames([a, fresh], apply);
            Check(preview.Count == 1 && a.Tags.Contains("기차"), "preview never writes and skips unmatched files");
            db.ApplyNames(preview, apply.Caption);
            Check(a.CastNames.Contains("김봄") && a.CastNames.Contains("이바다") && a.Tags.Contains("철도") && a.Tags.Contains("바다"), "replace matched values only");
            db.ChangeHistory([a], WatchChange.Clear);
            db.UndoBatch(db.ChangeBatches().First());
            Check(!a.HasHistory && a.Tags.Contains("기차") && a.CastNames.Contains("김하늘"), "undo cannot resurrect watch history");
            db.AddNames([a, fresh], [], ["공통"]);
            var batch = db.ChangeBatches().First();
            db.AddNames([fresh], [], ["최근"]);
            bool conflict = false;
            try { db.UndoBatch(batch); } catch (InvalidDataException) { conflict = true; }
            Check(conflict && a.Tags.Contains("공통") && fresh.Tags.Contains("최근"), "stale batch rolls back without clobbering newer edits");
            db.UndoBatch(db.ChangeBatches().First());
            db.UndoBatch(batch);
            Check(!a.Tags.Contains("공통") && !fresh.Tags.Contains("공통"), "undo multiple batches in order");
            db.AddNames([a], [], ["임시 태그"]);
            a.Title = "직접 편집한 제목";
            a.Edited = true;
            db.Save(a);
            bool retained = false;
            try { db.UndoBatch(db.ChangeBatches().First()); } catch (InvalidDataException) { retained = true; }
            Check(retained && a.Edited && a.Title == "직접 편집한 제목", "undo cannot clear the manual flag of a later title edit");
            var shell = new Shell(db);
            Hide(shell);
            shell.Show();
            try
            {
                await Until(() => shell.VisibleItems.Count >= 2, "edits library ready");
                var panel = await OpenTestSheet(shell, "배우와 태그 일괄 편집", () => Press(BatchButton(shell, "일괄 편집")));
                Press(BatchButton(panel, "검색 결과 전체 선택"));
                Children<TextBox>(panel).Last(t => t.IsVisible).Text = "한여름";
                var compare = await OpenTestSheet(panel, "태그 일괄 추가", () => Press(BatchButton(panel, "변경 미리보기")));
                Snap(compare, "before-after");
                Press(BatchButton(compare, "변경 적용"));
                await Until(() => !panel.IsVisible && a.Tags.Contains("한여름"), "apply preview from real dialog");
                var history = await OpenTestSheet(shell, "최근 변경 내역", () => shell.ShowChanges(shell));
                Snap(history, "changes");
                var detail = await OpenTestSheet(history, "태그 일괄 추가", () => Press(BatchButton(history, "내용 확인")));
                var confirm = await OpenTestSheet(detail, "변경 되돌리기", () => Press(BatchButton(detail, "전체 되돌리기")));
                Press(BatchButton(confirm, "되돌리기"));
                await Until(() => !a.Tags.Contains("한여름"), "undo preview from dialog");
                history.Close();
                db.KeepChanges(0);
                db.AddNames([a], [], ["보호"]);
                Check(!db.ChangeBatches().Any(), "disable recording and immediately clear log");
                db.KeepChanges(7);
                db.AddNames([a], [], ["보관"]);
                using (var other = new Library()) Check(other.ChangeBatches().Count == 1 && other.ChangeDays == 7, "local retention across restarts");
                db.Restore(Archive.Load(zip, db));
                Check(db.ChangeBatches().Count == 0 && db.Items.Count == 3 && db.FindMovie(c.Key)?.DetachedFrom == moved, "restore keeps offline links and excludes undo records");
            }
            finally { shell.Close(); }
            Log("PASS");
            code = 0;
        }
        catch (Exception ex) { Log("FAILED " + ex); }
        finally { app.Shutdown(code); }
    }

}
#endif

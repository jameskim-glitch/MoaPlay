#if AUDIT
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
namespace MoaPlay;

public static partial class UiAudit
{
    public static async void SplitRun(App app)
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
            string src = Directory.CreateDirectory(Path.Combine(outdir, "농장")).FullName;
            string dst = Directory.CreateDirectory(Path.Combine(outdir, "휴일")).FullName;
            string old = DemoClip("산의 풍경", src, 1).FilePath;
            var first = Scanner.Collect([old], default).Movies.Single();
            first.Rating = 2;
            first.Actors = ["김하늘"];
            first.Tags = ["등산"];
            first.Plays = 3;
            first.Bookmarks = [new(2, null, "아침") { Tags = "해", Actors = "하늘", Plays = 3 }];
            db.Import([first]);
            var moved = Path.Combine(dst, Path.GetFileName(old));
            File.Move(old, moved);
            var second = Scanner.Collect([moved], default).Movies.Single();
            second.Rating = 4;
            second.Plays = 5;
            second.Actors = ["김달빛"];
            second.Tags = ["여행"];
            second.Bookmarks = [new(2, null, "노을") { Tags = "별", Actors = "달빛", Plays = 2 }];
            db.Import([second]);
            db.SaveShelves([new(Guid.NewGuid().ToString("N"), "경치", false, [new(first.Key), new(second.Key)])]);
            db.CommitSettings(p => p.TitleGroups = [new(Guid.NewGuid().ToString("N"), "풍경", false, [first.Key, second.Key], second.Key)]);
            db.PutLocal("film-terms", new TranslationTerm[] { new("山", "산") }, second.Key);
            db.SetQueueChoice(true);
            var initial = new ListPlayback("아침", [new(first.Key), new(second.Key)], 1) { Epoch = db.QueueEpoch };
            db.StoreQueue(initial, 2.25, true);
            void Merge(Library lib)
            {
                var link = LinkRepair.Find([.. lib.Items], dst, new Progress<double>(), default).Single(x => x.Key == first.Key);
                lib.RelinkMany([link with { PreferRegistered = true }]);
            }
            Merge(db);
            var joined = db.FindMovie(first.Key)!;
            Check(joined.Scenes.Single() is { Name: "노을", Plays: 5, Tags: "해, 별", Actors: "하늘, 달빛" } &&
                joined.Plays == 8 && joined.Rating == 4 && pref.TitleGroups.Count == 0, "joined history, actors, mark and tags");
            var file = db.KnownBackups().Single();
            Check(Archive.Load(file.PathName).Movies.Count == 2 && db.ChangeBatches().Single().Caption == "영상 등록 병합", "both originals in verified ZIP");
            var record = db.ChangeBatches().Single();
            bool Refused()
            {
                try { db.UndoBatch(record); return false; }
                catch (InvalidDataException) { return db.Items.Count == 1 && db.ChangeBatches().Single() == record; }
            }
            joined.Plays++;
            Check(Refused(), "do not lose a newer play");
            joined.Plays--;
            db.PutLocal("film-terms", new TranslationTerm[] { new("山", "언덕") }, first.Key);
            Check(Refused() && db.FindMovie(second.Key) == null, "do not move edited subtitle workspace");
            db.PutLocal("film-terms", new TranslationTerm[] { new("山", "산") }, first.Key);
            var stamp = File.GetLastWriteTimeUtc(file.PathName);
            File.SetLastWriteTimeUtc(file.PathName, stamp.AddHours(-2));
            Check(Refused(), "refuse changed archive");
            File.SetLastWriteTimeUtc(file.PathName, stamp);
            using var lib = new Library();
            var unrelated = DemoClip("저녁 물결", outdir, 3);
            lib.Import([unrelated]);
            lib.SaveShelves([..lib.Settings.Shelves, new(Guid.NewGuid().ToString("N"), "영화", false, [new(unrelated.Key)])]);
            var shell = new Shell(lib);
            Hide(shell);
            shell.Show();
            try
            {
                await Until(() => shell.VisibleItems.Count == 2, "loaded merged state");
                var history = await OpenTestSheet(shell, "최근 변경 내역", () => shell.ShowChanges(shell));
                Snap(history, "history");
                var detail = await OpenTestSheet(history, "영상 등록 병합", () => Press(BatchButton(history, "내용 확인")));
                var confirm = await OpenTestSheet(detail, "등록 분리 확인", () => Press(BatchButton(detail, "병합 전으로 분리")));
                Press(BatchButton(confirm, "분리하기"));
                await Until(() => !detail.IsVisible || detail.Warning.Text != "", "processed split");
                Check(!detail.IsVisible, "split after relaunch " + detail.Warning.Text);
                history.Close();
                var a = lib.FindMovie(first.Key)!;
                var b = lib.FindMovie(second.Key)!;
                Check(a.Unavailable && a.Plays == 3 && a.Rating == 2 && a.Scenes.Single().Name == "아침" &&
                    !b.Unavailable && b.Plays == 5 && b.Rating == 4 && b.Scenes.Single().Plays == 2 &&
                    a.FilePath == old && b.FilePath == moved && File.Exists(moved) && !File.Exists(old), "restore both records without moving originals");
                Check(lib.Settings.Shelves.Count == 2 && lib.Settings.Shelves[0].Items.Length == 2 && lib.Settings.TitleGroups.Single().Primary == b.Key &&
                    lib.Local<TranslationTerm[]>("film-terms", b.Key)?.Length == 1 && lib.Local<TranslationTerm[]>("film-terms", a.Key) == null, "restore only involved lists, groups and subtitle owners");
                Check(lib.ReadQueue() is { Order.Index: 1, Order.Entries.Length: 2, Position: 2.25 } restored && restored.Order.Current.Key == b.Key &&
                    lib.Recent<MergeQueue>("merge-queue").Count == 0, "restore saved cursor and forget split checkpoint");
                var tags = await OpenTestSheet(shell, "태그 관리", shell.ManageTags);
                var list = Children<ListBox>(tags.Body).Single(l => l.Items.Count > 0 && l.Items[0] is ManagedTag);
                list.SelectAll();
                var edit = await OpenTestSheet(tags, "태그 병합", () => Press(BatchButton(tags, "태그 병합")));
                Children<TextBox>(edit.Body).First().Text = "자연";
                var preview = await OpenTestSheet(edit, "태그 병합 확인", () => Press(BatchButton(edit, "병합 저장")));
                Snap(preview, "tags");
                Press(BatchButton(preview, "병합"));
                await Until(() => !edit.IsVisible || edit.Warning.Text != "", "tag merge processed");
                Check(!edit.IsVisible && a.TagNames.Single() == "자연" && b.TagNames.Single() == "자연" &&
                    lib.KnownBackups().Count == 2, "tag preview and backup " + edit.Warning.Text);
                tags.Close();
                lib.UndoBatch(lib.ChangeBatches().First());
                Check(a.TagNames.Single() == "등산" && b.TagNames.Single() == "여행", "unmerge display tags");
                var left = lib.ActorsIndex.Find(ActorKey.Local("김하늘"))!;
                var right = lib.ActorsIndex.Find(ActorKey.Local("김달빛"))!;
                var actor = await OpenTestSheet(shell, "활동명 비교", () => ActorLinker.Compare(shell, shell, left, right, "").ShowForm());
                var cast = await OpenTestSheet(actor, "활동명 병합 미리보기", () => Press(BatchButton(actor, "영향 받는 영상")));
                Snap(cast, "names");
                cast.Close();
                ClickChoice(Children<CheckBox>(actor.Body).Single());
                Press(BatchButton(actor, "한 명으로 묶기"));
                await Until(() => !actor.IsVisible || actor.Warning.Text != "", "actor merge processed");
                Check(!actor.IsVisible && lib.KnownBackups().Count == 3 && a.CastNames.Single() == b.CastNames.Single(), "actor preview and backup " + actor.Warning.Text);
                lib.UndoBatch(lib.ChangeBatches().First());
                Check(a.CastNames.Single() != b.CastNames.Single(), "unmerge actor");
            }
            finally { shell.Close(); }
            Merge(lib);
            lib.DiscardQueue();
            lib.UndoBatch(lib.ChangeBatches().First());
            Check(lib.ReadQueue() == null && !lib.HasQueue, "never bring back discarded queue");
            lib.KeepChanges(30, 0);
            string big = new('x', 2300000);
            lib.UpdateWorkspace(tx =>
            {
                foreach (var batch in new[] { "early", "later" })
                    for (int i = 0; i < 2; i++) lib.RecordEdit(tx, batch, batch, "test", i.ToString(), "", big, "대량 변경");
            });
            Check(lib.ChangeBytes() > 8 * 1024 * 1024, "large batches created");
            lib.KeepChanges(30, 8);
            using var again = new Library();
            Check(again.ChangeMegabytes == 8 && again.ChangeBatches() is [{ Caption: "later", Count: 2 }] &&
                again.ChangeBytes() < 8 * 1024 * 1024 && again.Items.Count == 3, "quota keeps whole latest operation across restart");
            Log("PASS");
            code = 0;
        }
        catch (Exception ex) { Log("FAILED " + ex); }
        finally { app.Shutdown(code); }
    }

}
#endif

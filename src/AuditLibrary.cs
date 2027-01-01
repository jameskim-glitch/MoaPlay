#if AUDIT
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Media.Imaging;
using Microsoft.Data.Sqlite;
namespace MoaPlay;

public static partial class UiAudit
{
    static void HideSheet(Sheet sheet)
    {
        sheet.WindowStartupLocation = WindowStartupLocation.Manual;
        sheet.ShowInTaskbar = false;
        sheet.ShowActivated = false;
        sheet.Left = -8400;
        sheet.Top = -8000;
    }
    public static async void StoreRun(App app)
    {
        if (string.IsNullOrEmpty(outdir))
        {
            app.Shutdown(2);
            return;
        }
        app.DispatcherUnhandledException += (_, e) => { Log("unhandled " + e.Exception); e.Handled = true; app.Shutdown(4); };
        try
        {
            Paths.Init();
            RuleTests();
            string demo = Path.Combine(AppContext.BaseDirectory, "Sample", "바다로 가는 기차.mp4");
            var frame = await Media.Still(demo, 1.93, 1000, default);
            using var memory = new MemoryStream();
            var codec = new JpegBitmapEncoder { QualityLevel = 95 };
            codec.Frames.Add(BitmapFrame.Create(frame));
            codec.Save(memory);
            var portrait = Path.Combine(outdir, "test-avatar.jpg");
            MakeCover(portrait, 4);
            var http = new MockHttp(memory.ToArray(), File.ReadAllBytes(portrait));
            using var client = new HttpClient(http);
            var api = new Fanza(client);
            await NetworkTests(api, http);
            var folder = Directory.CreateDirectory(Path.Combine(outdir, "PRIVATE", "SONE-123")).FullName;
            string FileFor(string name)
            {
                var p = Path.Combine(folder, name + ".mp4");
                File.Copy(demo, p, true);
                return p;
            }
            string previous = FileFor("여름의 기억");
            using (var old = new Library())
            {
                var entry = new Movie { FilePath = previous, Rating = 4, Plays = 7, Title = "직접 지은 제목", Actors = ["하늘"], Tags = ["일상"] };
                old.Import([entry]);
            }
            using (var conn = new SqliteConnection("Data Source=" + Paths.Db + ";Pooling=False"))
            {
                conn.Open();
                var c = conn.CreateCommand();
                c.CommandText = @"PRAGMA user_version=0; UPDATE items SET doc=json_remove(doc,'$.Online','$.Description','$.TitleFixed','$.HiddenCredits','$.MatchNote','$.CodeFixed','$.PreferOnlineCover');";
                c.ExecuteNonQuery();
            }
            using var db = new Library();
            Check(db.Items.Count == 1 && db.Items[0].Plays == 7 && Directory.EnumerateFiles(Paths.Root, "업데이트전*.zip").Count() == 1, "1.0 automatic backup and load");
            var shell = new Shell(db, api);
            Hide(shell);
            shell.Show();
            await Task.Delay(450);
            db.Settings.LocalizeCatalog = false;
            await RecoveryChecks(shell, api, http, demo);
            string a = FileFor("SONE-458-A"), b = FileFor("SONE-458-B"), normal = FileFor("IMG_20250608"), ambiguous = FileFor("ADN-414 SONE-458");
            File.WriteAllText(Path.ChangeExtension(a, "nfo"), "<movie><title>내 영상 제목</title><plot>기존 소개 유지</plot><actor><name>모리 하나</name></actor><actor><name>이지안</name></actor><tag>여행</tag></movie>");
            MakeCover(Path.ChangeExtension(a, "jpg"), 1);
            shell.Add([folder]);
            await Until(() => shell.importing == null && !shell.CatalogJobs.Busy, "auto scan and lookup", 18000);
            var item = db.Items.First(m => m.FilePath == a);
            var second = db.Items.First(m => m.FilePath == b);
            Check(db.Items.Count == 5 && http.Count == 1 && shell.CatalogJobs.Updated == 2, "one lookup per split code, no unrelated requests");
            Check(item.Online != null && item.Online.HasImage && item.Online.PlotJa.StartsWith("海辺") && item.CastNames.Length == 3 && item.DisplayPlot == "기존 소개 유지" && item.DisplayTitle == "내 영상 제목" && item.Tags.SequenceEqual(["여행"]) && !item.UseJacket && second.UseJacket, "merge, local cover, NFO, tags, cast deduplicated");
            Check(new Filter(Actor: "森はな").Apply(db.Items).Count == 2 && new Filter(Actor: "모리하나").Apply(db.Items).Count == 2 && new Filter(Actor: "Mori Hana").Apply(db.Items).Count == 2, "multilingual cast search");
            Check(new Filter(Work: WorkState.Stored).Apply(db.Items).Count == 2 && new Filter(Work: WorkState.Pending).Apply(db.Items).Count == 3 && new Filter(Work: WorkState.NoCode).Apply(db.Items).Count == 3, "stored, pending and missing-code filters");
            item.Rating = 5;
            item.Plays = 12;
            item.Favorite = true;
            item.Resume = 4.5;
            item.Edited = true;
            string sub = db.SaveCaptionCopy(item, [new(1, 3, "시험 자막")], "ko");
            item.Attach("한국어", sub);
            db.Save(item);
            shell.Add([folder], true);
            await Until(() => shell.importing == null && !shell.CatalogJobs.Busy, "second scan");
            item = db.Items.First(m => m.FilePath == a);
            second = db.Items.First(m => m.FilePath == b);
            Check(http.Count == 1 && item.Online?.HasImage == true && item.Rating == 5 && item.Plays == 12 && item.Subtitle == sub, "rescan, watch state and local captions preserved");
            await GenreChecks(shell, db, http, item, second);
            db.ModifyInfo(item, m => m.PreferOnlineCover = true);
            Check(item.UseJacket && File.Exists(item.Cover), "non-destructive cover selection");
            var copy = item.Copy();
            copy.EditCast(["이지안", "다른 배우"]);
            Check(copy.CastNames.SequenceEqual(["이지안", "다른 배우"]) && !copy.AllActorNames.Contains("森はな"), "manual cast removal stays hidden");
            http.Kind = "wrong";
            shell.CatalogJobs.Submit([item], true, translate: false);
            await shell.CatalogJobs.Completion;
            Check(item.MatchNote != "" && item.Online?.HasImage == true && item.Plays == 12, "incorrect refresh preserves prior record");
            Check(new Filter(Work: WorkState.Failed).Apply(db.Items).Single() == item, "failed refresh remains discoverable");
            http.Kind = "ok";
            var saved = item.Online;
            shell.CatalogJobs.Submit([item], true, translate: false);
            await Task.Delay(25);
            shell.CatalogJobs.Cancel();
            await shell.CatalogJobs.Completion;
            Check(ReferenceEquals(item.Online, saved) && !shell.CatalogJobs.Busy, "cancellation");
            shell.CatalogJobs.Submit([item], true, translate: false);
            await Task.Delay(20);
            db.ModifyInfo(item, m => { m.DropInfo(); m.CodeFixed = true; m.Code = "MOA-017"; });
            await shell.CatalogJobs.Completion;
            Check(item.Online == null && item.Code == "MOA-017" && item.Plays == 12 && item.Rating == 5, "late response after changing code ignored");
            var manual = FileFor("바다로 가는 기차");
            db.Import([new Movie { FilePath = manual, Rating = 5, Tags = ["기차", "여행", "다시 보기"] }]);
            var selected = db.Items.Last();
            var details = new WorkDialog(shell, shell, selected);
            HideSheet(details.Sheet);
            Exception? dialogError = null;
            details.Sheet.Loaded += async (_, _) =>
            {
                try
                {
                    details.InputCode.Text = "MOA-017";
                    await details.Lookup();
                    await Task.Delay(190);
                    Check(!selected.HasMatch, "preview remains uncommitted");
                    Snap(details.Sheet, "10-preview");
                    details.Commit();
                }
                catch (Exception ex) { dialogError = ex; }
                finally { if (details.Sheet.IsVisible) details.Sheet.Close(); }
            };
            details.Open();
            if (dialogError != null)
                throw dialogError;
            Check(selected.Online?.HasImage == true && selected.CodeFixed && selected.Code == "MOA-017", "apply reviewed record");
            var demoWork = selected.Online! with
            {
                TitleKo = "바다로 가는 기차",
                PlotKo = "바닷가 마을을 달리는 기차. 두 사람은 다음 역에서 내립니다.",
                Released = "2026-08-02"
            };
            db.ModifyInfo(selected, m => m.SetInfo(demoWork, true));
            Check(new Filter(Query: "바닷가 森はな").Apply(db.Items).Single() == selected, "search both languages, synopsis and actor");
            var temp = selected.Copy();
            temp.DropInfo();
            Check(!new Filter(Query: "바닷가").Apply([temp]).Any() && new Filter(Query: "바닷가").Apply([selected]).Count == 1, "search updates after unlink, independent copy");
            var sequence = Enumerable.Range(1, 10000).Select(i => new Movie { FilePath = Path.Combine(folder, i.ToString() + ".mp4"), Online = demoWork }).ToArray();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Check(new Filter(Query: "모리 하나 기차").Apply(sequence).Count == sequence.Length, "10k search");
            long cold = clock.ElapsedMilliseconds;
            clock.Restart();
            Check(new Filter(Query: "森はな 바닷가 다음").Apply(sequence).Count == sequence.Length, "10k cached search");
            Log($"10k catalog search cold {cold}ms warm {clock.ElapsedMilliseconds}ms");
            var infoView = new WorkDialog(shell, shell, selected);
            HideSheet(infoView.Sheet);
            infoView.Sheet.Show();
            await Task.Delay(400);
            Snap(infoView.Sheet, "11-info");
            await TermChecks(infoView, db, selected, second);
            infoView.Sheet.Close();
            await TagViewChecks(shell, selected);
            db.Settings.LocalizeCatalog = true;
            db.SaveSettings();
            var panel = shell.BuildStorePanel();
            HideSheet(panel);
            panel.Show();
            await Task.Delay(280);
            Snap(panel, "12-panel");
            panel.Close();
            shell.Refresh();
            await Task.Delay(1150);
            Snap(shell, "13-records");
            http.Kind = "photo";
            db.Settings.CatalogPhotos = false;
            shell.CatalogJobs.Submit([second], true, translate: false);
            await shell.CatalogJobs.Completion;
            Check(second.Online!.MissingPhotos, "portrait disabled at fetch");
            db.Settings.CatalogPhotos = true;
            shell.CatalogJobs.Submit([second], false, translate: false);
            await shell.CatalogJobs.Completion;
            Check(!second.Online.MissingPhotos && File.Exists(second.Online.Cast[0].Portrait), "repair missing portraits without forcing all");
            var zip = Path.Combine(outdir, "catalog.zip");
            Archive.Save(db, zip);
            var back = Archive.Load(zip);
            Check(back.Movies.Count == 6 && back.Movies.Any(m => m.Online?.PlotKo.Contains("바닷가") == true), "metadata archive");
            shell.Close();
            await Task.Delay(200);
            var originalRoot = Paths.Root;
            Paths.Root = Path.Combine(outdir, "another profile");
            Paths.Init();
            using (var restored = new Library())
            {
                restored.Restore(Archive.Load(zip, restored));
                var v = restored.Items.First(m => m.Key == selected.Key);
                var photoWork = restored.Items.First(m => m.Key == second.Key).Online!;
                Check(v.HasTag("청춘물") && v.HasTag("다시 보기") && !restored.FindMovie(second.Key)!.HasTag("풍경") && v.HasTag("풍경"), "portable genre aliases, manual and hidden tags");
                Check(photoWork.ImageKey != photoWork.Cast[0].PhotoKey && File.Exists(photoWork.Cast[0].Portrait), "separate portrait in restored backup");
                Check(v.Online?.HasImage == true && v.DisplayTitle == "바다로 가는 기차" && v.CastNames.Contains("모리 하나") && restored.Items.Any(m => m.Plays == 12 && File.Exists(m.Subtitle)), "independent cover, caption and record restore");
            }
            Paths.Root = originalRoot;
            using (var opened = new Library())
            {
                var restored = opened.Items.Single(x => x.Key == selected.Key);
                Check(restored.HasTag("청춘물") && restored.HasTag("드라마") && opened.FindMovie(second.Key)!.HiddenGenres.Length > 0, "persist corrected and hidden tags after reopening");
                Check(restored.Online != null && restored.UseJacket && restored.DisplayPlot == demoWork.PlotKo && opened.Settings.AutoCatalog && Directory.EnumerateFiles(Paths.Root, "업데이트전*.zip").Count() == 1, "reopened DB, one migration snapshot");
            }
            Log("PASS");
            app.Shutdown(0);
        }
        catch (Exception e) { Log("FAILED " + e); app.Shutdown(1); }
    }
}
#endif

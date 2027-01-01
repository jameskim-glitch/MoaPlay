#if AUDIT
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
namespace MoaPlay;

public static partial class UiAudit
{
    public static async void RestoreRun(App app)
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
            var a = DemoClip("노을과 파도", outdir, 1);
            var b = DemoClip("기차 여행", outdir, 2);
            var sub = Path.ChangeExtension(a.FilePath, "ko.srt");
            Subs.Export(sub, SampleKo);
            a.Tracks.Add(new("외부 자막", sub));
            a.FileSample = MediaIdentity.Sample(a.FilePath, a.Size, a.Stamp);
            a.Rating = 5;
            a.Favorite = true;
            a.Tags = ["여름", "바다"];
            a.Actors = ["이하늘"];
            a.Bookmarks = [new(1, null, "노을") { Plays = 12, Stars = 5, Tags = "저녁" }, new(3, null, "정거장")];
            a.Plays = 3;
            a.Resume = 2.5;
            b.Rating = 3;
            db.Import([a, b]);
            var zip = Path.Combine(outdir, "여행 보관함.zip");
            Archive.Save(db, zip);
            a.Rating = 2;
            a.Favorite = false;
            a.Tags = ["풍경"];
            a.Actors = ["윤아름"];
            a.Bookmarks = [new(1, null, "저녁 하늘") { Plays = 4 }, new(6, null, "갈매기")];
            a.Plays = 0;
            a.Resume = 0;
            b.Rating = 0;
            db.Save(a);
            db.Save(b);
            string current = Recovery.Signature(a);
            var last = Archive.Load(zip);
            var plan = Recovery.Compare(db, last);
            Check(plan.Rows.Length == 2 && plan.Rows.Single(x => x.Live == a).Changes.Length == 6 &&
                current == Recovery.Signature(a) && !Directory.EnumerateFiles(Paths.Captions).Any(), "compare metadata without extracting any files");
            var older = last.Movies[0].Copy();
            older.Size += 10;
            Check(Recovery.Compare(db, last with { Movies = [older] }).Conflict == 1, "refuse changed identity");
            var stale = plan.Rows.Single(x => x.Live == a);
            a.Favorite = true;
            bool blocked = false;
            try { db.RestoreFieldsFrom([stale], RestoreFields.All); } catch (InvalidDataException) { blocked = true; }
            Check(blocked && a.Rating == 2 && db.KnownBackups().Count == 0, "reject preview changed before commit");
            a.Favorite = false;
            void ChangeSample()
            {
                using (var stream = File.Open(a.FilePath, FileMode.Open, FileAccess.ReadWrite))
                {
                    stream.Position = 1023;
                    byte value = (byte)stream.ReadByte();
                    stream.Position--;
                    stream.WriteByte((byte)(value ^ 1));
                }
                File.SetLastWriteTimeUtc(a.FilePath, new DateTime(a.Stamp, DateTimeKind.Utc));
            }
            ChangeSample();
            blocked = false;
            try { db.RestoreFieldsFrom([stale], RestoreFields.All); } catch (InvalidDataException) { blocked = true; }
            Check(blocked && a.Rating == 2 && a.Actors.Single() == "윤아름", "reject replaced file with same size and timestamp after preview");
            ChangeSample();
            var before = db.RestoreFieldsFrom([stale], RestoreFields.Marks | RestoreFields.Actors);
            Check(a.Actors.Single() == "이하늘" && a.Scenes[0].Name == "노을" && a.Scenes[0].Plays == 4 &&
                a.Plays == 0 && a.Tags.Single() == "풍경" && b.Rating == 0, "select fields without plays or other movies");
            Check(Archive.Load(before.PathName).Movies.Single(m => m.Key == a.Key).Actors.Single() == "윤아름" &&
                db.KnownBackups().Contains(before), "verified pre-restore backup is discoverable for data cleanup");
            var shell = new Shell(db);
            Hide(shell);
            shell.Show();
            try
            {
                await Until(() => shell.VisibleItems.Count == 2, "ready");
                bool cancelled = false;
                var job = await OpenTestSheet(shell, "백업 취소 확인", () =>
                {
                    try
                    {
                        ArchiveWork.Run(shell, "백업 취소 확인", token =>
                        {
                            token.WaitHandle.WaitOne(TimeSpan.FromSeconds(5));
                            token.ThrowIfCancellationRequested();
                            return true;
                        });
                    }
                    catch (OperationCanceledException) { cancelled = true; }
                });
                Press(BatchButton(job, "취소"));
                await Until(() => cancelled && !shell.HasPrompt && !job.IsVisible, "cancel IO without blocking dialog or changing library");
                var w = await OpenTestSheet(shell, "항목 선택 복원", () => shell.RestorePanel(shell, zip));
                foreach (var name in new[] { "태그", "시청 기록" })
                    ClickChoice(Children<CheckBox>(w.Body).Single(x => x.Content?.ToString() == name));
                Children<TextBox>(w.Body).First().Text = "노을";
                Press(BatchButton(w, "검색 결과 전체 선택"));
                w.UpdateLayout();
                Snap(w, "compare");
                var detail = await OpenTestSheet(w, "복원 전후 상세 비교", () => Press(BatchButton(w, "상세 비교")));
                Snap(detail, "details");
                detail.Close();
                var confirm = await OpenTestSheet(w, "선택 항목 복원 확인", () => Press(BatchButton(w, "선택 복원")));
                Press(BatchButton(confirm, "백업 후 복원"));
                await Until(() => !w.IsVisible || w.Warning.Text != "", "selective restore processed");
                Check(!w.IsVisible, "selective restore closes " + w.Warning.Text);
                Check(a.Rating == 5 && a.Tags.Contains("바다") && a.Plays == 3 && a.Resume == 2.5 && a.Scenes[0].Plays == 12 &&
                    !a.Favorite && b.Rating == 0, "restore film and scene history, tags and stars but not favorite");
                Check(File.Exists(a.FilePath) && Subs.Read(sub).Count == SampleKo.Length && a.Tracks.Single().File == sub, "media and external subtitle preserved");
                using var reopened = new Library();
                Check(Recovery.Signature(reopened.FindMovie(a.Key)!) == Recovery.Signature(a), "disk and screen consistent");
            }
            finally { shell.Close(); }
            var valid = db.KnownBackups()[0];
            var folder = Path.Combine(Paths.Root, "Backups");
            var policy = new BackupPolicy(true, 1, 10, 30, folder) { Megabytes = 1 };
            var first = RollingBackup.Save(policy, [], default);
            db.CommitBackup(first);
            using (var extra = System.IO.Compression.ZipFile.Open(first.Created.File.PathName, System.IO.Compression.ZipArchiveMode.Update))
            {
                var art = extra.CreateEntry("covers/" + new string('f', 64) + ".jpg", System.IO.Compression.CompressionLevel.NoCompression);
                using var stream = art.Open();
                stream.Write(new byte[1100000]);
            }
            var large = first.Created with { File = BackupFile.Inspect(first.Created.File.PathName) };
            var later = RollingBackup.Save(policy, [large], default);
            Check(!File.Exists(large.File.PathName) && later.Removed.Count == 1 && File.Exists(later.Created.File.PathName) && File.Exists(valid.PathName), "quota expires only registered auto ZIP after verified replacement");
            Log("PASS");
            code = 0;
        }
        catch (Exception ex) { Log("FAILED " + ex); }
        finally { app.Shutdown(code); }
    }

}
#endif

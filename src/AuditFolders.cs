#if AUDIT
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
namespace MoaPlay;

public static partial class UiAudit
{
    public static async void FoldersRun(App app)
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
            string dir = Directory.CreateDirectory(Path.Combine(outdir, "여행 영상")).FullName;
            string skip = Directory.CreateDirectory(Path.Combine(dir, "받는 중")).FullName;
            string include = Directory.CreateDirectory(Path.Combine(dir, "완료")).FullName;
            string offline = Directory.CreateDirectory(Path.Combine(outdir, "외장 드라이브")).FullName;
            var original = DemoClip("원본", skip, 1);
            var disconnected = DemoClip("저녁", offline, 2);
            db.Import([disconnected]);
            pref.Folders = [dir, offline];
            db.SaveSettings();
            var policy = new FolderPolicy([dir, offline], [skip]);
            db.SaveFolderPolicy(policy);
            Check(!policy.Watches(original.FilePath) && policy.Watches(include) && !policy.Watches(dir + "-다른"), "folder boundaries and exclusion");
            Directory.Move(offline, offline + "_away");
            using (var feed = new FolderFeed(policy))
            {
                var empty = await feed.Read(db.WatchSnapshot(), feed.Token);
                Check(empty.Ready.Count == 0 && empty.Missing.Count == 0, "offline whole drive and excluded nested directory ignored");
            }
            Directory.Move(offline + "_away", offline);
            using (var reopened = new Library())
                Check(reopened.LocalFolders.Roots.Length == 2 && reopened.LocalFolders.Excluded.Single() == skip, "local folder opt-in survives restart");
            var shell = new Shell(db);
            Hide(shell);
            shell.Show();
            try
            {
                await Until(() => shell.VisibleItems.Count == 1, "start watcher");
                var dialog = await OpenTestSheet(shell, "폴더 변경 자동 감지", () => shell.FolderOptions(shell));
                Check(Children<CheckBox>(dialog).Count(c => c.IsChecked == true) == 2, "options reflect local roots");
                dialog.UpdateLayout();
                foreach (var label in Children<TextBlock>(dialog).Where(t => t.Text.Contains(outdir)))
                    label.Text = label.Text.Replace(outdir, @"D:\보관함");
                foreach (var box in Children<CheckBox>(dialog).Where(c => c.Content is string path && path.Contains(outdir)))
                    box.Content = ((string)box.Content).Replace(outdir, @"D:\보관함");
                Snap(dialog, "folder-watch");
                dialog.Close();
                string path = Path.Combine(include, "바다로 가는 기차.mp4");
                using (var writing = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite))
                {
                    using var sourceStream = File.OpenRead(original.FilePath);
                    await sourceStream.CopyToAsync(writing);
                    writing.Flush();
                    await Task.Delay(6200);
                    Check(db.Items.Count == 1, "valid video kept out while writer holds file");
                }
                await Until(() => db.Items.Count == 2, "automatically register only after stable and playable", 24000);
                var imported = db.Items.Single(m => m.FilePath == path);
                string id = imported.Key;
                imported.Rating = 5;
                imported.Bookmarks = [new(1, null, "여름 기차")];
                db.Save(imported);
                Check(imported.FileSample != null && imported.Width > 0 && imported.Duration > 0, "probe dimensions and sample");
                string sub = Path.ChangeExtension(path, "ko.srt");
                Subs.Export(sub, SampleKo);
                await Until(() => db.FindMovie(id)?.Tracks.Any(t => t.File == sub) == true, "sidecar added after movie", 18000);
                string moved = Path.Combine(include, "기차 여행.mp4");
                File.Move(path, moved);
                File.Move(sub, Path.ChangeExtension(moved, "ko.srt"));
                await Until(() => db.FindMovie(id)?.FilePath == moved, "automatic rename uses sample, timestamp and unique prior", 20000);
                var latest = db.FindMovie(id)!;
                Check(db.Items.Count == 2 && latest.Rating == 5 && latest.Scenes.Single().Name == "여름 기차" && File.Exists(latest.Subtitle),
                    "rename keeps rating marks and sidecar");
                disconnected.Added = DateTime.UtcNow.AddDays(-31);
                db.Save(disconnected);
                shell.Navigate(Section.Inbox);
                Check(shell.VisibleItems.Count == 1 && shell.VisibleItems.Single().Key == id, "recent inbox is rolling 30-day view");
                string toExclude = Path.Combine(skip, Path.GetFileName(moved));
                File.Move(moved, toExclude);
                await Until(() => db.FindMovie(id)?.Unavailable == true, "vanished file retained offline", 16000);
                File.Copy(original.FilePath, moved);
                await Until(() => db.FindMovie(id) is { Unavailable: false }, "reconnect existing same content", 20000);
                DateTime stamp = File.GetLastWriteTimeUtc(moved);
                using (var edit = new FileStream(moved, FileMode.Open, FileAccess.ReadWrite))
                {
                    edit.Position = 24000;
                    int value = edit.ReadByte();
                    edit.Position--;
                    edit.WriteByte((byte)(value ^ 1));
                }
                File.SetLastWriteTimeUtc(moved, stamp);
                await Until(() => db.FindMovie(id)?.NeedsFileCheck == true, "watch event rechecks changed content despite matching size and date", 22000);
                Check(db.FindMovie(id)!.Stamp == stamp.Ticks, "unchanged timestamp evidence");
                db.ResolveFiles([db.ChangedFiles(Scanner.Collect([moved], default).Movies).Single() with { Decision = ChangedChoice.Keep }]);
                using (var append = new FileStream(moved, FileMode.Append)) append.WriteByte(1);
                await Until(() => db.FindMovie(id)?.NeedsFileCheck == true, "changed file quarantined and never auto accepted", 20000);
                Check(db.FindMovie(id) is { Rating: 5, Unavailable: true }, "review still has former rating");
                db.SaveFolderPolicy(FolderPolicy.Off);
                shell.ResetFolderFeed();
                File.Copy(original.FilePath, Path.Combine(dir, "자동 추가 끔.mp4"));
                await Task.Delay(4600);
                Check(db.Items.Count == 2, "disable stops monitoring");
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

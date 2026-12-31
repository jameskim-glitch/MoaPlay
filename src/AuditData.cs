#if AUDIT
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Text.Json;

namespace MoaPlay;

public static partial class UiAudit
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateHardLinkW(string path, string existing, IntPtr security);

    public static async void DataRun(App app)
    {
        // Never run a cleanup test against an existing profile, even if the
        // calling environment points at an installed copy of MoaPlay.
        if (!Path.IsPathFullyQualified(outdir) || string.IsNullOrWhiteSpace(outdir))
        {
            app.Shutdown(2);
            return;
        }
        var sandbox = Path.Combine(outdir, "isolated-" + Guid.NewGuid().ToString("N"));
        if (Directory.Exists(sandbox)) { app.Shutdown(2); return; }
        int code = 1;
        app.DispatcherUnhandledException += (_, e) => { Log("UNHANDLED " + e.Exception); e.Handled = true; app.Shutdown(4); };
        try
        {
            Directory.CreateDirectory(sandbox);
            string NewProfile(string name)
            {
                Paths.Root = Path.Combine(sandbox, name);
                if (Directory.Exists(Paths.Root) || !Path.GetFullPath(Paths.Root).StartsWith(sandbox + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Fresh test profile required.");
                Paths.Init();
                return Paths.Root;
            }
            string root = NewProfile("보관함");
            var kept = new Dictionary<string, byte[]>();
            string Keep(string path, string text)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, text);
                kept.Add(path, File.ReadAllBytes(path));
                return path;
            }
            string movie = Keep(Path.Combine(root, "내 자료", "예제.mp4"), "original test movie");
            string external = Keep(Path.Combine(root, "내 자료", "예제.ko.srt"), "external subtitles");
            string userSub = Keep(Path.Combine(Paths.Captions, "내가 만든 자막.srt"), "user");
            string originalCover = Keep(Path.Combine(Paths.Jackets, "수동.jpg"), "personal file");
            string generatedShape = Keep(Path.Combine(Paths.Captions,
                $"{Guid.NewGuid():N}.20261201-121205123.{Guid.NewGuid():N}.ko.srt"), "explicit external selection");
            Keep(Path.Combine(root, "다른 프로그램.zip"), "not a ZIP");
            Keep(Path.Combine(root, "movie.mkv"), "unregistered movie");
            Keep(Path.Combine(Paths.Cache, "real.vtt"), "external vtt");
            Keep(Path.Combine(root, "note.txt"), "other data");
            string mixedZip = Path.Combine(root, "문서 모음.zip");
            using (var zip = ZipFile.Open(mixedZip, ZipArchiveMode.Create))
            {
                using (var w = new StreamWriter(zip.CreateEntry("MoaPlay.json").Open()))
                    w.Write("""{"Version":1,"Movies":[],"Settings":{"Folders":[]},"CaptionsRoot":"C:\\test"}""");
                zip.CreateEntry("my-video.mp4");
            }
            kept.Add(mixedZip, File.ReadAllBytes(mixedZip));
            void Unchanged(string step) => Check(kept.All(pair => File.Exists(pair.Key) &&
                pair.Value.SequenceEqual(File.ReadAllBytes(pair.Key))), step + " preserves all external media, subtitles and unknown files");
            void Rejected(Action action, string step)
            {
                bool failed = false;
                try { action(); }
                catch (Exception e) when (e is IOException or InvalidOperationException or InvalidDataException or UnauthorizedAccessException)
                { failed = true; }
                Check(failed, step);
            }
            using (var db = new Library())
            {
                db.Settings.AutoCatalog = false;
                db.Settings.Volume = 37;
                db.Settings.Folders = [Path.GetDirectoryName(movie)!];
                db.Settings.WordRules["테○트"] = "테스트";
                db.SaveSettings();
                var m = new Movie
                {
                    Title = "직접 쓴 제목", FilePath = movie, Plays = 6, LastPlayed = DateTime.UtcNow,
                    Bookmarks = [new(1.5, null, "첫 장면"), new(2, 3, "반복")], Favorite = true, Rating = 5,
                    Resume = 4, Duration = 12, HiddenFromWatching = true, Actors = ["직접 등록한 배우"], Tags = ["소장"]
                };
                m.Attach("외부 자막  ·  예제", external);
                m.Attach("외부 자막  ·  직접 선택", generatedShape);
                string used = db.SaveCaptionCopy(m, [new(1, 2, "가상 자막")], "edit");
                string original = db.SaveCaptionCopy(m, [new(1, 2, "例文")], "ja");
                m.Attach("직접 편집", used, original);
                string unused = db.SaveCaptionCopy(new Movie(), [new(1, 2, "고아 자막")], "ko");
                string restore = Path.Combine(Paths.Captions, $"{m.Key}.{Guid.NewGuid():N}.restored.srt");
                File.WriteAllText(restore, "restored");
                db.RegisterCopy(restore);
                m.Attach("복원한 사본", restore);
                string onlineKey = new('a', 64), localKey = new('b', 64);
                File.WriteAllText(Artwork.PathFor(onlineKey), "poster");
                File.WriteAllText(Artwork.PathFor(localKey), "manual photo copy");
                string orphan = Artwork.PathFor(new string('c', 64));
                File.WriteAllText(orphan, "unused");
                var item = new WorkInfo { ProductId = "adn00414", SourceCode = "ADN-414", ImageKey = onlineKey, TitleJa = "仮の題名" };
                m.SetInfo(item, false);
                var book = new ActorBook();
                book.Edits[ActorKey.Local("직접 등록한 배우")] = new PersonEdit { Name = "이름 수정", Photo = localKey, Bio = "수동 프로필" };
                db.Restore(new(1, [m], db.Settings, Paths.Captions) { People = book });
                string thumb = m.CacheFile;
                File.WriteAllText(thumb, "used");
                string unusedThumb = Path.Combine(Paths.Cache, Guid.NewGuid().ToString("N") + ".jpg");
                File.WriteAllText(unusedThumb, "unused");
                string task = Directory.CreateDirectory(Path.Combine(root, "Jobs", Guid.NewGuid().ToString("N"))).FullName;
                foreach (string sub in new[] { "job.json", "result.srt", "status.json.new", ".moaplay-" + Guid.NewGuid().ToString("N") + ".tmp" })
                    File.WriteAllText(Path.Combine(task, sub), "stale");
                File.WriteAllText(Path.Combine(root, "errors.log"), "error");
                File.WriteAllText(Path.Combine(root, "errors.log.old"), "old");
                new FilmCache().Clear();
                var auto = Path.Combine(root, "업데이트전-1.4-20261201-103201234.zip");
                var rescue = Path.Combine(root, "복원전-20261201-153146777.zip");
                var manual = Path.Combine(root, "수동 저장.zip");
                var export = Path.Combine(sandbox, "다른 위치 수동 백업.zip");
                var old = Path.Combine(sandbox, "예전 백업.zip");
                foreach (string path in new[] { auto, rescue, manual, export, old }) Archive.Save(db, path);
                db.RememberBackup(export);
                using (var zip = ZipFile.OpenRead(export))
                using (var r = new StreamReader(zip.GetEntry("MoaPlay.json")!.Open()))
                    Check(!r.ReadToEnd().Contains("다른 위치 수동 백업"), "backup location registry not included in exported JSON");
                Rejected(() => BackupFile.Inspect(mixedZip), "reject archives with unrelated contents");
                Rejected(() => BackupFile.Inspect(external), "reject external subtitle as a backup");
                var scan = new DataInventory(db);
                bool canceled = false;
                try { _ = new DataInventory(db, cancel: new CancellationToken(true)); }
                catch (OperationCanceledException) { canceled = true; }
                Check(canceled && File.Exists(export) && db.Items.Count == 1, "cancel inventory without changing database or backups");
                Check(scan.History == 1 && scan.Movies == 1 && scan.Markers == 2 && scan.Online == 1, "accurate library summary");
                Check(scan.Backups == 4 && scan.Outside == 1 && scan.Issues.Count == 0, "detect automatic, rescue, local manual and registered backup");
                Check(scan.Files.All(f => !kept.ContainsKey(f.PathName)), "no protected paths in the removal plan");
                Check(scan.Files.Where(f => f.Kind == DataKind.Caption).Count() == 4, "only managed captions are selected");
                Check(scan.Files.Single(f => f.PathName == original).Used, "translated subtitle source is retained");
                Check(scan.Files.Single(f => f.PathName == Artwork.PathFor(localKey)).Personal, "personal actor photo classified");
                Check(scan.Files.Where(f => f.Kind == DataKind.Job).Count() == 3, "stale worker filenames recognized");
                Check(scan.Bytes == scan.Files.Sum(f => new FileInfo(f.PathName).Length), "exact disk accounting");
                var plus = new DataInventory(db, [BackupFile.Inspect(old), BackupFile.Inspect(export)]);
                Check(plus.Outside == 2 && plus.Backups == 5, "explicit earlier backup included, duplicate eliminated");
                Rejected(() => DataCleanup.Apply(db, plus, Cleanup.Everything, "완전 삭제", true), "mistyped phrase blocked before any mutation");
                Rejected(() => DataCleanup.Apply(db, plus, Cleanup.Everything, "완전삭제", false), "external approval required");
                Check(db.Items.Single().Plays == 6 && File.Exists(auto), "both rejections preserve active records and backups");
                var late = Path.Combine(Paths.Jackets, Guid.NewGuid().ToString("N") + ".partial");
                File.WriteAllText(late, "new");
                Rejected(() => DataCleanup.Apply(db, plus, Cleanup.Everything, "완전삭제", true), "changed preview rejected");
                var locked = new DataInventory(db);
                using (var deny = new FileStream(used, FileMode.Open, FileAccess.Read, FileShare.Read))
                    Rejected(() => DataCleanup.Apply(db, locked, Cleanup.Everything, "완전삭제", true), "locked file blocks destructive operation");
                Check(File.Exists(auto) && File.Exists(thumb) && File.Exists(orphan) && db.Items.Count == 1, "locked preflight changes nothing");
                var result = DataCleanup.Apply(db, new DataInventory(db), Cleanup.History, "", false);
                Check(result.Verified && !db.Items.Single().HasHistory && db.Items.Single().Scenes.Length == 2, "clear hidden watch history without losing bookmarks");
                Check(db.Items.Single().Favorite && db.Items.Single().Rating == 5 && File.Exists(export), "rating, favorite and backups retained");
                result = DataCleanup.Apply(db, new DataInventory(db), Cleanup.Unused, "", false);
                Check(result.Verified && !File.Exists(unusedThumb) && !File.Exists(late) && !File.Exists(unused) &&
                    !File.Exists(orphan) && !Directory.Exists(task), "unreferenced copies and canceled job traces removed");
                Check(new[] { thumb, restore, used, original, Artwork.PathFor(onlineKey), Artwork.PathFor(localKey) }.All(File.Exists), "all live copies protected");
                Unchanged("unused cleanup");
                result = DataCleanup.Apply(db, new DataInventory(db), Cleanup.Images, "", false);
                Check(!File.Exists(thumb) && !File.Exists(Artwork.PathFor(onlineKey)) && File.Exists(Artwork.PathFor(localKey)),
                    "image cleanup preserves personal photo");
                Check(db.Items.Single().Online != null && File.Exists(FilmCache.PathName), "image cleanup keeps metadata");
                File.WriteAllText(Artwork.PathFor(onlineKey), "poster again");
                result = DataCleanup.Apply(db, new DataInventory(db), Cleanup.Catalog, "", false);
                Check(!File.Exists(Artwork.PathFor(onlineKey)) && !File.Exists(FilmCache.PathName) &&
                    db.Items.Single().Online == null && db.Book.Profiles.Count == 0, "online metadata and cache removed");
                Check(db.Book.Edits.Count == 1 && File.Exists(Artwork.PathFor(localKey)) && db.Items.Single().Tags.Single() == "소장" &&
                    db.Items.Single().Title == "직접 쓴 제목", "manual edits unchanged");
                Unchanged("FANZA cleanup");
                db.Settings.SmartLists = [new(Guid.NewGuid().ToString("N"), "예전 폴더", new Filter(Folder: db.Settings.Folders[0]))];
                db.Settings.TranslationTerms = [new("先輩", "선배")];
                result = DataCleanup.Apply(db, new DataInventory(db), Cleanup.Library, "", false);
                Check(db.Settings.SmartLists.Count == 0 && db.Settings.TranslationTerms.Count == 1,
                    "library reset clears saved filter paths and retains personal dictionary");
                Check(result.Verified && db.Items.Count == 0 && db.Settings.Folders.Count == 0 &&
                    db.Book.Edits.Count == 0 && db.Settings.Volume == 37 && !db.Settings.AutoCatalog, "library only reset, keep settings and detach folders");
                Check(File.Exists(used) && File.Exists(restore) && File.Exists(export) && File.Exists(rescue), "library reset keeps captions and all backups");
                Unchanged("library reset");
                Check(new DataInventory(db).Files.All(x => x.PathName != generatedShape),
                    "a detached external subtitle with a managed-looking filename is still protected");
                var fresh = new Movie { FilePath = movie, Plays = 9, Rating = 3 };
                db.Import([fresh]);
                var movedCopy = Path.Combine(sandbox, "재사용한 이름.zip");
                Archive.Save(db, movedCopy);
                db.RememberBackup(movedCopy);
                File.WriteAllText(movedCopy, "a different file");
                kept[movedCopy] = File.ReadAllBytes(movedCopy);
                var changed = new DataInventory(db);
                Check(changed.Issues.Any(x => x.Contains(movedCopy)) && changed.Files.All(x => x.PathName != movedCopy), "changed registered ZIP excluded");
                db.ForgetBackups([movedCopy]);
                var removeBackups = DataCleanup.Apply(db, new DataInventory(db), Cleanup.Backups, "", true);
                Check(removeBackups.Verified && !new[] { export, manual, auto, rescue }.Any(File.Exists) &&
                    File.Exists(old) && db.KnownBackups().Count == 0 && db.Items.Count == 1, "only confirmed backups deleted");
                Archive.Save(db, auto);
                Archive.Save(db, rescue);
                Archive.Save(db, export);
                db.RememberBackup(export);
                var all = new DataInventory(db, [BackupFile.Inspect(old)]);
                Check(all.Backups == 4 && all.Outside == 2, "verified external backups in final preview");
                result = DataCleanup.Apply(db, all, Cleanup.Everything, "완전삭제", true);
                Check(result.Restart && result.Verified, "complete reset verified before restart");
                Check(!File.Exists(Paths.Db) && !File.Exists(Paths.Db + "-wal") && !File.Exists(Paths.Db + "-shm"), "no library or SQLite sidecars");
                Check(!new[] { old, auto, rescue, export, restore, used, original, Path.Combine(root, "errors.log"), Path.Combine(root, "errors.log.old") }.Any(File.Exists),
                    "all registered backup types, logs and app captions removed");
                Check(!Directory.EnumerateFiles(root, "복원전-*.zip").Any(), "no new restore or automatic backup on erase");
                Unchanged("complete reset");
            }
            using (var reopened = new Library())
            {
                Check(reopened.Items.Count == 0 && reopened.KnownBackups().Count == 0 && reopened.Book.Edits.Count == 0 &&
                    reopened.Settings.Volume == 65 && reopened.Settings.Folders.Count == 0 && reopened.Settings.WordRules.Count == 0,
                    "reopened empty default database without data resurrection");
                Unchanged("fresh restart");
                Check(!new DataInventory(reopened).For(Cleanup.Everything).Any(f => f.Kind == DataKind.Caption),
                    "fresh library never adopts a previous external caption");
            }
            NewProfile("이전 버전");
            DataUpgrade(sandbox);
            NewProfile("연결 보호");
            using (var db = new Library())
            {
                string link = Path.Combine(Paths.Cache, Guid.NewGuid().ToString("N") + ".jpg");
                if (CreateHardLinkW(@"\\?\" + link, @"\\?\" + movie, IntPtr.Zero))
                {
                    Rejected(() => DataCleanup.Apply(db, new DataInventory(db), Cleanup.Everything, "완전삭제", false), "hard-linked alias blocked");
                    Check(File.Exists(link) && File.Exists(movie), "neither hard link is deleted");
                }
                else Log("hard-link creation unavailable " + Marshal.GetLastWin32Error());
            }
            NewProfile("긴 경로-" + new string('a', 155));
            using (var db = new Library())
            {
                new FilmCache().Clear();
                var longFile = db.SaveCaptionCopy(new Movie(), [new(0, 2, "길이 시험")], "ko");
                Check(Paths.Db.Length > 260 && File.Exists(FilmCache.PathName), "long library and film cache paths are usable");
                var interrupted = new[] { ".moaplay-backup-", "MoaPlay-20261212-010203.zip.", "복원전-20261212-010203567.zip." }
                    .Select(p => Path.Combine(Paths.Root, p + Guid.NewGuid().ToString("N") + ".tmp")).ToArray();
                foreach (string tmp in interrupted) File.WriteAllText(tmp, "partial");
                string unknown = Path.Combine(Paths.Root, "my-project.zip." + Guid.NewGuid().ToString("N") + ".tmp");
                File.WriteAllText(unknown, "other program");
                Check(new DataInventory(db).Backups == 3, "interrupted backup files included, unrelated temporary ZIP excluded");
                var result = DataCleanup.Apply(db, new DataInventory(db), Cleanup.Everything, "완전삭제", false);
                Check(longFile.Length > 260 && result.Verified && !File.Exists(longFile),
                    "extended-length Windows caption and database paths");
                Check(!interrupted.Any(File.Exists) && File.ReadAllText(unknown) == "other program", "temporary backup cleanup is selective");
            }
            NewProfile("화면");
            await DataScreen(app, sandbox);
            Unchanged("end of UI tests");
            code = 0;
            Log("PASS");
        }
        catch (Exception ex) { Log("FAILED " + ex); }
        finally { app.Shutdown(code); }
    }
}
#endif

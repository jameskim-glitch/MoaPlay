namespace MoaPlay;

internal sealed record CleanupReceipt(bool Restart, bool Verified, int Deleted, string Message);

internal static class DataCleanup
{
    internal const string Phrase = "완전삭제";

    static void ValidatePreview(DataInventory preview, DataInventory now, Cleanup mode)
    {
        // No widening of a consented batch. Reject a changed, added or missing
        // file and ask the user to inspect a fresh preview.
        var old = preview.For(mode).OrderBy(f => f.PathName, StringComparer.OrdinalIgnoreCase);
        var fresh = now.For(mode).OrderBy(f => f.PathName, StringComparer.OrdinalIgnoreCase);
        if (preview.Root != now.Root || preview.Movies != now.Movies || preview.History != now.History ||
            preview.Watches != now.Watches || preview.QueueSaved != now.QueueSaved || preview.Markers != now.Markers || !preview.Issues.SequenceEqual(now.Issues) ||
            !preview.Missing.SequenceEqual(now.Missing) || !old.SequenceEqual(fresh))
            throw new IOException("확인 화면을 연 뒤 데이터가 바뀌었습니다. 새로 확인한 내용을 검토한 후 다시 시도하세요.");
    }

    // Caller has exclusive use of the library, with all writers and background
    // work stopped. There is deliberately no command-line route into this method.
    internal static CleanupReceipt Apply(Library db, DataInventory preview, Cleanup mode, string phrase, bool approvedOutside)
    {
        if (!Enum.IsDefined(mode) || !preview.Available(mode))
            throw new InvalidOperationException("현재 정리할 항목이 없습니다.");
        if (mode == Cleanup.Everything && !string.Equals(phrase, Phrase, StringComparison.Ordinal))
            throw new InvalidOperationException("확인 문구가 일치하지 않습니다.");
        if (preview.For(mode).Any(f => f.Outside) && !approvedOutside)
            throw new InvalidOperationException("외부 백업 파일을 먼저 확인하세요.");
        var scan = new DataInventory(db, preview.Extra);
        ValidatePreview(preview, scan, mode);
        if (mode == Cleanup.History)
        {
            int count = db.ChangeHistory(db.Items, WatchChange.Clear);
            if (db.HasQueue) db.DiscardQueue();
            if (db.Items.Any(m => m.HasHistory))
                throw new IOException("시청 기록이 일부 남아 있습니다.");
            return new(false, true, 0, $"영상 {count:N0}편의 시청 기록을 지웠습니다. 별점과 북마크는 유지했습니다.");
        }

        var files = scan.For(mode);
        var reserved = new Dictionary<string, SafeRemoval>(StringComparer.OrdinalIgnoreCase);
        var erased = new List<ManagedFile>();
        bool suspended = false, removedDatabase = false;
        try
        {
            foreach (var f in files)
            {
                if (f.Kind == DataKind.Library) continue;
                // Check lock status and hard links before changing the database.
                // Hold all backup handles through deletion to pin their contents.
                var check = new SafeRemoval(f, scan.Root);
                if (f.Kind == DataKind.Backup) reserved.Add(f.PathName, check);
                else check.Dispose();
            }
            CoverCache.Clear();
            if (mode == Cleanup.Everything)
            {
                if (!files.Any(x => x.Kind == DataKind.Library && Same(x.PathName, Paths.Db)))
                    throw new IOException("현재 데이터베이스의 위치를 확인할 수 없습니다.");
                db.SuspendForRemoval();
                suspended = true;
                // Closing the last SQLite connection checkpoints the WAL and
                // normally removes its sidecars. Do not delete journal files on
                // their own if another process has the main file open.
                var main = new FileInfo(Paths.Db);
                var primary = new ManagedFile(main.FullName, DataKind.Library, main.Length, main.LastWriteTimeUtc.Ticks);
                reserved.Add(primary.PathName, new SafeRemoval(primary, scan.Root));
                foreach (var suffix in new[] { "-wal", "-shm", "-journal" })
                {
                    var sidecar = new FileInfo(Paths.Db + suffix);
                    if (!sidecar.Exists) continue;
                    if (sidecar.Length != 0 || !files.Any(f => Same(f.PathName, sidecar.FullName)))
                        throw new IOException("데이터베이스를 사용 중입니다. 다른 작업을 닫고 다시 시도하세요.");
                    var side = new ManagedFile(sidecar.FullName, DataKind.Library, 0, sidecar.LastWriteTimeUtc.Ticks);
                    reserved.Add(side.PathName, new SafeRemoval(side, scan.Root));
                }
            }
            else if (mode == Cleanup.Catalog) db.RemoveCatalog();
            else if (mode == Cleanup.Library) db.EmptyLibrary();

            // Leave the library and backups until the end. Never reconstruct a
            // failure by writing an extra copy of the very information being erased.
            foreach (var file in files.OrderBy(f => f.Kind switch
            {
                DataKind.Library when Same(f.PathName, Paths.Db) => 4,
                DataKind.Library => 3,
                DataKind.Backup => 2,
                _ => 1
            }))
            {
                if (file.Kind == DataKind.Library && !reserved.ContainsKey(file.PathName))
                    continue;
                using var target = reserved.TryGetValue(file.PathName, out var locked) ? locked : new SafeRemoval(file, scan.Root);
                target.DeleteNow();
                if (file.Kind == DataKind.Library && Same(file.PathName, Paths.Db))
                    removedDatabase = true;
                erased.Add(file);
            }
            if (mode == Cleanup.Backups)
                db.ForgetBackups(erased.Select(f => f.PathName));
            if (mode == Cleanup.Unused)
                db.ForgetCopies(erased.Where(f => f.Kind == DataKind.Caption).Select(f => f.PathName));
            if (mode is Cleanup.Everything or Cleanup.Library or Cleanup.Unused)
                RemoveEmptyWorkFolders(scan.Root);

            if (erased.Any(f => File.Exists(f.PathName)))
                throw new IOException("일부 파일이 다시 생성되었거나 삭제가 끝나지 않았습니다.");
            if (mode == Cleanup.Everything)
            {
                var after = new DataInventory(db, verifyEmpty: true);
                if (after.Files.Count != 0)
                    throw new IOException($"확인 결과 앱 파일 {after.Files.Count:N0}개가 남았습니다.");
                bool clear = scan.Issues.Count == 0 && scan.Missing.Count == 0;
                string details = clear
                    ? "확인한 앱 데이터와 백업을 지웠습니다. 원본 영상과 외부 자막은 유지했습니다."
                    : "확인한 앱 데이터는 지웠습니다. 찾지 못하거나 보호된 항목은 삭제되지 않았습니다. 별도 보관한 사본을 확인하세요.";
                return new(true, clear, erased.Count, details);
            }

            if (mode == Cleanup.Library && (db.Items.Count != 0 || db.Settings.Folders.Count != 0 || db.Settings.SmartLists.Count != 0 || db.Settings.Shelves.Count != 0 || db.Settings.TitleGroups.Count != 0 || db.Settings.PinnedFolders.Count != 0) ||
                mode is (Cleanup.Catalog or Cleanup.Library) && (db.Settings.Followed.Count + db.Settings.Wishes.Count > 0 || db.WatchDays > 0) ||
                mode == Cleanup.Catalog && (db.Book.Profiles.Count != 0 || db.Items.Any(m => m.Online != null)))
                throw new IOException("정리 후 데이터 확인을 마치지 못했습니다.");
            var bytes = DataInventory.Size(erased.Sum(x => x.Bytes));
            string message = mode switch
            {
                Cleanup.Library => "라이브러리를 초기화했습니다. 설정과 자막 사본, 백업은 남겨 두었습니다.",
                Cleanup.Catalog => "FANZA 정보, 관심 배우와 찜, 출연작 캐시를 지웠습니다. 직접 편집한 정보는 보존했습니다.",
                Cleanup.Backups => $"확인한 백업 {erased.Count:N0}개를 삭제했습니다.  ·  {bytes}",
                _ => $"파일 {erased.Count:N0}개를 정리했습니다.  ·  {bytes}"
            };
            return new(false, true, erased.Count, message);
        }
        catch (Exception e)
        {
            if (removedDatabase)
                return new(true, false, erased.Count, "데이터베이스를 지웠지만 삭제 결과를 모두 확인하지 못했습니다. " + e.Message);
            if (erased.Count != 0)
                throw new IOException($"파일 {erased.Count:N0}개를 지운 후 중단했습니다. 남은 항목을 다시 확인하세요. " + e.Message, e);
            throw;
        }
        finally
        {
            foreach (var f in reserved.Values) f.Dispose();
            if (suspended && !removedDatabase) db.ResumeAfterFailure();
        }
    }

    static bool Same(string a, string b) => string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    static void RemoveEmptyWorkFolders(string root)
    {
        // Only remove empty per-job folders. Never remove the profile root or
        // descend into an arbitrary directory, including custom data paths.
        var jobs = new DirectoryInfo(Path.Combine(root, "Jobs"));
        if (!jobs.Exists || (jobs.Attributes & FileAttributes.ReparsePoint) != 0) return;
        SafeRemoval.CheckParents(Path.Combine(jobs.FullName, "job"));
        foreach (var folder in jobs.EnumerateDirectories())
            if (Guid.TryParseExact(folder.Name, "N", out _) &&
                (folder.Attributes & FileAttributes.ReparsePoint) == 0 && !folder.EnumerateFileSystemInfos().Any())
                folder.Delete(false);
    }
}

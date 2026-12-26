#if AUDIT
using System.IO.Compression;
using Microsoft.Data.Sqlite;

namespace MoaPlay;

public static partial class UiAudit
{
    static void DataUpgrade(string sandbox)
    {
        // A v1.5 profile with normal, restored, detached and external tracks.
        string video = Path.Combine(sandbox, "이전 버전.mp4");
        File.WriteAllText(video, "video");
        var m = new Movie { FilePath = video, Title = "이전 목록", Rating = 5, Plays = 11 };
        var source = Subs.SaveCopy(m, [new(0, 2, "台詞")], "ja");
        var translated = Subs.SaveCopy(m, [new(0, 2, "대사")], "ko");
        var orphan = Subs.SaveCopy(new Movie(), [new(0, 2, "이전 자막 사본")], "edit");
        var outside = Subs.SaveCopy(new Movie(), [new(0, 2, "외부 파일")], "ko");
        var restored = Path.Combine(Paths.Captions, $"{m.Key}.{Guid.NewGuid():N}.restored.srt");
        Subs.Export(restored, [new(0, 2, "복원본")]);
        var unrelated = Path.Combine(Paths.Captions, $"{m.Key}.{Guid.NewGuid():N}.restored.srt");
        File.WriteAllText(unrelated, "other");
        m.Attach("외부 자막  ·  내 파일", outside);
        m.Attach("한국어 번역", translated, source);
        m.Attach("직접 편집", restored);
        using (var old = new Library()) old.Import([m]);
        using (var connection = new SqliteConnection(Paths.ConnectionString(Paths.Db)))
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "DROP TABLE caption_copies; DROP TABLE backup_exports; PRAGMA user_version=140;";
            cmd.ExecuteNonQuery();
        }
        using var db = new Library();
        var preview = new DataInventory(db);
        Check(db.Items.Single().Rating == 5 && db.Items.Single().Plays == 11 && preview.Backups == 0,
            "1.5 profile upgraded in place without an extra backup");
        Check(preview.Files.Where(f => f.Kind == DataKind.Caption).Select(f => f.PathName).ToHashSet().SetEquals([source, translated, restored, orphan]),
            "upgrade recognizes old, original, restored and orphan copies but not external captions");
        Check(preview.For(Cleanup.Unused).Single().PathName == orphan, "original retained by translated track during upgrade");
        var backup = Path.Combine(Paths.Root, "모아플레이 백업.zip");
        Archive.Save(db, backup);
        using (var zip = ZipFile.OpenRead(backup))
            Check(zip.Entries.Where(e => e.FullName.StartsWith("titles/")).Select(e => e.Name).ToHashSet().SetEquals(
                new[] { source, translated, restored }.Select(Path.GetFileName)!), "only owned active captions and their source backed up");
        db.Restore(Archive.Load(backup, db));
        var restoredTracks = db.Items.Single().Tracks;
        Check(restoredTracks[0].File == outside && restoredTracks[1].File != translated && restoredTracks[1].SourceFile != source &&
            File.Exists(restoredTracks[1].SourceFile) && db.CaptionCopies().Count == 7, "restored files registered, external unchanged");
        Check(new DataInventory(db).For(Cleanup.Unused).Count(f => f.Kind == DataKind.Caption) == 4,
            "superseded copies safely recognized after restore");
        string replaced = db.SaveCaptionCopy(m, [new(0, 2, "안녕")], "ko");
        var stamp = File.GetLastWriteTimeUtc(replaced);
        string before = File.ReadAllText(replaced);
        File.WriteAllText(replaced, before.Replace("안녕", "수정"), new System.Text.UTF8Encoding(true));
        File.SetLastWriteTimeUtc(replaced, stamp);
        var protectedPlan = new DataInventory(db);
        Check(protectedPlan.Issues.Any(s => s.Contains(Path.GetFileName(replaced))) && protectedPlan.Files.All(x => x.PathName != replaced),
            "different caption bytes with identical time and size are protected");
        var oldZip = Path.Combine(sandbox, "이전 내보내기.zip");
        Archive.Save(db, oldZip);
        db.RememberBackup(oldZip);
        var saved = File.ReadAllBytes(oldZip);
        var time = File.GetLastWriteTimeUtc(oldZip);
        var edited = saved.ToArray();
        edited[10] ^= 1; // change the local ZIP timestamp without invalidating the manifest
        File.WriteAllBytes(oldZip, edited);
        File.SetLastWriteTimeUtc(oldZip, time);
        var changed = new DataInventory(db);
        Check(changed.Outside == 0 && changed.Issues.Any(s => s.Contains(oldZip)), "same-size replaced ZIP rejected by fingerprint");
        File.WriteAllBytes(oldZip, saved);
        File.SetLastWriteTimeUtc(oldZip, time);
        var ready = new DataInventory(db);
        Check(ready.Outside == 1, "original export recognized again");
        using (var denyDelete = new FileStream(Paths.Db, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            bool blocked = false;
            try { DataCleanup.Apply(db, ready, Cleanup.Everything, "완전삭제", true); }
            catch (IOException) { blocked = true; }
            Check(blocked && File.Exists(oldZip) && File.Exists(backup) && File.Exists(source) && File.Exists(orphan),
                "database lock blocks deletion before data loss");
        }
        db.Settings.Volume = 39;
        db.SaveSettings();
        Check(db.KnownBackups().Count == 1, "database reopens after failed exclusive access");
        var result = DataCleanup.Apply(db, new DataInventory(db), Cleanup.Everything, "완전삭제", true);
        Check(result.Restart && !result.Verified && File.Exists(replaced) && File.Exists(outside) && File.Exists(unrelated) &&
            File.ReadAllText(video) == "video" && !File.Exists(source) && !File.Exists(backup) && !File.Exists(oldZip),
            "explicit result warning for excluded data, no deletion of protected originals");
        using var reopened = new Library();
        Check(new DataInventory(reopened).For(Cleanup.Everything).All(f => f.Kind != DataKind.Caption),
            "second reset will not adopt displaced or modified captions");
    }
}
#endif

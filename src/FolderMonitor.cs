using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using static MoaPlay.Ui;

namespace MoaPlay;

public sealed partial class Library
{
    internal FolderPolicy LocalFolders { get; private set; } = FolderPolicy.Off;
    internal void SaveFolderPolicy(FolderPolicy requested)
    {
        var enabled = requested.For(Settings.Folders);
        PutLocal("folder-detection", enabled);
        LocalFolders = enabled;
    }
    internal FolderFile[] WatchSnapshot() => Items.Where(m => m.DetachedFrom == null).Select(m =>
        new FolderFile(m.Key, m.FilePath, m.Size, m.Stamp, m.FileSample, m.Unavailable && !m.NeedsFileCheck,
            m.Tracks.Select(t => t.File).ToArray(), m.NeedsFileCheck)).ToArray();
}

public partial class Shell
{
    readonly DispatcherTimer folderTick = new() { Interval = TimeSpan.FromMilliseconds(950) };
    FolderFeed? folderFeed;
    FolderPolicy? watching;
    bool readingFolders;
    string folderReport = "";
    internal void ResetFolderFeed()
    {
        folderTick.Stop();
        folderFeed?.Dispose();
        folderFeed = null;
        watching = Db.LocalFolders;
        if (closing || RestartRequired) return;
        var policy = Db.LocalFolders.For(Pref.Folders);
        if (policy.Roots.Length == 0) { folderReport = ""; return; }
        folderFeed = new(policy);
        folderTick.Start();
    }

    bool DelayImport => closing || MaintenanceActive || RestartRequired || PendingInstall != null || HasPrompt ||
        importing != null || SavingBackup || Jobs.Busy || CatalogJobs.Busy || Countdown != null ||
        selectingCaptions || PrivacyScreen.Hidden || PlayerWindow is { HasPrompt: true } or { HasCaptionDraft: true };

    async void PollFolders(object? sender, EventArgs args)
    {
        if (folderFeed is not { Due: true } feed || readingFolders || DelayImport) return;
        readingFolders = true;
        try
        {
            var ct = feed.Token;
            var before = Db.WatchSnapshot();
            var delta = await Task.Run(() => feed.Read(before, ct), ct);
            if (feed != folderFeed || ct.IsCancellationRequested || closing) return;
            if (DelayImport || before.Length != Db.Items.Count(m => m.DetachedFrom == null) ||
                before.Any(x => Db.FindMovie(x.Key) is not { } m || m.FilePath != x.PathName || m.Stamp != x.Stamp || m.Size != x.Bytes || m.NeedsFileCheck != x.Held))
            {
                feed.Request();
                return;
            }
            if (delta.Retry) feed.Request(6000);
            if (delta.Ready.Count == 0 && delta.Missing.All(x => Db.FindMovie(x.Key)?.Unavailable != false))
            {
                folderReport = delta.Skipped > 0 ? $"확인을 기다리는 파일 {delta.Skipped:N0}개" : "변경 사항을 확인했습니다.";
                return;
            }
            ApplyFolderDelta(delta);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!closing && feed == folderFeed)
            {
                Paths.Log("folder-read", ex);
                folderReport = "폴더 변경을 모두 반영하지 못했습니다. 다시 확인합니다.";
                feed.Request(30000);
            }
        }
        finally { readingFolders = false; }
    }

    internal void ApplyFolderDelta(FolderDelta delta)
    {
        var ready = delta.Ready;
        var paths = Db.Items.ToDictionary(m => m.FilePath, StringComparer.OrdinalIgnoreCase);
        var playing = PlayerWindow?.Movie.Key;
        var pending = Db.PendingCaptions().Select(r => r.Key).ToHashSet();
        bool Deferred(Movie m) => m.Key == playing || pending.Contains(m.Key);
        if (ready.RemoveAll(m => paths.TryGetValue(m.FilePath, out var old) &&
            (old.NeedsFileCheck || Deferred(old))) != 0) folderFeed?.Request(30000);
        var missing = delta.Missing.Select(x => Db.FindMovie(x.Key)).OfType<Movie>()
            .Where(m => !m.NeedsFileCheck && !Deferred(m) && !File.Exists(m.FilePath)).ToArray();
        if (delta.Missing.Any(x => x.Key == playing || pending.Contains(x.Key))) folderFeed?.Request(30000);

        // Require a unique one-to-one match and an accessible original root.
        // Ambiguous moves stay visible for the explicit merge workflow.
        var possible = missing.Where(x => x.FileSample != null).ToLookup(m => m.FileSample!);
        var arrived = ready.Where(m => m.FileSample != null && !paths.ContainsKey(m.FilePath)).ToLookup(m => m.FileSample!);
        var moved = new List<LinkMatch>();
        foreach (var pair in arrived)
        {
            if (pair.Count() != 1 || possible[pair.Key].Count() != 1) continue;
            var dest = pair.First();
            var old = possible[pair.Key].First();
            if (dest.Size != old.Size || dest.Stamp != old.Stamp) continue;
            moved.Add(new(old.Key, old.DisplayTitle, old.FilePath, new(dest.FilePath, dest.Size, dest.Stamp, dest.FileSample), true,
                "폴더 변경 감지 · 크기·내용 표본·시각 일치"));
        }
        if (moved.Count > 0)
        {
            Db.RelinkMany(moved);
            var linked = moved.Select(m => m.Target!.PathName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            ready.RemoveAll(m => linked.Contains(m.FilePath));
        }
        foreach (var m in missing)
            if (!m.Unavailable && !File.Exists(m.FilePath)) { m.Unavailable = true; Db.Save(m); }
        if (Pref.FolderTag)
            foreach (var m in ready.Where(m => !paths.ContainsKey(m.FilePath)))
            {
                string folder = Path.GetFileName(Path.GetDirectoryName(m.FilePath)) ?? "";
                if (folder != "" && !m.Tags.Contains(folder, StringComparer.OrdinalIgnoreCase)) m.Tags = [..m.Tags, folder];
            }

        var changed = Db.ChangedFiles(ready);
        if (changed.Count > 0)
        {
            Db.ResolveFiles(changed);
            var names = changed.Select(x => x.Candidate.FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            ready.RemoveAll(m => names.Contains(m.FilePath));
        }
        int first = Db.Items.Count;
        var result = Db.Import(ready);
        if (Pref.AutoCatalog && result.Added > 0) CatalogJobs.Submit(Db.Items.Skip(first), translate: Pref.LocalizeCatalog);
        previousScan = null;
        Refresh(false);
        folderReport = $"새 영상 {result.Added:N0}개   ·   갱신 {result.Existing:N0}개   ·   이동 {moved.Count:N0}개" +
            (changed.Count > 0 ? $"   ·   교체 확인 {changed.Count:N0}개" : "");
        Toast("폴더 감지   ·   " + folderReport);
    }

    internal void FolderOptions(Window owner)
    {
        var w = new Sheet(owner, "폴더 변경 자동 감지", 680);
        var roots = Db.LocalFolders.Roots.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var exclude = Db.LocalFolders.Excluded.ToList();
        w.Body.Put(Head("자동으로 확인할 등록 폴더", 16));
        w.Body.Put(Txt("모아플레이가 실행 중일 때만 작동합니다. 앱을 다시 열면 빠진 파일도 확인합니다. 복사가 끝난 영상과 외부 자막을 연결하고 원본 파일은 변경하지 않습니다.", 13, Soft, false, true).Space(0, 9));
        if (Pref.Folders.Count == 0) w.Body.Put(Txt("라이브러리에서 먼저 폴더를 추가하세요.", 13, Amber).Space(0, 13));
        foreach (var path in Pref.Folders)
        {
            var line = w.Body.Put(Check("", roots.Contains(path)).Space(0, 12));
            line.Content = Txt(path, 13.5, White, false, true).Hint(path);
            line.Click += (_, _) => { if (line.IsChecked == true) roots.Add(path); else roots.Remove(path); };
        }
        var head = w.Body.Put(GridOf("* a").Space(0, 22, 0, 10));
        head.Put(Txt("자동 감지에서 제외할 하위 폴더", 14, Green, true));
        var rows = w.Body.Put(Col());
        void Draw()
        {
            rows.Children.Clear();
            if (exclude.Count == 0) rows.Put(Txt("제외한 폴더가 없습니다.", 13, Dim));
            foreach (var path in exclude)
            {
                var row = rows.Put(GridOf("* a").Space(0, 4));
                row.Put(Txt(path, 13, Soft, false, true));
                row.Put(IconBtn("x", "제외 해제", () => { exclude.Remove(path); Draw(); }, 27), 1);
            }
        }
        head.Put(ActionBtn("folder", "폴더 제외", () =>
        {
            var dlg = new OpenFolderDialog { Title = "자동 감지에서 제외할 하위 폴더" };
            if (dlg.ShowDialog(w) != true) return;
            var path = Library.FolderName(dlg.FolderName);
            if (!roots.Any(r => path.StartsWith(Library.Inside(r), StringComparison.OrdinalIgnoreCase)))
            { w.Warn("위에서 체크한 폴더 안의 하위 폴더를 선택하세요."); return; }
            if (!exclude.Contains(path, StringComparer.OrdinalIgnoreCase)) exclude.Add(path);
            w.Warn("");
            Draw();
        }, "active", 33), 1);
        Draw();
        w.Body.Put(Txt("설정은 이 PC에만 저장됩니다. 수동 스캔에는 제외 조건이 적용되지 않습니다. 새 영상의 온라인 정보 조회는 작품 정보 설정을 따릅니다.", 12.5, Dim, false, true).Space(0, 13));
        if (folderReport != "") w.Body.Put(Txt(folderReport, 13, Green, false, true).Space(0, 12));
        w.Option("취소");
        w.Option("감지 설정 저장", () =>
        {
            Db.SaveFolderPolicy(new([..roots], [..exclude]));
            ResetFolderFeed();
            w.Finish();
        }, true);
        w.ShowForm();
    }
}

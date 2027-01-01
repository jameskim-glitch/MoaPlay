#if AUDIT
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
namespace MoaPlay;

public static partial class UiAudit
{
    public static async void DeltaRun(App app)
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
            var root = Directory.CreateDirectory(Path.Combine(outdir, "여행")).FullName;
            var folder = Directory.CreateDirectory(Path.Combine(root, "봄")).FullName;
            for (int i = 0; i < 32; i++) Directory.CreateDirectory(Path.Combine(root, "기록 " + i));
            var unplugged = Path.Combine(outdir, "이동식");
            pref.Folders = [root, unplugged];
            db.SaveSettings();
            var policy = new FolderPolicy([root, unplugged], []) { Minutes = 60 };
            db.SaveFolderPolicy(policy);
            using var feed = new FolderFeed(policy);
            var initial = await feed.Read([], default);
            Check(initial.Full && initial.FoldersRead == 34 && initial.Status.Single(r => r.Root == root).Online &&
                !initial.Status.Single(r => r.Root == unplugged).Online, "34 directories indexed, absent volume not treated as removed");
            var file = DemoClip("봄 산책", folder, 1);
            feed.Signal(file.FilePath);
            var delta = await feed.Read([], default);
            Check(!delta.Full && delta.FoldersRead == 1 && delta.HeadersRead == 1 && delta.Ready.Count == 1, "one new file reads just its own folder");
            db.Import(delta.Ready);
            var old = db.WatchSnapshot();
            Check(ReferenceEquals(old.Single(), db.WatchSnapshot().Single()), "reuse unchanged file index");
            var sub = Path.ChangeExtension(file.FilePath, "ko.srt");
            Subs.Export(sub, SampleKo);
            feed.Signal(sub);
            var sidecar = await feed.Read(old, default);
            Log($"sidecar full={sidecar.Full} dirs={sidecar.FoldersRead} probes={sidecar.HeadersRead} ready={sidecar.Ready.Count}");
            Check(!sidecar.Full && sidecar.FoldersRead == 1 && sidecar.HeadersRead == 0 && sidecar.Ready.Single().Tracks.Any(t => t.File == sub), "sidecar no video probe");
            db.Import(sidecar.Ready);
            Directory.CreateDirectory(unplugged);
            var returned = DemoClip("겨울", unplugged, 2);
            feed.FullCheck();
            var reconnect = await feed.Read(db.WatchSnapshot(), default);
            Check(reconnect.Full && reconnect.Status.All(s => s.Online) && reconnect.Ready.Single().FilePath == returned.FilePath, "full catchup after reconnect");
            db.Import(reconnect.Ready);
            db.PutLocal("folder-status", reconnect.Status);
            using (var disk = new Library())
                Check(disk.LocalFolders.Minutes == 60 && disk.FolderStats().All(s => s.LastFull.HasValue) && disk.FolderStats().Sum(s => s.Files) == 2, "per-root index and schedule persist");
            var files = Enumerable.Range(1, 7).Select(i => DemoClip("영화 " + i, folder, i + 2)).ToArray();
            foreach (var m in files) feed.Signal(m.FilePath);
            var slower = await feed.Read(db.WatchSnapshot(), default, [files[^1].FilePath], true);
            Check(slower.Ready[0].FilePath == files[^1].FilePath && slower.Ready.Count == 6 && slower.Retry, "foreground priority and playback throttling");
            db.Import(slower.Ready);
            var last = await feed.Read(db.WatchSnapshot(), default);
            Check(last.Ready.Count == 1 && last.HeadersRead == 1 && last.FoldersRead == 1, "deferred final file still seen");
            db.Import(last.Ready);
            feed.FullCheck();
            var noop = await feed.Read(db.WatchSnapshot(), default);
            Check(noop.Full && noop.Ready.Count == 0 && noop.HeadersRead == 0, "no redundant probes on unchanged tree");
            db.SaveFolderPolicy(FolderPolicy.Off);
            Check(db.FolderStats().Length == 0, "forget index when disabled");
            Log("PASS");
            code = 0;
        }
        catch (Exception ex) { Log("FAILED " + ex); }
        finally { app.Shutdown(code); }
    }

}
#endif

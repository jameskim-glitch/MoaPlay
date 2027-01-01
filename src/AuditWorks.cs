#if AUDIT
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
namespace MoaPlay;

public static partial class UiAudit
{
    public static async void WorksRun(App app)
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
            var a = DemoClip("기차 여행_CD1", outdir, 1);
            var b = DemoClip("기차 여행_CD2", outdir, 2);
            var c = DemoClip("산책_720p", outdir, 3);
            var d = DemoClip("산책_1080p", outdir, 4);
            var e = DemoClip("저녁", outdir, 5);
            a.Rating = 5;
            d.Rating = 2;
            d.Height = 1080;
            c.Height = 720;
            a.Bookmarks = [new(1, null, "먼 풍경") { Stars = 1 }];
            d.Bookmarks = [new(2, null, "가까운 풍경") { Stars = 5 }];
            var now = DateTime.UtcNow;
            Movie[] input = [b, c, a, d, e];
            for (int i = 0; i < input.Length; i++) input[i].Added = now.AddDays(-i);
            db.Import(input);
            db.SaveGroups([GroupSuggestions.New([b, a], true), GroupSuggestions.New([c, d], false)]);
            var smart = new SmartList(Guid.NewGuid().ToString("N"), "주말에 볼 작품", new());
            var order = db.SmartOrder(smart);
            var expected = new[] { a.Key, b.Key, d.Key, e.Key };
            Check(order.Entries.Select(x => x.Key).SequenceEqual(expected), "CD1 first and one representative at first match");
            Check(db.SmartOrder(smart with { ByWork = false }).Entries.Select(x => x.Key).SequenceEqual(input.Select(m => m.Key)), "file mode preserves sort");
            Check(db.SmartOrder(smart with { Criteria = new("720p") }).Entries.Single().Key == c.Key, "never bypass filter for representative");
            var scene = new Filter(Scope: Section.Bookmarks) { Scene = new(Stars: 4) };
            Check(scene.ApplyBookmarks(input, out _).Single().Movie == d &&
                (scene with { Stars = 4, Scene = new() }).ApplyBookmarks(input, out _).Single().Movie == a &&
                (scene with { Stars = 4 }).ApplyBookmarks(input, out _).Count == 0, "scene and film stars are independent and can combine");
            for (int i = 0; i < 200; i++)
            {
                var mixed = order.Mix(false);
                int start = Array.FindIndex(mixed.Entries, x => x.Key == a.Key);
                var later = (mixed with { Index = start }).ToggleMix();
                if (mixed.Entries[start + 1].Key != b.Key || later.Entries[start + 1].Key != b.Key ||
                    !later.Entries.Take(start+1).SequenceEqual(mixed.Entries.Take(start+1)) ||
                    (order with { Index = 0 }).ToggleMix().Entries[1].Key != b.Key) throw new Exception("split work");
            }
            Check(true, "200 work shuffles preserve playing prefix and ordered parts");
            var first = order with { Index = 0 };
            Check(first.NextUp([new(e.Key)]).Entries[1].Key == b.Key && first.Edit(1, 2) == first, "manual reorder cannot split current work");
            Check((order with { Index = 3 }).NextUp([new(b.Key)]).Entries.Select(x => x.Key).SequenceEqual([d.Key, e.Key, a.Key, b.Key]), "next up moves complete work");
            var insights = LibraryInsights.Scan(input.Select(LibraryEntry.Capture).ToArray(), null, default);
            Check(insights.Connected.Length == 3 && insights.Bytes == input.Sum(m => m.Size) &&
                Math.Abs(insights.Duration - (a.Duration + b.Duration + d.Duration + e.Duration)) < .01, "logical duration, physical disk size");
            db.SaveSmartLists([smart]);
            db.SetQueueChoice(true);
            Check(db.StoreQueue(first, 2, true) && db.ReadQueue()!.Order.PartKeys.SequenceEqual([a.Key, b.Key]), "restore work boundaries");
            var shell = new Shell(db);
            Hide(shell);
            shell.Show();
            try
            {
                await Until(() => shell.VisibleItems.Count == 5, "ready");
                shell.ApplySmartList(smart);
                Check(shell.CardItems.Count == 3, "list shows matching works");
                shell.StartList(smart);
                await Until(() => shell.PlayerWindow is { engine.Loaded: true } p && p.Movie == a, "part one opens");
                var player = shell.PlayerWindow!;
                player.engine!.Paused = true;
                player.SkipList(1);
                await Until(() => shell.PlayerWindow is { engine.Loaded: true } p && p.Movie == b, "part two opens");
                File.Move(d.FilePath, d.FilePath + ".offline");
                shell.PlayerWindow!.SkipList(1);
                await Until(() => shell.PlayerWindow is { engine.Loaded: true } p && p.Movie == c, "runtime fallback");
                shell.PlayerWindow!.Close();
                File.Move(d.FilePath + ".offline", d.FilePath);
                var edit = await OpenTestSheet(shell, "재생목록 수정", () => shell.EditSmartList(shell, smart, smart.Criteria));
                Snap(edit, "smart");
                Press(BatchButton(edit, "취소"));
            }
            finally { shell.PlayerWindow?.Close(); shell.Close(); }
            Log("PASS");
            code = 0;
        }
        catch (Exception ex) { Log("FAILED " + ex); }
        finally { app.Shutdown(code); }
    }

}
#endif

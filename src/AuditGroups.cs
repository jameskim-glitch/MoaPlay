#if AUDIT
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
namespace MoaPlay;

public static partial class UiAudit
{
    public static async void GroupsRun(App app)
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
            var c = DemoClip("파도와 일몰_720p", outdir, 3);
            var d = DemoClip("파도와 일몰_1080p", outdir, 4);
            a.Height = b.Height = c.Height = 720;
            d.Height = 1080;
            a.Duration = 0;
            a.Bookmarks = [new(1, null, "첫 햇살")];
            b.Bookmarks = [new(2, null, "여정의 끝")];
            db.Import([b, d, a, c]);
            var found = GroupSuggestions.Find(db.Items);
            Check(found.Length == 2 && found.Single(g => g.Parts).Keys.SequenceEqual([a.Key, b.Key]) &&
                found.Single(g => !g.Parts).Primary == d.Key, "order split files and select higher resolution");
            var uncertain = b.Copy();
            uncertain.FilePath = Path.Combine(outdir, "기차 여행_CD3.mp4");
            Check(GroupSuggestions.Find([a, uncertain]).Length == 0, "gap requires manual choice");
            var ea = a.Copy(); ea.FilePath = Path.Combine(outdir, "아침.mp4"); ea.Code = "MOA-012";
            var eb = b.Copy(); eb.FilePath = Path.Combine(outdir, "저녁.mp4"); eb.Code = "MOA-012";
            Check(GroupSuggestions.Find([ea, eb]) is [{ Parts: false }], "same code despite unrelated names");
            var shell = new Shell(db);
            Hide(shell);
            shell.Show();
            try
            {
                await Until(() => shell.VisibleItems.Count == 4 && shell.CardItems.Count == 4, "all files before grouping");
                var panel = await OpenTestSheet(shell, "작품 묶음", () => Press(BatchButton(shell, "작품 묶음")));
                Press(BatchButton(panel, "후보 찾기"));
                panel.UpdateLayout();
                var checks = Children<CheckBox>(panel).Where(x => x.IsVisible).ToArray();
                Check(checks.Length == 3, "two candidates and fold toggle");
                foreach (var check in checks.Skip(1))
                {
                    check.IsChecked = true;
                    check.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                }
                Snap(panel, "candidates");
                Check(pref.TitleGroups.Count == 0, "no unconfirmed changes");
                var confirm = await OpenTestSheet(panel, "작품 묶음 확인", () => Press(BatchButton(panel, "선택한 후보 묶기")));
                Press(BatchButton(confirm, "묶기"));
                await Until(() => !panel.IsVisible && shell.CardItems.Count == 2, "commit candidates and fold cards");
                Check(db.GroupFor(a.Key)?.Keys[1] == b.Key && db.GroupFor(d.Key)?.Primary == d.Key &&
                    db.FoldGroups([c]).Single() == c && db.FoldGroups([c, d]).Single() == d, "filter never replaces member with excluded primary");
                Press(BatchButton(shell, "파일별 보기"));
                Check(shell.CardItems.Count == 4 && !pref.CollapseGroups, "unfold files");
                Press(BatchButton(shell, "작품별 보기"));
                shell.ToggleCaptionSelection();
                Check(shell.CardItems.Count == 4 && shell.SelectingCaptions, "caption selection remains file based");
                shell.ToggleCaptionSelection();
                Check(shell.CardItems.Count == 2 && new Filter(Scope: Section.Bookmarks).ApplyBookmarks(db.Items, out _).Count == 2, "marks never collapsed");
                var edit = await OpenTestSheet(shell, "작품 묶음 · 버전과 순서", () => shell.GroupForMovie(a));
                await Until(() => a.Duration > 0, "resolve missing duration");
                Children<TextBox>(edit).First().Text = "한여름의 기억";
                edit.UpdateLayout();
                foreach (var label in Children<TextBlock>(edit).Where(t => t.Text.Contains(outdir)))
                    label.Text = label.Text.Replace(outdir, @"D:\영상 보관함");
                Snap(edit, "parts");
                Press(BatchButton(edit, "↓"));
                Press(BatchButton(edit, "묶음 저장"));
                await Until(() => db.GroupFor(a.Key)?.Keys[0] == b.Key, "manually reordered");
                Check(new Filter("한여름의 기억").Apply(db.Items).Count == 2, "search by custom group title");
                db.UndoBatch(db.ChangeBatches().First());
                Check(db.GroupFor(a.Key)?.Keys[0] == a.Key && new Filter("한여름의 기억").Apply(db.Items).Count == 0, "undo restores all group settings and search index");
                var versions = await OpenTestSheet(shell, "작품 묶음 · 버전과 순서", () => shell.GroupForMovie(d));
                Press(BatchButton(versions, "대표 지정"));
                Press(BatchButton(versions, "묶음 저장"));
                await Until(() => shell.CardItems.Contains(c), "change primary");
                shell.PlayCard(c);
                await Until(() => shell.PlayerWindow is { engine.Loaded: true, PlayingList: null } v && v.Movie == c, "open chosen version alone");
                shell.PlayerWindow!.Close();
                a.TrackPosition(2.25, false, false); a.LastPlayed = DateTime.UtcNow;
                b.TrackPosition(4, false, false); b.LastPlayed = DateTime.UtcNow.AddDays(-1);
                db.Save(a); db.Save(b);
                shell.PlayCard(a);
                await Until(() => shell.PlayerWindow is { engine.Loaded: true, PlayingList.Parts: true } v && v.Movie == a, "open continuous part order");
                var p = shell.PlayerWindow!;
                p.engine!.Paused = true;
                Check(Math.Abs(p.StartAt - 2.25) < .01, "resume last viewed part before earlier progress");
                p.Go(8);
                await Until(() => p.engine.Time > 7.8, "seek before part end");
                p.engine.Paused = false;
                await Until(() => shell.PlayerWindow is { engine.Loaded: true, PlayingList.Index: 1 } v && v.Movie == b, "real auto advance to part two", 14000);
                p = shell.PlayerWindow!;
                p.engine!.Paused = true;
                Check(p.StartAt == 0, "automatic transition starts at zero even with stale progress");
                p.Go(3.5);
                await Until(() => p.engine.Time > 3.4, "pause part two");
                p.Close();
                Check(PartPosition.Of([a, b]) is { Part: 1, Offset: > 3, Total: > 15, Elapsed: > 10 }, "combined elapsed and duration");
                shell.PlayCard(a);
                await Until(() => shell.PlayerWindow is { engine.Loaded: true, PlayingList.Index: 1, StartAt: > 3 }, "resume directly in part two via primary");
                shell.PlayerWindow!.Close();
                var zip = Path.Combine(outdir, "그룹.zip");
                Archive.Save(db, zip);
                bool blocked = false;
                try { db.SaveGroups([GroupSuggestions.New([a, d], false)]); } catch (InvalidDataException) { blocked = true; }
                Check(blocked && pref.TitleGroups.Count == 2, "prevent overlapping groups and lost file references");
                db.Remove(b);
                Check(db.GroupFor(a.Key) == null && File.Exists(b.FilePath) && db.GroupFor(c.Key) != null, "remove orphan groups without touching media");
                db.Restore(Archive.Load(zip, db));
                Check(db.GroupFor(a.Key)?.Resolve(db).Length == 2 && db.GroupFor(d.Key)?.Primary == c.Key, "groups and primary survive backup");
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

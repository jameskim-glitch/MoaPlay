#if AUDIT
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
namespace MoaPlay;

public static partial class UiAudit
{
    public static async void HealthRun(App app)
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
            var a = DemoClip("산책_CD1", outdir, 1);
            var b = DemoClip("산책_CD2", outdir, 2);
            var c = DemoClip("MOA-202", outdir, 3);
            var offline = new Movie { FilePath = Path.Combine(outdir, "어제.mp4"), Unavailable = true };
            c.Online = new WorkInfo { SourceCode = "MOA-017", ProductId = "moa00017", TitleJa = "海へ" };
            c.Code = "MOA-017";
            c.MatchNote = "확인 필요";
            a.Tags = ["여행"];
            var broken = Path.ChangeExtension(a.FilePath, "ko.srt");
            File.WriteAllText(broken, "내용 없음");
            a.Tracks.Add(new("한국어", broken));
            var valid = Path.ChangeExtension(b.FilePath, "ko.vtt");
            Subs.Export(valid, SampleKo);
            b.Tracks.Add(new("외부 자막", valid));
            db.Import([a, b, c, offline]);
            var list = LibraryCheck.Inspect(LibraryCheck.Capture(db), null, default).ToLookup(x => x.Kind);
            Check(list[HealthKind.BrokenTracks].Single().Key == a.Key && list[HealthKind.Offline].Single().Key == offline.Key, "parse SRT, valid VTT and offline record");
            Check(list[HealthKind.Groups].Count() == 2 && list[HealthKind.Duplicates].Count() == 3 &&
                list[HealthKind.Untagged].All(t => t.Key != a.Key), "grouping and same-size candidates");
            Check(list[HealthKind.Mismatch].Single().Key == c.Key && list[HealthKind.Failed].Single().Key == c.Key, "code mismatch and lookup issue");
            Check(list[HealthKind.Metadata].Count() == 3 && list[HealthKind.Cover].Count() == 4, "metadata summary");
            var shell = new Shell(db);
            Hide(shell);
            shell.Show();
            try
            {
                await Until(() => shell.VisibleItems.Count == 4, "check ready");
                var w = await OpenTestSheet(shell, "보관함 점검", () => Press(BatchButton(shell, "보관함 점검")));
                await Until(() => Children<TextBlock>(w).Any(t => t.Text == "자막 연결·내용 확인"), "health rows");
                var button = Children<Button>(w.Body).First(x => Children<TextBlock>(x).Any(t => t.Text == "자막 연결·내용 확인"));
                Press(button);
                w.UpdateLayout();
                Snap(w, "status");
                Press(BatchButton(w, "결과만 보기"));
                await Until(() => shell.VisibleItems.Count == 1 && shell.VisibleItems.Single().Key == a.Key, "open affected films");
                shell.Navigate(Section.All);
                Check(shell.VisibleItems.Count == 4, "leave health scope");
                shell.Visit(false);
                Check(shell.VisibleItems.Count == 1 && File.ReadAllText(broken) == "내용 없음", "return with no subtitle changes");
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

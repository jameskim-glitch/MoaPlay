#if AUDIT
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
namespace MoaPlay;

public static partial class UiAudit
{
    public static async void VisitsRun(App app)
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
            pref.PageSize = 24;
            var files = Enumerable.Range(0, 56).Select(i => new Movie
            {
                Title = "주말 여행 " + i.ToString("00"), FilePath = Path.Combine(outdir, $"test{i}.mp4"),
                Added = DateTime.UtcNow.AddDays(-i), Duration = 35, Tags = ["여행", i % 2 == 0 ? "바다" : "하늘"],
                Actors = ["여행자"], Unavailable = true
            }).ToArray();
            db.Import(files);
            var smart = new SmartList(Guid.NewGuid().ToString("N"), "바다 풍경", new(Tag: "바다", Sort: Order.Title)) { Pinned = true };
            db.SaveSmartLists([smart]);
            var shell = new Shell(db);
            Hide(shell);
            shell.Show();
            try
            {
                await Until(() => shell.VisibleItems.Count == files.Length, "visit ready");
                Check(!shell.CanBrowseForward && !shell.CanBrowseBack, "new window no history");
                shell.QueryBox.Text = "여행";
                shell.Sort.SelectedIndex = (int)Order.Title;
                shell.Refresh();
                shell.ToggleCaptionSelection();
                shell.Turn(1);
                shell.PickCaption(files[28], false);
                shell.UpdateLayout();
                shell.Scroller.ScrollToVerticalOffset(320);
                await Until(() => shell.Scroller.VerticalOffset > 200, "page two scrolled");
                var y = shell.Scroller.VerticalOffset;
                shell.Browse("태그");
                shell.QueryBox.Text = "하늘";
                shell.Refresh();
                shell.ChooseIndex("태그", "하늘");
                Check(shell.VisibleItems.Count == 28, "index narrows");
                shell.Visit(false);
                Check(shell.QueryBox.Text == "하늘" && shell.CanBrowseForward, "index query restored");
                shell.Visit(false);
                shell.Visit(false);
                await Until(() => shell.CurrentPage == 1 && Math.Abs(y - shell.Scroller.VerticalOffset) < 3, "restore page and scroll");
                Check(shell.SelectedCount == 1 && shell.SelectingCaptions && shell.Sort.SelectedIndex == (int)Order.Title && shell.QueryBox.Text == "여행", "restore search sort and selection");
                shell.Visit(true);
                shell.Visit(true);
                shell.Visit(true);
                Check(shell.VisibleItems.Count == 28 && !shell.CanBrowseForward, "forward through categories");
                shell.Visit(false);
                shell.ToggleCaptionSelection();
                shell.ApplySmartList(smart);
                Check(!shell.CanBrowseForward && shell.VisibleItems.Count == 28 && shell.activeSmart?.Id == smart.Id, "pin opens and new branch cuts future");
                Snap(shell, "pinned");
                Press(BatchButton(shell, "고정 해제"));
                Check(!pref.SmartLists.Single().Pinned, "remove pin without losing condition");
                shell.Visit(false);
                shell.Visit(true);
                Check(shell.VisibleItems.Count == 28, "navigation after unpin");
                string saved = System.Text.Json.JsonSerializer.Serialize(pref);
                Check(!saved.Contains("test27.mp4") && !saved.Contains("\"Query\":\"여행\""), "navigation state does not leak into preferences");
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

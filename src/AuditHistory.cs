#if AUDIT
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
namespace MoaPlay;

public static partial class UiAudit
{
    static void WithDialog(Window parent, string caption, Action open, Action<Sheet> interact)
    {
        Exception? problem = null;
        bool seen = false;
        _ = parent.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            var dialog = Application.Current.Windows.OfType<Sheet>().LastOrDefault(x => x.IsVisible && x.Owner == parent);
            try
            {
                if (dialog?.Title != caption)
                    throw new InvalidOperationException("expected " + caption);
                seen = true;
                interact(dialog);
            }
            catch (Exception e) { problem = e; }
            finally { if (dialog?.IsVisible == true) dialog.Close(); }
        }));
        open();
        if (problem != null)
            throw problem;
        if (!seen)
            throw new InvalidOperationException("sheet did not open: " + caption);
    }

    static void VerifyHistoryTransaction(Library db, Movie first, Movie second)
    {
        if (!Path.GetFullPath(Paths.Db).StartsWith(Path.GetFullPath(outdir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
           !Guid.TryParseExact(second.Key, "N", out _))
            throw new InvalidOperationException("requires a disposable fixture");
        using var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Paths.Db, Pooling = false }.ToString());
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"CREATE TRIGGER test_history_rollback BEFORE UPDATE OF doc ON items WHEN OLD.k='{second.Key}' BEGIN SELECT RAISE(ABORT,'test interruption'); END;";
        cmd.ExecuteNonQuery();
        string baseline = JsonSerializer.Serialize(first);
        bool aborted = false;
        try
        {
            db.ChangeHistory([first, second], WatchChange.Clear);
        }
        catch (SqliteException) { aborted = true; }
        finally { cmd.CommandText = "DROP TRIGGER test_history_rollback"; cmd.ExecuteNonQuery(); }
        using var disk = new Library();
        Check(aborted && baseline == JsonSerializer.Serialize(first) && baseline == JsonSerializer.Serialize(disk.FindMovie(first.Key)) && second.HasHistory,
           "failed history batch rolls back every row in memory and on disk");
    }

    static async Task HistoryTests(Shell shell, string[] keys, string folder)
    {
        var db = shell.Db;
        Movie At(int i) => db.FindMovie(keys[i])!;
        int movies = db.Items.Count;
        var a = At(1);
        var b = At(4);
        var c = At(7);
        var complete = At(2);
        a.Favorite = true;
        foreach (var pair in new[] { a, b, c, At(10), complete }.Select((m, i) => (m, i)))
        {
            pair.m.LastPlayed = DateTime.UtcNow.AddMinutes(-90 * pair.i);
            pair.m.WatchedHere = true;
            db.Save(pair.m);
        }
        int plays = a.Plays;
        double resume = a.Resume;
        var date = a.LastPlayed;
        double width = shell.Width, height = shell.Height;
        shell.Width = 1310;
        shell.Height = 820;
        shell.Navigate(Section.Watching);
        await Task.Delay(3650);
        Check(shell.VisibleItems.Count == 4 && a.OnWatchingList && !complete.OnWatchingList && complete.HasHistory,
            "continue watching distinguishes in-progress and complete entries");
        Snap(shell, "38-watching");
        var manage = Children<Button>(shell).Single(x => (x.ToolTip as string) == "시청 기록 관리");
        WithDialog(shell, "시청 기록", () => Press(manage), w =>
        {
            Check(Children<ListBox>(w.Body).Single().Items.Count == 4, "watching shortcut opens the in-progress subset");
        });
        shell.Width = 960;
        shell.Height = 630;
        await Task.Delay(330);
        var navFolder = Children<TextBlock>(shell).Single(t => t.Text == "폴더");
        var locate = navFolder.TranslatePoint(new Point(0, 0), shell);
        var settings = Children<Button>(shell).Single(b => b.ToolTip as string == "다시 스캔");
        Check(locate.Y > 0 && locate.Y + navFolder.ActualHeight < settings.TranslatePoint(new Point(0, 0), shell).Y &&
             manage.ActualWidth > 90 && manage.TranslatePoint(new Point(0, 0), shell).X > 310,
             "minimum window shows folders, history controls and heading without overlap");
        Snap(shell, "42-small-watch");
        shell.Width = 1310;
        shell.Height = 820;
        await Task.Delay(210);
        var side = Children<Button>(shell).Single(x => (x.ToolTip as string) == "시청 기록 관리 및 이어보기 숨김 해제");
        WithDialog(shell, "시청 기록", () => Press(side), w =>
        {
            Check(Children<ListBox>(w.Body).Single().Items.Count == db.Items.Count(m => m.HasHistory),
                  "sidebar opens all recorded videos");
        });
        void HideCard(Movie m)
        {
            var tile = shell.Tiles.Children.OfType<VideoTile>().Single(t => t.Movie.Key == m.Key);
            var hide = Children<Button>(tile).Single(x => (x.ToolTip as string) == "이어보기에서만 제거");
            Press(hide);
        }
        HideCard(a);
        Check(a.HiddenFromWatching && a.InProgress && a.Resume == resume && a.Plays == plays && a.LastPlayed == date && !shell.VisibleItems.Contains(a) &&
            db.Items.Count == movies && db.Items.Contains(a) && !Filter.InSection(a, Section.Unwatched) && Filter.InSection(a, Section.Favorites),
            "card X hides only from continue watching without changing playback or favorites");
        shell.ChangeMode(true);
        await Task.Delay(220);
        HideCard(b);
        Check(b.HiddenFromWatching && shell.VisibleItems.Count == 2, "list view X performs the same operation");
        shell.ChangeMode(false);
        using (var disk = new Library())
            Check(disk.FindMovie(a.Key) is { HiddenFromWatching: true } restored && restored.Resume == resume && restored.LastPlayed == date,
                "hidden status and resume point survive a restart");
        var backup = Path.Combine(outdir, "hidden-watch.zip");
        Archive.Save(db, backup);
        var saved = Archive.Load(backup).Movies.First(m => m.Key == a.Key);
        Check(saved.HiddenFromWatching && saved.Resume == resume && saved.Plays == plays, "backup retains independent visibility and position");
        var stale = a;
        shell.Add([folder], true);
        await Until(() => shell.importing == null, "rescan of hidden library");
        a = At(1);
        b = At(4);
        c = At(7);
        complete = At(2);
        Check(a.HiddenFromWatching && b.HiddenFromWatching && a.Resume == resume && db.ChangeHistory([stale], WatchChange.Clear) == 0 && a.Plays == plays,
           "rescan retains hidden state and ignores stale history references");
        VerifyHistoryTransaction(db, a, b);

        var manager = new HistoryDialog(shell, HistoryScope.All);
        HideSheet(manager.Window);
        manager.Window.Show();
        await Task.Delay(240);
        var list = manager.List;
        void Choose(Movie movie) => list.SelectedItems.Add(list.Items.Cast<HistoryRow>().Single(r => r.Movie == movie));
        Choose(a);
        Choose(c);
        Choose(complete);
        Check(manager.Show.IsEnabled && manager.Hide.IsEnabled && manager.Delete.IsEnabled, "mixed selection presents distinct eligible actions");
        Snap(manager.Window, "39-history");
        Press(manager.Tabs[HistoryScope.Hidden]);
        Check(list.SelectedItems.Count == 0 && !manager.Delete.IsEnabled && list.Items.Count == 2, "switching history tabs clears selection");
        Press(manager.SelectAll);
        manager.Query.Text = b.Name;
        Check(list.Items.Count == 1 && list.SelectedItems.Count == 0 && !manager.Delete.IsEnabled, "search drops every selection outside the new result");
        Press(manager.SelectAll);
        Press(manager.Show);
        Check(a.HiddenFromWatching && !b.HiddenFromWatching && b.OnWatchingList && b.Plays == 6 && list.Items.Count == 0,
            "restore filtered hidden selection only with previous play count");
        manager.Query.Clear();
        Press(manager.Tabs[HistoryScope.Watching]);
        Choose(b);
        Choose(c);
        Press(manager.Hide);
        Check(a.HiddenFromWatching && b.HiddenFromWatching && c.HiddenFromWatching && At(10).OnWatchingList,
            "hide a subset of current shelf without touching other records");
        Press(manager.Tabs[HistoryScope.Hidden]);
        await Task.Delay(180);
        Snap(manager.Window, "40-hidden");
        Press(manager.Tabs[HistoryScope.All]);
        Choose(complete);
        Choose(c);
        var kept = JsonSerializer.Serialize(complete);
        WithDialog(manager.Window, "시청 기록 삭제", () => Press(manager.Delete), w => Press(w.Commands.Children.OfType<Button>().First()));
        Check(kept == JsonSerializer.Serialize(complete) && c.HasHistory && list.SelectedItems.Count == 2, "cancelled history deletion is a no-op");
        var expected = c.Copy();
        expected.ChangeHistory(WatchChange.Clear);
        WithDialog(manager.Window, "시청 기록 삭제", () => Press(manager.Delete), w =>
        {
            Snap(w, "41-delete-history");
            Press(w.Commands.Children.OfType<Button>().Last());
        });
        Check(!complete.HasHistory && !c.HasHistory && c.Resume == 0 && c.Plays == 0 && c.LastPlayed == null && !c.WatchedHere && !c.HiddenFromWatching &&
             a.HiddenFromWatching && b.HiddenFromWatching && db.Items.Count == movies && JsonSerializer.Serialize(expected) == JsonSerializer.Serialize(c) &&
             File.Exists(c.FilePath) && File.Exists(c.Subtitle), "clear selected active and finished records only, preserve files and all unrelated fields");
        Check(Filter.InSection(c, Section.Unwatched) && new Filter(Max: 0).Apply(db.Items).Contains(c) &&
             new Filter(Min: 1).Apply(db.Items).Contains(a) && !list.Items.Cast<HistoryRow>().Any(v => v.Movie == c || v.Movie == complete),
             "zero-play search and watched and unwatched sets agree");
        manager.Window.Close();

        shell.Navigate(Section.All);
        void Menu(Movie target, string label)
        {
            WithDialog(shell, "영상 메뉴", () => shell.More(target), w =>
            {
                var action = Children<Button>(w.Body).Single(x => x.ToolTip as string == label);
                if (label == "시청 기록 삭제")
                    _ = shell.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
                    {
                        var confirm = Application.Current.Windows.OfType<Sheet>().Single(x => x.Owner == shell && x.IsVisible && x.Title == "시청 기록 삭제");
                        Press(confirm.Commands.Children.OfType<Button>().Last());
                    }));
                Press(action);
            });
        }
        Menu(b, "이어보기에 다시 표시");
        Check(b.OnWatchingList && b.Plays == 6, "single menu restores hidden entry");
        Menu(b, "이어보기에서만 제거");
        Check(!b.OnWatchingList && b.HiddenFromWatching && b.Plays == 6, "single menu hides entry again");
        Menu(b, "시청 기록 삭제");
        Check(!b.HasHistory && b.Rating == 5 && b.Captioned && File.Exists(b.Subtitle), "menu clears one hidden entry while preserving rating and captions");

        var idle = new Viewer(shell, a, true) { TestQuiet = true };
        Hide(idle);
        idle.Show();
        await Until(() => idle.engine?.Loaded == true && idle.engine.Paused && Math.Abs(idle.engine.Time - resume) < .5, "hidden item opens at saved point for editing", 12000);
        await Task.Delay(300);
        idle.Close();
        Check(a.HiddenFromWatching && a.Plays == plays && a.Resume == resume, "paused editor does not resurface hidden items or disturb their position");
        var play = new Viewer(shell, a) { TestQuiet = true };
        Hide(play);
        play.Show();
        await Until(() => play.engine?.Loaded == true && !a.HiddenFromWatching && a.Plays == plays + 1, "real playback resurfaces the hidden item once", 15000);
        play.engine!.Paused = true;
        play.Close();
        Check(a.OnWatchingList && a.Resume > resume && a.LastPlayed > date, "new playback advances resume and returns to continue watching");
        using (var after = new Library())
            Check(after.FindMovie(a.Key)?.OnWatchingList == true && after.FindMovie(c.Key)?.HasHistory == false && after.FindMovie(b.Key)?.HasHistory == false,
                "reopen confirms removal and resumed visibility persist");
        var full = new HistoryDialog(shell, HistoryScope.All);
        HideSheet(full.Window);
        full.Window.Show();
        await Task.Delay(180);
        Press(full.SelectAll);
        WithDialog(full.Window, "시청 기록 삭제", () => Press(full.Delete), w => Press(w.Commands.Children.OfType<Button>().Last()));
        Check(full.List.Items.Count == 0 && db.Items.All(m => !m.HasHistory) && db.Items.Count == movies && a.Favorite && a.Rating == 1 &&
             a.Tracks.Count == 2 && a.Captioned && File.Exists(a.Subtitle) && File.Exists(a.FilePath), "confirmed clear-all resets only watch history and empties the list");
        full.Window.Close();
        shell.Width = width;
        shell.Height = height;
        shell.Navigate(Section.All);
        await Task.Delay(180);
    }
}
#endif

#if AUDIT
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Threading;
namespace MoaPlay;

public static partial class UiAudit
{
    static void WatchScale(Library db, string root, WorkInfo initial)
    {
        var people = Enumerable.Range(0, 480).Select(i => new Credit((i + 1000).ToString(), "배우 " + i, "이름 " + i, ["가상 활동명 " + i])).ToArray();
        var examples = Enumerable.Range(1, 10000).Select(n => new Movie { Online = initial with { Cast = [people[n % 480], people[(n + 1) % 480]] }, FilePath = Path.Combine(root, "load-" + n + ".mp4") }).ToArray();
        db.Import(examples);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var matches = new Filter(Query: "가상활동명133").Apply(examples);
        long cold = timer.ElapsedMilliseconds;
        timer.Restart();
        var second = new Filter(Query: "가상활동명133").Apply(examples);
        long warm = timer.ElapsedMilliseconds;
        Check(matches.Count >= 40 && matches.Count == second.Count && db.ActorsIndex.All.Count >= 483, "10k actor index and cached search");
        Log($"Actor index 10k cold {cold}ms warm {warm}ms");
    }
    static async Task ActorInteraction(Shell shell, Movie a, Movie b, Movie c)
    {
        var db = shell.Db;
        var index = db.ActorsIndex;
        Performer Main() => index.Find("f:301")!;
        Performer Other() => index.Find(ActorKey.Local("모리 나츠"))!;
        var same = index.Find("f:303")!;
        var test = ActorLinker.Compare(shell, shell, Main(), same, "모리 하나");
        HideSheet(test);
        test.Show();
        await Task.Delay(120);
        var action = test.Commands.Children.OfType<Button>().Last();
        var flags = test.Body.Children.OfType<CheckBox>().ToArray();
        Check(!action.IsEnabled && flags.Length == 2, "two independent confirmations for distinct FANZA IDs");
        flags.Last().IsChecked = true;
        Check(!action.IsEnabled, "one checkbox cannot approve conflicting numbers");
        test.Close();
        var form = new ActorPanel(shell, shell, Main(), true);
        HideSheet(form.Sheet);
        form.Sheet.Show();
        var manager = new ActorLinker(shell, form.Sheet, Main());
        HideSheet(manager.Sheet);
        manager.Sheet.Show();
        manager.Search.Text = "Natsu Mori";
        await Task.Delay(265);
        Snap(manager.Sheet, "21-candidate");
        Check(Children<Button>(manager.Sheet.Body).Any(el => (el.ToolTip as string)?.Contains("모리 나츠 활동명 비교") == true), "manual search and romanized match in picker");
        var compare = ActorLinker.Compare(shell, manager.Sheet, Main(), Other(), "모리 나츠");
        HideSheet(compare);
        Exception? error = null;
        compare.Loaded += async (_, _) =>
        {
            try
            {
                var save = compare.Commands.Children.OfType<Button>().Last();
                Check(!save.IsEnabled, "comparison awaiting explicit confirmation");
                compare.Body.Children.OfType<CheckBox>().Single().IsChecked = true;
                await Task.Delay(170);
                Snap(compare, "22-compare");
                Check(save.IsEnabled, "confirmed comparison enabled");
                Press(save);
            }
            catch (Exception e) { error = e; }
            finally { if (compare.IsVisible) compare.Close(); }
        };
        compare.ShowDialog();
        if (error != null)
            throw error;
        manager.Sheet.Close();
        form.Sheet.Close();
        Check(index.All.Count == 3 && Main().Films.Length == 3 && ReferenceEquals(Main(), Other()), "two entries become one reversible profile");
        var panel = new ActorPanel(shell, shell, Main(), true);
        HideSheet(panel.Sheet);
        panel.Sheet.Show();
        await Task.Delay(300);
        Snap(panel.Sheet, "23-profile");
        var editor = panel.Editor();
        HideSheet(editor);
        editor.Show();
        await Task.Delay(150);
        Snap(editor, "24-editor");
        editor.Close();
        var links = new ActorLinker(shell, panel.Sheet, Main());
        HideSheet(links.Sheet);
        links.Sheet.Show();
        await Task.Delay(155);
        Snap(links.Sheet, "25-activity");
        links.Sheet.Close();
        panel.Sheet.Close();
        shell.Browse("배우");
        await Task.Delay(240);
        Snap(shell, "20-actors");
        Check(shell.Tiles.Children.OfType<Button>().Count() == 3, "actor index merges by ID, not label");
        shell.QueryBox.Text = "여름별";
        await Task.Delay(265);
        var btn = shell.Tiles.Children.OfType<Button>().Single();
        int visits = 0;
        void AfterClick(bool choose)
        {
            shell.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                var child = Application.Current.Windows.OfType<Sheet>().LastOrDefault(x => x.Title == "배우 프로필" && x.IsVisible);
                if (child == null)
                    return;
                visits++;
                if (choose)
                    Press(child.Commands.Children.OfType<Button>().Last());
                if (child.IsVisible)
                    child.Close();
            }));
        }
        AfterClick(true);
        Press(btn);
        Check(visits == 1 && shell.VisibleItems.Count == 3 && shell.VisibleItems.Contains(a) && shell.VisibleItems.Contains(b) && shell.VisibleItems.Contains(c), "actor tile opens real profile then filters exact merged filmography");
        await Task.Delay(525);
        Snap(shell, "26-filtered");
        var actual = Children<TextBlock>(shell.Tiles).SelectMany(el => el.Inlines.OfType<Hyperlink>()).First();
        AfterClick(false);
        actual.RaiseEvent(new RoutedEventArgs(Hyperlink.ClickEvent));
        Check(visits == 2, "grid cast hyperlink opens real profile");
        var info = new WorkDialog(shell, shell, a);
        HideSheet(info.Sheet);
        info.Sheet.Show();
        await Task.Delay(160);
        Snap(info.Sheet, "28-info");
        var chip = Children<Button>(info.Sheet).First(x => x.Tag is CastLine);
        AfterClick(true);
        Press(chip);
        Check(!info.Sheet.IsVisible && visits == 3 && info.Actor == "f:301", "work detail opens identity sheet and returns stable ID");
        var edited = b.Copy();
        edited.EditCast([.. b.CastNames, "추가 출연자"]);
        Check(edited.IncludesPerson("f:301") && !edited.Actors.Contains("모리 하나") && edited.Actors.Contains("추가 출연자"), "editing neighbors keeps raw credited name");
        edited.EditCast(edited.CastNames.Where(n => n != Main().Name).ToArray());
        Check(!edited.IncludesPerson("f:301") && edited.HiddenCredits.Contains("301") && b.IncludesPerson("f:301"), "hide only one movie's original credit under a merged label");
        shell.Navigate(Section.All);
        var narrow = new ActorPanel(shell, shell, Main(), true);
        HideSheet(narrow.Sheet);
        narrow.Sheet.MaxHeight = 645;
        narrow.Sheet.Show();
        await Task.Delay(115);
        Check(narrow.Sheet.Commands.ActualWidth < narrow.Sheet.ActualWidth && narrow.Sheet.Commands.ActualHeight > 25, "profile supports low vertical resolution");
        var play = Children<Button>(narrow.Sheet.Body).First(el => (el.ToolTip as string)?.EndsWith("영상 재생") == true);
        Press(play);
        Check(narrow.Play != null && Main().Films.Contains(narrow.Play) && !narrow.Sheet.IsVisible, "film card in profile opens a matching video");
        var only = index.Find("f:303")!;
        var editPanel = new ActorPanel(shell, shell, only, true);
        HideSheet(editPanel.Sheet);
        editPanel.Sheet.Show();
        var editForm = editPanel.Editor();
        HideSheet(editForm);
        Exception? editorError = null;
        editForm.Loaded += (_, _) =>
        {
            try
            {
                editForm.UpdateLayout();
                var fields = Children<TextBox>(editForm.Body).ToArray();
                fields[0].Text = "모리 하나 B";
                fields[1].Text = "무대별칭, Hana B";
                fields[2].Text = "1990-02-30";
                fields[3].Text = "오사카";
                fields[4].Text = "시험용 프로필";
                var ok = editForm.Commands.Children.OfType<Button>().Last();
                Press(ok);
                Check(editForm.IsVisible && editForm.Warning.Text != "" && index.Find("f:303")!.Name == only.Name, "invalid profile date prevents save");
                fields[2].Text = "1990-02-25";
                Press(ok);
            }
            catch (Exception ex) { editorError = ex; }
            finally { if (editForm.IsVisible) editForm.Close(); }
        };
        editForm.ShowDialog();
        editPanel.Sheet.Close();
        if (editorError != null)
            throw editorError;
        var saved = index.Find("f:303")!;
        Check(saved.Name == "모리 하나 B" && saved.Origin == "오사카" && saved.Bio == "시험용 프로필" &&
            new Filter(Actor: "무대별칭").Apply(db.Items).Count == 2 && !a.SearchText().Contains("무대별칭"), "actual editor, names, bio and alias only update the selected identity");
        db.EditPerson(saved, new());
        shell.Refresh(false);
    }
}
#endif

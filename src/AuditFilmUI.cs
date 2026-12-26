#if AUDIT
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
namespace MoaPlay;

public static partial class UiAudit
{
    static async Task InteractFilms(FilmWindow window, Library db, FilmHttp http, FilmCache cache, Movie original, Movie first)
    {
        var other = window.Films.Single(x => x.Entry.Id == FilmId(1));
        var detail = window.Detail(other);
        HideSheet(detail);
        detail.Show();
        await Until(() => other.WithGenres && http.Genres == 1, "selected listing receives genre details");
        await Task.Delay(180);
        Check(other.Work.Genres.Length == 2 && other.Tag(other.Work.Genres[0]) == "드라마" &&
            !Children<Button>(detail).Any(x => x.Tag is FilmMatch), "unowned detail, translated genres and no play link");
        Snap(detail, "32-film");
        bool fullCover = false;
        _ = detail.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            var big = Application.Current.Windows.OfType<Sheet>().FirstOrDefault(w => w.Title.EndsWith("·   표지") && w.IsVisible);
            if (big != null)
            {
                fullCover = Children<Image>(big).Any(i => i.Source != null);
                big.Close();
            }
        }));
        int previousCount = http.Gets;
        Press(Children<Button>(detail.Body).First(b => (b.ToolTip as string) == "표지 크게 보기"));
        Check(fullCover && http.Gets == previousCount, "expand verified cover without requesting a second copy");
        detail.Close();
        var tokens = http.Posts;
        Press(window.Tabs[FilmScope.Missing]);
        Check(window.Results.Length == 54 && window.Results.All(r => !r.Owned), "click unowned segment");
        window.Turn(1);
        Check(window.Page == 1 && window.Shown.Length == 8, "release pagination");
        window.Turn(-1);
        Exception? failure = null;
        _ = window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            var picker = Application.Current.Windows.OfType<Sheet>().LastOrDefault(x => x.Title == "페이지로 이동" && x.IsVisible);
            try
            {
                var box = Children<TextBox>(picker!.Body).Single();
                var go = picker.Commands.Children.OfType<Button>().Last();
                box.Text = "0";
                Press(go);
                Check(picker.IsVisible && picker.Warning.Text != "" && window.Page == 0, "zero page disallowed");
                box.Text = "7";
                Press(go);
            }
            catch (Exception e) { failure = e; }
            finally { if (picker?.IsVisible == true) picker.Close(); }
        }));
        window.JumpTo();
        if (failure != null)
            throw failure;
        Check(window.Page == 6 && window.Shown.Length == 6, "jump directly to last filtered page");
        window.Search.Text = "ＭＯＡ－０１８";
        await Until(() => window.Results.Length == 1 && window.Results[0].Entry == other.Entry, "search title code on the PC");
        window.Search.Text = "여름필름";
        await Until(() => window.Results.Length > 5 && window.Results.All(x => x.Entry.Studio == "여름필름"), "studio filter");
        window.Sorter.SelectedIndex = 1;
        Check(window.Results[0].Entry.Date.CompareTo(window.Results[^1].Entry.Date) < 0, "oldest first");
        window.Search.Clear();
        window.Sorter.SelectedIndex = 0;
        Press(window.Tabs[FilmScope.Owned]);
        await Task.Delay(550);
        Check(window.Results.Length == 4 && window.Results.All(x => x.Owned) && http.Posts == tokens, "owned filter local and fast");
        Snap(window, "33-owned");
        var pair = window.Detail(window.Results[0], true);
        HideSheet(pair);
        pair.Show();
        await Task.Delay(135);
        Check(Children<Button>(pair).Count(b => b.Tag is FilmMatch) == 2, "both files offered");
        Snap(pair, "34-parts");
        pair.Close();
        window.Height = 555;
        window.Width = 748;
        await Task.Delay(425);
        Snap(window, "35-small");
        Check(window.Shown.Length == 4 && window.Search.ActualWidth > 130 && window.Tabs[FilmScope.Owned].ActualWidth > 60, "compact layout and accessible search");
        window.Width = 1128;
        window.Height = 775;
        window.Select(FilmScope.All);
        window.Search.Text = "MOA-029";
        await Until(() => window.Results.Length == 1 && window.Results[0].Entry.Id == FilmId(12), "locate Japanese example");
        await window.TranslatePage();
        var ja = window.Results.Single();
        Check(ja.Work.TitleKo != "" && Spelling.Ko(ja.Title) && ja.Work.PlotKo == "", "current page local Japanese title translation");
        var again = window.Detail(ja);
        HideSheet(again);
        again.Show();
        await Until(() => ja.WithGenres && again.Commands.Children.OfType<Button>().Any(b => (b.Content as string) == "한국어 번역" && b.IsVisible), "second listing loaded genres");
        var btn = again.Commands.Children.OfType<Button>().Single(b => (b.Content as string) == "한국어 번역");
        Press(btn);
        await Until(() => ja.Work.PlotKo != "" && again.IsVisible, "translated introduction in open window", 100000);
        await Task.Delay(200);
        var jp = Children<Button>(again.Body).First(b => (b.Content as string) == "일본어 원문");
        Press(jp);
        Check(Children<TextBlock>(again.Body).Any(x => x.Text == ja.Entry.Original), "toggle Japanese original");
        again.Close();
        Check(cache.Translated([ja.Key], default)[ja.Key].Plot != "" && http.Posts == tokens, "translated text saved without another actor request");
        window.Search.Clear();
        await Task.Delay(240);
        db.Settings.LocalizeCatalog = true;
        var masked = window.Films.Single(r => r.Entry.Id == FilmId(15));
        var auto = window.Detail(masked);
        HideSheet(auto);
        auto.Show();
        await Until(() => masked.Work.TitleKo != "" && masked.Work.PlotKo != "" && masked.WithGenres, "automatic Korean title, synopsis and genres for a missing work", 90000);
        Check(masked.Title.Contains("최면") && masked.Entry.Original.Contains("○"), "automatically repair a masked Japanese title and preserve original");
        await Task.Delay(200);
        auto.Close();
        db.Settings.LocalizeCatalog = false;
        var added = new Movie { FilePath = Path.Combine(Path.GetDirectoryName(first.FilePath)!, "MOA-018.mp4"), Code = "MOA-018", CodeFixed = true };
        File.Copy(first.FilePath, added.FilePath);
        db.Import([added]);
        await window.Load(false);
        Check(window.Films.Single(f => f.Entry.Id == FilmId(1)).Files.Single().Movie.Key == added.Key && http.Posts == tokens, "newly imported file appears without downloading cached list again");
        db.Remove(added);
        await window.Load(false);
        Check(!window.Films.Single(f => f.Entry.Id == FilmId(1)).Owned && http.Posts == tokens, "removed local item returns to missing instantly on reopen");
        string remember = original.Code;
        original.Code = "MOA-999";
        var stale = window.Detail(window.Films.Single(r => r.Entry.Id == FilmId(2)), true);
        HideSheet(stale);
        stale.Show();
        await Task.Delay(110);
        Press(Children<Button>(stale).Single(b => b.Tag is FilmMatch));
        Check(stale.IsVisible && stale.Warning.Text != "" && window.Chosen == null, "reject stale local play targets");
        stale.Close();
        original.Code = remember;
        http.Kind = "limit";
        await window.Load(true);
        Check(!window.Busy && window.Films.Length == 58 && window.Message.Contains("제한"), "refresh fault keeps stable display");
        http.Kind = "";
        http.Slow = 500;
        var cancel = window.Load(true);
        await Task.Delay(80);
        await window.Load(true);
        await cancel;
        Check(window.Message.Contains("중지") && window.Films.Length == 58, "stop refresh using second press");
        http.Slow = 30;
    }
    static async Task ActorLaunch(Shell home, Performer p, FilmHttp http, Movie first, Movie second, Movie manual)
    {
        var panel = new ActorPanel(home, home, p, true);
        HideSheet(panel.Sheet);
        panel.Sheet.Show();
        await Task.Delay(80);
        Exception? error = null;
        var visit = 0;
        _ = home.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(async () =>
        {
            var win = Application.Current.Windows.OfType<FilmWindow>().SingleOrDefault(w => w.IsVisible);
            try
            {
                if (win == null)
                    throw new Exception("real film window did not open");
                await Until(() => !win.Busy && win.Films.Length == 58, "profile action opens verified filmography");
                visit++;
                Check(win.Films.Single(v => v.Entry.Id == FilmId(12)).Work.PlotKo != "", "cached translations survive closing the window");
                _ = home.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
                {
                    var pair = Application.Current.Windows.OfType<Sheet>().LastOrDefault(x => x.Title == "재생할 파일 선택" && x.IsVisible);
                    try
                    {
                        var chosen = Children<Button>(pair!).First(x => x.Tag is FilmMatch f && f.Movie.Key == second.Key);
                        Press(chosen);
                    }
                    catch (Exception ex) { error = ex; }
                    finally { if (pair?.IsVisible == true) pair.Close(); }
                }));
                var action = Children<Button>(win).First(x => (x.ToolTip as string) == "재생할 파일 선택");
                Press(action);
            }
            catch (Exception ex) { error = ex; }
            finally { if (win?.IsVisible == true) win.Close(); }
        }));
        Press(Children<Button>(panel.Sheet).Single(b => (b.ToolTip as string) == "보유한 영상과 아직 없는 작품을 함께 보기"));
        if (error != null)
            throw error;
        Check(visit == 1 && !panel.Sheet.IsVisible && panel.Play == second && panel.Play != first, "profile → movie list → selected second file → player target");
        var key = ActorKey.Local("여름별");
        var local = new ActorPanel(home, home, home.Db.ActorsIndex.Find(key)!, true);
        HideSheet(local.Sheet);
        local.Sheet.Show();
        await Task.Delay(80);
        _ = home.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(async () =>
        {
            var s = Application.Current.Windows.OfType<Sheet>().LastOrDefault(x => x.Title == "출연작용 배우 번호" && x.IsVisible);
            try
            {
                var field = Children<TextBox>(s!.Body).Single();
                var go = Children<Button>(s.Body).First(x => (x.Content as string) == "번호 확인");
                var save = s.Commands.Children.OfType<Button>().Last();
                var start = http.Profiles;
                field.Text = "bad";
                Press(go);
                Check(!save.IsEnabled && http.Profiles == start && s.Warning.Text != "", "manual link validates before sending");
                field.Text = "301";
                http.Kind = "different";
                Press(go);
                await Until(() => go.IsEnabled && s.Warning.Text != "", "manual binding protects against actor ID mismatch");
                Check(!save.IsEnabled, "cannot save wrong actor ID");
                http.Kind = "";
                Press(go);
                await Until(() => save.IsEnabled, "verified manual link available for approval");
                field.Text = "302";
                Check(!save.IsEnabled, "editing number invalidates preview");
                Press(go);
                await Until(() => save.IsEnabled, "second actor verified");
                Press(save);
            }
            catch (Exception ex) { error = ex; }
            finally { if (s?.IsVisible == true) s.Close(); }
        }));
        local.SetFilmSource();
        if (error != null)
            throw error;
        Check(local.Person.FilmIds.SequenceEqual(["302"]) && local.Person.Ids.Length == 0 && local.Person.Name == "여름별" && local.Person.Films.Single() == manual, "linked listing ID does not replace manual credits");
        local.Sheet.Close();
    }
}
#endif


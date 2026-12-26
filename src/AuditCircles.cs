#if AUDIT
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
namespace MoaPlay;

public static partial class UiAudit
{
    static void CircleCases()
    {
        foreach (string mark in new[] { "●", "⬤", "⚫", "⚫️", "◉", "⦿", "⏺", "⦁", "●\uFE0E", "●\uFE0F" })
        {
            string input = "리조트 치" + mark;
            if (!CircleTerms.FilledIn(input) || MaskedText.Clean(input) != "리조트 치한" ||
                MaskedText.Clean("치 " + mark + "!") != "치한!" || MaskedText.Clean("치\u200b" + mark) != "치한" ||
                MaskedText.Clean("催" + mark + "術 / 痴" + mark) != "催眠術 / 痴漢" || MaskedText.Clean("최" + mark + "술") != "최면술")
                throw new Exception("filled symbol " + mark);
        }
        Check(true, "filled marks, variation selectors, invisible spaces and title ending");
        Check(MaskedText.Korean("치●를 / 치●는 / 치●가 / 치●로 / 치●와 / 치●의 / 치●에게") == "치한을 / 치한은 / 치한이 / 치한으로 / 치한과 / 치한의 / 치한에게", "Korean particles after a restored noun");
        Check(MaskedText.Korean("리조트치●4 · 치●４ · 치●OK", "痴●4 痴●OK") == "리조트치한4 · 치한４ · 치한OK" &&
            MaskedText.Clean("痴●4 痴●OK") == "痴漢4 痴漢OK", "sequel numbers and Latin suffixes when Japanese confirms the noun");
        Check(MaskedText.Korean("치●를 치●포 치●코 찌●포 치 ● 포", "痴●") == "치한을 친포 친코 찐포 친포", "longer expressions take precedence");
        Check(MaskedText.Korean("치●당했다", "痴●") == "추행당했다" && MaskedText.Korean("노●", "奴隷") == "노예" &&
            MaskedText.Korean("노●", "森の記録") == "노●" && MaskedText.Korean("痴● 최●술") == "치한 최면술",
            "use the matching original only for ambiguous context");
        foreach (var value in new[] { "위치●", "김치●", "다빈치●", "최●희", "치●희", "정치●", "● 산책", "치●●", "치Open", "치 O형", "2026년 ● 4K", "치0", "치료", "최ONE", "◎ 자료" })
            if (MaskedText.Clean(value) != value)
                throw new Exception("ambiguous example " + value + " -> " + MaskedText.Clean(value));
        Check(true, "retain names, lists, unrelated words, ordinary O, codes and numbers");
        Check(MaskedText.Clean("리조트 치● 포스터") == "리조트 치한 포스터" && MaskedText.Clean("스케치●코미디") == "스케치●코미디" && !MaskedText.Clean("드라마●코미디").Contains("만코"),
            "category separators and a separate word after the filled sign are not joined into loanwords");
        var fromPath = new Movie { FilePath = "리조트 치●.mp4" };
        Check(fromPath.DisplayTitle == "리조트 치한" && fromPath.FilePath == "리조트 치●.mp4" && fromPath.Name == "리조트 치●" &&
            fromPath.SearchText().Contains("치●") && fromPath.SearchText().Contains("치한"), "title derived from a filename is corrected only on screen");
        var words = new Wording(new Dictionary<string, string> { { "치○", "지역" }, { "산⚫️책", "산책" } });
        Check(words.Korean("치●", "痴●") == "지역" && words.Clean("산⬤책") == "산책" && words.Clean("치⚫️") == "지역", "user dictionary overrides automatic filled-circle rules");
        var first = new Movie { FilePath = "page-a.mp4", Online = new() { TitleJa = "案内 痴●", TitleKo = "리조트 치●", PlotJa = "催●術の歴史", PlotKo = "최⚫️술의 역사" } };
        var second = new Movie { FilePath = "page-b.mp4", Title = "산책●", Description = "가을" };
        var third = new Movie { FilePath = "page-c.mp4", Title = "기록", Description = "여름" };
        Movie[] demo = [first, second, third];
        Check(first.DisplayTitle == "리조트 치한" && first.DisplayPlot == "최면술의 역사" && first.Online!.TitleKo == "리조트 치●" &&
            first.Online.PlotKo == "최⚫️술의 역사" && first.Online.TitleJa == "案内 痴●" && first.CanRepair,
            "cached title and synopsis project without writing over original fields");
        Check(new Filter(Work: WorkState.SolidMark).Apply(demo).Count == 2 &&
              new Filter(Work: WorkState.RemainingSolidMark).Apply(demo).Single() == second &&
              new Filter(Query: "치한 최면술").Apply(demo).Single() == first && new Filter(Query: "치●").Apply(demo).Single() == first,
              "original and corrected queries, filter for all marked entries and only unresolved entries");
        first.KeepWording = true;
        Check(first.DisplayTitle == "리조트 치●" && first.DisplayPlot == "최⚫️술의 역사" && first.RemainingSolidMark && !first.CanRepair,
            "per-movie opt out remains effective");
        var entry = ExampleListing(0) with
        {
            Original = "痴●",
            Synopsis = "催●術の歴史"
        };
        var row = new FilmRow(entry, ["301"], "a", [], false, new FilmText("리조트 치●", "최●술의 역사", null), Wording.Default, new Dictionary<string, string>());
        Check(row.Title == "리조트 치한" && row.Plot == "최면술의 역사" &&
           FilmRoster.Filter([row], FilmScope.Missing, FilmOrder.Title, "치한 최면술").Length == 1 &&
           FilmRoster.Filter([row], FilmScope.All, FilmOrder.Title, "치●").Length == 1,
           "actor film list applies the same restoration and keeps raw query aliases");
    }

    static async Task CircleIntegration(Shell shell, Movie movie, WorkInfo original, ProfileHttp network)
    {
        var db = shell.Db;
        int requests = network.Posts + network.Gets;
        var cached = original with
        {
            TitleJa = "海へ向かう列車",
            TitleKo = "바다로 가는 기●",
            PlotJa = "夏の海",
            PlotKo = "여름 바다"
        };
        db.ModifyInfo(movie, m => m.Online = cached);
        shell.Navigate(Section.All);
        shell.ToggleFilter();
        shell.WorkBox.SelectedIndex = (int)WorkState.RemainingSolidMark;
        await Task.Delay(350);
        Check(shell.VisibleItems.Contains(movie) && movie.CanRepair && movie.DisplayTitle == cached.TitleKo, "filter exposes unresolved stored Korean even when Japanese is clear");
        Snap(shell, "36-circles");
        Exception? error = null;
        bool glossary = false, started = false;
        _ = shell.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            var editor = Application.Current.Windows.OfType<Sheet>().FirstOrDefault(w => w.Owner == shell && w.IsVisible);
            glossary = editor?.Title == "가림말 사전";
            editor?.Close();
        }));
        Press(Children<Button>(shell).Single(b => b.Content as string == "가림말 사전"));
        Check(glossary && ReferenceEquals(movie.Online, cached), "open and dismiss glossary from the marked results");
        var jobs = shell.CatalogJobs;
        _ = shell.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            var options = Application.Current.Windows.OfType<Sheet>().Single(w => w.Owner == shell && w.IsVisible);
            try
            {
                var boxes = Children<ComboBox>(options.Body).ToArray();
                Check(boxes.Any(b => b.SelectedItem as string == "현재 검색 결과") && boxes.Any(b => b.SelectedItem as string == "가림말 다시 번역"),
                      "filtered shortcut defaults to current results and offline repair");
                Snap(options, "37-offline-words");
                var go = options.Commands.Children.OfType<Button>().Single(b => b.Content as string == "다시 번역");
                _ = options.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
                {
                    var confirm = Application.Current.Windows.OfType<Sheet>().Single(w => w.Owner == options && w.IsVisible);
                    try
                    {
                        Press(confirm.Commands.Children.OfType<Button>().Last());
                        started = true;
                    }
                    catch (Exception ex) { error = ex; }
                    finally { if (confirm.IsVisible) confirm.Close(); }
                }));
                Press(go);
            }
            catch (Exception ex) { error = ex; }
            finally { if (options.IsVisible) options.Close(); }
        }));
        Press(Children<Button>(shell).Single(b => b.Content as string == "가림말 다시 번역"));
        if (error != null)
            throw error;
        Check(started && jobs.Total == 1, "confirm offline repair for one Korean-only mark through the actual application");
        await jobs.Completion;
        var result = movie.Online!;
        Check(requests == network.Posts + network.Gets && result.TitleKo != cached.TitleKo && !CircleTerms.FilledIn(result.TitleKo)
            && result.TitleJa == cached.TitleJa && result.PlotJa == cached.PlotJa && result.PlotKo == cached.PlotKo &&
            result.ImageKey == cached.ImageKey && result.Cast == cached.Cast && result.Genres == cached.Genres && !movie.CanRepair,
            "repair only the affected translation from a saved unmasked original, no network");
        shell.Refresh(false);
        Check(!shell.VisibleItems.Contains(movie) && Children<TextBlock>(shell).Any(t => t.Text == "확인할 표시가 없습니다"),
            "resolved title leaves review filter and shows empty message");
        shell.Navigate(Section.All);
        db.ModifyInfo(movie, m => m.Online = original);
    }
}
#endif

#if AUDIT
using System.Windows.Controls;
namespace MoaPlay;

public static partial class UiAudit
{
    static void WordingCases()
    {
        int n = 0;
        foreach (var (before, after) in MaskedText.Baseline())
        {
            if (MaskedText.Clean(before) != after)
                throw new Exception("failed baseline phrase " + n);
            n++;
        }
        Check(n == 82, "all 82 inherited restoration patterns verified");
        foreach (var x in "○〇●◯◉◎□■◇◆×✕✖❌OoＯｏ0０")
        {
            string src = $"催{x}術を学ぶ。催{x}のしくみ";
            if (MaskedText.Clean(src) != "催眠術を学ぶ。催眠のしくみ" || MaskedText.Clean($"최{x}술과 최{x}") != "최면술과 최면")
                throw new Exception("shape " + x + " " + MaskedText.Clean(src));
        }
        Check(MaskedText.Known("최 O 상태") && MaskedText.Clean("최 O 상태") == "최면 상태" && MaskedText.Clean("○眠術") == "催眠術" && MaskedText.Clean("○면술") == "최면술", "masked hypnosis across 20 forms, whitespace, Japanese and Hangul");
        foreach (string value in new[] { "MOA-017 / SONE-458 / 1080p", "JOJO / Tokyo / O.S.T. O형 / OOO", "2026年 二〇二五年 〇円 0.5×", "O2 / 4K × HD", "催ONE · 최OPEN · 최OO", "OH! OK 제로 0", "최○○", "최○희" })
            if (MaskedText.Clean(value) != value)
                throw new Exception("unmask overreach: " + value + " -> " + MaskedText.Clean(value));
        Check(MaskedText.Clean("歌○伎町のハ○公") == "歌舞伎町のハチ公" && MaskedText.Clean("도시●야경") == "도시야경", "known dictionary, ordinary letters, initials, codes, numbers and punctuation");
        var manual = new Movie { Title = "최O술 강의", Description = "최○의 이해", FilePath = "movie.mp4" };
        Check(manual.DisplayTitle == "최면술 강의" && manual.DisplayPlot == "최면의 이해" && manual.Title == "최O술 강의" && manual.Description == "최○의 이해", "non-destructive local title and synopsis");
        manual.KeepWording = true;
        Check(manual.DisplayTitle == "최O술 강의" && manual.DisplayPlot == "최○의 이해", "per-film display opt out");
        CircleCases();
    }
    static async Task WordingTests(Shell shell, Movie movie, ProfileHttp network)
    {
        var db = shell.Db;
        var old = movie.Online!;
        string local = movie.Description;
        db.ModifyInfo(movie, v => v.Description = "여O길과 바닷가");
        Check(!movie.SearchText().Contains("여행길"), "word rule starts empty");
        Refused(() => db.SetWording(new() { { "O", "글자" } }), "no single-letter custom replacement");
        var glossary = WordEditor.Create(shell, shell);
        HideSheet(glossary);
        Exception? issue = null;
        glossary.Loaded += async (_, _) =>
        {
            try
            {
                var fields = Children<TextBox>(glossary.Body).ToArray();
                fields[0].Text = "여O길";
                fields[1].Text = "여행길";
                Press(glossary.Body.Children.OfType<Grid>().SelectMany(g => g.Children.OfType<Button>()).First());
                await Task.Delay(180);
                Snap(glossary, "29-dictionary");
                Press(glossary.Commands.Children.OfType<Button>().Last());
            }
            catch (Exception ex) { issue = ex; }
            finally { if (glossary.IsVisible) glossary.Close(); }
        };
        glossary.ShowDialog();
        if (issue != null)
            throw issue;
        Check(movie.SearchText().Contains("여행길") && movie.Description == "여O길과 바닷가" && movie.DisplayPlot == "여행길과 바닷가" &&
            movie.Words.Clean("여○길") == "여행길" && movie.Words.Clean("MOA-017") == "MOA-017", "custom glossary dialog saves reusable non-destructive display and search rules");
        db.SetWording(new());
        Check(!movie.SearchText().Contains("여행길"), "removed personal rule clears cached search");
        db.SetWording(new() { { "여○길", "여행길" }, { "列○旅", "列車旅" } });
        db.ModifyInfo(movie, v => v.Description = local);
        await CircleIntegration(shell, movie, old, network);
        var probe = old with
        {
            TitleJa = "催○術の歴史",
            TitleKo = "최O술의 역사",
            PlotJa = "この映画は催Ｏ術の歴史を紹介します。",
            PlotKo = "이 영화는 최○술의 역사를 소개합니다."
        };
        db.ModifyInfo(movie, v => v.Online = probe);
        Check(movie.DisplayTitle == "최면술의 역사" && movie.DisplayPlot.Contains("최면술") && movie.SearchText().Contains("최면술") && movie.SearchText().Contains("催眠術") && movie.Online!.TitleJa == probe.TitleJa, "original and restored catalog title, plot and search aliases");
        int before = network.Posts + network.Gets;
        var w = new WorkDialog(shell, shell, movie);
        HideSheet(w.Sheet);
        w.Sheet.Show();
        await Task.Delay(200);
        Snap(w.Sheet, "27-wording");
        w.Sheet.Close();
        var jobs = shell.CatalogJobs;
        Check(jobs.Submit([movie], repair: true) == 1, "text-only translation plan");
        await jobs.Completion;
        var v = movie.Online!;
        Log("Offline repaired text / " + v.TitleKo + " / " + v.PlotKo);
        Check(network.Posts + network.Gets == before && jobs.Updated == 1 && v.TitleKo.Contains("최면") && v.PlotKo.Contains("최면") &&
            v.TitleJa == probe.TitleJa && v.PlotJa == probe.PlotJa && v.SavedUtc == old.SavedUtc && v.Cast == old.Cast && v.ImageKey == old.ImageKey && v.Genres == old.Genres, "on-device restored Japanese to Korean, unchanged art, actors, genre and timestamps, no HTTP");
        db.ModifyInfo(movie, m => m.Online = probe with { TitleJa = "海の駅", TitleKo = "다른 제목", PlotKo = "이전 번역" });
        jobs.Submit([movie], repair: true);
        await jobs.Completion;
        Check(movie.Online!.TitleKo == "다른 제목" && movie.Online.PlotKo.Contains("최면"), "repair only the affected field");
        db.ModifyInfo(movie, m => m.Online = probe);
        jobs.Submit([movie], repair: true);
        jobs.Cancel();
        await jobs.Completion;
        Check(ReferenceEquals(movie.Online, probe) && network.Posts + network.Gets == before, "cancel leaves both previous translations intact");
        jobs.Submit([movie], repair: true);
        db.ModifyInfo(movie, m => m.Online = old);
        await jobs.Completion;
        Check(ReferenceEquals(movie.Online, old) && jobs.Skipped == 1, "late text result cannot attach after a metadata edit");
    }
}
#endif

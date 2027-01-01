#if AUDIT
using System.Windows.Controls;

namespace MoaPlay;

public static partial class UiAudit
{
    static async Task RecoveryChecks(Shell shell, Fanza api, MockHttp http, string demo)
    {
        static Button Command(Sheet sheet, string text) => sheet.Commands.Children.OfType<Button>().Single(b => b.Content?.ToString() == text);
        var codes = new Dictionary<string, string>
        {
            ["MDBK-046"] = "h_1496mdbk00046", ["AOZ-081Z"] = "h_308aoz00081z", ["RIX-031"] = "118rix00031",
            ["START-067"] = "1start00067", ["STAR-023"] = "1star00023", ["STARS-079"] = "1stars00079",
            ["HUNTA-072"] = "hunta00072", ["NHDTB-063"] = "1nhdtb00063", ["MCSR-012"] = "57mcsr00012"
        };
        foreach (var (code, cid) in codes)
        {
            var id = ProductIds.Input(code)!;
            Check(id.Candidates[0] == cid && ProductIds.JacketIds(id)?.Digital == cid &&
                ProductIds.Scan(code.ToLowerInvariant() + "FHD.mp4").Number?.Text == code &&
                ProductIds.Input(code + "1080p")?.Text == code, "code, suffix and joined video resolution " + code);
        }
        var number = ProductIds.Input("START-067")!;
        const string revision = "1start00067re01";
        Check(ProductIds.Scan(revision + ".mp4").Number?.ExactCid == revision &&
            ProductIds.Matches(number, revision) && !ProductIds.Matches(number, "1start00067re00") &&
            !ProductIds.Matches(number, "1start00067re011") && !ProductIds.Matches(number, "1start00068re01") &&
            !ProductIds.Matches(ProductIds.Input("cid=1start00067")!, revision) &&
            ProductIds.Input("STAR-023ANY") == null && ProductIds.Scan("STAR-023HD START-067").Ambiguous,
            "reissues require the complete product stem, explicit IDs stay exact, no arbitrary suffix stripping");
        http.Kind = "revision";
        var full = await api.Fetch(number, default);
        Check(full.ProductId == revision && full.SourceCode == "cid=" + revision && full.Genres.Length > 0 &&
            full.HasImage && !full.JacketOnly && full.Cast.Length == 2, "verified revision resolved again with full credits");
        http.Kind = "original";
        Check((await api.Fetch(number, default)).ProductId == number.Candidates[0], "literal product preferred to revision");
        var alt = ProductIds.Input("MCSR-012")!;
        http.Kind = "dvd";
        var jacket = await api.Fetch(alt, default);
        Check(jacket.ProductId == "57mcsr00012" && jacket.HasImage && jacket.JacketOnly && jacket.Cast.Length == 0 &&
            http.LastImage == "/mono/movie/adult/57mcsr012/57mcsr012pl.jpg", "DVD image after missing digital jacket with no guessed metadata");
        http.Kind = "missing";
        var digital = await api.Fetch(alt, default);
        Check(digital.JacketOnly && http.LastImage == "/digital/video/57mcsr00012/57mcsr00012pl.jpg", "digital jacket first");
        http.Kind = "jacket_redirect";
        try { await api.Fetch(alt, default); throw new Exception("indirect jacket accepted"); }
        catch (LookupProblem e) { Check(!e.Stop && e.Choices.Length == 0, "redirected jackets refused"); }
        int before = http.ImageRequests;
        http.Kind = "limit";
        try { await api.Fetch(alt, default); throw new Exception("limited request accepted"); }
        catch (LookupProblem e) { Check(e.Stop && http.ImageRequests == before, "respect access and rate limits before image requests"); }
        const string text = """
            **품번: STAR-023**
            다른 작품
            출연: #다른 사람
            **품번: MCSR-012**
            바다로 가는 기차
            [프로필 보기](https://example.invalid/person)
            출시: 2026.3.08
            출연: [#김하늘](https://example.invalid/name) [#이바다](https://example.invalid/other)
            제작사: [#모아 스튜디오](https://example.invalid/studio)
            설명: 여행과 음악
            품번: STARS-079
            제작사: 잘못된 회사
            """;
        var fields = CatalogFill.Parse(text, alt);
        Check(fields.Title == "바다로 가는 기차" && fields.Maker == "모아 스튜디오" &&
            fields.Actors.SequenceEqual(["김하늘", "이바다"]) && fields.Date == "2026-03-08", "only matching text section and no links");
        Refused(() => CatalogFill.Parse(text, number), "no cross-product import");
        Refused(() => CatalogFill.Parse(text + "\n품번: MCSR-012", alt), "duplicate block refused");
        Refused(() => CatalogFill.Parse(text.Replace("2026.3.08", "2026.2.30"), alt), "invalid date refused");
        var own = new Movie { Code = alt.Text, Title = "보관", Actors = ["보관"], Description = "보관", Studio = "보관", ReleaseDate = "2020-01-01" };
        Check(fields.Fill(own).Length == 0 && own.Title == "보관" && own.Actors[0] == "보관", "no overwrite of manual fields");
        var db = shell.Db;
        Movie Sample(string code)
        {
            string path = Path.Combine(outdir, code + ".mp4");
            File.Copy(demo, path, true);
            return new Movie { FilePath = path, Rating = 4, Plays = 8, Tags = ["바다"] };
        }
        var first = Sample(number.Text);
        var second = Sample(alt.Text);
        db.Import([first, second]);
        Refused(() => db.FillCatalog([(first, full, null), (second, full, fields)]), "bad batch stopped as a whole");
        Check(first.Online == null && second.Online == null, "failed fill leaves all records untouched");
        db.FillCatalog([(first, full, null), (second, jacket, fields)]);
        Check(second.Title == fields.Title && second.Code == alt.Text && first.Code == number.Text &&
            shell.Db.ChangeBatches().First().Count == 2 && Shell.NeedsRecovery(second) && !Shell.NeedsRecovery(first) &&
            new Filter(Work: WorkState.JacketOnly).Apply(db.Items).Single() == second && !second.NeedsGenres &&
            new Filter(Work: WorkState.Stored).Apply(db.Items).Single() == first,
            "batch stored with user codes, one undo step and a separate retry filter");
        Refused(() => first.SetInfo(jacket, true), "a different image cannot overwrite full data");
        var step = db.ChangeBatches().First();
        second.Title = "수정";
        Refused(() => db.UndoBatch(step), "later user edits prevent undo");
        second.Title = fields.Title;
        db.UndoBatch(step);
        Check(first.Online == null && second.Online == null && second.Title == "" && !second.Edited &&
            second.Actors.Length == 0 && second.Plays == 8 && second.Tags.Single() == "바다", "undo all preserves personal fields");
        db.FillCatalog([(second, jacket, null)]);
        shell.Refresh();
        var panel = shell.BuildStorePanel(6);
        HideSheet(panel);
        panel.Show();
        await Task.Delay(150);
        Check(Children<ComboBox>(panel).Any(box => box.SelectedIndex == 6) && Command(panel, "조회 시작").IsEnabled,
            "retry scope is available for previously unlinked and jacket-only codes");
        Snap(panel, "16-retry");
        panel.Close();
        var work = new WorkDialog(shell, shell, second);
        HideSheet(work.Sheet);
        work.Sheet.Show();
        await Task.Delay(160);
        Snap(work.Sheet, "13-jacket");
        WithDialog(work.Sheet, "작품 정보 붙여넣기", () => Press(Command(work.Sheet, "정보 붙여넣기")), form =>
        {
            var box = Children<TextBox>(form.Body).Single();
            var apply = Command(form, "빈 항목 저장");
            var preview = Command(form, "미리보기");
            box.Text = "품번: STAR-023\n테스트";
            Press(preview);
            Check(!apply.IsEnabled, "cannot apply mismatched pasted text");
            box.Text = text;
            Press(preview);
            Check(apply.IsEnabled, "preview enables only matching fields");
            box.Text = text + "\n";
            Check(!apply.IsEnabled, "typed changes invalidate preview");
            Press(preview);
            form.UpdateLayout();
            Snap(form, "14-fill");
            Press(apply);
        });
        Check(second.Title == fields.Title && second.CastNames.Length == 2 && second.Online!.JacketOnly,
            "paste preview and application keep the official jacket");
        work.Sheet.Close();
        http.Kind = "several";
        var choice = new WorkDialog(shell, shell, first);
        HideSheet(choice.Sheet);
        choice.Sheet.Show();
        await choice.Lookup();
        choice.Sheet.UpdateLayout();
        var choices = Children<Button>(choice.Sheet).Where(b => b.Content as string == "이 상품 조회").ToList();
        Check(choices.Count == 2 && first.Online == null, "ambiguous revisions need explicit selection");
        Snap(choice.Sheet, "15-choices");
        Press(choices.Last());
        await Until(() => choice.InputCode.IsEnabled, "selected revision", 8000);
        Check(choice.InputCode.Text == "cid=1start00067re02" && first.Online == null &&
            Command(choice.Sheet, "이 정보 적용").IsVisible, "selection fetches only chosen product and still requires confirmation");
        choice.Commit();
        Check(first.Online?.ProductId == "1start00067re02", "selected revision committed");
        db.Remove(first);
        db.Remove(second);
        http.Kind = "ok";
        http.Count = http.ImageRequests = http.Photos = http.LabelOnly = 0;
    }
}
#endif

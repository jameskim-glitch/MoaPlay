#if AUDIT
using System.Windows;
using System.Windows.Controls;
namespace MoaPlay;

public static partial class UiAudit
{
    static async Task GenreChecks(Shell shell, Library db, MockHttp api, Movie a, Movie b)
    {
        Check(a.Online!.Genres.Length == 7 && a.TagNames.Length == 6 && a.HasTag("드라마") && a.HasTag("여행") && a.HasTag("4K"), "one genre per id and one tag per Korean label, including local NFO");
        Check(a.Tags.SequenceEqual(["여행"]) && b.Tags.Length == 0, "manual fields independent from imported genres");
        Check(new Filter(Tag: "#드라마,旅行").Apply(db.Items).Count == 2 && new Filter(Query: "#드라마 風景").Apply(db.Items).Count == 2 &&
            new Filter(ExactTag: "기차").Apply(db.Items).Count == 2, "Japanese aliases, Korean combined tag and exact click search");
        Check(db.AddNames([a, b], [], ["드라마"]) == 0, "bulk skips already linked genre");
        var original = a.Copy();
        original.DropInfo();
        Check(original.TagNames.SequenceEqual(["여행"]) && !original.SearchText().Contains("드라마"), "detach removes only automatic tags");
        var edited = a.Copy();
        edited.EditTags([.. a.TagNames.Where(s => s != "드라마"), "여름 휴가"]);
        edited.SetInfo(a.Online, false);
        Check(!edited.HasTag("드라마") && !edited.AllTagNames.Contains("ドラマ") && edited.HasTag("여름 휴가") && edited.Tags.Contains("여행") && b.HasTag("드라마"), "per-file hidden genre survives refresh and other files are unaffected");
        edited.EditTags([.. edited.TagNames, "드라마"]);
        Check(edited.HasTag("드라마") && !edited.Tags.Contains("드라마") && edited.HiddenGenres.Length == 0, "re-adding a hidden genre");
        edited.SetInfo(a.Online with
        {
            Genres = [GenreTerms.FromSource("001", "音楽")!]
        }, false);
        Check(edited.HasTag("음악") && !edited.HasTag("드라마") && edited.HasTag("여름 휴가") && edited.HasTag("여행"), "replacing source genres leaves manual tags intact");
        var data = a.Online;
        var other = b.Online! with
        {
            TitleKo = "두 번째 파일",
            PlotKo = "고유한 소개",
            SavedUtc = DateTime.UtcNow.AddDays(-9)
        };
        db.ModifyInfo(a, m => m.Online = data with { Genres = [] });
        db.ModifyInfo(b, m => m.Online = other with { Genres = [] });
        Check(new Filter(Work: WorkState.NoGenres).Apply(db.Items).Count == 2, "1.1 entries selectable");
        int images = api.ImageRequests, posts = api.Count;
        api.Kind = "wrong";
        shell.CatalogJobs.Submit([a], genreOnly: true);
        await shell.CatalogJobs.Completion;
        Check(a.NeedsGenres && a.Online!.ImageKey == data.ImageKey && a.MatchNote != "" && shell.CatalogJobs.Failed == 1, "wrong response ID rejected in genre-only operation");
        api.Kind = "no_genres";
        shell.CatalogJobs.Submit([a], genreOnly: true);
        await shell.CatalogJobs.Completion;
        Check(a.NeedsGenres && a.Online!.TitleJa == data.TitleJa && shell.CatalogJobs.Failed == 1, "absent genres leave old record intact");
        api.Kind = "ok";
        Check(shell.CatalogJobs.Submit(db.Items, genreOnly: true) == 1, "one narrow backfill per product id");
        await shell.CatalogJobs.Completion;
        Check(api.Count == posts + 3 && api.ImageRequests == images && api.LabelOnly == 3 && shell.CatalogJobs.Updated == 2 && a.MatchNote == "" && a.HasTag("여행") && a.HasTag("기차") && !a.NeedsGenres && !b.NeedsGenres, "backfill only requested genres with no artwork traffic");
        Check(b.Online!.TitleKo == other.TitleKo && b.Online.PlotKo == other.PlotKo && b.Online.SavedUtc == other.SavedUtc && a.Online!.ImageKey == data.ImageKey && a.Online.SourceCode == data.SourceCode, "per-cut dates, title, image, caption and synopsis unchanged");
        Check(shell.CatalogJobs.Submit(db.Items, genreOnly: true) == 0, "genre-only backfill is idempotent");
        db.Settings.GenreTags = false;
        shell.CatalogJobs.Submit([a], true, translate: false);
        await shell.CatalogJobs.Completion;
        Check(a.HasTag("드라마") && a.Tags.SequenceEqual(["여행"]), "switch off only affects new labels");
        db.Settings.GenreTags = true;
        var unknown = new GenreTag("9925", "海辺の散歩", "");
        var queued = data with
        {
            Genres = [unknown]
        };
        db.ModifyInfo(a, m => m.Online = queued);
        var noCalls = api.Count;
        shell.CatalogJobs.Submit([a], genreOnly: true);
        await shell.CatalogJobs.Completion;
        string answer = a.Online!.Genres[0].Korean;
        Check(api.Count == noCalls && answer.Contains("산책") && a.HasTag(answer) && !a.NeedsGenres && a.Online.TitleKo == data.TitleKo, "unlisted genre translated offline with synopsis translation off: " + answer);
        db.ModifyInfo(a, m => m.Online = data);
        db.ModifyInfo(b, m => m.Online = other);
    }
    static async Task TagViewChecks(Shell shell, Movie movie)
    {
        shell.Browse("태그");
        // Let the preceding cancellation toast disappear before taking the guide screenshot.
        await Task.Delay(2200);
        Check(shell.Tiles.Children.OfType<Button>().Count() >= 6, "auto genres appear in the tag directory");
        Snap(shell, "15-tags");
        shell.QueryBox.Text = "ドラマ";
        await Task.Delay(300);
        var chip = shell.Tiles.Children.OfType<Button>().Single();
        chip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(shell.VisibleItems.Count == 2 && shell.VisibleItems.Contains(movie), "Japanese tag search to Korean directory to exact film list");
        shell.Navigate(Section.All);
        var detail = new WorkDialog(shell, shell, movie);
        HideSheet(detail.Sheet);
        detail.Sheet.Show();
        await Task.Delay(230);
        var tag = detail.Sheet.Body.Children.OfType<StackPanel>().SelectMany(x => x.Children.OfType<WrapPanel>())
            .SelectMany(x => x.Children.OfType<Button>()).First(c => c.Content is TextBlock t && t.Text == "#청춘물");
        tag.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!detail.Sheet.IsVisible && detail.Tag == "청춘물", "clicked genre returns the corrected tag to the library");
    }
    static async Task TermChecks(WorkDialog dialog, Library db, Movie movie, Movie other)
    {
        Check(movie.SearchText().Contains("청춘") && movie.HasTag("청춘"), "pre-correction search");
        var editor = dialog.TermEditor(movie.Online!);
        HideSheet(editor);
        Exception? error = null;
        editor.Loaded += async (_, _) =>
        {
            try
            {
                var rows = editor.Body.Children.OfType<Grid>().SelectMany(g => g.Children.OfType<Grid>()).SelectMany(g => g.Children.OfType<TextBox>());
                var box = rows.Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == "青春 장르 번역");
                box.Text = "청춘물";
                await Task.Delay(220);
                Snap(editor, "14-terms");
                var ok = editor.Commands.Children.OfType<Button>().Last();
                ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            catch (Exception e) { error = e; }
            finally { if (editor.IsVisible) editor.Close(); }
        };
        editor.ShowDialog();
        if (error != null)
            throw error;
        Check(movie.HasTag("청춘물") && other.HasTag("청춘물") && !movie.HasTag("청춘") && movie.SearchText().Contains("청춘물") &&
            new Filter(Tag: "青春").Apply(db.Items).Contains(movie), "glossary saved from actual dialog across library, cache and Japanese aliases");
        db.UpdateTerms(new Dictionary<string, string> { { "青春", "" } });
        Check(movie.HasTag("청춘") && !movie.HasTag("청춘물"), "clearing a custom translation restores defaults");
        db.UpdateTerms(new Dictionary<string, string> { { "青春", "청춘물" } });
        movie.EditTags(movie.TagNames.Where(t => t != "풍경").ToArray());
        db.Save(movie);
        Check(!movie.HasTag("풍경"), "hide a tag in one work");
        dialog.RestoreGenres();
        Check(movie.HasTag("풍경"), "restore hidden tags");
        other.EditTags(other.TagNames.Where(t => t != "풍경").ToArray());
        db.Save(other);
    }
}
#endif

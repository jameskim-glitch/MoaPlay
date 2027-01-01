#if AUDIT
using System.Text.Json;
namespace MoaPlay;

public static partial class UiAudit
{
    static async Task ExerciseLookup(Fanza api, FilmHttp http, FilmCache cache)
    {
        using var deadline = new CancellationTokenSource(85000);
        var ct = deadline.Token;
        foreach (var invalid in new[] { "", "0", "001", "../a", "1&2", "11111111111111111", "３４" })
            await MustFail(() => api.FilmPageFor(invalid, 0, ct), "invalid actor number blocked " + invalid.Length);
        await MustFail(() => api.FilmPageFor("301", -1, ct), "negative list offset blocked");
        await MustFail(() => api.FilmPageFor("301", FilmPage.MaxRows, ct), "oversized offset blocked");
        await MustFail(() => api.GetFilmCover("https://example.invalid/test.jpg", ct), "external image host blocked");
        await MustFail(() => api.GetFilmCover("file:///images/poster.jpg", ct), "file URI blocked");
        Check(http.Gets == 0 && http.Posts == 0, "no requests for invalid entries");
        var client = new FilmLookup(api, cache);
        Task Ignore(FilmSnapshot _) => Task.CompletedTask;
        await MustFail(() => client.Load(["301", "1.jpg"], false, Ignore, ct), "mixed invalid actor IDs");
        var partials = new List<FilmSnapshot>();
        var done = await client.Load(["301", "302", "301"], false, x => { partials.Add(x); return Task.CompletedTask; }, ct);
        Check(done.Rows.Length == 60 && done.Unique == 58 && done.Stored == 2 && done.Downloaded == 2 && done.Notice == "" &&
            done.Sources == 2 && !done.Loading && !cache.Trouble, "two verified actor numbers form one deduplicated catalog");
        Check(http.Pages.SequenceEqual([("301", 0), ("301", 48), ("302", 0)]) && partials.Any(x => x.Loading && x.Rows.Length == 48), "progressive first 48 and exact offset on next page");
        Check(done.Rows.All(f => f.Cover != "" && f.Studio != "" && f.Date.Length == 10 && f.Synopsis != "") && http.Gets == 0, "no cover traffic before a page is viewed");
        var shelf = cache.ListFor("301")!;
        Check(shelf.Valid("301") && shelf.Fresh && shelf.Entries.Length == 50 && !shelf.Valid("302"), "isolated cache per actor");
        Refused(() => cache.Store(shelf with { Actor = "302" }, ct), "mismatched shelf rejected");
        var posts = http.Posts;
        var fast = await new FilmLookup(api, new FilmCache()).Load(["301", "302"], false, Ignore, ct);
        Check(fast.Unique == 58 && fast.Downloaded == 0 && posts == http.Posts && fast.Notice == "", "fresh cache avoids network after reopen");
        http.Kind = "malformed";
        var rejected = await client.Load(["401"], true, Ignore, ct);
        Check(rejected.Unique == 1 && rejected.Rows[0].Id == FilmId(3) && rejected.Rows[0].Cover == "" && rejected.Notice != "" &&
            cache.ListFor("401") == null, "wrong actor, invalid ID and empty title suppressed, untrusted cover discarded");
        foreach (string mode in new[] { "schema", "errors", "short", "repeat", "broken", "limit" })
        {
            http.Kind = mode;
            posts = http.Posts;
            var trouble = await client.Load(["301", "302"], true, Ignore, ct);
            Check(trouble.Notice != "" && trouble.Rows.Count(x => x.Actor == "301") == 50 && cache.ListFor("301")!.Updated == shelf.Updated, "stale verified shelf survives " + mode);
            if (mode == "limit" || mode == "schema")
                Check(http.Posts == posts + 1, "no retry after " + mode);
        }
        http.Kind = "";
        var empty = await client.Load(["303"], false, Ignore, ct);
        Check(empty.Stored == 1 && empty.Rows.Length == 0 && empty.Notice == "" && cache.ListFor("303")?.Entries.Length == 0, "zero verified appearances is not a network failure");
        using (var stop = new CancellationTokenSource(25))
        {
            http.Slow = 300;
            var cancelled = await client.Load(["301"], true, Ignore, stop.Token);
            Check(cancelled.Notice.Contains("중지") && cancelled.Rows.Length == 50 && cache.ListFor("301")?.Updated == shelf.Updated, "cancelled refresh keeps known list");
            http.Slow = 30;
        }
        var old = shelf with
        {
            Updated = DateTime.UtcNow.AddDays(-3)
        };
        cache.Store(old, ct);
        posts = http.Posts;
        var data = await client.Load(["301", "302"], false, Ignore, ct);
        Check(http.Posts == posts + 2 && data.Downloaded == 1 && data.Stored == 2 && data.Oldest > old.Updated, "only stale lists refresh");
        http.Kind = "brokencover";
        await MustFail(() => api.GetFilmCover(FilmUrl(1), ct), "broken image bytes refused");
        http.Kind = "";
        Check(!Directory.EnumerateFiles(Paths.Jackets).Any(), "remote browsing does not populate local covers");
    }

    static void LinkTests(Library db, FilmCache cache, string directory)
    {
        var test = new FilmSnapshot([ExampleListing(0),ExampleListing(1),ExampleListing(2),ExampleListing(0,"302"),
            ExampleListing(3) with{Id="adn00414"},ExampleListing(4) with{Id="adn414"},ExampleListing(5) with{Id="sone00458"},
            ExampleListing(6) with {Id="1start00010"},ExampleListing(15)], DateTime.UtcNow, 2, 0, 2, 0, 0, "", false);
        Movie FileNamed(string name) => new()
        {
            FilePath = Path.Combine(directory, name + ".mp4")
        };
        var exact = FileNamed("MOA-018");
        exact.Online = ExampleListing(0).AsWork();
        var no = FileNamed("SMOA-0180");
        var blocked = FileNamed("MOA-018-A");
        blocked.CodeFixed = true;
        blocked.Code = "";
        var ambiguous = FileNamed("ADN-414");
        var combo = FileNamed("MOA-018 SONE-458");
        var fixedCode = FileNamed("SONE-458");
        fixedCode.CodeFixed = true;
        fixedCode.Code = "MOA-019";
        var display = FileNamed("소장한 작품");
        display.Title = "SONE-458";
        var absent = FileNamed("1start00010");
        absent.Unavailable = true;
        Movie[] library = [exact, no, blocked, ambiguous, combo, fixedCode, display, absent];
        var before = JsonSerializer.Serialize(library);
        var index = FilmOwnership.Index(library, default);
        var data = FilmRoster.Join(test, index, cache, db.Words, db.Settings.GenreNames, new Dictionary<string, FilmText>(), default);
        FilmRow ById(string id) => data.Single(x => x.Entry.Id == id);
        Check(data.Length == 8 && ById(FilmId(0)).Actors.Length == 2 && ById(FilmId(0)).Files.Single().Movie == exact,
            "exact source overrides conflicting filename and merges linked IDs");
        Check(!ById(FilmId(1)).Owned && !ById("sone00458").Owned && ById(FilmId(2)).Files.Single().Movie == fixedCode,
            "no substring, title, ambiguous name or explicitly cleared code matches");
        Check(ById("1start00010").Owned && ById("1start00010").Offline && ById("1start00010").Code == "START-010", "offline file remains owned, store prefix reversed");
        Check(ById("adn00414").Ambiguous && ById("adn414").Scope == FilmScope.Check &&
            FilmRoster.Filter(data, FilmScope.Check, FilmOrder.Code, "").Length == 2, "one unlinked code cannot claim two products");
        Check(ById(FilmId(15)).Title == "催眠術の歴史" && FilmRoster.Filter(data, FilmScope.Missing, FilmOrder.Oldest, "催眠").Length == 1, "mask rules apply to filmography and search");
        Check(FilmRoster.Filter(data, FilmScope.Owned, FilmOrder.Newest, "ＭＯＡ－０１７").Length == 1 && FilmRoster.Filter(data, FilmScope.Missing, FilmOrder.Oldest, "SONE-458").Length == 1, "full-width code and normalized search");
        Check(before == JsonSerializer.Serialize(library), "matching never edits the user's file records");
        var revisionFile = FileNamed("START-067FHD");
        var edition = ExampleListing(6) with { Id = "1start00067re01" };
        FilmRow[] CompareEditions(params FilmEntry[] entries) => FilmRoster.Join(test with { Rows = entries },
            FilmOwnership.Index([revisionFile], default), cache, db.Words, db.Settings.GenreNames, new Dictionary<string, FilmText>(), default);
        var justOne = CompareEditions(edition).Single();
        Check(justOne.Owned && justOne.Code == "START-067", "unambiguous reissue matches a base code");
        var another = edition with { Id = "1start00067re02" };
        Check(CompareEditions(edition, another).All(v => v.Ambiguous && !v.Owned), "several reissues require review");
        revisionFile.Online = new WorkInfo { ProductId = "1start00067", SourceCode = "START-067", ImageKey = new string('a', 64) };
        Check(CompareEditions(edition).Single().Owned, "a jacket by itself does not pin a different edition");
        revisionFile.Online = edition.AsWork();
        Check(!CompareEditions(another).Single().Owned && CompareEditions(edition, another).Count(v => v.Owned) == 1,
            "a linked product remains exact even with more revisions");
        var words = new Wording(new Dictionary<string, string> { { "列●旅", "列車旅" } });
        var f = ExampleListing(0) with
        {
            Original = "列●旅"
        };
        Check(FilmText.Key(f, words) != FilmText.Key(f, db.Words) && FilmText.Key(f, words) != FilmText.Key(f with
        {
            Synopsis = "changed"
        }, words),
            "text caches exclude outdated source and personal dictionary values");
        var many = Enumerable.Range(0, 10000).Select(i => FileNamed($"ADN-{1000 + i}")).ToArray();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var big = FilmOwnership.Index(many, default);
        var entries = new FilmSnapshot(Enumerable.Range(0, 1000).Select(i => ExampleListing(0) with { Id = $"adn{1000 + i:00000}" }).ToArray(),
            DateTime.UtcNow, 1, 0, 1, 0, 0, "", false);
        var compare = FilmRoster.Join(entries, big, cache, db.Words, db.Settings.GenreNames, new Dictionary<string, FilmText>(), default);
        Check(compare.Length == 1000 && compare.All(x => x.Files.Length == 1), "10k library joined against 1k releases");
        Log($"10k files vs 1k releases in {watch.ElapsedMilliseconds}ms");
    }
}
#endif


#if AUDIT
using System.Text.Json;
namespace MoaPlay;

public static partial class UiAudit
{
    // Confirm actual list membership against an independent product lookup. No remote title,
    // identity, description, profile or poster goes into a report or a screenshot.
    static async Task LiveFilmography()
    {
        var source = new Fanza();
        using var job = new CancellationTokenSource(165000);
        var ct = job.Token;
        var reference = ProductIds.Input("ADN-414")!;
        var product = await source.Search(reference, ct);
        if (product == null)
            throw new InvalidDataException("example product unavailable");
        string who = product.Value.Info.Cast.First(c => ActorKey.ValidId(c.Id)).Id;
        var cache = new FilmCache();
        var lookup = new FilmLookup(source, cache);
        var history = new List<int>();
        var result = await lookup.Load([who], false, s => { history.Add(s.Rows.Length); return Task.CompletedTask; }, ct);
        Check(result.Rows.Length > 0 && result.Rows.All(f => f.Valid(who)), "public actor number independently present in each result");
        Check(history.Any(x => x > 0) && result.Downloaded == 1 && result.Stored == 1 && result.Notice == "" && result.Rows.Length > FilmPage.Size,
            "actual FANZA pages completed and cached");
        Check(result.Unique == result.Rows.Length && result.Rows.Count(x => x.Id == product.Value.Info.ProductId) == 1, "exact public reference occurs once");
        var sample = Path.Combine(AppContext.BaseDirectory, "Sample", "바다로 가는 기차.mp4");
        var copy = Path.Combine(outdir, "ADN-414-B.mp4");
        File.Copy(sample, copy);
        using var db = new Library();
        db.Import([new Movie { FilePath = sample, Online = product.Value.Info }, new Movie { FilePath = copy }]);
        var before = JsonSerializer.Serialize(db.Items);
        var index = FilmOwnership.Index(FilmOwnership.Capture(db), ct);
        var rows = FilmRoster.Join(result, index, cache, db.Words, db.Settings.GenreNames, new Dictionary<string, FilmText>(), ct);
        var found = rows.Single(r => r.Owned);
        Check(found.Entry.Id == product.Value.Info.ProductId && found.Code == "ADN-414" && found.Files.Length == 2 &&
            found.Files.Count(z => z.Linked) == 1, "one exact ID and one split filename count as one work");
        var missing = FilmRoster.Filter(rows, FilmScope.Missing, FilmOrder.Newest, "");
        Check(missing.Length == rows.Length - 1 && !missing.Any(r => r.Owned), "unowned filter isolates every remaining result");
        var one = missing.First(r => r.Entry.Cover != "" && r.Entry.Synopsis != "");
        var image = await source.GetFilmCover(one.Entry.Cover, ct);
        Check(Artwork.Save(image, validateOnly: true).Length == 64, "one public poster validated without adding to library");
        var genre = await source.FetchGenreSet([one.Entry.Id], ct);
        Check(genre.ContainsKey(one.Entry.Id) && genre[one.Entry.Id].Length > 0, "public detail genres match listing");
        var repeated = await lookup.Load([who, who], false, _ => Task.CompletedTask, ct);
        Check(repeated.Downloaded == 0 && repeated.Unique == result.Unique && repeated.Stored == 1 && !cache.Trouble, "fresh actor list reopened from disk");
        Check(before == JsonSerializer.Serialize(db.Items) && !Directory.EnumerateFiles(Paths.Jackets).Any(), "public browsing left local library and posters untouched");
        Log($"Live rows {rows.Length}, owned {rows.Count(r => r.Owned)}, missing {missing.Length}, verified dates {rows.Count(r => r.Entry.Date != "")}, title and synopsis {rows.Count(r => r.Entry.Synopsis != "")}");
        cache.Clear();
        Check(cache.ListFor(who) == null, "test catalog cleared");
    }
}
#endif


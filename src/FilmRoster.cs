using System.Text.RegularExpressions;

namespace MoaPlay;

internal static partial class ProductIds
{
    static readonly Regex ListingCode = new(@"\A(?:h_\d{2,5}|\d{1,5})?([a-z]{2,12})(\d{2,8})([a-z]?)\z", Flags);
    internal static string DisplayCode(string cid)
    {
        // Use a short label only when the forward rules map it to this exact store ID.
        var m = ListingCode.Match(BaseRelease(cid));
        if (m.Success)
        {
            string maker = m.Groups[1].Value;
            string tail = m.Groups[3].Value;
            string digits = m.Groups[2].Value;
            if (tail == "r" && Prestige.Contains(maker))
                tail = "";
            string candidate = (maker + "-" + digits.TrimStart('0').PadLeft(3, '0') + tail).ToUpperInvariant();
            if (Input(candidate) is { } number && Matches(number, cid))
                return candidate;
        }
        return cid.ToUpperInvariant();
    }
}

internal enum FilmScope
{
    All, Missing, Owned, Check
}
internal enum FilmOrder
{
    Newest, Oldest, Code, Title
}
internal sealed record FilmMatch(Movie Movie, bool Linked);
internal sealed record FilmOwnership(string[] Ids, FilmMatch Match)
{
    internal static Movie[] Capture(Library db) => db.Items.Select(m => m.Copy()).ToArray();
    internal static FilmOwnership[] Index(IEnumerable<Movie> snapshot, CancellationToken ct)
    {
        var found = new List<FilmOwnership>();
        foreach (var m in snapshot)
        {
            ct.ThrowIfCancellationRequested();
            if (m.Online is { } info)
            {
                if (ProductIds.ValidId(info.ProductId))
                {
                    // A jacket alone identifies the base number, not a particular reissue.
                    var source = info.JacketOnly ? ProductIds.For(m) : null;
                    bool linked = source == null || source.ExactCid != "" || !ProductIds.Matches(source, info.ProductId);
                    found.Add(new([info.ProductId.ToLowerInvariant()], new(m, linked)));
                }
                continue;
            }
            // Do not use similar titles, actor names, play counts or character substrings as proof of ownership.
            var saved = ProductIds.Input(m.Code);
            var code = saved;
            if (!m.CodeFixed)
            {
                var scanned = ProductIds.Scan(m.Name, strict: true);
                if (scanned.Ambiguous)
                    continue;
                code = m.Edited && saved != null ? saved : scanned.Number ?? saved;
            }
            if (code == null)
                continue;
            var choices = code.Candidates;
            if (choices.Length != 0)
                found.Add(new(choices, new(m, code.ExactCid != "")));
        }
        return found.ToArray();
    }
}

internal sealed class FilmRow
{
    public FilmEntry Entry
    {
        get;
    }
    public string Code
    {
        get;
    }
    public string Key
    {
        get;
    }
    public string[] Actors
    {
        get;
    }
    public FilmMatch[] Files
    {
        get;
    }
    public bool Ambiguous
    {
        get;
    }
    public bool Owned => Files.Length > 0;
    public bool Offline => Owned && Files.All(m => m.Movie.Unavailable);
    public FilmScope Scope => Owned ? FilmScope.Owned : Ambiguous ? FilmScope.Check : FilmScope.Missing;
    public string Badge => Owned ? Offline ? "보유 중 · 경로 확인" : "보유 중" : Ambiguous ? "확인 필요" : "미보유";
    public string Title { get; private set; } = "";
    public string Plot { get; private set; } = "";
    public string Search { get; private set; } = "";
    public WorkInfo Work
    {
        get; private set;
    }
    public bool WithGenres
    {
        get; private set;
    }
    public bool NeedTitle => Work.TitleKo.Length == 0 && WorkInfo.Japanese(Work.TitleJa);
    public FilmText Text => new(Work.TitleKo, Work.PlotKo, WithGenres ? Work.Genres : null);
    readonly Wording words;
    readonly IReadOnlyDictionary<string, string> corrections;
    public FilmRow(FilmEntry listing, string[] actors, string cacheKey, FilmMatch[] files, bool ambiguous, FilmText? text, Wording wording, IReadOnlyDictionary<string, string> tags)
    {
        Entry = listing;
        Code = ProductIds.DisplayCode(listing.Id);
        Key = cacheKey;
        Actors = actors;
        Files = files;
        Ambiguous = ambiguous;
        words = wording;
        corrections = tags;
        var prior = Files.Select(m => m.Movie.Online).OfType<WorkInfo>().OrderByDescending(w => w.SavedUtc).ToArray();
        string korean = prior.FirstOrDefault(w => w.TitleJa == Entry.Original && w.TitleKo != "")?.TitleKo ?? "";
        string plot = prior.FirstOrDefault(w => w.PlotJa == Entry.Synopsis && w.PlotKo != "")?.PlotKo ?? "";
        var genres = text?.Tags ?? prior.FirstOrDefault(w => w.Genres.Length != 0)?.Genres;
        Work = Entry.AsWork() with
        {
            TitleKo = text?.Title is { Length: > 0 } t ? t : korean,
            PlotKo = text?.Plot is { Length: > 0 } p ? p : plot,
            Genres = genres ?? []
        };
        WithGenres = genres != null;
        Render();
    }
    public void Fill(FilmText text)
    {
        if (!text.Valid())
            return;
        Work = Work with
        {
            TitleKo = text.Title != "" ? text.Title : Work.TitleKo,
            PlotKo = text.Plot != "" ? text.Plot : Work.PlotKo,
            Genres = text.Tags ?? Work.Genres
        };
        WithGenres |= text.Tags != null;
        Render();
    }
    public string Tag(GenreTag genre) => genre.Waiting(corrections) ? genre.Original : genre.Display(corrections);
    void Render()
    {
        Title = words.Title(Work);
        Plot = words.Plot(Work);
        Search = Times.Normal(string.Join("\n", new[]{Entry.Id, Code, Title, Entry.Original, Entry.Studio, Entry.Date, Plot, Entry.Synopsis, Work.TitleKo, Work.PlotKo,
                words.Clean(Entry.Original), words.Clean(Entry.Synopsis), string.Join("\n",Files.Select(f => f.Movie.DisplayTitle))}
            .Concat(Work.Genres.SelectMany(g => new[] { g.Original, Tag(g) }))));
    }
}

internal static class FilmRoster
{
    public static FilmRow[] Join(FilmSnapshot view, FilmOwnership[] library, FilmCache cache,
        Wording words, IReadOnlyDictionary<string, string> corrections, IReadOnlyDictionary<string, FilmText> overrides, CancellationToken ct)
    {
        var groups = view.Rows.GroupBy(x => x.Id, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);
        var editions = groups.Keys.Where(id => ProductIds.BaseRelease(id) != id)
            .ToLookup(ProductIds.BaseRelease, StringComparer.Ordinal);
        var links = new Dictionary<string, List<FilmMatch>>(StringComparer.Ordinal);
        var possible = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in library)
        {
            ct.ThrowIfCancellationRequested();
            var ids = file.Ids.Where(groups.ContainsKey).Distinct().ToArray();
            if (!file.Match.Linked && ids.Length == 0)
                ids = file.Ids.SelectMany(id => editions[id]).Where(id =>
                    ProductIds.For(file.Match.Movie) is { } code && ProductIds.Matches(code, id)).Distinct().ToArray();
            if (ids.Length == 1)
            {
                if (!links.TryGetValue(ids[0], out var list))
                    links.Add(ids[0], list = []);
                list.Add(file.Match);
            }
            else if (ids.Length > 1)
                possible.UnionWith(ids);
        }
        var picked = groups.Values.Select(a => a.OrderByDescending(x => x.Cover != "").ThenByDescending(x => x.Synopsis.Length).First()).ToArray();
        var keys = picked.Select(x => FilmText.Key(x, words)).ToArray();
        var saved = cache.Translated(keys.Where(k => !overrides.ContainsKey(k)), ct);
        var output = new List<FilmRow>();
        for (int i = 0; i < picked.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var item = picked[i];
            FilmMatch[] files = links.TryGetValue(item.Id, out var list) ?
                list.DistinctBy(v => v.Movie.Key).OrderBy(f => f.Movie.Unavailable).ThenBy(f => f.Movie.FilePath, StringComparer.OrdinalIgnoreCase).ToArray() : [];
            output.Add(new(item, groups[item.Id].Select(x => x.Actor).Distinct().ToArray(), keys[i], files, possible.Contains(item.Id),
                overrides.GetValueOrDefault(keys[i]) ?? saved.GetValueOrDefault(keys[i]), words, corrections));
        }
        return output.ToArray();
    }
    internal static FilmRow[] Filter(IEnumerable<FilmRow> all, FilmScope scope, FilmOrder order, string query)
    {
        string[] terms = query.Split((char[]?)null, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(Times.Normal).Where(s => s != "").ToArray();
        var rows = all.Where(r => (scope == FilmScope.All || r.Scope == scope) && terms.All(r.Search.Contains));
        var sorted = order switch
        {
            FilmOrder.Oldest => rows.OrderBy(r => r.Entry.Date == "").ThenBy(r => r.Entry.Date, StringComparer.Ordinal),
            FilmOrder.Code => rows.OrderBy(r => r.Code, StringComparer.Ordinal),
            FilmOrder.Title => rows.OrderBy(r => r.Title, StringComparer.CurrentCultureIgnoreCase),
            _ => rows.OrderByDescending(r => r.Entry.Date, StringComparer.Ordinal)
        };
        return sorted.ThenBy(r => r.Entry.Id, StringComparer.Ordinal).ToArray();
    }
}


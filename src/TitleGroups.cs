using System.Text.RegularExpressions;

namespace MoaPlay;

public sealed record TitleGroup(string Id, string Name, bool Parts, string[] Keys, string Primary)
{
    internal string Kind => Parts ? "분할 영상" : "화질별 버전";
    internal Movie[] Resolve(Library db) => Keys.Select(db.FindMovie).OfType<Movie>().ToArray();
    internal static void Validate(List<TitleGroup> groups)
    {
        if (groups == null || groups.Count > 50000) throw new InvalidDataException("작품 묶음 개수를 확인하세요.");
        var seen = new HashSet<string>();
        var ids = new HashSet<string>();
        foreach (var group in groups)
            if (group == null || group.Keys is not { Length: >= 2 and <= 500 } ||
                string.IsNullOrWhiteSpace(group.Name) || group.Name.Length > 160 || group.Name.Any(char.IsControl) ||
                !Guid.TryParseExact(group.Id, "N", out _) || !ids.Add(group.Id) ||
                group.Keys.Any(x => !Guid.TryParseExact(x, "N", out _) || !seen.Add(x)) || !group.Keys.Contains(group.Primary))
                throw new InvalidDataException("한 파일은 한 묶음에만 넣을 수 있습니다. 이름과 대표 영상, 파일 2~500개를 확인하세요.");
    }

    internal static List<TitleGroup> Remap(List<TitleGroup> groups, Dictionary<string, string?> map)
    {
        var after = new List<TitleGroup>();
        foreach (var g in groups)
        {
            if (!g.Keys.Any(map.ContainsKey)) { after.Add(g); continue; }
            string? Convert(string key) => map.TryGetValue(key, out var to) ? to : key;
            var keys = g.Keys.Select(Convert).OfType<string>().Distinct().ToArray();
            if (keys.Length >= 2) after.Add(g with { Keys = keys, Primary = Convert(g.Primary) ?? keys[0] });
        }
        Validate(after);
        return after;
    }
}

internal readonly record struct PartPosition(int Part, double Offset, double Elapsed, double Total)
{
    internal static PartPosition Of(Movie[] order)
    {
        int index = 0;
        double offset = 0;
        var latest = order.Select((m, i) => (m, i))
            .Where(p => p.m.InProgress || p.m.ViewingState == WatchState.Completed)
            .OrderByDescending(p => p.m.LastPlayed ?? DateTime.MinValue).ThenByDescending(p => p.i).FirstOrDefault();
        if (latest.m != null)
        {
            if (latest.m.InProgress)
            {
                index = latest.i;
                offset = latest.m.Resume;
            }
            else if (latest.i + 1 < order.Length)
            {
                index = latest.i + 1;
                if (order[index].InProgress) offset = order[index].Resume;
            }
            else if (order.Any(m => m.InProgress))
            {
                index = Array.FindIndex(order, m => m.InProgress);
                offset = order[index].Resume;
            }
        }
        return new(index, offset, order.Take(index).Sum(m => m.Duration) + offset,
            order.All(m => m.Duration > 0) ? order.Sum(m => m.Duration) : 0);
    }
}

internal static partial class GroupSuggestions
{
    [GeneratedRegex(@"(?i)(?:^|[\s._\-\[(])(?:cd|part|disc|disk|pt)\s*[-_. ]*0*(\d{1,3})(?=$|[\s._\-\])])")]
    private static partial Regex PartSuffix();
    [GeneratedRegex(@"(?i)(?:^|[\s._\-\[(])(?:2160p?|1080p?|720p?|480p?|4k|8k|uhd|fhd|hevc|x26[45]|h[.]?26[45])(?=$|[\s._\-\])])")]
    private static partial Regex FormatSuffix();
    internal static int Part(Movie m) => int.TryParse(PartSuffix().Match(m.Name).Groups[1].Value, out int n) ? n : 0;
    static string Base(Movie m) => FormatSuffix().Replace(PartSuffix().Replace(m.Name, ""), "").Trim(' ', '-', '_', '.', '[', ']', '(', ')');
    internal static TitleGroup New(Movie[] source, bool parts)
    {
        var files = parts ? source.OrderBy(Part).ToArray() :
            source.OrderBy(m => m.Unavailable).ThenByDescending(m => m.Height).ThenByDescending(m => m.Size).ToArray();
        var name = files[0].DisplayTitle;
        if (name == files[0].Name && Base(files[0]) is { Length: > 1 } stem) name = stem;
        return new(Guid.NewGuid().ToString("N"), SceneMark.Label(name)[..Math.Min(160, SceneMark.Label(name).Length)],
            parts, files.Select(m => m.Key).ToArray(), files[0].Key);
    }

    internal static TitleGroup[] Find(IEnumerable<Movie> movies)
    {
        string GroupKey(Movie m)
        {
            if (m.Online?.ProductId is { Length: > 0 } cid) return "id/" + cid;
            if (ProductIds.Input(m.Code) is { } number) return "code/" + number.Key;
            string stem = Base(m);
            return stem.Length >= 2 && stem != m.Name ? "name/" + Path.GetDirectoryName(m.FilePath) + "/" + stem : "";
        }
        var results = new List<TitleGroup>();
        foreach (var group in movies.Where(m => !m.NeedsFileCheck && m.DetachedFrom == null).GroupBy(GroupKey, StringComparer.OrdinalIgnoreCase))
        {
            if (group.Key == "" || group.Count() < 2) continue;
            var editions = group.Where(m => Part(m) == 0).Take(501).ToArray();
            if (editions.Length is >= 2 and <= 500) results.Add(New(editions, false));
            foreach (var set in group.Where(m => Part(m) != 0).GroupBy(m => Path.GetDirectoryName(m.FilePath), StringComparer.OrdinalIgnoreCase))
            {
                var pieces = set.OrderBy(Part).ToArray();
                if (pieces.Length is >= 2 and <= 500 && pieces.Select(Part).SequenceEqual(Enumerable.Range(1, pieces.Length)))
                    results.Add(New(pieces, true));
            }
        }
        return [..results];
    }
}

public sealed partial class Preferences
{
    public List<TitleGroup> TitleGroups { get; set; } = [];
    public bool CollapseGroups { get; set; } = true;

    List<TitleGroup>? groupSource;
    Dictionary<string, TitleGroup> groupsByFilm = [];
    internal TitleGroup? GroupFor(string key)
    {
        if (!ReferenceEquals(groupSource, TitleGroups))
        {
            groupsByFilm = TitleGroups.SelectMany(g => g.Keys.Select(k => (k, g))).ToDictionary(x => x.k, x => x.g);
            groupSource = TitleGroups;
        }
        return groupsByFilm.GetValueOrDefault(key);
    }
}

public sealed partial class Library
{
    internal TitleGroup? GroupFor(string key) => Settings.GroupFor(key);
    internal List<Movie> FoldGroups(List<Movie> input)
    {
        if (Settings.TitleGroups.Count == 0) return input;
        var allowed = input.Select(m => m.Key).ToHashSet();
        var seen = new HashSet<string>();
        var cards = new List<Movie>();
        foreach (var m in input)
        {
            if (GroupFor(m.Key) is not { } group) { cards.Add(m); continue; }
            if (!seen.Add(group.Id)) continue;
            var members = group.Resolve(this).Where(x => allowed.Contains(x.Key)).ToArray();
            var main = members.FirstOrDefault(x => x.Key == group.Primary && !x.Unavailable) ??
                members.FirstOrDefault(x => !x.Unavailable) ?? m;
            cards.Add(main);
        }
        return cards;
    }
    internal void SaveGroups(IEnumerable<TitleGroup> changes, string? remove = null)
    {
        var insert = changes.ToArray();
        var ids = insert.Select(g => g.Id).ToHashSet();
        var groups = Settings.TitleGroups.Where(g => g.Id != remove && !ids.Contains(g.Id)).Concat(insert).ToList();
        TitleGroup.Validate(groups);
        if (groups.Any(g => g.Keys.Any(k => FindMovie(k) == null))) throw new InvalidDataException("목록에서 제외된 파일이 있습니다.");
        string summary = remove == null ? string.Join("\n", insert.Select(g => $"{g.Name}    ·    {g.Kind} {g.Keys.Length}개")) :
            (Settings.TitleGroups.Find(g => g.Id == remove)?.Name ?? "") + "   →   파일별로 분리";
        UpdateWorkspace(tx =>
        {
            StageSettings(tx, p => p.TitleGroups = groups);
            RecordEdit(tx, Guid.NewGuid().ToString("N"), "작품 묶음 변경", "groups", "", Settings.TitleGroups, groups, summary);
        });
        Settings.TitleGroups = groups;
    }
}

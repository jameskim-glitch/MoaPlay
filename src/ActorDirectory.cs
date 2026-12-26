using System.Text;
using System.Text.RegularExpressions;

namespace MoaPlay;

internal static class Spelling
{
    internal static string Compact(string s) => string.Concat(Times.Normal(s).Where(c => !char.IsWhiteSpace(c)));
    internal static string[] Variants(IEnumerable<string> names)
    {
        var collected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var value in names)
        {
            if (string.IsNullOrWhiteSpace(value) || !collected.Add(value.Trim()))
                continue;
            string normal = value.Normalize(NormalizationForm.FormKC).Trim();
            foreach (var part in NamesJP.Split(normal))
            {
                if (part.Length == 0)
                    continue;
                collected.Add(part);
                if (Regex.IsMatch(part, @"\A[A-Za-z]{2,}(?:[ '-][A-Za-z]{2,})\z") && !part.Contains('\''))
                    collected.Add(string.Join(" ", part.Split([' ', '-']).Reverse()));
            }
        }
        return collected.ToArray();
    }
    internal static bool Roman(string s) => Regex.IsMatch(s, @"\A[A-Za-z]+(?:[' -]+[a-zA-Z]+)*\z");
    internal static bool Ko(string s) => s.Any(c => c is >= '가' and <= '힣');
    internal static bool Jp(string s) => s.Any(c => c is >= '㐀' and <= '鿿' or >= 'ぁ' and <= 'ヿ');
    internal static bool Reviewable(string normalized) => normalized.Length is >= 3 and <= 160 &&
        normalized is not ("unknown" or "unnamed" or "noname" or "미상" or "不明" or "이름없음" or "알수없음") &&
        normalized.Any(char.IsLetter);
    internal static string Simple(string value) => NamesJP.Split(value.Normalize(NormalizationForm.FormKC))[0];
    internal static string[] Distinct(IEnumerable<string> names) => names.Where(s => !string.IsNullOrWhiteSpace(s)).DistinctBy(Compact).ToArray();
}

internal sealed record CastInput(string Key, string Label, string[] Names, string[] Local, Credit[] Credits);
internal sealed record CastLine(string Key, string Label, string As, string[] Names, string Portrait, CastInput[] Sources);

// An actor node represents one catalog ID, or an unnumbered source name. Nodes are never merged destructively.
internal sealed class ActorNode(string key)
{
    public string Key { get; } = key;
    public string Id { get; } = ActorKey.Id(key);
    public readonly Dictionary<string, Movie> Films = new(StringComparer.Ordinal);
    readonly HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> photos = new(StringComparer.Ordinal);
    readonly List<string> stage = [];
    readonly HashSet<string> seenStage = new(StringComparer.OrdinalIgnoreCase);
    public string[] Aliases { get; private set; } = [];
    public string[] Stage { get; private set; } = [];
    public string Name { get; private set; } = "";
    public string Picture { get; private set; } = "";
    public PersonEdit Edit { get; private set; } = new();
    public Credit? Best
    {
        get; private set;
    }
    public ProfileFacts? Facts
    {
        get; private set;
    }
    public DateTime Checked
    {
        get; private set;
    }
    public bool HasPhotoSource
    {
        get; private set;
    }
    string originalLabel = "";
    public bool NeedInfo(bool photosWanted) => Id != "" && Films.Count > 0 &&
        (Facts == null || photosWanted && Picture == "" && HasPhotoSource);
    public bool RecentlyChecked
    {
        get; private set;
    }
    void StageName(string text)
    {
        if (text != "" && seenStage.Add(text))
            stage.Add(text);
    }
    void Read(Credit person, DateTime updated)
    {
        if (Best == null || updated > Checked || updated == Checked && Best.Ruby == "" && person.Ruby != "")
        {
            Facts = person.Facts?.Combine(Facts) ?? Facts;
            Best = person;
            Checked = updated;
        }
        else
            Facts = Facts?.Combine(person.Facts) ?? person.Facts;
        names.UnionWith(person.Names());
        StageName(person.Display);
        foreach (var part in NamesJP.Split(person.Original))
            StageName(part);
        HasPhotoSource |= person.PhotoAvailable;
        if (person.PhotoKey != "")
            photos.Add(person.PhotoKey);
    }
    public void Add(Movie movie, CastInput part)
    {
        Films.TryAdd(movie.Key, movie);
        if (originalLabel == "")
            originalLabel = part.Label;
        names.UnionWith(part.Names);
        foreach (var local in part.Local)
            StageName(local);
        foreach (var c in part.Credits)
            Read(c, movie.Online?.SavedUtc ?? DateTime.MinValue);
    }
    public LinkedName Remember()
    {
        string label = Best?.Display ?? originalLabel;
        if (label.Length > 400)
            label = Fanza.Clean(label, 400);
        return new(label, Films.Values.SelectMany(f => f.RawPeople()).Where(c => c.Key == Key).SelectMany(c => c.Names)
            .Where(n => n.Length <= 400).Distinct(StringComparer.OrdinalIgnoreCase).Take(256).ToArray(), Best?.PhotoKey ?? "");
    }
    public void Finish(ActorBook book)
    {
        if (Films.Count == 0 && book.SavedNames.TryGetValue(Key, out var stored))
        {
            originalLabel = stored.Label;
            names.UnionWith(stored.Variants);
            StageName(stored.Label);
            if (stored.Picture != "")
                photos.Add(stored.Picture);
        }
        Edit = book.Edits.GetValueOrDefault(Key) ?? new();
        if (Id != "" && book.Profiles.TryGetValue(Id, out var cache))
        {
            Read(cache.Credit, cache.FetchedUtc);
            RecentlyChecked = DateTime.UtcNow - cache.FetchedUtc < TimeSpan.FromDays(1);
        }
        Name = Edit.Name != "" ? Edit.Name : Best?.Display ?? originalLabel;
        if (Name == "")
            Name = Id != "" ? "FANZA " + Id : "연결된 활동명";
        names.UnionWith(Edit.Aliases);
        if (Name != "연결된 활동명")
            names.Add(Name);
        Stage = Spelling.Distinct(new[] { Name }.Concat(Edit.Aliases).Concat(stage));
        Aliases = Spelling.Variants(names);
        Picture = photos.Prepend(Best?.PhotoKey ?? "").Prepend(Edit.Photo).Where(Artwork.IsKey)
            .Distinct().Select(Artwork.PathFor).FirstOrDefault(File.Exists) ?? "";
    }
}

internal sealed class Performer
{
    public string Key => Primary.Key;
    public ActorNode Primary => Members[0];
    public string Name
    {
        get;
    }
    public string[] Names
    {
        get;
    }
    public string[] Stages
    {
        get;
    }
    public string[] Ids
    {
        get;
    }
    public string[] FilmIds => Members.Select(m => m.Id != "" ? m.Id : m.Edit.BrowseId).Where(ActorKey.ValidId).Distinct().ToArray();
    public Movie[] Films
    {
        get;
    }
    public ActorNode[] Members
    {
        get;
    }
    public string Picture
    {
        get;
    }
    public Credit? Official
    {
        get;
    }
    public ProfileFacts? Facts
    {
        get;
    }
    public string Birthday => First(e => e.Birthday);
    public string Origin => First(e => e.Origin);
    public string Bio => First(e => e.Bio);
    string First(Func<PersonEdit, string> field) => Members.Select(m => field(m.Edit)).FirstOrDefault(x => x != "") ?? "";
    public long Plays => Films.Sum(m => (long)m.Plays);
    public string Roman
    {
        get;
    }
    public string Original
    {
        get;
    }
    public string[] Alternatives
    {
        get;
    }
    public string Search
    {
        get;
    }
    public string InfoLine => string.Join("    ·    ", new[] { Original, Roman }.Where(x => x != "" && x != Name));
    public string[] Pending(bool photos, bool opening = false) => Members.Where(m => m.NeedInfo(photos) && (!opening || !m.RecentlyChecked || photos && m.Picture == "" && m.HasPhotoSource)).Select(m => m.Id).ToArray();
    public Performer(ActorNode[] members)
    {
        Members = members;
        Name = Primary.Name;
        Films = members.SelectMany(m => m.Films.Values).DistinctBy(m => m.Key).ToArray();
        Names = members.SelectMany(m => m.Aliases).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        Stages = Spelling.Distinct(members.SelectMany(m => m.Stage));
        Ids = members.Select(m => m.Id).Where(s => s != "").ToArray();
        Picture = members.Select(m => m.Picture).FirstOrDefault(x => x != "") ?? "";
        Official = members.Select(m => m.Best).FirstOrDefault(x => x != null);
        Facts = members.Select(m => m.Facts).FirstOrDefault(x => x != null && !x.Empty);
        Original = Official != null ? Spelling.Simple(Official.Original) : Names.FirstOrDefault(Spelling.Jp) ?? "";
        Roman = Official?.OtherNames.FirstOrDefault(Spelling.Roman) ?? Names.FirstOrDefault(Spelling.Roman) ?? "";
        var omit = new[] { Name, Original, Roman }.Select(Spelling.Compact).ToHashSet();
        Alternatives = Spelling.Distinct(Stages.Concat(Names.Where(Spelling.Ko))).Where(s => !omit.Contains(Spelling.Compact(s)) && !s.Contains('(')).ToArray();
        Search = Times.Normal(string.Join("\n", Names.Concat(Ids)));
    }
    public bool NumberConflict(Performer other) => FilmIds.Length > 0 && other.FilmIds.Length > 0 && !FilmIds.Intersect(other.FilmIds).Any();
    public bool BirthConflict(Performer other) => Members.Concat(other.Members).Select(m => m.Edit.Birthday)
        .Where(x => x != "").Distinct().Take(2).Count() > 1;
}

internal sealed record NameMatch(Performer Left, Performer Right, string Shared);
internal sealed class ActorDirectory(Library db)
{
    Dictionary<string, Performer>? entries;
    HashSet<string> ids = new(StringComparer.Ordinal);
    Dictionary<string, List<Performer>>? byName;
    public int Revision
    {
        get; private set;
    }
    public ActorBook Book => db.Book;
    public bool IsCurrent(Movie m) => ReferenceEquals(db.FindMovie(m.Key), m);
    public void Invalidate()
    {
        entries = null;
        byName = null;
        Revision++;
    }
    public IReadOnlyCollection<Performer> All => Ensure().Values;
    public HashSet<string> ActiveIds
    {
        get
        {
            Ensure();
            return ids;
        }
    }
    public Performer? Find(string key) => Ensure().GetValueOrDefault(Book.Group(key));
    public void Require(Performer person)
    {
        if (!ReferenceEquals(Find(person.Key), person))
            throw new InvalidOperationException("배우 목록이 바뀌었습니다. 프로필을 다시 열어 확인하세요.");
    }
    Dictionary<string, Performer> Ensure()
    {
        if (entries != null)
            return entries;
        var nodes = new Dictionary<string, ActorNode>(StringComparer.Ordinal);
        ActorNode Node(string key)
        {
            if (!nodes.TryGetValue(key, out var n))
                nodes[key] = n = new(key);
            return n;
        }
        var current = new HashSet<string>(StringComparer.Ordinal);
        foreach (var m in db.Items)
            foreach (var raw in m.RawPeople())
            {
                Node(raw.Key).Add(m, raw);
                current.Add(Book.Group(raw.Key));
            }
        foreach (var root in current)
            Node(root);
        foreach (var p in Book.Links)
            if (current.Contains(p.Value))
                Node(p.Key);
        ids = new(StringComparer.Ordinal);
        foreach (var group in nodes.Values)
        {
            group.Finish(Book);
            if (group.Id != "" && group.Films.Count > 0)
                ids.Add(group.Id);
        }
        entries = nodes.Values.GroupBy(p => Book.Group(p.Key)).ToDictionary(g => g.Key, g => new Performer(
            g.OrderByDescending(p => p.Key == g.Key).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToArray()), StringComparer.Ordinal);
        return entries;
    }
    Dictionary<string, List<Performer>> NameIndex()
    {
        if (byName != null)
            return byName;
        byName = new(StringComparer.Ordinal);
        foreach (var p in All)
            foreach (var key in p.Names.Select(Spelling.Compact).Where(Spelling.Reviewable).Distinct())
            {
                if (!byName.TryGetValue(key, out var list))
                    byName[key] = list = [];
                if (list.Count <= 35)
                    list.Add(p);
            }
        return byName;
    }
    public Dictionary<string, string> Suggestions(Performer p)
    {
        var map = NameIndex();
        var suggestions = new Dictionary<string, string>();
        foreach (var name in p.Names)
        {
            var key = Spelling.Compact(name);
            if (!map.TryGetValue(key, out var group) || group.Count > 35)
                continue;
            foreach (var match in group)
                if (match.Key != p.Key)
                    suggestions.TryAdd(match.Key, name);
        }
        return suggestions;
    }
    public IEnumerable<NameMatch> Pairs()
    {
        var seen = new HashSet<(string, string)>();
        foreach (var values in NameIndex().Values.Where(g => g.Count is >= 2 and <= 35))
            for (int i = 0; i < values.Count; i++)
                for (int j = i + 1; j < values.Count; j++)
                {
                    var a = values[i];
                    var b = values[j];
                    if (!seen.Add((a.Key, b.Key)))
                        continue;
                    var shared = a.Names.FirstOrDefault(n => Spelling.Reviewable(Spelling.Compact(n)) && b.Names.Any(n2 => Spelling.Compact(n2) == Spelling.Compact(n)));
                    if (shared != null)
                        yield return new(a, b, shared);
                }
    }
}


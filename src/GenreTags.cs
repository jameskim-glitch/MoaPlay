using System.Text.Json.Serialization;
namespace MoaPlay;

// A genre is never copied into the user's manual tag array. The merged view is used everywhere.
internal sealed class TagGroup(string name)
{
    public string Name { get; } = name;
    public readonly List<string> Local = [];
    public readonly List<GenreTag> Genres = [];
    public IEnumerable<string> Sources => Local.Select(TagCatalog.Manual).Concat(Genres.Select(g => g.Key));
    public IEnumerable<string> Aliases => Local.Concat(Genres.Select(g => g.Original)).Prepend(Name);
}
public sealed partial class Movie
{
    public string[] HiddenGenres { get; set; } = [];
    internal IReadOnlyDictionary<string, string>? GenreNames;
    readonly record struct TagKey(string[] Tags, string[] Hidden, GenreTag[]? Online, IReadOnlyDictionary<string, string>? Terms, TagCatalog? Styles);
    TagKey lastTags;
    TagGroup[]? tagCache;
    internal TagGroup[] LinkedTags()
    {
        var key = new TagKey(Tags, HiddenGenres, Online?.Genres, GenreNames, Options?.Tags);
        if (tagCache != null && key == lastTags)
            return tagCache;
        var groups = new Dictionary<string, TagGroup>(StringComparer.Ordinal);
        var active = (Online?.Genres ?? []).Where(g => !HiddenGenres.Contains(g.Key) && !g.Waiting(GenreNames)).ToArray();
        var translated = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var g in active)
            translated.TryAdd(GenreTerms.Key(g.Original), g.Display(GenreNames));
        TagGroup Group(string text)
        {
            string normalized = GenreTerms.Key(text);
            if (!groups.TryGetValue(normalized, out var value))
            {
                value = new TagGroup(text);
                groups.Add(normalized, value);
            }
            return value;
        }
        foreach (var local in Tags)
        {
            var display = translated.GetValueOrDefault(GenreTerms.Key(local)) ?? local;
            Group(Options?.Tags.Label(TagCatalog.Manual(local), display) ?? display).Local.Add(local);
        }
        foreach (var genre in active)
            Group(Options?.Tags.Label(genre.Key, genre.Display(GenreNames)) ?? genre.Display(GenreNames)).Genres.Add(genre);
        lastTags = key;
        return tagCache = groups.Values.ToArray();
    }
    [JsonIgnore] public string[] TagNames => LinkedTags().Select(g => g.Name).ToArray();
    [JsonIgnore] public IEnumerable<string> AllTagNames => LinkedTags().SelectMany(g => g.Aliases);
    [JsonIgnore] public bool NeedsGenres => Online != null && !Online.JacketOnly && (Online.Genres.Length == 0 || Online.Genres.Any(g => g.Waiting(GenreNames)));
    internal IEnumerable<string> TagAliases(string name) => LinkedTags().FirstOrDefault(x => GenreTerms.Key(x.Name) == GenreTerms.Key(name))?.Aliases ?? [];
    internal bool HasTag(string name) => LinkedTags().Any(x => GenreTerms.Key(x.Name) == GenreTerms.Key(name));
    internal IEnumerable<TagGroup> GenreGroups() => LinkedTags().Where(x => x.Genres.Count != 0);
    public void EditTags(string[] wanted, string[]? opened = null)
    {
        var desired = wanted.DistinctBy(GenreTerms.Key).ToDictionary(GenreTerms.Key, StringComparer.Ordinal);
        var groups = LinkedTags();
        var before = opened?.Select(GenreTerms.Key).ToHashSet(StringComparer.Ordinal);
        var hidden = new HashSet<string>(HiddenGenres, StringComparer.Ordinal);
        var manual = new List<string>();
        foreach (var row in groups)
        {
            string key = GenreTerms.Key(row.Name);
            if (desired.Remove(key, out var spelling))
            {
                if (row.Name == spelling)
                    manual.AddRange(row.Local);
                else
                    manual.Add(spelling);
            }
            else if (before == null || before.Contains(key))
            {
                foreach (var g in row.Genres)
                    hidden.Add(g.Key);
            }
            else
                manual.AddRange(row.Local);
        }
        foreach (var name in desired.Values)
        {
            var restored = (Online?.Genres ?? []).Where(g => GenreTerms.Key(Options?.Tags.Label(g.Key, g.Display(GenreNames)) ?? g.Display(GenreNames)) == GenreTerms.Key(name) && HiddenGenres.Contains(g.Key)).ToArray();
            foreach (var g in restored)
                hidden.Remove(g.Key);
            if (restored.Length == 0)
                manual.Add(name);
        }
        HiddenGenres = hidden.Order(StringComparer.Ordinal).ToArray();
        Tags = manual.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }
    internal void CheckTags()
    {
        if (AppliedRules != null && (AppliedRules.Length > 10000 || AppliedRules.Any(id => !Guid.TryParseExact(id, "N", out _))))
            throw new InvalidDataException("분류 규칙 적용 기록을 확인하세요.");
        if (HiddenGenres == null || HiddenGenres.Length > 1000 || HiddenGenres.Any(s => string.IsNullOrWhiteSpace(s) || s.Length > 110))
            throw new InvalidDataException("숨긴 장르 태그가 올바르지 않습니다.");
    }
}

public sealed partial class Library
{
    internal static void CheckTerms(Dictionary<string, string>? terms)
    {
        if (terms == null || terms.Count > 50000 || terms.Any(x => !GenreTerms.ValidText(x.Key, 100) || !GenreTerms.ValidText(x.Value, 64)))
            throw new InvalidDataException("장르 번역 설정을 확인하세요.");
    }
    internal void UpdateTerms(IReadOnlyDictionary<string, string> edits)
    {
        var old = Settings.GenreNames;
        var next = new Dictionary<string, string>(old, StringComparer.Ordinal);
        foreach (var pair in edits)
        {
            if (pair.Value.Length == 0)
                next.Remove(pair.Key);
            else
                next[pair.Key] = pair.Value;
        }
        CheckTerms(next);
        ChangeTagSettings(next, Settings.Tags);
    }
}

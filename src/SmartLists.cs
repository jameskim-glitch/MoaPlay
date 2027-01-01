namespace MoaPlay;

// Save the filter itself, never a list of filenames. Changes to actors, tags,
// watch state and ratings are reflected next time the list is evaluated.
public sealed record SmartList(string Id, string Name, Filter Criteria)
{
    public bool ByWork { get; init; } = true;
    public bool Pinned { get; init; }
    public bool Shuffle { get; init; }
    internal List<Movie> Movies(IEnumerable<Movie> items, bool sort = true)
    {
        if (Criteria.Scope != Section.Bookmarks) return Criteria.Apply(items, sort);
        Criteria.ApplyBookmarks(items, out var films, sort);
        return films;
    }

    internal static void Validate(List<SmartList> lists)
    {
        if (lists == null || lists.Count > 128) throw new InvalidDataException("재생목록은 128개까지 저장할 수 있습니다.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var list in lists)
        {
            if (list == null || !Guid.TryParseExact(list.Id, "N", out _) || !ids.Add(list.Id) ||
                string.IsNullOrWhiteSpace(list.Name) || list.Name.Length > 64 || list.Name.Any(char.IsControl))
                throw new InvalidDataException("재생목록 이름을 1~64자로 입력하세요.");
            if (!names.Add(list.Name.Trim())) throw new InvalidDataException("같은 이름의 재생목록이 있습니다.");
            var f = list.Criteria;
            if (f?.More == null || f.Scene?.Valid != true) throw new InvalidDataException("고급 검색 조건을 확인하세요.");
            f.More.Validate();
            if (f.TagSources != null && (f.TagSources.Length is 0 or > 50000 || f.ExactTag == "" || !f.TagSources.All(TagCatalog.ValidId)))
                throw new InvalidDataException("태그 연결 정보가 올바르지 않습니다.");
            if (f.BoundTerms is { } bound && (bound.Length > 5000 || bound.Any(x => x == null ||
                string.IsNullOrWhiteSpace(x.Text) || x.Text.Length > 4096 || x.Current == null || x.Current.Length > 2000 ||
                x.Sources == null || x.Sources.Length is 0 or > 50000 || !x.Sources.All(TagCatalog.ValidId)) ||
                bound.Select(t => t.Text).Distinct().Count() != bound.Length))
                throw new InvalidDataException("저장한 검색어의 태그 연결을 확인하세요.");
            if (f.ShelfId != "" && !Guid.TryParseExact(f.ShelfId, "N", out _) || !Enum.IsDefined(f.Scope) || !Enum.IsDefined(f.Sort) || !Enum.IsDefined(f.Work) ||
                f.Min < 0 || f.Max < 0 || f.Min > f.Max || f.Stars is < 0 or > 5 ||
                new[] { f.Tag, f.Actor, f.Query, f.ExactActor, f.ExactTag, f.PersonKey }.Any(s => s == null || s.Length > 2000) ||
                f.Folder == null || f.Folder.Length > 32767 || f.Folder != "" && !Path.IsPathFullyQualified(f.Folder))
                throw new InvalidDataException("재생목록의 조건과 재생수 범위를 확인하세요.");
        }
    }
}

public sealed partial class Library
{
    internal void SaveSmartLists(List<SmartList> lists)
    {
        SmartList.Validate(lists);
        var before = Settings.SmartLists;
        try
        {
            Settings.SmartLists = BindTagRules(lists);
            SmartList.Validate(Settings.SmartLists);
            SaveSettings();
        }
        catch { Settings.SmartLists = before; throw; }
    }
}

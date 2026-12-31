namespace MoaPlay;

// Save the filter itself, never a list of filenames. Changes to actors, tags,
// watch state and ratings are reflected next time the list is evaluated.
public sealed record SmartList(string Id, string Name, Filter Criteria)
{
    internal List<Movie> Movies(IEnumerable<Movie> items)
    {
        if (Criteria.Scope != Section.Bookmarks) return Criteria.Apply(items);
        Criteria.ApplyBookmarks(items, out var films);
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
            if (f == null || !Enum.IsDefined(f.Scope) || !Enum.IsDefined(f.Sort) || !Enum.IsDefined(f.Work) ||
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
            Settings.SmartLists = [.. lists];
            SaveSettings();
        }
        catch { Settings.SmartLists = before; throw; }
    }
}

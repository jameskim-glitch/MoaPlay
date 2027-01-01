namespace MoaPlay;

internal enum NameMode { Add, Remove, Replace }
internal sealed record NameRequest(NameMode Mode, string[] Actors, string[] Tags, string[]? NewActors = null, string[]? NewTags = null)
{
    internal string Caption => (Actors.Length == 0 ? "태그" : Tags.Length == 0 ? "배우" : "배우와 태그") +
        (Mode == NameMode.Add ? " 일괄 추가" : Mode == NameMode.Remove ? " 일괄 제거" : " 일괄 교체");

    internal void Check()
    {
        if (Actors.Length + Tags.Length == 0) throw new InvalidDataException("배우나 태그를 입력하세요.");
        if (Mode == NameMode.Replace &&
            (Actors.Length > 0 != NewActors?.Length > 0 || Tags.Length > 0 != NewTags?.Length > 0))
            throw new InvalidDataException("교체할 항목은 기존 이름과 새 이름을 모두 입력하세요.");
        if (Actors.Concat(Tags).Concat(NewActors ?? []).Concat(NewTags ?? []).Any(x => string.IsNullOrWhiteSpace(x) ||
            x.Any(char.IsControl) || x.Length > 400)) throw new InvalidDataException("이름은 400자 안에서 입력하세요.");
    }

    internal Movie? Change(Movie m)
    {
        var result = m.Copy();
        if (Actors.Length != 0)
        {
            var lines = m.ActorLines();
            var remove = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool Matches(string x, string y) => Spelling.Compact(x) == Spelling.Compact(y);
            if (Mode != NameMode.Add)
                foreach (string name in Actors)
                {
                    var rows = lines.Where(r => Matches(r.Label, name)).ToArray();
                    if (rows.Length == 0) rows = lines.Where(r => r.Names.Any(alias => Matches(alias, name))).ToArray();
                    if (rows.Length > 1) throw new InvalidDataException($"‘{m.DisplayTitle}’에 ‘{name}’ 이름을 쓰는 배우가 여럿입니다. 표시 이름을 확인하세요.");
                    if (rows.Length == 1) remove.Add(rows[0].Label);
                }
            var desired = lines.Where(x => !remove.Contains(x.Label)).ToList();
            var names = desired.Select(x => x.Label).ToList();
            string[] add = Mode == NameMode.Add ? Actors : Mode == NameMode.Replace && remove.Count > 0 ? NewActors! : [];
            foreach (var a in add)
                if (!names.Any(x => Matches(x, a)) && !desired.Any(c => c.Names.Any(x => Matches(x, a)))) names.Add(a);
            if (!names.SequenceEqual(m.CastNames)) result.EditCast([..names]);
        }
        if (Tags.Length != 0)
        {
            var wanted = Tags.Select(GenreTerms.Key).ToHashSet();
            var names = m.TagNames.Where(t => Mode == NameMode.Add || !wanted.Contains(GenreTerms.Key(t))).ToList();
            string[] add = Mode == NameMode.Add ? Tags : Mode == NameMode.Replace && names.Count != m.TagNames.Length ? NewTags! : [];
            var next = names.Concat(add).Distinct(GenreTerms.TagEquality).ToArray();
            if (!next.SequenceEqual(m.TagNames)) result.EditTags(next);
        }
        if (m.Actors.SequenceEqual(result.Actors) && m.Tags.SequenceEqual(result.Tags) &&
            m.HiddenGenres.SequenceEqual(result.HiddenGenres) && m.HiddenCredits.SequenceEqual(result.HiddenCredits)) return null;
        result.Edited = true;
        result.CheckTags();
        return result;
    }
}
internal sealed record NamePreview(Movie Film, SavedNames Before, SavedNames After, string Summary, WorkInfo? Source, int Revision)
{
    internal static string Diff(Movie m, Movie copy)
    {
        static string Text(string[] values) => values.Length > 0 ? string.Join(", ", values) : "없음";
        var lines = new List<string> { m.DisplayTitle };
        if (!m.CastNames.SequenceEqual(copy.CastNames)) lines.Add("배우    " + Text(m.CastNames) + "  →  " + Text(copy.CastNames));
        if (!m.TagNames.SequenceEqual(copy.TagNames)) lines.Add("태그    " + Text(m.TagNames) + "  →  " + Text(copy.TagNames));
        return string.Join("\n", lines);
    }
}
public sealed partial class Library
{
    internal List<NamePreview> PlanNames(IEnumerable<Movie> selection, NameRequest request)
    {
        request.Check();
        var previews = new List<NamePreview>();
        foreach (var m in selection.DistinctBy(m => m.Key))
        {
            if (FindMovie(m.Key) != m) throw new InvalidDataException("목록이 바뀌었습니다. 다시 선택하세요.");
            if (request.Change(m) is { } copy)
                previews.Add(new(m, SavedNames.Read(m), SavedNames.Read(copy), NamePreview.Diff(m, copy), m.Online, ActorsIndex.Revision));
        }
        return previews;
    }
    internal int ApplyNames(IReadOnlyList<NamePreview> changes, string label)
    {
        if (changes.Count == 0) return 0;
        var id = Guid.NewGuid().ToString("N");
        UpdateWorkspace(tx =>
        {
            foreach (var c in changes)
            {
                var m = c.Film;
                if (FindMovie(m.Key) != m || !ReferenceEquals(c.Source, m.Online) || c.Revision != ActorsIndex.Revision ||
                    Encode(SavedNames.Read(m)) != Encode(c.Before))
                    throw new InvalidDataException("미리보기 이후 목록이 바뀌었습니다. 다시 확인하세요.");
                var copy = m.Copy();
                c.After.Put(copy);
                Save(copy, tx);
                RecordEdit(tx, id, label, "names", m.Key, c.Before, c.After, c.Summary);
            }
        });
        foreach (var c in changes) c.After.Put(c.Film);
        ActorsIndex.Invalidate();
        return changes.Count;
    }
}

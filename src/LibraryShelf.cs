using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace MoaPlay;

// No copied files or stored paths. Matching includes the end so a point and a
// repeat with the same start remain distinct, including on 1.14.0 backups.
public sealed record ShelfItem(string Key, double? Start = null, double? End = null)
{
    internal static ShelfItem From(Movie film, SceneMark mark) => new(film.Key, mark.Start, mark.End);
    internal SceneMark? Mark(Movie film) => Start is double a ?
        film.Scenes.FirstOrDefault(x => x.Start == a && x.End == End) : null;
    internal double Until(Movie film)
    {
        if (End.HasValue) return End.Value;
        double a = Start ?? 0;
        double stop = Math.Min(a + 10, film.Scenes.FirstOrDefault(x => x.Start > a + .249)?.Start ?? double.MaxValue);
        return film.Duration > 0 ? Math.Min(stop, film.Duration) : stop;
    }
    internal bool Playable(Movie film) => Start == null || Mark(film) != null &&
        (film.Duration <= 0 || Start < film.Duration && !(End > film.Duration + .001));
    internal string Describe(Movie film)
    {
        var mark = Mark(film);
        if (mark == null) return Start == null ? film.DisplayTitle : "변경된 북마크";
        return $"{mark.Name}   ·   {mark.Range}" + (End == null ? " ~ " + SceneMark.SceneTime(Until(film)) : "") +
            (mark.Stars == 0 ? "" : $"   ★ {mark.Stars}") + (mark.Note == "" ? "" : "   ·   " + mark.Note);
    }
}
public sealed record LibraryShelf(string Id, string Name, bool Scenes, ShelfItem[] Items,
    bool Repeat = false, bool Shuffle = false)
{
    internal static void Validate(IReadOnlyList<LibraryShelf> shelves)
    {
        if (shelves == null || shelves.Count > 500) throw new InvalidDataException("컬렉션과 장면 목록은 500개까지 저장할 수 있습니다.");
        HashSet<string> ids = new(), names = new(StringComparer.OrdinalIgnoreCase);
        foreach (var s in shelves)
        {
            if (s == null || !Guid.TryParseExact(s.Id, "N", out _) || !ids.Add(s.Id) || string.IsNullOrWhiteSpace(s.Name) ||
                s.Name.Length > 64 || s.Name.Any(char.IsControl) || !names.Add(s.Scenes + "/" + s.Name.Trim()))
                throw new InvalidDataException("중복되지 않는 이름을 1~64자로 입력하세요.");
            if (s.Items == null || s.Items.Length > 100000 || s.Items.Distinct().Count() != s.Items.Length ||
                s.Items.Any(x => x == null || !Guid.TryParseExact(x.Key, "N", out _) || s.Scenes != x.Start.HasValue ||
                (x.Start is double t ? !new SceneMark(t, x.End, "장면").Valid : x.End.HasValue)))
                throw new InvalidDataException("중복된 항목이나 잘못된 시각이 있습니다. 목록을 확인하세요.");
        }
    }
}
public sealed partial class Preferences
{
    public List<LibraryShelf> Shelves { get; set; } = [];
    internal Preferences Snapshot() => (Preferences)MemberwiseClone();
    internal void CheckLists()
    {
        if (Tags == null) throw new InvalidDataException("태그 정보가 없습니다.");
        Tags.Validate();
        SmartList.Validate(SmartLists);
        if (PinnedFolders == null || PinnedFolders.Count > 20000 || PinnedFolders.Any(x => string.IsNullOrEmpty(x) || x.Length > 32767 || !Path.IsPathFullyQualified(x)))
            throw new InvalidDataException("즐겨찾는 폴더의 경로를 확인하세요.");
        LibraryShelf.Validate(Shelves);
        TitleGroup.Validate(TitleGroups);
        CheckWatches();
        if (FinishPercent is not (90 or 95 or 98 or 100)) throw new InvalidDataException("시청 완료 기준을 확인하세요.");
    }
}

public sealed partial class Library
{
    // Write a new preferences document inside the same transaction as any edited
    // movies. Do not replace the live Settings object referenced by open windows.
    internal void StageSettings(SqliteTransaction tx, Action<Preferences> apply)
    {
        var next = Settings.Snapshot();
        apply(next);
        next.CheckLists();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT OR REPLACE INTO preferences(k,doc) VALUES('main',$d)";
        cmd.Parameters.AddWithValue("$d", JsonSerializer.Serialize(next));
        cmd.ExecuteNonQuery();
    }
    internal void CommitSettings(Action<Preferences> apply)
    {
        UpdateWorkspace(tx => StageSettings(tx, apply));
        apply(Settings);
    }
    internal void SaveShelves(List<LibraryShelf> shelves) => CommitSettings(p => p.Shelves = shelves);

    List<LibraryShelf>? RemapShelves(Movie m, SceneMark[]? remaining, SceneMark? previous = null, SceneMark? replacement = null)
    {
        if (!Settings.Shelves.Any(s => (remaining == null || s.Scenes) && s.Items.Any(x => x.Key == m.Key))) return null;
        var valid = remaining?.Select(mark => ShelfItem.From(m, mark)).ToHashSet();
        var old = previous == null ? null : ShelfItem.From(m, previous);
        return Settings.Shelves.Select(s =>
        {
            if (!s.Scenes && valid != null) return s;
            var items = s.Items.Select(x => x == old && replacement != null ? ShelfItem.From(m, replacement) : x)
                .Where(x => x.Key != m.Key || valid?.Contains(x) == true).Distinct().ToArray();
            return items.SequenceEqual(s.Items) ? s : s with { Items = items };
        }).ToList();
    }
}

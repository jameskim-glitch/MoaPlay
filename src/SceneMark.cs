using System.Text.Json.Serialization;
namespace MoaPlay;

internal readonly record struct BookmarkEntry(Movie Movie, SceneMark Mark);

public sealed record SceneMark(double Start, double? End, string Name)
{
    public string Note { get; init; } = "";
    public int Stars { get; init; }
    public string Tags { get; init; } = "";
    public string Actors { get; init; } = "";
    public int Plays { get; init; }
    public DateTime? Saved { get; init; }
    internal string Detail => string.Join("   ·   ", new[] { Stars == 0 ? "" : $"★ {Stars}", Plays == 0 ? "" : $"재생 {Plays:N0}회",
        Tags == "" ? "" : "#" + string.Join(" #", Times.Names(Tags)), Actors, Note }.Where(s => s != ""));
    internal string SearchLabel => Name + "\n" + Range + "\n" + Note + "\n" + Tags + "\n" + Actors;
    internal static string Labels(string input) => string.Join(", ", Times.Names(input).Select(s => Label(s.TrimStart('#'))).Where(s => s != "").Distinct(StringComparer.OrdinalIgnoreCase));
    internal static bool Clean(string? value) => value != null && value.Length <= 1000 && !value.Any(char.IsControl);
    internal static string Label(string value) => string.Join(" ", value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    internal bool Valid => Clean(Tags) && Clean(Actors) && Plays >= 0 && Stars is >= 0 and <= 5 && Note != null && Note.Length <= 500 &&
        !Note.Any(char.IsControl) && !string.IsNullOrWhiteSpace(Name) && Name.Length <= 100 && Name.All(c => !char.IsControl(c)) &&
        double.IsFinite(Start) && Start >= 0 && Start < 3600000 &&
        (End is not double b || double.IsFinite(b) && b <= 3600000 && b - Start >= .249999);
    internal string Range => SceneTime(Start) + (End is double b ? " – " + SceneTime(b) : "");
    internal static string SceneTime(double t) => Subs.Stamp(t)[(Math.Round(t, 3) < 3600 ? 3 : 0)..].TrimEnd('0').TrimEnd('.');
    internal static bool SamePoint(double a, double b) => Math.Abs(a - b) < .0005;
    internal bool SameRange(SceneMark other) => SamePoint(Start, other.Start) &&
        (End == null && other.End == null || End is double a && other.End is double b && SamePoint(a, b));
}

public sealed partial class Movie
{
    // An absent property represents old libraries and clips without bookmarks.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SceneMark[]? Bookmarks
    {
        get; set;
    }
    [JsonIgnore] internal SceneMark[] Scenes => Bookmarks ?? Array.Empty<SceneMark>();
    internal void CheckScenes()
    {
        CheckChapters();
        if (Scenes.Any(m => m is null || !m.Valid))
            throw new InvalidDataException("북마크의 이름이나 시각을 확인해 주세요.");
        var data = Scenes;
        for (int i = 1; i < data.Length; i++)
        {
            if (data[i].Start >= data[i - 1].Start)
                continue;
            Bookmarks = data.OrderBy(m => m.Start).ThenBy(m => m.End).ToArray();
            break;
        }
    }
}
public sealed partial class Library
{
    internal void StoreScenes(Movie m, IEnumerable<SceneMark> values, SceneMark? previous = null, SceneMark? replacement = null)
    {
        if (!ReferenceEquals(FindMovie(m.Key), m))
            throw new InvalidOperationException("영상 정보가 바뀌었습니다. 영상을 다시 열어 주세요.");
        var next = values.OrderBy(s => s.Start).ThenBy(s => s.End).ToArray();
        var copy = m.Copy();
        copy.Bookmarks = next.Length == 0 ? null : next;
        copy.CheckScenes();
        var shelves = RemapShelves(m, next, previous, replacement);
        using var tx = db.BeginTransaction();
        if (shelves != null) StageSettings(tx, p => p.Shelves = shelves);
        Save(copy, tx);
        tx.Commit();
        if (shelves != null) Settings.Shelves = shelves;
        m.Bookmarks = copy.Bookmarks;
    }
}

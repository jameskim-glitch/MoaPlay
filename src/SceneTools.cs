using System.Windows;
using System.Windows.Controls;
using static MoaPlay.Ui;

namespace MoaPlay;

public enum SceneOrder { Movie, Stars, Plays, Newest }

public sealed record SceneCriteria(int Stars = 0, string Tags = "", string Actors = "", SceneOrder Order = SceneOrder.Movie,
    int? Min = null, int? Max = null)
{
    internal bool Valid => Stars is >= 0 and <= 5 && SceneMark.Clean(Tags) && SceneMark.Clean(Actors) && Enum.IsDefined(Order) &&
        !(Min < 0 || Max < 0 || Min > Max);
    internal Func<SceneMark, bool> Compile()
    {
        var tags = Times.Names(Tags).Select(GenreTerms.Key).ToArray();
        var actors = Times.Names(Actors).Select(Times.Normal).ToArray();
        return mark => mark.Stars >= Stars && !(mark.Plays < Min || mark.Plays > Max) &&
            (tags.Length == 0 || !tags.Except(Times.Names(mark.Tags).Select(GenreTerms.Key)).Any()) &&
            (actors.Length == 0 || actors.All(s => Times.Normal(mark.Actors).Contains(s)));
    }
    internal static readonly string[] Orders = ["영상 순서 따르기", "장면 별점 높은 순", "장면 재생 많은 순", "북마크 최신순"];
    internal string Describe() => "장면   " + string.Join(" · ", new[] { Stars == 0 ? "" : $"★{Stars} 이상",
        Tags == "" ? "" : "#" + Tags, Actors, Min == null && Max == null ? "" : $"재생 {Min ?? 0}~{Max?.ToString() ?? ""}회",
        Order == SceneOrder.Movie ? "" : Orders[(int)Order] }.Where(s => s != ""));
}

// Undo owns labels and their positions only. It can never reinstate a play count.
internal sealed record SavedLabel(double Start, double? End, string Tags, string Actors);
internal sealed record SavedLabels(SavedLabel[] Fields)
{
    internal static SavedLabels Read(Movie m) => new(m.Scenes.Select(s => new SavedLabel(s.Start, s.End, s.Tags, s.Actors)).ToArray());
    internal void Put(Movie m)
    {
        if (m.Scenes.Length != Fields.Length) throw new InvalidDataException("북마크 수가 바뀌었습니다.");
        m.Bookmarks = m.Scenes.Select((s, i) => s.Start == Fields[i].Start && s.End == Fields[i].End ?
            s with { Tags = Fields[i].Tags, Actors = Fields[i].Actors } : throw new InvalidDataException("시각이 변경된 북마크입니다.")).ToArray();
        m.CheckScenes();
    }
}

public sealed partial class Library
{
    internal int LabelScenes(ShelfItem[] targets, string tags, string actors, bool remove)
    {
        string Change(string field, string input)
        {
            var names = Times.Names(SceneMark.Labels(input));
            if (names.Length == 0) return field;
            var old = Times.Names(field);
            return string.Join(", ", remove ? old.Except(names, StringComparer.OrdinalIgnoreCase) : old.Union(names, StringComparer.OrdinalIgnoreCase));
        }
        var batch = Guid.NewGuid().ToString("N");
        int count = 0;
        List<(Movie target, SceneMark[] marks)> updates = [];
        using var tx = db.BeginTransaction();
        foreach (var group in targets.Distinct().GroupBy(t => t.Key))
        {
            var movie = FindMovie(group.Key) ?? throw new InvalidDataException("보관함이 바뀌었습니다.");
            var select = group.ToHashSet();
            var copy = movie.Copy();
            copy.Bookmarks = movie.Scenes.Select(s => select.Remove(ShelfItem.From(movie, s)) ?
                s with { Actors = Change(s.Actors, actors), Tags = Change(s.Tags, tags) } : s).ToArray();
            if (select.Count > 0) throw new InvalidDataException("목록이 바뀌었습니다. 장면을 다시 선택하세요.");
            copy.CheckScenes();
            int changed = movie.Scenes.Zip(copy.Scenes).Count(pair => pair.First != pair.Second);
            if (changed == 0) continue;
            RecordEdit(tx, batch, "장면 태그·배우 " + (remove ? "빼기" : "추가"), "scene-labels", movie.Key,
                SavedLabels.Read(movie), SavedLabels.Read(copy), $"{movie.DisplayTitle}   ·   {changed:N0}장면\n{tags}    {actors}");
            Save(copy, tx);
            updates.Add((movie, copy.Scenes));
            count += changed;
        }
        tx.Commit();
        foreach (var (movie, marks) in updates) movie.Bookmarks = marks;
        return count;
    }
}

public partial class Viewer
{
    ShelfItem? countOnPlay;
    void CountScene()
    {
        if (countOnPlay is not { } item) return;
        countOnPlay = null;
        if (historySuppressed || invalidInitialBookmark || item.Key != Movie.Key || item.Mark(Movie) is not { } mark || mark.Plays == int.MaxValue) return;
        try
        {
            var next = mark with { Plays = mark.Plays + 1 };
            Db.StoreScenes(Movie, Movie.Scenes.Select(s => ReferenceEquals(mark, s) ? next : s));
        }
        catch (Exception ex) { Paths.Log("scene-count", ex); Tell("장면 재생수를 저장하지 못했습니다."); }
    }
}

public partial class Shell
{
    SceneCriteria sceneCriteria = new();
    SceneCriteria? EditSceneCriteria(Window owner, SceneCriteria old)
    {
        var w = new Sheet(owner, "장면 필터와 정렬", 506);
        var tags = Input(old.Tags);
        var actors = Input(old.Actors);
        tags.MaxLength = actors.MaxLength = 1000;
        var stars = Combo(["모든 장면", "★ 1 이상", "★ 2 이상", "★ 3 이상", "★ 4 이상", "★ 5"], old.Stars);
        var order = Combo(SceneCriteria.Orders, (int)old.Order);
        var top = w.Body.Put(GridOf("* *"));
        top.Put(Field("장면 별점", stars).Space(0, 0, 7));
        top.Put(Field("장면 순서", order).Space(7), 1);
        w.Body.Put(Field("장면 태그", tags.Placeholder("쉼표로 구분한 태그 모두 포함")).Space(0, 12));
        w.Body.Put(Field("장면 배우", actors.Placeholder("이 장면에 등록한 배우 이름")).Space(0, 12));
        var min = Input(old.Min?.ToString() ?? "");
        var max = Input(old.Max?.ToString() ?? "");
        var bottom = w.Body.Put(GridOf("* *").Space(0, 12));
        bottom.Put(Field("장면 재생수  ·  최소", min).Space(0, 0, 7));
        bottom.Put(Field("최대", max).Space(7), 1);
        w.Body.Put(Txt("영상의 별점·재생수와 별도로 적용합니다. 북마크 검색창에 #태그를 입력해도 장면을 찾을 수 있습니다.", 13, Soft, false, true).Space(0, 12));
        SceneCriteria? result = null;
        w.Option("초기화", () => { result = new(); w.Finish(); }, false, "ghost");
        w.Option("취소");
        w.Option("적용", () =>
        {
            var next = new SceneCriteria(stars.SelectedIndex, SceneMark.Labels(tags.Text), SceneMark.Labels(actors.Text),
                (SceneOrder)order.SelectedIndex, PlayBound(min.Text), PlayBound(max.Text));
            if (!next.Valid) { w.Warn("태그와 배우 이름의 길이 또는 재생수 범위를 확인하세요."); return; }
            result = next;
            w.Finish();
        }, true);
        w.ShowForm();
        return result;
    }

    void BatchScenes()
    {
        if (PickRows(this, true, ScreenRows(true), true, "태그·배우 편집") is not { } pick) return;
        var w = new Sheet(this, "장면 태그·배우 일괄 편집", 490);
        var mode = w.Body.Put(Combo(["기존 값에 추가", "입력한 항목만 빼기"], 0));
        var tags = Input();
        var actors = Input();
        tags.MaxLength = actors.MaxLength = 1000;
        w.Body.Put(Field("장면 태그", tags.Placeholder("여러 태그는 쉼표로 구분")).Space(0, 12));
        w.Body.Put(Field("장면 배우", actors.Placeholder("여러 이름은 쉼표로 구분")).Space(0, 12));
        w.Body.Put(Txt($"선택한 장면 {pick.Length:N0}개에만 적용합니다. 영상 정보와 장면별 메모는 유지됩니다.", 13, Soft, false, true).Space(0, 12));
        int count = 0;
        w.Option("취소");
        w.Option("적용", () =>
        {
            if (SceneMark.Labels(tags.Text) + SceneMark.Labels(actors.Text) == "") { w.Warn("태그나 배우를 입력하세요."); return; }
            try { count = Db.LabelScenes(pick, tags.Text, actors.Text, mode.SelectedIndex == 1); w.Finish(); }
            catch (Exception ex) { w.Warn(ex.Message); }
        }, true);
        if (w.ShowForm()) { Refresh(false); Toast($"장면 {count:N0}개를 수정했습니다."); }
    }
}

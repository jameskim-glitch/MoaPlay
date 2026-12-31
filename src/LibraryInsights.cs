using System.Text.RegularExpressions;
using System.Windows.Controls;
using static MoaPlay.Ui;

namespace MoaPlay;

internal sealed record LibraryFact(string Key, string Name, bool Actor);
internal sealed record LibraryEntry(Movie Film, string Title, LibraryFact[] People, LibraryFact[] Tags)
{
    internal static LibraryEntry Capture(Movie m)
    {
        // Materialize identity/genre joins on the UI thread, before inspecting files off-thread.
        var movie = m.Copy();
        movie.Tracks = [.. m.Tracks];
        return new(movie, m.DisplayTitle, m.ActorLines().Select(a => new LibraryFact(a.Key, a.Label, true)).ToArray(),
            m.TagNames.Select(t => new LibraryFact(GenreTerms.Key(t), t, false)).ToArray());
    }
}
internal sealed record LibraryPick(LibraryEntry Entry, double Score, string Reason);
internal sealed record LibraryTally(LibraryFact Fact, int Count, int Played, int Captioned);
internal sealed class LibraryInsights
{
    internal LibraryEntry[] Connected = [];
    internal int Missing, Captioned, Korean, Played;
    internal double Duration;
    internal long Bytes, Plays;
    internal LibraryTally[] Counts = [];
    readonly Dictionary<(bool, string), double> weights = [];
    static readonly Regex KoreanName = new(@"\.(?:ko(?:-kr)?|kor|kr|한글|한국어|korean)(?:\.(?:sdh|forced))?\.[^.]+$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static double Preference(Movie movie) => movie.Rating is 1 or 2 ? -2 :
        Math.Max(0, movie.Rating - 3) * 2 + (movie.Favorite ? 3 : 0) + (movie.Plays > 0 ? 1 + Math.Log2(Math.Min(8, movie.Plays)) : 0);

    internal static LibraryInsights Scan(LibraryEntry[] movies, IProgress<double>? progress, CancellationToken token)
    {
        var data = new LibraryInsights();
        var attached = new List<LibraryEntry>();
        var groups = new Dictionary<(bool, string), LibraryTally>();
        int index = 0;
        foreach (var entry in movies)
        {
            token.ThrowIfCancellationRequested();
            if (++index % 50 == 0) progress?.Report(index / (double)movies.Length);
            var m = entry.Film;
            if (m.Unavailable || !File.Exists(m.FilePath)) { data.Missing++; continue; }
            attached.Add(entry);
            if (double.IsFinite(m.Duration)) data.Duration += Math.Max(0, m.Duration);
            data.Bytes += Math.Max(0, m.Size);
            data.Plays += Math.Max(0, m.Plays);
            int watched = m.ViewingState != WatchState.Unseen ? 1 : 0;
            data.Played += watched;
            bool present = false, korean = false;
            foreach (var t in m.Tracks.Append(new("", m.Subtitle)).DistinctBy(t => t.File, StringComparer.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrWhiteSpace(t.SourceFile) && File.Exists(t.SourceFile)) present = true;
                if (string.IsNullOrWhiteSpace(t.File) || !File.Exists(t.File)) continue;
                present = true;
                if (KoreanName.IsMatch(Path.GetFileName(t.File)) || !string.IsNullOrWhiteSpace(t.SourceFile) ||
                    t.Label.StartsWith("한국어", StringComparison.Ordinal)) { korean = true; break; }
            }
            if (present) data.Captioned++;
            if (korean) data.Korean++;
            double score = Preference(m);
            foreach (var fact in entry.People.Concat(entry.Tags))
            {
                var key = (fact.Actor, fact.Key);
                var group = groups.GetValueOrDefault(key) ?? new(fact, 0, 0, 0);
                groups[key] = new(group.Fact, group.Count + 1, group.Played + watched, group.Captioned + (present ? 1 : 0));
                data.weights[key] = data.weights.GetValueOrDefault(key) + score;
            }
        }
        data.Connected = [.. attached];
        data.Counts = [.. groups.Values.OrderByDescending(x => x.Count).ThenBy(x => x.Fact.Name)];
        return data;
    }

    internal LibraryPick[] Picks(int mode, bool onlyNew)
    {
        var results = new List<LibraryPick>();
        foreach (var entry in Connected)
        {
            var movie = entry.Film;
            if (movie.Rating is 1 or 2 || onlyNew && movie.ViewingState != WatchState.Unseen) continue;
            double own = Preference(movie);
            // A film must not be its own evidence. Limit large casts and tag clouds to two matches each.
            (double value, string best) Best(LibraryFact[] facts)
            {
                var hits = facts.Select(f => (f.Name, Score: weights.GetValueOrDefault((f.Actor, f.Key)) - own))
                    .Where(x => x.Score > .01).OrderByDescending(x => x.Score).Take(2).ToArray();
                return (hits.Sum(h => Math.Log2(h.Score + 1)), hits.FirstOrDefault().Name ?? "");
            }
            var person = Best(entry.People);
            var tag = Best(entry.Tags);
            if (mode == 2) person = (0, "");
            if (mode == 1) tag = (0, "");
            double score = 1.25 * person.value + tag.value;
            if (score <= 0 && mode != 0) continue;
            var reason = string.Join("   ·   ", new[] { person.best == "" ? "" : "배우  " + person.best,
                tag.best == "" ? "" : "태그  " + tag.best }.Where(t => t != ""));
            results.Add(new(entry, score * (movie.ViewingState == WatchState.Unseen ? 1.25 : 1), reason.Length == 0 ? "최근 추가" : reason));
        }
        return [.. results.OrderByDescending(x => x.Score).ThenByDescending(x => x.Entry.Film.Added)];
    }
}

public partial class Shell
{
    internal void ShowInsights()
    {
        var ui = new AnalysisPanel(this, "추천 및 통계",
            "이 PC에서 별점과 즐겨찾기, 재생 횟수를 참고해 비슷한 소장 영상을 찾습니다. 추천을 위한 기록은 따로 저장하지 않습니다.", 785);
        var w = ui.Window;
        w.Loaded += async (_, _) =>
        {
            var entries = Db.Items.Select(LibraryEntry.Capture).ToArray();
            await ui.Run("연결된 파일 확인", (p, token) => Task.FromResult(LibraryInsights.Scan(entries, p, token)), data =>
            {
                int n = data.Connected.Length;
                ui.State.Text = $"소장 영상 {n:N0}편   ·   재생한 영상 {data.Played:N0}편   ·   누적 재생 {data.Plays:N0}회   ·   연결 끊김 {data.Missing:N0}편 제외";
                var metrics = ui.Result.Put(GridOf("* * * *").Space(0, 2, 0, 12));
                void Metric(int i, string label, string value, string help)
                {
                    var cell = Col(Txt(label, 12.5, Soft, true), Txt(value, 19, White, true).Space(0, 4), Txt(help, 12, Dim).Space(0, 3));
                    metrics.Put(Box(cell, Card, 10, Line, 12).Space(0, 0, i < 3 ? 8 : 0), i);
                }
                string Ratio(int count) => n == 0 ? "—" : $"{(double)count / n:P1}";
                Metric(0, "영상 용량", data.Bytes >= 1L << 40 ? $"{data.Bytes / (double)(1L << 40):N2} TB" : Times.Bytes(data.Bytes), "마지막 스캔 기준");
                Metric(1, "전체 영상 길이", Times.Clock(data.Duration), "길이 확인된 영상");
                Metric(2, "자막 보유율", Ratio(data.Captioned), $"원문 포함 {data.Captioned:N0}편");
                Metric(3, "한국어 자막", Ratio(data.Korean), $"번역·언어 표기 {data.Korean:N0}편");
                var bar = ui.Result.Put(GridOf("a * a"));
                var mode = bar.Put(Combo(["맞춤 추천", "배우로 추천", "태그로 추천", "배우별 통계", "태그별 통계"], 0, 163));
                var onlyNew = bar.Put(Check("안 본 영상만", true), 2);
                var query = Input("", 34);
                var queryField = bar.Put(query.Placeholder("이름으로 검색").Space(12, 0, 14), 1, 0, 2);
                var note = ui.Result.Put(Txt("", 12.5, Dim, false, true).Space(0, 9, 0, 10));
                var rows = Col();
                var scroller = ui.Result.Put(Scroll(rows));
                scroller.MaxHeight = Math.Clamp(w.MaxHeight - 507, 160, 370);
                int limit = 20;
                LibraryPick[] picks = [];
                LibraryTally[] counts = [];
                void Draw(bool reset)
                {
                    int kind = mode.SelectedIndex;
                    bool stats = kind >= 3;
                    onlyNew.ShowIf(!stats);
                    queryField.ShowIf(stats);
                    if (reset)
                    {
                        limit = 20;
                        scroller.ScrollToTop();
                        if (stats) counts = [.. data.Counts.Where(g => g.Fact.Actor == (kind == 3) &&
                            g.Fact.Name.Contains(query.Text.Trim(), StringComparison.CurrentCultureIgnoreCase))];
                        else picks = data.Picks(kind, onlyNew.IsChecked == true);
                    }
                    rows.Children.Clear();
                    int total = stats ? counts.Length : picks.Length;
                    note.Text = stats ? $"총 {total:N0}개   ·   항목을 누르면 해당 보유 영상이 열립니다." :
                        "별점 1~2점은 추천에서 제외합니다. 맞춤 추천은 비슷한 영상 뒤에 최근 추가한 영상을 표시합니다.";
                    if (total == 0) rows.Put(Txt(stats ? "조건에 맞는 항목이 없습니다." :
                        "추천할 영상이 없습니다. 안 본 영상 필터를 끄거나 다른 영상에 별점을 남겨 보세요.", 14, Soft, false, true).Space(0, 16));
                    for (int i = 0; i < Math.Min(total, limit); i++)
                    {
                        var row = GridOf("* a");
                        if (stats)
                        {
                            var item = counts[i];
                            var fact = item.Fact;
                            var name = row.Put(Btn(Txt(fact.Name, 14, White, true), () =>
                            {
                                w.Finish();
                                Navigate(Section.All);
                                if (fact.Actor) ChooseActor(fact.Key); else ChooseIndex("태그", fact.Name);
                            }, "ghost", null, 35).Hint(fact.Name));
                            name.HorizontalContentAlignment = System.Windows.HorizontalAlignment.Left;
                            row.Put(Txt($"보유 {item.Count:N0}편    ·    재생 {item.Played:N0}편    ·    자막 {item.Captioned:N0}편", 13, Green, true), 1);
                        }
                        else
                        {
                            var pick = picks[i];
                            var entry = pick.Entry;
                            row.Put(Col(Txt(entry.Title, 14, White, true).Hint(entry.Title),
                                Txt(pick.Reason, 12.5, pick.Score > 0 ? Green : Soft).Space(0, 4).Hint(pick.Reason)).Space(5, 0, 8));
                            row.Put(ActionBtn("play", "재생", () =>
                            {
                                if (Db.FindMovie(entry.Film.Key) is not { } live) { w.Warn("목록이 바뀌었습니다. 다시 열어 주세요."); return; }
                                w.Finish();
                                OpenMovie(live);
                            }, "active", 34), 1);
                        }
                        rows.Put(Box(row, Card, 8, Line, 9).Space(0, 0, 6, 6));
                    }
                    if (total > limit) rows.Put(Btn("더 보기", () => { limit += 20; Draw(false); }));
                }
                mode.SelectionChanged += (_, _) => Draw(true);
                onlyNew.Click += (_, _) => Draw(true);
                query.TextChanged += (_, _) => Draw(true);
                Draw(true);
            });
        };
        w.ShowForm();
    }
}

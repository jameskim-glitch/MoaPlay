using System.Windows;
using System.Windows.Controls;
using static MoaPlay.Ui;

namespace MoaPlay;

public partial class Viewer
{
    internal bool AutoChapterDialog(Window owner)
    {
        var movie = Movie;
        double duration = movie.Duration;
        var ui = new AnalysisPanel(owner, "자동 챕터",
            "장면이 크게 바뀌는 시각을 찾습니다. 분석을 마친 뒤 간격과 민감도를 바꿔 후보를 고르세요. 북마크와 내장 챕터는 보존됩니다.", 674);
        var w = ui.Window;
        int[] intervals = [2, 5, 15, 30, 60, 120];
        double[] levels = [.12, .21, .32];
        var gap = Combo(intervals.Select(n => $"{n}초").ToArray(), duration <= 90 ? 0 : duration <= 1200 ? 2 : 3);
        var level = Combo(["높음", "보통", "낮음"], 1);
        var options = GridOf("* * a").Space(0, 14);
        options.Put(Field("최소 간격", gap).Space(0, 0, 10));
        options.Put(Field("감지 민감도", level).Space(0, 0, 12), 1);
        w.Body.Children.Insert(1, options);
        ui.State.Text = $"자동 챕터 {generated.Length:N0}개   ·   내장 챕터 {embedded.Length:N0}개";
        ChapterPoint[]? analysis = null;
        ChapterPoint[] candidates = [];
        var picked = new HashSet<double>();
        int page = 0;
        void Store(double[] times)
        {
            try
            {
                if (Movie != movie || duration != movie.Duration) throw new InvalidDataException("영상이 변경됐습니다.");
                Db.StoreChapters(movie, times);
                MergeChapters();
                w.Finish();
            }
            catch (Exception ex) { w.Warn(ex.Message); }
        }
        if (movie.AutoChapters is { Length: > 0 })
            w.Option("자동 챕터 지우기", () =>
            {
                if (Sheet.Confirm(w, "자동 챕터 지우기", "이 영상에서 자동으로 만든 챕터만 지울까요?", "지우기", true))
                    Store([]);
            });
        var save = w.Option("선택한 챕터 적용", () => Store(picked.Order().ToArray()), true);
        save.IsEnabled = false;
        void Count()
        {
            ui.State.Text = candidates.Length > 0 ?
                $"{candidates.Length:N0}개 중 {picked.Count:N0}개 선택   ·   적용하면 기존 자동 챕터만 교체됩니다." :
                "전환 지점이 없습니다. 민감도를 높여 보세요.";
            save.IsEnabled = picked.Count > 0;
        }
        void Draw()
        {
            const int size = 6;
            int pages = Math.Max(1, (candidates.Length + size - 1) / size);
            page = Math.Clamp(page, 0, pages - 1);
            ui.Result.Children.Clear();
            Count();
            if (candidates.Length == 0) return;
            var nav = ui.Result.Put(GridOf("a a * a a a").Space(0, 0, 0, 6));
            void Button(int col, string name, Action click, bool live = true)
            {
                var btn = nav.Put(Btn(name, click, "chip", null, 29).Space(0, 0, 5), col);
                btn.Padding = new(9, 2, 9, 2);
                btn.IsEnabled = live;
            }
            Button(0, "모두 선택", () => { picked.UnionWith(candidates.Select(c => c.Time)); Draw(); });
            Button(1, "선택 해제", () => { picked.Clear(); Draw(); });
            Button(3, "이전", () => { page--; Draw(); }, page > 0);
            nav.Put(Txt($"{page + 1} / {pages}", 12.5, Dim).Space(6, 0, 9), 4);
            Button(5, "다음", () => { page++; Draw(); }, page + 1 < pages);
            foreach (var point in candidates.Skip(page * size).Take(size))
            {
                var row = GridOf("a 98 * a").Space(8, 5, 15, 5);
                var toggle = row.Put(Check("", picked.Contains(point.Time)).Hint("챕터 선택 " + SceneMark.SceneTime(point.Time)).Space(3, 0, 8));
                row.Put(new Image { Source = point.Picture(), Width = 80, Height = 45 }.At(HorizontalAlignment.Left), 1);
                row.Put(Txt(SceneMark.SceneTime(point.Time), 15, White, true), 2);
                row.Put(Txt(point.Strength >= .32 ? "뚜렷한 전환" : "장면 전환", 12.5, Soft), 3);
                toggle.Click += (_, _) =>
                {
                    if (toggle.IsChecked == true) picked.Add(point.Time);
                    else picked.Remove(point.Time);
                    Count();
                };
                ui.Result.Put(Box(row, Card, 7).Space(0, 0, 0, 4));
            }
        }
        void Filter()
        {
            if (analysis == null || gap.SelectedIndex < 0 || level.SelectedIndex < 0) return;
            candidates = ChapterAnalysis.Choose(analysis, intervals[gap.SelectedIndex], levels[level.SelectedIndex], duration, embedded);
            picked.Clear();
            picked.UnionWith(candidates.Select(c => c.Time));
            page = 0;
            Draw();
        }
        gap.SelectionChanged += (_, _) => Filter();
        level.SelectionChanged += (_, _) => Filter();
        var start = options.Put(Btn("장면 분석 시작", null, "active", null, 37).Space(0, 21), 2);
        start.Click += async (_, _) =>
        {
            start.IsEnabled = save.IsEnabled = false;
            await ui.Run("영상 장면 분석 중", (p, token) => ChapterAnalysis.Scan(movie.FilePath, duration, p, token),
                result => { analysis = result; Filter(); });
            start.IsEnabled = analysis == null;
            if (analysis != null) start.Content = "분석 완료";
        };
        return w.ShowForm();
    }
}

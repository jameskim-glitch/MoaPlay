using System.Windows;
using System.Windows.Controls;
using static MoaPlay.Ui;
namespace MoaPlay;

public partial class Shell
{
    internal AdvancedRules advanced = new();

    internal void AdvancedSearch()
    {
        if (HasPrompt || MaintenanceActive) return;
        if (EditAdvanced(this, advanced, folderChoice != "", ActorBox, TagBox) is not { } next) return;
        advanced = next;
        filters.ShowIf(false);
        Refresh();
    }

    AdvancedRules? EditAdvanced(Window owner, AdvancedRules input, bool folder, TextBox allCast, TextBox allTags)
    {
        var w = new Sheet(owner, "고급 검색", Math.Min(858, SystemParameters.WorkArea.Width - 40));
        AdvancedRules? answer = null;
        var help = w.Body.Put(GridOf("* a"));
        help.Put(Txt("한 칸에 여러 값을 넣을 때는 쉼표로 구분하세요. 다른 칸의 조건은 모두 적용됩니다.", 13.5, Soft, false, true));
        help.Put(ActionBtn("refresh", "길이·화질 확인", () => FillVideoInfo(w), "ghost", 33).Space(12), 1);
        Grid Fields(int n)
        {
            var form = w.Body.Put(GridOf(string.Join(" ", Enumerable.Repeat("*", n))).Space(0, 12));
            return form;
        }
        var edits = new List<TextBox>();
        TextBox Boxed(Grid r, int i, string label, string value, string example = "")
        {
            var t = Input(value);
            t.MaxLength = 2000;
            edits.Add(t);
            r.Put(Field(label, example == "" ? t : t.Placeholder(example)).Space(i == 0 ? 0 : 7, 0, i == r.ColumnDefinitions.Count - 1 ? 0 : 7), i);
            return t;
        }
        var actors = Fields(3);
        var allA = Boxed(actors, 0, "배우  ·  모두 포함", allCast.Text, "활동명으로도 검색");
        var anyA = Boxed(actors, 1, "배우  ·  한 명 이상", input.ActorsAny);
        var notA = Boxed(actors, 2, "배우  ·  제외", input.ActorsNot);
        var tags = Fields(3);
        var allT = Boxed(tags, 0, "태그  ·  모두 포함", allTags.Text, "여행, 바다");
        var anyT = Boxed(tags, 1, "태그  ·  하나 이상", input.TagsAny, "여행, 풍경");
        var notT = Boxed(tags, 2, "태그  ·  제외", input.TagsNot, "예고편");
        var match = w.Body.Put(GridOf("a *").Space(0, 8));
        var exactTags = match.Put(Check("모두 포함도 정확히 일치", input.ExactAllTags || allTags.Text.Trim() == ""));
        match.Put(Txt("‘하나 이상’과 ‘제외’는 항상 정확히 일치합니다. 통합 검색에서는 #여행처럼 입력하세요.",
            12.3, Dim, false, true).Space(15), 1);
        var info = Fields(3);
        var studio = Boxed(info, 0, "제작사", input.Studios, "제작사명");
        var from = Boxed(info, 1, "출시일  ·  시작", input.From, "2022 또는 2022-04-01");
        var to = Boxed(info, 2, "출시일  ·  종료", input.To, "2026 또는 2026-12-31");
        var switches = w.Body.Put(Row().Space(0, 8));
        var exact = switches.Put(Check("제작사 이름 정확히 일치", input.ExactStudio));
        var children = switches.Put(Check("하위 폴더 포함", !input.DirectOnly).Space(18));
        children.ShowIf(folder);
        var options = Fields(3);
        var state = Combo(AdvancedRules.States, input.State is { } stateValue ? (int)stateValue + 1 : 0);
        var date = Combo(AdvancedRules.Dates, input.Recency);
        var quality = Combo(AdvancedRules.Qualities, Array.IndexOf(AdvancedRules.Qualities, input.Quality));
        options.Put(Field("시청 상태", state).Space(0, 0, 7));
        options.Put(Field("최근 재생일", date).Space(7, 0, 7), 1);
        options.Put(Field("화질", quality).Space(7), 2);
        var limits = Fields(3);
        (TextBox low, TextBox high) Range(int column, string label, int? lo, int? hi)
        {
            var box = GridOf("* a *");
            var low = Input(lo?.ToString() ?? ""); var high = Input(hi?.ToString() ?? "");
            edits.AddRange([low, high]);
            box.Put(low.Placeholder("최소"));
            box.Put(Txt("~", 13, Dim).Space(5, 0, 5), 1);
            box.Put(high.Placeholder("최대"), 2);
            limits.Put(Field(label, box).Space(column == 0 ? 0 : 7, 0, column == 2 ? 0 : 7), column);
            return (low, high);
        }
        var mins = Range(0, "재생시간  ·  분", input.MinutesMin, input.MinutesMax);
        var bytes = Range(1, "용량  ·  MB", input.SizeMin, input.SizeMax);
        var marks = Range(2, "북마크  ·  개", input.MarksMin, input.MarksMax);
        w.Body.Put(Txt("정보가 없는 영상은 해당 범위 검색에서 빠집니다. 출시일은 작품 정보나 영상 정보 편집에서 확인하세요.", 12.5, Dim, false, true).Space(0, 12));
        w.Option("입력 지우기", () =>
        {
            foreach (var text in edits) text.Clear();
            state.SelectedIndex = date.SelectedIndex = quality.SelectedIndex = 0;
            children.IsChecked = true;
            exact.IsChecked = false;
            exactTags.IsChecked = true;
            w.Warn("");
        }, false, "ghost");
        w.Option("취소");
        w.Option("조건 적용", () =>
        {
            var value = new AdvancedRules
            {
                ActorsAny = anyA.Text.Trim(),
                ActorsNot = notA.Text.Trim(),
                TagsAny = anyT.Text.Trim(),
                TagsNot = notT.Text.Trim(),
                ExactAllTags = exactTags.IsChecked == true && allT.Text.Trim() != "",
                Studios = studio.Text.Trim(),
                ExactStudio = exact.IsChecked == true && studio.Text.Trim() != "",
                From = from.Text.Trim(),
                To = to.Text.Trim(),
                Quality = quality.SelectedIndex > 0 ? AdvancedRules.Qualities[quality.SelectedIndex] : "",
                MinutesMin = PlayBound(mins.low.Text),
                MinutesMax = PlayBound(mins.high.Text),
                SizeMin = PlayBound(bytes.low.Text),
                SizeMax = PlayBound(bytes.high.Text),
                MarksMin = PlayBound(marks.low.Text),
                MarksMax = PlayBound(marks.high.Text),
                State = state.SelectedIndex > 0 ? (WatchState)(state.SelectedIndex - 1) : null,
                Recency = date.SelectedIndex,
                DirectOnly = folder && children.IsChecked != true
            };
            try { value.Validate(); }
            catch (InvalidDataException ex) { w.Warn(ex.Message); return; }
            answer = value;
            allCast.Text = allA.Text.Trim();
            allTags.Text = allT.Text.Trim();
            w.Finish();
        }, true);
        w.ShowForm();
        return answer;
    }

    void FillVideoInfo(Window owner)
    {
        var missing = Db.Items.Where(m => !m.Unavailable && (m.Duration <= 0 || m.Height <= 0 || m.Width <= 0)).Select(m => m.Copy()).ToArray();
        if (missing.Length == 0) { Sheet.Info(owner, "길이·화질 확인", "확인할 영상이 없습니다."); return; }
        var ui = new AnalysisPanel(owner, "길이·화질 확인",
            $"길이나 화질이 비어 있는 {missing.Length:N0}편의 파일 정보를 내 PC에서 읽습니다. 대화창을 닫으면 중지합니다.");
        var start = ui.Window.Commands.Put(Btn("정보 확인 시작", null, "primary", null, 38).Space(8));
        start.Click += async (_, _) =>
        {
            if (ui.Busy) return;
            start.IsEnabled = false;
            bool completed = false;
            await ui.Run("영상 정보 확인", async (progress, ct) =>
            {
                var found = new List<Movie>();
                for (int i = 0; i < missing.Length; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var m = missing[i];
                    try
                    {
                        var data = await Media.Probe(m.FilePath, ct);
                        if (data.Duration > 0 && data.Height > 0)
                        {
                            m.Width = data.Width; m.Height = data.Height; m.Duration = data.Duration;
                            found.Add(m);
                        }
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested && ex is IOException or InvalidDataException or OperationCanceledException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
                    progress.Report((i + 1d) / missing.Length);
                }
                return found;
            }, found =>
            {
                var pairs = found.Select(m => (Result: m, Current: Db.FindMovie(m.Key)))
                    .Where(x => x.Current?.FilePath == x.Result.FilePath && x.Current!.Stamp == x.Result.Stamp).ToArray();
                void Set(Movie target, Movie source)
                {
                    target.Duration = source.Duration; target.Height = source.Height; target.Width = source.Width;
                }
                Db.UpdateWorkspace(tx =>
                {
                    foreach (var pair in pairs)
                    {
                        var copy = pair.Current!.Copy();
                        Set(copy, pair.Result);
                        Db.Save(copy, tx);
                    }
                });
                foreach (var pair in pairs) Set(pair.Current!, pair.Result);
                ui.State.Text = $"확인 {pairs.Length:N0}편   ·   건너뜀 {missing.Length - pairs.Length:N0}편";
                completed = true;
            });
            start.IsEnabled = !completed;
        };
        ui.Window.ShowForm();
        Refresh(false);
    }
}

using System.Windows;
using System.Windows.Controls;
using static MoaPlay.Ui;

namespace MoaPlay;

internal static class TranslationPreferences
{
    internal static void Show(Window owner, Library db, Movie? movie = null)
    {
        var w = new Sheet(owner, "번역 선호 설정", Math.Min(695, SystemParameters.WorkArea.Width - 40));
        var style = db.Profile().Style;
        var body = w.Body;
        var choices = body.Put(GridOf("* *"));
        var tone = Combo(["원문의 말투", "존댓말 선호", "반말 선호"], style.Tone);
        var wording = Combo(["기본 번역", "자연스러운 의역", "원문에 가까운 번역"], style.Wording);
        choices.Put(Field("말투", tone).Space(0, 0, 7));
        choices.Put(Field("표현", wording).Space(7), 1);
        body.Put(Txt("후보를 평가할 때 반영하며 Tri와 Hy-MT3에는 번역할 때도 전달합니다. ANIS의 전용 입력 형식은 그대로 유지합니다.",
            13, Soft, false, true).Space(0, 9)).LineHeight = 20;
        body.Put(Rule().Space(0, 15, 0, 15));
        var title = body.Put(GridOf("* a"));
        title.Put(Head("표현 사전", 16));
        title.Put(Btn("공통 사전", () => new TermEditor(w, db).View.ShowForm(), "chip", null, 32), 1);
        if (movie != null)
        {
            var actors = movie.ActorLines();
            var actions = body.Put(GridOf("a * a").Space(0, 8));
            actions.Put(Btn("이 영상 사전", () => new TermEditor(w, db, movie.Key).View.ShowForm(), "active", null, 35));
            if (actors.Length != 0)
            {
                var picker = actions.Put(Combo(actors.Select(n => n.Label).ToArray()).Space(9, 0, 9), 1);
                actions.Put(Btn("배우 사전", () => new TermEditor(w, db, actor: actors[picker.SelectedIndex].Key).View.ShowForm(),
                    "active", null, 35), 2);
            }
            body.Put(Txt("원문이 같으면 이 영상, 출연 배우, 공통 사전 순으로 적용합니다. 최대 1,000개까지 참고합니다.",
                12.5, Dim, false, true).Space(0, 8));
        }
        else body.Put(Txt("자막 작업실의 자막 도구에서 영상별·배우별 사전을 지정할 수 있습니다.", 13, Dim, false, true).Space(0, 5));
        body.Put(Rule().Space(0, 16, 0, 16));
        var consent = body.Put(Check("직접 고른 번역을 기억하고 다음 검수와 추천에 반영", style.Learn));
        body.Put(Txt("검수본을 저장할 때 선택한 모델과 반복 수정한 짧은 문장을 이 PC에만 기록합니다. 자동 선택은 제외합니다. 체크를 해제하면 기록과 활용을 멈춥니다.",
            13, Soft, false, true).Space(0, 7)).LineHeight = 21;
        var stats = body.Put(Col().Space(0, 14));
        void Draw()
        {
            stats.Children.Clear();
            var data = db.Local<SelectionHistory>("learning") ?? new();
            var profile = new TranslationProfile(new(true), data);
            stats.Put(Txt("직접 비교한 줄 중 채택한 비율", 14, Green, true));
            foreach (var mode in CaptionModels.CompareModes)
            {
                var values = Enumerable.Range(0, 4).Select(g => data.Rate(g, mode)).ToArray();
                var row = stats.Put(GridOf("170 * 115").Space(0, 7));
                row.Put(Txt(CaptionModels.Name(mode), 13.5, White, true));
                int total = values.Sum(v => v.Seen), count = values.Sum(v => v.Picked);
                row.Put(new ProgressBar { Minimum = 0, Maximum = Math.Max(total, 1), Value = count, Height = 6,
                    Foreground = Paint(Green), Background = Paint(Line), BorderThickness = new(0) }, 1);
                row.Put(Txt(total == 0 ? "기록 없음" : $"{count:N0}/{total:N0}   {count / (double)total:P0}", 12.5, Soft).Space(10), 2);
            }
            for (int group = 0; group < 4; group++)
            {
                int g = group;
                var row = stats.Put(GridOf("170 * a").Space(0, 6));
                row.Put(Txt(TranslationProfile.Kinds[g], 13.5, Soft));
                row.Put(Txt(profile.Recommend(g) is { } mode ? CaptionModels.Name(mode) : "선택 기록이 더 필요합니다", 13, Dim), 1);
                var clear = row.Put(Btn("이 유형 초기화", () =>
                {
                    if (!Sheet.Confirm(w, "선택 기록 초기화", "이 유형의 모델 선택 통계만 지웁니다.", "초기화", true)) return;
                    foreach (var m in CaptionModels.CompareModes) data.Counts.Remove($"{g}/{(int)m}");
                    db.PutLocal("learning", data);
                    Draw();
                }, "ghost", null, 29), 2);
                clear.Padding = new(8, 1, 8, 2);
                clear.FontSize = 12.5;
                clear.IsEnabled = CaptionModels.CompareModes.Any(m => data.Rate(g, m).Seen > 0);
            }
            var proposals = data.Expressions.Where(r => r.Count >= 2 && db.Settings.TranslationTerms.All(t =>
                t.Source != r.Source || t.Preferred != r.Preferred)).OrderByDescending(c => c.Count).Take(12).ToList();
            if (proposals.Count > 0) stats.Put(Txt("반복해서 고른 표현", 14, Green, true).Space(0, 12, 0, 7));
            foreach (var candidate in proposals)
            {
                var row = stats.Put(GridOf("* a").Space(0, 3));
                row.Put(Txt($"{candidate.Source} → {candidate.Preferred}   ·   {candidate.Count}회", 13, White, false, true));
                row.Put(Btn("사전에 추가", () =>
                {
                    if (new TermEditor(w, db, suggestion: candidate).View.ShowForm()) Draw();
                }, "active", null, 30), 1);
            }
        }
        Draw();
        w.Option("개인 선택 기록 초기화", () =>
        {
            if (!Sheet.Confirm(w, "개인 선택 기록 초기화", "모든 채택 통계와 반복 표현을 지웁니다. 사전과 자막은 그대로 남깁니다.", "초기화", true)) return;
            db.DeleteLocal("learning");
            Draw();
        });
        w.Option("닫기");
        w.Option("선호 설정 저장", () =>
        {
            db.PutLocal("style", new TranslationStyle(consent.IsChecked == true, tone.SelectedIndex, wording.SelectedIndex));
            w.Finish();
        }, true);
        w.ShowForm();
    }
}

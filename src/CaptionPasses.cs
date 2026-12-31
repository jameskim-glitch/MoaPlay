using System.Windows.Controls;
using static MoaPlay.Ui;

namespace MoaPlay;

internal sealed record PassPlan(TranslationMode? Second = null, TranslationMode? Third = null,
    ReviewIssue Check = PassPlan.Default, bool Repair = false, bool FullModel = true)
{
    internal const ReviewIssue Default = ReviewIssue.Original | ReviewIssue.Numbers | ReviewIssue.Repeat |
        ReviewIssue.Length | ReviewIssue.Tone | ReviewIssue.Explanation | ReviewIssue.Ambiguous;
    internal IEnumerable<TranslationMode> Others => new[] { Second, Third }.OfType<TranslationMode>();
    internal bool Valid(TranslationMode first, string lang, bool korean, bool only) =>
        (!Repair || !only) && (Check & ~Default) == 0 && (Third == null || Second != null) &&
        (Second == null || korean && Check != 0 && Others.All(m => CaptionModels.CompareModes.Contains(m) &&
        CaptionModels.Supports(m, lang)) && Others.Prepend(first).Select(CaptionModels.Name).Distinct().Count() == Others.Count() + 1);
}

internal sealed partial class CaptionOptions
{
    internal readonly ComboBox Preset = Combo(["사용자 지정", "빠른 번역", "균형 번역", "고품질 번역", "야간 정밀 번역"]);
    internal readonly ComboBox Second = ModelList(), Third = ModelList();
    internal readonly CheckBox Repair = Check("의심스러운 음성 구간만 정밀 재인식", false);
    internal readonly ComboBox RepairMode = Combo(["Whisper large-v3", "Whisper turbo 정밀"]);
    readonly Dictionary<ReviewIssue, CheckBox> tests = [];
    bool presetChanging;
    static ComboBox ModelList() => Combo(["사용 안 함", .. CaptionModels.CompareModes.Select(CaptionModels.Name)]);
    static TranslationMode? Alternate(ComboBox control) =>
        control.SelectedIndex > 0 ? CaptionModels.CompareModes[control.SelectedIndex - 1] : null;
    internal PassPlan? Plan()
    {
        var second = Translate ? Alternate(Second) : null;
        bool repair = !TranslateOnly && Repair.IsChecked == true;
        if (second == null && !repair) return null;
        var checks = tests.Aggregate(ReviewIssue.None, (flags, p) => p.Value.IsChecked == true ? flags | p.Key : flags);
        return new(second, second != null ? Alternate(Third) : null, checks, repair, RepairMode.SelectedIndex == 0);
    }

    Action BuildPasses(StackPanel body, Action refresh)
    {
        var panel = body.Put(Col().Space(0, 14));
        var models = panel.Put(GridOf("* *"));
        models.Put(Field("2차  ·  의심 대사만", Second).Space(0, 0, 6));
        models.Put(Field("3차  ·  미해결 대사만", Third).Space(6), 1);
        var reasons = panel.Put(new WrapPanel().Space(0, 11));
        foreach (var r in SubtitleChecks.Reasons.Where(r => (r.Flag & PassPlan.Default) != 0))
            tests[r.Flag] = reasons.Put(Check(r.Name, true).Hint(r.Help).Space(0, 2, 14, 5));
        var note = panel.Put(Txt("원문, 최초 번역과 최종본을 따로 저장합니다. 동점이면 기존 번역을 유지합니다.",
            12.5, Soft, false, true).Space(0, 3));
        var audio = panel.Put(GridOf("* 192").Space(0, 10));
        audio.Put(Repair);
        audio.Put(RepairMode, 1);
        var help = panel.Put(Txt("", 12.5, Amber, false, true).Space(0, 6));
        void Change()
        {
            if (presetChanging) return;
            Preset.SelectedIndex = 0;
            refresh();
        }
        foreach (var box in new[] { Second, Third, Translation, Recognition, RepairMode, Language, Context })
            box.SelectionChanged += (_, _) => Change();
        foreach (var check in tests.Values.Append(Repair).Append(Korean)) check.Click += (_, _) => Change();
        Preset.SelectionChanged += (_, _) =>
        {
            int choice = Preset.SelectedIndex;
            if (choice <= 0) return;
            presetChanging = true;
            try
            {
                if (choice >= 2 || Source is not ("ja" or "en" or "zh")) Language.SelectedIndex = 1;
                Korean.IsChecked = true;
                Detect.IsChecked = true;
                Context.SelectedIndex = 2;
                Recognition.SelectedIndex = choice >= 3 ? 2 : 0;
                Translation.SelectedIndex = choice == 1 ? 0 : 3;
                Second.SelectedIndex = choice >= 3 ? 4 : 0;
                Third.SelectedIndex = choice == 4 ? (CaptionModels.Hy.Installed ? 2 : 1) : 0;
                Repair.IsChecked = choice == 4;
                RepairMode.SelectedIndex = 0;
                foreach (var box in tests.Values) box.IsChecked = true;
            }
            finally { presetChanging = false; }
            refresh();
        };
        return () =>
        {
            models.ShowIf(Translate);
            bool extra = Translate && Second.SelectedIndex > 0;
            Third.IsEnabled = extra;
            reasons.ShowIf(extra);
            note.ShowIf(extra);
            audio.ShowIf(!TranslateOnly);
            RepairMode.ShowIf(Repair.IsChecked == true);
            help.Text = Preset.SelectedIndex == 4 && isBatch
                ? "PC 자동 종료는 아래에서 이번 작업에 직접 체크하세요." : "";
            if (!TranslateOnly && Repair.IsChecked == true)
                help.Text += (help.Text == "" ? "" : "\n") + "말소리를 다시 검사해 빠진 대사와 인식이 불안한 구간을 보정합니다. 원본도 남깁니다.";
            help.ShowIf(help.Text != "");
        };
    }
}

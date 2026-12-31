using System.Windows;
using System.Windows.Controls;
using static MoaPlay.Ui;

namespace MoaPlay;

internal sealed partial class CaptionOptions
{
    internal readonly Sheet Window;
    internal readonly ComboBox Language, Scope, Audio, Recognition, Translation, Context;
    internal readonly CheckBox Korean, Detect, Cpu;
    readonly bool isBatch;
    internal readonly CheckBox Skip = Check("완성된 자막 건너뛰기", true);
    internal BatchPowerOptions? Power { get; }
    internal bool TranslateOnly => Scope.SelectedIndex == (isBatch ? 1 : 2);
    internal bool Translate => TranslateOnly || (Source is "ja" or "en" or "zh" && Korean.IsChecked == true);
    RecognitionMode RecognitionChoice => (RecognitionMode)Recognition.SelectedIndex;
    TranslationMode TranslationChoice => CaptionModels.Modes[Math.Max(0, Translation.SelectedIndex)];
    string Source => Speech.Languages[Language.SelectedIndex];

    internal CaptionOptions(Window owner, Preferences prefs, bool hasCues, string[] audio, int selected,
        IReadOnlyList<Movie>? batch = null, bool append = false, BatchPowerOff initialPower = BatchPowerOff.Off)
    {
        isBatch = batch != null;
        Window = new Sheet(owner, isBatch ? "일괄 자막 설정" : "자동 자막 만들기", isBatch ? 598 : 538);
        var body = Window.Body;
        if (batch != null)
        {
            var summary = body.Put(GridOf("* a").Space(0, 0, 0, 14));
            summary.Put(Txt($"선택한 영상 {batch.Count:N0}개", 16, Green, true));
            var list = new ListBox { ItemsSource = batch, DisplayMemberPath = nameof(Movie.DisplayTitle),
                Height = 119, Background = Paint(Bg), BorderThickness = new(0), Foreground = Paint(White),
                ItemContainerStyle = (Style)Application.Current.FindResource("CaptionRow") };
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            var area = body.Put(Box(list, Bg, 8, Line, 4).Space(0, 0, 0, 14));
            area.ShowIf(false);
            var reveal = summary.Put(Btn("선택 목록 보기", null, "ghost", null, 30), 1);
            reveal.Click += (_, _) =>
            {
                bool show = area.Visibility != Visibility.Visible;
                area.ShowIf(show);
                reveal.Content = show ? "목록 접기" : "선택 목록 보기";
            };
            audio = ["원본 언어와 일치하는 트랙 우선  ·  없으면 첫 번째", "첫 번째 음성 트랙", "두 번째 음성 트랙", "세 번째 음성 트랙"];
        }
        body.Put(Field("작업 프리셋", Preset).Space(0, 0, 0, 12));
        Scope = Combo(isBatch ? ["영상 전체 음성 인식", "기존 자막만 한국어로 번역"] :
            hasCues ? ["영상 전체 음성 인식", "현재 위치부터 1분만 시험", "현재 자막을 한국어로 번역"] :
            ["영상 전체 음성 인식", "현재 위치부터 1분만 시험"]);
        Language = Combo(Speech.LanguageLabels, Math.Max(0, Array.IndexOf(Speech.Languages, prefs.Lang)));
        var first = body.Put(GridOf("* 158"));
        first.Put(Field("작업 범위", Scope).Space(0, 0, 12));
        first.Put(Field("원본 언어", Language), 1);
        Audio = Combo(audio.Length > 0 ? audio : ["기본 오디오"], Math.Max(0, selected));
        var chooseAudio = body.Put(Field("인식할 음성 트랙", Audio).Space(0, 15));

        Recognition = Combo(["기본  ·  Whisper turbo", "정밀  ·  Whisper turbo", "정밀  ·  Whisper large-v3"],
            Enum.IsDefined(prefs.Recognition) ? (int)prefs.Recognition : 0);
        var chooseRecognition = body.Put(Field("음성 인식", Recognition).Space(0, 15));
        var recognitionHelp = body.Put(Txt("", 13, Soft, false, true).Space(0, 7));
        var db = CaptionModelDialog.Database(owner);
        Translation = Combo(["Tri 1.8B  ·  이어진 문장", "Hy-MT3 1.8B", "Tri 1.8B  ·  한 줄씩",
            "ANIS GeTrans 0.2  ·  일본어", "Hy-MT3 7B"], Array.IndexOf(CaptionModels.Modes, prefs.Translation));
        if (TranslationChoice is TranslationMode.Dialogue or TranslationMode.Independent && !CaptionModels.Tri.Installed)
        {
            int available = Array.FindIndex(CaptionModels.Modes, mode =>
                CaptionModels.Supports(mode, Source) && CaptionModels.Ready(mode, db));
            if (available >= 0) Translation.SelectedIndex = available;
        }
        Context = Combo(CaptionModels.Ranges, prefs.ContextRadius);
        Korean = body.Put(Check("한국어로 번역하고 원문도 보관",
            prefs.TranslateKorean && (isBatch || CaptionModels.Linked(TranslationChoice) || CaptionModels.Ready(TranslationChoice, db))).Space(0, 18));
        var chooseTranslation = body.Put(GridOf("* a").Space(0, 13));
        chooseTranslation.Put(Field("한국어 번역 모델", Translation));
        var range = chooseTranslation.Put(Field("참고할 대사", Context).Space(12), 1);
        Context.Width = 153;
        var translationHelp = body.Put(Txt("", 13, Soft, false, true).Space(0, 7));
        var technical = body.Put(GridOf("* a").Space(0, 18));
        Detect = technical.Put(Check("말소리 구간만 인식", prefs.Vad));
        Cpu = technical.Put(Check("CPU만 사용", prefs.Cpu), 1);
        Action? updatePasses = null;
        var passArea = body.Put(Col());
        var batchHint = Txt("", 13, Soft, false, true);
        if (isBatch)
        {
            body.Put(Skip.Space(0, 15));
            body.Put(batchHint.Space(0, 7)).LineHeight = 20;
            Power = body.Put(new BatchPowerOptions(initialPower).Space(0, 14));
        }
        body.Put(Rule().Space(0, 17, 0, 14));
        var bottom = body.Put(GridOf("* a"));
        var status = bottom.Put(Txt("", 13, Soft, false, true).Space(0, 0, 12));
        status.LineHeight = 20;
        updatePasses = BuildPasses(passArea, Refresh);
        bottom.Put(ActionBtn("download", "자막 모델 관리", () =>
        {
            CaptionModelDialog.Show(Window, NeedsLink(Missing()) || Missing() == "" && Translate && CaptionModels.Linked(TranslationChoice));
            Refresh();
        }, "active", 35), 1);

        string Missing()
        {
            if (!TranslateOnly && RecognitionChoice == RecognitionMode.Large && !CaptionModels.Large.Installed)
                return "Whisper large-v3";
            if (Translate && !CaptionModels.Ready(TranslationChoice, db))
                return CaptionModels.Name(TranslationChoice);
            var passes = Plan();
            if (passes is { Repair: true, FullModel: true } && !CaptionModels.Large.Installed) return "Whisper large-v3";
            if (passes != null)
                foreach (var mode in passes.Others)
                    if (!CaptionModels.Ready(mode, db)) return CaptionModels.Name(mode);
            return "";
        }
        bool NeedsLink(string name) => CaptionModels.CompareModes.Any(m => CaptionModels.Linked(m) && name == CaptionModels.Name(m));
        void Refresh()
        {
            Window.Warn("");
            updatePasses?.Invoke();
            bool supported = Source is "ja" or "en" or "zh";
            Korean.IsEnabled = supported && !TranslateOnly;
            Korean.ShowIf(!TranslateOnly);
            Detect.ShowIf(!TranslateOnly);
            chooseAudio.ShowIf(audio.Length > 1 && !TranslateOnly);
            chooseRecognition.ShowIf(!TranslateOnly);
            recognitionHelp.ShowIf(!TranslateOnly);
            recognitionHelp.Text = RecognitionChoice switch
            {
                RecognitionMode.Detailed => "여러 후보를 비교합니다. 기본보다 느리며 추가 모델이 필요 없습니다.",
                RecognitionMode.Large => "전체 모델로 여러 후보를 비교합니다. 시간과 메모리가 더 필요합니다.",
                _ => "작은 목소리를 보정하고 말이 끊기는 지점에서 자막을 나눕니다."
            };
            chooseTranslation.ShowIf(Translate);
            range.ShowIf(Translate && (CaptionModels.Surround(TranslationChoice) || Plan()?.Others.Any(CaptionModels.Surround) == true));
            if (isBatch)
            {
                Skip.Content = Translate ? "완성된 한국어 번역이 있는 영상 건너뛰기" : "선택한 언어의 원문을 이미 만든 영상 건너뛰기";
                batchHint.Text = TranslateOnly
                    ? "선택한 SRT·VTT나 번역본에 연결된 원문을 씁니다. 한국어 자막이 선택된 경우 원문을 찾습니다. 다른 모델로 다시 번역하려면 건너뛰기를 끄세요."
                    : "모아플레이에서 완성한 자막만 건너뜁니다. 1분 시험 자막과 외부 자막은 유지하고 새 사본으로 저장합니다.";
            }
            translationHelp.ShowIf(Translate || !supported);
            translationHelp.Text = !supported ? "한국어 번역은 일본어, 영어, 중국어를 지정하면 사용할 수 있습니다." :
                TranslationChoice switch
                {
                    TranslationMode.Anis when Source != "ja" => "ANIS GeTrans는 일본어 원문만 한국어로 번역합니다.",
                    TranslationMode.Context or TranslationMode.Anis or TranslationMode.Hy7 =>
                        Context.SelectedIndex == 0 ? "각 대사를 독립적으로 번역합니다." :
                        "가까운 앞뒤 원문을 함께 읽고 현재 대사만 번역합니다. 3초 이상 떨어지면 문맥을 끊습니다.",
                    TranslationMode.Independent => "대사마다 독립적으로 번역합니다. 장면 전환이 잦을 때 유용합니다.",
                    _ => "두 자막에 걸친 문장을 함께 읽고 원래 자막 시각을 유지합니다."
                };
            string missing = Missing();
            status.Foreground = Paint(missing == "" ? Soft : Amber);
            status.Text = missing != "" ? NeedsLink(missing)
                ? $"자막 모델 관리에서 {missing} 파일을 연결하세요."
                : $"자막 모델 관리에서 {missing} 모델을 받아 주세요." :
                isBatch ? "한 편씩 이 PC에서 처리합니다.\n진행 중에도 영상을 볼 수 있습니다." :
                "이 PC에서만 처리합니다.\n기존 자막을 유지하고 새 자막으로 저장합니다.";
        }
        foreach (var selector in new[] { Scope, Language, Recognition, Translation, Context })
            selector.SelectionChanged += (_, _) => Refresh();
        Korean.Click += (_, _) => Refresh();
        Refresh();
        Window.Option("취소");
        Window.Option(isBatch ? append ? "작업 목록에 추가" : "일괄 시작" : "시작", () =>
        {
            if (TranslateOnly && Source is not ("ja" or "en" or "zh"))
            {
                Window.Warn("번역할 자막의 원본 언어를 지정해 주세요.");
                return;
            }
            if (Translate && !CaptionModels.Supports(TranslationChoice, Source))
            {
                Window.Warn("ANIS GeTrans는 일본어 원문을 선택해 주세요. 다른 언어에는 Tri 또는 Hy-MT3를 사용하세요.");
                return;
            }
            if (Plan() is { } passes && !passes.Valid(TranslationChoice, Source, Translate, TranslateOnly))
            {
                Window.Warn("각 단계에는 서로 다른 모델을 골라 주세요. 검수 항목을 하나 이상 선택하고 ANIS에는 일본어를 지정하세요.");
                return;
            }
            if (Missing() is { Length: > 0 } name)
            {
                Window.Warn(NeedsLink(name)
                    ? $"자막 모델 관리에서 {name} 파일을 연결해 주세요." : $"{name} 모델을 받거나 다른 방식을 선택해 주세요.");
                return;
            }
            prefs.Lang = Source;
            prefs.Cpu = Cpu.IsChecked == true;
            if (Korean.IsEnabled) prefs.TranslateKorean = Korean.IsChecked == true;
            prefs.Vad = Detect.IsChecked == true;
            if (!TranslateOnly) prefs.Recognition = RecognitionChoice;
            if (Translate)
            {
                prefs.Translation = TranslationChoice;
                if (CaptionModels.Surround(TranslationChoice)) prefs.ContextRadius = Context.SelectedIndex;
            }
            Window.Finish();
        }, true);
    }

    internal BatchOptions Batch() => new(Source, Cpu.IsChecked == true, Detect.IsChecked == true, Audio.SelectedIndex - 1,
        RecognitionChoice, TranslationChoice, Translate, TranslateOnly, Skip.IsChecked == true, Context.SelectedIndex, Plan());

    internal SpeechJob Job(string file, double position, IEnumerable<Cue> cues) =>
        new(file, Source, Cpu.IsChecked == true, Scope.SelectedIndex == 1 ? position : 0, Scope.SelectedIndex == 1 ? 60 : 0,
            Detect.IsChecked == true, TranslateOnly ? cues.ToArray() : null, Math.Max(0, Audio.SelectedIndex),
            RecognitionChoice, TranslationChoice, Context.SelectedIndex) { Plan = Plan() };
}

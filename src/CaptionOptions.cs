using System.Windows;
using System.Windows.Controls;
using static MoaPlay.Ui;

namespace MoaPlay;

internal sealed class CaptionOptions
{
    internal readonly Sheet Window;
    internal readonly ComboBox Language, Scope, Audio, Recognition, Translation;
    internal readonly CheckBox Korean, Detect, Cpu;
    internal bool TranslateOnly => Scope.SelectedIndex == 2;
    internal bool Translate => TranslateOnly || (Source is "ja" or "en" or "zh" && Korean.IsChecked == true);
    RecognitionMode RecognitionChoice => (RecognitionMode)Recognition.SelectedIndex;
    TranslationMode TranslationChoice => (TranslationMode)Translation.SelectedIndex;
    string Source => Speech.Languages[Language.SelectedIndex];

    internal CaptionOptions(Window owner, Preferences prefs, bool hasCues, string[] audio, int selected)
    {
        Window = new Sheet(owner, "자동 자막 만들기", 538);
        var body = Window.Body;
        Scope = Combo(hasCues ? ["영상 전체 음성 인식", "현재 위치부터 1분만 시험", "현재 자막을 한국어로 번역"] :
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
        Translation = Combo(["이어진 문장 함께 번역  ·  Tri", "앞 대사 참고  ·  Hy-MT3", "한 줄씩 따로 번역  ·  Tri"],
            prefs.Translation is TranslationMode.Context or TranslationMode.Independent ? (int)prefs.Translation : 0);
        if (!CaptionModels.Tri.Installed && CaptionModels.Hy.Installed) Translation.SelectedIndex = 1;
        Korean = body.Put(Check("한국어로 번역하고 원문도 보관",
            prefs.TranslateKorean && CaptionModels.Translator(TranslationChoice).Installed).Space(0, 18));
        var chooseTranslation = body.Put(Field("한국어 번역", Translation).Space(0, 13));
        var translationHelp = body.Put(Txt("", 13, Soft, false, true).Space(0, 7));
        var technical = body.Put(GridOf("* a").Space(0, 18));
        Detect = technical.Put(Check("말소리 구간만 인식", prefs.Vad));
        Cpu = technical.Put(Check("CPU만 사용", prefs.Cpu), 1);
        body.Put(Rule().Space(0, 17, 0, 14));
        var bottom = body.Put(GridOf("* a"));
        var status = bottom.Put(Txt("", 13, Soft, false, true).Space(0, 0, 12));
        status.LineHeight = 20;
        bottom.Put(ActionBtn("download", "자막 모델 관리", () =>
        {
            CaptionModelDialog.Show(Window);
            Refresh();
        }, "active", 35), 1);

        string Missing()
        {
            if (!TranslateOnly && RecognitionChoice == RecognitionMode.Large && !CaptionModels.Large.Installed)
                return "Whisper large-v3";
            if (Translate && CaptionModels.Translator(TranslationChoice) is { Installed: false } model)
                return model.Name;
            return "";
        }
        void Refresh()
        {
            Window.Warn("");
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
            translationHelp.ShowIf(Translate || !supported);
            translationHelp.Text = !supported ? "한국어 번역은 일본어, 영어, 중국어를 지정하면 사용할 수 있습니다." :
                TranslationChoice switch
                {
                    TranslationMode.Context => "바로 앞 대사를 참고해 말투와 문맥을 살립니다.",
                    TranslationMode.Independent => "대사마다 독립적으로 번역합니다. 장면 전환이 잦을 때 유용합니다.",
                    _ => "두 자막에 걸친 문장을 함께 읽고 원래 자막 시각을 유지합니다."
                };
            string missing = Missing();
            status.Foreground = Paint(missing == "" ? Soft : Amber);
            status.Text = missing != "" ? $"자막 모델 관리에서 {missing} 모델을 받아 주세요." :
                "이 PC에서만 처리합니다.\n기존 자막을 유지하고 새 자막으로 저장합니다.";
        }
        foreach (var selector in new[] { Scope, Language, Recognition, Translation })
            selector.SelectionChanged += (_, _) => Refresh();
        Korean.Click += (_, _) => Refresh();
        Refresh();
        Window.Option("취소");
        Window.Option("시작", () =>
        {
            if (TranslateOnly && Source is not ("ja" or "en" or "zh"))
            {
                Window.Warn("번역할 자막의 원본 언어를 지정해 주세요.");
                return;
            }
            if (Missing() is { Length: > 0 } name)
            {
                Window.Warn($"{name} 모델을 받거나 다른 방식을 선택해 주세요.");
                return;
            }
            prefs.Lang = Source;
            prefs.Cpu = Cpu.IsChecked == true;
            if (Korean.IsEnabled) prefs.TranslateKorean = Korean.IsChecked == true;
            prefs.Vad = Detect.IsChecked == true;
            if (!TranslateOnly) prefs.Recognition = RecognitionChoice;
            if (Translate) prefs.Translation = TranslationChoice;
            Window.Finish();
        }, true);
    }

    internal SpeechJob Job(string file, double position, IEnumerable<Cue> cues) =>
        new(file, Source, Cpu.IsChecked == true, Scope.SelectedIndex == 1 ? position : 0, Scope.SelectedIndex == 1 ? 60 : 0,
            Detect.IsChecked == true, TranslateOnly ? cues.ToArray() : null, Math.Max(0, Audio.SelectedIndex),
            RecognitionChoice, TranslationChoice);
}

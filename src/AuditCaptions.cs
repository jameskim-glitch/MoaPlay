#if AUDIT
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Text.Json;
using static MoaPlay.CaptionTranslation;

namespace MoaPlay;

public static partial class UiAudit
{
    public static async void CaptionsRun(App app)
    {
        if (!Path.IsPathFullyQualified(outdir) || Directory.Exists(Paths.Root)) { app.Shutdown(1); return; }
        int code = 1;
        try
        {
            Paths.Init();
            Check(JsonSerializer.Deserialize<Preferences>("{}") is
                { Recognition: RecognitionMode.Fast, Translation: TranslationMode.Dialogue }, "legacy caption settings");
            Check(JsonSerializer.Deserialize<SpeechJob>("""{"FilePath":"a","Language":"ja","Cpu":false}""") is
                { Recognition: RecognitionMode.Fast, Translation: TranslationMode.Dialogue }, "old worker request readable");
            TimingChecks();
            await DialogueChecks();
            await ModelChecks();
            await CaptionScreen(app);
            Log("PASS");
            code = 0;
        }
        catch (Exception ex) { Log("FAILED " + ex); }
        finally { app.Shutdown(code); }
    }

    static void TimingChecks()
    {
        var quiet = new float[16000 * 6];
        var hum = Enumerable.Range(0, 32000).Select(i => .01f * (float)Math.Sin(i * Math.PI * 120 / 16000)).ToArray();
        Check(CaptionTiming.Stationary(hum) && CaptionTiming.Stationary(quiet), "skip continuous low hum and exact silence");
        hum[19897] = .4f;
        Check(!CaptionTiming.Stationary(hum), "a distinct sound prevents noise-only classification");
        Check(CaptionTiming.Prepare(quiet, 90).Single() == new SpeechPause(90, 96) && quiet.All(x => x == 0), "silence stays silent");
        Array.Fill(quiet, .002f, 16000, 16000);
        Array.Fill(quiet, -.46f, 64000, 8000);
        quiet[0] = float.NaN;
        var gaps = CaptionTiming.Prepare(quiet, 90);
        Check(quiet[23550] > .01 && quiet[65900] == -.46f && quiet.All(float.IsFinite), "quiet speech gains headroom without clipping loud passages");
        Check(gaps.Any(p => p.Start == 92 && p.End == 94), "pause times include audio offset");
        var source = new Cue(8.22, 11.64, "はい。駅前の本屋で待っています。");
        var reply = CaptionTiming.Divide(source, [new(8.43, 9.1)]).ToList();
        Check(reply.Count == 2 && reply[0].Text == "はい。" && reply[1].Start is > 8.9 and < 9.12, "separate a short answer at a real pause");
        Check(reply[0].End <= reply[1].Start && reply[0].Start == source.Start && reply[1].End == source.End, "no split overlap");
        var question = new Cue(13.8, 17.32, "その傘、借りてもいいですか?もちろんです。");
        Check(CaptionTiming.Divide(question, [new(16.10, 16.74)]).Count() == 2, "a brief reply after the question");
        Check(CaptionTiming.Divide(new(0, .72, "はい。はい。"), []).Count() == 1, "do not create flashes");
        List<Cue> frames = [new(90, 90.12, "네"), new(91, 91.2, "응"), new(91.45, 91.66, "네")];
        CaptionTiming.Finish(frames, 90, 91.75);
        Check(frames[0].End - frames[0].Start > .8 && frames[^1].End <= 91.75 &&
            frames.Zip(frames.Skip(1)).All(p => p.First.End <= p.Second.Start), "short replies borrow unoccupied time inside the clip");
        Check(CaptionTiming.Boundaries("Dr. Lee paid 3.20 at 4. Is that right?").Count() == 1, "do not split decimals or titles");
        string joined = string.Concat(Enumerable.Repeat("👩‍💻가\u0301", 48)) + " 끝";
        var starts = StringInfo.ParseCombiningCharacters(joined);
        var cuts = CaptionTiming.Boundaries(joined).ToArray();
        Check(cuts.Length >= 2 && cuts.All(starts.Contains), "whole grapheme boundaries");
        string words = "Please let me know when you get to the station near your home";
        Check(CaptionTiming.Boundaries(words).All(i => words[i - 1] == ' '), "split at an English word boundary");
        Check(CaptionTiming.Align(11.90, 16, 17, [new(11.85, 13.8)]).Start > 13.65, "do not display the next line during a pause");
    }

    static async Task DialogueChecks()
    {
        var ct = CancellationToken.None;
        Check(Joins("明日の会議は", "午後三時です。", "ja") && !Joins("元気ですか？", "はい。", "ja") &&
            !Joins("そうは", "「そうです」", "ja"), "only unfinished clauses join");
        Check(Adjacent(new(1, 2, "A"), new(2.2, 3, "B"), .9) && !Adjacent(new(1, 2, "A"), new(6, 7, "B"), 3) &&
            !Adjacent(new(1, 3, "A"), new(2, 4, "B"), .9), "no context across a scene gap or overlapping speakers");
        Check(!UseContext("はい。") && !UseContext("No!") && UseContext("どうぞ。"), "keep standalone acknowledgements independent");
        Check(Pair("회의는 ⟦1⟧ 오후입니다.", "会議は", "午後です。", out _, out _) &&
            !Pair("회의는 오후입니다.", "会議は", "午後です。", out _, out _) &&
            !Pair("한 줄 ⟦1⟧ 두 줄 ⟦1⟧ 추가", "行", "行", out _, out _), "require exactly two aligned fragments");
        Check(new[] { "에서 내일로 변경됐어요.", "은 이미 정해졌나요?", "에 새 책방이 있어요." }.All(t =>
            !Pair("회의 시간은 ⟦1⟧ " + t, "会议时间，", "改到明天了。", out _, out _)) &&
            Pair("약속은 ⟦1⟧ 은행 앞입니다.", "約束は", "銀行の前です。", out _, out _),
            "retry detached Korean particles without rejecting words starting with them");
        Check(!Usable("12時30分", "3시입니다.") && !Usable("いいよ。", "いいよ。") &&
            !Usable("いいよ。", "한국어 한 줄입니다. 아까 대사가 또 나옵니다.", "아까 대사가 또 나옵니다.") &&
            !Usable("はい", string.Concat(Enumerable.Repeat("잘못된", 6))) &&
            !Usable("どうぞ", "네, 두 개 주세요.", "커피 두 잔 주세요."), "reject lost numbers, leakage and looping output");
        Check(Usable("１２００円です。", "1,200엔입니다."), "recognize localized number formatting");
        Check(Output("한국어 번역: 반갑습니다.<｜hy_User｜>") == "반갑습니다." &&
            Output("<ko>끝<|im_end|>") == "끝" && !Safe("<|im_start|><｜hy_User｜>").Contains('<'), "strip template markers");
        string longLine = string.Concat(Enumerable.Repeat("오늘은 열차를 타고 바다에 갈 거예요. ", 45)).Trim();
        Check(Pieces(longLine).All(x => x.Length <= 200) && string.Join(" ", Pieces(longLine)) == longLine, "long source chunks keep words");
        Check(Wrap(longLine).Count(c => c == '\n') == 1 && Wrap("짧은 말") == "짧은 말", "two-line Korean wrapping");

        List<(string Input, string Context, bool Retry)> calls = [];
        Task<string> Answer(string s, DialogueContext context, bool retry)
        {
            string prior = context.Before;
            calls.Add((s, prior, retry));
            string reply = s switch
            {
                "明日の会議は ⟦1⟧ 午後です。" => "내일 회의는 ⟦1⟧ 오후입니다.",
                "明日の会議は" => "내일 회의는", "午後です。" => "오후입니다.",
                "窓は？" => "창문은요?", "お茶は？" => "차는요?",
                "どうぞ。" when prior == "窓は？" => "그럼요.",
                "どうぞ。" when prior == "お茶は？" => "드세요.",
                "どうぞ。" => "여기요.",
                "はい。" => "네.", "いいえ。" => "아니요.",
                "もう一度" when prior != "" => "차는요? 한 번만 더요.",
                "もう一度" => "한 번만 더요.",
                _ => ""
            };
            return Task.FromResult(reply);
        }
        Cue[] source = [new(0, 1.8, "明日の会議は"), new(2, 4, "午後です。"), new(5, 6, "♪ 123 ♪")];
        var joined = await Translate.Lines(source, "ja", TranslationMode.Dialogue, Answer, _ => { }, ct);
        Check(calls.Count == 1 && joined.Count == source.Length && joined[0].Text == "내일 회의는" &&
            joined[2] == source[2] && CaptionTasks.SameTimes(source, joined), "paired translation keeps times and non-dialogue");
        calls.Clear();
        var alone = await Translate.Lines(source, "ja", TranslationMode.Catalog, Answer, _ => { }, ct);
        Check(calls.Count == 2 && calls.All(c => c.Context == "" && !c.Input.Contains(Divider)), "catalog never shares dialogue context");
        calls.Clear();
        var retryPair = await Translate.Lines(source, "ja", TranslationMode.Dialogue, (s, p, r) =>
            s.Contains(Divider) ? Task.FromResult("합쳐진 번역 한 줄") : Answer(s, p, r), _ => { }, ct);
        Check(retryPair.SequenceEqual(alone) && calls.Count == 2, "lost divider retries both original cues independently");
        Cue[] chat = [new(0, 1, "窓は？"), new(1, 2, "どうぞ。"), new(3, 4, "お茶は？"), new(4, 5, "どうぞ。"),
            new(11, 12, "どうぞ。"), new(13, 14, "お茶は？"), new(14, 15, "もう一度"), new(16, 17, "はい。"),
            new(19, 21, "- はい。\n- いいえ。"), new(21, 22, "失敗")];
        SpeechStatus? end = null;
        var ko = await Translate.Lines(chat, "ja", TranslationMode.Context, Answer, p => end = p, ct, 1);
        Check(ko[1].Text == "그럼요." && ko[3].Text == "드세요." && ko[4].Text == "여기요.", "repeated replies use the correct preceding utterance");
        Check(ko[6].Text == "한 번만 더요." && ko[7].Text == "네." && ko[8].Text == "- 네.\n- 아니요.", "context retry and speaker preservation");
        Check(ko[9] == chat[9] && end is { Untranslated: 1, Percent: 100 }, "failed translation preserved and reported");
        Check(CaptionTasks.SameTimes(chat, Subs.Parse(Subs.Format(ko))) && !CaptionTasks.SameTimes(chat, ko.Skip(1).ToList()) &&
            !CaptionTasks.SameTimes(chat, ko.Select(c => c with { End = c.End + .01 }).ToArray()), "reject reordered or retimed results");
        try
        {
            await Translate.Lines(chat, "ja", TranslationMode.Context, Answer, _ => { }, new CancellationToken(true));
            Check(false, "cancelled translation ran");
        }
        catch (OperationCanceledException) { Check(true, "cancel before inference"); }
    }

    static async Task CaptionScreen(App app)
    {
        using var db = new Library();
        db.Settings.Preview = db.Settings.AutoCatalog = false;
        var shell = new Shell(db);
        Hide(shell);
        shell.Show();
        Sheet? View(string title) => app.Windows.OfType<Sheet>().FirstOrDefault(w => w.Title == title && w.IsVisible);
        void Schedule(Action action) => app.Dispatcher.BeginInvoke(DispatcherPriority.Background, action);
        static Button Command(Sheet w, string text) => w.Commands.Children.OfType<Button>().Single(b => b.Content?.ToString() == text);
        var prefs = new Preferences { Lang = "ja", Recognition = RecognitionMode.Detailed };
        var options = new CaptionOptions(shell, prefs, true, ["영어", "일본어"], 1);
        var view = options.Window;
        Schedule(() => view.ShowForm());
        await Until(() => view.IsVisible && options.Recognition.IsVisible, "open caption choices");
        Check(options.Audio.SelectedIndex == 1 && options.Audio.IsVisible, "selected audio carried through");
        options.Korean.IsChecked = true;
        options.Scope.SelectedIndex = 1;
        var test = options.Job("film", 27.4, []);
        Check(test is { Offset: 27.4, Length: 60, Audio: 1, Recognition: RecognitionMode.Detailed }, "one-minute precision test");
        Snap(view, "caption-options");
        Schedule(() => Press(Children<Button>(view).Single(b => b.ToolTip?.ToString() == "자막 모델 관리")));
        await Until(() => View("자막 모델 관리") != null, "model manager opens from caption options");
        var manager = View("자막 모델 관리")!;
        Check(Children<TextBlock>(manager).Any(t => t.Text.Contains("Hy-MT3")), "optional translation choice visible");
        Snap(manager, "caption-models");
        manager.Close();
        options.Scope.SelectedIndex = 2;
        options.Language.SelectedIndex = 0;
        Press(Command(view, "시작"));
        Check(view.IsVisible && view.Warning.IsVisible && !options.Audio.IsVisible && !options.Recognition.IsVisible, "translation-only requires a source language");
        options.Language.SelectedIndex = 1;
        options.Translation.SelectedIndex = 1;
        if (!CaptionModels.Hy.Installed)
        {
            Press(Command(view, "시작"));
            Check(view.IsVisible && view.Warning.IsVisible, "no hidden download for missing model");
        }
        var job = options.Job("video", 42, [new(1, 2, "はい。")]);
        Check(job is { TranslateLines.Length: 1, Offset: 0, Length: 0, Translation: TranslationMode.Context }, "translation-only job keeps original rows");
        options.Scope.SelectedIndex = 0;
        options.Korean.IsChecked = false;
        options.Recognition.SelectedIndex = 1;
        Press(Command(view, "시작"));
        await Until(() => !view.IsVisible, "accept without optional downloads");
        Check(!options.Translate && prefs.Recognition == RecognitionMode.Detailed && !prefs.TranslateKorean, "caption settings retained");
        Schedule(shell.Settings);
        await Until(() => View("설정 및 백업") != null, "settings accessible");
        var settings = View("설정 및 백업")!;
        Check(Children<Button>(settings).Any(b => b.ToolTip?.ToString() == "자막 모델 관리"), "manager also available in settings");
        settings.Close();
        shell.Close();
    }
}
#endif

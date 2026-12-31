using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using static MoaPlay.Ui;

namespace MoaPlay;

internal sealed partial class TranslationCompare : FrameWindow
{
    static readonly int[] Counts = [1, 5, 10, 20, 50, 100];
    static readonly string[] Languages = ["ja", "en", "zh"];
    internal static Cue[] Example() =>
    [
        new(0, 2.1, "明日、駅で会える？"),
        new(2.3, 4.1, "うん、何時にする？"),
        new(4.3, 6.4, "朝の9時はどう？"),
        new(6.6, 7.9, "いいよ。"),
        new(8.2, 11, "じゃあ、改札の前で待ってるね。")
    ];
    internal static void Sample(Window owner, Library db) =>
        new TranslationCompare(owner, db, Example(), 0, "일본어 예문", true).ShowForm();

    readonly Library db;
    internal readonly ReviewDraft? Draft;
    readonly Cue[] original;
    readonly StackPanel controls = Col(), rows = Col();
    readonly Border header = Box(null, Surface, 0);
    readonly ScrollViewer scroll;
    readonly TextBlock status = Txt("", 13, Soft, false, true);
    readonly TextBlock summary = Txt("", 13, Soft, true);
    readonly Button compare, cancel, copy, save;
    readonly ProgressBar bar;
    internal readonly TextBox First;
    internal readonly ComboBox Count, InputLanguage, Context;
    internal readonly CheckBox Cpu;
    internal readonly Dictionary<TranslationMode, CheckBox> Choices = [];
    internal readonly Dictionary<TranslationMode, List<Cue>> Results = [];
    internal Func<SpeechJob, IProgress<SpeechStatus>, CancellationToken, Task<List<Cue>>> RunSpeech = Speech.Run;
    CancellationTokenSource? active;
    bool closing, saved;
    int[] scope = [];
    string Source => Languages[Math.Max(0, InputLanguage.SelectedIndex)];
    internal bool Busy => active != null;
    internal TranslationCompare(Window owner, Library db, Cue[] original, int start, string title, bool example = false,
        ReviewDraft? draft = null, bool review = false, bool focus = false, CaptionReport? report = null) : base(review ? "번역 검수" : "번역 비교")
    {
        this.db = db;
        Draft = draft;
        if (draft != null)
        {
            draft.Profile = db.Profile();
            draft.SetTerms(db.TermsFor(db.FindMovie(draft.MovieKey)));
        }
        this.original = original;
        Owner = owner;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Width = Math.Min(draft == null ? 1190 : 1290, SystemParameters.WorkArea.Width - 32);
        Height = Math.Min(draft == null ? 772 : 835, SystemParameters.WorkArea.Height - 40);
        MinWidth = Math.Min(850, Width);
        MinHeight = Math.Min(540, Height);
#if AUDIT
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("MOAPLAY_TEST_ROOT")))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -8400;
            Top = -8000;
            ShowActivated = false;
        }
#endif
        HeaderContent.Put(Head(Title, 15).Space(18));
        Background = Paint(Bg);
        var body = Stage.Put(GridOf("*", "a a * a a").Space(20, 13, 20, 14));
        body.Put(controls);
        var top = controls.Put(GridOf("* a a a a a a"));
        originalTitle = title;
        top.Put(maskedTitle.Space(0, 0, 14));
        top.Put(Txt($"{original.Length:N0}줄", 14, Green, true).Space(0, 0, 16), 1);
        AddReviewTools(top);
        top.Put(Btn("자막 모델 관리", () =>
        {
            CaptionModelDialog.Show(this, true);
            RefreshModels(true);
            Preview();
        }, "active", null, 33), 6);
        var form = controls.Put(GridOf(draft == null ? "* * * 1.24* a" : "1.36* * a a 1.28* a").Space(0, 9));
        InputLanguage = Combo(["일본어", "영어", "중국어"], example ? 0 : Array.IndexOf(Languages, db.Settings.Lang));
        InputLanguage.IsEnabled = !example;
        First = Input((start + 1).ToString(CultureInfo.InvariantCulture));
        First.MaxLength = 8;
        Count = Combo(Counts.Select(n => n + "줄").ToArray(), example ? 1 : 2);
        Context = Combo(CaptionModels.Ranges, db.Settings.ContextRadius);
        Cpu = Check("CPU만 사용", db.Settings.Cpu);
        int col = 0;
        if (draft != null)
        {
            Filter = Combo(FilterLabels(), review ? Suspicious : Range);
            form.Put(Field("검수 범위", Filter).Space(0, 0, 10), col++);
            First.Width = 77;
            Count.Width = 96;
        }
        form.Put(Field("원본 언어", InputLanguage).Space(0, 0, 10), col++);
        startField = form.Put(Field("시작 줄", First).Space(0, 0, 10), col++);
        countField = form.Put(Field("분량", Count).Space(0, 0, 10), col++);
        form.Put(Field("앞뒤 대사  ·  ANIS / Hy-MT3", Context).Space(0, 0, 12), col++);
        form.Put(Cpu.Space(0, 24), col);
        var list = controls.Put(new WrapPanel().Space(0, 13));
        foreach (var mode in CaptionModels.CompareModes)
        {
            var item = list.Put(Check(CaptionModels.Name(mode), false).Space(0, 0, 18, 5));
            Choices.Add(mode, item);
            item.Click += (_, _) => Preview();
        }
        list.Put(blind.Space(0, 0, 14, 5)).Hint("모델을 먼저 고른 뒤 체크하면 순서를 섞고 이름을 가립니다. 해제하면 이름을 확인할 수 있습니다.");
        blind.Click += (_, _) => ToggleBlind();
        if (draft != null)
        {
            list.Put(autoAfter.Space(0, 0, 0, 5));
            BuildReviewBar();
            var extra = controls.Put(GridOf("* a a a a").Space(0, 0, 0, 8));
            extra.Put(progressText);
            extra.Put(Btn("실행 취소", () => Step(false), "chip", null, 29).Hint("Ctrl+Z").Space(0, 0, 5), 1);
            extra.Put(Btn("다시 실행", () => Step(true), "chip", null, 29).Hint("Ctrl+Y").Space(0, 0, 5), 2);
            extra.Put(Btn("다음 의심 대사", NextConcern, "active", null, 29).Space(0, 0, 5), 3);
            extra.Put(Btn("초안 폐기", Discard, "ghost", null, 29), 4);
        }
        else controls.Put(summary.Space(0, 6, 0, 10));
        body.Put(header, 0, 1);
        scroll = body.Put(Scroll(rows), 0, 2);
        scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        scroll.ScrollChanged += (_, _) => header.Margin = new(0, 0, Math.Max(0, scroll.ActualWidth - scroll.ViewportWidth), 0);
        bar = body.Put(new ProgressBar
        {
            Minimum = 0,
            Maximum = 1,
            Height = 3,
            BorderThickness = new(0),
            Foreground = Paint(Green),
            Background = Paint(Line)
        }.Space(0, 10, 0, 10), 0, 3);
        var actions = body.Put(GridOf("* a a a a a"), 0, 4);
        actions.Put(status.Space(0, 0, 8));
        status.MaxHeight = 55;
        copy = actions.Put(Btn("결과 복사", CopyResults).Space(6), 1);
        cancel = actions.Put(Btn("비교 중지", () => active?.Cancel(), "danger").Space(6), 2);
        actions.Put(Btn("닫기", Close).Space(6), 3);
        compare = actions.Put(Btn("비교 시작", async () => await Compare(), "primary").Space(6), 4);
        save = actions.Put(Btn("새 자막 저장 및 적용", SaveReview, "active").Space(6), 5);
        save.ShowIf(draft != null);
        InputLanguage.SelectionChanged += (_, _) => { RefreshModels(false); Preview(); };
        Context.SelectionChanged += (_, _) => Preview();
        Count.SelectionChanged += (_, _) => Preview(true);
        First.TextChanged += (_, _) => Preview(true);
        if (Filter != null) Filter.SelectionChanged += (_, _) => { if (!changingFilter) Preview(true); };
        Cpu.Click += (_, _) => Preview();
        Closing += (_, e) =>
        {
            if (active != null)
            {
                closing = e.Cancel = true;
                active.Cancel();
            }
            else e.Cancel = !CloseReview();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (HasPrompt || e.Handled) return;
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.Z or Key.Y && Draft != null && !First.IsKeyboardFocusWithin)
            { e.Handled = true; Step(e.Key == Key.Y); }
            if (e.Key == Key.Escape) { e.Handled = true; Close(); }
            if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control && save.IsEnabled && Draft != null)
            { e.Handled = true; SaveReview(); }
        };
        RefreshModels(true);
        if (draft != null)
        {
            flaggedTargets.UnionWith(Enumerable.Range(0, original.Length).Where(i => draft.Issues[i] != 0));
            termTargets.UnionWith(Enumerable.Range(0, original.Length).Where(draft.Matched));
            if (review && flaggedTargets.Count == 0 && termTargets.Count > 0) Filter!.SelectedIndex = TermsFilter;
        }
        LoadDraft(start, focus, report, review);
        Preview(!Resumed && report == null);
        tracking = draft != null;
        if (Resumed) SetStatus($"검수 초안을 복원했습니다. 마지막 대사는 {lastLine + 1:N0}번 줄입니다.");
        if (stale)
        {
            SetStatus("자막이 바뀌어 이전 초안을 적용하지 않았습니다. 초안 폐기 후 다시 열면 새로 시작합니다.", true);
            progressText.Text = "이전 초안 보존 중 · 자동 저장 꺼짐";
        }
    }

    void RefreshModels(bool select)
    {
        foreach (var (mode, choice) in Choices)
        {
            bool ready = CaptionModels.Ready(mode, db);
            bool valid = CaptionModels.Supports(mode, Source);
            string reason = !valid ? "일본어 전용" : ready ? "" : CaptionModels.Linked(mode) ? "연결 필요" : "설치 필요";
            choice.Content = CaptionModels.Name(mode) + (reason.Length > 0 ? " · " + reason : "");
            bool enabled = reason.Length == 0;
            if (select || !enabled || !choice.IsEnabled) choice.IsChecked = enabled;
            choice.IsEnabled = enabled;
        }
        if (Draft != null && Filter?.SelectedIndex != Range && (select || !Choices.Values.Any(c => c.IsChecked == true)))
        {
            // Prefer a different installed model, without changing app defaults.
            TranslationMode[] priority = [TranslationMode.Anis, TranslationMode.Hy7, TranslationMode.Context, TranslationMode.Dialogue];
            var options = priority.Where(m => Choices[m].IsEnabled).ToArray();
            var alt = options.FirstOrDefault(m => !Draft.Label.Contains(CaptionModels.Name(m)), options.FirstOrDefault());
            foreach (var (mode, choice) in Choices) choice.IsChecked = choice.IsEnabled && mode == alt;
        }
    }

    void SetStatus(string message, bool error = false)
    {
        message = Mask(message);
        status.Text = message;
        status.ToolTip = message;
        status.Foreground = Paint(error ? Amber : Soft);
    }

    void SaveReview()
    {
        if (Busy || saved || Draft == null || Owner is not Viewer viewer || !HasDecisions && !CanKeepAll) return;
        bool keepAll = !HasDecisions;
        if (keepAll && (unmapped.Count != 0 || pendingRows.Count != 1 || !VisibleRows.Contains(pendingRows.Single())))
        {
            string target = unmapped.Count > 0 ? "줄 번호가 없는 작업을 포함해 이 검수의 미확인 대사를 모두" :
                $"다른 페이지에 있는 줄을 포함해 이 검수의 미확인 {pendingRows.Count:N0}줄을 모두";
            if (!Sheet.Confirm(this, "기존 번역으로 검수 완료", target +
                " 기존 번역으로 승인할까요? 자막 파일은 그대로 유지합니다.", "검수 완료")) return;
        }
        try
        {
            Draft.Save(db, viewer.Movie, (path, stamp) => RecordDecisions(path, stamp, keepAll));
        }
        catch (Exception ex) { SetStatus(ex.Message, true); return; }
        saved = true;
        viewer.ReviewSaved();
        disposedDraft = true;
        Stage.IsEnabled = false;
        // Finish after any nested 'discard changes' prompt has unwound.
        // Closing the same WPF window twice inside OnClosing is not allowed.
        Dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(AcceptForm));
    }

    internal void Use(TranslationMode mode)
    {
        if (Busy || !Results.ContainsKey(mode)) return;
        if (!CaptionModels.Ready(mode, db)) { SetStatus("모델 파일을 확인하고 다시 연결하세요.", true); return; }
        var settings = db.Settings;
        var previous = (settings.Translation, settings.ContextRadius);
        try
        {
            settings.Translation = mode;
            if (CaptionModels.Surround(mode)) settings.ContextRadius = Context.SelectedIndex;
            db.SaveSettings();
            Buttons();
            SetStatus(CaptionModels.Name(mode) + " 모델을 다음 번역의 기본값으로 지정했습니다.");
        }
        catch
        {
            (settings.Translation, settings.ContextRadius) = previous;
            SetStatus("기본 모델 설정을 저장할 수 없습니다.", true);
        }
    }

    internal string Table()
    {
        static string Plain(string s)
        {
            string text = s.ReplaceLineEndings(" ").Replace('\t', ' ').Trim();
            return text.Length > 0 && "=+-@".Contains(text[0]) ? "'" + text : text;
        }
        var lines = new List<string>();
        var headers = new List<string> { "줄", "시작", "종료", "원문" };
        if (Draft != null) headers.AddRange(["확인 이유", "기존 번역", "최종 번역"]);
        var modes = columns.Where(p => scope.Any(p.Value.Values.ContainsKey)).Select(p => p.Key).ToArray();
        headers.AddRange(modes.Select(VisibleName));
        lines.Add(string.Join('\t', headers));
        foreach (int i in scope)
        {
            var cue = original[i];
            var fields = new List<string> { (i + 1).ToString(), cue.StartLabel, cue.EndLabel, Plain(cue.Text) };
            if (Draft != null) fields.AddRange([SubtitleChecks.Describe(Draft.Issues[i]), Plain(Draft.Current[i].Text), Plain(Draft.Final(i))]);
            fields.AddRange(modes.Select(m => Plain(columns[m].Values.GetValueOrDefault(i)?.Text ?? "")));
            lines.Add(string.Join('\t', fields));
        }
        return string.Join(Environment.NewLine, lines);
    }

    void CopyResults()
    {
        try
        {
            Clipboard.SetText(Table());
            SetStatus("시각, 원문과 완료된 번역을 표로 복사했습니다.");
        }
        catch { SetStatus("클립보드에 복사하지 못했습니다. 다시 시도하세요.", true); }
    }
}

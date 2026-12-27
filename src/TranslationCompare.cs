using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using static MoaPlay.Ui;

namespace MoaPlay;

// Read-only snapshot. No path, subtitle or model choice is written by a run.
// Changing the default is a separate, explicit action after a successful run.
internal sealed class TranslationCompare : FrameWindow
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
    readonly Cue[] original;
    readonly StackPanel controls = Col(), rows = Col();
    readonly Border header = Box(null, Surface, 0);
    readonly ScrollViewer scroll;
    readonly TextBlock status = Txt("", 13, Soft, false, true);
    readonly TextBlock summary = Txt("", 13, Soft, true);
    readonly Button compare, cancel, copy;
    readonly ProgressBar bar;
    internal readonly TextBox First;
    internal readonly ComboBox Count, InputLanguage, Context;
    internal readonly CheckBox Cpu;
    internal readonly Dictionary<TranslationMode, CheckBox> Choices = [];
    readonly Dictionary<TranslationMode, (TextBlock Info, Button Select, List<TextBlock> Cells)> columns = [];
    internal readonly Dictionary<TranslationMode, List<Cue>> Results = [];
    internal Func<SpeechJob, IProgress<SpeechStatus>, CancellationToken, Task<List<Cue>>> RunSpeech = Speech.Run;
    CancellationTokenSource? active;
    bool closing;
    int offset;
    Cue[] sample = [];
    string Source => Languages[Math.Max(0, InputLanguage.SelectedIndex)];
    internal bool Busy => active != null;

    internal TranslationCompare(Window owner, Library db, Cue[] original, int start, string title, bool example = false)
        : base("번역 비교")
    {
        this.db = db;
        this.original = original;
        Owner = owner;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Width = Math.Min(1190, SystemParameters.WorkArea.Width - 32);
        Height = Math.Min(772, SystemParameters.WorkArea.Height - 40);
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
        HeaderContent.Put(Head("번역 비교", 15).Space(18));
        Background = Paint(Bg);
        var body = Stage.Put(GridOf("*", "a a * a a").Space(22, 17, 22, 16));
        body.Put(controls);
        var top = controls.Put(GridOf("* a"));
        top.Put(Row(Head(title, 19), Txt($"{original.Length:N0}줄", 14, Green, true).Space(10)));
        top.Put(Btn("자막 모델 관리", () =>
        {
            CaptionModelDialog.Show(this, true);
            RefreshModels(true);
            Preview();
        }, "active", null, 33), 1);
        var form = controls.Put(GridOf("* * * 1.24* a").Space(0, 9));
        InputLanguage = Combo(["일본어", "영어", "중국어"], example ? 0 : Array.IndexOf(Languages, db.Settings.Lang));
        InputLanguage.IsEnabled = !example;
        First = Input((start + 1).ToString(CultureInfo.InvariantCulture));
        First.MaxLength = 8;
        Count = Combo(Counts.Select(n => n + "줄").ToArray(), example ? 1 : 2);
        Context = Combo(CaptionModels.Ranges, db.Settings.ContextRadius);
        Cpu = Check("CPU만 사용", db.Settings.Cpu);
        form.Put(Field("원본 언어", InputLanguage).Space(0, 0, 12));
        form.Put(Field("시작 줄 번호", First).Space(0, 0, 12), 1);
        form.Put(Field("비교할 분량", Count).Space(0, 0, 12), 2);
        form.Put(Field("앞뒤 대사  ·  ANIS / Hy-MT3", Context).Space(0, 0, 14), 3);
        form.Put(Cpu.Space(0, 24, 0, 0), 4);
        var list = controls.Put(new WrapPanel().Space(0, 16));
        foreach (var mode in CaptionModels.CompareModes)
        {
            var item = list.Put(Check(CaptionModels.Name(mode), false).Space(0, 0, 21, 5));
            Choices.Add(mode, item);
            item.Click += (_, _) => Preview();
        }
        controls.Put(summary.Space(0, 7, 0, 11));
        body.Put(header, 0, 1);
        scroll = body.Put(Scroll(rows), 0, 2);
        scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        scroll.ScrollChanged += (_, _) => header.Margin = new(0, 0, Math.Max(0, scroll.ActualWidth - scroll.ViewportWidth), 0);
        bar = body.Put(new ProgressBar { Minimum = 0, Maximum = 1, Height = 3, BorderThickness = new(0),
            Foreground = Paint(Green), Background = Paint(Line) }.Space(0, 12, 0, 13), 0, 3);
        var actions = body.Put(GridOf("* a a a a"), 0, 4);
        actions.Put(status.Space(0, 0, 10));
        copy = actions.Put(Btn("결과 복사", CopyResults).Space(8), 1);
        cancel = actions.Put(Btn("비교 중지", () => active?.Cancel(), "danger").Space(8), 2);
        actions.Put(Btn("닫기", Close).Space(8), 3);
        compare = actions.Put(Btn("비교 시작", async () => await Compare(), "primary", 113).Space(8), 4);
        InputLanguage.SelectionChanged += (_, _) => { RefreshModels(false); Preview(); };
        foreach (var choice in new[] { Count, Context }) choice.SelectionChanged += (_, _) => Preview();
        First.TextChanged += (_, _) => Preview();
        Cpu.Click += (_, _) => Preview();
        Closing += (_, e) =>
        {
            if (active == null) return;
            closing = e.Cancel = true;
            active.Cancel();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !HasPrompt && !e.Handled) { e.Handled = true; Close(); }
        };
        RefreshModels(true);
        Preview();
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
    }

    void SetStatus(string message, bool error = false)
    {
        status.Text = message;
        status.Foreground = Paint(error ? Amber : Soft);
    }

    void Buttons()
    {
        controls.IsEnabled = !Busy;
        cancel.ShowIf(Busy);
        compare.ShowIf(!Busy);
        copy.ShowIf(!Busy && Results.Count > 0);
        compare.IsEnabled = sample.Length > 0 && columns.Count > 0;
        foreach (var (mode, column) in columns)
        {
            column.Select.ShowIf(!Busy && Results.ContainsKey(mode));
            bool current = mode == db.Settings.Translation && (!CaptionModels.Surround(mode) ||
                db.Settings.ContextRadius == Context.SelectedIndex);
            column.Select.Content = current ? "기본 모델 ✓" : "기본으로 지정";
            column.Select.IsEnabled = !current;
        }
    }

    void Preview()
    {
        if (Busy) return;
        Results.Clear();
        columns.Clear();
        rows.Children.Clear();
        header.Child = null;
        scroll.ScrollToTop();
        bar.Value = 0;
        summary.Text = "";
        sample = [];
        if (!int.TryParse(First.Text.Trim(), out int number) || number < 1 || number > original.Length)
        {
            SetStatus($"시작 줄은 1부터 {original.Length:N0}까지 입력하세요.", true);
            Buttons();
            return;
        }
        offset = number - 1;
        sample = original.Skip(offset).Take(Counts[Math.Max(0, Count.SelectedIndex)]).ToArray();
        var modes = Choices.Where(p => p.Value.IsChecked == true && p.Value.IsEnabled).Select(p => p.Key).ToArray();
        summary.Text = $"{number:N0}–{offset + sample.Length:N0}줄   ·   {sample[0].StartLabel}  →  {sample[^1].EndLabel}     /     모델 {modes.Length}개";
        if (modes.Length == 0) SetStatus("비교할 모델을 선택하세요. 자막 모델 관리에서 파일을 연결할 수 있습니다.", true);
        else SetStatus("한 번에 한 모델씩 이 PC에서 번역합니다. 비교해도 기존 자막은 그대로 유지됩니다.");
        string grid = "1.16* " + string.Join(" ", modes.Select(_ => "*"));
        var headings = GridOf(grid);
        header.Child = headings;
        headings.Put(Col(Txt("원문", 14, White, true), Txt("시작 시각 · 대사", 12.5, Soft).Space(0, 5)).Space(12, 12, 10, 12));
        int i = 1;
        foreach (var mode in modes)
        {
            var top = headings.Put(Col().Space(9, 12, 8, 12), i++);
            top.Put(Txt(CaptionModels.Name(mode), 14, Green, true).Hint(CaptionModels.Name(mode)));
            var info = top.Put(Txt(mode == TranslationMode.Dialogue ? "이어진 문장" : CaptionModels.Ranges[Context.SelectedIndex], 12.5, Soft).Space(0, 5));
            var select = top.Put(Btn("", () => Use(mode), "active", null, 29).Space(0, 8));
            select.HorizontalAlignment = HorizontalAlignment.Left;
            columns.Add(mode, (info, select, []));
        }
        int n = 0;
        foreach (var cue in sample)
        {
            var row = GridOf(grid);
            row.MinHeight = 69;
            rows.Put(Box(row, n % 2 == 0 ? Card : Bar, 0));
            var source = row.Put(Col().Space(12, 11, 10, 12));
            source.Put(Txt($"{number + n:N0}    {cue.StartLabel}", 12, Dim, true).Hint(cue.Range));
            source.Put(Txt(cue.Text, 14, White, false, true).Space(0, 5)).LineHeight = 21;
            int c = 1;
            foreach (var mode in modes)
            {
                var cell = row.Put(Txt("—", 14, Dim, false, true).Space(9, 12, 11, 12), c++);
                cell.LineHeight = 21;
                columns[mode].Cells.Add(cell);
            }
            n++;
        }
        Buttons();
    }

    internal async Task Compare()
    {
        if (Busy) return;
        Preview();
        if (sample.Length == 0 || columns.Count == 0) return;
        using var operation = new CancellationTokenSource();
        active = operation;
        Buttons();
        var ct = operation.Token;
        var input = sample;
        int index = 0;
        try
        {
            int radius = Context.SelectedIndex;
            foreach (var (mode, column) in columns)
            {
                ct.ThrowIfCancellationRequested();
                int slot = index++;
                string name = CaptionModels.Name(mode);
                string prefix = $"{index}/{columns.Count}   ·   {name}";
                var clock = Stopwatch.StartNew();
                var progress = new Progress<SpeechStatus>(p =>
                {
                    if (active != operation || ct.IsCancellationRequested || slot != index - 1) return;
                    bar.Value = (slot + Math.Clamp(p.Percent / 100d, 0, 1)) / columns.Count;
                    SetStatus(prefix + "   ·   " + p.Message);
                });
                column.Info.Text = "번역 중…";
                SetStatus(prefix + "   ·   준비 중");
                try
                {
                    var job = new SpeechJob("", Source, Cpu.IsChecked == true, TranslateLines: input,
                        Translation: mode, ContextRadius: radius, LinkedFile: db.ResolveTranslation(mode),
                        Leading: original.Skip(Math.Max(0, offset - radius)).Take(Math.Min(offset, radius)).ToArray(),
                        Trailing: original.Skip(offset + input.Length).Take(radius).ToArray());
                    var output = await Task.Run(() => RunSpeech(job, progress, ct), ct);
                    ct.ThrowIfCancellationRequested();
                    if (!CaptionTasks.SameTimes(input, output))
                        throw new InvalidDataException("자막 줄 수나 표시 시각이 달라 결과를 제외했습니다.");
                    Results[mode] = output;
                    int kept = 0;
                    for (int i = 0; i < input.Length; i++)
                    {
                        bool unchanged = CaptionTranslation.Needs(input[i].Text) &&
                            CaptionTranslation.Clean(output[i].Text) == CaptionTranslation.Clean(input[i].Text);
                        if (unchanged) kept++;
                        var cell = column.Cells[i];
                        cell.Text = output[i].Text;
                        cell.Foreground = Paint(unchanged ? Amber : White);
                        cell.ToolTip = unchanged ? "번역되지 않아 원문을 표시합니다." : null;
                    }
                    column.Info.Text = $"{clock.Elapsed.TotalSeconds:0.0}초" + (kept > 0 ? $" · 원문 {kept}줄" : " · 완료");
                    if (kept > 0) column.Info.Foreground = Paint(Amber);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    column.Info.Text = "번역 실패";
                    column.Info.Foreground = Paint(Amber);
                    column.Cells[0].Text = ex is InvalidDataException or IOException ? ex.Message :
                        "모델 파일이나 메모리를 확인하고 다시 시도하세요.";
                    column.Cells[0].Foreground = Paint(Amber);
                }
                bar.Value = (slot + 1d) / columns.Count;
            }
            int failures = columns.Count - Results.Count;
            SetStatus(failures == 0 ? "비교 완료   ·   기본으로 지정하면 다음 자동 자막과 일괄 번역에 적용됩니다." :
                $"모델 {Results.Count}개 완료, {failures}개 실패   ·   각 열의 안내를 확인하세요.", failures > 0);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            foreach (var (key, column) in columns)
                if (!Results.ContainsKey(key) && column.Info.Text != "번역 실패") column.Info.Text = "중지됨";
            SetStatus("비교를 중지했습니다. 완료된 결과는 이 창에 남습니다.");
        }
        finally
        {
            active = null;
            Buttons();
            if (closing) Close();
        }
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
        var lines = new List<string> { "줄\t시작\t종료\t원문\t" + string.Join('\t', Results.Keys.Select(CaptionModels.Name)) };
        for (int i = 0; i < sample.Length; i++)
        {
            var cue = sample[i];
            lines.Add($"{offset + i + 1}\t{cue.StartLabel}\t{cue.EndLabel}\t{Plain(cue.Text)}\t" +
                string.Join('\t', Results.Values.Select(r => Plain(r[i].Text))));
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

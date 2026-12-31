using System.Diagnostics;
using System.Windows.Controls;
using static MoaPlay.Ui;

namespace MoaPlay;

internal sealed partial class TranslationCompare
{
    // Persisted for this immutable review pair and exact model settings.
    // Tri can join two adjacent cues in the uninterrupted sample preview only.
    readonly record struct RunKey(TranslationMode Mode, string Language, bool Cpu, int Radius, string Model,
        int GroupStart, int GroupLength);
    readonly Dictionary<RunKey, RunData> cache = [];
    sealed class RunData
    {
        internal readonly Dictionary<int, Cue> Values = [];
        internal double Seconds;
        internal int Lines;
    }
    sealed class Column(RunData data)
    {
        internal readonly RunData Run = data;
        internal Dictionary<int, Cue> Values => Run.Values;
        internal TextBlock Info = null!;
        internal Button Select = null!;
        internal string? Error;
    }
    readonly Dictionary<TranslationMode, Column> columns = [];

    Column LoadColumn(TranslationMode mode)
    {
        var style = Draft?.Profile?.Style ?? db.Profile().Style;
        string link = ReviewIdentity.Model(db, mode, style);
        bool grouped = Draft == null && mode == TranslationMode.Dialogue;
        var key = new RunKey(mode, Source, Cpu.IsChecked == true, CaptionModels.Surround(mode) ? Context.SelectedIndex : 0,
            link, grouped && scope.Length > 0 ? scope[0] : 0, grouped ? scope.Length : 0);
        if (!cache.TryGetValue(key, out var values)) cache.Add(key, values = new());
        return new Column(values);
    }

    void Summarize(TranslationMode mode, Column column)
    {
        var values = scope.Where(column.Values.ContainsKey).Select(i => column.Values[i]).ToList();
        if (values.Count == scope.Length && values.Count > 0) Results[mode] = values;
        int kept = scope.Count(i => column.Values.TryGetValue(i, out var cue) && IsOriginal(i, cue));
        string description = mode == TranslationMode.Dialogue
            ? (Draft != null ? "한 줄씩 번역" : "이어진 문장") : CaptionModels.Ranges[Context.SelectedIndex];
        var run = column.Run;
        string rate = run.Seconds >= .25 ? CaptionPace.Rate(run.Lines, run.Seconds) : "";
        if (values.Count > 0)
            description = $"{values.Count:N0}줄 · " + (rate == "" ? "완료" :
                run.Lines == values.Count ? $"{run.Seconds:0.0}초 · {rate}" : rate);
        if (kept > 0) description += $" · 원문 {kept:N0}줄";
        column.Info.Text = column.Error != null ? "실패 · 다시 시도" : Blind ? $"{values.Count:N0}줄" : description;
        column.Info.ToolTip = Blind ? column.Info.Text : column.Error ?? (rate == "" ? description :
            $"같은 설정으로 번역한 누적 {run.Lines:N0}줄   ·   {run.Seconds:0.0}초   ·   {rate}");
        column.Info.Foreground = Paint(kept > 0 || column.Error != null ? Amber : Soft);
    }

    bool IsOriginal(int i, Cue cue) => CaptionTranslation.Needs(original[i].Text) &&
        (CaptionTranslation.Clean(cue.Text) == CaptionTranslation.Clean(original[i].Text) ||
        !cue.Text.Any(CaptionTranslation.Hangul));

    SpeechJob BuildJob(TranslationMode mode, int[] indices, Cue[] input)
    {
        int radius = Context.SelectedIndex;
        bool sparse = Draft != null || indices[^1] - indices[0] + 1 != indices.Length;
        int begin = Math.Max(0, indices[0] - radius);
        return new("", Source, Cpu.IsChecked == true, TranslateLines: input, Translation: mode,
            ContextRadius: radius, LinkedFile: db.ResolveTranslation(mode),
            Leading: sparse ? null : original[begin..indices[0]],
            Trailing: sparse ? null : original.Skip(indices[^1] + 1).Take(radius).ToArray(),
            SelectedContext: !sparse ? null : indices.Select(i => CaptionModels.Surround(mode)
                ? CaptionTranslation.Surrounding(original, i, radius) : DialogueContext.Empty).ToArray()) { Style = Draft?.Profile?.Style ?? db.Profile().Style };
    }

    internal async Task Compare()
    {
        if (Busy) return;
        Preview();
        if (scope.Length == 0 || columns.Count == 0) return;
        var selected = Draft == null ? scope : scope.Where(Targets.Contains).ToArray();
        if (selected.Length == 0) { SetStatus("다시 번역할 줄을 체크해 주세요."); return; }
        var pending = columns.Select(c => (Mode: c.Key, Column: c.Value,
            Indices: selected.Where(i => !c.Value.Values.TryGetValue(i, out var prior) || IsOriginal(i, prior)).ToArray()))
            .Where(p => p.Indices.Length > 0).ToArray();
        if (pending.Length == 0)
        {
            if (Draft != null && autoAfter.IsChecked == true) { await AutoReview(false); return; }
            SetStatus("선택한 줄의 비교 결과가 모두 있습니다. 다른 모델을 추가하거나 번역을 고르세요.");
            return;
        }
        using var operation = new CancellationTokenSource();
        active = operation;
        Buttons();
        var ct = operation.Token;
        int index = 0, failures = 0;
        try
        {
            foreach (var (mode, column, indices) in pending)
            {
                ct.ThrowIfCancellationRequested();
                int slot = index++;
                string prefix = $"{index}/{pending.Length}  ·  {VisibleName(mode)}  ·  {indices.Length:N0}줄";
                var clock = Stopwatch.StartNew();
                var progress = new Progress<SpeechStatus>(p =>
                {
                    if (active != operation || ct.IsCancellationRequested || slot != index - 1 || column.Error != null) return;
                    bar.Value = (slot + Math.Clamp(p.Percent / 100d, 0, 1)) / pending.Length;
                    SetStatus(prefix + "  ·  " + (Blind ? p.Percent + "%" : p.Message));
                });
                column.Info.Text = "번역 중…";
                SetStatus(prefix + "  ·  준비 중");
                try
                {
                    var input = indices.Select(i => original[i]).ToArray();
                    var job = BuildJob(mode, indices, input);
                    var output = await Task.Run(() => RunSpeech(job, progress, ct), ct);
                    ct.ThrowIfCancellationRequested();
                    if (!CaptionTasks.SameTimes(input, output) || output.Any(c => string.IsNullOrWhiteSpace(c.Text)))
                        throw new InvalidDataException("대사가 비어 있거나 시각이 달라 이번 결과를 제외했습니다.");
                    for (int i = 0; i < indices.Length; i++)
                    {
                        column.Values[indices[i]] = output[i];
                        Draft?.Observe(indices[i], output[i].Text);
                    }
                    column.Run.Lines += indices.Length;
                    column.Run.Seconds += clock.Elapsed.TotalSeconds;
                    if (SaveDraft()) StoreRun(column.Run);
                    Summarize(mode, column);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    failures++;
                    column.Error = ex is InvalidDataException or IOException ? ex.Message :
                        "모델 파일이나 메모리를 확인하고 다시 시도하세요.";
                    Summarize(mode, column);
                }
                bar.Value = (slot + 1d) / pending.Length;
                RenderRows();
            }
            string done = Draft == null ? "비교 완료  ·  기본으로 지정하면 다음 자동 자막과 일괄 번역에 적용됩니다." :
                $"비교 완료  ·  {selected.Length:N0}줄 중 바꾸고 싶은 번역을 클릭하세요.";
            SetStatus(failures == 0 ? done : $"모델 {failures}개 실패  ·  " +
                columns.Values.First(c => c.Error != null).Error, failures > 0);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            foreach (var item in pending)
                if (item.Column.Info.Text == "번역 중…") item.Column.Info.Text = "중지됨";
            SetStatus("비교를 중지했습니다. 완료된 결과와 선택은 이 창에 남습니다.");
        }
        finally
        {
            active = null;
            UpdateFilterLabels();
            Buttons();
            if (closing) { closing = false; Close(); }
        }
        if (!ct.IsCancellationRequested && failures == 0 && Draft != null && autoAfter.IsChecked == true && IsVisible)
            await AutoReview(false);
    }
}

using System.Windows.Controls;
using static MoaPlay.Ui;

namespace MoaPlay;

internal sealed partial class TranslationCompare
{
    internal static int TermsFilter => FirstReason + SubtitleChecks.Reasons.Length;
    internal static int AutoFilter => TermsFilter + 1;
    readonly HashSet<int> termTargets = [];
    internal readonly CheckBox autoAfter = Check("비교 후 자동 선택", false);
    Button chooseAuto = null!, undoAuto = null!, useTerms = null!;
    TranslationTerms sampleBook = TranslationTerms.Empty;

    void AddReviewTools(Grid top)
    {
        sampleBook = new(db.Settings.TranslationTerms);
        useTerms = top.Put(Btn("사전 적용", async () => await AutoReview(true), "active", null, 33)
            .Hint("체크한 줄에서 바꿀 수 있는 사전 제안만 선택합니다.").Space(0, 0, 6), 2);
        chooseAuto = top.Put(Btn("자동 선택", async () => await AutoReview(false), "active", null, 33)
            .Hint("체크한 줄의 기존 번역, 사전 제안과 비교 결과를 평가합니다. 동점이면 기존 번역을 유지합니다.").Space(0, 0, 6), 3);
        undoAuto = top.Put(Btn("자동 선택 취소", UndoAuto, "", null, 33)
            .Hint("모든 범위의 자동 선택과 사전 일괄 적용을 취소합니다. 직접 고른 번역은 남습니다.").Space(0, 0, 6), 4);
        top.Put(Btn("번역 사전", EditTerms, "", null, 33).Space(0, 0, 6), 5);
        autoAfter.Hint("재번역을 마치면 확인 항목과 사전, 여러 모델의 일치 여부에 따라 번역을 고릅니다. 직접 저장하기 전까지 자막은 그대로입니다.");
    }

    void EditTerms()
    {
        if (Busy || HasPrompt || new TermEditor(this, db).View.ShowForm() != true) return;
        sampleBook = new(db.Settings.TranslationTerms);
        if (Draft != null)
        {
            Draft.SetTerms(db.TermsFor(db.FindMovie(Draft.MovieKey)));
            termTargets.Clear();
            termTargets.UnionWith(Enumerable.Range(0, original.Length).Where(Draft.Matched));
            UpdateFilterLabels();
            if (termTargets.Count > 0) Filter!.SelectedIndex = TermsFilter;
        }
        Preview(true);
        SetStatus(Draft == null ? "원문 아래에서 사전 표현을 확인하세요." :
            $"사전과 일치하는 {termTargets.Count:N0}줄을 찾았습니다. 이미 고른 번역은 유지했습니다.");
    }

    void UpdateReviewTools(int count)
    {
        chooseAuto.ShowIf(Draft != null);
        chooseAuto.IsEnabled = count > 0 && !Busy;
        undoAuto.ShowIf(Draft is { AutoCount: > 0 });
        useTerms.ShowIf(Draft != null && (termTargets.Count > 0 || Filter?.SelectedIndex == TermsFilter));
        useTerms.IsEnabled = count > 0 && !Busy && Draft != null && scope.Any(i => Targets.Contains(i) &&
            Draft.Suggestion(i) != null);
    }

    internal async Task AutoReview(bool termsOnly)
    {
        if (Busy || Draft == null) return;
        var indices = scope.Where(i => Targets.Contains(i) && Draft.Picked(i) == null).ToArray();
        if (indices.Length == 0) { SetStatus("아직 고르지 않은 줄을 체크하세요."); return; }
        using var operation = new CancellationTokenSource();
        active = operation;
        var ct = operation.Token;
        Buttons();
        SetStatus($"{indices.Length:N0}줄의 번역을 평가하고 있습니다.");
        try
        {
            // Use the active comparison settings. Never count old context or
            // language runs from the cache as additional model votes.
            var sources = columns.Select(c => (Name: CaptionModels.Name(c.Key), c.Value.Values)).ToArray();
            var results = await Task.Run(() => indices.Select(i =>
            {
                ct.ThrowIfCancellationRequested();
                var choices = sources.Where(s => s.Values.ContainsKey(i))
                    .Select(s => new ReviewDraft.Choice(s.Name, s.Values[i].Text));
                return (Index: i, Result: Draft.Evaluate(i, choices, termsOnly));
            }).ToArray(), ct);
            ct.ThrowIfCancellationRequested();
            var prior = results.Select(t => Draft.Capture(t.Index)).ToArray();
            int picked = results.Count(r => Draft.AutoChoose(r.Index, r.Result));
            if (picked > 0) Draft.Remember(prior);
            UpdateFilterLabels();
            RenderRows();
            SetStatus(picked == 0 ? "확실히 나은 후보가 없어 기존 번역을 유지했습니다. 재번역을 하거나 직접 고를 수 있습니다." :
                $"{picked:N0}줄 자동 선택   ·   ‘자동 선택’ 범위에서 확인하고 저장하세요. 직접 고른 줄은 유지했습니다.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { SetStatus("자동 선택을 중지했습니다."); }
        catch (Exception ex) { SetStatus("자동 선택을 마치지 못했습니다. " + ex.Message, true); }
        finally
        {
            active = null;
            Buttons();
            if (closing) { closing = false; Close(); }
        }
    }

    void UndoAuto()
    {
        if (Draft == null || Busy) return;
        int n = Draft.AutoCount;
        Draft.Remember(Draft.Snapshot().Where(p => p.Reason != null).ToArray());
        Draft.UndoAutomatic();
        UpdateFilterLabels();
        if (Filter!.SelectedIndex == AutoFilter) Filter.SelectedIndex = Changed;
        Preview();
        SetStatus($"자동으로 고른 {n:N0}줄을 되돌렸습니다. 직접 고른 {Draft.Count:N0}줄은 남겨 두었습니다.");
    }
}

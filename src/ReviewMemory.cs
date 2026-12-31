using Microsoft.Data.Sqlite;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using static MoaPlay.Ui;

namespace MoaPlay;

internal sealed partial class ReviewDraft
{
    internal string MovieKey => movieKey;
    internal string Token => ReviewIdentity.Track(CurrentPath);
    string? fingerprint;
    internal string Fingerprint => fingerprint ??= ReviewIdentity.Content(Source, Current);
    internal sealed record Selection(int Index, Choice? Choice, string? Reason, bool Manual, TranslationMode[]? Offered);
    // A change records only the affected rows. Large automated selections are
    // undoable as a single action and never overwrite a manual choice.
    readonly Dictionary<int, TranslationMode[]> offered = [];
    readonly Stack<Selection[]> undo = [], redo = [];
    internal bool Confirmed(int row) => manual.Contains(row);
    internal int Reviewed => manual.Count;
    internal Selection Capture(int i) => new(i, Picked(i), AutoReason(i), Confirmed(i), offered.GetValueOrDefault(i));
    internal Selection[] Snapshot() => [.. manual.Concat(automatic.Keys).Distinct().Order().Select(Capture)];
    internal void Restore(IEnumerable<Selection> selections)
    {
        foreach (var entry in selections)
        {
            int i = entry.Index;
            if (i < 0 || i >= Current.Length || entry.Choice != null && !CanChoose(i, entry.Choice.Text)) continue;
            changes.Remove(i);
            manual.Remove(i);
            automatic.Remove(i);
            offered.Remove(i);
            if (entry.Choice != null) changes[i] = entry.Choice;
            if (entry.Manual) manual.Add(i);
            if (!entry.Manual && entry.Reason != null && entry.Choice != null) automatic[i] = entry.Reason;
            if (entry.Offered != null) offered[i] = entry.Offered;
        }
    }
    internal void Remember(Selection[] old)
    {
        if (old.Length == 0) return;
        undo.Push(old);
        redo.Clear();
        if (undo.Count <= 80) return;
        var keep = undo.Take(80).Reverse().ToArray();
        undo.Clear();
        foreach (var group in keep) undo.Push(group);
    }
    internal bool Step(bool forward)
    {
        var from = forward ? redo : undo;
        if (!from.TryPop(out var prior)) return false;
        (forward ? undo : redo).Push(prior.Select(s => Capture(s.Index)).ToArray());
        Restore(prior);
        return true;
    }

    internal void Manual(int i, Choice? choice, TranslationMode[] shown)
    {
        if (choice != null && !CanChoose(i, choice.Text)) return;
        Remember([Capture(i)]);
        Choose(i, choice);
        offered[i] = shown;
    }

    internal SelectionHistory? Learn(Library library)
    {
        var profile = library.Profile();
        if (!profile.Style.Learn || manual.Count == 0) return null;
        foreach (int i in manual)
        {
            var choice = Picked(i);
            if (choice != null) profile.History.Remember(Source[i].Text, choice.Text);
            var model = TranslationProfile.Model(choice?.Name ?? Label);
            if (model != null && offered.TryGetValue(i, out var modes) && modes.Any(m => m != model))
                profile.History.Add(TranslationProfile.Group(Source[i].Text), model.Value, modes);
        }
        return profile.History;
    }
}

internal sealed record ReviewPins(string Track, string Source, string Fingerprint, int[] Rows);
internal sealed record DraftIndex(string Movie, string Current, string Source, string Fingerprint, DateTime Updated, int Line,
    int Changed, int Confirmed, int Total);

internal sealed partial class TranslationCompare
{
    internal static int PendingFilter => AutoFilter + 1;
    internal static int MarkFilter => PendingFilter + 1;
    readonly HashSet<int> pendingRows = [], pinned = [];
    readonly Dictionary<int, string> rowNotes = [];
    sealed record CacheEntry(RunKey Key, int[] Indices, string[] Texts, double Seconds, int Lines);
    sealed record DraftData(string Fingerprint, ReviewDraft.Selection[] Selections, int Page, int Line,
        int Filter, int Count, string First, int Language, int Context, bool Cpu, TranslationMode[] Models,
        int[] Flagged, int[] Ranged, int[] Terms, bool Auto, bool Blind, TranslationMode[] Order, double Scroll);
    readonly CheckBox blind = Check("블라인드", false);
    readonly TextBlock progressText = Txt("", 12.5, Soft, true);
    readonly TextBlock maskedTitle = Head("", 18);
    TranslationMode[] displayOrder = [.. CaptionModels.CompareModes];
    internal bool Blind => blind.IsChecked == true;
    bool tracking, stale, disposedDraft, persisted;
    int lastLine;
    string originalTitle = "";
    string draftToken = "";
    internal bool Resumed { get; private set; }
    string VisibleName(TranslationMode mode) => Blind ? "후보 " + (char)('A' + Array.IndexOf(displayOrder, mode)) : CaptionModels.Name(mode);
    string Mask(string label)
    {
        if (!Blind) return label;
        foreach (var mode in CaptionModels.CompareModes)
            label = label.Replace(CaptionModels.Name(mode), VisibleName(mode));
        return label;
    }
    void ToggleBlind()
    {
        if (Blind)
        {
            if (Choices.Values.Count(c => c.IsEnabled && c.IsChecked == true) < 2)
                foreach (var c in Choices.Values) c.IsChecked = c.IsEnabled;
            Random.Shared.Shuffle(displayOrder);
            displayOrder = [.. displayOrder.OrderByDescending(m => Choices[m].IsChecked == true)];
        }
        // Keep the columns in place on reveal so the chosen name is unambiguous.
        Preview();
        SaveDraft();
    }
    void MaskScreen()
    {
        maskedTitle.Text = Blind ? "이름을 가린 번역 비교" : originalTitle;
        maskedTitle.Hint(maskedTitle.Text);
        foreach (var box in Choices.Values) box.ShowIf(!Blind);
        if (Blind) autoAfter.IsChecked = false;
        autoAfter.ShowIf(!Blind);
    }

    // Each run is saved once, independent of the small record updated when
    // paging or choosing a line. No model paths are copied to a portable backup.
    void StoreRun(RunData data)
    {
        if (!tracking || stale || Draft == null || disposedDraft) return;
        var key = cache.First(p => p.Value == data).Key;
        var indices = data.Values.Keys.Order().ToArray();
        var entry = new CacheEntry(key, indices, indices.Select(i => data.Values[i].Text).ToArray(), data.Seconds, data.Lines);
        db.PutLocal("review-run-" + draftToken, entry, Draft.MovieKey, ReviewIdentity.Key(JsonSerializer.Serialize(key)));
    }

    bool SaveDraft(bool strict = false)
    {
        if (!tracking || stale || Draft == null || disposedDraft || saved) return true;
        if (!persisted && !Resumed && Draft.Reviewed == 0 && Draft.Count == 0 && cache.Values.All(r => r.Lines == 0)) return true;
        try
        {
            var data = new DraftData(Draft.Fingerprint, Draft.Snapshot(), page, lastLine, Filter!.SelectedIndex,
                Count.SelectedIndex, First.Text, InputLanguage.SelectedIndex, Context.SelectedIndex,
                Cpu.IsChecked == true, Choices.Where(p => p.Value.IsChecked == true).Select(p => p.Key).ToArray(),
                [.. flaggedTargets], [.. rangeTargets], [.. termTargets], autoAfter.IsChecked == true, Blind,
                displayOrder, scroll.VerticalOffset);
            var index = new DraftIndex(Draft.MovieKey, Draft.CurrentPath, Draft.SourcePath, Draft.Fingerprint, DateTime.UtcNow,
                lastLine, Draft.Count, Draft.Reviewed, original.Length);
            db.UpdateWorkspace(tx =>
            {
                db.PutLocal("draft", data, Draft.MovieKey, draftToken, tx);
                db.PutLocal("draft-index", index, Draft.MovieKey, draftToken, tx);
            });
            persisted = true;
            progressText.ToolTip = "이 PC에 저장한 검수 초안   ·   " + DateTime.Now.ToString("HH:mm:ss");
            return true;
        }
        catch (Exception ex)
        {
            Paths.Log("save-review", ex);
            progressText.Text = "임시 저장 실패";
            if (strict) Sheet.Info(this, "검수 초안", "초안을 저장하지 못했습니다. 저장 공간을 확인하세요.");
            return false;
        }
    }

    void LoadDraft(int start, bool focus, CaptionReport? report, bool review)
    {
        if (Draft == null) return;
        lastLine = start;
        draftToken = Draft.Token;
        var metadata = db.Local<DraftIndex>("draft-index", Draft.MovieKey, draftToken);
        var pins = db.Local<ReviewPins>("review-pins", Draft.MovieKey, ReviewIdentity.Track(Draft.Origin));
        if (pins != null && pins.Fingerprint == Draft.OriginStamp)
            pinned.UnionWith(pins.Rows.Where(i => i >= 0 && i < original.Length));
        var records = db.Reports(Draft.MovieKey).Where(Draft.Matches).ToArray();
        localCheck = records.Length == 0 && flaggedTargets.Count > 0;
        if (localCheck) pendingRows.UnionWith(flaggedTargets);
        foreach (var history in records)
        {
            if (history.HasReview && history.Waiting.Length == 0 && (report == null || report.Id == history.Id))
                unmapped.Add(history.Id);
            foreach (var line in history.Waiting.Where(l => l.Index >= 0 && l.Index < original.Length))
            {
                if (!history.Reviewed && (report == null || report.Id == history.Id)) pendingRows.Add(line.Index);
                if (line.Note.Length > 0) rowNotes[line.Index] = line.Note;
            }
            foreach (var c in history.Candidates)
                if (c.Index >= 0 && c.Index < original.Length && Draft.CanChoose(c.Index, c.Text))
                    Draft.AddSaved(c.Index, new("저장본 · " + CaptionModels.Name(c.Model), c.Text));
            var opts = history.Request.Options;
            foreach (var group in history.Candidates.GroupBy(c => c.Model))
            {
                if (!history.Settings.TryGetValue(group.Key, out var signature)) continue;
                var key = new RunKey(group.Key, opts.Language, opts.Cpu,
                    CaptionModels.Surround(group.Key) ? opts.ContextRadius : 0, signature, 0, 0);
                if (!cache.TryGetValue(key, out var data)) cache[key] = data = new();
                foreach (var entry in group)
                    if (entry.Index >= 0 && entry.Index < original.Length && !string.IsNullOrWhiteSpace(entry.Text))
                        data.Values.TryAdd(entry.Index, original[entry.Index] with { Text = entry.Text });
            }
        }
        if (report == null) pendingRows.UnionWith(pinned);
        reviewedBefore = !CanKeepAll && records.Any(r => r.Reviewed) && records.All(r => !r.HasReview);
        flaggedTargets.UnionWith(pendingRows);
        changingFilter = true;
        try
        {
            var info = db.Local<DraftData>("draft", Draft.MovieKey, draftToken);
            stale = info != null && (info.Fingerprint != Draft.Fingerprint || metadata?.Source != Draft.SourcePath);
            if (info != null && !stale)
            {
                Draft.Restore(info.Selections);
                foreach (var run in db.Recent<CacheEntry>("review-run-" + draftToken, Draft.MovieKey))
                {
                    if (run.Indices.Length != run.Texts.Length || run.Indices.Any(i => i < 0 || i >= original.Length)) continue;
                    var data = new RunData { Lines = run.Lines, Seconds = run.Seconds };
                    for (int n = 0; n < run.Indices.Length; n++)
                    {
                        int i = run.Indices[n];
                        data.Values[i] = original[i] with { Text = run.Texts[n] };
                        Draft.Observe(i, run.Texts[n]);
                    }
                    cache[run.Key] = data;
                }
                InputLanguage.SelectedIndex = Math.Clamp(info.Language, 0, Languages.Length - 1);
                Context.SelectedIndex = Math.Clamp(info.Context, 0, 2);
                Cpu.IsChecked = info.Cpu;
                Count.SelectedIndex = Math.Clamp(info.Count, 0, Counts.Length - 1);
                First.Text = info.First;
                Filter!.SelectedIndex = Math.Clamp(info.Filter, 0, MarkFilter);
                page = Math.Max(0, info.Page);
                lastLine = Math.Clamp(info.Line, 0, original.Length - 1);
                flaggedTargets.Clear();
                flaggedTargets.UnionWith(info.Flagged);
                rangeTargets.UnionWith(info.Ranged);
                termTargets.IntersectWith(info.Terms);
                RefreshModels(false);
                foreach (var c in Choices) c.Value.IsChecked = c.Value.IsEnabled && info.Models.Contains(c.Key);
                autoAfter.IsChecked = info.Auto;
                if (info.Order.Order().SequenceEqual(CaptionModels.CompareModes.Order()))
                {
                    displayOrder = info.Order;
                    blind.IsChecked = info.Blind;
                }
                if (!focus && report == null) Loaded += (_, _) => scroll.ScrollToVerticalOffset(info.Scroll);
                Resumed = true;
            }
            if (report != null || Draft.ReviewPath != "")
            {
                Filter!.SelectedIndex = pendingRows.Count > 0 ? PendingFilter : All;
                flaggedTargets.UnionWith(pendingRows);
                page = 0;
            }
            if (!review && !focus)
            {
                Filter!.SelectedIndex = Range;
                First.Text = (start + 1).ToString();
                Count.SelectedIndex = 2;
                page = 0;
                rangeTargets.Clear();
                rangeTargets.UnionWith(Enumerable.Range(start, Math.Min(original.Length - start, 10)));
                RefreshModels(true);
            }
            if (focus)
            {
                Filter!.SelectedIndex = Range;
                First.Text = (start + 1).ToString();
                Count.SelectedIndex = 0;
                rangeTargets.Clear();
                rangeTargets.Add(start);
                page = 0;
                lastLine = start;
            }
        }
        finally { changingFilter = false; }
        UpdateFilterLabels();
    }

    void Discard()
    {
        if (Busy || Draft == null || !Sheet.Confirm(this, "검수 초안 폐기",
            "고른 번역과 비교 결과를 지우고 닫습니다. 자막 파일은 그대로 남습니다.", "초안 폐기", true)) return;
        DropDraft();
        Close();
    }

    internal void Step(bool redo)
    {
        if (Busy || Draft == null || !Draft.Step(redo)) return;
        UpdateFilterLabels();
        Preview();
        SetStatus(redo ? "선택을 다시 적용했습니다." : "직전 선택을 취소했습니다.");
    }

    bool HasDecisions => Draft is { Count: > 0 } or { Reviewed: > 0 };
    bool CanKeepAll => pendingRows.Count > 0 || unmapped.Count > 0;
    readonly HashSet<string> unmapped = [];
    bool localCheck, reviewedBefore;
    internal int ConfirmedOnSave { get; private set; }
    internal int RemainingOnSave { get; private set; }

    Action<SqliteTransaction> RecordDecisions(string target, string fingerprint, bool keepAll)
    {
        var draft = Draft!;
        var movie = db.FindMovie(draft.MovieKey)!;
        var changes = draft.Learn(db);
        var reports = db.Reports(draft.MovieKey).Where(draft.Matches).ToArray();
        if (draft.ReviewPath != "" && !reports.Any(r => r.HasReview))
            throw new InvalidDataException("연결한 검수 대기 작업이 변경됐습니다. 검수 창을 다시 열어 주세요.");
        var token = ReviewIdentity.Track(target);
        var origin = ReviewIdentity.Track(draft.Origin);
        bool Unresolved(int i) => !(keepAll && pendingRows.Contains(i)) && !draft.Confirmed(i) && draft.Picked(i) == null;
        int[] keep = pinned.Where(Unresolved).Order().ToArray();
        var outstanding = pendingRows.Where(Unresolved).ToHashSet();
        ConfirmedOnSave = keepAll ? pendingRows.Count : draft.Reviewed;
        bool unknown = false;
        return tx =>
        {
            if (changes != null) db.PutLocal("learning", changes, tx: tx);
            if (pinned.Count != 0)
            {
                db.DeleteLocal("review-pins", draft.MovieKey, origin, tx);
                if (keep.Length != 0)
                    db.PutLocal("review-pins", new ReviewPins(target, draft.SourcePath, fingerprint, keep), draft.MovieKey, token, tx);
            }
            foreach (var report in reports.Where(r => !r.Reviewed))
            {
                var pending = report.Waiting.Where(t => Unresolved(t.Index)).ToArray();
                bool noMap = report.HasReview && report.Waiting.Length == 0;
                bool complete = noMap ? keepAll && unmapped.Contains(report.Id) || draft.Reviewed == original.Length :
                    pending.Length == 0;
                if (noMap && !complete) unknown = true;
                outstanding.UnionWith(pending.Select(r => r.Index));
                db.MoveReport(report, target, fingerprint, pending, complete, tx);
            }
            // A manually edited translation may never have had a batch record.
            // Remember its local review so a fresh scan cannot reopen accepted lines.
            if (localCheck && reports.Length == 0 && (target != draft.CurrentPath || CaptionRequest.HasSource(movie, target)))
            {
                var p = db.Settings;
                var opts = new BatchOptions(p.Lang, p.Cpu, p.Vad, -1, p.Recognition, p.Translation, true, true, false, p.ContextRadius);
                var request = CaptionRequest.For(movie, opts) with { Source = draft.SourcePath };
                var pending = outstanding.Order().Select(i => new ReviewLine(i, draft.Issues[i])).ToArray();
                var local = new CaptionReport(Guid.NewGuid().ToString("N"), DateTime.UtcNow, request, movie.DisplayTitle + " · 직접 검수")
                { Total = draft.Current.Length, First = draft.CurrentPath };
                db.MoveReport(local, target, fingerprint, pending, pending.Length == 0, tx);
            }
            RemainingOnSave = unknown ? -1 : outstanding.Count;
            if (!stale) db.RemoveReview(draft.MovieKey, draftToken, tx);
        };
    }

    void DropDraft()
    {
        if (Draft == null) return;
        db.RemoveReview(Draft.MovieKey, draftToken);
        disposedDraft = true;
    }
    bool CloseReview()
    {
        if (Draft == null || saved || disposedDraft || Dispatcher.HasShutdownStarted) return true;
        if (stale) return Draft.Count == 0 && Draft.Reviewed == 0 ||
            Sheet.Confirm(this, "검수 중인 내용 닫기", "자막이 바뀌어 이번 선택은 자동 저장되지 않습니다. 이번 선택을 저장하지 않고 이전 초안만 남길까요?", "닫기", true);
        if (Draft.Count == 0) return SaveDraft(true);
        var w = new Sheet(this, "번역 검수 이어하기", 506);
        w.Body.Put(Txt($"바꾼 {Draft.Count:N0}줄과 비교 결과를 초안으로 남겨 두면 다음에 그대로 이어서 검수할 수 있습니다.",
            14, Soft, false, true));
        bool discard = false;
        w.Option("취소");
        w.Option("초안 폐기", () => { discard = true; w.Finish(); }, false, "danger");
        w.Option("초안 유지 후 닫기", w.Finish, true);
        if (!w.ShowForm()) return false;
        if (discard) { DropDraft(); return true; }
        return SaveDraft(true);
    }
}

internal sealed partial class ReviewDraft
{
    internal void AddSaved(int index, Choice candidate)
    {
        if (!others.TryGetValue(index, out var entries)) others[index] = entries = [];
        if (!entries.Any(c => c.Text == candidate.Text)) entries.Add(candidate);
    }
}

public sealed partial class Library
{
    internal void RemoveReview(string key, string token) => UpdateWorkspace(tx => RemoveReview(key, token, tx));
    internal void RemoveReview(string key, string token, SqliteTransaction tx)
    {
        DeleteLocal("review-run-" + token, key, tx: tx);
        DeleteLocal("draft", key, token, tx);
        DeleteLocal("draft-index", key, token, tx);
    }
}

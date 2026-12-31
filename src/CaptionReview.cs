using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using static MoaPlay.Ui;

namespace MoaPlay;

public partial class Viewer
{
    bool reviewing;

    // A translated track usually points back to its original. The same workflow
    // also accepts a manually paired SRT/VTT without changing either attachment.
    (SubtitleTrack Current, string Source)? ReviewPair(bool ask)
    {
        var active = Movie.Tracks.FirstOrDefault(t => t.File == loadedPath)
            ?? new SubtitleTrack("현재 자막", loadedPath);
        if (active.SourceFile is string source && File.Exists(source)) return (active, source);
        if (!ask) return null;
        var matches = available.Where(t => t.SourceFile == loadedPath).ToArray();
        if (matches.Length > 0)
        {
            int index = 0;
            if (matches.Length > 1)
            {
                var w = new Sheet(this, "검수할 한국어 번역 선택", 535);
                var selected = w.Body.Put(Combo(matches.Select(t => t.Label).ToArray()));
                w.Option("취소");
                w.Option("번역 검수", w.Finish, true);
                if (w.ShowForm() != true) return null;
                index = selected.SelectedIndex;
            }
            return (matches[index], loadedPath);
        }
        bool ko = active.SourceFile != null || cues.Count(c => c.Text.Any(CaptionTranslation.Hangul)) >
            cues.Count(c => CaptionTranslation.Needs(CaptionTranslation.Clean(c.Text)));
        var file = new OpenFileDialog
        {
            Title = ko ? "같은 시각의 원문 자막 선택" : "검수할 한국어 번역 자막 선택",
            Filter = "원문과 줄 수와 시각이 같은 자막|*.srt;*.vtt",
            InitialDirectory = Path.GetDirectoryName(loadedPath)
        };
        if (file.ShowDialog(this) != true) return null;
        return ko ? (active, file.FileName) : (new("외부 자막 · " + Path.GetFileName(file.FileName), file.FileName), loadedPath);
    }

    async Task CompareCaptions(bool review, Key command = Key.None, CaptionReport? selectedReport = null)
    {
        if (reviewing || !CommitFields()) return;
        if (engine != null) engine.Paused = true;
        if (cues.Count == 0)
        {
            ShowMessage("자동 자막을 만들거나 SRT 또는 VTT 자막을 열어 주세요.");
            return;
        }
        if (review && dirty && (!Sheet.Confirm(this, "편집한 자막 저장",
            "먼저 편집한 내용을 새 사본으로 저장한 뒤 검수를 시작합니다.", "사본 저장") || !SaveLocal())) return;
        if (!review && LinkedOriginal != null && sourceLines.Count == 0)
        {
            ShowMessage("연결된 원문이 없습니다. ‘번역 검수’에서 원문 자막을 다시 선택해 주세요.", true);
            return;
        }
        reviewing = true;
        try
        {
            var pair = !dirty && !newTrack ? ReviewPair(review) : null;
            if (review && pair == null) return;
            var current = cues.ToArray();
            var original = sourceLines.Count > 0 ? sourceLines.ToArray() : current;
            var movie = Movie;
            string path = loadedPath;
            int selected = editing;
            double time = selected >= 0 && selected < current.Length ? current[selected].Start : (engine?.Time ?? 0) - movie.SubDelay;
            ReviewDraft? draft = null;
            if (pair is { } data && (review || CaptionTasks.SameTimes(original, current)))
            {
                ShowMessage("원문과 번역을 대조하고 있습니다…");
                var snapshot = movie.Copy();
                snapshot.Tracks = [.. movie.Tracks];
                var link = LinkedOriginal;
                draft = await Task.Run(() => new ReviewDraft(snapshot, data.Current, data.Source,
                    data.Source == path ? current : data.Source == link && original != current ? original : Subs.Read(data.Source).ToArray(),
                    data.Current.File == path ? current : Subs.Read(data.Current.File).ToArray()));
                if (closed || !IsVisible || Movie != movie || Movie.Subtitle != snapshot.Subtitle ||
                    loadedPath != path || dirty || !current.SequenceEqual(cues))
                {
                    if (!closed) ShowMessage("자막이 바뀌었습니다. 다시 열어 주세요.", true);
                    return;
                }
                original = draft.Source;
                ShowMessage("");
            }
            if (!original.Any(c => CaptionTranslation.Needs(CaptionTranslation.Clean(c.Text))))
            {
                ShowMessage("일본어·영어·중국어 원문 자막을 연결하거나 먼저 자동 자막을 만들어 주세요.");
                return;
            }
            int index = selected >= 0 && selected < original.Length && Math.Abs(original[selected].Start - time) <= .00051
                ? selected : Enumerable.Range(0, original.Length).MinBy(i => Math.Abs(original[i].Start - time));
            string title = draft?.Label ?? (sourceLines.Count > 0 ? "연결된 원문" : "현재 자막");
            if (selectedReport is { Fingerprint.Length: > 0 } && draft?.Fingerprint != selectedReport.Fingerprint)
            { ShowMessage("자막이 작업 당시와 달라 이전 확인 목록을 적용하지 않았습니다.", true); return; }
            if (review && selectedReport == null && command == Key.None) draft?.OfferOldReview(this, Db, movie);
            var dialog = new TranslationCompare(this, Db, original, index, title, draft: draft, review: review,
                focus: command != Key.None, report: selectedReport?.HasReview == true ? selectedReport : null);
            if (command != Key.None) dialog.QuickReview(command);
            if (dialog.ShowForm() != true || draft == null) return;
            RefreshTracks();
            LoadSelected();
            ApplyTrack();
            string done = draft.Count > 0 ? $"{draft.Count:N0}줄을 바꾼 새 자막을 저장하고 적용했습니다." :
                dialog.ConfirmedOnSave > 0 ? $"기존 번역 {dialog.ConfirmedOnSave:N0}줄을 확인했습니다." : "기존 번역을 유지했습니다.";
            ShowMessage(done + (dialog.RemainingOnSave == 0 ? " 검수 완료" : dialog.RemainingOnSave < 0 ?
                " 작업 기록에서 검수를 완료할 수 있습니다." : $" 검수 대기 {dialog.RemainingOnSave:N0}줄"));
        }
        catch (Exception ex) { if (!closed) ShowMessage(ex.Message, true); }
        finally { reviewing = false; }
    }
}

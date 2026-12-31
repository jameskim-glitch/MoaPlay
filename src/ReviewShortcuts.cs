using System.Windows.Input;

namespace MoaPlay;

public partial class Viewer
{
    internal async void OpenReport(string path, CaptionReport? record, bool review = true)
    {
        var movie = Movie;
        try
        {
            for (int i = 0; i < 150 && !closed && engine?.Loaded != true; i++) await Task.Delay(100);
            if (closed || Movie != movie || HasPrompt || engine?.Loaded != true || !GuardEditor()) return;
            engine.Paused = true;
            RevealCaptions();
            RefreshTracks();
            int index = available.FindIndex(t => t.File == path);
            if (index < 0) { Tell("검수할 자막을 찾을 수 없습니다."); return; }
            if (track.SelectedIndex != index) track.SelectedIndex = index;
            else if (loadedPath != path || newTrack || Movie.SubHidden) SelectTrack();
            else LoadSelected();
            if (loadedPath != path) { Tell("작업에 연결된 자막을 열 수 없습니다."); return; }
            if (review && record is { HasReview: true, Waiting.Length: > 0 } && record.Waiting[0].Index is var i0 && i0 >= 0 && i0 < cues.Count)
            { SetEditor(i0); Go(cues[i0].Start + movie.SubDelay); }
            if (!review) return;
            if (LinkedOriginal != null && sourceLines.Count != 0 || record == null)
                await CompareCaptions(true, selectedReport: record);
            else if (LinkedOriginal != null) ShowMessage("연결된 원문을 찾을 수 없습니다. 원문 자막 파일을 확인하세요.", true);
            else Tell("원문 자막을 열었습니다.");
        }
        catch (Exception ex) { if (!closed) ShowMessage(ex.Message, true); }
    }

    internal void ReviewSaved() => Jobs.ReviewUpdated(Movie.Key);

    internal async Task ReviewKey(Key key)
    {
        if (engine?.Loaded != true || HasPrompt || reviewing) return;
        if (key == Key.R) { ToggleDual(); return; }
        EnsureCaptionData();
        if (dirty || newTrack || !CommitFields() || dirty)
        { Tell("편집한 자막을 저장한 뒤 다시 시도하세요."); return; }
        double time = engine.Time - Movie.SubDelay;
        int i = -1;
        for (int n = 0; n < cues.Count && cues[n].Start <= time; n++)
            if (cues[n].End > time) i = n;
        if (i < 0) { Tell("현재 시각에 표시되는 대사가 없습니다."); return; }
        if (key != Key.Q)
        {
            engine.Paused = true;
            SetEditor(i);
            await CompareCaptions(true, key);
            return;
        }
        if (LinkedOriginal is not { } path || !CaptionTasks.SameTimes(cues, sourceLines))
        { Tell("연결된 원문과 같은 시각의 번역 자막을 선택하세요."); return; }
        var token = ReviewIdentity.Track(loadedPath);
        string fingerprint = ReviewIdentity.Content(sourceLines, cues);
        var previous = Db.Local<ReviewPins>("review-pins", Movie.Key, token);
        var selected = previous?.Fingerprint == fingerprint ? previous.Rows.ToHashSet() : [];
        bool added = selected.Add(i);
        var data = new ReviewPins(loadedPath, path, fingerprint, [.. selected.Order()]);
        var options = new BatchOptions(Pref.Lang, Pref.Cpu, Pref.Vad, -1, Pref.Recognition, Pref.Translation,
            true, true, false, Pref.ContextRadius);
        var record = new CaptionReport("mark-" + token, DateTime.UtcNow, CaptionRequest.For(Movie, options), Movie.DisplayTitle + " · 직접 표시")
        {
            Total = cues.Count,
            Track = loadedPath,
            State = CaptionState.Review,
            Fingerprint = fingerprint,
            Waiting = data.Rows.Select(n => new ReviewLine(n, ReviewIssue.None, "재생 중 직접 표시")).ToArray()
        };
        try
        {
            Db.UpdateWorkspace(tx =>
            {
                Db.PutLocal("review-pins", data, Movie.Key, token, tx);
                Db.SaveReport(record, tx);
            });
        }
        catch (Exception ex) { Paths.Log("pin-review", ex); Tell("확인 목록에 저장하지 못했습니다. 저장 공간을 확인하세요."); return; }
        Jobs.ReviewUpdated(Movie.Key);
        Tell(added ? $"{i + 1:N0}번 줄을 검수 대기에 추가했습니다." : "이미 표시한 대사입니다.");
    }
}

internal sealed partial class TranslationCompare
{
    internal void QuickReview(Key key)
    {
        var alternatives = displayOrder.Where(m => Choices[m].IsEnabled &&
            Draft?.Label.Contains(CaptionModels.Name(m)) != true).ToArray();
        if (alternatives.Length == 0) { SetStatus("다른 번역 모델을 먼저 설치하거나 연결해 주세요.", true); return; }
        var preferred = Draft?.Profile?.Recommend(TranslationProfile.Group(original[lastLine].Text));
        TranslationMode[] priority = [TranslationMode.Hy7, TranslationMode.Anis, TranslationMode.Context, TranslationMode.Dialogue];
        var first = preferred.HasValue && alternatives.Contains(preferred.Value) ? preferred.Value : priority.First(alternatives.Contains);
        foreach (var (mode, item) in Choices)
            item.IsChecked = key == Key.W ? mode == first : item.IsEnabled;
        autoAfter.IsChecked = false;
        Preview();
        Loaded += async (_, _) => await Compare();
    }
}

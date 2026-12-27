namespace MoaPlay;

public sealed class CaptionTasks(Library db)
{
    sealed class TranslationProgress(IProgress<SpeechStatus> ui) : IProgress<SpeechStatus>
    {
        public int OriginalCount { get; private set; }
        public void Report(SpeechStatus current)
        {
            OriginalCount = current.Untranslated;
            ui.Report(current);
        }
    }
    CancellationTokenSource? cancel;
    public event Action? Changed;
    public event Action<Movie, string>? Finished;
    public bool Busy => cancel != null;
    public string CurrentKey { get; private set; } = "";
    public string Label { get; private set; } = "";
    public int Percent
    {
        get; private set;
    }
    public bool Applies(Movie movie) => Busy && movie.Key == CurrentKey;
    public void Cancel()
    {
        cancel?.Cancel();
    }
    void Report(string text, int percent)
    {
        Label = text;
        Percent = percent;
        Changed?.Invoke();
    }
    public async Task Start(Movie movie, SpeechJob job, bool korean)
    {
        if (Busy)
            return;
        cancel = new CancellationTokenSource();
        var ct = cancel.Token;
        CurrentKey = movie.Key;
        var originalPath = movie.FilePath;
        string activeBefore = movie.Subtitle;
        string original = movie.Subtitle;
        string finalMessage = "자막 작업을 중지했습니다.";
        bool saved = false;
        string stamp = DateTime.Now.ToString("MM/dd HH:mm");
        string range = job.Length > 0 ? $" · {Times.Clock(job.Offset)}부터 일부" : "";
        string label = Speech.LanguageLabels[Math.Max(0, Array.IndexOf(Speech.Languages, job.Language))];
        Movie Target()
        {
            ct.ThrowIfCancellationRequested();
            return db.Items.FirstOrDefault(x => x.Key == movie.Key && x.FilePath == originalPath) ?? throw new IOException("작업하던 영상이 목록에서 변경됐습니다.");
        }
        void SaveTrack(IEnumerable<Cue> cues, string text, string lang)
        {
            var m = Target();
            string file = db.SaveCaptionCopy(m, cues, lang);
            string active = m.Subtitle;
            bool hidden = m.SubHidden;
            double delay = m.SubDelay;
            m.Attach($"{text}   ·   {stamp}{range}", file, lang == "ko" && text == "한국어 번역" ? original : null);
            if (text != "한국어 번역")
                original = file;
            if (active != activeBefore)
            {
                m.Subtitle = active;
                m.SubHidden = hidden;
                m.SubDelay = delay;
            }
            else
                activeBefore = file;
            db.Save(m);
            saved = true;
        }
        try
        {
            var rows = job.TranslateLines;
            Report("자막 작업을 시작합니다", 0);
            if (rows == null)
            {
                var progress = new Progress<SpeechStatus>(s =>
                {
                    if (ct.IsCancellationRequested || cancel?.Token != ct)
                        return;
                    int p = korean ? (int)(s.Percent * .6) : s.Percent;
                    Report($"{s.Message}   ·   {p}%   ·   {s.Count:N0}줄", p);
                });
                var lines = await Speech.Run(job, progress, ct);
                ct.ThrowIfCancellationRequested();
                rows = lines.ToArray();
                SaveTrack(rows, job.Language == "auto" ? "원어 자막" : label + " 원문", job.Language == "auto" ? "original" : job.Language);
                finalMessage = $"원어 자막 {rows.Length:N0}줄을 저장했습니다.";
            }
            if (korean && rows.Length > 0)
            {
                var offset = job.TranslateLines == null ? 60 : 0;
                var progress = new Progress<SpeechStatus>(s =>
                {
                    if (ct.IsCancellationRequested || cancel?.Token != ct)
                        return;
                    int p = offset + (int)(s.Percent * (100 - offset) / 100d);
                    Report($"{s.Message}   ·   {p}%", p);
                });
                Report("한국어 번역을 시작합니다", offset);
                var track = new TranslationProgress(progress);
                var translations = await Speech.Run(job with
                {
                    TranslateLines = rows
                }, track, ct);
                ct.ThrowIfCancellationRequested();
                if (!SameTimes(rows, translations))
                    throw new IOException("자막 줄 수 또는 표시 시각이 일치하지 않아 번역 결과를 적용하지 않았습니다.");
                SaveTrack(translations, "한국어 번역", "ko");
                finalMessage = $"한국어 자막 {rows.Length:N0}줄을 저장했습니다.";
                if (track.OriginalCount > 0) finalMessage += $" 원문이 남은 {track.OriginalCount:N0}줄을 확인해 주세요.";
            }
        }
        catch (OperationCanceledException) { finalMessage = saved ? "번역을 중지했습니다. 원문 자막은 저장했습니다." : "자막 작업을 중지했습니다."; }
        catch (Exception ex) { Paths.Log("subtitles", ex); finalMessage = (saved ? "원문은 저장했습니다. " : "") + ex.Message; }
        finally
        {
            cancel.Dispose();
            cancel = null;
            CurrentKey = "";
            Label = "";
            Percent = 0;
            Changed?.Invoke();
            Finished?.Invoke(movie, finalMessage);
        }
    }
    internal static bool SameTimes(IReadOnlyList<Cue> input, IReadOnlyList<Cue> output) =>
        input.Count == output.Count && input.Zip(output).All(p =>
            Math.Abs(p.First.Start - p.Second.Start) <= .00051 && Math.Abs(p.First.End - p.Second.End) <= .00051);
}


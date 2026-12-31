#if AUDIT
using System.Diagnostics;
namespace MoaPlay;

public static partial class UiAudit
{
    public static async void InferenceRun(App app)
    {
        if (!Path.IsPathFullyQualified(outdir) || Directory.Exists(Paths.Root)) { app.Shutdown(2); return; }
        app.DispatcherUnhandledException += (_, e) => { Log("UNHANDLED " + e.Exception); e.Handled = true; app.Shutdown(4); };
        int code = 1;
        try
        {
            Paths.Init();
            using var db = new Library();
            using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(4));
            var token = stop.Token;
            var progress = new Progress<SpeechStatus>();
            string video = Path.Combine(outdir, "경계 확인.mkv");
            await RunSceneFF("-f", "lavfi", "-i", "color=c=black:size=160x100:rate=1", "-f", "lavfi",
                "-i", "anullsrc=channel_layout=mono:sample_rate=16000", "-t", "105", "-c:v", "mpeg4", "-c:a", "pcm_s16le", video);
            var movie = new Movie { FilePath = video, Duration = 105, Title = "저장 구간" };
            db.Import([movie]);
            movie = db.Items.Single();
            var job = new SpeechJob(video, "ja", true, Detect: true);
            var key = movie.Key;
            db.QueueCaptions([CaptionRequest.For(movie, JapaneseBatch)]);
            var first = db.BeginSpeech(key, job);
            var prefix = new List<Cue> { new(1, 2.4, "電車です。") };
            using (var journal = new SpeechJournal(first, job)) journal.Save(5 * 16000, prefix);
            var current = db.BeginSpeech(key, job);
            bool rejected = false;
            try { using var bad = new SpeechJournal(first, job); }
            catch (InvalidDataException) { rejected = true; }
            Check(rejected && db.SavedAudio(key) == 5, "superseded ASR worker cannot append");
            var recognized = await Speech.Run(job with { AudioResume = current }, progress, token);
            var host = Speech.LastWorker;
            Check(host.Loads == 1 && recognized.Count == 1 && recognized[0].Text == prefix[0].Text &&
                db.SavedAudio(key) == 95, "real whisper restores prefix and records complete 90-second block");
            using (var reopened = new Library())
            {
                var restored = reopened.BeginSpeech(key, job);
                var resumed = await Speech.Run(job with { AudioResume = restored }, progress, token);
                Check(resumed.SequenceEqual(recognized) && Speech.LastWorker == host && reopened.SavedAudio(key) == 95,
                    "second pass continues from sample 1520000 with identical cues and no extra weight load");
                var shifted = job with { Offset = .5 };
                reopened.BeginSpeech(key, shifted);
                Check(reopened.SavedAudio(key) == 0, "different audio range invalidates prefix");
            }
            db.ClearCaptionQueue();
            db.PruneProgress();
            var translate = new SpeechJob("", "ja", true, TranslateLines: [SampleJa[0]], Translation: TranslationMode.Dialogue);
            var korean = await Speech.Run(translate, progress, token);
            var tri = Speech.LastWorker;
            var again = await Speech.Run(translate with { TranslateLines = [SampleJa[1]] }, progress, token);
            Check(tri.Id != host.Id && tri.Loads == 1 && tri == Speech.LastWorker &&
                korean.Single().Text.Any(CaptionTranslation.Hangul) && again.Single().Text.Any(CaptionTranslation.Hangul),
                "two real CPU translations share one load, switching from speech replaces child");
            using var pause = new CaptionGate();
            pause.Set(true);
            using var cancel = new CancellationTokenSource();
            var running = Speech.Run(translate with { RunGate = pause.Id }, progress, cancel.Token);
            await Task.Delay(380);
            cancel.Cancel();
            bool canceled = false;
            try { await running; } catch (OperationCanceledException) { canceled = true; }
            Check(canceled, "canceling a held process unblocks the inference slot");
            pause.Set(false);
            var live = await Speech.Run(translate with { Cpu = false }, progress, token);
            var fresh = Speech.LastWorker;
            Check(fresh.Id != tri.Id && live.Single().Text.Any(CaptionTranslation.Hangul), "fresh inference after cancel");
            await TestRealPasses(db, movie, progress, token);
            await TestRealWorkflow(db, token);
            var last = Speech.LastWorker;
            using var child = Process.GetProcessById(last.Id);
            await Until(() => child.HasExited, "automatic idle release", 22000);
            Log("PASS");
            code = 0;
        }
        catch (Exception ex) { Log("FAILED " + ex); }
        finally { Speech.ReleaseHost(); app.Shutdown(code); }
    }

    static async Task TestRealWorkflow(Library db, CancellationToken token)
    {
        // Use the bundled spoken example, never a video from a user's library.
        string path = Path.Combine(outdir, "하룻밤 번역.mp4");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Sample", "바다로 가는 기차.mp4"), path);
        db.Import([new Movie { FilePath = path, Title = "기차 여행", Duration = 12 }]);
        var movie = db.Items.Single(m => m.FilePath == path);
        bool night = CaptionModels.Large.Installed && db.LinkedModel(TranslationMode.Anis) != null &&
            db.LinkedModel(TranslationMode.Hy7) != null;
        var plan = night ? new PassPlan(TranslationMode.Hy7, CaptionModels.Hy.Installed ?
            TranslationMode.Context : TranslationMode.Dialogue, Repair: true) : new PassPlan(Repair: true, FullModel: false);
        var options = JapaneseBatch with
        {
            Cpu = false, Plan = plan, Recognition = night ? RecognitionMode.Large : RecognitionMode.Fast,
            Translation = night ? TranslationMode.Anis : TranslationMode.Dialogue
        };
        var jobs = new CaptionTasks(db);
        Check(jobs.Enqueue([movie], options) == 1, "real Japanese workflow accepts the example");
        await jobs.Completion.WaitAsync(token);
        var ticket = jobs.Items.Single();
        Log($"Live {(night ? "night" : "basic")} batch {ticket.Status} {ticket.Detail}");
        Check(ticket.State is CaptionState.Saved or CaptionState.Review, "voice, recheck and Korean translation finish");
        var report = db.Reports(movie.Key).Single();
        var final = movie.Tracks.Single(t => t.File == report.Track);
        var first = movie.Tracks.Single(t => t.File == report.First);
        var source = Subs.Read(final.SourceFile!);
        var translated = Subs.Read(final.File);
        Check(report.Total > 0 && report.Total == source.Count && first.SourceFile == final.SourceFile &&
            (!night || first.File != final.File) && CaptionTasks.SameTimes(source, translated) &&
            CaptionTasks.SameTimes(source, Subs.Read(first.File)) && translated.Any(c => c.Text.Any(CaptionTranslation.Hangul)) &&
            !db.PendingCaptions().Any() && db.SavedAudio(movie.Key) == 0,
            "real batch saves synchronized independent tracks, records the report and clears checkpoints");
    }

    static async Task TestRealPasses(Library db, Movie movie, IProgress<SpeechStatus> progress, CancellationToken token)
    {
        var candidates = new List<TranslationMode> { TranslationMode.Dialogue };
        if (CaptionModels.Hy.Installed) candidates.Add(TranslationMode.Context);
        foreach (var (mode, variable) in new[] { (TranslationMode.Anis, "MOAPLAY_TEST_ANIS"), (TranslationMode.Hy7, "MOAPLAY_TEST_HY7") })
        {
            if (Environment.GetEnvironmentVariable(variable) is not { Length: > 0 } file) continue;
            db.SetLinkedModel(mode, CaptionLink.Inspect(mode, file));
            candidates.Add(mode);
        }
        var rows = new Cue[] { SampleJa[0], SampleJa[1], new(5, 7, "駅が見えます。") };
        var translated = new Cue[] { SampleKo[0], SampleJa[1], rows[2] with { Text = "역이 보여요." } };
        var basis = new SpeechJob("", "ja", false, TranslateLines: rows) { Style = new(false, 1, 1) };
        var jobs = new CaptionTasks(db);
        using var gate = new CaptionGate();
        foreach (var model in candidates.Where(m => m != TranslationMode.Dialogue))
        {
            var result = await jobs.Refine(basis, rows, translated, new(model, Check: ReviewIssue.Original),
                [], db.Profile(), gate, token);
            var once = Speech.LastWorker;
            Check(result.Candidates is [{ Index: 1 }] && result.Result[0] == translated[0] &&
                result.Result[2] == translated[2] && result.Candidates[0].Text.Any(CaptionTranslation.Hangul),
                "real sparse second pass on one line with " + CaptionModels.Name(model));
            var job = CaptionTasks.Sparse(basis, rows, [2], model, db.ResolveTranslation(model));
            var more = await Speech.Run(job, progress, token);
            Check(Speech.LastWorker == once && once.Loads == 1 && more.Count == 1 && more[0].Start == rows[2].Start,
                "same model kept on adjacent calls " + CaptionModels.Name(model));
            Log(CaptionModels.Name(model) + "  " + result.Candidates[0].Text + " / " + more[0].Text);
        }
    }
}
#endif

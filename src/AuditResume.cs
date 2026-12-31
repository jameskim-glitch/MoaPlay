#if AUDIT
using System.Windows.Controls;

namespace MoaPlay;

public static partial class UiAudit
{
    public static async void ResumeRun(App app)
    {
        if (!Path.IsPathFullyQualified(outdir) || Directory.Exists(Paths.Root)) { app.Shutdown(2); return; }
        app.DispatcherUnhandledException += (_, e) => { Log("UNHANDLED " + e.Exception); e.Handled = true; app.Shutdown(4); };
        int code = 1;
        try
        {
            Paths.Init();
            string video = Path.Combine(outdir, "오후의 기차.mp4");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Sample", "바다로 가는 기차.mp4"), video);
            var file = Path.ChangeExtension(video, "ja.srt");
            var rows = Enumerable.Range(0, 105).Select(i => new Cue(2 * i, 2 * i + 1.7, i < 100 ?
                "電車に乗ります。" : "海に行きます。")).ToArray();
            Subs.Export(file, rows);
            var baseline = File.ReadAllBytes(file);
            var plan = new SpeechJob(video, "ja", false, TranslateLines: rows, Translation: TranslationMode.Independent);
            using (var db = new Library())
            {
                db.Settings.Preview = db.Settings.AutoCatalog = false;
                db.Settings.Muted = true;
                db.SaveSettings();
                var item = new Movie { FilePath = video, Title = "오후의 기차", Duration = 210 };
                item.Attach("일본어", file);
                db.Import([item]);
                item = db.Items.Single();
                var shell = new Shell(db);
                Hide(shell);
                shell.Show();
                var jobs = shell.Jobs;
                var options = new BatchOptions("ja", false, true, -1, plan.Recognition, plan.Translation, true, true, false);
                var measured = new BatchPace();
                CaptionTicket Film(double seconds, BatchOptions o)
                {
                    var t = new CaptionTicket(CaptionRequest.For(item, o), "영화") { Duration = seconds };
                    measured.Add(t);
                    return t;
                }
                var completed = Film(200, options);
                var active = Film(100, options);
                active.Set(CaptionState.Running, "");
                var later = Film(300, options);
                Check(measured.Remaining(active, 5) == 0, "no speculative batch ETA before a full sample");
                measured.End(completed, 60);
                Check(measured.Remaining(active, 5) == 120 && measured.Remaining(active, 50) == 140,
                    "batch ETA scales by duration and respects longer current stage");
                var unknown = Film(100, options with { Cpu = true });
                Check(measured.Remaining(active, 5) == 0, "never mix settings in a queue forecast");
                measured.End(unknown, 0);
                measured.End(later, 0);
                Check(measured.Remaining(active, 5) == 30, "removing waiting items updates remaining time immediately");
                var reached = Gate();
                jobs.RunSpeech = async (job, report, ct) =>
                {
                    using var stage = CaptionGate.Open(job.RunGate)!;
                    using var journal = new TranslationJournal(job.Resume!, rows);
                    List<Cue> partial = [];
                    for (int i = 0; i < 103; i++)
                    {
                        partial.Add(rows[i] with { Text = $"저장한 번역 {i + 1}." });
                        journal.Save(partial, i >= 5 ? 1 : 0);
                        if (i == 48 || i == 49 || i == 98 || i == 99 || i == 102)
                            if (journal.Done != ((i + 1) / 50) * 50) throw new InvalidOperationException("invalid journal boundary");
                    }
                    await Task.Delay(1100, ct);
                    report.Report(new(98, "한국어 번역 중   ·   103 / 105줄", 103, Saved: journal.Done));
                    reached.SetResult(true);
                    await Task.Delay(-1, ct);
                    return partial;
                };
                var task = jobs.Start(item, plan, true);
                await reached.Task.WaitAsync(TimeSpan.FromSeconds(10));
                await Until(() => jobs.ClockDetail.Contains("줄/분") && jobs.ClockDetail.Contains("완료 예상"), "per-model speed, remaining time and ETA");
                Check(db.SavedLines(item.Key) == (100, 105) && db.PendingCaptions().Single().Source == file,
                    "standalone translation durably saved at 50,100, never at 49,99,103");
                shell.ShowCaptionQueue();
                var queue = shell.queueWindow!;
                queue.UpdateLayout();
                Snap(queue, "resume-queue");
                jobs.SetPowerOff(BatchPowerOff.OnSuccess);
                Press(BatchButton(queue, "지금 일시정지"));
                Check(jobs.Held && !jobs.KeepingAwake && jobs.Busy, "live pause suspends sleep prevention and keeps active request");
                Press(BatchButton(queue, "현재 작업 계속"));
                Check(!jobs.Held && jobs.KeepingAwake, "live resume and power choice");
                jobs.ToggleHold();
                WithDialog(shell, "진행 중인 작업 중지", shell.Close, w => Press(BatchButton(w, "중지 후 종료")));
                await task;
                Check(db.PendingCaptions().Single().Key == item.Key && item.Tracks.Count == 1 &&
                    jobs.PowerOff == BatchPowerOff.Off, "exit during hold keeps progress and no shutdown request");
            }
            using (var reopened = new Library())
            {
                var item = reopened.Items.Single();
                var jobs = new CaptionTasks(reopened);
                Check(jobs.Paused && jobs.Items.Single().Detail.Contains("100 / 105") && !jobs.KeepingAwake &&
                    jobs.PowerOff == BatchPowerOff.Off, "fresh library shows saved lines and requires explicit restart");
                var old = reopened.BeginTranslation(item.Key, TranslationJournal.Signature(plan), rows.Length);
                var valid = reopened.BeginTranslation(item.Key, TranslationJournal.Signature(plan), rows.Length);
                try { using var stale = new TranslationJournal(old, rows); Check(false, "old worker wrote new queue"); }
                catch (InvalidDataException) { Check(true, "stale lease rejected"); }
                using (var journal = new TranslationJournal(valid, rows))
                    Check(journal.Done == 100 && journal.Flags == 1 && journal.Prefix[99].Text == "저장한 번역 100.", "exact committed prefix plus preserved count");
                jobs.TogglePause();
                await jobs.Completion;
                if (jobs.RetryCount > 0) throw new InvalidOperationException(jobs.Items[0].Detail);
                var translated = Subs.Read(item.Subtitle);
                Check(jobs.Items[0].State == CaptionState.Review && CaptionTasks.SameTimes(rows, translated) &&
                    translated[99].Text == "저장한 번역 100." && translated[100].Text != "저장한 번역 101." &&
                    translated[104].Text.Any(ch => ch is >= '가' and <= '힣'), "live worker translates only unsaved suffix and preserves flags");
                Check(!reopened.PendingCaptions().Any() && reopened.SavedLines(item.Key) == (0, 0) &&
                    File.ReadAllBytes(file).SequenceEqual(baseline) && item.Tracks.Count == 2,
                    "track publication clears checkpoint atomically without touching the source");
                await CheckJournalEdges(reopened, item, plan, rows);
            }
            Log("PASS");
            code = 0;
        }
        catch (Exception ex) { Log("FAILED " + ex); }
        finally { app.Shutdown(code); }
    }

    static async Task CheckJournalEdges(Library db, Movie item, SpeechJob plan, Cue[] rows)
    {
        var signature = TranslationJournal.Signature(plan);
        ResumePoint Start() => db.BeginTranslation(item.Key, signature, rows.Length);
        using (var journal = new TranslationJournal(Start(), rows))
            journal.Save(rows.Take(50).ToArray(), 0);
        var different = rows.ToArray();
        different[10] = rows[10] with { Text = "こんにちは。" };
        Check(TranslationJournal.Signature(plan with { ContextRadius = 0 }) != signature &&
            TranslationJournal.Signature(plan with { Translation = TranslationMode.Dialogue }) != signature &&
            db.BeginTranslation(item.Key, TranslationJournal.Signature(plan with { TranslateLines = different }), rows.Length).Done == 0,
            "source text, model and context are part of the checkpoint identity");
        using (var journal = new TranslationJournal(Start(), rows))
        {
            var result = await Translate.Lines(rows, "ja", TranslationMode.Independent, (_, _, _) => Task.FromResult("기차를 탑니다."),
                _ => { }, default, journal: journal);
            Check(journal.Done == 105 && result.Count == 105, "final incomplete block persisted before export");
        }
        using (var journal = new TranslationJournal(Start(), rows))
        {
            var done = await Translate.Korean(rows, "ja", false, _ => { }, default, TranslationMode.Independent, journal: journal);
            Check(done.Count == 105 && done[^1].Text.Contains("기차"), "ready-to-commit result loads without inference");
        }
        db.DropProgress(item.Key);
        using var pause = new CaptionGate();
        pause.Set(true);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var actual = Speech.Run(plan with { RunGate = pause.Id, TranslateLines = SampleJa }, new Progress<SpeechStatus>(), timeout.Token);
        await Task.Delay(1750);
        Check(!actual.IsCompleted, "separate live worker observes closed gate");
        pause.Set(false);
        Check((await actual).Count == 2, "separate live worker resumes without a model restart");
        var jobs = new CaptionTasks(db);
        var gate = Gate();
        jobs.RunSpeech = async (job, _, ct) =>
        {
            gate.SetResult(true);
            await Task.Delay(250, ct);
            return SampleJa.ToList();
        };
        int tracks = item.Tracks.Count;
        var task = jobs.Start(item, new SpeechJob(item.FilePath, "ja", false, Offset: .75, Length: 60), false);
        await gate.Task.WaitAsync(TimeSpan.FromSeconds(5));
        jobs.ToggleHold();
        await Task.Delay(500);
        Check(!task.IsCompleted && item.Tracks.Count == tracks && db.PendingCaptions().Single() is { Offset: .75, Length: 60 },
            "held single excerpt cannot publish prematurely or lose its bounds");
        jobs.ToggleHold();
        await task;
        Check(item.Tracks.Count == tracks + 1 && item.Tracks[^1].Label.Contains("일부"), "continue publishes single excerpt once");
    }
}
#endif

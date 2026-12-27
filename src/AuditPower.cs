#if AUDIT
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Automation;
using System.Windows.Interop;

namespace MoaPlay;

public static partial class UiAudit
{
    static void ClickChoice(CheckBox box)
    {
        if (!box.IsEnabled) throw new InvalidOperationException("disabled choice");
        box.IsChecked = box.IsChecked != true;
        box.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    public static async void PowerRun(App app)
    {
        if (!Path.IsPathFullyQualified(outdir) || Directory.Exists(Paths.Root)) { app.Shutdown(2); return; }
        app.DispatcherUnhandledException += (_, e) => { Log("UNHANDLED " + e.Exception); e.Handled = true; app.Shutdown(4); };
        int code = 1;
        Library? db = null;
        Shell? home = null;
        try
        {
            Paths.Init();
            db = new Library();
            db.Settings.AutoCatalog = db.Settings.AutoUpdates = db.Settings.Preview = false;
            db.Settings.Muted = true;
            db.Settings.TranslateKorean = true;
            db.Settings.Lang = "ja";
            string sample = Path.Combine(AppContext.BaseDirectory, "Sample", "바다로 가는 기차.mp4");
            string[] titles = ["바다로 가는 기차", "여름의 끝", "고요한 정원", "창가에 비친 계절", "다음 여행"];
            Movie[] movies = titles.Select((title, i) =>
            {
                string file = Path.Combine(outdir, title + ".mp4");
                File.Copy(sample, file);
                var info = new FileInfo(file);
                string art = Path.ChangeExtension(file, "jpg");
                MakeCover(art, i);
                return new Movie { FilePath = file, Size = info.Length, Stamp = info.LastWriteTimeUtc.Ticks, Cover = art,
                    CoverStamp = File.GetLastWriteTimeUtc(art).Ticks, Title = title, Added = DateTime.UtcNow.AddDays(-i) };
            }).ToArray();
            db.Import(movies);
            home = new Shell(db);
            Hide(home);
            home.Show();
            await Until(() => home.VisibleItems.Count == movies.Length, "power fixture ready");
            await TestPower(home, movies);
            Log("PASS");
            code = 0;
        }
        catch (Exception ex) { Log("FAILED " + ex); }
        finally
        {
            home?.Jobs.Shutdown();
            db?.Dispose();
            app.Shutdown(code);
        }
    }

    static async Task TestPower(Shell home, Movie[] films)
    {
        var jobs = home.Jobs;
        var db = home.Db;
        var options = JapaneseBatch with { Cpu = false, SkipExisting = false };
        const BatchPowerOff on = BatchPowerOff.OnSuccess, off = BatchPowerOff.Off, partial = BatchPowerOff.AllowPartialFailure;
        int requests = 0;
        int result = 0;
        bool awake = false, savedBeforeShutdown = true;
        var wakeCalls = new List<bool>();
        home.Power.Awake = enabled => { awake = enabled; wakeCalls.Add(enabled); return true; };
        home.Power.Request = () =>
        {
            requests++;
            savedBeforeShutdown &= !jobs.Busy && !db.PendingCaptions().Any() && home.Countdown == null &&
                jobs.Items.Any(t => t.State == CaptionState.Saved && File.Exists(db.FindMovie(t.Key)?.Subtitle));
            return Task.FromResult(result);
        };
        var command = WindowsPower.ShutdownCommand();
        Check(command.FileName == Path.Combine(Environment.SystemDirectory, "shutdown.exe") && !command.UseShellExecute && command.CreateNoWindow &&
            command.ArgumentList.SequenceEqual(new[] { "/s", "/t", "0" }), "local non-force command inspected without launching");
        Check(PowerCountdown.Seconds == 60, "full minute cancellation window");
        Check(jobs.PowerOff == off && !awake, "new library defaults off");
        var single = new CaptionOptions(home, db.Settings, true, [], 0);
        Check(single.Power == null, "no shutdown on the single-film editor");
        single.Window.Close();
        var blocked = Gate();
        jobs.RunSpeech = async (job, p, ct) =>
        {
            if (job.FilePath == films[0].FilePath && job.TranslateLines != null)
            {
                p.Report(new(35, "한국어 번역 중", 1));
                await blocked.Task.WaitAsync(ct);
            }
            return await TestSpeech(job, p, ct);
        };
        home.ToggleCaptionSelection();
        foreach (var m in films.Take(3)) home.PickCaption(m, false);
        WithDialog(home, "일괄 자막 설정", home.ConfigureCaptionBatch, w =>
        {
            var option = Children<BatchPowerOptions>(w.Body).Single();
            Check(option.Choice == off && !option.AllowFailures.IsVisible, "opt-in hidden secondary choice");
            ClickChoice(option.EnabledChoice);
            Check(option.Choice == on && option.Touched, "explicit one-batch opt-in");
            w.UpdateLayout();
            Snap(w, "batch-options");
            ClickChoice(option.AllowFailures);
            Check(option.Choice == partial, "partial failure is a separate opt-in");
            ClickChoice(option.EnabledChoice);
            ClickChoice(option.EnabledChoice);
            Check(option.Choice == on, "switching off resets secondary consent");
            Press(w.Commands.Children.OfType<Button>().Last());
        });
        await Until(() => jobs.Current?.Request.ResumeTranslation == true && jobs.Percent == 74, "translation is still running");
        var queue = home.queueWindow!;
        Check(queue.Power.Choice == on && jobs.PowerOff == on && awake, "queue, live permission and sleep prevention agree");
        Check(home.Countdown == null && !db.PendingCaptions().Any(r => r.Options.Language != "ja"), "no countdown after original alone");
        Check(Children<Button>(home).Any(b => AutomationProperties.GetName(b).Contains("PC 종료 예약")), "library shows armed state");
        Snap(queue, "batch-queue");
        queue.Width = queue.MinWidth;
        queue.Height = queue.MinHeight;
        queue.UpdateLayout();
        Snap(queue, "power-narrow");
        Check(queue.List.ActualHeight >= 44 && queue.Power.IsVisible, "queue remains usable at minimum size");
        ClickChoice(queue.Power.EnabledChoice);
        Check(!awake && jobs.PowerOff == off, "turn off in live queue");
        ClickChoice(queue.Power.EnabledChoice);
        Check(awake && jobs.PowerOff == on, "turn back on in live queue");
        Check(jobs.Enqueue([films[0]], options, off) == 0 && jobs.PowerOff == on, "no-op submission cannot change power state");
        Check(jobs.Enqueue([films[3]], options) == 1 && jobs.PowerOff == on, "appending extends the current queue");
        queue.Close();
        Check(home.queueWindow == null && jobs.PowerOff == on && awake, "closing queue keeps the option");
        home.ShowCaptionQueue();
        Check(home.queueWindow!.Power.Choice == on, "reopening mirrors live state");
        home.queueWindow.Close();
        using (var copy = new Library())
        {
            var restored = new CaptionTasks(copy);
            Check(restored.Paused && restored.Remaining == 4 && restored.PowerOff == off && !restored.KeepingAwake,
                "persistent requests never store shutdown consent");
        }
        jobs.TogglePause();
        Check(awake, "pause waits for current translation");
        blocked.SetResult(true);
        await jobs.Completion;
        Check(jobs.Paused && jobs.Remaining == 3 && !awake && home.Countdown == null && jobs.PowerOff == on, "pause releases idle sleep, retains intent");
        home.WindowState = WindowState.Minimized;
        jobs.TogglePause();
        Check(awake, "resuming restores sleep prevention");
        await jobs.Completion;
        var notice = home.Countdown!;
        Check(awake && notice.IsVisible && notice.Owner == null && jobs.Items.Count == 4 && requests == 0,
            "all appended work precedes independent countdown with library minimized");
        Check(jobs.Items.All(t => t.State == CaptionState.Saved) && !db.PendingCaptions().Any(), "completed before warning");
        await Task.Delay(150);
        Snap(notice, "power-countdown");
        Press(notice.CancelButton);
        Check(home.Countdown == null && !notice.IsVisible && !awake && requests == 0 && home.PowerResult.Contains("취소"),
            "cancel button disarms and releases sleep prevention");
        notice.Advance(65);
        Check(requests == 0 && jobs.PowerOff == off, "dismissed timer cannot request shutdown");
        home.BringBack();
        jobs.RunSpeech = TestSpeech;
        async Task Run(BatchPowerOff choice = on, Movie? film = null)
        {
            if (jobs.Enqueue([film ?? films[0]], options, choice) != 1)
                throw new InvalidOperationException("Could not begin the test batch");
            await jobs.Completion;
        }
        await Run(off);
        Check(home.Countdown == null && !awake && requests == 0, "next batch stays off");
        await Run();
        var firstNotice = home.Countdown!;
        firstNotice.Advance(59);
        Check(requests == 0 && firstNotice.Remaining == 1, "no early shutdown");
        var escape = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(firstNotice), Environment.TickCount, Key.Escape)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        firstNotice.RaiseEvent(escape);
        Check(escape.Handled && !awake && home.Countdown == null, "escape cancels at the last second");
        await Run();
        home.Countdown!.Close();
        Check(!awake && requests == 0 && home.Countdown == null, "window close cancels");
        await Run();
        var hidden = home.Countdown!;
        hidden.Hide();
        hidden.Advance(60);
        Check(!awake && requests == 0 && home.Countdown == null, "hidden warning cannot power off");
        await Run();
        ComponentDispatcher.PushModal();
        try { home.Countdown!.Advance(1); }
        finally { ComponentDispatcher.PopModal(); }
        Check(!awake && requests == 0 && home.Countdown == null, "native modal prompt cancels");
        await Run();
        db.QueueCaptions([CaptionRequest.For(films[4], options)]);
        home.Countdown!.Advance(60);
        Check(!awake && requests == 0 && home.Countdown == null && db.PendingCaptions().Any(),
            "unexpected pending checkpoint cancels before shutdown");
        db.ClearCaptionQueue();
        await Run();
        var stale = home.Countdown!;
        await Run(off);
        stale.Advance(70);
        Check(!awake && requests == 0 && home.Countdown == null && !stale.IsVisible, "new batch clears old timer");
        await Run();
        await jobs.Start(films[0], options.Job(films[0].FilePath), true);
        Check(!awake && requests == 0 && home.Countdown == null, "single job supersedes warning without rearming");
        jobs.Enqueue([films[0], films[1]], JapaneseBatch, on);
        await jobs.Completion;
        Check(jobs.Items.All(t => t.State == CaptionState.Skipped) && home.Countdown == null && !awake, "all existing captions never power off");
        jobs.Enqueue([films[0], films[4]], JapaneseBatch, on);
        await jobs.Completion;
        Check(jobs.Items[0].State == CaptionState.Skipped && jobs.Items[1].State == CaptionState.Saved && home.Countdown != null,
            "completed plus existing is an eligible batch");
        home.Countdown!.Close();

        jobs.RunSpeech = (job, p, ct) => job.FilePath == films[2].FilePath ? throw new InvalidDataException("test") : TestSpeech(job, p, ct);
        jobs.Enqueue([films[2], films[1]], options, on);
        await jobs.Completion;
        Check(jobs.RetryCount == 1 && home.Countdown == null && !awake && home.PowerResult.Contains("실패"), "failure blocks by default");
        jobs.Enqueue([films[2], films[1]], options, partial);
        await jobs.Completion;
        Check(jobs.RetryCount == 1 && home.Countdown != null && awake, "partial failure explicitly allowed with one success");
        home.Countdown!.Close();
        await Run(partial, films[2]);
        Check(!awake && home.Countdown == null && requests == 0, "all failed is never eligible");
        jobs.RunSpeech = TestSpeech;
        Check(jobs.Retry() == 1, "retry failed job");
        await jobs.Completion;
        Check(home.Countdown == null && jobs.PowerOff == off && !awake, "retry never reuses shutdown permission");

        var gate = Gate();
        jobs.RunSpeech = async (job, p, ct) =>
        {
            if (job.FilePath == films[1].FilePath) await gate.Task.WaitAsync(ct);
            return await TestSpeech(job, p, ct);
        };
        jobs.Enqueue([films[0], films[1], films[2]], options, partial);
        await Until(() => jobs.CurrentKey == films[1].Key, "one saved before cancel");
        jobs.SkipCurrent();
        await jobs.Completion;
        Check(jobs.Items.Last().State == CaptionState.Saved && jobs.RetryCount == 1 && home.Countdown == null && !awake,
            "skip current disarms even with partial failures allowed");
        jobs.Enqueue([films[0], films[1], films[2]], options, partial);
        await Until(() => jobs.CurrentKey == films[1].Key, "one saved before stop all");
        jobs.Cancel();
        await jobs.Completion;
        Check(!jobs.Busy && jobs.RetryCount == 2 && home.Countdown == null && !awake, "whole queue stop cannot power off");
        jobs.Enqueue([films[0], films[1]], options, on);
        jobs.TogglePause();
        await jobs.Completion;
        Check(jobs.Remaining == 1 && jobs.Paused && !awake, "one waiting after paused success");
        jobs.RemoveWaiting(jobs.Items.Last());
        Check(!jobs.Busy && home.Countdown == null && !awake, "manual removal of final job cancels");
        jobs.RunSpeech = TestSpeech;

        await Run();
        WithDialog(home, "설정 및 백업", home.Settings, w =>
        {
            home.Countdown!.Advance(1);
            Check(home.Countdown == null && !awake, "settings prompt blocks shutdown");
        });
        home.OpenMovie(films[1]);
        var viewer = home.PlayerWindow!;
        await Until(() => viewer.engine?.Loaded == true, "test media ready");
        viewer.engine!.Paused = false;
        await Run();
        Check(home.Countdown == null && !awake && home.PowerResult.Contains("재생"), "active playback protected");
        viewer.engine.Paused = true;
        await Run();
        Check(home.Countdown != null && awake, "paused media alone does not block");
        viewer.engine.Paused = false;
        home.Countdown!.Advance(1);
        Check(home.Countdown == null && !awake, "playback starting after warning cancels");
        viewer.RevealCaptions();
        viewer.SetEditor(0);
        viewer.words.Text = "저장 전";
        await Run();
        Check(viewer.HasCaptionDraft && home.Countdown == null && home.PowerResult.Contains("저장하지 않은"), "protect unsaved editor");
        viewer.Close();

        jobs.RunSpeech = Speech.Run;
        var oldPath = films[0].Subtitle;
        await Run();
        Check(films[0].Subtitle != oldPath && File.Exists(films[0].Subtitle) && jobs.Items.Single().State == CaptionState.Saved,
            "actual recognized and translated captions are durable");
        var timer = home.Countdown!;
        Check(timer.Remaining == 60 && requests == 0, "eligible offline translation starts at 60 seconds");
        if (Environment.GetEnvironmentVariable("MOAPLAY_POWER_REALTIME") == "1")
        {
            var sw = Stopwatch.StartNew();
            await Until(() => requests > 0, "real countdown", 85000);
            Log($"simulated request at {sw.Elapsed.TotalSeconds:0.00} seconds");
            Check(sw.Elapsed.TotalSeconds >= 59.8, "no shortened warning");
        }
        else
        {
            await Until(() => timer.Remaining < 60, "live timer ticks", 3500);
            timer.Advance(60);
        }
        timer.Advance(10);
        Check(requests == 1 && savedBeforeShutdown && !awake && home.Countdown == null, "exactly one simulated request after final save");
        jobs.RunSpeech = TestSpeech;
        result = 5;
        await Run();
        home.Countdown!.Advance(60);
        Check(requests == 2 && !awake && home.PowerResult.Contains("종료할 수 없습니다"), "denied request reported and not retried");
        home.Power.Request = () => { requests++; throw new IOException("test"); };
        await Run();
        home.Countdown!.Advance(60);
        Check(requests == 3 && !awake && home.Countdown == null && home.PowerResult.Contains("종료할 수 없습니다"), "launcher errors do not retry or leave a timer");
        await Run();
        var pending = home.Countdown!;
        home.Close();
        pending.Advance(60);
        Check(!home.IsVisible && !pending.IsVisible && requests == 3 && !awake, "closing app clears notice and power request");
        Check(wakeCalls.Count > 2 && wakeCalls.Count % 2 == 0 && wakeCalls.Select((enabled, index) => enabled == (index % 2 == 0)).All(ok => ok),
            "all sleep requests paired on the UI thread");
    }
}
#endif

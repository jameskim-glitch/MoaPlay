#if AUDIT
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;

namespace MoaPlay;

public static partial class UiAudit
{
    static readonly BatchOptions JapaneseBatch = new("ja", true, true, -1, RecognitionMode.Fast, TranslationMode.Dialogue, true, false, true);
    static readonly Cue[] SampleJa = [new(.45, 1.85, "おはようございます。"), new(2, 4.25, "今日は電車で海に行きます。")];
    static readonly Cue[] SampleKo = [new(.45, 1.85, "좋은 아침입니다."), new(2, 4.25, "오늘은 기차로 바다에 갑니다.")];
    static TaskCompletionSource<bool> Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    static Task<List<Cue>> TestSpeech(SpeechJob job, IProgress<SpeechStatus> p, CancellationToken ct) =>
        Task.FromResult((job.TranslateLines == null ? SampleJa : SampleKo).ToList());

    [DllImport("user32.dll")]
    static extern bool IsWindowEnabled(IntPtr hwnd);
    static bool Interactive(Window w) => w.IsEnabled && w.IsVisible && IsWindowEnabled(new WindowInteropHelper(w).Handle);
    static Button BatchButton(DependencyObject view, string label) =>
        Children<Button>(view).First(b => b.IsVisible && (AutomationProperties.GetName(b) == label || b.Content as string == label));

    public static async void BatchRun(App app)
    {
        if (!Path.IsPathFullyQualified(outdir) || Directory.Exists(Paths.Root)) { app.Shutdown(2); return; }
        app.DispatcherUnhandledException += (_, e) => { Log("UNHANDLED " + e.Exception); e.Handled = true; app.Shutdown(4); };
        int code = 1;
        Shell? shell = null;
        Library? db = null;
        try
        {
            Paths.Init();
            db = new Library();
            db.Settings.AutoCatalog = db.Settings.Preview = false;
            db.Settings.Muted = db.Settings.TranslateKorean = true;
            db.Settings.PageSize = 24;
            db.Settings.Lang = "ja";
            db.Settings.Recognition = RecognitionMode.Fast;
            db.Settings.Translation = TranslationMode.Dialogue;
            var folder = Path.Combine(outdir, "여행 영상");
            Directory.CreateDirectory(folder);
            string source = Path.Combine(AppContext.BaseDirectory, "Sample", "바다로 가는 기차.mp4");
            string[] names = ["창가에 비친 여름", "바다로 가는 기차", "구름이 머문 자리", "겨울 산책", "밤 기차의 창문", "고요한 오후", "붉은 노을 아래", "섬으로 가는 길", "새벽의 정원", "하루의 끝", "마지막 역", "낯선 거리의 풍경"];
            string[] people = ["윤서진", "한하늘", "박시우", "고은별", "이해솔", "윤서진, 이지안", "서수연", "오지훈"];
            var films = new List<Movie>();
            for (int i = 0; i < 26; i++)
            {
                string title = i < names.Length ? names[i] : $"지중해 여행 {i - names.Length + 1:00}";
                string path = Path.Combine(folder, title + ".mp4");
                string cover = Path.ChangeExtension(path, "jpg");
                File.Copy(source, path);
                MakeCover(cover, i);
                var info = new FileInfo(path);
                var m = new Movie
                {
                    FilePath = path,
                    Title = title,
                    Size = info.Length,
                    Stamp = info.LastWriteTimeUtc.Ticks,
                    Cover = cover,
                    CoverStamp = File.GetLastWriteTimeUtc(cover).Ticks,
                    Duration = 12,
                    Actors = people[i % people.Length].Split(", "),
                    Tags = i % 2 == 0 ? ["여행", "하늘"] : ["다큐멘터리"],
                    Rating = i % 5 + 1,
                    Favorite = i % 3 == 0,
                    Plays = i % 3 == 0 ? 0 : i + 2,
                    Added = DateTime.UtcNow.AddDays(-i)
                };
                if (i == 0) m.Bookmarks = [new(.5, null, "출발"), new(2, 3.8, "풍경")];
                if (i == 1) m.Bookmarks = [new(1, null, "철도")];
                if (i is 3 or 6 or 9)
                {
                    string srt = Path.ChangeExtension(path, "ja.srt");
                    Subs.Export(srt, SampleJa, true);
                    m.Attach("일본어", srt);
                }
                films.Add(m);
            }
            db.Import(films);
            shell = new Shell(db);
            Hide(shell);
            shell.Show();
            await Until(() => shell.Tiles.Children.Count == 24, "first page of the fixture");
            Movie[] all = [.. shell.VisibleItems];
            Check(all.Length == 26, "fixture has two pages");
            await BatchSelection(shell, all);
            await BatchControls(shell, all);
            await BatchRecovery(db, all);
            await RealBatch(shell, all);
            await BatchWindows(shell, all);
            shell.Close();
            Check(!shell.IsVisible && shell.PlayerWindow == null && shell.queueWindow == null, "main closes player and queue before storage");
            shell = null;
            Log("PASS");
            code = 0;
        }
        catch (Exception ex) { Log("FAILED " + ex); }
        finally
        {
            shell?.Jobs.Shutdown();
            shell?.Close();
            db?.Dispose();
            app.Shutdown(code);
        }
    }

    static async Task BatchSelection(Shell shell, Movie[] all)
    {
        Press(BatchButton(shell, "일괄 자막"));
        shell.UpdateLayout();
        Check(shell.SelectingCaptions && !BatchButton(shell, "자막 설정").IsEnabled, "empty selection cannot submit");
        var buttons = Children<Button>(shell.Tiles).Where(b => AutomationProperties.GetName(b).StartsWith("자막 작업 선택")).ToArray();
        Check(buttons.Length == 24, "one accessible selector on each card");
        Press(buttons[0]);
        shell.PickCaption(all[2], true);
        shell.PickCaption(all[5], false);
        Check(shell.SelectedCount == 4 && shell.PlayerWindow == null, "card click, range and individual selection never open playback");
        await Task.Delay(520);
        Snap(shell, "batch-select");
        shell.ChangeMode(true);
        shell.Width = 960;
        shell.Height = 630;
        await Task.Delay(430);
        Check(shell.SelectedCount == 4 && shell.SelectingCaptions, "selection survives grid to list and resize");
        Snap(shell, "batch-narrow");
        Press(BatchButton(shell, "결과 전체"));
        Check(shell.SelectedCount == 26, "select all crosses page boundary");
        shell.QueryBox.Text = "지중해";
        await Until(() => shell.VisibleItems.Count == 14, "narrowed search");
        Check(shell.SelectedCount == 26, "existing selection retained when filtering");
        Check(shell.CaptionShortcut(Key.A, ModifierKeys.Control) && shell.SelectedCount == 14, "Ctrl+A replaces selection with this search only");
        shell.Navigate(Section.All);
        Press(BatchButton(shell, "자막 없음"));
        Check(shell.SelectedCount == 23, "exclude films with linked subtitles");
        shell.Navigate(Section.Bookmarks);
        Press(BatchButton(shell, "결과 전체"));
        Check(shell.VisibleBookmarks.Count == 3 && shell.SelectedCount == 2, "two bookmarks in one film make only one job");
        Check(shell.CaptionShortcut(Key.Escape, ModifierKeys.None) && shell.SelectedCount == 0 && !shell.SelectingCaptions, "escape leaves selection");
        shell.Navigate(Section.All);
        shell.Width = 1310;
        shell.Height = 820;
        shell.ChangeMode(false);
        await Task.Delay(280);
        Check(shell.CaptionShortcut(Key.C, ModifierKeys.Control | ModifierKeys.Shift), "keyboard entry");
        foreach (int i in new[] { 0, 1, 2, 5 }) shell.PickCaption(all[i], false);

        var jobs = shell.Jobs;
        var gate = Gate();
        int active = 0, peak = 0;
        jobs.RunSpeech = async (job, progress, ct) =>
        {
            peak = Math.Max(peak, Interlocked.Increment(ref active));
            try
            {
                if (job.FilePath == all[1].FilePath && job.TranslateLines == null)
                {
                    progress.Report(new(45, "일본어 음성 인식 중", 2));
                    await gate.Task.WaitAsync(ct);
                }
                return await TestSpeech(job, progress, ct);
            }
            finally { Interlocked.Decrement(ref active); }
        };
        WithDialog(shell, "일괄 자막 설정", shell.ConfigureCaptionBatch, w =>
        {
            Snap(w, "batch-options");
            Press(BatchButton(w, "선택 목록 보기"));
            w.UpdateLayout();
            Check(Children<ListBox>(w.Body).Any(list => list.Items.Count == 4), "selection preview has exactly four movies");
            Press(w.Commands.Children.OfType<Button>().Last());
        });
        await Until(() => jobs.CurrentKey == all[1].Key && jobs.Percent == 27, "second film active after first translation");
        var queue = shell.queueWindow!;
        Check(!shell.SelectingCaptions && jobs.Items.Count == 4 && jobs.Items[0].State == CaptionState.Saved, "submitting creates a live list in display order");
        Check(Interactive(shell) && Interactive(queue) && queue.Owner == null, "queue leaves library native window enabled");
        await Task.Delay(220);
        Snap(queue, "batch-queue");
        Check(jobs.Enqueue([all[1], all[2], all[4], all[4]], JapaneseBatch) == 1 && jobs.Remaining == 4, "append and deduplicate running and waiting films");
        jobs.RemoveWaiting(jobs.Items[3]);
        Check(jobs.Items[3].State == CaptionState.Skipped && !jobs.Applies(all[5]), "exclude a waiting movie");
        queue.Close();
        Check(shell.queueWindow == null && jobs.Busy, "closing progress window does not cancel");
        shell.ShowCaptionQueue();
        jobs.TogglePause();
        gate.SetResult(true);
        await jobs.Completion;
        Check(jobs.Paused && jobs.Current == null && jobs.Remaining == 2 && jobs.Done == 3, "pause at boundary after saving both tracks");
        Check(shell.Db.PendingCaptions().Select(r => r.Key).SequenceEqual(new[] { all[2].Key, all[4].Key }), "only pending entries remain on disk in order");
        jobs.TogglePause();
        await jobs.Completion;
        Check(peak == 1 && !jobs.Busy && jobs.Done == 5 && jobs.RetryCount == 0, "strictly serial speech and translation workers");
        Check(all[0].Tracks.Count == 2 && all[0].Tracks[1].SourceFile == all[0].Tracks[0].File && all[0].Subtitle == all[0].Tracks[1].File,
            "source and Korean result linked and selected");
        Check(!shell.Db.PendingCaptions().Any(), "completed batch does not return on restart");
        shell.queueWindow!.Close();
    }

    static async Task BatchControls(Shell shell, Movie[] m)
    {
        var j = shell.Jobs;
        var full = JapaneseBatch with { SkipExisting = false };
        var gate = Gate();
        j.RunSpeech = async (job, p, ct) =>
        {
            if (job.FilePath == m[5].FilePath) await gate.Task.WaitAsync(ct);
            if (job.FilePath == m[7].FilePath && job.TranslateLines != null)
                return [new(0, 1, "순서 오류")];
            return await TestSpeech(job, p, ct);
        };
        Check(j.Enqueue([m[0], m[5], m[7], m[8]], JapaneseBatch) == 4, "new run clears only old results");
        await Until(() => j.CurrentKey == m[5].Key, "skip completed and reach cancellable item");
        j.SkipCurrent();
        await j.Completion;
        Check(j.Items.Select(t => t.State).SequenceEqual(new[] { CaptionState.Skipped, CaptionState.Stopped, CaptionState.Failed, CaptionState.Saved }),
            "skip existing, stop one, fail bad timing and continue");
        Check(j.Items[2].Request.ResumeTranslation && m[7].Tracks.Count == 1 && m[0].Tracks.Count == 2 && m[8].Tracks.Count == 2,
            "timing mismatch keeps original and no duplicate on skipped movie");
        string saved = m[7].Subtitle;
        j.RunSpeech = TestSpeech;
        Check(j.Retry() == 2, "retry failed and stopped only");
        await j.Completion;
        Check(j.RetryCount == 0 && m[7].Tracks.Count == 2 && m[7].Tracks.Last().SourceFile == saved, "retry translates saved original without recognizing it again");
        j.RunSpeech = async (job, p, ct) =>
        {
            await gate.Task.WaitAsync(ct);
            return await TestSpeech(job, p, ct);
        };
        j.Enqueue([m[10], m[11], m[12]], full);
        await Until(() => j.Current != null, "stoppable batch");
        shell.ShowCaptionQueue();
        var queue = shell.queueWindow!;
        WithDialog(queue, "일괄 자막 작업 중지", () => shell.StopBatch(queue), w =>
        {
            Check(Interactive(shell) && Interactive(queue) && queue.HasPrompt, "confirmation only guards the queue");
            Press(w.Commands.Children.OfType<Button>().Last());
        });
        await j.Completion;
        Check(!j.Busy && j.RetryCount == 3 && j.Items.All(t => t.State == CaptionState.Stopped)
            && !shell.Db.PendingCaptions().Any(), "explicit stop removes running and queued checkpoints");
        queue.Close();
        int calls = 0;
        j.RunSpeech = async (job, p, ct) =>
        {
            Interlocked.Increment(ref calls);
            if (job.TranslateLines != null) p.Report(new(100, "완료", 2, Untranslated: 1));
            return await TestSpeech(job, p, ct);
        };
        j.Enqueue([m[10]], full);
        await j.Completion;
        Check(j.Items.Single().State == CaptionState.Review && m[10].Tracks.Last().Label.Contains("원문 잔여"), "incomplete translations ask for review");
        var waiting = j.Items.Single();
        Check(waiting.Outcome is { HasReview: true, Waiting.Length: 0 }, "worker count without row numbers stays visible under review");
        var history = await OpenTestSheet(shell, "자막 작업 기록", shell.ReportList);
        Children<ComboBox>(history.Body).First().SelectedIndex = 1;
        Children<TextBox>(history.Body).First().Text = m[10].DisplayTitle;
        history.UpdateLayout();
        Press(BatchButton(history, "검수 완료"));
        Check(waiting is { State: CaptionState.Saved, Status: "검수 완료", Outcome.Reviewed: true } &&
            !j.Summary.Contains("검수 대기") && shell.Db.Reports(m[10].Key).Single(r => r.Id == waiting.Outcome.Id).Reviewed,
            "history approval also clears the live queue and preserves its count");
        history.Close();
        await Until(() => !shell.HasPrompt, "close updated history");
        j.Enqueue([m[10]], JapaneseBatch);
        await j.Completion;
        Check(calls == 4, "review results remain eligible for full recognition");
        j.RunSpeech = TestSpeech;
        var external = m[3].Subtitle;
        var bytes = File.ReadAllBytes(external);
        var only = JapaneseBatch with { TranslateOnly = true };
        j.Enqueue([m[11], m[3]], only);
        await j.Completion;
        Check(j.Items[0].State == CaptionState.Failed && j.Items[1].State == CaptionState.Saved, "missing original does not stop other translations");
        Check(m[3].Tracks.Last().SourceFile == external && File.ReadAllBytes(external).SequenceEqual(bytes), "external SRT bytes never overwritten");
        j.Enqueue([m[3]], only);
        await j.Completion;
        Check(j.Items.Single().State == CaptionState.Skipped && m[3].Tracks.Count == 2, "selected translation resolves to source");
        string japanese = m[9].Subtitle;
        string korean = Path.ChangeExtension(m[9].FilePath, "ko.srt");
        Subs.Export(korean, SampleKo);
        m[9].Attach("외부 자막", korean);
        shell.Db.Save(m[9]);
        j.Enqueue([m[9]], only);
        await j.Completion;
        Check(j.Items.Single().State == CaptionState.Saved && m[9].Tracks.Last().SourceFile == japanese &&
              Subs.Read(korean).Select(c => c.Text).SequenceEqual(SampleKo.Select(c => c.Text)),
              "prefer Japanese sidecar for translation even with Korean playback selected");
        var partial = shell.Db.SaveCaptionCopy(m[12], SampleJa, "ja");
        m[12].Attach("일본어 원문   ·   00:00부터 일부", partial);
        shell.Db.Save(m[12]);
        j.Enqueue([m[12]], only);
        await j.Completion;
        Check(m[12].Tracks.Last().Label.Contains("일부"), "translation of a one-minute preview is not marked complete");
        j.Enqueue([m[12]], JapaneseBatch);
        await j.Completion;
        Check(j.Items.Single().State == CaptionState.Saved && m[12].Tracks.Count == 4, "full batch does not skip a preview translation");
        var original = JapaneseBatch with { Korean = false };
        j.Enqueue([m[0], m[11]], original);
        await j.Completion;
        Check(j.Items[0].State == CaptionState.Skipped && m[11].Tracks.Count == 1, "recognition only checks matching language");
        j.Enqueue([m[11]], original with { Language = "en" });
        await j.Completion;
        Check(m[11].Tracks.Count == 2 && m[11].Tracks[1].Label.StartsWith("영어 원문"), "different language is not skipped");
        j.Clear();
    }

    static async Task BatchRecovery(Library db, Movie[] m)
    {
        var gate = Gate();
        var j = new CaptionTasks(db);
        j.RunSpeech = async (job, p, ct) =>
        {
            if (job.TranslateLines != null) await gate.Task.WaitAsync(ct);
            return await TestSpeech(job, p, ct);
        };
        j.Enqueue([m[13], m[14]], JapaneseBatch);
        await Until(() => j.Current?.Request.ResumeTranslation == true, "speech checkpoint before translation");
        j.Shutdown();
        await j.Completion;
        var source = m[13].Subtitle;
        using var reopened = new Library();
        var resume = new CaptionTasks(reopened);
        var entries = reopened.PendingCaptions().ToArray();
        Check(entries.Length == 2 && entries[0].Source == source && entries[0].ResumeTranslation && !entries[1].ResumeTranslation,
            "restart preserves both stage and order");
        Check(resume.Paused && resume.Current == null && resume.Remaining == 2, "restart waits for explicit resume");
        int calls = 0;
        resume.RunSpeech = (job, p, ct) =>
        {
            Interlocked.Increment(ref calls);
            return TestSpeech(job, p, ct);
        };
        resume.TogglePause();
        await resume.Completion;
        var tracked = reopened.FindMovie(m[13].Key)!;
        Check(calls == 3 && tracked.Tracks.Count == 2 && tracked.Tracks[1].SourceFile == source, "resume first translation and second recognition plus translation");
        Check(!db.PendingCaptions().Any() && !resume.Busy, "no residual queue rows");
        db.QueueCaptions([CaptionRequest.For(m[20], JapaneseBatch)]);
        var suspended = new CaptionTasks(db);
        suspended.Enqueue([m[21]], JapaneseBatch);
        Check(suspended.Paused && suspended.Remaining == 2 && suspended.Label.Contains("2개"), "adding work to a restored list respects pause");
        suspended.RemoveWaiting(suspended.Items[0]);
        Check(suspended.Label.Contains("1개") && db.PendingCaptions().Single().Key == m[21].Key, "waiting list and resume count agree");
        suspended.RemoveWaiting(suspended.Items[1]);
        Check(!suspended.Busy && !db.PendingCaptions().Any(), "removing last paused item unblocks single jobs");
        db.QueueCaptions([CaptionRequest.For(m[15], JapaneseBatch) with { Stamp = 1 }, CaptionRequest.For(m[16], JapaneseBatch)]);
        var changed = new CaptionTasks(db) { RunSpeech = TestSpeech };
        changed.TogglePause();
        await changed.Completion;
        Check(changed.Items[0].State == CaptionState.Failed && changed.Items[1].State == CaptionState.Saved, "reject stale video snapshots and continue");
    }

    static async Task RealBatch(Shell shell, Movie[] m)
    {
        string path = Path.Combine(outdir, "두 개의 음성.mkv");
        await RunSceneFF("-i", m[17].FilePath, "-f", "lavfi", "-i", "anullsrc=channel_layout=stereo:sample_rate=44100",
            "-map", "0:v", "-map", "1:a", "-map", "0:a", "-metadata:s:a:0", "language=eng", "-metadata:s:a:1", "language=jpn",
            "-c:v", "copy", "-c:a", "aac", "-shortest", path);
        var tracks = new List<string>();
        await Media.Probe(path, CancellationToken.None, tracks);
        var job = JapaneseBatch.Job(path);
        Check(tracks.Count == 2 && Speech.SelectAudio(job, tracks) == 1 && Speech.SelectAudio(job with { Language = "zh" }, tracks) == 0,
            "actual audio metadata chooses Japanese channel and falls back to first");
        var info = new FileInfo(path);
        var dual = new Movie { Title = "두 개의 음성", FilePath = path, Size = info.Length, Stamp = info.LastWriteTimeUtc.Ticks };
        shell.Db.Import([dual]);
        var j = shell.Jobs;
        j.RunSpeech = Speech.Run;
        Check(j.Enqueue([dual, m[17]], JapaneseBatch) == 2, "submit real offline batch");
        await j.Completion;
        foreach (var t in j.Items) Log(t.Title + " " + t.Status + " " + t.Detail);
        foreach (var film in new[] { dual, m[17] })
        {
            Check(film.Tracks.Count == 2, "two real tracks for " + film.DisplayTitle);
            var ja = Subs.Read(film.Tracks[0].File);
            var ko = Subs.Read(film.Tracks[1].File);
            Check(ja.Count > 0 && ja.Any(s => s.Text.Any(c => c >= 'ぁ' && c <= 'ヿ')) && ko.Any(s => s.Text.Any(c => c >= '가' && c <= '힣')),
                "Japanese speech and Korean output");
            Check(CaptionTasks.SameTimes(ja, ko), "translation preserved every subtitle timestamp");
        }
        string vtt = Path.ChangeExtension(m[18].FilePath, "ja.vtt");
        Subs.Export(vtt, SampleJa);
        m[18].Attach("일본어", vtt);
        shell.Db.Save(m[18]);
        var bytes = File.ReadAllBytes(vtt);
        j.Enqueue([m[18], m[6]], JapaneseBatch with { TranslateOnly = true });
        await j.Completion;
        Check(j.Items.All(t => t.State == CaptionState.Saved) && m[18].Tracks[1].SourceFile == vtt &&
              m[6].Tracks[1].SourceFile == m[6].Tracks[0].File && File.ReadAllBytes(vtt).SequenceEqual(bytes),
              "batch translates linked VTT and SRT without modifying source");
        Check(new[] { m[6], m[18] }.All(f => CaptionTasks.SameTimes(SampleJa, Subs.Read(f.Subtitle))), "SRT and VTT timecodes kept");
        j.Enqueue([m[19]], JapaneseBatch with { Audio = 2 });
        await j.Completion;
        Check(j.Items[0].State == CaptionState.Failed && m[19].Tracks.Count == 0, "missing explicit audio fails instead of using the wrong channel");
        j.Clear();
    }

    static async Task BatchWindows(Shell shell, Movie[] m)
    {
        shell.OpenMovie(m[17]);
        var v = shell.PlayerWindow!;
        await Until(() => v.engine?.Loaded == true, "nonblocking player loaded", 14000);
        var engine = v.engine!;
        Check(Interactive(v) && Interactive(shell) && v.Owner == null && !shell.HasPrompt, "player does not own, disable or cover the library as a dialog");
        engine.Paused = false;
        double before = engine.Time;
        shell.WindowState = WindowState.Minimized;
        await Until(() => engine.Time > before + .22, "media clock advances with library minimized");
        Check(shell.WindowState == WindowState.Minimized && v.WindowState != WindowState.Minimized && Interactive(v), "independent minimize on main");
        shell.BringBack();
        v.WindowState = WindowState.Minimized;
        await Task.Delay(120);
        Check(Interactive(shell) && shell.WindowState != WindowState.Minimized, "main restored independently");
        shell.OpenMovie(m[17]);
        Check(shell.PlayerWindow == v && v.WindowState != WindowState.Minimized, "reopen same film returns to original player");
        v.PlaybackHelp();
        v.PlaybackHelp();
        var help = v.OwnedWindows.OfType<Sheet>().Single(w => w.Title == "재생 단축키");
        Check(!v.HasPrompt && Interactive(help) && Interactive(v), "shortcut guide is a single nonblocking window");
        engine.Paused = true;
        SendSeekKey(v, Key.Space);
        Check(!engine.Paused, "playback remains controllable under the shortcut guide");
        help.Close();
        WithDialog(v, "시간으로 이동", v.JumpToTime, w =>
        {
            Check(Interactive(shell) && Interactive(v) && v.HasPrompt, "player dialog leaves library enabled");
            shell.WindowState = WindowState.Minimized;
            Check(shell.WindowState == WindowState.Minimized && v.WindowState != WindowState.Minimized, "main minimizes while overlay is open");
            shell.BringBack();
            shell.QueryBox.Text = "지중해";
            shell.Refresh();
            Check(shell.VisibleItems.Count == 14, "library search remains usable under playback overlay");
            shell.Navigate(Section.All);
        });
        Check(!v.HasPrompt, "prompt releases only its parent");
        shell.ToggleCaptionSelection();
        shell.PickCaption(m[1], false);
        WithDialog(shell, "일괄 자막 설정", shell.ConfigureCaptionBatch, w =>
        {
            Check(shell.HasPrompt && Interactive(v) && Interactive(shell), "settings never disables the player or system buttons");
            engine.Paused = true;
            SendSeekKey(v, Key.Space);
            Check(!engine.Paused, "player hotkey while library settings open");
            shell.WindowState = WindowState.Minimized;
            Check(shell.WindowState == WindowState.Minimized && v.IsVisible, "parent can minimize with its own prompt");
            shell.BringBack();
        });
        shell.ToggleCaptionSelection();
        shell.OpenMovie(m[0], captions: true);
        var next = shell.PlayerWindow!;
        await Until(() => next.engine?.Loaded == true && next.cues.Count > 0, "replace previous player with subtitle editor", 14000);
        Check(!v.IsVisible && next != v && next.Owner == null, "switching leaves only one playback engine");
        next.SetEditor(0);
        next.words.Text = "편집 중인 대사";
        Check(next.HasCaptionDraft, "unsaved edit before background job");
        string selected = m[0].Subtitle;
        shell.Jobs.RunSpeech = TestSpeech;
        shell.Jobs.Enqueue([m[0]], JapaneseBatch with { SkipExisting = false });
        await shell.Jobs.Completion;
        Check(m[0].Subtitle == selected && next.HasCaptionDraft && next.words.Text == "편집 중인 대사", "new tracks leave active edit and playback selection intact");
        next.TestQuiet = false;
        try
        {
            WithDialog(next, "저장하지 않은 자막", () => shell.OpenMovie(m[1]), w =>
            {
                Check(Interactive(shell), "library active while deciding on draft");
                Press(w.Commands.Children.OfType<Button>().First());
            });
            Check(shell.PlayerWindow == next && next.HasCaptionDraft && next.IsVisible, "cancel keeps existing playback and draft");
        }
        finally { next.TestQuiet = true; }
        next.SaveEditor();
        shell.ShowCaptionQueue();
        Check(Interactive(shell.queueWindow!) && Interactive(shell) && Interactive(next), "three independent enabled windows");
    }
}
#endif

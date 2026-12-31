#if AUDIT
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using System.Windows.Automation;

namespace MoaPlay;

public static partial class UiAudit
{
    static Movie DemoClip(string name, string folder, int n)
    {
        string source = Path.Combine(AppContext.BaseDirectory, "Sample", "바다로 가는 기차.mp4");
        var file = Path.Combine(folder, name + ".mp4");
        File.Copy(source, file);
        File.SetLastWriteTimeUtc(file, new DateTime(2020, 12, 9, 18, 0, n, DateTimeKind.Utc));
        var info = new FileInfo(file);
        return new() { FilePath = file, Title = name, Size = info.Length, Stamp = info.LastWriteTimeUtc.Ticks, Duration = 12 };
    }

    public static async void AutomationRun(App app)
    {
        if (!Path.IsPathFullyQualified(outdir) || Directory.Exists(Paths.Root)) { app.Shutdown(2); return; }
        app.DispatcherUnhandledException += (_, e) => { Log("UNHANDLED " + e.Exception); e.Handled = true; app.Shutdown(4); };
        int code = 1;
        try
        {
            Paths.Init();
            using var db = new Library();
            db.Settings.AutoCatalog = db.Settings.Preview = false;
            db.Settings.Muted = db.Settings.Cpu = true;
            db.Settings.Lang = "ja";
            db.Settings.ContextRadius = 2;
            foreach (var (mode, variable) in new[] { (TranslationMode.Anis, "MOAPLAY_TEST_ANIS"), (TranslationMode.Hy7, "MOAPLAY_TEST_HY7") })
                if (Environment.GetEnvironmentVariable(variable) is { Length: > 0 } file)
                    db.SetLinkedModel(mode, CaptionLink.Inspect(mode, file));
            var film = DemoClip("창가에 비친 여름", outdir, 1);
            string ja = Path.ChangeExtension(film.FilePath, "ja.srt");
            Cue[] lines = [new(.5, 1.8, "朝の海です。"), new(2.1, 3.7, "9時の電車です。"),
                new(4, 5.7, "海が見えます。"), new(6, 7.7, "もうすぐ着きます。"), new(8.1, 9.5, "窓を開けてください。")];
            Subs.Export(ja, lines);
            film.Attach("일본어 원문", ja);
            film.Actors = ["윤서진"];
            db.Import([film]);
            film = db.FindMovie(film.Key)!;
            var shell = new Shell(db);
            Hide(shell);
            shell.Show();
            await Until(() => shell.VisibleItems.Count == 1, "automation library opened");
            var settings = new CaptionOptions(shell, db.Settings, false, [], -1, [film]);
            var opts = await OpenTestSheet(shell, "일괄 자막 설정", () => settings.Window.ShowForm());
            settings.Preset.SelectedIndex = 1;
            Check(settings.Batch() is
            {
                Recognition: RecognitionMode.Fast, Translation: TranslationMode.Dialogue,
                Korean: true, Plan: null
            }, "fast preset");
            settings.Preset.SelectedIndex = 2;
            Check(settings.Batch() is { Language: "ja", Translation: TranslationMode.Anis, Plan: null }, "balanced preset");
            settings.Preset.SelectedIndex = 3;
            Check(settings.Batch() is
            {
                Recognition: RecognitionMode.Large, Translation: TranslationMode.Anis,
                Plan.Second: TranslationMode.Hy7, Plan.Third: null
            }, "quality preset");
            settings.Preset.SelectedIndex = 4;
            Check(settings.Batch() is { Valid: true, Plan.Repair: true, Plan.Third: not null } &&
                settings.Power?.Choice == BatchPowerOff.Off, "overnight preset never grants OS shutdown permission");
            Snap(opts, "overnight");
            settings.Translation.SelectedIndex = 4;
            Check(settings.Preset.SelectedIndex == 0 && !settings.Batch().Valid, "duplicate model rejected");
            settings.Second.SelectedIndex = 3;
            Check(settings.Batch().Valid && settings.Batch().Plan?.Second == TranslationMode.Anis,
                "custom reversed model order");
            opts.Close();
            await CheckRepair(film);
            TestPreferences(db, film);
            db.PutLocal("style", new TranslationStyle(true));
            var report = await CheckQuality(shell, film, lines);
            Check(Subs.Read(ja).SequenceEqual(lines), "original file is untouched after several passes");
            await CheckThirdPass(shell, lines);
            await CheckDraft(shell, film, report);
            await SampleHistory(shell, film);
            await CheckEditedReviews(shell);
            shell.Close();
            Log("PASS");
            code = 0;
        }
        catch (Exception ex) { Log("FAILED " + ex); }
        finally { app.Shutdown(code); }
    }

    static void TestPreferences(Library db, Movie film)
    {
        var common = db.Settings.TranslationTerms;
        db.PutLocal("film-terms", new TranslationTerm[] { new("海", "바닷가") }, film.Key);
        string actor = film.ActorLines().Single().Key;
        db.PutLocal("actor-terms", new TranslationTerm[] { new("海", "바다"), new("駅", "기차역") }, "", actor);
        var scoped = db.TermsFor(film);
        Check(scoped.First(t => t.Source == "海").Preferred == "바닷가" && scoped.Any(t => t.Preferred == "기차역") &&
            db.TermsFor(new Movie()).Length == common.Count, "per-film vocabulary overrides actor and common rules without leakage");
        db.DeleteLocal("film-terms", film.Key);
        db.DeleteLocal("actor-terms", "", actor);
        var history = new SelectionHistory();
        var prefs = new TranslationProfile(new(true, 1, 1), history);
        Check(!db.Profile().Style.Learn && prefs.Style.Instruction.Contains("polite"), "learning defaults off and style prompts are explicit");
        foreach (int i in Enumerable.Range(0, 3))
        {
            history.Add(2, TranslationMode.Hy7, [TranslationMode.Anis, TranslationMode.Hy7]);
            history.Remember("海が見えます", "바다가 보여요");
        }
        Check(prefs.Recommend(2) == TranslationMode.Hy7 && prefs.Recommend(3) == null &&
            history.Rate(2, TranslationMode.Anis) == new ChoiceRate(3, 0) && history.Expressions.Single().Count == 3,
            "model acceptance, suggestions and dialogue types kept separate");
        Check(prefs.Score("海が見えます", "바다가 보여요", CaptionModels.Name(TranslationMode.Hy7)) >
            prefs.Score("海が見えます", "바다가 보여요", CaptionModels.Name(TranslationMode.Anis)), "preferences break safe ties");
    }

    static async Task CheckRepair(Movie film)
    {
        Cue[] src = [new(.2, 1.5, "海が見えます。"), new(3.8, 4, "ええ"), new(5, 6, "行こう"),
            new(6, 7, "行こう"), new(7, 8, "行こう"), new(8.1, 9, "字幕提供")];
        var spots = SpeechRepair.Inspect(src, [new SpeechWindow(0, 10, [new(.2, 1.5), new(1.7, 3.3)])
            { Noise = [new(.4, 1.2)] }], "ja");
        Check(spots.Count(s => s.Reason.Contains("반복")) == 3 && spots.Any(s => s.Reason.Contains("대사 길이")) &&
            spots.Any(s => s.Reason.Contains("원문 확인")) && spots.Any(s => s.Index < 0) &&
            spots.Any(s => s.Reason.Contains("배경음") && !s.Certain), "timing, gaps, repetition, noise and suspicious source are independent");
        var changes = SpeechRepair.Propose(src, [.. spots],
            [new(.25, 1.25, "風が強い。"), new(1.9, 3, "青い海。"), new(3.55, 4.3, "ええ")], "ja", 0).ToArray();
        var result = SpeechRepair.Apply(src, SpeechRepair.Suggested(src, changes));
        Check(result.Source.Length == src.Length + 1 && result.Source[0] == src[0] && result.OldRows[1] == -1 &&
            result.Changed.SequenceEqual([1]) && result.Details.Length == 2, "noise-only preserved, only inserted text needs translation, timing anchored");
        var clash = new SpeechChange(spots.Single(s => s.Index == 1), new(2.85, 4.3, "おはよう"), true);
        var conflict = new SpeechRecheck([clash.Spot, spots.Single(s => s.Index < 0)], [.. changes.Where(c => c.Spot.Index < 0), clash]);
        var intact = SpeechRepair.Apply(src, SpeechRepair.Suggested(src, conflict.Choices));
        Check(intact.Source.SequenceEqual(src) && conflict.Unresolved(intact).Any(r => r.Index == 1),
            "conflicting rechecks leave the source untouched and go to review");
        var job = JapaneseBatch.Job(film.FilePath);
        var check = await SpeechRecheck.Analyze(job, src, 0, false, new Progress<double>(), default, (clip, progress, token) =>
        {
            Check(clip is
            {
                Recognition: RecognitionMode.Detailed, Detect: false, Enhance: true, Offset: > 0,
                Length: < 7, Resume: null, AudioResume: null
            }, "targeted recognition isolates enhanced audio");
            return Task.FromResult(new List<Cue> { new(6.02, 6.95, "着いたよ。") });
        }, selected: 3);
        Check(check.Choices.Single().Proposal.Text == "着いたよ。" && !check.Choices.Single().Suggested, "manual repair compares before replacing");
    }

    static async Task<CaptionReport> CheckQuality(Shell shell, Movie film, Cue[] rows)
    {
        var db = shell.Db;
        var jobs = shell.Jobs;
        var plan = new PassPlan(TranslationMode.Context, Check: ReviewIssue.Original | ReviewIssue.Numbers);
        var options = JapaneseBatch with { TranslateOnly = true, Plan = plan };
        int total = 0, sparse = 0;
        var used = new List<SpeechJob>();
        string[] ko = ["아침 바다예요.", "8시 기차예요.", "海が見えます。", "곧 도착합니다.", "창문을 열어 주세요."];
        jobs.RunSpeech = (job, progress, token) =>
        {
            lock (used) used.Add(job);
            var lines = job.TranslateLines!;
            if (job.Translation == TranslationMode.Dialogue)
            {
                total++;
                return Task.FromResult(lines.Select((c, i) => c with { Text = ko[i] }).ToList());
            }
            sparse++;
            if (sparse == 1) throw new IOException("테스트용 모델 준비 실패");
            return Task.FromResult(lines.Select((c, i) => c with { Text = i == 0 ? "9시 기차예요." : c.Text }).ToList());
        };
        Check(jobs.Enqueue([film], options) == 1, "quality pass queued");
        await jobs.Completion;
        var failed = db.Reports().Single();
        Log(failed.Detail);
        Check(failed.State == CaptionState.Failed && failed.Request.Primary != null &&
            File.Exists(failed.First) && film.Tracks.Count == 2 && db.PendingCaptions().Count() == 0, "second model failure keeps playable first translation");
        Check(jobs.RetryHistory([failed]) == 1, "retry selected report");
        await jobs.Completion;
        var saved = db.Reports().First();
        Check(total == 1 && sparse == 2 && used[^1].TranslateLines!.SequenceEqual(rows[1..3]) &&
            used[^1].SelectedContext![0].Before.Contains("朝の海") && used[^1].SelectedContext![1].After.Contains("窓を"),
            "retry skips full translation and context comes from complete source");
        Check(saved is { Total: 5, Retried: 2, Replaced: 1, HasReview: true } && saved.Waiting.Single().Index == 2 &&
            film.Tracks.Count == 3 && saved.Track == film.Subtitle && saved.First == failed.First &&
            Subs.Read(saved.First)[1].Text == ko[1] && Subs.Read(saved.Track)[1].Text == "9시 기차예요.", "original, first and improved copies plus accurate pending count");
        var history = await OpenTestSheet(shell, "자막 작업 기록", () => Press(BatchButton(shell, "자막 작업 기록")));
        Snap(history, "caption-history");
        var combo = Children<ComboBox>(history.Body).First();
        combo.SelectedIndex = 1;
        history.UpdateLayout();
        Check(BatchButton(history, "미확인 1줄").IsEnabled && Children<Button>(history.Body).All(b => b.Content as string != "다시 시도"),
            "history filter isolates unfinished reviews");
        history.Close();
        return saved;
    }

    static async Task CheckThirdPass(Shell shell, Cue[] rows)
    {
        var seen = new List<SpeechJob>();
        var jobs = shell.Jobs;
        jobs.RunSpeech = (part, p, ct) =>
        {
            seen.Add(part);
            var result = part.TranslateLines!.Select(c => c.Start == rows[1].Start ? c with { Text = "9시 기차예요." } :
                part.Translation == TranslationMode.Dialogue ? c with { Text = "바다가 보여요." } : c).ToList();
            return Task.FromResult(result);
        };
        var job = JapaneseBatch.Job("") with { Translation = TranslationMode.Anis };
        var initial = new[] { "아침 바다예요.", "8시 기차예요.", rows[2].Text, "곧 도착합니다.", "창문을 열어 주세요." };
        using var gate = new CaptionGate();
        var pass = new PassPlan(TranslationMode.Context, TranslationMode.Dialogue, ReviewIssue.Numbers | ReviewIssue.Original);
        var result = await jobs.Refine(job, rows, rows.Select((c, i) => c with { Text = initial[i] }).ToArray(), pass,
            [], shell.Db.Profile(), gate, default);
        Check(seen.Count == 2 && seen[0].TranslateLines!.SequenceEqual(rows[1..3]) &&
            seen[1].TranslateLines!.SequenceEqual(rows[2..3]) && result.Waiting.Length == 0 &&
            result.Replaced == 2 && result.Candidates.Length == 3, "third pass sees only unresolved rows and retains first two votes");
        seen.Clear();
        await jobs.Refine(job, rows, result.Result, pass, [], shell.Db.Profile(), gate, default);
        Check(seen.Count == 0, "clean translation never invokes secondary models");
        jobs.RunSpeech = Speech.Run;
    }

    // A fictional library for the guide, separate from the failure-injection screen.
    static async Task SampleHistory(Shell shell, Movie film)
    {
        var db = shell.Db;
        db.DeleteLocal("reports");
        string[] names = ["안개 낀 아침", "기차역에서", "오늘의 산책"];
        for (int i = 0; i < names.Length; i++)
        {
            var clip = DemoClip(names[i], outdir, 20 + i);
            db.Import([clip]);
            var request = CaptionRequest.For(clip, JapaneseBatch with
            {
                Translation = TranslationMode.Anis,
                Plan = new(TranslationMode.Hy7)
            });
            int left = i == 1 ? 0 : 3 - i;
            db.SaveReport(new CaptionReport(Guid.NewGuid().ToString("N"), DateTime.UtcNow.AddHours(-1 - i), request, clip.DisplayTitle)
            {
                State = left == 0 ? CaptionState.Saved : CaptionState.Review,
                Seconds = 620 + 137 * i,
                Total = 603 + i * 180,
                Retried = 26 + i * 11,
                Replaced = 26 + i * 11 - left,
                Waiting = Enumerable.Range(1, left).Select(x => new ReviewLine(4 * x, ReviewIssue.Numbers)).ToArray(),
                Track = film.Subtitle,
                Models = ["Whisper large-v3", "ANIS GeTrans 0.2", "Hy-MT3 7B"]
            });
        }
        var view = await OpenTestSheet(shell, "자막 작업 기록", shell.ReportList);
        Snap(view, "history-guide");
        view.Close();
    }

    static async Task<TranslationCompare> OpenComparison(Viewer viewer, Action start)
    {
        _ = viewer.Dispatcher.BeginInvoke(DispatcherPriority.Background, start);
        TranslationCompare? Current() => Application.Current.Windows.OfType<TranslationCompare>()
            .FirstOrDefault(w => w.Owner == viewer && w.IsVisible);
        await Until(() => Current() != null, "review window opens");
        return Current()!;
    }
    static async Task CheckDraft(Shell shell, Movie film, CaptionReport report)
    {
        var db = shell.Db;
        // The movie can be showing a different track when a batch completes.
        // The result button must open this exact report, not that track.
        film.Subtitle = report.First;
        db.Save(film);
        shell.ShowCaptionQueue();
        var queue = shell.queueWindow!;
        queue.List.SelectedItem = shell.Jobs.Items.Single(t => t.Outcome.Id == report.Id);
        await Task.Delay(120);
        Press(Children<Button>(queue).Single(b => b.Content as string is "자막 열기" or "검수 열기"));
        await Until(() => shell.PlayerWindow?.engine?.Loaded == true, "open queued movie", 16000);
        var viewer = shell.PlayerWindow!;
        await Until(() => viewer.HasPrompt && film.Subtitle == report.Track && viewer.cues.Count == 5,
            "queue opens pending translation instead of the last selected track", 5500);
        var w = Application.Current.Windows.OfType<TranslationCompare>().Single(c => c.Owner == viewer && c.IsVisible);
        Check(w.Filter!.SelectedIndex == TranslationCompare.PendingFilter &&
            Children<TextBlock>(w).Any(t => t.Text == "海が見えます。"), "open only report's unresolved lines");
        var blind = Children<CheckBox>(w).Single(x => x.Content as string == "블라인드");
        ReviewChange(blind, true);
        Check(w.Blind && w.Choices.Values.All(x => !x.IsVisible) &&
            Children<TextBlock>(w).Any(t => t.IsVisible && t.Text == "후보 A"), "blinded columns hide model names");
        int calls = 0;
        w.RunSpeech = (job, p, token) =>
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult(job.TranslateLines!.Select(c => c with { Text = "푸른 바다가 보여요." }).ToList());
        };
        await w.Compare();
        Check(calls > 0 && w.Results.Count == calls, "compare marked lines with available engines");
        Snap(w, "blind");
        ReviewChange(blind, false);
        var choice = new ReviewDraft.Choice(CaptionModels.Name(TranslationMode.Dialogue), "푸른 바다가 보여요.");
        w.Choose(2, choice);
        Check(w.Draft!.Count == 1 && db.Recent<DraftIndex>("draft-index").Single().Line == 2, "pick is durable immediately");
        w.Step(false);
        Check(w.Draft.Count == 0 && db.Recent<DraftIndex>("draft-index").Single().Changed == 0, "undo saves empty state");
        w.Step(true);
        Check(w.Draft.Picked(2) == choice, "redo recovers exact selection");
        var keep = await OpenTestSheet(w, "번역 검수 이어하기", w.Close);
        Press(BatchButton(keep, "초안 유지 후 닫기"));
        await Until(() => !viewer.HasPrompt, "close with draft");
        using (var reopened = new Library())
            Check(reopened.Recent<DraftIndex>("draft-index").Single().Changed == 1, "second connection sees draft");
        w = await OpenComparison(viewer, () => Press(BatchButton(viewer, "번역 검수")));
        Check(w.Resumed && w.Draft!.Picked(2) == choice, "reopen restores choices and relative row");
        w.Filter!.SelectedIndex = TranslationCompare.All;
        Press(BatchButton(w, "선택 해제"));
        w.RunSpeech = (job, p, token) => { Interlocked.Increment(ref calls); throw new Exception("cached run must not execute"); };
        w.Filter.SelectedIndex = TranslationCompare.Changed;
        Press(BatchButton(w, "범위 전체 선택"));
        int before = calls;
        await w.Compare();
        Check(calls == before && w.Results.Count > 0, "same model, style and source settings reuse candidates across windows");
        var live = await OpenTestSheet(shell, "자막 작업 기록", shell.ReportList);
        Children<ComboBox>(live.Body).First().SelectedIndex = 1;
        bool Has(Sheet sheet, string hint) => Children<TextBlock>(sheet.Body).Any(t => t.Text.Contains(hint));
        Check(Has(live, "검수 대기 1"), "live history shows the open review");
        Press(BatchButton(w, "새 자막 저장 및 적용"));
        await Until(() => Has(live, "검수 대기 0") && Has(live, "여기에 표시할 항목이 없습니다."),
            "saving while history is visible removes the completed entry");
        live.Close();
        await Until(() => !viewer.HasPrompt && viewer.cues[2].Text == choice.Text, "commit stored picks");
        var done = db.Reports(film.Key).First(r => r.Id == report.Id);
        Check(done.Reviewed && done.Track == film.Subtitle && !db.Recent<DraftIndex>("draft-index").Any() &&
            db.Profile().History.Expressions.Any(item => item.Preferred == choice.Text), "review, report, draft and local expression update together");
        Check(shell.Jobs.Items.Single(t => t.Outcome.Id == report.Id) is { State: CaptionState.Saved, Outcome.Reviewed: true }
            && !shell.Jobs.Summary.Contains("검수 대기"), "saving a review updates both the queue and the report");
        queue.Close();
        await CheckViewerActions(shell, viewer);
        viewer.Close();
    }

    static async Task CheckViewerActions(Shell shell, Viewer viewer)
    {
        var player = viewer.engine!;
        var film = viewer.Movie;
        var db = shell.Db;
        viewer.Go(.9);
        await Until(() => Math.Abs(player.Time - .9) < .12, "seek to first line");
        await viewer.ReviewKey(Key.R);
        Log($"subtitle tracks {player.Get("sid")} / {player.Get("secondary-sid")}");
        Check(int.TryParse(player.Get("secondary-sid"), out _) && player.Get("sid") != player.Get("secondary-sid"),
            "mpv assigned distinct primary and secondary tracks");
        await viewer.ReviewKey(Key.R);
        Check(!int.TryParse(player.Get("secondary-sid"), out _), "secondary hidden independently");
        var help = await OpenTestSheet(viewer, "재생 단축키", viewer.PlaybackHelp);
        Snap(help, "player-keys");
        help.Close();
        var look = await OpenTestSheet(viewer, "자막 표시 설정", viewer.SubtitleSettings);
        var font = Children<Slider>(look).First(s => s.Maximum == 96);
        font.Value = 44;
        Snap(look, "subtitle-style");
        Press(BatchButton(look, "저장"));
        Check(db.Local<SubtitleLook>("subtitle-style") is { Size: 44 } && player.Number("sub-font-size") == 44, "saved and displayed subtitle size");
        var picture = await OpenTestSheet(viewer, "화면과 자막 설정", viewer.ViewSettings);
        Children<ComboBox>(picture.Body).Single().SelectedIndex = 3;
        Snap(picture, "picture");
        Press(BatchButton(picture, "설정 저장"));
        Check(db.Local<Picture>("picture") is { Brightness: 6, Gamma: 14 } && player.Number("brightness") == 6, "picture preset applied and stored");
        viewer.Zoom(1);
        Check(player.Number("video-zoom") == 1, "real video zoom");
        viewer.Zoom(0);
        double width = viewer.Width;
        viewer.ToggleMini();
        await Task.Delay(150);
        Snap(viewer, "mini-player");
        Check(viewer.Topmost && viewer.Mini && viewer.ActualWidth < 500 && viewer.ActualHeight < 400, "compact always-on-top mode");
        viewer.ToggleMini();
        Check(!viewer.Mini && viewer.Width == width && !viewer.Topmost, "mini mode restores window and panel");
        (await OpenTestSheet(viewer, "자막 도구", viewer.SubtitleTools)).Close();
        var preferences = await OpenTestSheet(viewer, "번역 선호 설정", () => TranslationPreferences.Show(viewer, db, film));
        Snap(preferences, "preference");
        preferences.Close();
        var sync = await OpenTestSheet(viewer, "구간별 자막 싱크", viewer.SectionSync);
        Snap(sync, "drift");
        sync.Close();
        var tools = await OpenTestSheet(viewer, "자막 도구", viewer.SubtitleTools);
        var recheck = await OpenTestSheet(viewer, "음성 구간 재인식", () => Press(BatchButton(tools, "부분 재인식")));
        Snap(recheck, "repair");
        recheck.Close();
        player.Paused = false;
        await Until(() => player.Time > 1.05, "playing before privacy switch");
        PrivacyScreen.Toggle();
        await Task.Delay(250);
        Check(PrivacyScreen.Hidden && !viewer.IsVisible && !shell.IsVisible && player.Paused, "privacy hides both windows and pauses");
        PrivacyScreen.Toggle();
        await Until(() => viewer.IsVisible && shell.IsVisible && !PrivacyScreen.Hidden && viewer.engine == player && player.Paused, "restore without resuming");
        viewer.Go(1);
        await Until(() => Math.Abs(player.Time - 1) < .12, "first line for playback pin");
        await viewer.ReviewKey(Key.Q);
        await viewer.ReviewKey(Key.Q);
        viewer.Go(4.5);
        await Until(() => Math.Abs(player.Time - 4.5) < .12, "third line for playback pin");
        await viewer.ReviewKey(Key.Q);
        var marked = db.Reports(film.Key).Single(r => r.Id.StartsWith("mark-"));
        Check(marked.Waiting.Select(x => x.Index).SequenceEqual([0, 2]), "current dialogue bookmarks are idempotent");
        var w = await OpenComparison(viewer, () => viewer.OpenReport(marked.Track, marked));
        _ = w.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => Press(BatchButton(w, "장면 듣기"))));
        ReviewScene? Scene() => Application.Current.Windows.OfType<ReviewScene>().FirstOrDefault(c => c.IsVisible);
        await Until(() => Scene()?.Engine?.Loaded == true, "independent scene preview");
        var clip = Scene()!;
        await Until(() => clip.Engine!.Paused && clip.Engine.Time > 1.75, "preview automatically stops after line");
        Press(BatchButton(clip, "다음 의심 대사"));
        await Task.Delay(150);
        Log($"clip row={clip.RowIndex} time={clip.Engine!.Time} paused={clip.Engine.Paused}");
        await Until(() => clip.RowIndex == 2 && clip.Engine!.Time is > .8 and < 2 && !clip.Engine.Paused,
            "next clip begins three seconds early");
        PrivacyScreen.Toggle();
        await Task.Delay(250);
        Check(clip.Engine!.Paused && !clip.IsVisible && !w.IsVisible, "nested preview paused under privacy cover");
        PrivacyScreen.Toggle();
        await Task.Delay(250);
        Check(clip.Engine.Paused && clip.IsVisible && w.IsVisible && w.HasPrompt && !w.Filter!.IsEnabled, "nested modal relationship survives restore");
        clip.Close();
        await Until(() => !w.HasPrompt, "preview releases review controls");
        var keep = film.Tracks.Count;
        w.Choose(0, new("직접 수정", "아침의 바다예요."));
        Press(BatchButton(w, "새 자막 저장 및 적용"));
        await Until(() => !viewer.HasPrompt && film.Tracks.Count == keep + 1, "commit a partial pinned review");
        var pin = db.Reports(film.Key).Single(x => x.Id.StartsWith("mark-"));
        Check(pin.Track == film.Subtitle && pin.Waiting.Single().Index == 2, "remaining marker follows new subtitle");
        w = await OpenComparison(viewer, () => viewer.OpenReport(pin.Track, pin));
        w.UpdateLayout();
        var existing = Children<Button>(w).First(b =>
            AutomationProperties.GetName(b).StartsWith("3번 줄 · 기존 번역 · "));
        Press(existing);
        Check(w.Draft is { Count: 0, Reviewed: 1 } && BatchButton(w, "확인 결과 저장").IsEnabled,
            "clicking the already-displayed translation can confirm it without rewriting text");
        Press(BatchButton(w, "확인 결과 저장"));
        await Until(() => !viewer.HasPrompt, "confirmation without edits");
        Check(film.Tracks.Count == keep + 1 && db.Reports(film.Key).All(t => !t.HasReview) &&
            !db.Recent<ReviewPins>("review-pins").Any(), "confirmation clears pins without copying subtitle");
        await QuickAndDrift(viewer);
    }

    static async Task QuickAndDrift(Viewer viewer)
    {
        var film = viewer.Movie;
        var source = film.Tracks.Single(t => t.File == film.Subtitle).SourceFile!;
        var old = film.Subtitle;
        var before = Subs.Read(old);
        var original = Subs.Read(source);
        viewer.Go(4.5);
        await Until(() => Math.Abs(viewer.engine!.Time - 4.5) < .15, "active cue for quick translation");
        foreach (var key in new[] { Key.W, Key.E })
        {
            var compare = await OpenComparison(viewer, () => _ = viewer.ReviewKey(key));
            await Until(() => !compare.Busy && compare.Results.Count > 0, "live playback shortcut " + key, 115000);
            Check(compare.Filter!.SelectedIndex == TranslationCompare.Range &&
                compare.Results.Values.All(g => g.Count == 1 && g[0].Start == before[2].Start) &&
                (key != Key.W || compare.Results.Count == 1), "shortcut only translates the current cue");
            var discard = await OpenTestSheet(compare, "검수 초안 폐기", () => Press(BatchButton(compare, "초안 폐기")));
            Press(BatchButton(discard, "초안 폐기"));
            await Until(() => !viewer.HasPrompt, "discard quick comparison");
        }
        var sync = await OpenTestSheet(viewer, "구간별 자막 싱크", viewer.SectionSync);
        var fields = Children<TextBox>(sync.Body).Where(b => b.Text == "0").ToArray();
        Check(fields.Length == 3, "manual synchronization offset entry");
        fields[1].Text = "0.2";
        fields[2].Text = "0.4";
        Press(BatchButton(sync, "보정 사본 저장"));
        await Until(() => !viewer.HasPrompt && film.Subtitle != old, "save paired sync");
        var updated = Subs.Read(film.Subtitle);
        var paired = Subs.Read(film.Tracks.Single(t => t.File == film.Subtitle).SourceFile!);
        Check(film.SubDelay == 0 && Math.Abs(updated[^1].End - before[^1].End - .4) < .001 &&
            CaptionTasks.SameTimes(updated, paired) && before.SequenceEqual(Subs.Read(old)) && original.SequenceEqual(Subs.Read(source)),
            "drift correction writes linked copies with new times and preserves previous subtitles");
    }
}
#endif

#if AUDIT
using System.IO.Compression;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using static MoaPlay.CaptionTranslation;

namespace MoaPlay;

public static partial class UiAudit
{
    public static async void TranslationRun(App app)
    {
        if (!Path.IsPathFullyQualified(outdir) || Directory.Exists(Paths.Root)) { app.Shutdown(2); return; }
        app.DispatcherUnhandledException += (_, e) => { Log("UNHANDLED " + e.Exception); e.Handled = true; app.Shutdown(4); };
        int code = 1;
        try
        {
            Paths.Init();
            await ContextChecks();
            using var db = new Library();
            db.Settings.AutoCatalog = db.Settings.Preview = false;
            db.Settings.Muted = true;
            db.Settings.Lang = "ja";
            var shell = new Shell(db);
            Hide(shell);
            shell.Show();
            try { await CompareScreen(app, shell); }
            finally { shell.Close(); }
            Log("PASS");
            code = 0;
        }
        catch (Exception ex) { Log("FAILED " + ex); }
        finally { app.Shutdown(code); }
    }

    static async Task ContextChecks()
    {
        const TranslationMode anis = TranslationMode.Anis, big = TranslationMode.Hy7;
        Check(CaptionModels.Modes.Select(m => (int)m).SequenceEqual(new[] { 0, 1, 2, 4, 5 }) &&
            !CaptionModels.Linked((TranslationMode)3) && CaptionModels.Translator((TranslationMode)3) == CaptionModels.Tri,
            "preserve settings and catalog mode numbers");
        var old = JsonSerializer.Deserialize<BatchOptions>("""{"Language":"ja","Translation":1,"Korean":true}""")!;
        Check(old.Valid && old.ContextRadius == 2 && old.Job("v").ContextRadius == 2, "legacy jobs have a safe context default");
        Check((old with { Translation = anis }).Valid && (old with { Translation = big, Language = "en" }).Valid &&
            !(old with { Translation = anis, Language = "en" }).Valid && !(old with { Translation = (TranslationMode)3 }).Valid &&
            !(old with { ContextRadius = -1 }).Valid && !(old with { ContextRadius = 3 }).Valid,
            "only supported languages and bounded context in queued translations");
        Cue[] input = [new(0, 1, "雨だね。"), new(1.2, 2, "この傘、\n使う？"), new(2, 3, "いいよ。"),
            new(3.2, 4, "持ってるから。"), new(4.5, 5, "分かった。")];
        var context = Surrounding(input, 2, 2);
        Check(context == new DialogueContext("雨だね。 この傘、 使う？", "持ってるから。 分かった。"),
            "look ahead and behind two cues, join normal wraps in source order");
        Check(Surrounding(input, 2, 1) == new DialogueContext("この傘、 使う？", "持ってるから。") &&
            Surrounding(input, 2, 0) == DialogueContext.Empty && Surrounding(input, 0, 2).Before == "" &&
            Surrounding(input, 4, 2).After == "", "one, none and edge contexts");
        foreach (var boundary in new Cue[] { new(6, 7, "遠い"), new(2, 5, "同時"), new(3, 4, "♪ 歌詞"),
            new(3, 4, "- 質問\n- 回答"), new(3, 4, ""), new(3, 4, "（ドア）"), new(3, 4, "한국어") })
            Check(Surrounding([input[2], boundary, new(7, 8, "何？")], 0, 2) == DialogueContext.Empty, "no leakage across boundaries");
        Check(Surrounding([input[2]], 0, 2, input[..2], input[3..]) == context, "preview has the same neighbours as full film");
        var prompt = Translate.Prompt("いいよ。", "Japanese", anis, context, false);
        Check(prompt == "<|turn>user\n<prev> 雨だね。 この傘、 使う？ <tgt> いいよ。 <next> 持ってるから。 分かった。<turn|>\n<|turn>model\n" &&
            !Translate.Prompt("一人", "Japanese", anis, DialogueContext.Empty, true).Contains("<tgt>"), "GeTrans native template");
        var hy = Translate.Prompt("一人", "Japanese", big, context, false);
        Check(hy.StartsWith("<|startoftext|>") && hy.EndsWith("<|extra_0|>") && hy.Contains(context.Before) && hy.Contains(context.After)
            && Translate.Prompt("一人", "Japanese", TranslationMode.Context, context, false).Contains("<｜hy_User｜>"),
            "separate Hy-MT3 7B and 1.8B templates");
        Check(!Safe("<prev><tgt><next><|extra_0|><|turn><turn|><bos><eos>").Contains('<') &&
            !Usable("あ", "네 <next>") && !Usable("あ", "<tgt> 네") && Output("확인<turn|>") == "확인", "template tokens escaped and rejected");
        Cue[] repeat = [new(0, 1, "いいです。"), new(1, 2, "十分です。"), new(6, 7, "いいです。"), new(7, 8, "座ります。")];
        var ct = CancellationToken.None;
        var r = await Translate.Lines(repeat, "ja", big, (line, c, retry) => Task.FromResult(line != "いいです。" ? "예문입니다." :
            c.After == "十分です。" ? "괜찮습니다." : "좋습니다."), _ => { }, ct);
        Check(r[0].Text == "괜찮습니다." && r[2].Text == "좋습니다." && CaptionTasks.SameTimes(repeat, r),
            "memoization includes the following dialogue without changing timestamps");
        var seen = new List<DialogueContext>();
        r = await Translate.Lines([input[2]], "ja", anis, (s, c, _) =>
        {
            seen.Add(c);
            return Task.FromResult(c.Any ? "내일 7시에 가." : "그래.");
        }, _ => { }, ct, 2, null, [new(3, 4, "明日7時？")]);
        Check(r.Single().Text == "그래." && seen.Count == 2 && seen[0].After == "明日7時？" && !seen[1].Any,
            "reject numbers from following cue and retry current line only");
        r = await Translate.Lines(input, "ja", big, (s, c, _) => Task.FromResult(c.Any ? "오류" : "독립"), _ => { }, ct, 0);
        Check(r.All(c => c.Text == "독립"), "context off for Hy7");
        var bad = Path.Combine(outdir, "테스트 00002-of-00003.gguf");
        File.WriteAllText(bad, "GGUF");
        foreach (var mode in new[] { anis, big })
        {
            try { CaptionLink.Inspect(mode, bad); Check(false, "invalid file accepted"); }
            catch (InvalidDataException) { Check(File.Exists(bad), "invalid weights rejected and not removed"); }
            try { await CaptionLink.Verify(mode, bad, new Progress<double>(), new CancellationToken(true)); Check(false, "cancel failed"); }
            catch (OperationCanceledException) { Check(true, "cancelled path verification"); }
        }
    }

    static async Task CompareScreen(App app, Shell shell)
    {
        var db = shell.Db;
        void Schedule(Action action) => app.Dispatcher.BeginInvoke(DispatcherPriority.Background, action);
        var external = new[] { (TranslationMode.Anis, "MOAPLAY_TEST_ANIS"), (TranslationMode.Hy7, "MOAPLAY_TEST_HY7") };
        var manager = new CaptionModelDialog(shell, new(), true);
        var window = manager.View;
        Schedule(() => window.ShowForm());
        await Until(() => window.IsVisible, "external model settings open");
        Check(external.All(t => !CaptionModels.Ready(t.Item1, db)) && Children<Button>(window)
            .Count(b => b.IsVisible && b.Content as string == "파일 연결") == 2, "fresh install has manual file links only");
        Snap(window, "external-models");
        foreach (var (mode, name) in external)
        {
            if (Environment.GetEnvironmentVariable(name) is not { Length: > 0 } file) continue;
            await manager.Connect(mode, file);
            Check(CaptionModels.Ready(mode, db) && db.ResolveTranslation(mode) == file, "link and verify official " + mode);
            await manager.Connect(mode, Path.Combine(outdir, "invalid.gguf"));
            Check(db.ResolveTranslation(mode) == file && window.Warning.Text.Length > 0, "failed replacement keeps good link");
            var link = db.LinkedModel(mode)!;
            Check(!(link with { Modified = link.Modified.Select(t => t + 1).ToArray() }).Available(mode), "changed file rejected");
            db.SetLinkedModel(mode, null);
            Check(!CaptionModels.Ready(mode, db) && File.Exists(file), "unlink leaves weights untouched");
            db.SetLinkedModel(mode, link);
        }
        window.Close();
        string backup = Path.Combine(outdir, "archive.zip");
        Archive.Save(db, backup);
        using (var zip = ZipFile.OpenRead(backup))
        using (var stream = new StreamReader(zip.GetEntry("MoaPlay.json")!.Open()))
        {
            string json = stream.ReadToEnd();
            Check(zip.Entries.Count == 1 && !json.Contains(".gguf") && !json.Contains("model-link:"),
                "portable archive excludes weights and machine-specific links");
        }
        bool all = CaptionModels.CompareModes.All(mode => CaptionModels.Ready(mode, db));
        var prefs = new Preferences { Lang = "ja", TranslateKorean = true, Translation = TranslationMode.Anis };
        var choice = new CaptionOptions(shell, prefs, true, ["일본어"], 0);
        choice.Scope.SelectedIndex = 2;
        choice.Context.SelectedIndex = 1;
        Schedule(() => choice.Window.ShowForm());
        await Until(() => choice.Window.IsVisible, "open external translation options");
        choice.Language.SelectedIndex = 3;
        Press(BatchButton(choice.Window, "시작"));
        Check(choice.Window.Warning.Text.Contains("일본어") && choice.Window.IsVisible, "reject ANIS for English");
        choice.Language.SelectedIndex = 1;
        Check(choice.Job("", 0, TranslationCompare.Example()) is { Translation: TranslationMode.Anis, ContextRadius: 1, LinkedFile: null },
            "ANIS selection round trips and requests omit paths");
        if (all) Snap(choice.Window, "context-options");
        Press(BatchButton(choice.Window, "시작"));
        if (!CaptionModels.Ready(TranslationMode.Anis, db))
        {
            Check(choice.Window.IsVisible && choice.Window.Warning.Text.Contains("연결"), "unlinked mode requires path");
            choice.Window.Close();
        }
        else Check(prefs.ContextRadius == 1 && prefs.Translation == TranslationMode.Anis, "linked preferences retained");
        var batch = new CaptionOptions(shell, prefs, false, [], 0, [new Movie { Title = "기차" }]);
        batch.Translation.SelectedIndex = 4;
        batch.Context.SelectedIndex = 2;
        Check(batch.Batch() is { Valid: true, Translation: TranslationMode.Hy7, ContextRadius: 2 } &&
            !JsonSerializer.Serialize(batch.Batch()).Contains(".gguf"), "Hy7 batch contains mode and radius only");
        batch.Window.Close();

        var sample = TranslationCompare.Example();
        string snapshot = Subs.Format(sample);
        var compare = new TranslationCompare(shell, db, sample, 2, "현재 자막");
        Schedule(() => compare.ShowForm());
        await Until(() => compare.IsVisible, "open comparison");
        Check(compare.First.Text == "3" && !compare.Busy, "comparison starts at editor line");
        compare.InputLanguage.SelectedIndex = 1;
        Check(!compare.Choices[TranslationMode.Anis].IsEnabled && compare.Choices[TranslationMode.Anis].IsChecked == false,
            "only supported models for English");
        compare.InputLanguage.SelectedIndex = 0;
        var run = compare.RunSpeech;
        int concurrent = 0, maximum = 0;
        var calls = new List<SpeechJob>();
        compare.RunSpeech = async (j, p, ct) =>
        {
            lock (calls) calls.Add(j);
            maximum = Math.Max(maximum, Interlocked.Increment(ref concurrent));
            await Task.Delay(20, ct);
            Interlocked.Decrement(ref concurrent);
            if (j.Translation == TranslationMode.Context) throw new IOException("모의 오류");
            if (j.Translation == TranslationMode.Anis) return [new(8, 9, "오류")];
            return j.TranslateLines!.Select(c => c with { Text = "예문입니다." }).ToList();
        };
        compare.Cpu.IsChecked = true;
        compare.First.Text = "0";
        await compare.Compare();
        Check(calls.Count == 0, "invalid start number blocked");
        compare.First.Text = "3";
        compare.Count.SelectedIndex = 0;
        await compare.Compare();
        Check(maximum == 1 && calls.Count == compare.Choices.Values.Count(c => c.IsEnabled) && calls.All(j =>
            j.TranslateLines!.Single() == sample[2] && j.Leading!.SequenceEqual(sample[..2]) && j.Trailing!.SequenceEqual(sample[3..])),
            "same selection and two-sided context for each sequential worker");
        Check(compare.Results.ContainsKey(TranslationMode.Dialogue) && !compare.Results.ContainsKey(TranslationMode.Context) &&
            !compare.Results.ContainsKey(TranslationMode.Anis) && (!all || compare.Results.ContainsKey(TranslationMode.Hy7)) &&
            compare.Table().Contains("예문입니다."), "failure or mismatched subtitle times isolated to affected column");
        compare.First.Text = "1";
        compare.Count.SelectedIndex = 1;
        Check(compare.Results.Count == 0, "partial cache is not a completed selection");
        // Live runs cannot use any of the synthetic results.
        compare.Cpu.IsChecked = false;
        compare.RunSpeech = run;
        await compare.Compare();
        foreach (var (mode, choiceBox) in compare.Choices.Where(kv => kv.Value.IsEnabled))
        {
            Check(compare.Results.TryGetValue(mode, out var lines) && CaptionTasks.SameTimes(sample, lines) &&
                lines.All(c => c.Text.Any(Hangul)) && lines[0].Text.Contains("역"), "live Japanese to Korean " + mode);
            Log(CaptionModels.Name(mode) + " " + string.Join(" / ", lines!.Select(c => c.Text)));
        }
        Check(snapshot == Subs.Format(sample) && db.Settings.Translation == TranslationMode.Dialogue && db.Items.Count == 0, "comparison is read-only");
        await Task.Delay(220);
        Snap(compare, "translation-compare");
        if (all)
        {
            compare.Use(TranslationMode.Anis);
            Check(db.Settings.Translation == TranslationMode.Anis && db.Settings.ContextRadius == 2, "explicitly choose preferred model");
        }
        compare.Width = 864;
        compare.Height = 550;
        await Task.Delay(125);
        Snap(compare, "translation-small");
        compare.Cpu.IsChecked = true;
        compare.RunSpeech = async (j, p, ct) => { await Task.Delay(60000, ct); return []; };
        var pending = compare.Compare();
        await Task.Delay(135);
        compare.Close();
        await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Check(!compare.IsVisible && !compare.Busy && !shell.HasPrompt, "closing cancels active comparison and releases owner");
        Check(!Directory.Exists(Path.Combine(Paths.Root, "Jobs")) || !Directory.EnumerateFiles(Path.Combine(Paths.Root, "Jobs"), "*", SearchOption.AllDirectories).Any(),
            "comparison leaves no temporary jobs or subtitles");
        if (all) await TranslationTracks(shell, sample);
    }

    static async Task TranslationTracks(Shell shell, Cue[] original)
    {
        var db = shell.Db;
        var file = Path.Combine(outdir, "여행.mp4");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Sample", "바다로 가는 기차.mp4"), file);
        var path = Path.ChangeExtension(file, "ja.srt");
        Subs.Export(path, original, true);
        byte[] before = File.ReadAllBytes(path);
        var item = new Movie { FilePath = file, Title = "기차", Duration = 12 };
        item.Attach("일본어", path);
        db.Import([item]);
        item = db.Items.Single();
        await shell.Jobs.Start(item, new SpeechJob(file, "ja", false, TranslateLines: original,
            Translation: TranslationMode.Anis, ContextRadius: 1), true);
        Check(item.Tracks.Count == 2 && item.Tracks[^1].SourceFile == path && item.Tracks[^1].Label.Contains("ANIS")
            && CaptionTasks.SameTimes(original, Subs.Read(item.Subtitle)), "live ANIS single translation creates a separate track");
        var options = JapaneseBatch with { TranslateOnly = true, SkipExisting = false, Cpu = false, Translation = TranslationMode.Hy7 };
        shell.Jobs.Enqueue([item], options);
        await shell.Jobs.Completion;
        Check(item.Tracks.Count == 3 && item.Tracks[^1].SourceFile == path
            && item.Tracks[^1].Label.Contains("7B") && before.SequenceEqual(File.ReadAllBytes(path))
            && CaptionTasks.SameTimes(original, Subs.Read(item.Tracks[^1].File)),
            "live Hy7 batch reuses original from Korean track without touching it");
        var report = db.Reports(item.Key).Single(r => r.Track == item.Tracks[^1].File);
        Check(shell.Jobs.Items.Single().State == CaptionState.Review && report.State == CaptionState.Review
            && report.HasReview && report.Waiting.Any(w => w.Index == 3 && w.Issue.HasFlag(ReviewIssue.Ambiguous)),
            "live ambiguous answer saved with its review queue and matching history");
        var link = db.LinkedModel(TranslationMode.Hy7);
        db.SetLinkedModel(TranslationMode.Hy7, null);
        shell.Jobs.Enqueue([item], options);
        await shell.Jobs.Completion;
        Check(shell.Jobs.Items.Single().State == CaptionState.Failed && item.Tracks.Count == 3, "missing batch link fails safely");
        db.SetLinkedModel(TranslationMode.Hy7, link);
        shell.Jobs.Clear();
        shell.OpenMovie(item, captions: true);
        var viewer = shell.PlayerWindow!;
        await Until(() => viewer.engine?.Loaded == true && viewer.cues.Count == 5, "open linked Korean track in editor", 15000);
        viewer.engine!.Paused = true;
        viewer.SetEditor(2);
        Snap(viewer, "compare-entry");
        _ = viewer.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => Press(BatchButton(viewer, "번역 비교"))));
        await Until(() => viewer.HasPrompt && Application.Current.Windows.OfType<TranslationCompare>().Any(w => w.IsVisible), "comparison opens from editor");
        var comparison = Application.Current.Windows.OfType<TranslationCompare>().Single();
        Check(comparison.First.Text == "3" && Children<TextBlock>(comparison).Any(t => t.Text == original[2].Text)
            && !shell.HasPrompt, "Korean playback linked to Japanese source at selected cue, main still accessible");
        comparison.Close();
        viewer.Close();
    }
}
#endif

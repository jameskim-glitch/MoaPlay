#if AUDIT
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using static MoaPlay.CaptionTranslation;

namespace MoaPlay;

public static partial class UiAudit
{
    public static async void ReviewRun(App app)
    {
        if (!Path.IsPathFullyQualified(outdir) || Directory.Exists(Paths.Root)) { app.Shutdown(2); return; }
        app.DispatcherUnhandledException += (_, e) => { Log("UNHANDLED " + e.Exception); e.Handled = true; app.Shutdown(4); };
        int code = 1;
        try
        {
            Paths.Init();
            await CheckReviewLogic();
            using var db = new Library();
            db.Settings.AutoCatalog = db.Settings.Preview = false;
            db.Settings.Muted = true;
            db.Settings.Lang = "ja";
            foreach (var (mode, variable) in new[] { (TranslationMode.Anis, "MOAPLAY_TEST_ANIS"), (TranslationMode.Hy7, "MOAPLAY_TEST_HY7") })
                if (Environment.GetEnvironmentVariable(variable) is { Length: > 0 } file)
                    db.SetLinkedModel(mode, CaptionLink.Inspect(mode, file));
            var shell = new Shell(db);
            Hide(shell);
            shell.Show();
            await ReviewScreen(shell);
            shell.Close();
            await Task.Delay(200);
            var backup = Path.Combine(outdir, "review.zip");
            Archive.Save(db, backup);
            var originalRoot = Paths.Root;
            Paths.Root = Path.Combine(outdir, "restored");
            Paths.Init();
            using (var restored = new Library())
            {
                restored.Restore(Archive.Load(backup, restored));
                var item = restored.Items.Single();
                Check(item.Tracks[^1].Label.Contains("검수본") && File.Exists(item.Subtitle) &&
                    Subs.Read(item.Subtitle).Count == 8 && File.Exists(item.Tracks[^1].SourceFile), "review track survives archive restoration");
            }
            Paths.Root = originalRoot;
            Log("PASS");
            code = 0;
        }
        catch (Exception ex) { Log("FAILED " + ex); }
        finally { app.Shutdown(code); }
    }

    static async Task CheckReviewLogic()
    {
        ReviewIssue Flags(string ja, string ko) => SubtitleChecks.Inspect(new(0, 2, ja), new(0, 2, ko));
        Check(Flags("電車だ。", "기차다.") == ReviewIssue.None && Flags("こんにちは。", "안녕, こんにちは。").HasFlag(ReviewIssue.Original) &&
            Flags("しらない", "しらない").HasFlag(ReviewIssue.Original), "missing and mixed source text");
        Check(Flags("７時にね。", "7시에 봐.").HasFlag(ReviewIssue.Numbers) == false &&
            Flags("東京へ。", "도쿄로 7시에.").HasFlag(ReviewIssue.Numbers) && Flags("7時にね。", "이따가 봐.").HasFlag(ReviewIssue.Numbers),
            "changed, added, dropped and normalized numbers");
        Check(Flags("はい。", "번역: 네.").HasFlag(ReviewIssue.Explanation) &&
            Flags("早く行こう。", "빨리 가자 빨리 가자 빨리 가자").HasFlag(ReviewIssue.Repeat) &&
            Flags("はい。", "두 사람이 바다로 가는 기차를 타고 오랜만에 만나는 이야기입니다.").HasFlag(ReviewIssue.Length), "explanation, loops, reading speed");
        Cue[] a = [new(0, 1, "お茶はいかがですか？"), new(1.1, 2, "いいです。"), new(2.1, 3, "じゃあね。")];
        Cue[] b = [new(0, 1, "차 드실래요?"), new(1.1, 2, "좋아."), new(2.1, 3, "그럼 갈게요.")];
        Check(SubtitleChecks.Scan(a, b)[1] == (ReviewIssue.Ambiguous | ReviewIssue.Tone), "ambiguous reply and isolated change of tone");
        a[2] = a[2] with { Start = 12, End = 13 };
        try { SubtitleChecks.Scan(a, b); Check(false, "time mismatch accepted"); }
        catch (InvalidDataException) { Check(true, "mismatched timestamps rejected"); }
        b[2] = b[2] with { Start = 12, End = 13 };
        Check(!SubtitleChecks.Scan(a, b)[1].HasFlag(ReviewIssue.Tone), "tone does not cross scenes");
        Check(SubtitleChecks.Diverges("여기서 기다려요.", "여기서 기다리지 마세요.") &&
            SubtitleChecks.Diverges("오늘 하루도 즐거웠어.", "어디에서 만날까요?") && !SubtitleChecks.Diverges("열차가 출발합니다.", "열차가출발합니다!"),
            "meaningful polarity or vocabulary differences, ignoring spacing");
        var selected = new[] { a[0], a[2] };
        var trueContext = new[] { Surrounding(a, 0, 1), Surrounding(a, 2, 1) };
        var seen = new List<DialogueContext>();
        await Translate.Lines(selected, "ja", TranslationMode.Anis, (text, context, _) =>
        {
            seen.Add(context);
            return Task.FromResult("좋아요.");
        }, _ => { }, default, 1, selectedContext: trueContext);
        Check(seen.SequenceEqual(trueContext) && seen[0].After == a[1].Text && !seen[1].Any,
            "worker receives original neighbours and respects scene gaps");
        try
        {
            await Translate.Lines(selected, "ja", TranslationMode.Anis, (_, _, _) => Task.FromResult("예문"),
                _ => { }, default, selectedContext: [DialogueContext.Empty]);
            Check(false, "malformed context accepted");
        }
        catch (InvalidDataException) { Check(true, "wrong context length rejected"); }
        var first = new Movie { FilePath = "test.mp4" };
        var duplicate = new Cue[] { new(0, 1, "お茶"), new(0, 1, "水") };
        var current = new Cue[] { new(0, 1, "차"), new(0, 1, "물") };
        var draft = new ReviewDraft(first, new("검수", "ko.srt"), "ja.srt", duplicate, current);
        draft.Choose(1, new("시험", "水"));
        Check(draft.Count == 0, "source fallback cannot displace Korean");
        draft.Choose(1, new("시험", "물이에요."));
        Check(draft.Merge()[0] == current[0] && draft.Merge()[1].Text == "물이에요.", "row identity survives identical timecodes");
        draft.Choose(1, new("시험", "네\n00:00:15,000 --> 00:00:16,000\n추가 줄"));
        try { draft.Merge(); Check(false, "unsafe roundtrip accepted"); }
        catch (InvalidDataException) { Check(true, "merge cannot inject new timing blocks"); }
    }

    static void ReviewChange(CheckBox box, bool value)
    {
        box.IsChecked = value;
        box.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
    }

    static async Task ReviewScreen(Shell shell)
    {
        var db = shell.Db;
        var file = Path.Combine(outdir, "바다로 가는 기차.mp4");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Sample", "바다로 가는 기차.mp4"), file);
        var ja = Path.ChangeExtension(file, "ja.vtt");
        var ko = Path.ChangeExtension(file, "ko.srt");
        string[] japanese = ["今日はいい天気ですね。", "9時の電車に乗ろう。", "海が見えるかな？", "もうすぐ駅だよ。",
            "切符を忘れないでね。", "窓の外を見て。", "もう海が見えるよ。", "本当だ。"];
        string[] korean = ["오늘은 날씨가\n정말 좋네요.", "8시 기차를 타자.", "바다가 보일까?", "もうすぐ駅だよ。",
            "표 잊지 마.", "창밖을 봐.", "바다가 보여 바다가 보여 바다가 보여", "그러네."];
        var source = japanese.Select((t, i) => new Cue(i * 1.5, i * 1.5 + 1.4, t)).ToArray();
        var current = korean.Select((t, i) => source[i] with { Text = t }).ToArray();
        Subs.Export(ja, source);
        Subs.Export(ko, current);
        var jaBytes = File.ReadAllBytes(ja);
        var koBytes = File.ReadAllBytes(ko);
        var item = new Movie { FilePath = file, Title = "바다로 가는 기차", Duration = 12 };
        item.Attach("일본어 원문", ja);
        item.Attach("한국어 번역 · Tri 1.8B", ko, ja);
        item.SubDelay = .7;
        db.Import([item]);
        item = db.Items.Single();
        var track = item.Tracks[^1];
        var prior = item.Copy();
        prior.Tracks = [.. item.Tracks];
        var alternative = Path.Combine(outdir, "other.ko.srt");
        Subs.Export(alternative, current.Select((c, i) => i == 5 ? c with { Text = "창밖을 보지 마세요." } : c));
        prior.Attach("한국어 번역 · Hy-MT3 7B", alternative, ja);
        var previous = new ReviewDraft(prior, track, ja, source, current);
        Check(previous.Issues[5].HasFlag(ReviewIssue.Difference) && previous.Saved(5).Single().Text == "창밖을 보지 마세요.",
            "discover prior translations sharing the full original without another inference");
        shell.OpenMovie(item, captions: true);
        var viewer = shell.PlayerWindow!;
        await Until(() => viewer.engine?.Loaded == true && viewer.cues.Count == 8, "start caption panel", 16000);
        viewer.engine!.Paused = true;
        viewer.SetEditor(1);
        Snap(viewer, "review-entry");
        async Task<TranslationCompare> Open()
        {
            _ = viewer.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => Press(BatchButton(viewer, "번역 검수"))));
            await Until(() => Application.Current.Windows.OfType<TranslationCompare>().Any(w => w.IsVisible), "open review");
            return Application.Current.Windows.OfType<TranslationCompare>().Single();
        }
        var w = await Open();
        Button Offer(int row, string label)
        {
            w.UpdateLayout();
            return Children<Button>(w).First(b => AutomationProperties.GetName(b).StartsWith($"{row}번 줄 · {label} · "));
        }
        var draft = w.Draft!;
        Check(draft.Count == 0 && draft.Issues.Where(f => f != 0).Count() == 3 && w.Filter!.SelectedIndex == TranslationCompare.Suspicious &&
            !BatchButton(w, "새 자막 저장 및 적용").IsEnabled && !shell.HasPrompt && viewer.HasCaptionDraft,
            "only suspicious rows selected, no pending replacements, main window remains available");
        var modes = w.Choices.Where(kv => kv.Value.IsEnabled).Select(kv => kv.Key).ToArray();
        bool linked = modes.Contains(TranslationMode.Hy7) && modes.Contains(TranslationMode.Anis);
        TranslationMode first = linked ? TranslationMode.Anis : TranslationMode.Dialogue;
        TranslationMode second = linked ? TranslationMode.Hy7 : modes.Last();
        Check(w.Choices[first].IsChecked == true || modes.Length != 1 && !linked, "prefer an available alternate");
        foreach (var mode in modes) ReviewChange(w.Choices[mode], mode == first);
        var live = w.RunSpeech;
        var jobs = new List<SpeechJob>();
        w.RunSpeech = async (job, p, ct) => { jobs.Add(job); return await live(job, p, ct); };
        await w.Compare();
        int[] indices = [1, 3, 6];
        Check(jobs.Count == 1 && jobs[0].TranslateLines!.SequenceEqual(indices.Select(i => source[i])) &&
            jobs[0].SelectedContext!.SequenceEqual(indices.Select(i => CaptionModels.Surround(first) ? Surrounding(source, i, 2) : DialogueContext.Empty)),
            "one worker receives only three sparse source cues with actual neighbouring dialogue");
        Check(w.Results[first].Count == 3 && w.Results[first].All(c => c.Text.Any(Hangul)), "live sparse " + first);
        Log(CaptionModels.Name(first) + " " + string.Join(" / ", w.Results[first].Select(c => c.Text)));
        var firstPick = w.Results[first][0].Text;
        Press(Offer(2, CaptionModels.Name(first)));
        Check(draft.Count == 1 && draft.Final(1) == firstPick && item.Subtitle == ko, "click changes draft only");
        ReviewChange(w.Choices[first], false);
        Check(draft.Count == 1 && draft.Final(1) == firstPick, "unchecked model retains picked text");
        ReviewChange(w.Choices[first], true);
        if (first != second) ReviewChange(w.Choices[second], true);
        await w.Compare();
        Check(jobs.Count == (first == second ? 1 : 2) && jobs[^1].Translation == second &&
            w.Results[first][0].Text == firstPick && w.Results[second].Count == 3, "adding a model only runs uncached translations");
        Log(CaptionModels.Name(second) + " " + string.Join(" / ", w.Results[second].Select(c => c.Text)));
        Check(Children<TextBlock>(w).Count(t => t.IsVisible && t.Text.Contains("줄/분")) >= jobs.Count,
            "adding an alternate keeps the prior model's measured throughput");
        var secondPick = w.Results[second][1].Text;
        Press(Offer(4, CaptionModels.Name(second)));
        Check(draft.Count == 2 && draft.Final(3) == secondPick && draft.Final(6) == current[6].Text && w.Table().Contains("확인 이유"),
            "mix model picks while preserving the third checked row");
        await Task.Delay(140);
        Snap(w, "translation-review");
        _ = w.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => Press(BatchButton(w, "4번 줄 앞뒤 대사 보기"))));
        await Until(() => w.HasPrompt, "nearby dialogue preview opens");
        var nearby = Application.Current.Windows.OfType<Sheet>().Single(s => s.IsVisible);
        var lines = Children<TextBlock>(nearby).Select(c => c.Text).ToArray();
        Check(lines.Contains(source[1].Text) && lines.Contains(firstPick) && lines.Contains(secondPick) &&
            lines.Contains(source[5].Text) && !lines.Contains(source[6].Text), "two real neighbours on each side and current picks");
        Snap(nearby, "review-context");
        Press(BatchButton(nearby, "닫기"));
        await Dispatcher.Yield(DispatcherPriority.Background);
        Check(!w.HasPrompt && draft.Count == 2, "preview does not modify choices");
        w.Width = 850;
        w.Height = 540;
        await Task.Delay(150);
        Snap(w, "review-small");
        w.Filter!.SelectedIndex = TranslationCompare.Changed;
        Press(Offer(2, "기존 번역"));
        Check(draft.Count == 1 && draft.Final(1) == current[1].Text, "revert one row from changed filter");
        w.Filter.SelectedIndex = TranslationCompare.Suspicious;
        Press(Offer(2, CaptionModels.Name(first)));
        w.Filter.SelectedIndex = TranslationCompare.FirstReason + Array.FindIndex(SubtitleChecks.Reasons, r => r.Flag == ReviewIssue.Numbers);
        Check(w.Table().Split(Environment.NewLine).Length == 2 && w.Table().Contains(firstPick), "reason filter shows only the matching row");
        w.Filter.SelectedIndex = TranslationCompare.All;
        Press(BatchButton(w, "선택 해제"));
        w.UpdateLayout();
        var tick = Children<CheckBox>(w).First(b => AutomationProperties.GetName(b) == "6번 줄 재번역");
        ReviewChange(tick, true);
        foreach (var mode in modes) ReviewChange(w.Choices[mode], mode == first);
        w.RunSpeech = (job, _, _) =>
        {
            jobs.Add(job);
            return Task.FromResult(new List<Cue> { new(99, 100, "오류") });
        };
        await w.Compare();
        Check(jobs[^1].TranslateLines!.Single() == source[5] && draft.Count == 2 && !w.Table().Contains("오류") &&
            w.Table().Contains(firstPick), "wrong timestamps cannot overwrite old suggestions or choices");
        w.RunSpeech = (_, _, _) => throw new IOException("테스트 중단");
        await w.Compare();
        Check(draft.Count == 2 && w.Table().Contains(firstPick), "a failed model cannot erase previous suggestions");
        w.RunSpeech = async (_, _, ct) => { await Task.Delay(30000, ct); return []; };
        var pending = w.Compare();
        await Task.Delay(60);
        Press(BatchButton(w, "비교 중지"));
        await pending.WaitAsync(TimeSpan.FromSeconds(6));
        Check(w.IsVisible && !w.Busy && draft.Count == 2, "stop a comparison without losing selections");
        _ = w.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(w.Close));
        await Until(() => w.HasPrompt, "protect unsaved choices");
        Press(BatchButton(Application.Current.Windows.OfType<Sheet>().Single(s => s.IsVisible), "취소"));
        await Until(() => w.IsVisible && !w.HasPrompt && draft.Count == 2, "cancel discard and keep all choices");
        Subs.Export(ko, current.Take(6), true);
        Press(BatchButton(w, "새 자막 저장 및 적용"));
        Check(item.Subtitle == ko && item.Tracks.Count == 2 && w.IsVisible && draft.Count == 2, "external change blocks stale save");
        File.WriteAllBytes(ko, koBytes);
        Press(BatchButton(w, "새 자막 저장 및 적용"));
        await Until(() => !w.IsVisible && !viewer.HasPrompt && viewer.cues.Count == 8 && viewer.cues[1].Text == firstPick,
            "save and apply reviewed track");
        var saved = Subs.Read(item.Subtitle);
        Check(item.Tracks.Count == 3 && item.Tracks[^1].Label.Contains("검수본") && item.Tracks[^1].SourceFile == ja &&
            item.Tracks[^1].File == item.Subtitle && db.CaptionCopies().ContainsKey(Path.GetFileName(item.Subtitle)) &&
            item.SubDelay == .7 && !item.SubHidden && !viewer.HasCaptionDraft, "new managed copy, source association and playback delay");
        Check(jaBytes.SequenceEqual(File.ReadAllBytes(ja)) && koBytes.SequenceEqual(File.ReadAllBytes(ko)) && saved.SequenceEqual(
            current.Select((row, i) => i == 1 ? row with { Text = firstPick } : i == 3 ? row with { Text = secondPick } : row)),
            "two picks, full length including newlines and exact times, original and prior translation byte-identical");
        viewer.SetEditor(1);
        Check(viewer.reference.Text == source[1].Text, "new translation still linked to original");
        Snap(viewer, "review-saved");
        var reopened = await Open();
        Check(reopened.Draft!.Current.SequenceEqual(saved) && reopened.Draft.Count == 0, "reopen an independent saved copy");
        reopened.Close();
        await Until(() => !viewer.HasPrompt, "release viewer after re-open");
        viewer.SetEditor(3);
        _ = viewer.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => Press(BatchButton(viewer, "번역 비교"))));
        await Until(() => Application.Current.Windows.OfType<TranslationCompare>().Any(win => win.IsVisible), "open linked range");
        var range = Application.Current.Windows.OfType<TranslationCompare>().Single();
        range.Width = 850;
        range.Height = 550;
        range.First.Text = "2";
        range.Count.SelectedIndex = 0;
        int invoked = 0;
        range.RunSpeech = (job, _, _) =>
        {
            invoked++;
            Check(job.TranslateLines!.Single() == source[1], "range work targets only the selected current row");
            return Task.FromResult(new List<Cue> { source[1] with { Text = "9시 열차로 가자." } });
        };
        await range.Compare();
        Check(invoked == modes.Length && range.Results.Count == modes.Length && range.Draft?.Count == 0,
            "all linked columns available without automatically committing any change");
        await Task.Delay(120);
        Snap(range, "review-range-small");
        range.Context.SelectedIndex = 1;
        await range.Compare();
        Check(invoked == modes.Length + modes.Count(CaptionModels.Surround), "only relevant context settings invalidate cache");
        range.Context.SelectedIndex = 2;
        await range.Compare();
        Check(invoked == modes.Length + modes.Count(CaptionModels.Surround), "restoring previous context reuses results");
        range.Filter!.SelectedIndex = TranslationCompare.All;
        range.UpdateLayout();
        Check(!Children<CheckBox>(range).Any(c => c.IsChecked == true && AutomationProperties.GetName(c) == "1번 줄 재번역"),
            "typing a range does not leak additional checked rows into other filters");
        range.Close();
        await Until(() => !viewer.HasPrompt, "range comparison closes cleanly");
        await ReviewPaging(viewer, db, item);
        viewer.Close();
    }

    static async Task ReviewPaging(Viewer viewer, Library db, Movie item)
    {
        var source = Enumerable.Range(0, 1003).Select(i => new Cue(i * 2, i * 2 + 1.8, "歩こう。")).ToArray();
        var current = source.Select(c => c with { Text = "같이 걷자." }).ToArray();
        var draft = new ReviewDraft(item, new("한국어 번역", "ko.srt"), "original.srt", source, current);
        var w = new TranslationCompare(viewer, db, source, 240, "긴 자막 검수", draft: draft, review: true);
        _ = viewer.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => w.ShowForm()));
        await Until(() => w.IsVisible, "long review opens");
        int invoked = 0;
        w.RunSpeech = (job, _, _) =>
        {
            invoked++;
            Check(job.TranslateLines!.Length == 1 && job.TranslateLines[0] == source[20], "no hidden work outside checked row");
            return Task.FromResult(new List<Cue> { source[20] with { Text = "함께 걸을까요?" } });
        };
        await w.Compare();
        Check(invoked == 0 && w.Table().Split(Environment.NewLine).Length == 1, "no automatic worker when no issues");
        Press(BatchButton(w, "전체 자막 보기"));
        Press(BatchButton(w, "다음"));
        w.UpdateLayout();
        var checks = Children<CheckBox>(w).Where(b => AutomationProperties.GetName(b).Contains("번 줄 재번역")).ToArray();
        Check(checks.Length == 20 && checks.All(b => b.IsChecked != true), "long subtitle renders one unchecked page at a time");
        ReviewChange(checks[0], true);
        await w.Compare();
        await w.Compare();
        Check(invoked == 1, "same choice and conditions reuse previous run");
        w.UpdateLayout();
        Press(Children<Button>(w).First(b => AutomationProperties.GetName(b).Contains("21번 줄 · ") &&
            AutomationProperties.GetName(b).Contains("함께 걸을까요?")));
        Press(BatchButton(w, "이전"));
        w.Filter!.SelectedIndex = TranslationCompare.Changed;
        Check(draft.Count == 1 && w.Table().Contains("함께 걸을까요?") && draft.Merge()[20].Text == "함께 걸을까요?", "pick survives paging and filtering");
        w.Choose(20, null);
        w.Close();
        await Until(() => !viewer.HasPrompt, "close long review");
    }
}
#endif

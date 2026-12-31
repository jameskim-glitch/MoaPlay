#if AUDIT
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Threading;

namespace MoaPlay;

public static partial class UiAudit
{
    public static async void PlayToolsRun(App app)
    {
        if (!Path.IsPathFullyQualified(outdir) || Directory.Exists(Paths.Root)) { app.Shutdown(2); return; }
        app.DispatcherUnhandledException += (_, e) => { Log("UNHANDLED " + e.Exception); e.Handled = true; app.Shutdown(4); };
        int code = 1;
        Library? db = null;
        try
        {
            db = new Library();
            db.Settings.AutoCatalog = db.Settings.Preview = false;
            db.Settings.Muted = true;
            var film = await SceneFilm(db);
            var scenic = await ScenicMovie();
            db.Import([film, scenic]);
            film = db.FindMovie(film.Key)!;
            scenic = db.FindMovie(scenic.Key)!;
            var shell = new Shell(db);
            Hide(shell);
            shell.Show();
            await VerifyTiming(film);
            await PlayToolsUI(shell, film);
            await ChaptersUI(shell, scenic);
            shell.Close();
            using (var check = new Library())
            {
                Check(check.FindMovie(scenic.Key)!.AutoChapters?.Length == 3 && check.FindMovie(scenic.Key)!.Scenes.Length == 4,
                    "custom bookmarks and automatic chapters persist separately");
                Check(check.Settings.NormalizeVolume && check.Settings.Muted, "level preference persisted separately from mute");
            }
            var archive = Path.Combine(outdir, "chapters.zip");
            Archive.Save(db, archive);
            string root = Paths.Root;
            Paths.Root = Path.Combine(outdir, "restored");
            using (var copy = new Library())
            {
                copy.Restore(Archive.Load(archive, copy));
                var saved = copy.FindMovie(scenic.Key)!;
                Check(saved.AutoChapters!.Length == 3 && saved.Scenes.Length == 4, "chapters and bookmarks survive archive restore");
                copy.StoreChapters(saved, []);
                Check(saved.AutoChapters == null && saved.Scenes.Length == 4, "clearing generated chapters preserves all bookmarks");
            }
            Paths.Root = root;
            Log("PASS");
            code = 0;
        }
        catch (Exception e) { Log("FAILED " + e); }
        finally { app.Shutdown(code); if (code == 0) db?.Dispose(); }
    }

    static async Task VerifyTiming(Movie film)
    {
        Cue[] lines = [new(3.4, 4.6, "하나"), new(8.2, 9.6, "둘"), new(15, 17.7, "셋"), new(19, 19.7, "넷")];
        foreach (double d in new[] { -2.4, 0, .6, 12.8 })
        {
            var speech = lines.Select(c => new SpeechPause(c.Start + d, c.End + d)).ToArray();
            var fit = AudioSync.Estimate(lines, [new(0, 42, speech)], 0);
            Check(fit.Reliable && Math.Abs(fit.Delay - d) < .05, "known offset " + d);
        }
        var ambiguous = lines.SelectMany(x => new[] { new SpeechPause(x.Start, x.End), new SpeechPause(x.Start + 25, x.End + 25) });
        Check(!AudioSync.Estimate(lines, [new(0, 52, [.. ambiguous])], 0).Reliable, "ambiguous repeated speech not applied");
        try { AudioSync.Estimate(lines, [new(0, 32, [])], 0); Check(false, "silent sync accepted"); }
        catch (InvalidDataException) { Check(true, "silence does not move subtitles"); }
        var many = Enumerable.Range(0, 3200).Select(i => new Cue(3 * i, 3 * i + 1, "대사")).ToArray();
        var windows = AudioSync.Windows(many, 9800);
        Check(windows.Length == 6 && windows.Sum(w => w.Length) <= 1020 && windows.Last().Start > 8000, "bounded long-form sampling");
        var sample = await Task.Run(() => AudioSync.Detect(film.FilePath, [(0, 10.5)], 0, new Progress<double>(), default));
        Log("real VAD spans " + string.Join(" ", sample.SelectMany(s => s.Speech)));
        Check(sample.Count == 1 && sample[0].Speech.Length >= 2, "actual Silero speech on local sample");
        var shifted = sample[0].Speech.Select((s, i) => new Cue(Math.Round(s.Start + 1.2, 3), Math.Round(s.End + 1.2, 3),
            $"샘플 대사 {i + 1}")).ToArray();
        var guess = await Task.Run(() => AudioSync.Analyze(film.FilePath, 10.5, shifted, 0, 0, new Progress<double>(), default));
        Check(guess.Reliable && Math.Abs(guess.Delay + 1.2) <= .11, "actual audio and shifted subtitle recovery");
        Subs.Export(Path.ChangeExtension(film.FilePath, "shifted.ko.srt"), shifted);
    }

    static async Task<Sheet> OpenTestSheet(Window owner, string title, Action invoke)
    {
        _ = owner.Dispatcher.BeginInvoke(DispatcherPriority.Background, invoke);
        Sheet? Locate() => Application.Current.Windows.OfType<Sheet>().LastOrDefault(w => w.IsVisible && w.Owner == owner && w.Title == title);
        await Until(() => Locate() != null, "open " + title);
        return Locate()!;
    }

    static async Task PlayToolsUI(Shell shell, Movie film)
    {
        var db = shell.Db;
        film.SubDelay = .5;
        db.Save(film);
        shell.OpenMovie(film, captions: true);
        var w = shell.PlayerWindow!;
        await Until(() => w.engine?.Loaded == true && w.cues.Count == 3 && w.embedded.Length == 2, "real player and embedded chapters");
        var engine = w.engine!;
        string volume = engine.Get("volume"), mute = engine.Get("mute");
        Check(w.ApplyLevel(true), "level filter accepted");
        engine.Paused = false;
        await Until(() => engine.Time > .35, "play through volume filter");
        engine.Paused = true;
        Log("audio filter " + engine.Get("af") + " / out " + engine.Get("audio-out-params/format"));
        Check(engine.Get("af").Contains("dynaudnorm") && engine.Get("audio-out-params/format") != "" &&
            engine.Get("volume") == volume && engine.Get("mute") == mute, "live audio output and unchanged volume and mute");
        Check(w.ApplyLevel(false) && !engine.Get("af").Contains("dynaudnorm") && w.ApplyLevel(true), "live filter toggle");
        db.SaveSettings();
        db.StoreChapters(film, [3.2, 4.7, 7.1]);
        w.MergeChapters();
        Check(w.chapters.Length == 4 && w.embedded.Length == 2 && w.generated.Length == 2,
            "merge distinct generated points without duplicating embedded chapters");
        var matches = DialogueSearch.Find(DialogueTrack.For(film).ToArray(), "바다 에", null, default);
        Check(matches.Items.Count == 1 && matches.Items[0].Index == 1 && matches.Omitted == 0,
            "library search normalizes spacing and deduplicates linked files");
        var sheet = await OpenTestSheet(w, "이 영상에서 대사 검색", w.FindDialogue);
        var query = Children<TextBox>(sheet.Body).Single();
        query.Text = "바다";
        query.Text = "次の駅";
        Button? Hit() => Children<Button>(sheet.Body).FirstOrDefault(b => AutomationProperties.GetName(b).Contains("次の駅"));
        await Until(() => Hit() != null, "source-language search supersedes stale request");
        sheet.UpdateLayout();
        Snap(sheet, "dialogue-search");
        Press(Hit()!);
        await Until(() => !w.HasPrompt && !engine.Paused && engine.Time >= 5.47 && engine.Time < 6.7, "search click seeks with subtitle delay and starts playing");
        engine.Paused = true;
        string file = Path.ChangeExtension(film.FilePath, "shifted.ko.srt");
        byte[] before = File.ReadAllBytes(file);
        film.Attach("한국어 · 싱크 예시", file);
        db.Save(film);
        w.LoadSelected();
        var sync = await OpenTestSheet(w, "자막 싱크 자동 보정", w.AutoSync);
        await Until(() => BatchButton(sync, "추천값 적용").IsEnabled, "valid sync can be applied");
        Snap(sync, "audio-sync");
        Press(BatchButton(sync, "추천값 적용"));
        await Until(() => !w.HasPrompt, "sync applied");
        Check(Math.Abs(film.SubDelay + 1.2) < .11 && Math.Abs(engine.Number("sub-delay") - film.SubDelay) < .01 &&
            File.ReadAllBytes(file).SequenceEqual(before), "sync updates engine without modifying external subtitle");
        WithDialog(w, "자막 싱크 자동 보정", w.AutoSync, s => Press(BatchButton(s, "이전 값 0.0초")));
        Check(film.SubDelay == 0 && File.ReadAllBytes(file).SequenceEqual(before), "revert sync while new analysis is pending");
        Snap(w, "player-tools");
        w.Close();
        var all = await OpenTestSheet(shell, "라이브러리 대사 검색", shell.SearchDialogue);
        Children<TextBox>(all.Body).Single().Text = "바다";
        Press(BatchButton(all, "검색"));
        await Until(() => Children<Button>(all.Body).Any(b => AutomationProperties.GetName(b).Contains("바다에 갑니다")), "library-wide track search");
        all.Close();
    }

    static async Task ChaptersUI(Shell shell, Movie film)
    {
        var results = await Task.Run(() => ChapterAnalysis.Scan(film.FilePath, film.Duration, new Progress<double>(), default));
        Log("scene strengths " + string.Join(" ", results.Select(r => $"{r.Time}={r.Strength}")));
        var chosen = ChapterAnalysis.Choose(results, 2, .21, film.Duration, []);
        Check(chosen.Select(x => x.Time).SequenceEqual([2d, 4d, 6d]), "three actual cuts inside one long GOP");
        Check(ChapterAnalysis.Choose(results, 5, .21, film.Duration, []).Length < 3, "minimum chapter spacing");
        shell.OpenMovie(film, captions: true);
        var w = shell.PlayerWindow!;
        await Until(() => w.engine?.Loaded == true && w.Movie.Duration == 8, "open four-scene test movie");
        var scenes = await OpenTestSheet(w, "북마크와 챕터", () => w.OpenScenes());
        var win = await OpenTestSheet(scenes, "자동 챕터", () => Press(BatchButton(scenes, "자동 챕터")));
        Press(BatchButton(win, "장면 분석 시작"));
        await Until(() => BatchButton(win, "선택한 챕터 적용").IsEnabled, "chapter candidates ready");
        Snap(win, "automatic-chapters");
        Press(BatchButton(win, "선택 해제"));
        Check(!BatchButton(win, "선택한 챕터 적용").IsEnabled, "empty selection never clears existing chapters");
        Press(BatchButton(win, "모두 선택"));
        Press(BatchButton(win, "선택한 챕터 적용"));
        await Until(() => w.generated.Length == 3 && !scenes.HasPrompt, "custom chapter timeline loaded");
        Check(w.Movie.Scenes.Length == 4 && w.chapters.Length == 3, "manual bookmarks stay unchanged");
        scenes.Close();
        w.Close();
    }
}
#endif

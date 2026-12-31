#if AUDIT
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace MoaPlay;

public static partial class UiAudit
{
    public static async void TermsRun(App app)
    {
        if (!Path.IsPathFullyQualified(outdir) || Directory.Exists(Paths.Root)) { app.Shutdown(2); return; }
        app.DispatcherUnhandledException += (_, e) => { Log("UNHANDLED " + e.Exception); e.Handled = true; app.Shutdown(4); };
        int code = 1;
        Library? db = null;
        try
        {
            db = new Library();
            db.Settings.Preview = db.Settings.AutoCatalog = false;
            db.Settings.Muted = true;
            var shell = new Shell(db);
            Hide(shell);
            shell.Show();
            var editor = new TermEditor(shell, db);
            WithDialog(shell, "개인 번역 사전", () => editor.View.ShowForm(), w =>
            {
                void Add(string a, string b, string c = "")
                {
                    editor.Source.Text = a;
                    editor.Preferred.Text = b;
                    editor.Existing.Text = c;
                    Press(BatchButton(w, "추가"));
                }
                Add("先輩", "선배", "선배님");
                Add("大丈夫", "괜찮아");
                Add("ちょっと待って", "잠깐만");
                Add("お兄ちゃん", "오빠");
                w.UpdateLayout();
                Snap(w, "translation-terms");
                editor.Query.Text = "선배";
                w.UpdateLayout();
                Check(Children<TextBlock>(w.Body).Any(b => b.Text.Contains("검색 1개")), "glossary search");
                Press(BatchButton(w, "사전 저장"));
            });
            Check(db.Settings.TranslationTerms.Count == 4 && db.Settings.MakeGlossaryCopy, "personal glossary preferences saved");
            var g = new TranslationTerms(db.Settings.TranslationTerms);
            string? Suggest(string a, string b) => TranslationTerms.Suggest(a, b, g.Matches(a));
            Check(Suggest("大丈夫？", "괜찮아요?") == "괜찮아?" && Suggest("ちょっと待って！", "기다려!") == "잠깐만!" &&
                Suggest("お兄ちゃんと散歩。", "형과 산책.") == null, "whole phrases preserve punctuation and cannot replace larger utterances");
            Check(Suggest("先輩、駅です。", "선배님, 역이에요.") == "선배, 역이에요." &&
                Suggest("先生、駅です。", "선배님, 역이에요.") == null && Suggest("先輩。", "대선배님.") == null &&
                Suggest("先輩。", "선배님, 선배님.") == null, "dual language guard, token boundaries, no ambiguous replacement");
            Check(new TranslationTerms([new("Ann", "앤")]).Matches("Annie").Length == 0, "no partial English name replacement");
            try { _ = new TranslationTerms([new("大丈夫", "시간\n00:00:00 --> 00:30:00")]); Check(false, "malformed term accepted"); }
            catch (InvalidDataException) { Check(true, "timing and markup injection rejected"); }
            var movie = await TestGlossaryFlow(shell);
            shell.Close();
            var zip = Path.Combine(outdir, "terms.zip");
            Archive.Save(db, zip);
            string root = Paths.Root;
            Paths.Root = Path.Combine(outdir, "restored");
            using (var restored = new Library())
            {
                restored.Restore(Archive.Load(zip, restored));
                var item = restored.FindMovie(movie.Key)!;
                var variant = item.Tracks.Last(t => t.Label.Contains("사전 적용"));
                var draft = new ReviewDraft(item, variant, variant.SourceFile!, Subs.Read(variant.SourceFile!).ToArray(), Subs.Read(variant.File).ToArray());
                Check(restored.Settings.TranslationTerms.Count == 4 && draft.Saved(0).Any(c => c.Name == "사전 적용 전" && c.Text == "괜찮아요?"),
                    "restored glossary and reversible model/variant pair with remapped files");
            }
            Paths.Root = root;
            Log("PASS");
            code = 0;
        }
        catch (Exception ex) { Log("FAILED " + ex); }
        finally { app.Shutdown(code); if (code == 0) db?.Dispose(); }
    }

    static async Task<Movie> TestGlossaryFlow(Shell shell)
    {
        var db = shell.Db;
        var path = Path.Combine(outdir, "여행.mp4");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Sample", "바다로 가는 기차.mp4"), path);
        var ja = Path.ChangeExtension(path, "ja.srt");
        string[] japanese = ["大丈夫？", "先輩、駅です。", "9時に行こう。", "海が見えます。", "駅です。", "お兄ちゃんと散歩。"];
        string[] korean = ["괜찮아요?", "선배님, 역이에요.", "8시에 가자.", "海が見えます。", "역이에요.", "언니랑 산책."];
        var source = japanese.Select((s, i) => new Cue(i * 2, i * 2 + 1.8, s)).ToArray();
        var raw = source.Select((c, i) => c with { Text = korean[i] }).ToArray();
        Subs.Export(ja, source);
        var movie = new Movie { FilePath = path, Title = "기차 여행", Duration = 12 };
        movie.Attach("일본어", ja);
        movie.SubDelay = -1.2;
        db.Import([movie]);
        movie = db.Items.Single();
        shell.Jobs.RunSpeech = (_, _, _) => Task.FromResult(raw.ToList());
        shell.Jobs.Enqueue([movie], JapaneseBatch with { SkipExisting = false, TranslateOnly = true });
        await shell.Jobs.Completion;
        Check(movie.SubDelay == -1.2 && movie.SameSubtitleTiming(ja, null) &&
            movie.SameSubtitleTiming(movie.Tracks[^2].File, ja) && !movie.SameSubtitleTiming(ja + ".unrelated", null),
            "translation and both glossary copies retain source sync only within the same family");
        Check(movie.Tracks.Count == 3 && movie.Subtitle == movie.Tracks[^1].File &&
            Subs.Read(movie.Tracks[^2].File).SequenceEqual(raw) && Subs.Read(movie.Subtitle)[0].Text == "괜찮아?" &&
            Subs.Read(movie.Subtitle)[1].Text == "선배, 역이에요." && Subs.Read(movie.Subtitle)[5] == raw[5],
            "batch writes only a separate guarded glossary copy and retains the full raw track");
        var draft = new ReviewDraft(movie, movie.Tracks[^2], ja, source, raw);
        draft.SetTerms([new("大丈夫", "괜찮으세요")]);
        Check(draft.Evaluate(0, [], true).Choice?.Text == "괜찮으세요?", "latest expression supersedes an older saved copy");
        draft.SetTerms([]);
        Check(draft.Evaluate(0, [], true).Choice == null && draft.Saved(0).Count > 0,
            "removed term stays available only for manual comparison");
        draft.SetTerms(db.Settings.TranslationTerms);
        Check(draft.Evaluate(2, [new("모델", "7시에 가자.")]).Choice == null &&
            draft.Evaluate(2, [new("모델", "9시에 가자.")]).Choice != null &&
            draft.Evaluate(4, [new("모델", "기차역입니다.")]).Choice == null &&
            draft.Evaluate(4, [new("A", "기차역입니다."), new("B", "기차역입니다.")]).Choice?.Text == "기차역입니다." &&
            draft.Evaluate(3, [new("A", "바다다."), new("B", "바다가 보여요.")]).Choice == null,
            "automatic evaluation rejects bad numbers, rewards agreement and preserves ties");
        var w = new TranslationCompare(shell, db, source, 0, "기차 여행 · 번역 검수", draft: draft, review: true);
        _ = shell.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => w.ShowForm()));
        await Until(() => w.IsVisible, "glossary review open");
        w.Filter!.SelectedIndex = TranslationCompare.TermsFilter;
        w.UpdateLayout();
        Press(BatchButton(w, "사전 적용"));
        await Until(() => !w.Busy && draft.AutoCount == 2, "apply safe dictionary choices in checked rows only");
        w.Choose(0, new("직접 선택", "괜찮니?"));
        Press(BatchButton(w, "자동 선택 취소"));
        Check(draft.Count == 1 && draft.Final(0) == "괜찮니?" && draft.Final(1) == raw[1].Text, "undo automatic only, preserving manual override");
        w.Filter.SelectedIndex = TranslationCompare.All;
        Press(BatchButton(w, "범위 전체 선택"));
        var enabled = w.Choices.Where(pair => pair.Value.IsEnabled).Select(pair => pair.Key).ToArray();
        foreach (var mode in enabled) ReviewChange(w.Choices[mode], true);
        w.autoAfter.IsChecked = true;
        w.RunSpeech = (job, _, _) => Task.FromResult(job.TranslateLines!.Select(c => c with
        {
            Text = c.Text switch { "9時に行こう。" => "9시에 가자.", "海が見えます。" => "바다가 보여요.",
                "お兄ちゃんと散歩。" => "오빠와 산책.", _ => raw[Array.IndexOf(source, c)].Text }
        }).ToList());
        await w.Compare();
        Check(draft.AutoCount >= 4 && draft.Final(0) == "괜찮니?" && draft.Final(2) == "9시에 가자." &&
            draft.Final(3) == "바다가 보여요." && draft.Final(5) == "오빠와 산책.", "comparison and automatic per-line selection use current settings and terms");
        w.UpdateLayout();
        Snap(w, "auto-review");
        w.Filter.SelectedIndex = TranslationCompare.AutoFilter;
        Check(w.Table().Contains("9시에 가자.") && !w.Table().Contains("괜찮니?"), "review only automatic picks");
        w.Width = w.MinWidth;
        w.Height = w.MinHeight;
        w.UpdateLayout();
        Snap(w, "auto-review-small");
        Press(BatchButton(w, "자동 선택 취소"));
        w.Choose(0, null);
        w.Close();
        await Until(() => !shell.HasPrompt, "auto review closes cleanly");
        return movie;
    }
}
#endif

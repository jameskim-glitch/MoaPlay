#if AUDIT
using System.Windows;
using System.Windows.Controls;

namespace MoaPlay;

public static partial class UiAudit
{
    static async Task CheckEditedReviews(Shell shell)
    {
        var db = shell.Db;
        var film = DemoClip("산책길의 작은 역", outdir, 44);
        string ja = Path.ChangeExtension(film.FilePath, "ja.srt");
        string ko = Path.ChangeExtension(film.FilePath, "ko.srt");
        var source = Enumerable.Range(0, 620).Select(i => new Cue(i * 4, i * 4 + 1, $"{i + 1}番の駅です。")).ToArray();
        var target = source.Select((c, i) => c with { Text = $"{i + 1}번 역입니다." }).ToArray();
        source[301] = source[301] with { Text = "窓の外を見ると、遠くに青い海が見えます。" };
        target[301] = target[301] with { Text = "창밖을 바라보면 저 멀리 파란 바다가 보입니다." };
        Subs.Export(ja, source);
        Subs.Export(ko, target);
        film.Attach("일본어 원문", ja);
        film.Attach("직접 편집   ·   01/01 07:49:49", ko, ja);
        db.Import([film]);
        film = db.FindMovie(film.Key)!;
        shell.OpenMovie(film, captions: true);
        await Until(() => shell.PlayerWindow is { engine.Loaded: true, cues.Count: 620 }, "open edited 620-line translation");
        var viewer = shell.PlayerWindow!;
        viewer.engine!.Paused = true;
        void Review() => Press(BatchButton(viewer, "번역 검수"));
        var w = await OpenComparison(viewer, Review);
        bool Has(string s) => Children<TextBlock>(w).Any(t => t.Text.Contains(s));
        Check(Has("미확인 1줄") && Has("읽기 빠듯함") && Has("전체 변경 0줄") && w.Draft!.Issues[301] == ReviewIssue.Length &&
            BatchButton(w, "기존 번역으로 검수 완료").IsEnabled, "one length warning, zero changes, enabled no-copy completion");
        Snap(w, "review-finish");
        Press(BatchButton(w, "기존 번역으로 검수 완료"));
        await Until(() => !viewer.HasPrompt && db.Reports(film.Key).SingleOrDefault()?.Reviewed == true,
            "one-click completion persists for a manual copy without batch history");
        using (var reopened = new Library())
            Check(reopened.Reports(film.Key).Single() is { HasReview: false, Waiting.Length: 0 } &&
                film.Tracks.Count == 2 && target.SequenceEqual(Subs.Read(ko)), "fresh connection sees approval and no duplicate");
        w = await OpenComparison(viewer, Review);
        Check(Has("미확인 0줄") && Has("이미 검수를 마친 자막"), "approved length warning does not reopen as pending");
        w.Close();
        await Until(() => !viewer.HasPrompt, "leave completed review");

        var reference = db.Reports(film.Key).Single();
        var job = reference with
        {
            Id = "copy-qa",
            Reviewed = false,
            State = CaptionState.Review,
            Waiting = [new ReviewLine(301, ReviewIssue.Length), new ReviewLine(0, ReviewIssue.None)]
        };
        db.SaveReport(job);
        viewer.SetEditor(1);
        viewer.words.Text = "2번 기차역입니다.";
        viewer.SaveEditor();
        string edited = film.Subtitle;
        var moved = db.Reports(film.Key).Single(r => r.Id == job.Id);
        Check(edited != ko && moved.Track == edited && moved.HasReview && moved.Fingerprint != job.Fingerprint &&
            moved.Waiting.Length == 2 && db.Reports(film.Key).Single(r => r.Id == reference.Id).Track == ko,
            "manual text edits carry only matching open work and preserve previous finished results");
        w = await OpenComparison(viewer, () => viewer.OpenReport(edited, moved));
        var all = await OpenTestSheet(w, "기존 번역으로 검수 완료", () => Press(BatchButton(w, "기존 번역으로 검수 완료")));
        Press(BatchButton(all, "취소"));
        await Until(() => !w.HasPrompt, "cancel bulk approval");
        Check(db.Reports(film.Key).Single(r => r.Id == job.Id).HasReview, "cancel preserves both warnings");
        all = await OpenTestSheet(w, "기존 번역으로 검수 완료", () => Press(BatchButton(w, "기존 번역으로 검수 완료")));
        Press(BatchButton(all, "검수 완료"));
        await Until(() => !viewer.HasPrompt, "finish the two remaining lines");
        Check(db.Reports(film.Key).All(r => !r.HasReview) && film.Subtitle == edited, "keep complete review leaves edited file selected");

        // A separately created manual copy from the previous version has
        // no parent field. Require a positive choice before adopting a job.
        var orphan = job with { Id = "earlier-translation", Track = ko, Waiting = [job.Waiting[0]] };
        db.SaveReport(orphan);
        string older = db.SaveCaptionCopy(film, target.Select((c, i) => i == 3 ? c with { Text = "4번 기차역입니다." } : c), "edit");
        film.Attach("직접 편집   ·   12/31 17:10:02", older, ja);
        db.Save(film);
        var link = await OpenTestSheet(viewer, "편집본에 검수 대기 연결", () => viewer.OpenReport(older, null));
        w = await OpenComparison(viewer, () => Press(BatchButton(link, "연결해서 검수")));
        Check(w.Filter!.SelectedIndex == TranslationCompare.PendingFilter && Has("미확인 1줄") &&
            db.Reports(film.Key).Single(r => r.Id == orphan.Id).Track == ko, "selecting the old job does not commit early");
        Press(BatchButton(w, "기존 번역으로 검수 완료"));
        await Until(() => !viewer.HasPrompt, "approve linked legacy job");
        Check(db.Reports(film.Key).Single(r => r.Id == orphan.Id) is { HasReview: false } linked &&
            linked.Track == older && target.SequenceEqual(Subs.Read(ko)) && source.SequenceEqual(Subs.Read(ja)),
            "selected legacy report completes without touching external subtitle files");
        viewer.Close();
    }
}
#endif

#if AUDIT
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
namespace MoaPlay;

public static partial class UiAudit
{
    public static async void RulesRun(App app)
    {
        if (!Path.IsPathFullyQualified(outdir) || Directory.Exists(Paths.Root)) { app.Shutdown(2); return; }
        app.DispatcherUnhandledException += (_, e) => { Log("UNHANDLED " + e.Exception); e.Handled = true; app.Shutdown(4); };
        int code = 1;
        try
        {
            Paths.Init();
            using var db = new Library();
            var pref = db.Settings;
            pref.AutoUpdates = pref.AutoCatalog = pref.AutoProfiles = pref.Preview = pref.FolderTag = false;
            pref.Resume = pref.Muted = true;
            var first = DemoClip("동해 여행", outdir, 1);
            var skip = DemoClip("여행 예고편", outdir, 2);
            var lost = DemoClip("여행 연습", outdir, 3);
            var studio = DemoClip("창밖의 풍경", outdir, 4);
            first.Actors = ["직접 입력"];
            first.Tags = ["기존"];
            first.Edited = true;
            first.Height = skip.Height = 1080;
            db.Import([first, skip, lost, studio]);
            string Id() => Guid.NewGuid().ToString("N");
            var shelf = new LibraryShelf(Id(), "여행을 떠나요", false, [new(studio.Key)]);
            db.SaveShelves([shelf]);
            var travel = new FilingRule(Id(), "여행 영상 정리",
                [new(RuleField.Title, RuleCompare.Contains, "여행"), new(RuleField.Height, RuleCompare.AtLeast, "720")],
                [new(RuleField.File, RuleCompare.Contains, "예고")], "여행, 고화질", "여행자", shelf.Id, Stop: true);
            var landscape = new FilingRule(Id(), "제작사 또는 배우", [new(RuleField.Actor, RuleCompare.Contains, "직접"),
                new(RuleField.Studio, RuleCompare.EqualsText, "바다 스튜디오")], [], "풍경", "", Any: true);
            db.CommitSettings(p => p.FilingRules = [travel, landscape]);
            var plan = db.Classify(db.Items);
            Check(plan.Changes.Length == 1 && plan.Changes[0].Movie == first && !first.Tags.Contains("고화질") &&
                pref.Shelves[0].Items.Length == 1, "dry run, AND, exceptions and stop priority");
            var reordered = db.Classify(db.Items, [landscape, travel]);
            Check(reordered.Changes.Single().After.Tags.Contains("풍경"), "OR and changing priorities");
            Check(db.ApplyClassification(plan) == 1 && first.Actors.SequenceEqual(["직접 입력", "여행자"]) &&
                first.Tags.SequenceEqual(["기존", "여행", "고화질"]) && pref.Shelves[0].Items.Length == 2, "append names and shelf atomically");
            Check(db.Classify(db.Items).Changes.Length == 0, "repeat is idempotent");
            first.Rating = 4;
            db.Save(first);
            db.UndoBatch(db.ChangeBatches().First());
            Check(first.Rating == 4 && first.Tags.SequenceEqual(["기존"]) && pref.Shelves[0].Items.SequenceEqual(shelf.Items), "undo touches classification only");
            var stale = db.Classify([first]);
            first.Height = 480;
            db.Save(first);
            bool prevented = false;
            try { db.ApplyClassification(stale); } catch (InvalidDataException) { prevented = true; }
            Check(prevented && first.Tags.SequenceEqual(["기존"]), "reject stale preview");
            first.Height = 1080;
            var fresh = DemoClip("동해 여행 2", outdir, 5);
            fresh.Height = 1080;
            db.Import([fresh]);
            Check(fresh.Tags.Contains("고화질") && pref.Shelves[0].Items.Last().Key == fresh.Key, "new video auto classified");
            db.ModifyInfo(studio, m => m.SetInfo(new WorkInfo { SourceCode = "MOA-017", ProductId = "moa00017", TitleJa = "海へ", Maker = "바다 스튜디오" }, false));
            Check(studio.Tags.Contains("풍경"), "online lookup completion triggers classification");
            var undo = db.ChangeBatches().First(x => x.Caption == "자동 분류");
            db.UndoBatch(undo);
            db.RunRules([studio]);
            Check(!studio.Tags.Contains("풍경"), "subsequent catalog refresh does not re-add undone labels");
            using (var reopened = new Library())
                Check(reopened.Settings.FilingRules.Count == 2 && reopened.Settings.FilingRules[0].Stop, "persist rule order");
            var shell = new Shell(db);
            Hide(shell);
            shell.Show();
            try
            {
                await Until(() => shell.VisibleItems.Count == 5, "ready");
                var panel = await OpenTestSheet(shell, "자동 분류", () => Press(BatchButton(shell, "자동 분류")));
                Snap(panel, "rules");
                var edit = await OpenTestSheet(panel, "자동 분류 규칙 편집", () => Press(FindSceneButton(panel, "규칙 편집")));
                Snap(edit, "editor");
                Press(BatchButton(edit, "＋ 조건"));
                Press(BatchButton(edit, "＋ 제외 조건"));
                Check(Children<TextBox>(edit.Body).Count() == 8, "dynamic conditions and exceptions");
                Press(BatchButton(edit, "취소"));
                var preview = await OpenTestSheet(panel, "자동 분류 미리보기", () => Press(BatchButton(panel, "적용 미리보기")));
                Snap(preview, "preview");
                Press(BatchButton(preview, "분류 적용"));
                await Until(() => !preview.IsVisible && first.Tags.Contains("여행"), "commit preview from UI");
                panel.Close();
            }
            finally { shell.Close(); }
            Log("PASS");
            code = 0;
        }
        catch (Exception ex) { Log("FAILED " + ex); }
        finally { app.Shutdown(code); }
    }

}
#endif

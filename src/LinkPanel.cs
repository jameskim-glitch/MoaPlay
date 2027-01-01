using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using static MoaPlay.Ui;

namespace MoaPlay;

public partial class Shell
{
    internal void RecoverPaths()
    {
        if (!CanMaintain) { Toast(MaintenanceHint); return; }
        var ui = new AnalysisPanel(this, "이동한 영상 일괄 복구",
            "옮긴 폴더를 선택하세요. 원래 위치에 없는 영상만 찾아 별점·시청 이력·자막·북마크를 유지합니다. 파일은 이동하지 않습니다.", 820);
        var w = ui.Window;
        var entries = new List<LinkMatch>();
        var chosen = new HashSet<LinkMatch>();
        int limit = 25;
        string root = "";
        var apply = w.Option("선택한 연결 복구", () =>
        {
            if (ui.Busy || chosen.Count == 0) return;
            if (!CanMaintain) { w.Warn(MaintenanceHint); return; }
            try
            {
                var selection = chosen.ToArray();
                if (!AskMerge(w, selection) || ConfirmLinkChanges(w, selection) is not { } approved) return;
                int count = Db.RelinkMany(selection, approved, w);
                if (folderChoice != "" && approved.FirstOrDefault(f => f.Old.Equals(Library.FolderName(folderChoice), StringComparison.OrdinalIgnoreCase)) is { } remapped)
                    folderChoice = remapped.Target;
                if (activeSmart != null) activeSmart = Pref.SmartLists.Find(x => x.Id == activeSmart.Id);
                previousScan = null;
                w.Finish();
                Refresh(false);
                Toast($"영상 {count:N0}개의 경로를 복구했습니다.");
            }
            catch (Exception ex) { w.Warn(ex.Message); }
        }, true);
        apply.IsEnabled = false;
        void Update()
        {
            ui.State.Text = $"원래 위치에 없음 {entries.Count:N0}개    후보 {entries.Count(m => m.Target != null):N0}개    선택 {chosen.Count:N0}개";
            apply.IsEnabled = chosen.Count > 0;
        }
        void Draw()
        {
            ui.Result.Children.Clear();
            Update();
            var tools = ui.Result.Put(GridOf("* a a"));
            tools.Put(Txt(root, 12.5, Soft).Hint(root));
            tools.Put(Btn("확실한 후보만", () =>
            {
                chosen = entries.Where(x => x.Confident && x.Target != null).ToHashSet();
                Draw();
            }, "active", null, 31), 1);
            tools.Put(Btn("선택 해제", () => { chosen.Clear(); Draw(); }, "chip", null, 31).Space(6), 2);
            var list = Col();
            ui.Result.Put(Scroll(list).Space(0, 11)).MaxHeight = Math.Min(395, SystemParameters.WorkArea.Height - 377);
            foreach (var entry in entries.Take(limit))
            {
                var block = Col();
                var top = block.Put(GridOf("* a"));
                var check = top.Put(Check(entry.Title, chosen.Contains(entry)).Hint(entry.Title));
                check.IsEnabled = entry.Target != null;
                check.Click += (_, _) => { if (check.IsChecked == true) chosen.Add(entry); else chosen.Remove(entry); Update(); };
                top.Put(Txt(entry.Reason, 12, entry.Confident ? Green : Amber, true).Space(8), 1);
                block.Put(Txt(Db.FindMovie(entry.Key)?.LastPath ?? entry.OldPath, 12.5, Dim, false, true).Space(25, 5));
                if (entry.Target != null)
                    block.Put(Txt("→   " + entry.Target.PathName, 13.5, White, true, true).Space(25, 4));
                list.Put(Box(block, Card, 9, Line, 12).Space(0, 0, 8, 7));
            }
            if (entries.Count > limit) list.Put(Btn("후보 더 보기", () => { limit += 25; Draw(); }));
            if (entries.Count == 0) list.Put(Txt("기존 위치에서 찾을 수 없는 영상이 없습니다.", 14, Soft).Space(0, 15));
        }
        w.Option("새 위치 검사", async () =>
        {
            if (ui.Busy) return;
            var picker = new OpenFolderDialog { Title = "영상을 옮긴 폴더를 선택하세요" };
            if (picker.ShowDialog(w) != true) return;
            root = picker.FolderName;
            apply.IsEnabled = false;
            var library = Db.Items.Select(m => m.Copy()).ToArray();
            await ui.Run("영상 파일 확인", (progress, token) => Task.FromResult(LinkRepair.Find(library, root, progress, token)), result =>
            {
                entries = [.. result.OrderByDescending(e => e.Confident).ThenByDescending(e => e.Target != null)];
                chosen = entries.Where(e => e.Confident && e.Target != null).ToHashSet();
                limit = 25;
                Draw();
            });
        }, false, "active");
        ui.State.Text = "이름·용량과 저장된 내용 표본을 비교합니다. 먼저 등록된 후보는 직접 선택해 병합하세요.";
        w.ShowForm();
    }
}

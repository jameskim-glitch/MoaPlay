using System.Windows;
using System.Windows.Controls;
using static MoaPlay.Ui;

namespace MoaPlay;

public partial class Shell
{
    DuplicateReport? previousScan;

    internal void FindDuplicates()
    {
        if (closing || MaintenanceActive || HasPrompt) return;
        if (importing != null) { Toast("영상 등록을 마친 뒤 중복을 검사하세요."); return; }
        var ui = new AnalysisPanel(this, "중복 영상 검사",
            "파일 내용이 같은 영상과 화질이 달라도 장면이 비슷한 영상을 찾습니다. 이 검사는 영상이나 목록을 변경하지 않습니다.", 760);
        var w = ui.Window;
        var controls = GridOf("1.1* 1.5* a").Space(0, 15);
        w.Body.Children.Insert(1, controls);
        var scope = controls.Put(Combo([$"전체 영상  {Db.Items.Count:N0}편", $"현재 결과  {VisibleItems.Count:N0}편"], healthFilter == null ? 0 : 1));
        var similar = controls.Put(Check("화질이 다른 영상도 비교", true).Space(12), 1);
        var scan = controls.Put(Btn("검사 시작", null, "primary", null, 37), 2);
        var note = Txt("장면 유사 검사는 영상 길이와 여섯 곳의 화면을 비교합니다. 음성이나 자막이 다른 버전도 포함될 수 있습니다.",
            12.5, Dim, false, true).Space(0, 5);
        note.LineHeight = 19;
        w.Body.Put(note);
        string chosen = "";
        Movie[]? bundle = null;
        int page = 0;
        void Present(DuplicateReport report)
        {
            var groups = report.Groups;
            int exact = groups.Count(g => g.Exact);
            ui.State.Text = $"검사 {report.Checked:N0}편   ·   파일 동일 {exact:N0}묶음   ·   장면 유사 {groups.Length - exact:N0}묶음" +
                (report.Skipped > 0 ? $"   ·   일부 검사 불가 {report.Skipped:N0}편" : "");
            ui.Result.Children.Clear();
            if (groups.Length == 0)
            {
                ui.Result.Put(Txt("선택한 범위에서 중복 후보를 찾지 못했습니다.", 14, Soft).Space(0, 8));
                return;
            }
            int pages = (groups.Length + 2) / 3;
            page = Math.Clamp(page, 0, pages - 1);
            var nav = ui.Result.Put(GridOf("* a a a").Space(0, 0, 0, 7));
            nav.Put(Txt("파일 위치와 크기를 확인하거나 영상을 직접 재생해 보세요.", 13, Soft));
            var before = nav.Put(IconBtn("left", "이전 묶음", () => { page--; Present(report); }, 30), 1);
            nav.Put(Txt($"{page + 1} / {pages}", 12.5, Dim).Space(5, 0, 5), 2);
            var after = nav.Put(IconBtn("right", "다음 묶음", () => { page++; Present(report); }, 30), 3);
            before.IsEnabled = page > 0;
            after.IsEnabled = page + 1 < pages;
            var results = Col();
            ui.Result.Put(Scroll(results)).MaxHeight = 420;
            foreach (var group in groups.Skip(page * 3).Take(3))
            {
                var card = Col();
                string kind = group.Exact ? "파일 동일   ·   전체 파일 해시 일치" :
                    $"장면 유사   ·   기준 영상과 {group.Matches} / {DuplicateScan.Positions.Length}곳 이상 일치";
                card.Put(Txt($"{kind}   ·   {group.Files.Length:N0}편", 13, group.Exact ? Green : Amber, true).Space(0, 0, 0, 4));
                foreach (var file in group.Files)
                {
                    var row = card.Put(GridOf("* a a").Space(0, 6));
                    var info = row.Put(Col().Space(0, 0, 12));
                    string details = (file.Height > 0 ? file.Width + " × " + file.Height + "   ·   " : "") +
                        (file.Duration > 0 ? Times.Clock(file.Duration) + "   ·   " : "") + Times.Bytes(file.Size);
                    info.Put(Txt(Path.GetFileName(file.Path), 14.5, White, true).Hint(file.Title));
                    info.Put(Txt(details, 12.5, Soft).Space(0, 3));
                    info.Put(Txt(Path.GetDirectoryName(file.Path) ?? "", 12, Dim).Space(0, 3).Hint(file.Path));
                    void CheckFile(Action action)
                    {
                        if (Db.FindMovie(file.Key)?.FilePath != file.Path || !file.StillMatches())
                        {
                            w.Warn("검사 이후 파일이 변경됐습니다. 다시 검사하세요.");
                            return;
                        }
                        try { action(); }
                        catch (Exception ex) { w.Warn(ex.Message); }
                    }
                    row.Put(IconBtn("folder", "파일 위치 열기", () => CheckFile(() => Reveal(file.Path)), 34), 1);
                    row.Put(IconBtn("play", "영상 재생", () => CheckFile(() => { chosen = file.Key; w.Finish(); }), 34, Green), 2);
                }
                if (group.Files.Length <= 500 && group.Files.All(f => Db.GroupFor(f.Key) == null))
                    card.Put(Btn("한 작품으로 묶기", () =>
                    {
                        if (group.Files.Any(f => !f.StillMatches() || Db.FindMovie(f.Key)?.FilePath != f.Path))
                        { w.Warn("파일이 변경되었습니다. 다시 검사하세요."); return; }
                        bundle = group.Files.Select(f => Db.FindMovie(f.Key)!).ToArray();
                        w.Finish();
                    }, "active", null, 32).Space(0, 9));
                results.Put(Box(card, Card, 9, Line, 13).Space(0, 0, 5, 8));
            }
        }
        scan.Click += async (_, _) =>
        {
            var input = (scope.SelectedIndex == 1 ? VisibleItems : Db.Items).Select(m => m.Copy()).ToArray();
            if (input.Length < 2) { w.Warn("비교할 영상이 두 편 이상 필요합니다."); return; }
            bool pictures = similar.IsChecked == true;
            w.Warn("");
            previousScan = null;
            controls.IsEnabled = false;
            await ui.Run(pictures ? "파일과 장면 비교 중" : "파일 비교 중",
                (p, token) => DuplicateScan.Scan(input, pictures, p, token), report =>
                {
                    previousScan = report;
                    page = 0;
                    Present(report);
                });
            controls.IsEnabled = true;
        };
        ui.State.Text = "이 PC에서만 확인합니다. 용량이 큰 영상은 시간이 걸릴 수 있습니다.";
        if (previousScan is { } prior && prior.Groups.Length > 0 &&
            prior.Groups.All(g => g.Files.All(f => Db.FindMovie(f.Key)?.FilePath == f.Path)))
        {
            Present(prior);
            ui.State.Text = "직전 결과   ·   " + ui.State.Text;
        }
        if (w.ShowForm() && Db.FindMovie(chosen) is { } movie) OpenMovie(movie);
        else if (bundle != null) OpenNewGroup(bundle);
    }
}

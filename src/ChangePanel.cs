using System.Windows;
using System.Windows.Controls;
using static MoaPlay.Ui;

namespace MoaPlay;

public partial class Shell
{
    internal static void ShowDifferences(Sheet w, int count, Func<int, int, IEnumerable<string>> load)
    {
        const int size = 32;
        var pages = w.Body.Put(GridOf("* a a a").Space(0, 13, 0, 8));
        var pager = pages.Put(Txt("변경 전   →   변경 후", 13, Green, true));
        var back = pages.Put(IconBtn("left", "이전 페이지", null, 30), 1);
        var number = pages.Put(Txt("", 13, Soft, true).Space(10, 0, 10), 2);
        var forward = pages.Put(IconBtn("right", "다음 페이지", null, 30), 3);
        var rows = Col();
        var scroll = w.Body.Put(Scroll(rows));
        scroll.MaxHeight = Math.Clamp(SystemParameters.WorkArea.Height - 380, 180, 450);
        int page = 0, total = Math.Max(1, (count + size - 1) / size);
        void Draw()
        {
            rows.Children.Clear();
            foreach (var line in load(page * size, size))
            {
                string[] parts = line.Split('\n', 2);
                var item = Col(Txt(parts[0], 14, White, true, true));
                if (parts.Length == 2) item.Put(Txt(parts[1], 13, Soft, false, true).Space(0, 5));
                rows.Put(Box(item, Card, 7, Line, 12).Space(0, 0, 8, 6));
            }
            back.IsEnabled = page > 0;
            forward.IsEnabled = page + 1 < total;
            number.Text = $"{page + 1} / {total}";
            scroll.ScrollToTop();
        }
        back.Click += (_, _) => { page--; Draw(); };
        forward.Click += (_, _) => { page++; Draw(); };
        Draw();
    }

    internal void ShowChanges(Window owner)
    {
        var w = new Sheet(owner, "최근 변경 내역", 746);
        int[] days = [0, 1, 7, 30, 90];
        var top = w.Body.Put(GridOf("* a a a a"));
        top.Put(Head("되돌릴 수 있는 작업", 17));
        top.Put(Txt("보관 기간", 13, Soft).Space(0, 0, 9), 1);
        var keep = top.Put(Combo(["기록 안 함", "하루", "7일", "30일", "90일"], Array.IndexOf(days, Db.ChangeDays), 136), 2);
        var sizes = Library.ChangeSizes;
        top.Put(Txt("용량", 13, Soft).Space(16, 0, 9), 3);
        var size = top.Put(Combo(sizes.Select(n => n == 0 ? "제한 없음" : n + " MB").ToArray(), Array.IndexOf(sizes, Db.ChangeMegabytes), 120), 4);
        var usage = w.Body.Put(Txt("", 13, Green, true, true).Space(0, 12));
        w.Body.Put(Txt("가장 최근 작업 한 건은 용량이 커도 남깁니다. 병합 분리에는 직전 백업이 필요합니다. 이후 같은 정보가 바뀌었다면 덮어쓰지 않습니다.", 13, Soft, false, true).Space(0, 7));
        var body = Col();
        w.Body.Put(Scroll(body).Space(0, 16)).MaxHeight = Math.Clamp(SystemParameters.WorkArea.Height - 360, 205, 480);
        bool updating = false, changed = false;
        void Draw()
        {
            body.Children.Clear();
            var rows = Db.ChangeBatches();
            usage.Text = $"변경 내역 {rows.Count:N0} / 100건    ·    {Times.Bytes(Db.ChangeBytes())} 사용    ·    백업 ZIP 제외";
            size.IsEnabled = Db.ChangeDays != 0;
            if (rows.Count == 0)
                body.Put(Txt("보관 중인 작업이 없습니다.", 14, Dim).Space(0, 20, 0, 24));
            foreach (var batch in rows)
            {
                var row = GridOf("* a a");
                var info = row.Put(Col());
                info.Put(Txt(batch.Caption, 14, White, true));
                info.Put(Txt($"{new DateTime(batch.Stamp, DateTimeKind.Utc).ToLocalTime():yyyy-MM-dd  HH:mm}     ·     {batch.Count:N0}건", 12.5, Dim).Space(0, 6));
                row.Put(Btn("내용 확인", () =>
                {
                    var detail = new Sheet(w, batch.Caption, 736);
                    detail.Body.Put(Head($"{batch.Count:N0}건의 변경 내역", 16));
                    ShowDifferences(detail, batch.Count, (first, n) => Db.ChangeRows(batch, first, n).Select(c => c.Summary));
                    detail.Option("닫기");
                    bool merge = Db.ChangeRows(batch, 0, 1).FirstOrDefault()?.Kind == "merge";
                    detail.Option(merge ? "병합 전으로 분리" : "전체 되돌리기", () =>
                    {
                        if (!CanMaintain) { detail.Warn(MaintenanceHint); return; }
                        if (merge)
                        {
                            if (!Sheet.Confirm(detail, "등록 분리 확인", "병합 직전 백업에서 두 등록 항목과 당시의 별점, 재생 기록, 목록을 복구합니다. 함께 연결한 경로도 되돌립니다. 실제 영상과 외부 자막 파일은 그대로 두므로 이전 위치는 연결이 필요할 수 있습니다.", "분리하기")) return;
                        }
                        else if (!Sheet.Confirm(detail, "변경 되돌리기", $"‘{batch.Caption}’ {batch.Count:N0}건을 되돌리고 이 내역을 지울까요? 원본 파일을 이동하거나 삭제하지 않습니다.", "되돌리기")) return;
                        try
                        {
                            Db.UndoBatch(batch, detail);
                            changed = true;
                            detail.Finish();
                        }
                        catch (Exception ex) { detail.Warn(ex.Message); }
                    }, true);
                    if (detail.ShowForm() == true) Draw();
                }, "active", null, 34), 2);
                body.Put(Box(row, Card, 8, Line, 12).Space(0, 0, 7, 7));
            }
        }
        keep.SelectionChanged += (_, _) =>
        {
            if (updating || keep.SelectedIndex < 0) return;
            int next = days[keep.SelectedIndex];
            if (next < Db.ChangeDays && !Sheet.Confirm(w, "보관 기간 변경", "새 기간을 벗어나는 변경 기록을 즉시 지웁니다. 보관함에 적용한 내용은 유지됩니다.", "기간 변경"))
            {
                updating = true;
                keep.SelectedIndex = Array.IndexOf(days, Db.ChangeDays);
                updating = false;
                return;
            }
            Db.KeepChanges(next);
            Draw();
        };
        size.SelectionChanged += (_, _) =>
        {
            if (updating || size.SelectedIndex < 0) return;
            int next = sizes[size.SelectedIndex];
            if (next != 0 && (Db.ChangeMegabytes == 0 || next < Db.ChangeMegabytes) &&
                !Sheet.Confirm(w, "보관 용량 변경", "새 용량을 넘는 오래된 내역을 작업 단위로 정리합니다. 이미 적용한 정보와 백업 ZIP은 유지됩니다.", "용량 변경"))
            {
                updating = true;
                size.SelectedIndex = Array.IndexOf(sizes, Db.ChangeMegabytes);
                updating = false;
                return;
            }
            Db.KeepChanges(Db.ChangeDays, next);
            Draw();
        };
        w.Option("내역 모두 지우기", () =>
        {
            if (!Sheet.Confirm(w, "변경 내역 삭제", "되돌릴 수 있는 작업 내역만 지울까요? 보관함에 적용한 내용은 유지됩니다.", "내역 삭제", true)) return;
            Db.PurgeChanges();
            Draw();
        }, false, "ghost");
        w.Option("닫기");
        Draw();
        w.ShowForm();
        if (changed)
        {
            previousScan = null;
            if (owner != this && owner is Sheet sheet) sheet.Close();
            Refresh(false);
        }
    }
}

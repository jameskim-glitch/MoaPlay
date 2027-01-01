using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using static MoaPlay.Ui;

namespace MoaPlay;

public partial class Shell
{
    internal void ChooseRestore(Window owner)
    {
        if (!CanMaintain) { Sheet.Info(owner, "진행 중인 작업", MaintenanceHint); return; }
        var w = new Sheet(owner, "백업 비교와 선택 복원", 652);
        w.Body.Put(Head("비교할 백업을 선택하세요", 17));
        w.Body.Put(Txt("최근 백업이나 직접 만든 ZIP을 열어 현재 보관함과 비교합니다. 확인 전에는 파일을 꺼내거나 정보를 변경하지 않습니다.", 13, Soft, false, true).Space(0, 8, 0, 14));
        string? file = null;
        void Select(string path) { file = path; w.Finish(); }
        var rows = Col();
        w.Body.Put(Scroll(rows)).MaxHeight = Math.Clamp(w.MaxHeight - 280, 164, 396);
        foreach (var entry in Db.KnownBackups().Take(40))
        {
            string path = entry.PathName;
            var item = Col(Txt(Path.GetFileName(path), 13.5, White, true),
                Txt($"{new DateTime(entry.Modified, DateTimeKind.Utc).ToLocalTime():yyyy.MM.dd  HH:mm}   ·   {Times.Bytes(entry.Bytes)}", 12, Soft).Space(0, 4));
            rows.Put(Btn(item, () => Select(path), "chip", null, 58).Space(0, 0, 5, 5).Hint(path)).HorizontalContentAlignment = HorizontalAlignment.Stretch;
        }
        if (rows.Children.Count == 0) rows.Put(Txt("기록된 백업이 없습니다. 직접 만든 ZIP을 선택하세요.", 13, Dim));
        w.Option("닫기");
        w.Option("ZIP 직접 선택", () =>
        {
            var dlg = new OpenFileDialog { Title = "비교할 모아플레이 백업", Filter = "모아플레이 백업|*.zip", AddToRecent = false };
            if (dlg.ShowDialog(w) == true) Select(dlg.FileName);
        }, true);
        if (!w.ShowForm() || file == null) return;
        try { RestorePanel(owner, file); }
        catch (Exception ex) { Sheet.Info(owner, "백업을 비교하지 못했습니다", ex.Message); }
    }

    internal void RestorePanel(Window owner, string file)
    {
        var (source, contents) = ArchiveWork.Read(owner, file);
        var plan = Recovery.Compare(Db, contents);
        var w = new Sheet(owner, "항목 선택 복원", Math.Min(870, SystemParameters.WorkArea.Width - 36));
        w.Body.Put(Head(Path.GetFileName(file), 16).Hint(file));
        w.Body.Put(Txt($"변경 {plan.Rows.Length:N0}편   ·   동일 {plan.Same:N0}편   ·   현재 등록 없음 {plan.Unmatched:N0}편   ·   파일 불일치 등 제외 {plan.Conflict:N0}편",
            13, Soft, false, true).Space(0, 8));
        w.Body.Put(Txt("복원할 항목을 고른 후 아래에서 영상을 체크하세요. 영상 경로, 외부 자막, 원본 파일, 온라인 작품 정보와 앱 설정은 유지합니다.",
            13, Soft, false, true).Space(0, 7));
        var columns = w.Body.Put(new WrapPanel().Space(0, 14));
        var flags = Recovery.Fields.ToDictionary(x => x.Field, x => columns.Put(Check(x.Label, x.Field == RestoreFields.Stars).Space(0, 0, 17, 5)));
        var top = w.Body.Put(GridOf("* a a").Space(0, 8));
        var search = Input("", 34);
        top.Put(search.Placeholder("제목, 품번 또는 파일 이름으로 검색"));
        var all = top.Put(Btn("검색 결과 전체 선택", null, "active", null, 34).Space(7), 1);
        var none = top.Put(Btn("선택 해제", null, "ghost", null, 34).Space(7), 2);
        var count = w.Body.Put(Txt("", 13, Green, true, true).Space(0, 12, 0, 10));
        var rows = Col();
        var scroll = w.Body.Put(Scroll(rows));
        scroll.MaxHeight = Math.Clamp(w.MaxHeight - 465, 166, 380);
        w.Body.Put(Txt("북마크를 복원하면 선택한 영상의 북마크가 교체됩니다. 사라진 장면은 장면 목록에서 빠집니다. 시청 기록에는 이어보기와 같은 시각의 장면 재생수가 포함됩니다.",
            12.5, Dim, false, true).Space(0, 10));
        var selected = new HashSet<string>();
        RecoveryRow[] matched = [];
        RestoreFields fields = RestoreFields.None;
        w.Option("취소");
        var apply = w.Option("선택 복원", () =>
        {
            if (!CanMaintain) { w.Warn(MaintenanceHint); return; }
            var chosen = plan.Rows.Where(r => selected.Contains(r.Live.Key) && r.Includes(fields)).ToArray();
            if (chosen.Length == 0) return;
            string names = string.Join(", ", Recovery.Fields.Where(f => fields.HasFlag(f.Field)).Select(f => f.Label));
            bool queue = (fields & (RestoreFields.Marks | RestoreFields.History)) != 0 && Db.QueueContains(selected);
            if (!Sheet.Confirm(w, "선택 항목 복원 확인", $"선택한 영상 {chosen.Length:N0}편의 {names} 항목 중 달라진 값만 복원할까요?\n\n현재 보관함은 먼저 백업하고 확인합니다." +
                (queue ? "\n선택 영상이 들어 있는 지난 재생 대기열을 초기화합니다." : ""), "백업 후 복원")) return;
            try
            {
                if (ArchiveWork.Run(w, "선택한 백업 확인", ct => BackupFile.Inspect(file, ct)) != source) throw new InvalidDataException("선택한 백업이 변경됐습니다. 다시 비교하세요.");
                Db.RestoreFieldsFrom(chosen, fields, w);
                previousScan = null;
                w.Finish();
            }
            catch (Exception ex) { w.Warn(ex.Message); }
        }, true);
        void Count()
        {
            count.Text = $"현재 값   →   백업 값      ·      검색 {matched.Length:N0}편   ·   전체 선택 {selected.Count:N0}편";
            apply.IsEnabled = selected.Count > 0;
        }
        int shown = 0;
        void More()
        {
            if (shown > 0) rows.Children.RemoveAt(rows.Children.Count - 1);
            foreach (var row in matched.Skip(shown).Take(30))
            {
                var changes = row.Changes.Where(c => fields.HasFlag(c.Field)).ToArray();
                var line = GridOf("34 * a");
                var check = line.Put(Check("", selected.Contains(row.Live.Key)).At(HorizontalAlignment.Left, VerticalAlignment.Top));
                check.Hint("복원 대상 선택  ·  " + row.Live.DisplayTitle);
                check.Click += (_, _) => { if (check.IsChecked == true) selected.Add(row.Live.Key); else selected.Remove(row.Live.Key); Count(); };
                var body = line.Put(Col(Txt(row.Live.DisplayTitle, 14, White, true).Hint(row.Live.FilePath)), 1);
                foreach (var change in changes)
                    body.Put(Txt($"{change.Title}    {change.Before}   →   {change.After}", 13, Soft, false, true).Space(0, 5));
                line.Put(Btn("상세 비교", () => FieldDetails(w, row, changes), "ghost", null, 32).Space(10), 2);
                rows.Put(Box(line, Card, 8, Line, 13).Space(0, 0, 6, 6));
            }
            shown += 30;
            if (matched.Length > shown) rows.Put(Btn("더 보기", More));
        }
        void Draw()
        {
            fields = flags.Where(p => p.Value.IsChecked == true).Aggregate(RestoreFields.None, (set, p) => set | p.Key);
            var needle = Times.Normal(search.Text.Trim());
            var visible = plan.Rows.Where(r => r.Includes(fields)).ToArray();
            selected.IntersectWith(visible.Select(r => r.Live.Key));
            matched = visible.Where(r => needle == "" || Times.Normal(r.Live.DisplayTitle + "\n" + r.Live.Code + "\n" + r.Live.Name).Contains(needle)).ToArray();
            shown = 0;
            rows.Children.Clear();
            if (matched.Length == 0) rows.Put(Txt(fields == 0 ? "복원 항목을 하나 이상 선택하세요." : "선택한 항목에서 다른 값이 없습니다.", 14, Soft).Space(0, 14));
            else More();
            Count();
            scroll.ScrollToTop();
        }
        foreach (var flag in flags.Values) flag.Click += (_, _) => Draw();
        search.TextChanged += (_, _) => Draw();
        all.Click += (_, _) => { selected.UnionWith(matched.Select(m => m.Live.Key)); Draw(); };
        none.Click += (_, _) => { selected.Clear(); Draw(); };
        Draw();
        if (!w.ShowForm()) return;
        if (owner is Sheet settings) settings.Close();
        Refresh(false);
        Toast("선택한 정보를 복원했습니다. 직전 상태는 백업 비교에서 열 수 있습니다.");
    }
    static void FieldDetails(Window owner, RecoveryRow row, FieldChange[] changes)
    {
        var w = new Sheet(owner, "복원 전후 상세 비교", 800);
        w.Body.Put(Head(row.Live.DisplayTitle, 17));
        var grid = w.Body.Put(GridOf("* *").Space(0, 14));
        void Side(int i, string title, Movie m)
        {
            var col = grid.Put(Col(Head(title, 15)), i).Space(i == 0 ? 0 : 9, 0, i == 0 ? 9 : 0);
            foreach (var c in changes)
            {
                col.Put(Txt(c.Title, 13, Green, true).Space(0, 13));
                if (c.Field == RestoreFields.Marks)
                {
                    if (m.Scenes.Length == 0) col.Put(Txt("없음", 13, Soft));
                    foreach (var mark in m.Scenes)
                        col.Put(Txt(mark.Range + "  " + mark.Name + "\n" + mark.Detail, 13, Soft, false, true).Space(0, 6));
                }
                else
                {
                    col.Put(Txt(i == 0 ? c.Before : c.After, 13, Soft, false, true).Space(0, 5));
                    if (c.Field == RestoreFields.Tags && m.HiddenGenres.Length > 0)
                        col.Put(Txt("숨김  " + string.Join(", ", m.HiddenGenres), 12, Dim, false, true));
                    if (c.Field == RestoreFields.Actors)
                        foreach (var alias in m.Aliases)
                            col.Put(Txt(alias.Key + "  ·  " + string.Join(", ", alias.Value), 12, Dim, false, true));
                    if (c.Field == RestoreFields.History)
                        foreach (var mark in m.Scenes.Where(s => s.Plays > 0))
                            col.Put(Txt($"{mark.Range}  {mark.Name}   ·   {mark.Plays:N0}회", 12, Dim, false, true));
                }
            }
        }
        Side(0, "현재 보관함", row.Live);
        Side(1, "백업 ZIP", row.Source);
        w.Option("닫기");
        w.ShowForm();
    }
}

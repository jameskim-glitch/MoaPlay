using System.Windows;
using System.Windows.Controls;
using static MoaPlay.Ui;

namespace MoaPlay;

public partial class Shell
{
    internal void ReportList()
    {
        if (HasPrompt || MaintenanceActive) return;
        var w = new Sheet(this, "자막 작업 기록", Math.Min(940, SystemParameters.WorkArea.Width - 36));
        var head = w.Body.Put(GridOf("* 152 183"));
        var totals = head.Put(Head("", 17));
        var filter = head.Put(Combo(["전체 기록", "검수 대기", "실패·중지", "완료", "검수 초안"]), 1);
        var search = Input("", 36);
        head.Put(search.Placeholder("영상 제목 찾기").Space(8), 2);
        var rows = Col();
        var scroll = w.Body.Put(Scroll(rows).Space(0, 12));
        scroll.MaxHeight = Math.Min(540, SystemParameters.WorkArea.Height - 290);
        var reports = Db.ReportListRows();
        CaptionReport? Full(CaptionReport entry) => Db.Local<CaptionReport>("reports", entry.MovieKey, entry.Id);
        void OpenEntry(CaptionReport entry, bool details)
        {
            if (Full(entry) is not { } current)
            { w.Warn("작업 기록이 변경되었습니다. 창을 다시 열어 주세요."); return; }
            if (details) Details(current);
            else Open(current.MovieKey, current.Track, current);
        }
        var drafts = Db.Recent<DraftIndex>("draft-index");
        int limit = 30;
        bool Matches(string title) => title.Contains(search.Text.Trim(), StringComparison.CurrentCultureIgnoreCase);
        Action? after = null;
        void Open(string key, string path, CaptionReport? record)
        {
            var movie = Db.FindMovie(key);
            if (movie == null || !File.Exists(path) || !CaptionRequest.HasSource(movie, path))
            { w.Warn("자막을 찾지 못했습니다. 해당 영상의 연결을 확인해 주세요."); return; }
            if (PlayerWindow?.HasPrompt == true || importing != null)
            { w.Warn("재생 창에 열려 있는 대화 상자나 스캔을 먼저 마쳐 주세요."); return; }
            after = () =>
            {
                OpenMovie(movie, true);
                if (PlayerWindow is { } viewer && viewer.Movie == movie) viewer.OpenReport(path, record, review: record == null || record.HasReview);
            };
            w.Finish();
        }
        void Retry(CaptionReport[] selection)
        {
            if (Jobs.Busy) { w.Warn("현재 자막 작업을 마친 후에 다시 시도하세요."); return; }
            if (Jobs.RetryHistory(selection.Select(Full).OfType<CaptionReport>()) == 0)
            { w.Warn("다시 시도할 항목이 없거나 영상이 변경됐습니다. 영상을 확인하세요."); return; }
            after = () => ShowCaptionQueue();
            w.Finish();
        }
        void Details(CaptionReport row)
        {
            var d = new Sheet(w, "자막 작업 결과", 676);
            d.Body.Put(Head(row.Title, 17));
            string rate = CaptionPace.Rate(row.Total, row.Seconds);
            d.Body.Put(Txt($"{row.Created.ToLocalTime():yyyy.MM.dd HH:mm}   ·   {row.Label}   ·   {Times.Clock(row.Seconds)}   {rate}\n" +
                $"{row.Request.Options.Description}\n{string.Join(" → ", row.Models)}\n" +
                $"전체 {row.Total:N0}줄    재인식 {row.Repairs.Length:N0}    재번역 {row.Retried:N0}    자동 개선 {row.Replaced:N0}    미확인 {(row.Reviewed ? 0 : row.Waiting.Length):N0}",
                14, Soft, false, true).Space(0, 11)).LineHeight = 23;
            if (row.Detail.Length > 0) d.Body.Put(Txt(row.Detail, 14, Amber, false, true).Space(0, 10));
            List<string> info = [];
            foreach (var line in row.Reviewed ? [] : row.Waiting)
                info.Add($"{line.Index + 1:N0}번    {SubtitleChecks.Describe(line.Issue)}  {line.Note}");
            foreach (var change in row.Repairs)
                info.Add($"{change.Index + 1:N0}번    {change.Why}\n{(change.Previous == "" ? "자막 없음" : change.Previous)}  →  {change.Current}");
            foreach (var item in row.Candidates)
                info.Add($"{item.Index + 1:N0}번    {CaptionModels.Name(item.Model)}   ·   {item.Why}\n{item.Text}");
            if (info.Count != 0)
                d.Body.Put(new ListBox
                {
                    ItemsSource = info,
                    Background = Paint(Bg),
                    BorderThickness = new(0),
                    Foreground = Paint(Soft),
                    MaxHeight = 315,
                    ItemContainerStyle = (Style)Application.Current.FindResource("CaptionRow")
                }.Space(0, 14));
            d.Option("닫기");
            if (row.Track != "") d.Option(row.Track == row.First && row.Request.Primary != null ? "최초 번역 열기" : "자막 열기", d.Finish, true);
            if (d.ShowForm()) Open(row.MovieKey, row.Track, row);
        }
        void Draw()
        {
            rows.Children.Clear();
            totals.Text = $"기록 {reports.Count:N0}    검수 대기 {reports.Count(r => r.HasReview):N0}    초안 {drafts.Count:N0}";
            var recent = reports.Where(r => Matches(r.Title) && (filter.SelectedIndex switch
            {
                1 => r.HasReview,
                2 => r.State is CaptionState.Failed or CaptionState.Stopped,
                3 => r.Label is "완료" or "검수 완료",
                4 => false,
                _ => true
            })).ToList();
            int count = recent.Count;
            if (filter.SelectedIndex == 4)
            {
                var all = drafts.Where(t => Db.FindMovie(t.Movie) is { } m && Matches(m.DisplayTitle)).ToArray();
                count = all.Length;
                foreach (var draft in all.Take(limit))
                {
                    var film = Db.FindMovie(draft.Movie)!;
                    var item = GridOf("* a a");
                    var labels = item.Put(Col().Space(0, 0, 8));
                    labels.Put(Txt(film.DisplayTitle, 15, White, true).Hint(film.DisplayTitle));
                    labels.Put(Txt($"{draft.Updated.ToLocalTime():MM.dd HH:mm}    마지막 {draft.Line + 1:N0}번    확인 {draft.Confirmed:N0} / {draft.Total:N0}줄    변경 {draft.Changed:N0}줄",
                        13, Soft).Space(0, 5));
                    item.Put(Btn("이어서 검수", () => Open(draft.Movie, draft.Current, null), "active", null, 34), 1);
                    item.Put(IconBtn("trash", "초안 폐기", () =>
                    {
                        if (PlayerWindow?.HasPrompt == true) { w.Warn("열어 둔 검수를 먼저 닫아 주세요."); return; }
                        if (!Sheet.Confirm(w, "초안 폐기", "이 초안과 후보를 삭제합니다. 자막 파일은 남습니다.", "폐기", true)) return;
                        Db.RemoveReview(draft.Movie, ReviewIdentity.Track(draft.Current));
                        drafts.Remove(draft);
                        Draw();
                    }, 34, Rose).Space(6), 2);
                    rows.Put(Box(item, Card, 9, Line, 13).Space(0, 0, 7, 7));
                }
            }
            DateTime last = default;
            foreach (var entry in recent.Take(limit))
            {
                var date = entry.Created.ToLocalTime();
                if (date.Date != last)
                {
                    rows.Put(Txt(date.ToString("yyyy년 M월 d일"), 13, Dim, true).Space(2, 9, 0, 7));
                    last = date.Date;
                }
                var item = GridOf("* a a a a");
                var info = item.Put(Col().Space(0, 0, 8));
                info.Put(Txt(entry.Title, 15, White, true).Hint(entry.Title));
                info.Put(Txt($"{date:HH:mm}   ·   {Times.Clock(entry.Seconds)}   ·   전체 {entry.Total:N0}줄   ·   재번역 {entry.Retried:N0}   ·   개선 {entry.Replaced:N0}",
                    12.5, Soft, false, true).Space(0, 5)).Hint(string.Join(" → ", entry.Models));
                if (entry.State is CaptionState.Failed or CaptionState.Stopped)
                {
                    info.Put(Txt(entry.Detail, 12.5, Amber, false, true).Space(0, 6));
                    item.Put(Btn("다시 시도", () => Retry([entry]), "active", null, 33), 1);
                }
                else if (entry.Track != "")
                {
                    item.Put(Btn(entry.HasReview ? entry.Waiting.Length > 0 ? $"미확인 {entry.Waiting.Length:N0}줄" : "검수 열기" : entry.Label,
                        () => OpenEntry(entry, false), "active", null, 33), 1);
                    if (entry.HasReview) item.Put(Btn("검수 완료", () =>
                    {
                        if (Full(entry) is not { } full) { w.Warn("기록이 바뀌었습니다. 다시 열어 주세요."); return; }
                        Db.UpdateWorkspace(tx =>
                        {
                            Db.SaveReport(full with { Reviewed = true }, tx);
                            if (full.Id.StartsWith("mark-"))
                                Db.DeleteLocal("review-pins", full.MovieKey, ReviewIdentity.Track(full.Track), tx);
                        });
                        Jobs.ReviewUpdated(full.MovieKey);
                    }, "", null, 33).Space(6), 2);
                }
                else item.Put(Txt(entry.Label, 13, Dim), 1);
                item.Put(Btn("상세", () => OpenEntry(entry, true), "chip", null, 33).Space(6), 3);
                item.Put(IconBtn("trash", "이 작업 기록 삭제", () =>
                {
                    if (!Sheet.Confirm(w, "작업 기록 삭제", "선택한 기록만 지웁니다. 영상, 자막, 초안은 남습니다.", "삭제", true)) return;
                    Db.DeleteLocal("reports", entry.MovieKey, entry.Id);
                    if (entry.Id.StartsWith("mark-")) Db.DeleteLocal("review-pins", entry.MovieKey, ReviewIdentity.Track(entry.Track));
                    reports.Remove(entry);
                    Draw();
                }, 33, Rose).Space(5), 4);
                rows.Put(Box(item, Card, 10, Line, 13).Space(0, 0, 7, 6));
            }
            if (count == 0) rows.Put(Txt("여기에 표시할 항목이 없습니다.", 14, Soft).Space(0, 18, 0, 18));
            if (count > limit) rows.Put(Btn("더 보기", () => { limit += 30; Draw(); }));
        }
        filter.SelectionChanged += (_, _) => { limit = 30; scroll.ScrollToTop(); Draw(); };
        search.TextChanged += (_, _) => { limit = 30; scroll.ScrollToTop(); Draw(); };
        w.Option("기록 전체 삭제", () =>
        {
            if (!Sheet.Confirm(w, "자막 작업 기록 전체 삭제", "작업 기록과 직접 표시한 대사를 지웁니다. 진행 중인 작업과 자막, 초안은 남습니다.", "전체 삭제", true)) return;
            Db.UpdateWorkspace(tx =>
            {
                Db.DeleteLocal("reports", tx: tx);
                Db.DeleteLocal("review-pins", tx: tx);
            });
            reports.Clear();
            Draw();
        });
        w.Option("실패만 다시 시도", () => Retry(reports.Where(r => r.State == CaptionState.Failed && Matches(r.Title)).ToArray()), false, "active");
        w.Option("닫기");
        void Reload()
        {
            if (!w.IsVisible) return;
            reports = Db.ReportListRows();
            drafts = Db.Recent<DraftIndex>("draft-index");
            Draw();
        }
        Draw();
        Jobs.HistoryChanged += Reload;
        bool accepted;
        try { accepted = w.ShowForm(); }
        finally { Jobs.HistoryChanged -= Reload; }
        if (accepted) after?.Invoke();
    }
}

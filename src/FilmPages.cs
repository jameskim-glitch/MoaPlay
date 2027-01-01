using System.Windows;
using System.Windows.Controls;
using static MoaPlay.Ui;

namespace MoaPlay;

internal sealed partial class FilmWindow
{
    void WarningText(string message)
    {
        notice.Text = message;
        notice.ShowIf(message != "");
    }
    internal async Task Load(bool force)
    {
        if (closed)
            return;
        if (request != null)
        {
            request.Cancel();
            refresh.IsEnabled = false;
            return;
        }
        using var job = request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        WarningText("");
        info.Text = "FANZA 출연작과 보관함을 대조하고 있습니다…";
        refresh.Content = "조회 중지";
        refresh.Hint("현재 출연작 조회 중지");
        refresh.IsEnabled = true;
        bar.ShowIf(true);
        bar.IsIndeterminate = true;
        Apply(false);
        try
        {
            FilmOwnership[]? index = null;
            int lastSize = -1;
            async Task Offer(FilmSnapshot value)
            {
                if (closed)
                    return;
                snapshot = value;
                Progress();
                if (value.Loading && index != null && lastSize >= 0 &&
                    (value.Rows.Length == lastSize || lastSize >= 192 && Math.Abs(value.Rows.Length - lastSize) < 384))
                    return;
                lastSize = value.Rows.Length;
                if (index == null || changed)
                {
                    changed = false;
                    var items = FilmOwnership.Capture(db);
                    index = await Task.Run(() => FilmOwnership.Index(items, lifetime.Token), lifetime.Token);
                }
                if (closed)
                    return;
                if (value.Rows.Length == 0 && (value.Loading || value.Notice != "") && Films.Length > 0)
                    return;
                var terms = db.Settings.GenreNames;
                var words = db.Words;
                var existing = new Dictionary<string, FilmText>(local);
                var next = await Task.Run(() => FilmRoster.Join(value, index, cache, words, terms, existing, lifetime.Token), lifetime.Token);
                if (closed)
                    return;
                foreach (var row in next)
                    if (local.TryGetValue(row.Key, out var update))
                        row.Fill(update);
                Films = next;
                Apply(false);
            }
            var result = await new FilmLookup(source, cache, db.ObserveShelf).Load(actor.FilmIds, force, Offer, job.Token);
            if (!closed)
            {
                home.WatchBadge();
                await Offer(result);
                if (!closed)
                    WarningText(result.Notice);
            }
        }
        catch (OperationCanceledException) when (closed || job.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Paths.Log("filmography", ex);
            if (!closed)
            {
                WarningText(ex is LookupProblem ? ex.Message : "출연작을 불러오지 못했습니다. 새로고침해 주세요.");
                info.Text = "출연작 조회를 마치지 못했습니다.";
            }
        }
        finally
        {
            request = null;
            if (!closed)
            {
                bar.ShowIf(false);
                refresh.IsEnabled = true;
                refresh.Content = Row(Ui.Icon("refresh", 16, Soft).Space(0, 0, 7), Txt("새로고침", 13.5, White, true));
                refresh.Hint("FANZA에서 출연작 다시 받기   F5");
                Footer();
                if (changed)
                    LibraryChanged("");
                else if (Films.Length == 0)
                    Apply(false);
            }
        }
    }
    void Progress()
    {
        var value = snapshot;
        if (value.Loading)
        {
            bar.IsIndeterminate = value.Expected <= 0;
            if (value.Expected > 0)
                bar.Value = Math.Clamp((double)value.Position / value.Expected, 0, 1);
            info.Text = "FANZA에서 출연작 조회 중" +
                (value.Expected > 0 ? $"    {value.Position:N0} / {value.Expected:N0}편" : "…") +
                (value.Sources > 1 ? $"    ·    배우 번호 {value.Sources:N0}개" : "");
            return;
        }
        string date = value.Oldest == default ? "" : value.Oldest.ToLocalTime().ToString("yyyy.MM.dd HH:mm");
        var main = date == "" ? "저장한 목록 없음" : (value.Downloaded > 0 ? "목록 갱신   " : "저장된 목록   ") + date;
        if (value.Stored < value.Sources && value.Rows.Length > 0)
            main = "일부만 확인" + (date == "" ? "" : "   ·   " + date);
        info.Text = main + "    ·    보관함에 등록된 품번 기준";
        info.Hint(info.Text + "\n상품 번호를 우선 대조합니다. 같은 작품의 분할 파일은 한 편으로 셉니다.");
    }
    async void LibraryChanged(string _)
    {
        if (closed)
            return;
        changed = true;
        if (Busy)
            return;
        try
        {
            changed = false;
            var items = FilmOwnership.Capture(db);
            var existing = new Dictionary<string, FilmText>(local);
            var terms = db.Settings.GenreNames;
            var words = db.Words;
            var basis = snapshot;
            var list = await Task.Run(() => FilmRoster.Join(basis, FilmOwnership.Index(items, lifetime.Token), cache, words, terms, existing, lifetime.Token), lifetime.Token);
            if (!closed && ReferenceEquals(basis, snapshot))
            {
                foreach (var row in list)
                    if (local.TryGetValue(row.Key, out var translated))
                        row.Fill(translated);
                Films = list;
                Apply(false);
            }
        }
        catch (OperationCanceledException) when (closed) { }
        catch (Exception e) { Paths.Log("film-rescan", e); if (!closed) WarningText("보관함이 바뀌었습니다. 출연작을 다시 열어 주세요."); }
    }

    internal void Select(FilmScope scope)
    {
        FilterBy = scope;
        Apply(true);
    }
    internal void Turn(int direction)
    {
        if (Page + direction < 0 || Page + direction >= Pages)
            return;
        Page += direction;
        Draw(true);
    }
    internal void JumpTo()
    {
        if (Pages < 2 || closed)
            return;
        var dialog = new Sheet(this, "페이지로 이동", 360);
        var box = Input((Page + 1).ToString());
        box.MaxLength = 7;
        dialog.Body.Put(Field($"페이지 번호   1 ~ {Pages:N0}", box));
        void Go()
        {
            if (!int.TryParse(box.Text.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out int number) || number < 1 || number > Pages)
            {
                dialog.Warn($"1에서 {Pages:N0} 사이의 페이지를 입력하세요.");
                return;
            }
            Turn(number - 1 - Page);
            dialog.Close();
        }
        dialog.Option("취소");
        dialog.Option("이동", Go, true);
        box.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { e.Handled = true; Go(); } };
        dialog.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        dialog.ShowForm();
    }
    void Fit()
    {
        if (closed)
            return;
        int count = Math.Clamp((int)((ActualWidth - 43) / 240), 2, 7);
        if (count != columns)
        {
            var first = Page * CountPerPage;
            columns = count;
            Page = first / CountPerPage;
            Draw(false);
        }
        FitPosters();
    }
    void Apply(bool reset)
    {
        if (!ready || closed)
            return;
        if (reset)
            Page = 0;
        if (FilterBy == FilmScope.Check && !Films.Any(f => f.Scope == FilmScope.Check))
            FilterBy = FilmScope.All;
        foreach (var (key, button) in Tabs)
        {
            string label = key switch
            {
                FilmScope.Missing => "미보유",
                FilmScope.Owned => "보유 중",
                FilmScope.Check => "확인 필요",
                _ => "전체"
            };
            int count = key == FilmScope.All ? Films.Length : Films.Count(f => f.Scope == key);
            button.ShowIf(key != FilmScope.Check || count > 0);
            button.Content = $"{label}  {count:N0}";
            button.Background = Paint(FilterBy == key ? Deep : "Transparent");
            button.Foreground = Paint(FilterBy == key ? Green : Soft);
        }
        Results = FilmRoster.Filter(Films, FilterBy, (FilmOrder)Sorter.SelectedIndex, Search.Text);
        Page = Math.Clamp(Page, 0, Pages - 1);
        Draw(reset);
    }
    void Footer()
    {
        if (!Translating)
        {
            var start = Page * CountPerPage;
            footer.Text = Results.Length > 0 ? $"{start + 1:N0}–{start + Shown.Length:N0}  /  {Results.Length:N0}편" : Busy ? "목록 불러오는 중" : "표시할 작품 없음";
            translate.IsEnabled = Shown.Any(r => r.NeedTitle);
            translate.Content = "이 페이지 번역";
        }
        current.Text = $"{Page + 1:N0}   /   {Pages:N0}";
        jump.IsEnabled = Pages > 1;
        previous.IsEnabled = Page > 0;
        next.IsEnabled = Page + 1 < Pages;
    }
}


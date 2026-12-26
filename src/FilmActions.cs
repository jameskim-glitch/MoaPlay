using System.Windows;
using System.Windows.Controls;
using static MoaPlay.Ui;

namespace MoaPlay;

internal sealed partial class FilmWindow
{
    async Task Remember(FilmRow row, FilmText text, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (closed || !text.Valid())
            return;
        var fresh = Films.FirstOrDefault(r => r.Key == row.Key);
        if (local.TryGetValue(row.Key, out var recent))
            row.Fill(recent);
        row.Fill(text);
        if (fresh != null && fresh != row)
            fresh.Fill(row.Text);
        var merged = local[row.Key] = row.Text;
        await Task.Run(() => cache.SaveText(row.Key, merged, ct), ct);
    }

    internal async Task TranslatePage()
    {
        if (language != null)
        {
            language.Cancel();
            return;
        }
        var needed = Shown.Where(r => r.NeedTitle).ToArray();
        if (closed || needed.Length == 0)
            return;
        using var job = language = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        translate.Content = "번역 중지";
        translate.IsEnabled = true;
        footer.Text = "제목 번역을 준비하고 있습니다…";
        int translated = 0;
        try
        {
            var items = needed.Select(row => row.Work with { PlotJa = "", PlotKo = "", Genres = [] }).ToArray();
            var data = await Localize.Batch(items, db.Settings.Cpu, p =>
            {
                if (!closed && language == job)
                    footer.Text = $"제목 {items.Length:N0}개 번역 중    {p}%";
            }, job.Token, wording: db.Words);
            job.Token.ThrowIfCancellationRequested();
            for (int i = 0; i < data.Length; i++)
            {
                if (data[i].TitleKo == "")
                    continue;
                await Remember(needed[i], new(data[i].TitleKo, "", null), job.Token);
                translated++;
            }
            if (translated != needed.Length && !closed)
                WarningText("번역을 확인할 수 없는 제목은 원문으로 표시합니다.");
        }
        catch (OperationCanceledException) when (job.IsCancellationRequested) { }
        catch (Exception ex) { Paths.Log("film-titles", ex); if (!closed) WarningText("제목을 번역할 수 없습니다. 번역 엔진을 확인하세요."); }
        finally
        {
            language = null;
            if (!closed)
                Apply(false);
        }
    }

    // The shell owns playback. Resolve the original key and path at the last moment, including
    // after the user spent time selecting one of several split files in a child sheet.
    bool Choose(FilmRow row, FilmMatch match, Sheet? dialog)
    {
        if (!canPlay || closed || !row.Files.Contains(match))
            return false;
        var current = db.FindMovie(match.Movie.Key);
        var live = Films.FirstOrDefault(r => r.Entry.Id == row.Entry.Id);
        bool stillMatched = current != null && current.FilePath == match.Movie.FilePath &&
            live?.Files.Any(v => v.Movie.Key == current.Key) == true &&
            FilmOwnership.Index([current], CancellationToken.None).SingleOrDefault()?.Ids.Contains(row.Entry.Id) == true;
        if (!stillMatched)
        {
            string reason = "보관함의 상품 번호나 파일이 변경됐습니다. 목록을 새로고침해 주세요.";
            if (dialog == null)
                WarningText(reason);
            else
                dialog.Warn(reason);
            return false;
        }
        Chosen = current;
        return true;
    }
    void PlayOrChoose(FilmRow row)
    {
        if (!canPlay || !row.Owned)
            return;
        if (row.Files.Length == 1 && !row.Offline)
        {
            if (Choose(row, row.Files[0], null))
                Close();
            return;
        }
        ShowFilm(row, true);
    }
    void ShowFilm(FilmRow item, bool chooseOnly = false)
    {
        var dialog = Detail(item, chooseOnly);
        dialog.ShowDialog();
        if (Chosen != null && !closed)
            Close();
        else if (!closed && local.ContainsKey(item.Key))
            Apply(false);
    }
    void FilesPanel(Sheet sheet, FilmRow row, bool only)
    {
        if (!row.Owned)
        {
            var message = row.Ambiguous ? "품번이 일치하는 상품이 여러 개입니다. 보관함의 ⓘ에서 정확한 FANZA 상품 링크로 작품을 연결해 주세요." :
                "보관함에서 이 작품의 상품 번호나 품번을 찾지 못했습니다.";
            sheet.Body.Put(Txt(message, 13, row.Ambiguous ? Amber : Soft, false, true).Space(0, 14));
            return;
        }
        var head = sheet.Body.Put(GridOf("* a").Space(0, only ? 6 : 17, 0, 4));
        head.Put(Txt($"보유 파일  {row.Files.Length:N0}개", 15.5, White, true));
        head.Put(Txt("재생할 파일을 선택하세요", 12.5, Soft), 1).ShowIf(canPlay);
        foreach (var member in row.Files)
        {
            var m = member.Movie;
            string proof = member.Linked ? "상품 번호 일치" : "품번 일치";
            string label = m.Unavailable ? "경로 확인" : m.InProgress ? "이어보기" : "재생";
            var body = GridOf("33 * a");
            body.Put(Ui.Icon(m.Unavailable ? "alert" : canPlay ? "play" : "library", 17, m.Unavailable ? Amber : Green).At(HorizontalAlignment.Left));
            string filename = Path.GetFileName(m.FilePath);
            var detail = body.Put(Col().Space(0, 0, 10), 1);
            detail.Put(Txt(filename, 14, White, true).Hint(m.FilePath));
            var props = new[] { proof, m.Quality, m.Duration > 0 ? m.LengthLabel : "", m.Size > 0 ? Times.Bytes(m.Size) : "", m.InProgress ? Times.Clock(m.Resume) + "부터" : "" };
            detail.Put(Txt(string.Join("   ·   ", props.Where(s => s != "")), 12.5, Soft).Space(0, 4));
            body.Put(Txt(canPlay ? label : "보유 중", 13, m.Unavailable ? Amber : Green, true), 2);
            if (canPlay)
            {
                var open = sheet.Body.Put(Btn(body, () => { if (Choose(row, member, sheet)) sheet.Close(); }, "", null, 62).Space(0, 7));
                open.Tag = member;
                open.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                open.Hint(filename + "   ·   " + label + "\n" + m.FilePath);
            }
            else
                sheet.Body.Put(Box(body, Surface, 8, null, 10).Space(0, 7));
        }
    }
}


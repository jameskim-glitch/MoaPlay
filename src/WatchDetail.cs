using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using static MoaPlay.Ui;

namespace MoaPlay;

public partial class Shell
{
    static void WatchDetail(Window owner, WatchView view, FilmRow row, Action<Movie> open)
    {
        var w = new Sheet(owner, "작품 정보", 673);
        var line = w.Body.Put(GridOf("* a"));
        line.Put(Txt(row.Code, 16, Green, true));
        line.Put(FilmWindow.Marker(row), 1);
        w.Body.Put(Txt(row.Title, 19, White, true, true).Space(0, 11));
        w.Body.Put(Txt(string.Join("   ·   ", new[] { row.Entry.Date.Replace('-', '.'), view.Cast(row), row.Entry.Studio }
            .Where(s => s != "")), 13, Soft, false, true).Space(0, 10));
        if (row.Plot != "") w.Body.Put(Txt(row.Plot, 14, Soft, false, true).Space(0, 14)).LineHeight = 21;
        Movie? selected = null;
        if (row.Ambiguous && !row.Owned)
            w.Body.Put(Txt("보관함의 품번에 여러 상품이 일치합니다. 영상의 작품 정보를 확인하세요.", 13, Amber, false, true).Space(0, 12));
        foreach (var f in row.Files)
        {
            var movie = f.Movie;
            var bar = w.Body.Put(GridOf("* a").Space(0, 13));
            var details = bar.Put(Col().Space(0, 0, 9));
            details.Put(Txt(movie.DisplayTitle, 14, White, true));
            details.Put(Txt(movie.Quality + "   ·   " + movie.LastPath, 12.5, Dim).Hint(movie.LastPath).Space(0, 4));
            var play = bar.Put(Btn(movie.Unavailable ? "경로 확인" : "재생", () => { selected = movie; w.Finish(); }, "active", null, 32), 1);
            play.IsEnabled = !movie.Unavailable;
        }
        w.Option("품번 복사", () =>
        {
            try { Clipboard.SetText(row.Code); }
            catch { w.Warn("클립보드로 복사하지 못했습니다."); }
        }, false, "ghost");
        w.Option("FANZA에서 보기  ↗", () =>
        {
            if (!ProductIds.ValidId(row.Entry.Id)) return;
            try { Process.Start(new ProcessStartInfo(row.Entry.Link) { UseShellExecute = true }); }
            catch { w.Warn("기본 브라우저에서 상품 페이지를 열 수 없습니다."); }
        });
        w.Option("닫기", null, true);
        w.ShowForm();
        if (selected != null) open(selected);
    }
}

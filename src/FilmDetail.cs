using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using static MoaPlay.Ui;

namespace MoaPlay;

internal sealed partial class FilmWindow
{
    internal Sheet Detail(FilmRow row, bool chooseOnly = false)
    {
        var film = row.Entry;
        var s = new Sheet(this, chooseOnly ? "재생할 파일 선택" : "FANZA 작품 정보", Math.Min(chooseOnly ? 647 : 803, SystemParameters.WorkArea.Width - 44));
        if (chooseOnly)
        {
            s.Body.Put(Txt(row.Code, 14, Green, true));
            s.Body.Put(Txt(row.Title, 18, White, true, true).Space(0, 6, 0, 12));
            FilesPanel(s, row, true);
            s.Option("닫기");
            return s;
        }
        var life = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        CancellationTokenSource? job = null;
        bool done = false, jp = false;
        var grid = s.Body.Put(GridOf("302 *").Space(0, 4));
        var frame = GridOf();
        frame.Height = 189;
        frame.Put(Ui.Icon("library", 31, Dim).At(HorizontalAlignment.Center));
        var art = frame.Put(new Image { Stretch = Stretch.Uniform });
        RenderOptions.SetBitmapScalingMode(art, BitmapScalingMode.HighQuality);
        var expand = grid.Put(Btn(frame, () =>
        {
            if (art.Source == null)
                return;
            var large = new Sheet(s, row.Code + "   ·   표지", Math.Min(1000, SystemParameters.WorkArea.Width - 56));
            large.Body.Put(new Image { Source = art.Source, MaxHeight = Math.Max(190, SystemParameters.WorkArea.Height - 285), Stretch = Stretch.Uniform });
            large.Option("닫기");
            large.ShowForm();
        }, "", null, 199).At(HorizontalAlignment.Stretch, VerticalAlignment.Top));
        expand.Background = Paint("#10151C");
        expand.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        expand.Padding = new(4);
        expand.Hint("표지 크게 보기");
        frame.Put(Box(Ui.Icon("full", 15, White), "#C6131820", 6, null, 6).At(HorizontalAlignment.Right, VerticalAlignment.Bottom).Space(0, 0, 5, 5)).IsHitTestVisible = false;
        var right = grid.Put(Col().Space(21).At(HorizontalAlignment.Stretch, VerticalAlignment.Top), 1);
        var cap = right.Put(GridOf("* a"));
        cap.Put(Txt(row.Code, 16, Green, true).Hint("FANZA  " + film.Id));
        cap.Put(Marker(row), 1);
        var title = right.Put(Txt("", 18.5, White, true, true).Space(0, 11));
        title.LineHeight = 26;
        void LineOf(string label, string text)
        {
            if (text == "")
                return;
            var line = right.Put(GridOf("72 *").Space(0, 7));
            line.Put(Txt(label, 13, Dim, true).At(HorizontalAlignment.Left, VerticalAlignment.Top));
            line.Put(Txt(text, 13.5, Soft, false, true), 1);
        }
        right.Put(Rule().Space(0, 11, 0, 3));
        LineOf("공개일", film.Date.Replace('-', '.'));
        LineOf("제작사", film.Studio);
        LineOf("출연", string.Join("  ·  ", actor.Members.Where(m => row.Actors.Contains(m.Id != "" ? m.Id : m.Edit.BrowseId))
            .Select(m => m.Name).Distinct()));
        LineOf("상품 번호", film.Id);
        var genres = s.Body.Put(new WrapPanel().Space(0, 12));
        var heading = s.Body.Put(GridOf("* a a").Space(0, 12));
        heading.Put(Txt("작품 소개", 15, White, true));
        var wish = heading.Put(Btn(db.Wished(film.Id) ? "찜 해제" : "찜하기", null, "active", null, 29).Space(0, 0, 7), 1);
        wish.Click += (_, _) =>
        {
            try
            {
                db.Wish(film, !db.Wished(film.Id));
                wish.Content = db.Wished(film.Id) ? "찜 해제" : "찜하기";
                Draw(false);
            }
            catch (Exception ex) { s.Warn(ex.Message); }
        };
        var raw = heading.Put(Btn("일본어 원문", null, "active", null, 29), 2);
        raw.FontSize = 12.5;
        raw.Padding = new(10, 2, 10, 2);
        var plot = s.Body.Put(Txt("", 14, Soft, false, true).Space(0, 8));
        plot.LineHeight = 22;
        var state = s.Body.Put(Txt("", 12.5, Green, false, true).Space(0, 9));
        state.ShowIf(false);
        FilesPanel(s, row, false);
        var copy = s.Option("품번 복사", () => { Copy(row.Code); state.Text = "품번을 복사했습니다."; state.ShowIf(true); }, false, "ghost");
        copy.Hint(row.Code);
        var work = s.Commands.Put(Btn("한국어 번역", null, "", null, 38).Space(8));
        var visit = s.Option("FANZA에서 보기  ↗", () =>
        {
            if (!ProductIds.ValidId(film.Id))
                return;
            try
            {
                Process.Start(new ProcessStartInfo(film.Link) { UseShellExecute = true });
            }
            catch { s.Warn("기본 브라우저에서 상품 페이지를 열 수 없습니다."); }
        });
        visit.Hint("기본 브라우저로 FANZA 상품 페이지 열기");
        s.Option("닫기", null, true);
        void Render()
        {
            if (done)
                return;
            title.Text = jp ? film.Original : row.Title;
            string body = jp ? film.Synopsis : row.Plot;
            plot.Text = body == "" ? "등록된 소개가 없습니다." : body;
            raw.Content = jp ? "기본 표시" : "일본어 원문";
            raw.ShowIf(row.Title != film.Original || row.Plot != film.Synopsis);
            genres.Children.Clear();
            foreach (var g in row.Work.Genres.DistinctBy(row.Tag))
            {
                var label = jp ? g.Original : row.Tag(g);
                var badge = Badge(label, Green, Deep).Space(0, 0, 6, 5);
                badge.MaxWidth = 300;
                genres.Put(badge.Hint(g.Original));
            }
            genres.ShowIf(genres.Children.Count > 0);
            work.Content = job != null ? "작업 중지" : "한국어 번역";
            work.ShowIf(job != null || row.Work.NeedsTranslation || row.Work.Genres.Any(g => g.Waiting(db.Settings.GenreNames)));
        }
        async Task Fill(bool translate, bool lookUp)
        {
            if (job != null)
            {
                job.Cancel();
                return;
            }
            if (done)
                return;
            using var task = job = CancellationTokenSource.CreateLinkedTokenSource(life.Token);
            Render();
            s.Warn("");
            string problem = "";
            state.ShowIf(true);
            void Status(string text)
            {
                if (!done && job == task)
                    state.Text = text;
            }
            try
            {
                if (lookUp && !row.WithGenres && db.Settings.GenreTags)
                {
                    Status("FANZA 장르를 확인하고 있습니다…");
                    try
                    {
                        var result = await source.FetchGenreSet([film.Id], task.Token);
                        task.Token.ThrowIfCancellationRequested();
                        if (result.TryGetValue(film.Id, out var values))
                        {
                            await Remember(row, new("", "", values), task.Token);
                            Render();
                        }
                    }
                    catch (LookupProblem e) { problem = e.Message; }
                }
                if (translate && (row.Work.NeedsTranslation || row.Work.Genres.Any(g => g.Waiting(db.Settings.GenreNames))))
                {
                    Status("이 PC에서 한국어로 번역하고 있습니다…");
                    var translated = await Localize.Batch([row.Work], db.Settings.Cpu, p => Status($"이 PC에서 한국어로 번역 중    {p}%"),
                        task.Token, corrections: db.Settings.GenreNames, wording: db.Words);
                    task.Token.ThrowIfCancellationRequested();
                    var updated = translated[0];
                    await Remember(row, new(updated.TitleKo, updated.PlotKo, row.WithGenres ? updated.Genres : null), task.Token);
                    if (row.Work.NeedsTranslation)
                        problem = "번역을 확인하지 못한 부분은 원문으로 표시합니다.";
                }
            }
            catch (OperationCanceledException) when (task.IsCancellationRequested) { }
            catch (Exception e) { Paths.Log("film-detail", e); problem = "작품 정보를 보완하지 못했습니다. 현재 내용은 유지됩니다."; }
            finally
            {
                job = null;
                if (!done)
                {
                    Render();
                    state.ShowIf(false);
                    s.Warn(problem);
                }
            }
        }
        raw.Click += (_, _) => { jp = !jp; Render(); };
        work.Click += (_, _) => _ = Fill(true, false);
        s.Loaded += (_, _) => { _ = Picture(row, art, life.Token); _ = Fill(db.Settings.LocalizeCatalog, true); };
        s.Closed += (_, _) => { done = true; life.Cancel(); life.Dispose(); };
        Render();
        return s;
    }
}


using System.Windows;
using System.Windows.Controls;
using static MoaPlay.Ui;

namespace MoaPlay;

public partial class Shell
{
    internal void OpenGroup(TitleGroup set)
    {
        bool saved = Pref.TitleGroups.Any(x => x.Id == set.Id);
        var list = set.Resolve(Db).ToList();
        if (list.Count < 2) { Toast("묶음에 넣을 영상을 다시 확인하세요."); return; }
        var w = new Sheet(this, "작품 묶음 · 버전과 순서", 816);
        var form = w.Body.Put(GridOf("* a a"));
        var name = form.Put(Input(set.Name).Space(0, 0, 10));
        name.MaxLength = 160;
        var mode = form.Put(Combo(["화질별 버전", "분할 영상"], set.Parts ? 1 : 0, 154), 1);
        var add = form.Put(ActionBtn("plus", "파일 추가", null, "active", 36).Space(8), 2);
        var status = w.Body.Put(Txt("", 13.5, Green, true, true).Space(0, 12));
        var help = w.Body.Put(Txt("", 12.5, Soft, false, true).Space(0, 6));
        var body = Col();
        var scroll = w.Body.Put(Scroll(body).Space(0, 14));
        scroll.MaxHeight = Math.Clamp(w.MaxHeight - 350, 195, 438);
        using var lifetime = new CancellationTokenSource();
        var token = lifetime.Token;
        bool reading = false;
        var attempted = new HashSet<(string Key, long Stamp)>();
        string primary = set.Primary;
        TitleGroup Read() => set with
        {
            Name = name.Text.Trim(), Keys = list.Select(m => m.Key).ToArray(),
            Primary = primary, Parts = mode.SelectedIndex == 1
        };
        Action? after = null;
        void Finish(Action play) { after = play; w.Finish(); }
        if (saved) w.Option("묶음 해제", () =>
        {
            if (!Sheet.Confirm(w, "작품 묶음 해제", "파일별로 다시 표시합니다. 원본 영상, 자막과 재생 기록은 유지됩니다.", "해제")) return;
            Db.SaveGroups([], set.Id);
            w.Finish();
        }, false, "ghost");
        w.Option("닫기");
        var resume = w.Option("이어서 재생", () =>
        {
            var current = Read();
            Finish(() => PlayParts(current));
        }, false, "active");
        w.Option("묶음 저장", () =>
        {
            try
            {
                if (Pref.TitleGroups.FirstOrDefault(x => x.Id == set.Id) is { } latest && latest != set)
                    throw new InvalidOperationException("묶음이 변경되었습니다. 다시 열어 주세요.");
                Db.SaveGroups([Read()]);
                w.Finish();
            }
            catch (Exception ex) { w.Warn(ex.Message); }
        }, true);
        void Draw()
        {
            body.Children.Clear();
            var group = Read();
            var position = PartPosition.Of([..list]);
            string total = position.Total > 0 ? Times.Clock(position.Total) : reading ? "길이 확인 중" : "전체 길이 미확인";
            status.Text = group.Parts ? $"총 {list.Count}부    ·    {Times.Clock(position.Elapsed)} / {total}    ·    {position.Part + 1}부 {Times.Clock(position.Offset)}부터" :
                $"버전 {list.Count}개    ·    대표 영상 {list.Find(m => m.Key == primary)?.Quality}";
            help.Text = group.Parts ? "위에서 아래로 이어집니다. 각 부의 재생 버튼은 해당 파일 처음부터 시작합니다." :
                "표지를 누르면 대표 영상이 재생됩니다. 원하는 화질의 재생 버튼으로 그 파일을 바로 열 수 있습니다.";
            resume.ShowIf(group.Parts);
            resume.Content = Pref.Resume && position.Elapsed > 0 ? "이어서 재생" : "전체 재생";
            foreach (var (movie, i) in list.Select((m, i) => (m, i)))
            {
                bool main = movie.Key == primary;
                var row = GridOf("a * a a a a");
                var meta = row.Put(Col().Space(0, 0, 10), 1);
                row.Put(Txt($"{i + 1:00}", 13.5, main ? Green : Dim, true).Space(0, 0, 12));
                meta.Put(Txt(Path.GetFileName(movie.LastPath), 14.5, White, true).Hint(movie.LastPath));
                string detail = $"{movie.Quality}    ·    {Times.Bytes(movie.Size)}    ·    {(movie.Duration > 0 ? movie.LengthLabel : "길이 미확인")}    ·    {(movie.Captioned ? "자막 있음" : "자막 없음")}";
                meta.Put(Txt(movie.Unavailable ? "연결 확인    ·    " + detail : detail, 12.5, movie.Unavailable ? Amber : Soft).Space(0, 5));
                meta.Put(Txt(Path.GetDirectoryName(movie.LastPath) ?? "", 12, Dim).Hint(movie.LastPath).Space(0, 3));
                if (group.Parts)
                {
                    void Shift(int dest) { (list[i], list[dest]) = (list[dest], list[i]); Draw(); }
                    var tools = row.Put(Row(), 2);
                    tools.Put(Btn("↑", () => Shift(i - 1), "chip", 29, 29)).IsEnabled = i > 0;
                    tools.Put(Btn("↓", () => Shift(i + 1), "chip", 29, 29).Space(3)).IsEnabled = i + 1 < list.Count;
                }
                row.Put(Btn(main ? "대표" : "대표 지정", () => { primary = movie.Key; Draw(); }, main ? "active" : "ghost", 78, 32)
                    .Space(5), 3).Padding = new(4, 2, 4, 2);
                var play = row.Put(IconBtn("play", group.Parts ? "여기부터 연속 재생" : "이 버전 재생", () =>
                {
                    var selected = Read();
                    if (selected.Parts) Finish(() => PlayParts(selected, i, 0));
                    else Finish(() => OpenMovie(movie));
                }, 34, Green), 4);
                play.IsEnabled = !movie.Unavailable;
                row.Put(IconBtn("x", "묶음에서만 제외", () =>
                {
                    list.RemoveAt(i);
                    if (main) primary = list[0].Key;
                    Draw();
                }, 29), 5).IsEnabled = list.Count > 2;
                body.Put(Box(row, main ? "#192A2B" : Card, 8, Line, 12).Space(0, 0, 8, 7));
            }
        }
        add.Click += (_, _) =>
        {
            var have = list.Select(m => m.Key).ToHashSet();
            var items = Db.Items.Where(m => !have.Contains(m.Key) && (Db.GroupFor(m.Key) is not { } g || g.Id == set.Id));
            if (PickRows(w, false, items.Select(m => new ShelfItem(m.Key)), true, "묶음에 추가") is not { } selected) return;
            if (selected.Length + list.Count > 500) { w.Warn("한 묶음에 500개까지 담을 수 있습니다."); return; }
            list.AddRange(selected.Select(x => Db.FindMovie(x.Key)).OfType<Movie>());
            Draw();
            _ = ReadMissing();
        };
        // Files hidden behind a single card may never have had a preview.
        // Probe only missing metadata, with one child process at a time.
        async Task ReadMissing()
        {
            if (reading || token.IsCancellationRequested) return;
            reading = true;
            Draw();
            try
            {
                while (!token.IsCancellationRequested && list.FirstOrDefault(x => !x.Unavailable &&
                    (x.Height <= 0 || x.Duration <= 0) && attempted.Add((x.Key, x.Stamp))) is { } movie)
                {
                    string path = movie.FilePath;
                    long stamp = movie.Stamp;
                    try
                    {
                        var data = await Media.Probe(path, token);
                        if (token.IsCancellationRequested || !list.Contains(movie) || Db.FindMovie(movie.Key) != movie ||
                            movie.FilePath != path || movie.Stamp != stamp || movie.Unavailable || data.Height <= 0 || data.Duration <= 0) continue;
                        var copy = movie.Copy();
                        copy.Duration = data.Duration;
                        copy.Width = data.Width;
                        copy.Height = data.Height;
                        Db.Save(copy);
                        movie.Duration = copy.Duration;
                        movie.Width = copy.Width;
                        movie.Height = copy.Height;
                    }
                    catch (Exception ex) when (!token.IsCancellationRequested) { Paths.Log("group-info", ex); }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) { if (!token.IsCancellationRequested) Paths.Log("group-probe", ex); }
            finally
            {
                reading = false;
                if (!token.IsCancellationRequested) Draw();
            }
        }
        w.Closed += (_, _) => lifetime.Cancel();
        w.Loaded += (_, _) => _ = ReadMissing();
        mode.SelectionChanged += (_, _) => Draw();
        Draw();
        w.ShowForm();
        Refresh(false);
        after?.Invoke();
    }
}

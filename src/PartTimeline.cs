using System.Windows;
using System.Windows.Controls;
using static MoaPlay.Ui;

namespace MoaPlay;

internal sealed record FileSpan(Movie Movie, int Number, double Offset, double Duration)
{
    internal double Local(double global) => Math.Clamp(global - Offset, 0, Duration);
    internal SceneMark Shift(SceneMark mark) => mark with { Start = mark.Start + Offset, End = mark.End + Offset };
}
internal sealed record PlayerTransfer(SeekTrail Trail, bool Paused);

public partial class Viewer
{
    internal FileSpan[]? PartsMap { get; private set; }
    internal double SpanDuration => PartsMap is { Length: > 1 } spans ? spans[^1].Offset + spans[^1].Duration : Movie.Duration;
    internal double SpanOffset { get; private set; }
    internal double WorkTime => SpanOffset + Here;
    internal FileSpan Locate(double at) => PartsMap?.LastOrDefault(p => p.Offset <= at + .0000001)
        ?? new(Movie, 1, 0, Movie.Duration);
    internal SceneMark[] BarMarks => PartsMap == null ? Movie.Scenes : combinedMarks;
    internal SceneMark[] BarChapters => PartsMap == null ? chapters : combinedChapters;
    SceneMark[] combinedMarks = [], combinedChapters = [];
    double[] divisions = [];
    bool startPaused;
    int partRevision;
    internal void TakeTransfer(PlayerTransfer handoff)
    {
        Trail = handoff.Trail;
        startPaused = handoff.Paused;
    }
    void BindParts()
    {
        int revision = ++partRevision;
        var parts = PlayingList?.PartKeys ?? [];
        PartsMap = null;
        SpanOffset = 0;
        divisions = [];
        if (parts.Length > 1 && parts.Contains(Movie.Key))
        {
            var movies = parts.Select(Db.FindMovie).OfType<Movie>().ToArray();
            if (movies.Length == parts.Length)
            {
                SetParts(movies);
                if (initialized) ReadParts(movies, revision);
            }
        }
        RangeZoom(0, 0);
        UpdateVersions();
    }

    void SetParts(Movie[] files)
    {
        if (files.Any(m => !double.IsFinite(m.Duration) || m.Duration <= 0)) return;
        double start = 0;
        var spans = new FileSpan[files.Length];
        for (int i = 0; i < files.Length; i++)
        {
            spans[i] = new(files[i], i + 1, start, files[i].Duration);
            if (Movie == files[i]) SpanOffset = start;
            start += files[i].Duration;
        }
        PartsMap = spans;
        divisions = spans.Skip(1).Select(p => p.Offset).ToArray();
        MergePartMarks();
    }

    async void ReadParts(Movie[] files, int revision)
    {
        var life = seekLife.Token;
        bool stale() => life.IsCancellationRequested || closed || revision != partRevision;
        try
        {
            bool durationChanged = false;
            // The decoder knows chapters for the open file. Read other headers
            // once per work in order, and cancel immediately when leaving it.
            foreach (var film in files.Where(x => x != Movie).OrderBy(x => x.Duration > 0))
            {
                if (stale()) return;
                if (film.NeedsFileCheck || film.DetachedFrom != null || Trail.Headers.ContainsKey(film.Key)) continue;
                var path = film.FilePath;
                List<SceneMark> list = [];
                try
                {
                    var info = await Task.Run(() => Media.Probe(path, life, chapterList: list), life);
                    if (stale()) return;
                    if (path != film.FilePath || Db.FindMovie(film.Key) != film) continue;
                    if (info.Duration > 0 && Math.Abs(film.Duration - info.Duration) > .04)
                    {
                        film.Duration = info.Duration;
                        if (info.Width > 0 && info.Height > 0) { film.Width = info.Width; film.Height = info.Height; }
                        durationChanged = true;
                        Db.Save(film);
                    }
                    Trail.Headers[film.Key] = [.. list.OrderBy(c => c.Start)];
                }
                catch (Exception) when (stale()) { return; }
                catch (Exception ex) { Paths.Log("part-header", ex); }
            }
            if (stale()) return;
            if (PartsMap == null || durationChanged)
            {
                // Keep the mapping stationary during a captured drag.
                while (seeking && !stale()) await Task.Delay(40, life);
                if (stale()) return;
                SetParts(files);
                RangeZoom(zoomLevel, WorkTime);
                ShowGlobalTime(WorkTime);
                if (PartsMap == null) Tell("길이가 확인되지 않은 파일이 있어 현재 부의 재생바를 표시합니다.");
            }
            else MergePartMarks();
            PaintMarks();
        }
        catch (Exception ex) { if (!stale()) Paths.Log("part-map", ex); }
    }

    void MergePartMarks()
    {
        if (PartsMap == null) return;
        var saved = new List<SceneMark>();
        var labels = new List<SceneMark>();
        foreach (var span in PartsMap)
        {
            var film = span.Movie;
            saved.AddRange(film.Scenes.Where(s => s.Start < span.Duration).Select(span.Shift));
            var native = film == Movie ? embedded : Trail.Headers.GetValueOrDefault(film.Key) ?? [];
            IEnumerable<SceneMark> cues = film == Movie ? chapters : native.Concat((film.AutoChapters ?? [])
                .Where(t => !native.Any(c => Math.Abs(c.Start - t) < .75)).Select((t, i) => new SceneMark(t, null, $"자동 챕터 {i + 1:00}")));
            labels.AddRange(cues.Where(c => c.Start < span.Duration).Select(span.Shift));
        }
        combinedMarks = [.. saved.OrderBy(x => x.Start)];
        combinedChapters = [.. labels.OrderBy(x => x.Start)];
    }

    internal bool JumpGlobal(double global, bool? paused = null, bool remember = true)
    {
        if (!CanScrub() || !double.IsFinite(global)) return false;
        global = Math.Clamp(global, 0, SpanDuration);
        var dest = Locate(global);
        if (dest.Movie == Movie) return SeekTo(dest.Local(global), remember);
        if (PlayingList is not { } order || HasPrompt || shell.HoldingList || HasCaptionDraft)
        {
            Tell("편집 중인 자막을 저장하거나 열려 있는 창을 닫고 이동하세요.");
            return false;
        }
        int i = Array.FindIndex(order.Entries, e => e.Key == dest.Movie.Key);
        if (i < 0 || dest.Movie.NeedsFileCheck || dest.Movie.DetachedFrom != null || !File.Exists(dest.Movie.FilePath))
        {
            Tell($"{dest.Number}부 파일의 연결 상태를 확인하세요.");
            return false;
        }
        var origin = new SeekSpot(Movie.Key, Here);
        var handoff = new PlayerTransfer(Trail, paused ?? engine!.Paused);
        var next = order with { Index = i };
        shell.OpenMovie(dest.Movie, start: dest.Local(global), playlist: next, transfer: handoff);
        if (shell.PlayerWindow?.PlayingList != next) return false;
        Trail.Previous = origin;
        if (remember) Trail.Add(origin);
        return true;
    }

    bool SaveGlobalPoint(double at, out string error)
    {
        var span = Locate(at);
        double local = Math.Round(span.Local(at), 3);
        var mark = new SceneMark(local, null, "북마크 " + SceneMark.SceneTime(local)) { Saved = DateTime.UtcNow };
        if (span.Movie == Movie) return TryMark(mark, null, out error);
        if (local >= span.Duration || span.Movie.NeedsFileCheck || span.Movie.DetachedFrom != null || span.Movie.Scenes.Any(x => x.SameRange(mark)))
        { error = "위치를 확인하거나 기존 북마크를 편집하세요."; return false; }
        try
        {
            Db.StoreScenes(span.Movie, [.. span.Movie.Scenes, mark]);
            RefreshScenes();
            error = "";
            return true;
        }
        catch (Exception ex) { error = ex.Message; return false; }
    }

    readonly Button versions = Btn("버전", null, "active", null, 28);
    void UpdateVersions()
    {
        versions.ShowIf(!sceneSession && Db.GroupFor(Movie.Key) is { Parts: false });
    }

    internal static bool DifferentCut(double from, double to) => from <= 0 || to <= 0 || Math.Abs(to - from) > Math.Min(2, from * .02);

    internal void ChooseVersion()
    {
        if (sceneSession || Db.GroupFor(Movie.Key) is not { Parts: false } group)
        { Tell("화질별 버전으로 묶은 영상을 재생할 때 사용할 수 있습니다."); return; }
        WithPausedPlayer(() =>
        {
            var w = new Sheet(this, "재생 버전 변경", 592);
            double at = Here;
            w.Body.Put(Head(group.Name, 17));
            w.Body.Put(Txt($"현재 시각 {SceneMark.SceneTime(at)}에서 이어집니다. 편집본은 같은 시각의 장면이 다를 수 있습니다. 대표 지정은 유지됩니다.", 13, Soft, false, true).Space(0, 9, 0, 12));
            var rows = Col();
            w.Body.Put(Scroll(rows)).MaxHeight = 345;
            Action? launch = null;
            var current = PlayingList;
            var candidates = current?.Block(Movie.Key);
            foreach (var option in group.Resolve(Db))
            {
                bool selected = option == Movie;
                bool warn = !selected && DifferentCut(Movie.Duration, option.Duration);
                bool excluded = candidates != null && !candidates.Keys.Contains(option.Key);
                bool queued = !selected && current?.Entries.Any(e => e.Key == option.Key) == true;
                string note = selected ? "재생 중" : excluded ? "목록 조건 밖" : queued ? "대기열에 있음" :
                    option.Unavailable ? "연결 확인" : warn ? "길이 확인 필요" : "전환";
                var row = GridOf("* a");
                row.Put(Col(Txt(option.Name, 14, White, true), Txt($"{option.Height}p    ·    {Times.Clock(option.Duration)}    ·    {Times.Bytes(option.Size)}",
                    12, Dim).Space(0, 4)).Space(0, 0, 8));
                row.Put(Txt(note, 13, selected ? Green : warn ? Amber : Soft, true), 1);
                var button = rows.Put(Btn(row, () =>
                {
                    if (!File.Exists(option.FilePath) || option.NeedsFileCheck || option.DetachedFrom != null)
                    { w.Warn("이 버전의 파일을 찾을 수 없습니다."); return; }
                    if (warn && !Sheet.Confirm(w, "재생 길이 확인", $"현재 버전 {Times.Clock(Movie.Duration)}  ·  선택한 버전 {Times.Clock(option.Duration)}\n장면이 다를 수 있습니다. 길이를 넘으면 마지막 1초 전부터 재생합니다.", "전환")) return;
                    launch = () => SwitchVersion(option, at);
                    w.Finish();
                }, selected ? "active" : "chip", null, 60).Hint(option.Name).Space(0, 0, 5, 5));
                button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                button.IsEnabled = !selected && !excluded && !queued;
            }
            w.Option("닫기");
            w.ShowForm();
            return launch;
        });
    }

    internal void SwitchVersion(Movie film, double time)
    {
        if (engine == null || sceneSession || Db.GroupFor(Movie.Key) is not { Parts: false } group ||
            !group.Keys.Contains(film.Key) || Movie == film || shell.HoldingList || HasCaptionDraft)
        { Tell("편집 중인 내용을 저장하고 다시 시도하세요."); return; }
        var order = PlayingList;
        if (order?.Block(Movie.Key) is { } block && !block.Keys.Contains(film.Key)) return;
        var next = order?.ReplaceVersion(Movie.Key, film.Key);
        if (next != null && next.Current.Key != film.Key) return;
        double point = film.Duration > 0 && time >= film.Duration ? Math.Max(0, film.Duration - 1) : time;
        shell.OpenMovie(film, start: point, playlist: next, transfer: new(new(), engine.Paused));
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using static MoaPlay.Ui;

namespace MoaPlay;

internal sealed record DialogueTrack(string Key, string Title, string Label, string File, Cue[]? Lines = null)
{
    internal static IEnumerable<DialogueTrack> For(Movie item)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool Add(string? file) => !string.IsNullOrWhiteSpace(file) &&
            Path.GetExtension(file).ToLowerInvariant() is ".srt" or ".vtt" && seen.Add(file);
        if (Add(item.Subtitle)) yield return new(item.Key, item.DisplayTitle, "재생 자막", item.Subtitle);
        foreach (var t in item.Tracks.AsEnumerable().Reverse())
        {
            if (Add(t.File)) yield return new(item.Key, item.DisplayTitle, t.Label, t.File);
            if (Add(t.SourceFile)) yield return new(item.Key, item.DisplayTitle, "연결 원문", t.SourceFile!);
        }
    }
}
internal sealed record DialogueMatch(DialogueTrack Track, Cue Line, int Index);

internal sealed class DialogueSearch
{
    const int Page = 20, Maximum = 3000;
    internal readonly Sheet View;
    internal readonly TextBox Query = Input("");
    readonly TextBlock status = Txt("", 13, Soft, true, true);
    readonly StackPanel rows = Col();
    readonly ScrollViewer list;
    readonly DialogueTrack[] tracks;
    readonly bool single;
    readonly Button search, back, next;
    readonly TextBlock number = Txt("", 13, Soft, true);
    IReadOnlyList<DialogueMatch> result = [];
    CancellationTokenSource? active;
    int page;
    internal DialogueMatch? Selection { get; private set; }
    internal bool Busy => active != null;

    internal DialogueSearch(Window owner, DialogueTrack[] tracks, bool single)
    {
        this.tracks = tracks;
        this.single = single;
        View = new Sheet(owner, single ? "이 영상에서 대사 검색" : "라이브러리 대사 검색",
            Math.Min(730, SystemParameters.WorkArea.Width - 30));
        var root = View.Body;
        root.Put(Txt(single ? "현재 자막과 연결된 원문에서 찾습니다. 결과를 누르면 그 대사부터 재생합니다." :
            "등록한 영상의 SRT와 VTT를 이 PC에서 찾습니다. 결과를 누르면 기존 자막 설정으로 재생합니다.",
            13.5, Soft, false, true));
        var field = root.Put(GridOf("* a").Space(0, 12));
        Query.MaxLength = 160;
        field.Put(Query.Placeholder("대사 일부 입력   ·   띄어쓰기와 영문 대소문자 무시"));
        search = field.Put(Btn("검색", () => { if (Busy && !single) Stop(); else _ = Run(false); }, "active", null, 37).Space(8), 1);
        var nav = root.Put(GridOf("* a a a").Space(0, 12, 0, 8));
        nav.Put(status);
        back = nav.Put(Btn("이전", () => { page--; Draw(); }, "", 56, 31), 1);
        nav.Put(number.Space(9, 0, 9), 2);
        next = nav.Put(Btn("다음", () => { page++; Draw(); }, "", 56, 31), 3);
        back.Padding = next.Padding = new(6, 2, 6, 2);
        list = root.Put(Scroll(rows));
        list.Height = Math.Clamp(SystemParameters.WorkArea.Height - 370, 180, 366);
        Query.TextChanged += (_, _) =>
        {
            active?.Cancel();
            active = null;
            Reset();
            if (single && Normalize(Query.Text).Length > 0) _ = Run(true);
        };
        Query.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            if (!Busy && result.Count > 0) Select(result[page * Page]);
            else _ = Run(false);
        };
        View.Closed += (_, _) => { active?.Cancel(); active = null; };
        View.Loaded += (_, _) => Query.Focus();
        View.Option("닫기");
        Reset();
    }

    void Reset()
    {
        page = 0;
        result = [];
        search.Content = "검색";
        status.Text = tracks.Length == 0 ? "검색할 SRT 또는 VTT 자막이 없습니다." :
            $"자막 {tracks.Length:N0}개   ·   " + (single ? "한글 또는 원문으로 찾기" : "검색어나 문장을 입력한 뒤 Enter");
        Draw();
    }
    void Stop()
    {
        active?.Cancel();
        active = null;
        search.Content = "검색";
        status.Text = "검색을 중지했습니다.";
    }
    void Select(DialogueMatch item) { Selection = item; View.Finish(); }

    internal static string Normalize(string line) => Times.Normal(CaptionTranslation.Clean(line));
    internal static (List<DialogueMatch> Items, int Omitted) Find(DialogueTrack[] input, string query,
        IProgress<int>? progress, CancellationToken token)
    {
        var key = Normalize(query);
        var found = new List<DialogueMatch>();
        var unique = new HashSet<(string, double, string)>();
        if (key.Length == 0) return (found, 0);
        int omitted = 0;
        long last = Environment.TickCount64;
        for (int n = 0; n < input.Length; n++)
        {
            token.ThrowIfCancellationRequested();
            var track = input[n];
            if (Environment.TickCount64 - last >= 150) { progress?.Report(n); last = Environment.TickCount64; }
            IReadOnlyList<Cue> lines;
            try { lines = track.Lines != null ? track.Lines : Subs.Read(track.File); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
            { omitted++; continue; }
            for (int i = 0; i < lines.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var cue = lines[i];
                string text = Normalize(cue.Text);
                if (!text.Contains(key, StringComparison.Ordinal) || !unique.Add((track.Key, cue.Start, text))) continue;
                found.Add(new(track, cue, i));
                if (found.Count >= Maximum) return (found, omitted);
            }
        }
        return (found, omitted);
    }

    internal async Task Run(bool delay)
    {
        active?.Cancel();
        Reset();
        var text = Query.Text;
        if (tracks.Length == 0 || Normalize(text).Length == 0) { active = null; return; }
        using var request = new CancellationTokenSource();
        active = request;
        var token = request.Token;
        search.Content = single ? "검색" : "중지";
        status.Text = "대사를 찾고 있습니다…";
        var progress = new Progress<int>(n =>
        {
            if (active == request) status.Text = $"자막 {n:N0} / {tracks.Length:N0}개 확인 중";
        });
        try
        {
            if (delay) await Task.Delay(170, token);
            string indexing = "";
            var (items, omitted) = await Task.Run(() =>
            {
                if (single) return Find(tracks, text, progress, token);
                try
                {
                    var matches = DialogueIndex.Find(tracks, text, progress, token);
                    indexing = $"   ·   색인 갱신 {matches.Updated:N0}개";
                    return (matches.Hits, matches.Omitted);
                }
                catch (Microsoft.Data.Sqlite.SqliteException ex)
                {
                    token.ThrowIfCancellationRequested();
                    Paths.Log("dialogue-index", ex);
                    indexing = "   ·   파일에서 직접 검색";
                    return Find(tracks, text, progress, token);
                }
            }, token);
            if (active != request || token.IsCancellationRequested) return;
            result = single ? items.OrderBy(x => x.Line.Start).ToArray() : items;
            status.Text = (result.Count == 0 ? "일치하는 대사가 없습니다." :
                $"{result.Select(r => r.Track.Key).Distinct().Count():N0}편   ·   대사 {result.Count:N0}개" +
                (result.Count >= Maximum ? "까지 표시" : "   ·   Enter로 첫 결과 재생")) +
                (omitted == 0 ? "" : $"   ·   읽지 못한 자막 {omitted:N0}개") + indexing;
            Draw();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { if (active == request) status.Text = "검색을 마치지 못했습니다. " + ex.Message; }
        finally { if (active == request) { active = null; search.Content = "검색"; } }
    }
    void Draw()
    {
        rows.Children.Clear();
        int pages = Math.Max(1, (result.Count + Page - 1) / Page);
        page = Math.Clamp(page, 0, pages - 1);
        number.Text = $"{page + 1:N0} / {pages:N0}";
        back.IsEnabled = page > 0;
        next.IsEnabled = page < pages - 1;
        foreach (var hit in result.Skip(page * Page).Take(Page))
        {
            var row = GridOf("111 * a");
            row.Put(Txt(hit.Line.StartLabel, 13.5, Green, true));
            var info = row.Put(Col(), 1);
            info.Put(Txt(CaptionTranslation.Clean(hit.Line.Text), 15, White, true, true)).LineHeight = 22;
            string label = (single ? "" : hit.Track.Title + "   ·   ") + hit.Track.Label + $"   ·   {hit.Index + 1:N0}번 줄";
            info.Put(Txt(label, 12, Soft).Space(0, 4).Hint(label));
            row.Put(Ui.Icon("play", 16, Soft).Space(9), 2);
            var action = rows.Put(Btn(row, () => Select(hit), "", null, double.NaN)
                .Hint($"{hit.Line.StartLabel}부터 재생   ·   {hit.Line.Text}").Space(0, 0, 3, 5));
            action.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            action.Padding = new(12, 9, 12, 10);
        }
        list.ScrollToTop();
    }
}

public partial class Viewer
{
    internal void FindDialogue()
    {
        if (HasPrompt || engine?.Loaded != true || seeking) return;
        EnsureCaptionData();
        if (!CommitFields()) return;
        HideSeekPreview();
        bool play = !engine.Paused;
        engine.Paused = true;
        var tracks = new List<DialogueTrack>();
        if (cues.Count > 0) tracks.Add(new(Movie.Key, Movie.DisplayTitle, "현재 자막", loadedPath, [.. cues]));
        if (sourceLines.Count > 0) tracks.Add(new(Movie.Key, Movie.DisplayTitle, "연결 원문", LinkedOriginal ?? "", [.. sourceLines]));
        var search = new DialogueSearch(this, [.. tracks], true);
        if (search.View.ShowForm() && search.Selection is { } hit) PlayDialogue(hit);
        else if (play && engine?.Loaded == true) engine.Paused = false;
    }

    internal void PlayDialogue(DialogueMatch hit)
    {
        if (Movie.Key != hit.Track.Key || engine?.Loaded != true || HasPrompt || !CommitFields()) return;
        if (cues.Count > 0)
        {
            int i = Enumerable.Range(0, cues.Count).MinBy(i => Math.Abs(cues[i].Start - hit.Line.Start));
            if (Math.Abs(cues[i].Start - hit.Line.Start) <= .3) SetEditor(i);
        }
        if (SeekTo(hit.Line.Start + Movie.SubDelay))
        {
            engine.Paused = false;
            Tell("대사부터 재생   ·   " + Times.Clock(hit.Line.Start + Movie.SubDelay));
        }
    }
}

public partial class Shell
{
    internal void SearchDialogue()
    {
        if (HasPrompt || MaintenanceActive || closing) return;
        var tracks = Db.Items.SelectMany(DialogueTrack.For).ToArray();
        var search = new DialogueSearch(this, tracks, false);
        if (!search.View.ShowForm() || search.Selection is not { } hit || Db.FindMovie(hit.Track.Key) is not { } movie) return;
        if (PlayerWindow is { } active && active.Movie == movie && !active.HasPrompt && active.engine?.Loaded == true)
        {
            active.BringBack();
            active.PlayDialogue(hit);
        }
        else OpenMovie(movie, start: Math.Max(0, hit.Line.Start + movie.SubDelay));
    }
}

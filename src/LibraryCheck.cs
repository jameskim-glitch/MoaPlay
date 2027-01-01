using System.Windows;
using System.Windows.Controls;
using static MoaPlay.Ui;

namespace MoaPlay;

internal enum HealthKind
{
    Offline, Changed, Metadata, Mismatch, Cover, Cast, Plot, Genres, Untagged, BrokenTracks, Profiles, Duplicates, Groups, Dimensions, Failed
}
internal sealed record HealthFilter(string Label, HashSet<string> Keys);
internal sealed record CheckEntry(Movie Copy, string Title, bool HasCast, bool HasTags, bool MissingProfile, bool Grouped);
internal sealed record LibraryProblem(HealthKind Kind, string Key, string Title, string Detail);

internal static class LibraryCheck
{
    internal static readonly string[] Names = ["파일 연결 끊김", "파일 교체 확인", "작품 정보 없음", "품번 불일치 의심", "표지 없음", "배우 없음",
        "소개 없음", "장르 보완 필요", "태그 없음", "자막 연결·내용 확인", "배우 프로필·사진 누락", "중복 파일 후보", "작품 묶음 후보", "길이·화질 미확인", "작품 조회 실패"];
    internal static CheckEntry[] Capture(Library db)
    {
        var missing = db.ActorsIndex.All.Where(p => p.Pending(db.Settings.CatalogPhotos).Any() ||
            p.Members.Any(c => !string.IsNullOrWhiteSpace(c.Edit.Photo) && !File.Exists(Artwork.PathFor(c.Edit.Photo))))
            .SelectMany(p => p.Films).Select(m => m.Key).ToHashSet();
        return db.Items.Select(m =>
        {
            var copy = m.Copy();
            copy.Tracks = [..m.Tracks];
            return new CheckEntry(copy, m.DisplayTitle, m.CastNames.Length > 0, m.TagNames.Length > 0,
                missing.Contains(m.Key), db.GroupFor(m.Key) != null);
        }).ToArray();
    }

    static string TrackIssue(string file)
    {
        try
        {
            var info = new FileInfo(file);
            if (!info.Exists) return "파일 없음";
            if (info.Length == 0) return "빈 파일";
            if (info.Length <= 32 * 1024 * 1024 && Path.GetExtension(file).ToLowerInvariant() is ".srt" or ".vtt" && Subs.Read(file).Count == 0)
                return "읽을 수 있는 대사 없음";
            return "";
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException or NotSupportedException)
        { return "읽기 실패"; }
    }
    internal static LibraryProblem[] Inspect(CheckEntry[] input, IProgress<double>? progress, CancellationToken ct)
    {
        var issues = new List<LibraryProblem>();
        var duplicates = new HashSet<string>();
        foreach (var size in input.Where(s => s.Copy.Size > 0 && !s.Copy.Unavailable && !s.Copy.NeedsFileCheck &&
            s.Copy.DetachedFrom == null).GroupBy(s => s.Copy.Size))
        {
            ct.ThrowIfCancellationRequested();
            if (size.Count() < 2) continue;
            if (size.Any(s => s.Copy.FileSample == null)) duplicates.UnionWith(size.Select(s => s.Copy.Key));
            else foreach (var same in size.GroupBy(s => s.Copy.FileSample))
                if (same.Count() > 1) duplicates.UnionWith(same.Select(s => s.Copy.Key));
        }
        var candidates = GroupSuggestions.Find(input.Where(e => !e.Grouped).Select(e => e.Copy))
            .SelectMany(g => g.Keys).ToHashSet();
        int count = 0;
        var tracks = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in input)
        {
            ct.ThrowIfCancellationRequested();
            if (++count % 12 == 0) progress?.Report(count / (double)input.Length);
            var m = item.Copy;
            void Report(HealthKind k, string text) => issues.Add(new(k, m.Key, item.Title, text));
            if (m.NeedsFileCheck || m.DetachedFrom != null) Report(HealthKind.Changed, "기존 기록과 현재 파일의 연결을 확인하세요.");
            else if (m.Unavailable || !File.Exists(m.FilePath)) Report(HealthKind.Offline, "저장 장치와 경로를 확인하세요.");
            else
            {
                if (m.Duration <= 0 || m.Height <= 0 || m.Width <= 0) Report(HealthKind.Dimensions, "파일 정보 분석 필요");
                if (duplicates.Contains(m.Key)) Report(HealthKind.Duplicates, "같은 크기의 파일이 있습니다. 내용 비교가 필요합니다.");
                if (candidates.Contains(m.Key)) Report(HealthKind.Groups, "같은 품번 또는 분할·화질 표기가 있는 영상");
            }
            if (m.Online == null) Report(HealthKind.Metadata, ProductIds.For(m)?.Text ?? "조회할 품번을 입력하세요.");
            var fromName = ProductIds.Scan(m.Name);
            if (!fromName.Ambiguous && fromName.Number is { } n &&
                (m.Online != null ? !ProductIds.Matches(n, m.Online.ProductId) : ProductIds.Input(m.Code) is { } c && c.Key != n.Key))
                Report(HealthKind.Mismatch, $"파일 이름  {n.Text}   ·   등록  {m.Online?.SourceCode ?? m.Code}");
            if (m.MatchNote != "") Report(HealthKind.Failed, m.MatchNote);
            if (!File.Exists(m.Cover) && m.Online?.HasImage != true) Report(HealthKind.Cover, "연결된 로컬 또는 온라인 표지 없음");
            if (!item.HasCast) Report(HealthKind.Cast, "등록된 출연자 없음");
            if (string.IsNullOrWhiteSpace(m.Description) && string.IsNullOrWhiteSpace(m.Online?.RawPlot)) Report(HealthKind.Plot, "저장된 소개 없음");
            if (m.NeedsGenres) Report(HealthKind.Genres, "장르 조회 또는 번역 필요");
            if (!item.HasTags) Report(HealthKind.Untagged, "표시할 태그 없음");
            if (item.MissingProfile || m.Online?.MissingPhotos == true) Report(HealthKind.Profiles, "프로필 또는 사진 확인");
            foreach (string file in m.Tracks.SelectMany(t => new[] { t.File, t.SourceFile }).Append(m.Subtitle)
                .OfType<string>().Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                ct.ThrowIfCancellationRequested();
                if (!tracks.TryGetValue(file, out string? issue)) tracks[file] = issue = TrackIssue(file);
                if (issue.Length == 0) continue;
                Report(HealthKind.BrokenTracks, $"{issue}   ·   {Path.GetFileName(file)}");
                break;
            }
        }
        return [..issues];
    }
}

public partial class Shell
{
    HealthFilter? healthFilter;
    internal void ShowHealth()
    {
        if (closing || HasPrompt || MaintenanceActive || importing != null) { Toast("진행 중인 작업을 마친 뒤 다시 시도하세요."); return; }
        var panel = new AnalysisPanel(this, "보관함 점검",
            "내 PC에서 등록 정보와 파일 연결을 확인합니다. 한 영상이 여러 항목에 포함될 수 있습니다. 중복·품번·작품 묶음은 확인이 필요한 후보입니다.", 904);
        var w = panel.Window;
        Action? after = null;
        void Finish(Action action) { after = action; w.Finish(); }
        w.Loaded += async (_, _) =>
        {
            var files = LibraryCheck.Capture(Db);
            await panel.Run("보관함 확인", (progress, token) => Task.FromResult(LibraryCheck.Inspect(files, progress, token)), problems =>
            {
                int count = problems.Select(p => p.Key).Distinct().Count();
                panel.State.Text = $"전체 {files.Length:N0}편   ·   확인할 영상 {count:N0}편   ·   점검 항목 {problems.Length:N0}건";
                var columns = panel.Result.Put(GridOf("240 *"));
                var left = Col();
                double max = Math.Clamp(w.MaxHeight - 282, 220, 513);
                columns.Put(Scroll(left).Space(0, 0, 14)).MaxHeight = max;
                var right = columns.Put(Col(), 1);
                var lookup = problems.ToLookup(p => p.Kind);
                var buttons = new Dictionary<HealthKind, Button>();
                void Choose(HealthKind kind)
                {
                    foreach (var (id, b) in buttons) b.Background = Paint(id == kind ? Deep : "Transparent");
                    right.Children.Clear();
                    var rows = lookup[kind].ToArray();
                    var title = LibraryCheck.Names[(int)kind];
                    right.Put(Head($"{title}   ·   {rows.Length:N0}편", 17).Space(1, 4, 0, 8));
                    var list = Col();
                    right.Put(Scroll(list)).MaxHeight = max - 100;
                    if (rows.Length == 0) { list.Put(Txt("해당하는 영상이 없습니다.", 13.5, Soft).Space(0, 14)); return; }
                    var keys = rows.Select(x => x.Key).ToHashSet();
                    var films = keys.Select(Db.FindMovie).OfType<Movie>().ToArray();
                    int limit = 0;
                    void Draw()
                    {
                        if (limit > 0) list.Children.RemoveAt(list.Children.Count - 1);
                        foreach (var row in rows.Skip(limit).Take(32))
                        {
                            var film = Db.FindMovie(row.Key);
                            if (film == null) continue;
                            var info = Col(Txt(row.Title, 14, White, true), Txt(row.Detail, 12.5, Soft).Space(0, 3));
                            var b = list.Put(Btn(info, () => Finish(() => More(film)), "chip", null, 56).Space(0, 0, 4, 5));
                            b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                            b.Hint(row.Title + "\n" + row.Detail + "\n영상 메뉴 열기");
                        }
                        limit += 32;
                        if (limit < rows.Length) list.Put(Btn("더 보기", Draw));
                    }
                    Draw();
                    void ShowItems()
                    {
                        LoadCriteria(new(), null);
                        healthFilter = new(title, keys);
                        Refresh();
                    }
                    var actions = right.Put(new WrapPanel().Space(0, 14));
                    actions.Put(Btn("결과만 보기", () => Finish(ShowItems), "active", null, 34));
                    void ActionButton(string text, Action run) => actions.Put(Btn(text, () => Finish(run), "primary", null, 34).Space(6));
                    switch (kind)
                    {
                        case HealthKind.Offline:
                            ActionButton("이동 파일 복구", RecoverPaths);
                            actions.Put(Btn("끊긴 항목 정리", () => Finish(() => OpenRemoval(films, true)), "danger", null, 34).Space(6));
                            break;
                        case HealthKind.Changed: ActionButton("교체 확인", () => CheckReplacement(films[0])); break;
                        case HealthKind.Groups: ActionButton("묶음 후보 검토", ManageGroups); break;
                        case HealthKind.Duplicates: ActionButton("내용 비교", () => { ShowItems(); FindDuplicates(); }); break;
                        case HealthKind.Dimensions: ActionButton("길이·화질 확인", () => FillVideoInfo(this)); break;
                        case HealthKind.Profiles: ActionButton("프로필 보완", () => ProfileLoad.Open(this)); break;
                        case HealthKind.Untagged: ActionButton("배우·태그 일괄 편집", () => { ShowItems(); BulkEdit(); }); break;
                        case HealthKind.BrokenTracks: ActionButton("일괄 자막 설정", () =>
                        {
                            ShowItems();
                            if (PickRows(this, false, films.Where(m => !m.Unavailable).Select(m => new ShelfItem(m.Key)), true, "자막 설정") is not { } selected) return;
                            selectingCaptions = true;
                            selectingForRemoval = false;
                            captionSelection.Clear();
                            captionSelection.UnionWith(selected.Select(s => s.Key));
                            Refresh(false);
                            ConfigureCaptionBatch();
                        }); break;
                        case HealthKind.Mismatch: ActionButton("품번 검토", () => { ShowItems(); ShowWork(this, films[0]); }); break;
                        default:
                            ActionButton(kind == HealthKind.Genres ? "장르 일괄 보완" : "일괄 조회", () =>
                            {
                                ShowItems();
                                var ready = films.Where(m => !m.NeedsFileCheck && m.DetachedFrom == null &&
                                    (kind == HealthKind.Genres || ProductIds.For(m) != null)).Select(m => new ShelfItem(m.Key)).ToArray();
                                if (ready.Length == 0) { Toast("작품 정보에서 품번을 먼저 입력하세요."); return; }
                                if (PickRows(this, false, ready, true, "조회할 영상 선택") is not { } chosen) return;
                                if (!Sheet.Confirm(this, "작품 일괄 조회", $"선택한 {chosen.Length:N0}편의 품번을 FANZA에 조회할까요? 직접 입력한 정보는 유지합니다.", "조회 시작")) return;
                                int n = CatalogJobs.Submit(chosen.Select(x => Db.FindMovie(x.Key)).OfType<Movie>(), force: true,
                                    allowUnrecognized: true, translate: Pref.LocalizeCatalog, genreOnly: kind == HealthKind.Genres);
                                if (n == 0) Toast("새로 조회할 수 있는 품번이 없습니다.");
                            });
                            break;
                    }
                }
                foreach (var kind in Enum.GetValues<HealthKind>().OrderByDescending(k => lookup[k].Any()))
                {
                    var line = GridOf("* a");
                    int size = lookup[kind].Count();
                    line.Put(Txt(LibraryCheck.Names[(int)kind], 13.5, size > 0 ? White : Dim, true));
                    line.Put(Txt(size.ToString("N0"), 13, size > 0 ? Green : Dim, true), 1);
                    var b = left.Put(Btn(line, () => Choose(kind), "ghost", null, 34).Space(0, 0, 4, 2));
                    b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                    buttons.Add(kind, b);
                }
                Choose(buttons.Keys.First());
            });
        };
        w.ShowForm();
        after?.Invoke();
    }
}

using System.Windows;
using System.Windows.Controls;
using static MoaPlay.Ui;

namespace MoaPlay;

internal enum ChangedChoice { Later, Keep, Separate }
internal sealed record ChangedFile(Movie Existing, Movie Candidate, ChangedChoice Decision = ChangedChoice.Later);

public sealed partial class Library
{
    internal List<ChangedFile> ChangedFiles(IEnumerable<Movie> input)
    {
        var previous = Items.ToDictionary(x => x.FilePath, StringComparer.OrdinalIgnoreCase);
        return input.Where(x => previous.TryGetValue(x.FilePath, out var prior) && MediaIdentity.Changed(prior, x))
            .Select(x => new ChangedFile(previous[x.FilePath], x)).ToList();
    }

    // A separate registration keeps the old record reachable offline. The unique
    // placeholder exists only in SQLite. No video or companion file is renamed.
    internal List<Movie> ResolveFiles(IReadOnlyList<ChangedFile> decisions)
    {
        var touched = new HashSet<string>();
        var pending = PendingCaptions().Select(x => x.Key).ToHashSet();
        var updates = new List<(Movie Prior, Movie Copy, Movie? Fresh)>();
        var added = new List<Movie>();
        foreach (var (prior, file, choice) in decisions)
        {
            if (!ReferenceEquals(FindMovie(prior.Key), prior) || !touched.Add(prior.Key) ||
                !prior.FilePath.Equals(file.FilePath, StringComparison.OrdinalIgnoreCase) || !Enum.IsDefined(choice))
                throw new InvalidOperationException("목록이 변경되었습니다. 다시 스캔하세요.");
            var copy = prior.Copy();
            Movie? fresh = null;
            if (choice == ChangedChoice.Later)
            {
                copy.Unavailable = true;
                copy.NeedsFileCheck = true;
            }
            else
            {
                if (pending.Contains(prior.Key) || !MediaIdentity.Unchanged(file))
                    throw new IOException("검사 이후 파일이 바뀌었거나 자막 작업이 남아 있습니다. 다시 스캔하세요.");
                if (choice == ChangedChoice.Keep)
                {
                    copy.Combine(file);
                    copy.Width = copy.Height = 0;
                    copy.Duration = 0;
                    copy.AutoChapters = null;
                    copy.NeedsFileCheck = false;
                }
                else
                {
                    copy.DetachedFrom = prior.LastPath;
                    copy.FilePath = Path.Combine(Path.GetDirectoryName(prior.FilePath)!, ".moaplay-offline-" + prior.Key + Path.GetExtension(prior.FilePath));
                    if (File.Exists(copy.FilePath) || file.Key == prior.Key || FindMovie(file.Key) != null)
                        throw new IOException("기존 영상의 보관함 번호가 일치하지 않습니다.");
                    copy.Unavailable = true;
                    copy.NeedsFileCheck = false;
                    added.Add(fresh = file);
                }
            }
            updates.Add((prior, copy, fresh));
        }
        if (updates.Count == 0) return added;
        UpdateWorkspace(tx =>
        {
            foreach (var (prior, copy, fresh) in updates)
            {
                Save(copy, tx);
                if (fresh != null) Save(fresh, tx);
            }
        });
        var positions = Items.Select((x, i) => (x.Key, i)).ToDictionary(x => x.Key, x => x.i);
        foreach (var (prior, copy, fresh) in updates)
        {
            prior.InvalidateCover();
            byKey[copy.Key] = Items[positions[prior.Key]] = copy;
            if (fresh == null) continue;
            BindPeople(fresh);
            fresh.GenreNames = Settings.GenreNames;
            byKey.Add(fresh.Key, fresh);
            Items.Add(fresh);
        }
        ActorsIndex.Invalidate();
        return added;
    }
}

public partial class Shell
{
    internal ChangedFile[] ChooseChanges(List<ChangedFile> changes)
    {
        if (changes.Count == 0) return [];
        var w = new Sheet(this, "같은 위치에서 바뀐 영상", 788);
        w.Body.Put(Head($"파일이 바뀌었을 수 있는 영상 {changes.Count:N0}편", 16));
        w.Body.Put(Txt("같은 영상을 다시 인코딩했다면 ‘기존 정보 연결’을 고르세요. ‘별도 등록’은 기존 기록을 연결 끊긴 영상에 남기고 새 항목을 만듭니다. 나중에 확인할 항목은 재생과 자막 작업을 보류합니다.", 13, Soft, false, true).Space(0, 9));
        var actions = w.Body.Put(GridOf("* a a").Space(0, 13));
        var previous = actions.Put(Btn("이전", null, "ghost", null, 30), 1);
        var next = actions.Put(Btn("다음", null, "ghost", null, 30), 2);
        var label = actions.Put(Txt("", 13, Green, true));
        var body = Col();
        var scroll = w.Body.Put(Scroll(body).Space(0, 10));
        scroll.MaxHeight = Math.Clamp(w.MaxHeight - 340, 170, 472);
        int page = 0;
        const int pageSize = 16;
        var picks = changes.ToArray();
        var pending = Db.PendingCaptions().Select(x => x.Key).ToHashSet();
        void Draw()
        {
            body.Children.Clear();
            label.Text = $"{page + 1} / {(picks.Length + pageSize - 1) / pageSize}   ·   선택하지 않은 항목은 보류";
            previous.IsEnabled = page > 0;
            next.IsEnabled = (page + 1) * pageSize < picks.Length;
            foreach (int i in Enumerable.Range(page * pageSize, Math.Min(pageSize, picks.Length - page * pageSize)))
            {
                var change = picks[i];
                var m = change.Existing;
                var f = change.Candidate;
                var block = Col();
                var row = block.Put(GridOf("* a"));
                row.Put(Txt(m.DisplayTitle, 14, White, true).Hint(m.DisplayTitle).Space(0, 0, 9));
                var choice = row.Put(Combo(["나중에 확인", "기존 정보 연결", "별도 등록"], (int)change.Decision, 171), 1);
                choice.IsEnabled = f.FileSample != null && !pending.Contains(m.Key) && PlayerWindow?.Movie.Key != m.Key && !Jobs.Applies(m);
                choice.SelectionChanged += (_, _) => picks[i] = change with { Decision = (ChangedChoice)choice.SelectedIndex };
                string issue = !choice.IsEnabled ? "파일 쓰기 또는 재생·자막 작업이 끝난 뒤 다시 확인하세요." :
                    m.FileSample == null ? "이전 표본 없음 · 크기 또는 수정 시각 변경" : "내용 표본 또는 크기 변경";
                block.Put(Txt(issue, 12.5, Amber, true, true).Space(0, 5));
                block.Put(Txt($"{Times.Bytes(m.Size)} → {Times.Bytes(f.Size)}     ·     별점 {m.Rating}     ·     북마크 {m.Scenes.Length}개     ·     재생 {m.Plays}회", 12.5, Soft).Space(0, 5));
                block.Put(Txt(m.LastPath, 12.5, Dim, false, true).Space(0, 5));
                body.Put(Box(block, Card, 8, Line, 12).Space(0, 0, 7, 7));
            }
            scroll.ScrollToTop();
        }
        previous.Click += (_, _) => { page--; Draw(); };
        next.Click += (_, _) => { page++; Draw(); };
        w.Option("모두 보류");
        w.Option("선택 적용", w.Finish, true);
        Draw();
        return w.ShowForm() == true ? picks : [.. changes];
    }

    internal void CheckReplacement(Movie movie)
    {
        if (importing != null || ProtectedMovie(movie)) return;
        if (!File.Exists(movie.FilePath)) { Connect(movie); return; }
        Add([movie.FilePath], rescan: true);
    }

    bool AskMerge(Window owner, LinkMatch[] selection)
    {
        if (!selection.Any(x => x.RegisteredKey != null)) return true;
        var w = new Sheet(owner, "먼저 등록된 영상과 병합", 776);
        w.Body.Put(Head("서로 다른 정보가 있으면 우선할 항목을 고르세요", 16));
        w.Body.Put(Txt("각 파일을 확인하세요. 재생수는 합산하고 최근 재생 위치, 즐겨찾기, 태그, 자막과 겹치지 않는 북마크를 합칩니다. 같은 시각·범위의 북마크와 별점 충돌은 선택한 쪽을 따릅니다. 같은 북마크의 태그와 배우, 재생수는 합칩니다.", 13, Soft, false, true).Space(0, 10));
        w.Body.Put(Txt(Db.ChangeDays == 0 ? "병합 전 ZIP을 백업합니다. 현재 변경 기록이 꺼져 있어 개별 분리 기능은 사용할 수 없습니다."
            : "병합 전 ZIP을 백업합니다. 이후에 해당 정보를 변경하지 않았다면 최근 변경 내역에서 병합을 취소하고 분리할 수 있습니다.", 13, Db.ChangeDays == 0 ? Amber : Green, false, true).Space(0, 8));
        var body = Col();
        w.Body.Put(Scroll(body).Space(0, 15)).MaxHeight = Math.Clamp(w.MaxHeight - 355, 190, 470);
        string Describe(Movie x) => $"{x.DisplayTitle}\n★ {x.Rating}   ·   북마크 {x.Scenes.Length}개   ·   재생 {x.Plays}회   ·   자막 {x.Tracks.Count}개";
        foreach (int i in Enumerable.Range(0, selection.Length).Where(i => selection[i].RegisteredKey != null))
        {
            var match = selection[i];
            if (Db.FindMovie(match.Key) is not { } a || Db.FindMovie(match.RegisteredKey!) is not { } b) return false;
            var tile = Col();
            tile.Put(Txt("기존 항목     " + Describe(a), 14, White, true, true));
            tile.Put(Txt(a.LastPath, 12, Dim, false, true).Space(0, 4));
            tile.Put(Txt("새로 등록된 항목     " + Describe(b), 14, Green, true, true).Space(0, 12));
            tile.Put(Txt(b.FilePath, 12, Dim, false, true).Space(0, 4));
            foreach (var old in a.Scenes)
                if (b.Scenes.FirstOrDefault(mark => mark.SameRange(old)) is { } found && old != found)
                    tile.Put(Txt($"{old.Range}    {old.Name} ★{old.Stars} {old.Note}   /   {found.Name} ★{found.Stars} {found.Note}", 13, Amber, false, true).Space(0, 9));
            var priority = tile.Put(Combo(["충돌 시 기존 항목 우선", "충돌 시 새로 등록된 항목 우선"]).Space(0, 12));
            selection[i] = match with { PreferRegistered = false };
            priority.SelectionChanged += (_, _) => selection[i] = match with { PreferRegistered = priority.SelectedIndex == 1 };
            body.Put(Box(tile, Card, 8, Line, 14).Space(0, 0, 8, 8));
        }
        w.Option("취소");
        w.Option("병합 내용 확인", w.Finish, true);
        return w.ShowForm() == true;
    }
}

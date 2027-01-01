using System.Windows.Controls;
using System.Windows.Threading;
using static MoaPlay.Ui;

namespace MoaPlay;

internal sealed record WatchView(FilmRow[] Rows, HashSet<string> NewIds, Following[] Actors, int Cached,
    DateTime Oldest, Dictionary<string, string> Names)
{
    internal string Cast(FilmRow row) => string.Join(" · ", row.Actors.Select(id => Names.GetValueOrDefault(id, "FANZA " + id)).Distinct());
    internal bool Upcoming(FilmRow row) => string.CompareOrdinal(row.Entry.Date, DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)) > 0;
    internal static async Task<WatchView> Read(Library db, CancellationToken ct)
    {
        var artists = db.Follows();
        var map = artists.SelectMany(a => a.Ids.Select(id => (id, a.Name))).GroupBy(x => x.id)
            .ToDictionary(g => g.Key, g => string.Join(" · ", g.Select(x => x.Name).Distinct()));
        var pending = db.Digests().Where(d => map.ContainsKey(d.Actor)).SelectMany(d => d.Unread).ToArray();
        var wishes = db.Settings.Wishes.ToArray();
        var words = db.Words;
        var tags = db.Settings.GenreNames;
        var local = FilmOwnership.Capture(db);
        return await Task.Run(() =>
        {
            var cache = new FilmCache();
            var items = new List<FilmEntry>();
            int have = 0;
            DateTime oldest = DateTime.MaxValue;
            if (File.Exists(FilmCache.PathName))
                foreach (var id in map.Keys)
                {
                    ct.ThrowIfCancellationRequested();
                    if (cache.ListFor(id) is not { } data) continue;
                    have++;
                    if (data.Updated < oldest) oldest = data.Updated;
                    items.AddRange(data.Entries);
                }
            var included = items.Select(e => (e.Actor, e.Id)).ToHashSet();
            foreach (var item in pending.Concat(wishes))
                if (included.Add((item.Actor, item.Id))) items.Add(item.Listing());
            // Compute ownership from the current library. Never persist a stale
            // 'owned' flag or turn a wishlist row into a library movie.
            var ownership = FilmOwnership.Index(local, ct);
            var rows = items.Count == 0 ? [] : FilmRoster.Join(FilmSnapshot.Empty with { Rows = [.. items] },
                ownership, cache, words, tags, new Dictionary<string, FilmText>(), ct);
            return new WatchView(rows, pending.Select(item => item.Id).ToHashSet(), artists, have, have == 0 ? default : oldest, map);
        }, ct);
    }
}

public partial class Shell
{
    readonly Button watchTool;
    bool watchCompact;
    readonly DispatcherTimer watchTimer = new() { Interval = TimeSpan.FromSeconds(20) };
    CancellationTokenSource? watchRefresh;
    event Action? WatchChanged;

    internal void WatchBadge()
    {
        if (closing || RestartRequired || MaintenanceActive) return;
        var number = Db.UnreadCount();
        watchTool.ToolTip = number == 0 ? "관심 배우·찜" : $"관심 배우·찜   ·   새 출연작 {number:N0}편";
        if (watchCompact)
        {
            var label = number == 0 ? "관심 배우·찜" : "관심·찜 " + (number > 99 ? "99+" : number.ToString());
            watchTool.Content = Txt(label, 13, number == 0 ? Soft : Green, true);
            return;
        }
        var content = Row(Ui.Icon("heart", 17, number == 0 ? Soft : Green).Space(0, 0, 7),
            Txt("관심 배우·찜", 14, Soft, true));
        if (number > 0) content.Put(Badge(number > 99 ? "99+" : number.ToString(), Green, Deep).Space(5));
        watchTool.Content = content;
    }

    void StartWatchTimer()
    {
        watchTimer.Tick += async (_, _) =>
        {
            watchTimer.Interval = TimeSpan.FromMinutes(15);
            if (DelayImport || watchRefresh != null || PlayerWindow != null || readingFolders)
            {
                watchTimer.Interval = TimeSpan.FromMinutes(1);
                return;
            }
            try
            {
                if (Pref.Followed.Count == 0 || Db.WatchDays == 0) return;
                int before = Db.UnreadCount();
                await CheckWatches(false, null, default);
                if (!closing && !PrivacyScreen.Hidden && Db.UnreadCount() > before)
                    Toast($"관심 배우의 새 출연작 {Db.UnreadCount() - before:N0}편   ·   관심 배우·찜에서 확인하세요.");
            }
            catch (Exception ex) { if (!closing) Paths.Log("actor-releases", ex); }
        };
        watchTimer.Start();
    }

    internal async Task<string> CheckWatches(bool force, Action<string>? progress, CancellationToken ct)
    {
        if (watchRefresh != null) return "이미 새 출연작을 확인하고 있습니다.";
        if (closing || MaintenanceActive || RestartRequired || CatalogJobs.Films is not { } source) return "지금은 조회할 수 없습니다.";
        var due = Db.DueWatches(DateTime.UtcNow, force);
        if (due.Length == 0) return "조회할 배우 번호가 없습니다. 배우 프로필에서 출연작 번호를 연결하세요.";
        int done = 0, missed = 0;
        using var checking = watchRefresh = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = checking.Token;
        try
        {
            var cache = new FilmCache();
            // Process one verified actor number at a time. A failed artist can
            // retry later without resetting the baseline for the others.
            foreach (var id in due)
            {
                token.ThrowIfCancellationRequested();
                if (!force && (DelayImport || PlayerWindow != null || Db.WatchDays == 0)) break;
                if (!Db.Follows().Any(a => a.Ids.Contains(id))) continue;
                progress?.Invoke($"출연작 확인 중    {done + missed + 1:N0} / {due.Length:N0}");
                var result = await new FilmLookup(source, cache, Db.ObserveShelf).Load([id], true, _ => Task.CompletedTask, token);
                token.ThrowIfCancellationRequested();
                if (result.Downloaded == 1 && result.Notice == "") done++;
                else if (++missed >= 3 && !force) break;
                if (id != due[^1]) await Task.Delay(280, token);
            }
            return $"배우 번호 {done:N0}개 갱신" +
                (missed == 0 ? "" : $"   ·   {missed:N0}개 조회 실패, 이전 목록 유지");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return "조회를 중지했습니다. 확인이 끝난 목록만 반영했습니다."; }
        finally
        {
            watchRefresh = null;
            if (!closing)
            {
                WatchBadge();
                WatchChanged?.Invoke();
            }
        }
    }
}

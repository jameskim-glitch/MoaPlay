namespace MoaPlay;

internal sealed record FilmSnapshot(FilmEntry[] Rows, DateTime Oldest, int Stored, int Downloaded, int Sources, int Position, int Expected, string Notice, bool Loading)
{
    public static readonly FilmSnapshot Empty = new([], default, 0, 0, 0, 0, 0, "", false);
    public int Unique => Rows.DistinctBy(f => f.Id).Count();
}

internal sealed class FilmLookup(IFilmSource source, FilmCache cache, Action<FilmShelf>? verified = null)
{
    // Treat all pages for a single ID as a unit. On interrupted refresh, keep the last verified
    // snapshot. New actors may show partial results in the open window, but don't persist them.
    internal async Task<FilmSnapshot> Load(IReadOnlyList<string> actors, bool refresh, Func<FilmSnapshot, Task> report, CancellationToken ct)
    {
        if (actors.Count is < 1 or > 128 || actors.Any(id => !ActorKey.ValidId(id)))
            throw new LookupProblem("FANZA 배우 번호를 확인하세요.");
        string[] ids = actors.Distinct(StringComparer.Ordinal).ToArray();
        var current = new Dictionary<string, FilmShelf>();
        var partial = new Dictionary<string, FilmEntry[]>();
        var skipped = new HashSet<string>();
        int updates = 0;
        string notice = "";
        FilmSnapshot Snapshot(int pos = 0, int total = 0, bool loading = true)
        {
            var rows = ids.SelectMany(id => current.TryGetValue(id, out var old) ? old.Entries : partial.GetValueOrDefault(id) ?? []).ToArray();
            return new(rows, current.Count == 0 ? default : current.Values.Min(x => x.Updated),
                current.Count, updates, ids.Length, pos, total, notice, loading);
        }
        try
        {
            foreach (var id in ids)
            {
                ct.ThrowIfCancellationRequested();
                var existing = await Task.Run(() => cache.ListFor(id), ct);
                if (existing != null)
                {
                    ct.ThrowIfCancellationRequested();
                    current[id] = existing;
                    verified?.Invoke(existing);
                }
            }
            ct.ThrowIfCancellationRequested();
            var pending = ids.Where(id => refresh || !current.TryGetValue(id, out var shelf) || !shelf.Fresh).ToArray();
            if (pending.Length > 0)
                await report(Snapshot());
            foreach (string actor in pending)
            {
                ct.ThrowIfCancellationRequested();
                int offset = 0, expected = -1;
                var seen = new Dictionary<string, FilmEntry>(StringComparer.Ordinal);
                bool valid = true;
                do
                {
                    ct.ThrowIfCancellationRequested();
                    var page = await source.FilmPageFor(actor, offset, ct);
                    ct.ThrowIfCancellationRequested();
                    if (page.Total < 0 || page.Received is < 0 or > FilmPage.Size || page.Works.Length > page.Received ||
                        page.Total < page.Received && offset == 0)
                        throw new LookupProblem("출연작 수를 확인할 수 없습니다.");
                    if (expected == -1)
                        expected = page.Total;
                    if (page.Total != expected || page.Works.Length != page.Received || expected > FilmPage.MaxRows)
                        valid = false;
                    var before = seen.Count;
                    foreach (var row in page.Works)
                        if (row == null || !row.Valid(actor) || !seen.TryAdd(row.Id, row))
                            valid = false;
                    offset += page.Received;
                    if (seen.Count == before && offset < expected)
                    {
                        valid = false;
                        break;
                    }
                    if (!current.ContainsKey(actor))
                        partial[actor] = seen.Values.ToArray();
                    if (offset < expected)
                        await report(Snapshot(offset, expected));
                } while (offset < Math.Min(expected, FilmPage.MaxRows));
                if (!valid || offset != expected || seen.Count != expected)
                {
                    skipped.Add(actor);
                    continue;
                }
                var complete = new FilmShelf(actor, DateTime.UtcNow, seen.Values.ToArray());
                await Task.Run(() => cache.Store(complete, ct), ct);
                ct.ThrowIfCancellationRequested();
                current[actor] = complete;
                verified?.Invoke(complete);
                partial.Remove(actor);
                updates++;
                if (actor != pending[^1])
                    await report(Snapshot());
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { notice = "출연작 조회를 중지했습니다."; }
        catch (LookupProblem ex) { notice = ex.Message; }
        if (skipped.Count != 0 && notice == "")
            notice = "일부 작품의 출연진이나 목록 순서를 확인하지 못했습니다. 새로고침해 주세요.";
        if (notice != "")
            notice += current.Count > 0 ? " 이전에 받은 목록이 있으면 그대로 표시합니다." : partial.Count > 0 ? " 확인된 일부만 표시합니다." : "";
        if (cache.Trouble)
            notice += " 이 PC의 임시 저장 공간을 확인하세요.";
        return Snapshot(loading: false);
    }
}


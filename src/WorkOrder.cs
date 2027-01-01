namespace MoaPlay;

// Only grouped keys in the matching set are frozen. A version can fall back to
// another matching file. A run of parts travels together, including on repeat.
internal sealed record WorkBlock(string[] Keys, bool Parts);

internal sealed partial record ListPlayback
{
    public WorkBlock[]? Blocks { get; init; }
    // Cloned orders share immutable blocks. Build the lookup only once, without
    // holding an old queue alive or serializing a second copy of its keys.
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<WorkBlock[], Dictionary<string, WorkBlock>> lookup = new();
    internal WorkBlock? Block(string key) => Blocks == null ? null : lookup.GetValue(Blocks, static all =>
    {
        var byKey = new Dictionary<string, WorkBlock>();
        foreach (var b in all)
            foreach (var id in b.Keys) byKey.TryAdd(id, b);
        return byKey;
    }).GetValueOrDefault(key);
    internal string[] PartKeys
    {
        get
        {
            if (Block(Current.Key) is { Parts: true } run)
            {
                var included = run.Keys.ToHashSet();
                return Entries.Where(e => included.Contains(e.Key)).Select(e => e.Key).ToArray();
            }
            return Parts && Blocks == null ? Entries.Select(e => e.Key).ToArray() : [];
        }
    }

    int LockedCount()
    {
        int n = Index + 1;
        if (Index < 0 || Index >= Entries.Length) return Math.Clamp(n, 0, Entries.Length);
        if (Parts && Blocks == null) return Entries.Length;
        if (Block(Current.Key) is not { Parts: true } run) return n;
        while (n < Entries.Length && run.Keys.Contains(Entries[n].Key)) n++;
        return n;
    }

    ShelfItem[][] Units(ShelfItem[] order)
    {
        if (Blocks == null) return Parts ? [order] : order.Select(x => new[] { x }).ToArray();
        var members = new Dictionary<string, WorkBlock>();
        foreach (var block in Blocks.Where(b => b.Parts))
            foreach (var key in block.Keys) members[key] = block;
        var units = new List<ShelfItem[]>();
        for (int i = 0; i < order.Length;)
        {
            int start = i++;
            if (members.TryGetValue(order[start].Key, out var run))
                while (i < order.Length && members.GetValueOrDefault(order[i].Key) == run) i++;
            units.Add(order[start..i]);
        }
        return [.. units];
    }

    internal ListPlayback ReplaceVersion(string old, string key)
    {
        if (key == old || Entries.Any(e => e.Key == key)) return this;
        ShelfItem Swap(ShelfItem e) => e.Key == old ? e with { Key = key } : e;
        return this with { Entries = Entries.Select(Swap).ToArray(), Natural = Natural?.Select(Swap).ToArray() };
    }

    internal ListPlayback ShiftUnit(int from, int to)
    {
        int locked = LockedCount();
        if (from < locked || to < locked) return this;
        var units = Units(Entries[locked..]).ToList();
        int a = units.FindIndex(x => x.Contains(Entries[from]));
        int b = units.FindIndex(x => x.Contains(Entries[to]));
        if (a == b) return this;
        var move = units[a];
        units.RemoveAt(a);
        units.Insert(b, move);
        return this with { Entries = [.. Entries.Take(locked), .. units.SelectMany(x => x)] };
    }

    internal ListPlayback AddUnits(ShelfItem[] incoming)
    {
        var groups = new Dictionary<string, ShelfItem[]>();
        var queued = Entries.Select(x => x.Key).ToHashSet();
        foreach (var b in Blocks ?? [])
        {
            var members = b.Keys.Where(queued.Contains).Select(k => new ShelfItem(k)).ToArray();
            if (members.Length > 0) foreach (var key in b.Keys) groups[key] = members;
        }
        var added = incoming.SelectMany(x => groups.TryGetValue(x.Key, out var group) ? group : [x])
            .Distinct().Where(x => !groups.TryGetValue(x.Key, out var g) || !g.Contains(Current)).ToArray();
        if (added.Length == 0) return this;
        var last = Entries[LockedCount() - 1];
        ShelfItem[] Insert(ShelfItem[] original)
        {
            var rest = original.Except(added).ToList();
            rest.InsertRange(rest.IndexOf(last) + 1, added);
            return [.. rest];
        }
        var order = Insert(Entries);
        return this with { Entries = order, Index = Array.IndexOf(order, Current), Natural = Natural == null ? null : Insert(Natural) };
    }
}

public sealed partial class Library
{
    internal ListPlayback SmartOrder(SmartList list, bool videosOnly = false)
    {
        if (list.Criteria.Scope == Section.Bookmarks && !videosOnly)
        {
            var clips = list.Criteria.ApplyBookmarks(Items, out _);
            return new(list.Name, clips.Select(x => ShelfItem.From(x.Movie, x.Mark)).Distinct().ToArray(), -1) { Epoch = QueueEpoch };
        }
        var films = list.Movies(Items);
        if (!list.ByWork || Settings.TitleGroups.Count == 0)
            return new(list.Name, films.Select(m => new ShelfItem(m.Key)).ToArray(), -1) { Epoch = QueueEpoch };
        var allowed = films.Select(m => m.Key).ToHashSet();
        var blocks = new List<WorkBlock>();
        var entries = new List<ShelfItem>();
        var processed = new HashSet<string>();
        foreach (var movie in films)
        {
            if (GroupFor(movie.Key) is not { } g) { entries.Add(new(movie.Key)); continue; }
            if (!processed.Add(g.Id)) continue;
            var keys = g.Keys.Where(allowed.Contains).ToArray();
            if (g.Parts) entries.AddRange(keys.Select(k => new ShelfItem(k)));
            else
            {
                keys = keys.OrderByDescending(k => k == g.Primary).ToArray();
                entries.Add(new(keys.FirstOrDefault(k => FindMovie(k)?.Unavailable == false) ?? keys[0]));
            }
            blocks.Add(new(keys, g.Parts));
        }
        return new(list.Name, [.. entries], -1) { Blocks = blocks.Count == 0 ? null : [..blocks], Epoch = QueueEpoch };
    }
}

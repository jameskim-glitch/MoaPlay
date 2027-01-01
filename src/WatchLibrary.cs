namespace MoaPlay;

// Only explicit selections travel with a library. Download times, seen IDs and
// the choice to contact FANZA in the background stay on this installation.
public sealed record WatchArtist(string Key, string Name, string[] Ids)
{
    internal bool Valid => ActorKey.Valid(Key) && !string.IsNullOrWhiteSpace(Name) && Name.Length <= 500 &&
        Ids is { Length: <= 128 } && Ids.All(ActorKey.ValidId) && Ids.Distinct().Count() == Ids.Length;
}
public sealed record WatchFilm(string Id, string Actor, string Title, string Date)
{
    internal static WatchFilm From(FilmEntry film) => new(film.Id, film.Actor, film.Original, film.Date);
    internal FilmEntry Listing() => new(Id, Actor, Title, "", "", Date, "");
    internal bool Valid => Id != null && Listing().Valid(Actor);
}
public sealed partial class Preferences
{
    public List<WatchArtist> Followed { get; set; } = [];
    public List<WatchFilm> Wishes { get; set; } = [];
    internal void CheckWatches()
    {
        if (Followed == null || Wishes == null || Followed.Count > 5000 || Wishes.Count > 50000 ||
            Followed.Any(a => a == null || !a.Valid) || Wishes.Any(f => f == null || !f.Valid) ||
            Followed.DistinctBy(a => a.Key).Count() != Followed.Count || Wishes.DistinctBy(f => f.Id).Count() != Wishes.Count)
            throw new InvalidDataException("관심 배우와 찜한 작품 목록을 확인하세요.");
    }
}

internal sealed record WatchDigest(string Actor, DateTime AsOf, string[] Known, WatchFilm[] Unread)
{
    internal WatchDigest Read(ISet<string> ids) => this with { Unread = Unread.Where(x => !ids.Contains(x.Id)).ToArray() };
    internal static WatchDigest Advance(FilmShelf shelf, WatchDigest? old)
    {
        var all = shelf.Entries.Select(x => x.Id).ToArray();
        // A first successful snapshot is the baseline. A returned listing or
        // an earlier page fetched after a newer request is not a new work.
        if (old == null) return new(shelf.Actor, shelf.Updated, all, []);
        if (old.AsOf >= shelf.Updated) return old;
        var previous = old.Known.ToHashSet();
        var unseen = old.Unread.Select(x => x.Id).ToHashSet();
        return new(shelf.Actor, shelf.Updated, all.Concat(old.Known).Distinct().Take(FilmPage.MaxRows * 2).ToArray(),
            shelf.Entries.Where(e => !previous.Contains(e.Id) || unseen.Contains(e.Id)).Select(WatchFilm.From).ToArray());
    }
}

internal sealed record WatchPeriod(int Days);
internal sealed record Following(string Key, string Name, string[] Ids, Performer? Profile);

public sealed partial class Library
{
    internal Following[] Follows() => Settings.Followed.GroupBy(a => Book.Group(a.Key)).Select(group =>
    {
        var profile = ActorsIndex.Find(group.Key);
        return new Following(group.Key, profile?.Name ?? group.First().Name,
            profile?.FilmIds ?? group.SelectMany(x => x.Ids).Distinct().ToArray(), profile);
    }).OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    internal bool Follows(string key) => Settings.Followed.Any(a => Book.Group(a.Key) == Book.Group(key));
    internal void Follow(Performer person)
    {
        ActorsIndex.Require(person);
        if (Follows(person.Key)) return;
        var next = new WatchArtist(person.Key, person.Name, person.FilmIds);
        CommitSettings(p => p.Followed = [.. p.Followed, next]);
    }
    internal void Unfollow(string key)
    {
        var next = Settings.Followed.Where(a => Book.Group(a.Key) != Book.Group(key)).ToList();
        var keep = Follows().Where(a => a.Key != Book.Group(key)).SelectMany(a => a.Ids).ToHashSet();
        var drop = Digests().Where(d => !keep.Contains(d.Actor)).ToArray();
        UpdateWorkspace(tx =>
        {
            StageSettings(tx, p => p.Followed = next);
            foreach (var d in drop) DeleteLocal("actor-releases", "", d.Actor, tx);
            if (next.Count == 0) DeleteLocal("release-interval", tx: tx);
        });
        Settings.Followed = next;
    }

    internal bool Wished(string id) => Settings.Wishes.Any(f => f.Id == id);
    internal void Wish(FilmEntry film, bool keep)
    {
        if (keep && !film.Valid(film.Actor)) throw new InvalidDataException("작품 번호와 제목을 확인하세요.");
        var next = Settings.Wishes.Where(x => x.Id != film.Id).ToList();
        if (keep) next.Insert(0, WatchFilm.From(film));
        CommitSettings(p => p.Wishes = next);
    }

    internal int WatchDays => Local<WatchPeriod>("release-interval") is { Days: 1 or 3 or 7 or 30 } saved ? saved.Days : 0;
    internal void SetWatchDays(int days)
    {
        if (days == 0) DeleteLocal("release-interval");
        else if (days is 1 or 3 or 7 or 30) PutLocal("release-interval", new WatchPeriod(days));
        else throw new ArgumentOutOfRangeException(nameof(days));
    }
    internal WatchDigest[] Digests() => [.. Recent<WatchDigest>("actor-releases")];
    internal int UnreadCount()
    {
        if (Settings.Followed.Count == 0) return 0;
        var active = Follows().SelectMany(a => a.Ids).ToHashSet();
        return Digests().Where(d => active.Contains(d.Actor)).SelectMany(x => x.Unread).DistinctBy(x => x.Id).Count();
    }
    internal void ObserveShelf(FilmShelf shelf)
    {
        if (Settings.Followed.Count == 0 || !Follows().Any(a => a.Ids.Contains(shelf.Actor))) return;
        var prior = Local<WatchDigest>("actor-releases", "", shelf.Actor);
        if (prior != null && prior.AsOf >= shelf.Updated) return;
        var next = WatchDigest.Advance(shelf, prior);
        PutLocal("actor-releases", next, "", shelf.Actor);
    }
    internal void Seen(IEnumerable<string> ids)
    {
        var set = ids.ToHashSet();
        var changed = Digests().Where(d => d.Unread.Any(x => set.Contains(x.Id))).ToArray();
        UpdateWorkspace(tx =>
        {
            foreach (var digest in changed)
                PutLocal("actor-releases", digest.Read(set), "", digest.Actor, tx);
        });
    }
    internal string[] DueWatches(DateTime now, bool force = false)
    {
        int interval = WatchDays;
        if (!force && interval == 0) return [];
        var dates = Digests().ToDictionary(d => d.Actor, d => d.AsOf);
        return Follows().SelectMany(a => a.Ids).Distinct().Where(id => force ||
            dates.GetValueOrDefault(id) <= now.AddDays(-interval)).OrderBy(id => dates.GetValueOrDefault(id)).ToArray();
    }
}

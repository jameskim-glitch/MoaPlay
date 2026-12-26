using System.Text.Json.Serialization;

namespace MoaPlay;

internal enum WatchChange
{
    Hide, Show, Clear
}
internal enum HistoryScope
{
    All, Watching, Hidden
}

public sealed partial class Movie
{
    // This controls only membership of the Continue Watching shelf. Resume and
    // play counts deliberately remain independent, including after a restart.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool HiddenFromWatching
    {
        get; set;
    }
    [JsonIgnore] public bool OnWatchingList => InProgress && !HiddenFromWatching;
    [JsonIgnore] public bool HasHistory => Plays > 0 || LastPlayed.HasValue || Resume > 0 || WatchedHere || HiddenFromWatching;

    internal bool CanChangeHistory(WatchChange change) => change switch
    {
        WatchChange.Hide => OnWatchingList,
        WatchChange.Show => HiddenFromWatching && InProgress,
        WatchChange.Clear => HasHistory,
        _ => false
    };

    internal void ChangeHistory(WatchChange change)
    {
        HiddenFromWatching = change == WatchChange.Hide;
        if (change != WatchChange.Clear)
            return;
        Plays = 0;
        LastPlayed = null;
        Resume = 0;
        WatchedHere = false;
    }
}

public sealed partial class Library
{
    // On the UI thread only. Commit the complete batch before updating the visible
    // movies. Reject stale object references captured before a rescan or restore.
    internal int ChangeHistory(IEnumerable<Movie> selection, WatchChange change)
    {
        var movies = selection.DistinctBy(m => m.Key).Where(m => ReferenceEquals(m, FindMovie(m.Key)) && m.CanChangeHistory(change)).ToArray();
        if (movies.Length == 0)
            return 0;
        using var tx = db.BeginTransaction();
        foreach (var m in movies)
        {
            var copy = m.Copy();
            copy.ChangeHistory(change);
            Save(copy, tx);
        }
        tx.Commit();
        foreach (var m in movies)
            m.ChangeHistory(change);
        if (change == WatchChange.Clear)
            ActorsIndex.Invalidate();
        return movies.Length;
    }
}

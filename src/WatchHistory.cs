using System.Text.Json.Serialization;

namespace MoaPlay;

internal enum WatchChange
{
    Hide, Show, Clear, Finish, Unseen
}
internal enum HistoryScope
{
    All, Watching, Hidden
}

public enum WatchState { Unseen, Watching, Completed, Rewatching }

public sealed partial class Movie
{
    // A legacy movie with a counted play but no position was previously treated as finished.
    // Keep play statistics independent from manual completion and from a short preview.
    public WatchState? ExplicitState { get; set; }
    public bool FinishedBefore { get; set; }
    [JsonIgnore] internal Preferences? Options { get; set; }
    [JsonIgnore] public bool HasPosition => double.IsFinite(Resume) && Resume >= 1 && (Duration <= 0 || Resume < Duration);
    [JsonIgnore]
    public WatchState ViewingState
    {
        get
        {
            if (ExplicitState is WatchState.Unseen or WatchState.Completed) return ExplicitState.Value;
            if (HasPosition)
            {
                int threshold = Options?.FinishPercent ?? 100;
                if (threshold is 90 or 95 or 98 && Duration > 0 && Resume >= Duration * (threshold / 100d))
                    return WatchState.Completed;
                return FinishedBefore ? WatchState.Rewatching : WatchState.Watching;
            }
            return ExplicitState == null && Plays > 0 ? WatchState.Completed : WatchState.Unseen;
        }
    }
    [JsonIgnore]
    internal string WatchLabel => ViewingState switch
    {
        WatchState.Watching => "보는 중",
        WatchState.Rewatching => "다시 보는 중",
        WatchState.Completed => "시청 완료",
        _ => "안 본 영상"
    };
    internal void TrackPosition(double position, bool end, bool hadFinished)
    {
        if (end)
        {
            FinishedBefore = true;
            ExplicitState = WatchState.Completed;
            Resume = 0;
        }
        else
        {
            if (position < 1 && hadFinished) return;
            Resume = position;
            FinishedBefore = hadFinished;
            ExplicitState = WatchState.Watching;
        }
        WatchedHere = true;
        HiddenFromWatching = false;
    }

    // This controls only membership of the Continue Watching shelf. Resume and
    // play counts deliberately remain independent, including after a restart.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool HiddenFromWatching
    {
        get; set;
    }
    [JsonIgnore] public bool OnWatchingList => InProgress && !HiddenFromWatching;
    [JsonIgnore] public bool HasHistory => FinishedBefore || ExplicitState == WatchState.Completed || Plays > 0 || LastPlayed.HasValue || Resume > 0 || WatchedHere || HiddenFromWatching || Scenes.Any(s => s.Plays > 0);

    internal bool CanChangeHistory(WatchChange change) => change switch
    {
        WatchChange.Hide => OnWatchingList,
        WatchChange.Show => HiddenFromWatching && InProgress,
        WatchChange.Clear => HasHistory,
        WatchChange.Finish => ViewingState != WatchState.Completed,
        WatchChange.Unseen => ViewingState != WatchState.Unseen || Resume > 0,
        _ => false
    };

    internal void ChangeHistory(WatchChange change)
    {
        HiddenFromWatching = change == WatchChange.Hide;
        if (change is WatchChange.Finish or WatchChange.Unseen)
        {
            FinishedBefore = change == WatchChange.Finish;
            ExplicitState = FinishedBefore ? WatchState.Completed : WatchState.Unseen;
            if (!FinishedBefore) Resume = 0;
            return;
        }
        if (change != WatchChange.Clear)
            return;
        FinishedBefore = false;
        ExplicitState = null;
        Plays = 0;
        if (Scenes.Any(x => x.Plays != 0)) Bookmarks = Scenes.Select(x => x with { Plays = 0 }).ToArray();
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
        bool forget = change is (WatchChange.Clear or WatchChange.Unseen or WatchChange.Hide) && QueueContains(movies.Select(m => m.Key));
        using var tx = db.BeginTransaction();
        foreach (var m in movies)
        {
            var copy = m.Copy();
            copy.ChangeHistory(change);
            Save(copy, tx);
        }
        if (forget) ClearQueue(tx);
        tx.Commit();
        if (forget) QueueForgotten();
        foreach (var m in movies)
            m.ChangeHistory(change);
        if (change == WatchChange.Clear)
            ActorsIndex.Invalidate();
        return movies.Length;
    }
}

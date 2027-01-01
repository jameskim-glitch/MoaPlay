using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using static MoaPlay.Ui;

namespace MoaPlay;

internal sealed partial record ListPlayback(string Name, ShelfItem[] Entries, int Index, bool Repeat = false, bool Shuffle = false)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public ShelfItem Current => Entries[Index];
    public ShelfItem[]? Natural { get; init; }
    public bool Parts { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    internal int Epoch { get; init; }
    internal bool Scenes => Entries.Length != 0 && Entries[0].Start.HasValue;
    internal ListPlayback Mix(bool keepCurrent)
    {
        // The played prefix is the actual navigation history. It is never
        // shuffled back into the future until a new repeat cycle begins.
        int fixedCount = keepCurrent ? LockedCount() : 0;
        if (Blocks?.Any(b => b.Parts) != true && !Parts)
        {
            var order = Entries.ToArray();
            Random.Shared.Shuffle(order.AsSpan(fixedCount));
            if (!keepCurrent && Index >= 0 && order.Length > 1 && order[0] == Current)
                (order[0], order[1]) = (order[1], order[0]);
            return this with { Entries = order, Index = keepCurrent ? Index : -1, Shuffle = true, Natural = Natural ?? Entries };
        }
        var groups = Units(Entries[fixedCount..]);
        Random.Shared.Shuffle(groups.AsSpan());
        if (!keepCurrent && Index >= 0 && groups.Length > 1 && groups[0].Contains(Current))
            (groups[0], groups[1]) = (groups[1], groups[0]);
        return this with { Entries = [.. Entries.Take(fixedCount), .. groups.SelectMany(x => x)],
            Index = keepCurrent ? Index : -1, Shuffle = true, Natural = Natural ?? Entries };
    }

    internal ListPlayback ToggleMix()
    {
        if (!Shuffle) return Mix(true);
        int locked = LockedCount();
        var remaining = Entries.Skip(locked).ToHashSet();
        var tail = (Natural ?? Entries).Where(remaining.Contains);
        return this with { Entries = [.. Entries.Take(locked), .. tail], Shuffle = false, Natural = null };
    }

    internal ListPlayback Edit(int from, int to)
    {
        if (from < 0 || from >= Entries.Length || from == Index || from == to ||
            to >= Entries.Length || to < -1 || to != -1 && (from < Index || to <= Index)) return this;
        if (to >= 0 && (Blocks != null || Parts)) return ShiftUnit(from, to);
        var entries = Entries.ToList();
        var item = entries[from];
        entries.RemoveAt(from);
        if (to >= 0) entries.Insert(to, item);
        return this with
        {
            Entries = [.. entries], Index = Index - (from < Index ? 1 : 0),
            Natural = to < 0 ? Natural?.Where(x => x != item).ToArray() : Natural
        };
    }

    internal ListPlayback NextUp(IEnumerable<ShelfItem> selection)
    {
        var incoming = selection.Distinct().Where(x => x != Current).ToArray();
        if (incoming.Length == 0 || incoming.Any(x => x.Start.HasValue != Scenes)) return this;
        if (Blocks != null) return AddUnits(incoming);
        var prior = Entries.Take(Index).Except(incoming).ToArray();
        ShelfItem[] Insert(ShelfItem[] original)
        {
            var rest = original.Except(incoming).ToList();
            rest.InsertRange(rest.IndexOf(Current) + 1, incoming);
            return [.. rest];
        }
        return this with { Entries = Insert(Entries), Index = prior.Length, Natural = Natural == null ? null : Insert(Natural) };
    }
}
internal enum AdvanceResult { Moved, Finished, Wait, Cancelled }

public partial class Shell
{
    internal void StartList(SmartList list, bool videosOnly = false)
    {
        var plan = Db.SmartOrder(list, videosOnly);
        BeginOrder(list.Shuffle ? plan.Mix(false) : plan);
    }

    internal void StartOrder(string name, IEnumerable<ShelfItem> entries, int at = 0, bool repeat = false, bool shuffle = false)
    {
        // Freeze the playing order. Live searches may change as soon as playback starts.
        var plan = new ListPlayback(name, entries.Distinct().ToArray(), at - 1, repeat) { Epoch = Db.QueueEpoch };
        BeginOrder(shuffle ? plan.Mix(false) : plan);
    }
    void BeginOrder(ListPlayback plan)
    {
        var result = MoveList(plan, 1);
        if (result == AdvanceResult.Finished) Toast("지금 재생할 수 있는 영상이나 장면이 없습니다.");
        if (result == AdvanceResult.Wait) Toast("진행 중인 작업을 마친 뒤 다시 시도하세요.");
    }
    internal bool HoldingList => switchingPlayer || HasPrompt || PlayerWindow?.HasPrompt == true ||
        importing != null || MaintenanceActive || RestartRequired || PendingInstall != null || PrivacyScreen.Hidden;

    internal AdvanceResult MoveList(ListPlayback plan, int direction, int? target = null, double? initial = null)
    {
        if (direction is not (1 or -1) || closing) return AdvanceResult.Cancelled;
        if (HoldingList) return AdvanceResult.Wait;
        int length = plan.Entries.Length;
        if (target.HasValue && (target.Value < 0 || target.Value >= length)) return AdvanceResult.Cancelled;
        int i = target.HasValue ? target.Value - direction : plan.Index;
        for (int tried = 0; tried < (target.HasValue ? 1 : length); tried++)
        {
            i += direction;
            if (i >= length || i < 0)
            {
                if (!plan.Repeat) break;
                if (direction > 0 && plan.Shuffle) plan = plan.Mix(false);
                i = direction > 0 ? 0 : length - 1;
            }
            var item = plan.Entries[i];
            bool Connected(Movie? m) => m != null && !m.NeedsFileCheck && m.DetachedFrom == null && File.Exists(m.FilePath);
            var film = Db.FindMovie(item.Key);
            if (!Connected(film))
            {
                if (plan.Block(item.Key) is not { Parts: false } versions) continue;
                film = versions.Keys.Select(Db.FindMovie).FirstOrDefault(Connected);
                if (film == null) continue;
                plan = plan.ReplaceVersion(item.Key, film.Key);
                item = plan.Entries[i];
            }
            if (film == null || item.Key != film.Key || !item.Playable(film)) continue;
            var next = plan with { Index = i };
            if (item.Start.HasValue && PlayerWindow is { } current && ReferenceEquals(current.Movie, film)
                && current.TryNextScene(next)) return AdvanceResult.Moved;
            OpenMovie(film, start: item.Start ?? (plan.Parts || plan.Block(item.Key)?.Parts == true ? tried == 0 ? initial ?? 0 : 0 : Pref.Resume && film.InProgress ? film.Resume : 0), playlist: next);
            return PlayerWindow?.PlayingList == next ? AdvanceResult.Moved : AdvanceResult.Cancelled;
        }
        return AdvanceResult.Finished;
    }
}

public partial class Viewer
{
    readonly Grid playlistBar = GridOf("a * a a a a a");
    internal ListPlayback? PlayingList { get; private set; }
    internal bool InTheater => IsTheater;
    bool listRunning, dueNext, advanceQueued, sceneSession;
    double? clipEnd;
    // Take one exact seek instead of rebuilding the window and decoder when
    // consecutive intervals belong to the same movie. If the engine declines
    // the property change, the caller opens a fresh player for the next entry.
    internal bool TryNextScene(ListPlayback next)
    {
        if (!sceneSession || PlayingList == null || engine?.Loaded != true || !initialized || closed ||
            HasPrompt || HasCaptionDraft || seeking || next.Current.Start is not double begin) return false;
        double stop = next.Current.Until(Movie);
        if (stop <= begin || !engine.Set("end", Media.Num(stop))) return false;
        double? oldEnd = clipEnd;
        double oldStart = start;
        start = begin;
        clipEnd = stop;
        ClearLoop(false);
        if (!SeekTo(begin))
        {
            start = oldStart;
            clipEnd = oldEnd;
            engine.Set("end", oldEnd.HasValue ? Media.Num(oldEnd.Value) : "none");
            return false;
        }
        dueNext = wasEnd = false;
        listRunning = true;
        Trail = new();
        view.Reset();
        ConfigureList(next);
        countOnPlay = next.Current;
        engine.Paused = false;
        Tell(next.Current.Mark(Movie)?.Name ?? "다음 장면");
        return true;
    }
    internal bool IsSceneSession => sceneSession;
    TextBlock? queueLabel;
    string queueText = "";

    internal void ConfigureList(ListPlayback? plan, int? selection = null)
    {
        bool fresh = PlayingList == null;
        if (plan == null && !fresh && Db.RememberQueue && PlayingList?.Epoch == Db.QueueEpoch)
            Db.DiscardQueue();
        PlayingList = plan;
        BindParts();
        DrawQueue(selection);
        playlistBar.Children.Clear();
        playlistBar.ShowIf(plan != null);
        if (plan == null)
        {
            dueNext = false;
            if (clipEnd.HasValue) engine?.Set("end", "none");
            clipEnd = null;
            return;
        }
        var entry = plan.Current;
        var mark = entry.Mark(Movie);
        if (fresh && entry.Start.HasValue)
        {
            sceneSession = true;
            UpdateVersions();
            countOnPlay = entry;
            clipEnd = entry.Until(Movie);
        }
        playlistBar.Put(IconBtn("playlist", "재생 대기열 열기 / 접기   Q", ToggleQueue, 30, Green).Space(0, 0, 6));
        queueText = $"{plan.Name}   ·   {plan.Index + 1:N0} / {plan.Entries.Length:N0}" +
            (mark == null ? plan.Parts ? "부" : "편" : $"장면   ·   {mark.Name}    {mark.Range}");
        queueLabel = playlistBar.Put(Txt(queueText, 13, Green, true).Space(0, 0, 8).Hint(queueText), 1);
        var prev = playlistBar.Put(IconBtn("left", "이전 영상   Ctrl+PageUp", () => SkipList(-1), 30), 2);
        var next = playlistBar.Put(IconBtn("right", "다음 영상   Ctrl+PageDown", () => SkipList(1), 30), 3);
        prev.IsEnabled = plan.Repeat || plan.Index > 0;
        next.IsEnabled = plan.Repeat || plan.Index + 1 < plan.Entries.Length;
        void Small(int col, string name, bool active, Action run)
        {
            playlistBar.Put(Btn(name, run, active ? "active" : "ghost", null, 29).Space(5), col).Padding = new(8, 2, 8, 2);
        }
        Small(4, plan.Repeat ? "전체 반복 중" : "전체 반복", plan.Repeat,
            () => ConfigureList(plan with { Repeat = !plan.Repeat }));
        Small(5, plan.Shuffle ? "섞기 해제" : "순서 섞기", plan.Shuffle, () => ConfigureList(plan.ToggleMix()));
        Small(6, "연속 재생 해제", true, () => ConfigureList(null));
        UpdatePendingLabel();
    }

    internal void InsertNext(IEnumerable<ShelfItem> entries)
    {
        if (PlayingList == null && !sceneSession)
            ConfigureList(new ListPlayback("현재 재생", [new(Movie.Key)], 0) { Epoch = Db.QueueEpoch });
        if (PlayingList is not { } current) return;
        var incoming = entries.Distinct().Where(e => e != current.Current).ToArray();
        if (incoming.Length == 0) { Tell("이미 재생 중인 항목입니다."); return; }
        if (incoming.Any(x => x.Start.HasValue != current.Scenes)) return;
        var updated = current.NextUp(incoming);
        if (updated == current) { Tell("현재 작품은 정한 순서대로 재생합니다."); return; }
        ConfigureList(updated, updated.Index + 1);
        Tell($"바로 다음에 {incoming.Length:N0}개 추가");
    }

    internal void SkipList(int direction)
    {
        if (PlayingList == null || HasPrompt || closed || shell.PlayerWindow != this) return;
        var result = shell.MoveList(PlayingList, direction);
        if (closed) return;
        if (result == AdvanceResult.Wait) Tell("진행 중인 작업을 마친 뒤 다시 시도하세요.");
        else if (result == AdvanceResult.Finished)
            Tell(direction > 0 ? "다음에 재생할 수 있는 영상이 없습니다." : "이전에 재생할 수 있는 영상이 없습니다.");
    }

    void UpdatePendingLabel()
    {
        if (queueLabel != null)
            queueLabel.Text = dueNext ? "다음 항목 대기 중   ·   창을 닫거나 작업을 마치면 이어집니다." : queueText;
    }

    void TrackListEnd(bool end, bool paused)
    {
        if (PlayingList is not { } plan) return;
        // Keep the intent until moving is possible. A dialog, a scan or a draft is
        // not the end of the list. A seek away from EOF invalidates the intent.
        if (!end)
        {
            listRunning = !paused;
            if (dueNext) { dueNext = false; UpdatePendingLabel(); }
            return;
        }
        if (!wasEnd && (listRunning || sceneSession) && !Looping)
        {
            dueNext = true;
            UpdatePendingLabel();
        }
        if (!dueNext || advanceQueued || HasPrompt || HasCaptionDraft || shell.HoldingList || Looping) return;
        advanceQueued = true;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            advanceQueued = false;
            if (closed || shell.PlayerWindow != this || PlayingList != plan || !dueNext || engine?.AtEnd != true ||
                HasPrompt || HasCaptionDraft || pendingSeek != null || seeking || Looping || shell.HoldingList) return;
            var result = shell.MoveList(plan, 1);
            if (closed || result == AdvanceResult.Wait) return;
            dueNext = false;
            UpdatePendingLabel();
            if (result == AdvanceResult.Finished)
            {
                ConfigureList(null);
                Tell("재생목록을 마쳤습니다.");
            }
        }));
    }
}

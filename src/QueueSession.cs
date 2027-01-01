using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Data.Sqlite;
using static MoaPlay.Ui;

namespace MoaPlay;

internal sealed record QueueCursor(string Key, int Index, double Position);
internal sealed record QueueSnapshot(ListPlayback Order, double Position, int Missing);
internal sealed record QueueChoice(bool Enabled);

public sealed partial class Library
{
    internal int QueueEpoch { get; private set; }
    internal bool RememberQueue { get; private set; }
    internal bool HasQueue { get; private set; }

    void ReadQueueChoice()
    {
        RememberQueue = Local<QueueChoice>("queue-choice")?.Enabled == true;
        HasQueue = RememberQueue && Local<QueueCursor>("queue-cursor") != null;
    }

    internal void SetQueueChoice(bool enabled)
    {
        UpdateWorkspace(tx =>
        {
            PutLocal("queue-choice", new QueueChoice(enabled), tx: tx);
            if (!enabled) ClearQueue(tx);
        });
        RememberQueue = enabled;
        if (!enabled) QueueForgotten();
    }

    internal bool QueueContains(IEnumerable<string> keys)
    {
        if (!HasQueue) return false;
        var affected = keys.ToHashSet();
        try { return Local<ListPlayback>("queue")?.Entries?.Any(e => e == null || affected.Contains(e.Key)) != false; }
        catch (JsonException) { return true; }
    }

    // Merge a rescan duplicate in the same transaction as the library records.
    // If both entries were queued, keep the current occurrence and its cursor.
    internal QueueSnapshot? RemapQueue(IReadOnlyDictionary<string, string> keys)
    {
        if (keys.Count == 0 || !HasQueue || ReadQueue() is not { } snapshot ||
            !snapshot.Order.Entries.Any(e => keys.ContainsKey(e.Key))) return null;
        var q = snapshot.Order;
        ShelfItem Map(ShelfItem e) => keys.TryGetValue(e.Key, out var key) ? e with { Key = key } : e;
        var item = Map(q.Current);
        var entries = q.Entries.Select(Map).Where((e, i) => i == q.Index || e != item).Distinct().ToArray();
        var order = q with
        {
            Entries = entries, Index = Array.IndexOf(entries, item),
            Natural = q.Natural?.Select(Map).Distinct().ToArray(),
            Blocks = q.Blocks?.Select(b => b with { Keys = b.Keys.Select(k => keys.GetValueOrDefault(k, k)).Distinct().ToArray() }).ToArray()
        };
        return snapshot with { Order = order };
    }

    internal void ClearQueue(SqliteTransaction tx)
    {
        DeleteLocal("queue", tx: tx);
        DeleteLocal("queue-cursor", tx: tx);
        DeleteLocal("merge-queue", tx: tx);
    }
    internal void QueueForgotten() { QueueEpoch++; HasQueue = false; }
    internal void DiscardQueue()
    {
        UpdateWorkspace(ClearQueue);
        QueueForgotten();
    }

    internal bool StoreQueue(ListPlayback order, double position, bool orderChanged)
    {
        if (!RememberQueue || order.Epoch != QueueEpoch || order.Entries.Length == 0 ||
            order.Index < 0 || order.Index >= order.Entries.Length || !double.IsFinite(position)) return false;
        UpdateWorkspace(tx =>
        {
            // Position checkpoints are small even for a very long queue.
            if (orderChanged || !HasQueue) PutLocal("queue", order, tx: tx);
            PutLocal("queue-cursor", new QueueCursor(order.Current.Key, order.Index, Math.Max(0, position)), tx: tx);
        });
        HasQueue = true;
        return true;
    }

    internal QueueSnapshot? ReadQueue()
    {
        if (!HasQueue || !RememberQueue) return null;
        try
        {
            var saved = Local<ListPlayback>("queue");
            var cursor = Local<QueueCursor>("queue-cursor");
            if (saved?.Entries == null || cursor == null || cursor.Index < 0 || cursor.Index >= saved.Entries.Length ||
                cursor.Index != saved.Index || saved.Current?.Key != cursor.Key) return null;
            var keep = new List<ShelfItem>();
            var unique = new HashSet<ShelfItem>();
            int before = 0;
            for (int i = 0; i < saved.Entries.Length; i++)
            {
                var e = saved.Entries[i];
                if (e?.Key == null || FindMovie(e.Key) is not { } m || saved.Scenes != e.Start.HasValue ||
                    !e.Playable(m) || !unique.Add(e)) continue;
                if (i < cursor.Index) before++;
                keep.Add(e);
            }
            if (keep.Count == 0) return null;
            int index = Math.Min(before, keep.Count - 1);
            var item = keep[index];
            Movie current = FindMovie(item.Key)!;
            double start = item.Start ?? 0;
            double end = item.Start.HasValue ? item.Until(current) : current.Duration;
            double at = saved.Current == item && cursor.Position >= start && (end <= 0 || cursor.Position < end)
                ? cursor.Position : start;
            var natural = saved.Natural?.Where(unique.Contains).Distinct().ToArray();
            var plan = saved with { Entries = [..keep], Index = index, Epoch = QueueEpoch,
                Natural = natural?.Length == keep.Count ? natural : null };
            return new(plan, at, saved.Entries.Length - keep.Count);
        }
        catch (JsonException) { return null; }
    }
}

public partial class Shell
{
    readonly Button queueResume = ActionBtn("playlist", "대기열 이어보기", null, "active", 33);
    void QueueStatus() => queueResume.ShowIf(Db.RememberQueue && Db.HasQueue && PlayerWindow == null);

    void ResumeQueue()
    {
        if (HoldingList) { Toast("진행 중인 작업을 마친 뒤 다시 시도하세요."); return; }
        var w = new Sheet(this, "지난 재생 대기열", 518);
        var snapshot = Db.ReadQueue();
        if (snapshot != null)
        {
            var q = snapshot.Order;
            var movie = Db.FindMovie(q.Current.Key)!;
            w.Body.Put(Head(q.Name, 17));
            w.Body.Put(Txt($"{q.Index + 1:N0} / {q.Entries.Length:N0}   ·   {Times.Clock(snapshot.Position)}부터 재생", 14, Green, true).Space(0, 10));
            w.Body.Put(Txt(q.Current.Describe(movie), 14, White, true, true).Space(0, 9));
            if (q.Scenes) w.Body.Put(Txt(movie.DisplayTitle, 13, Soft, false, true).Space(0, 6));
            if (snapshot.Missing > 0) w.Body.Put(Txt($"등록이 해제되거나 바뀐 항목 {snapshot.Missing:N0}개를 제외했습니다.", 13, Amber, false, true).Space(0, 10));
        }
        else w.Body.Put(Txt("저장된 목록에 재생할 항목이 없습니다.", 14, Soft));
        Action? after = null;
        w.Option("목록 지우기", () => { Db.DiscardQueue(); QueueStatus(); w.Finish(); }, false, "ghost");
        w.Option("닫기");
        if (snapshot != null) w.Option("이어보기", () =>
        {
            var plan = snapshot.Order;
            var film = Db.FindMovie(plan.Current.Key);
            if (film == null || !File.Exists(film.FilePath))
            {
                if (!Sheet.Confirm(w, "현재 영상을 찾을 수 없습니다", "지금 연결된 다음 항목으로 넘어갈까요?", "다음 항목")) return;
                after = () => { if (MoveList(plan, 1) != AdvanceResult.Moved) Toast("이어서 재생할 영상이 없습니다."); };
            }
            else after = () => OpenMovie(film, start: snapshot.Position, playlist: plan);
            w.Finish();
        }, true);
        w.ShowForm();
        after?.Invoke();
    }
}

public partial class Viewer
{
    ListPlayback? savedOrder;
    long checkpointDue;
    bool queueError;
    void CheckpointQueue(bool force)
    {
        if (PlayingList is not { } order || !Db.RememberQueue || historySuppressed || !initialized ||
            engine?.Loaded != true || seeking || order.Epoch != Db.QueueEpoch ||
            !force && savedOrder == order && Environment.TickCount64 < checkpointDue) return;
        try
        {
            double pos = pendingSeek ?? (engine.AtEnd ? order.Current.Start ?? 0 : engine.Time);
            if (Db.StoreQueue(order, pos, !ReferenceEquals(savedOrder, order))) savedOrder = order;
            checkpointDue = Environment.TickCount64 + 7000;
        }
        catch (Exception ex)
        {
            checkpointDue = Environment.TickCount64 + 30000;
            if (!queueError) { Paths.Log("queue", ex); Tell("재생 대기열을 저장하지 못했습니다."); }
            queueError = true;
        }
    }
}

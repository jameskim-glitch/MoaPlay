using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using static MoaPlay.Ui;

namespace MoaPlay;

internal sealed record ListPlayback(string Name, string[] Keys, int Index);

public partial class Shell
{
    internal void StartList(SmartList list)
    {
        // Freeze only the playing order. Finishing an unwatched movie can
        // immediately remove it from the live filter, or change its sort key.
        var keys = list.Movies(Db.Items).Where(m => !m.Unavailable).Select(m => m.Key).ToArray();
        if (!MoveList(new(list.Name, keys, -1), 1)) Toast("지금 재생할 수 있는 영상이 없습니다.");
    }

    internal bool MoveList(ListPlayback plan, int direction)
    {
        if (direction is not (1 or -1) || closing || switchingPlayer || HasPrompt || PlayerWindow?.HasPrompt == true ||
            importing != null || MaintenanceActive) return false;
        bool fullscreen = PlayerWindow?.InTheater == true;
        for (int i = plan.Index + direction; i >= 0 && i < plan.Keys.Length; i += direction)
        {
            if (Db.FindMovie(plan.Keys[i]) is not { } film || !File.Exists(film.FilePath)) continue;
            var next = plan with { Index = i };
            OpenMovie(film, start: Pref.Resume && film.InProgress ? film.Resume : 0, playlist: next);
            if (PlayerWindow is not { } player || player.PlayingList != next) return false;
            if (fullscreen && !player.InTheater) player.ToggleFullscreen();
            return true;
        }
        return false;
    }
}

public partial class Viewer
{
    readonly Grid playlistBar = GridOf("a * a a a");
    internal ListPlayback? PlayingList { get; private set; }
    internal bool InTheater => IsTheater;
    bool listRunning;

    internal void ConfigureList(ListPlayback? plan)
    {
        PlayingList = plan;
        playlistBar.Children.Clear();
        playlistBar.ShowIf(plan != null);
        if (plan == null) return;
        playlistBar.Put(Ui.Icon("playlist", 18, Green).Space(2, 0, 9));
        playlistBar.Put(Txt($"{plan.Name}   ·   {plan.Index + 1:N0} / {plan.Keys.Length:N0}편", 13, Green, true)
            .Space(0, 0, 8).Hint(plan.Name), 1);
        var prev = playlistBar.Put(IconBtn("left", "이전 영상   Ctrl+PageUp", () => SkipList(-1), 30), 2);
        var next = playlistBar.Put(IconBtn("right", "다음 영상   Ctrl+PageDown", () => SkipList(1), 30), 3);
        prev.IsEnabled = plan.Index > 0;
        next.IsEnabled = plan.Index + 1 < plan.Keys.Length;
        playlistBar.Put(Btn("연속 재생 해제", () => ConfigureList(null), "active", null, 29).Space(6), 4)
            .Padding = new(9, 2, 9, 2);
    }

    internal void SkipList(int direction)
    {
        if (PlayingList == null || HasPrompt || closed || shell.PlayerWindow != this) return;
        if (!shell.MoveList(PlayingList, direction) && !closed)
            Tell(direction > 0 ? "다음에 재생할 수 있는 영상이 없습니다." : "이전에 재생할 수 있는 영상이 없습니다.");
    }

    void TrackListEnd(bool end, bool paused)
    {
        if (PlayingList is not { } plan) return;
        bool advance = end && !wasEnd && listRunning && !Looping && !HasPrompt && !HasCaptionDraft;
        listRunning = !paused && !end;
        if (!advance) return;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (closed || shell.PlayerWindow != this || PlayingList != plan || engine?.AtEnd != true || HasPrompt ||
                HasCaptionDraft || pendingSeek != null || seeking || Looping) return;
            if (!shell.MoveList(plan, 1) && !closed)
            {
                ConfigureList(null);
                Tell("재생목록을 마쳤습니다.");
            }
        }));
    }
}

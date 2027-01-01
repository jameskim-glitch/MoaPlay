using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using static MoaPlay.Ui;

namespace MoaPlay;

public partial class Shell
{
    internal Viewer? PlayerWindow { get; private set; }
    bool switchingPlayer;
    readonly Button playerLink = ActionBtn("play", "재생 창", null, "active", 33);
    readonly StackPanel windowLinks = Row();

    void BuildWindowLinks()
    {
        windowLinks.HorizontalAlignment = HorizontalAlignment.Right;
        HeaderContent.Put(windowLinks.Space(0, 0, 9));
        windowLinks.Put(queueResume.Space(8));
        queueResume.Click += (_, _) => ResumeQueue();
        QueueStatus();
        windowLinks.Put(playerLink.Space(8));
        playerLink.ShowIf(false);
        playerLink.Click += (_, _) => PlayerWindow?.BringBack();
        Activated += RefreshAfterSwitch;
    }

    int activation;
    async void RefreshAfterSwitch(object? sender, EventArgs e)
    {
        if (PlayerWindow == null || switchingPlayer || closing) return;
        int pass = ++activation;
        // Reactivating the library can itself be a click on a rating, film
        // or menu. Do not destroy that control between mouse down and up.
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        while (pass == activation && IsActive && !closing && !HasPrompt &&
            (Mouse.LeftButton == MouseButtonState.Pressed || Mouse.RightButton == MouseButtonState.Pressed || Mouse.Captured != null))
            await Task.Delay(65);
        if (pass == activation && IsActive && PlayerWindow != null && !HasPrompt && !switchingPlayer &&
            !closing && importing == null && !selectingCaptions)
            Refresh(false);
    }

    bool ProtectedMovie(Movie movie)
    {
        if (Jobs.Applies(movie))
            Toast("자막 작업 목록에서 이 영상을 먼저 빼거나 작업을 마쳐 주세요.");
        else if (PlayerWindow?.Movie.Key == movie.Key)
            Toast("재생 창을 닫고 다시 시도해 주세요.");
        else return false;
        return true;
    }

    bool ClosePlayback()
    {
        if (PlayerWindow is not { } player) return true;
        if (player.HasPrompt) { player.BringBack(); return false; }
        player.Close();
        return PlayerWindow == null;
    }

    void ShowPlayback(Movie movie, bool captions, double? start, bool scenes, SceneMark? bookmark, ListPlayback? playlist, PlayerTransfer? transfer)
    {
        switchingPlayer = true;
        try
        {
            if (PlayerWindow is { } existing && (existing.HasPrompt ||
                existing.Movie == movie && start == null && bookmark == null && !scenes))
            {
                existing.BringBack();
                if (captions && !existing.HasPrompt) existing.RevealCaptions();
                return;
            }
            bool showQueue = playlist != null && PlayerWindow?.QueueOpen == true;
            var pose = playlist != null || transfer != null ? PlayerWindow?.SnapshotPlayer() : null;
            if (transfer == null && playlist != null && PlayerWindow is { } previous &&
                previous.Movie != movie && previous.PartsMap?.Any(p => p.Movie == movie) == true)
                transfer = new(previous.Trail, false);
            if (!ClosePlayback()) return;
            if (closing || !ReferenceEquals(Db.FindMovie(movie.Key), movie)) return;
            var player = new Viewer(this, movie, captions, start, scenes, bookmark);
            if (transfer != null) player.TakeTransfer(transfer);
            player.ConfigureList(playlist);
            player.PrepareEnvironment(pose, captions || scenes);
            PlayerWindow = player;
            QueueStatus();
            if (showQueue) player.ToggleQueue();
            playerLink.ShowIf(true);
            playerLink.Hint("재생 창으로 전환   ·   " + movie.DisplayTitle);
            player.Closed += (_, _) =>
            {
                if (PlayerWindow != player) return;
                PlayerWindow = null;
                playerLink.ShowIf(false);
                if (!switchingPlayer && !closing) Refresh(false);
            };
            // Ownership would keep playback above the library and hide it when the
            // library is minimized. Explicitly coordinate close and data lifetime instead.
            try { player.Show(); }
            catch
            {
                player.Close();
                throw;
            }
        }
        finally { switchingPlayer = false; }
    }
}

public partial class Viewer
{
    bool historySuppressed;

    internal void HistoryChanged(WatchChange change)
    {
        // A running clock or final save must not recreate just-cleared history.
        historySuppressed = change != WatchChange.Show;
        UpdateInfo();
    }

    internal void RevealCaptions()
    {
        if (engine != null) engine.Paused = true;
        if (IsTheater || !right.IsVisible) TogglePanel();
        else EnsureCaptionData();
    }

    internal void RebindAfterScan()
    {
        if (Db.FindMovie(Movie.Key) is not { } latest || !string.Equals(Movie.FilePath, latest.FilePath, StringComparison.OrdinalIgnoreCase))
            return;
        Movie = latest;
        UpdateInfo();
    }
}

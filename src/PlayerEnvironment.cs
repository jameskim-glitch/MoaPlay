using System.Windows;

namespace MoaPlay;

// Window coordinates belong to this PC. Archives do not move a user's monitor layout.
internal sealed record PlayerBounds(double X, double Y, double W, double H);
internal sealed record AudioPreference(string Lang, string Title, int Index);
internal sealed record PlayerEnvironment(PlayerBounds Normal, bool Maximized, bool Pinned, PlayerBounds? Mini,
    bool Theater, double Speed, double Zoom, double PanX, double PanY, AudioPreference? Audio);

public partial class Viewer
{
    readonly List<AudioPreference> tracksForPlayback = [];
    PlayerEnvironment? openingEnvironment;
    AudioPreference? wantedAudio;
    PlayerBounds? theaterBounds;
    bool loadingAudio;
    bool hadFinished;

    PlayerBounds CurrentBounds()
    {
        var r = WindowState == WindowState.Normal || RestoreBounds.IsEmpty ?
            new Rect(Left, Top, Width, Height) : RestoreBounds;
        return new(r.Left, r.Top, r.Width, r.Height);
    }

    internal PlayerEnvironment SnapshotPlayer()
    {
        var r = Mini ? new PlayerBounds(normal.Bounds.Left, normal.Bounds.Top, normal.Bounds.Width, normal.Bounds.Height) :
            IsTheater && theaterBounds != null ? theaterBounds : CurrentBounds();
        bool max = Mini ? normal.Maximized : IsTheater ? beforeMax : WindowState == WindowState.Maximized;
        return new(r, max, Mini ? normal.OnTop : Topmost, Mini ? CurrentBounds() : null,
            IsTheater, speeds.SelectedIndex < 0 ? 1 : SpeedValues[speeds.SelectedIndex], zoom, panX, panY, wantedAudio);
    }

    // Playlists always carry the current session. Starting another video from the
    // library uses the opt-in local snapshot only. The editor always opens full size.
    internal void PrepareEnvironment(PlayerEnvironment? snapshot, bool tools)
    {
        var env = snapshot ?? (Pref.RememberPlayer ? Db.Local<PlayerEnvironment>("playback-pose") : null);
        if (env?.Normal == null) return;
        openingEnvironment = env;
        wantedAudio = env.Audio;
        int index = Array.IndexOf(SpeedValues, env.Speed);
        if (index >= 0) speeds.SelectedIndex = index;
        if (tools) return;
        void ApplyBounds(PlayerBounds pos)
        {
            if (!double.IsFinite(pos.X + pos.Y + pos.W + pos.H) || pos.W < 1 || pos.H < 1) return;
            Width = Math.Clamp(pos.W, MinWidth, Math.Max(MinWidth, SystemParameters.VirtualScreenWidth));
            Height = Math.Clamp(pos.H, MinHeight, Math.Max(MinHeight, SystemParameters.VirtualScreenHeight));
            if (TestQuiet) return;
            WindowStartupLocation = WindowStartupLocation.Manual;
            var area = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            Left = Math.Clamp(pos.X, area.Left, Math.Max(area.Left, area.Right - Width));
            Top = Math.Clamp(pos.Y, area.Top, Math.Max(area.Top, area.Bottom - Height));
        }
        WindowState = WindowState.Normal;
        ApplyBounds(env.Normal);
        Topmost = env.Pinned;
        if (env.Maximized && !TestQuiet) WindowState = WindowState.Maximized;
        if (env.Mini is { } compact)
        {
            ToggleMini();
            ApplyBounds(compact);
        }
        else if (env.Theater) ToggleFullscreen();
    }
    void ApplyPicturePosition()
    {
        if (engine == null || openingEnvironment is not { } saved) return;
        zoom = Math.Clamp(saved.Zoom, 0, 3);
        engine.Set("video-zoom", Media.Num(zoom));
        Pan(saved.PanX, saved.PanY);
    }
    int AudioIndex()
    {
        if (wantedAudio is { } wanted)
        {
            // Do not substitute an unrelated language just because its track ID is the same.
            var candidates = tracksForPlayback.Where(t => t.Lang == wanted.Lang).ToList();
            var named = candidates.Where(t => t.Title == wanted.Title).ToList();
            if (named.Count > 0) candidates = named;
            if (candidates.Any(t => t.Index == wanted.Index)) return wanted.Index;
            if (candidates.Count != 0 && (wanted.Lang != "" || named.Count > 0 && wanted.Title != ""))
                return candidates[0].Index;
        }
        return Math.Max(0, audioIds.IndexOf(engine!.Get("aid")));
    }
}

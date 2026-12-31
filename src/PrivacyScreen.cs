using System.Windows;
using System.Windows.Input;
using static MoaPlay.Ui;

namespace MoaPlay;

internal sealed class PrivacyScreen : FrameWindow
{
    static PrivacyScreen? cover;
    readonly List<Window> windows = [];
    readonly Window? focus;
    internal static bool Hidden => cover != null;

    internal static void KeyDownPreview(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.H || Keyboard.Modifiers != (ModifierKeys.Control | ModifierKeys.Shift)) return;
        e.Handled = true;
        if (!e.IsRepeat) Toggle();
    }

    internal static void Toggle()
    {
        if (cover != null) { cover.Close(); return; }
        var shield = new PrivacyScreen();
        var open = Application.Current.Windows.OfType<Window>().Where(w => w.IsVisible && w != shield).ToArray();
        cover = shield;
        foreach (var shell in open.OfType<Shell>()) shell.Protect();
        foreach (var viewer in open.OfType<Viewer>()) viewer.Protect();
        foreach (var preview in open.OfType<ReviewScene>())
            preview.Protect();
        // Preserve owner order. Hide children before owners to avoid WPF's
        // automatic visibility propagation re-opening a previously hidden child.
        foreach (var window in open.Reverse())
        {
            if (!window.IsLoaded) continue;
            shield.windows.Insert(0, window);
            window.Hide();
        }
        shield.Show();
        shield.Activate();
    }

    PrivacyScreen() : base("모아플레이", true)
    {
        Width = 376;
        Height = 186;
        ShowInTaskbar = true;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        focus = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive);
#if AUDIT
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("MOAPLAY_TEST_ROOT")))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -8400;
            Top = -8000;
            ShowActivated = Topmost = false;
        }
#endif
        Stage.Put(Col(Txt("재생을 멈추고 화면을 숨겼습니다.", 15, White, true),
            Btn("화면 다시 열기    Ctrl+Shift+H", Close, "active", null, 38).Space(0, 15)).Space(23, 16, 23, 15));
        Closed += (_, _) =>
        {
            cover = null;
            if (Dispatcher.HasShutdownStarted) return;
            foreach (var window in windows)
            {
                if (Application.Current.Windows.Cast<Window>().Contains(window))
                    window.Show();
            }
            if (focus?.IsVisible == true) focus.Activate();
        };
    }
}

public partial class Shell
{
    internal void Protect()
    {
        if (Countdown != null) CancelPowerOff("화면을 숨겨 PC 종료 예약을 취소했습니다.");
        foreach (var tile in Tiles.Children.OfType<VideoTile>()) tile.StopPreview();
        foreach (var tile in Tiles.Children.OfType<BookmarkTile>()) tile.Frame.CancelPending();
    }
}

public partial class Viewer
{
    internal void Protect()
    {
        clickTimer.Stop();
        CancelDrag();
        HideSeekPreview();
        if (engine != null) engine.Paused = true;
        Mouse.OverrideCursor = null;
    }
}

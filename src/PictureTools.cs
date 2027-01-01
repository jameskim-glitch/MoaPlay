using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using static MoaPlay.Ui;

namespace MoaPlay;

internal sealed record Picture(double Brightness = 0, double Contrast = 0, double Saturation = 0,
    double Sharpness = 0, double Gamma = 0, bool Wheel = true)
{
    internal bool Apply(Player player) => player.Set("brightness", Media.Num(Brightness)) &
        player.Set("contrast", Media.Num(Contrast)) & player.Set("saturation", Media.Num(Saturation)) &
        player.Set("sharpen", Media.Num(Sharpness)) & player.Set("gamma", Media.Num(Gamma));
}

public partial class Viewer
{
    Picture picture = new();
    double zoom, panX, panY;
    Point? panOrigin;
    double oldX, oldY;
    bool moved;
    internal bool Mini { get; private set; }
    (Rect Bounds, bool Maximized, bool Panel, bool OnTop) normal;
    Grid normalTop = null!, miniTop = null!;
    Border miniBar = null!;
    TextBlock miniTime = null!;
    Button miniPlay = null!;

    void PictureControls(Grid top)
    {
        normalTop = top;
        var tools = Row();
        tools.Put(IconBtn("settings", "화면과 자막 설정   F7", ViewSettings, 33, Soft, 18));
        tools.Put(IconBtn("help", "재생 단축키   F1", PlaybackHelp, 33, Soft, 18));
        top.Put(tools.Space(2, 0, 6), 8);
        miniTop = HeaderContent.Put(GridOf("* a"));
        miniTop.Put(Txt("MoaPlay", 14, White, true).Space(12));
        miniTop.Put(Btn("원래 크기   F8", ToggleMini, "active", null, 29).Space(0, 0, 8), 1);
        var line = GridOf("a a * a");
        miniPlay = line.Put(IconBtn("play", "재생 / 일시정지", TogglePlay, 33, White, 18));
        line.Put(IconBtn("rewind", "5초 전", () => Step(-5), 30, Soft, 18), 1);
        miniTime = line.Put(Txt("", 12.5, Soft, true).Space(6), 2);
        line.Put(IconBtn("forward", "5초 후", () => Step(5), 30, Soft, 18), 3);
        miniBar = canvas.Put(Box(line, Bar, 0), 0, 1);
        miniTop.ShowIf(false);
        miniBar.ShowIf(false);
        picture = Db.Local<Picture>("picture") ?? new();
        screen.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (zoom <= .001 || e.ClickCount >= 2 || engine?.Loaded != true) return;
            clickTimer.Stop();
            panOrigin = e.GetPosition(screen);
            moved = false;
            oldX = panX;
            oldY = panY;
            screen.CaptureMouse();
            e.Handled = true;
        };
        screen.MouseMove += (_, e) =>
        {
            if (!panOrigin.HasValue || e.LeftButton != MouseButtonState.Pressed) return;
            var delta = e.GetPosition(screen) - panOrigin.Value;
            if (!moved && Math.Abs(delta.X) + Math.Abs(delta.Y) < 4) return;
            moved = true;
            double scale = Math.Pow(2, zoom);
            Pan(oldX + delta.X / Math.Max(1, screen.ActualWidth * scale),
                oldY + delta.Y / Math.Max(1, screen.ActualHeight * scale));
        };
        screen.MouseLeftButtonUp += (_, e) =>
        {
            if (panOrigin == null) return;
            panOrigin = null;
            screen.ReleaseMouseCapture();
            if (!moved) { clickTimer.Stop(); clickTimer.Start(); }
            e.Handled = true;
        };
        screen.LostMouseCapture += (_, _) => panOrigin = null;
        screen.MouseWheel += (_, e) =>
        {
            bool useZoom = Keyboard.Modifiers.HasFlag(ModifierKeys.Control) ||
                picture.Wheel && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
            if (useZoom) Zoom(zoom + Math.Sign(e.Delta) * .15);
            else ChangeVolume(e.Delta > 0 ? 5 : -5);
            e.Handled = true;
        };
        screen.MouseRightButtonUp += (_, e) => { ViewSettings(); e.Handled = true; };
    }

    void Pan(double x, double y)
    {
        double limit = (1 - Math.Pow(2, -zoom)) / 2;
        panX = Math.Clamp(x, -limit, limit);
        panY = Math.Clamp(y, -limit, limit);
        engine?.Set("video-pan-x", Media.Num(panX));
        engine?.Set("video-pan-y", Media.Num(panY));
    }
    internal void Zoom(double value)
    {
        if (engine?.Loaded != true) return;
        zoom = Math.Clamp(value, 0, 3);
        if (zoom < .001) zoom = 0;
        engine.Set("video-zoom", Media.Num(zoom));
        Pan(panX, panY);
        Tell($"화면 확대   {Math.Pow(2, zoom):P0}" + (zoom > 0 ? "   ·   드래그로 이동" : ""));
    }

    internal void ToggleMini()
    {
        if (HasPrompt) return;
        if (IsTheater) ToggleFullscreen();
        clickTimer.Stop();
        HideSeekPreview();
        CancelDrag();
        if (!Mini)
        {
            bool max = WindowState == WindowState.Maximized;
            Rect bounds = max ? RestoreBounds : new Rect(Left, Top, Width, Height);
            normal = (bounds, max, right.Visibility == Visibility.Visible, Topmost);
            WindowState = WindowState.Normal;
            queueDrawer.ShowIf(false);
            Mini = true;
            right.ShowIf(false);
            MinWidth = 328;
            MinHeight = 242;
            Width = 460;
            Height = 338;
            if (!TestQuiet)
            {
                var area = SystemParameters.WorkArea;
                Left = area.Right - Width - 24;
                Top = area.Bottom - Height - 24;
            }
            Topmost = true;
        }
        else
        {
            Mini = false;
            WindowState = WindowState.Normal;
            Topmost = normal.OnTop;
            MinWidth = 900;
            MinHeight = 610;
            if (!normal.Bounds.IsEmpty)
            {
                Left = normal.Bounds.Left;
                Top = normal.Bounds.Top;
                Width = normal.Bounds.Width;
                Height = normal.Bounds.Height;
            }
            if (normal.Maximized) WindowState = WindowState.Maximized;
            right.ShowIf(normal.Panel);
        }
        Caption.Height = Mini ? 38 : 53;
        miniTop.ShowIf(Mini);
        miniBar.ShowIf(Mini);
        normalTop.ShowIf(!Mini);
        transport.ShowIf(!Mini);
        FitPlayer();
    }

    internal void ViewSettings()
    {
        if (HasPrompt) return;
        var w = new Sheet(this, "화면과 자막 설정", 584);
        var actions = w.Body.Put(GridOf("* * *"));
        Action? open = null;
        void After(Action action) { open = action; w.Finish(); }
        actions.Put(Btn("자막 도구", () => After(SubtitleTools), "active", null, 36).Space(0, 0, 6));
        actions.Put(Btn(Mini ? "원래 크기" : "작은 화면   F8", () => After(ToggleMini), "active", null, 36).Space(0, 0, 6), 1);
        actions.Put(Btn("화면 확대 초기화", () => Zoom(0), "", null, 36), 2);
        var wheel = w.Body.Put(Check("휠로 확대하고 드래그로 이동", picture.Wheel).Space(0, 14));
        w.Body.Put(Txt("Ctrl+휠은 항상 확대, Shift+휠은 음량 조절입니다. Ctrl+0으로 배율과 위치를 초기화합니다.",
            12.5, Dim, false, true).Space(0, 6)).LineHeight = 19;
        w.Body.Put(Rule().Space(0, 14, 0, 14));
        var row = w.Body.Put(GridOf("* 206"));
        row.Put(Head("화질 보정", 17));
        var mode = row.Put(Combo(["사용자 지정", "기본값", "선명하게", "어두운 화면 보정", "부드럽게"]));
        Grid.SetColumn(mode, 1);
        var brightness = Adjuster(w.Body, "밝기", -100, 100, picture.Brightness);
        var contrast = Adjuster(w.Body, "명암", -100, 100, picture.Contrast);
        var color = Adjuster(w.Body, "채도", -100, 100, picture.Saturation);
        var sharpen = Adjuster(w.Body, "선명도", -1, 2, picture.Sharpness, .05);
        var gamma = Adjuster(w.Body, "감마", -100, 100, picture.Gamma);
        Picture Values() => new(brightness.Value, contrast.Value, color.Value, sharpen.Value, gamma.Value, wheel.IsChecked == true);
        bool preset = false;
        mode.SelectionChanged += (_, _) =>
        {
            if (mode.SelectedIndex <= 0) return;
            preset = true;
            var next = mode.SelectedIndex switch
            {
                2 => new Picture(1, 8, 6, .35), 3 => new Picture(6, 1, 0, .15, 14),
                4 => new Picture(0, -7, -3, -.15, 3), _ => new Picture()
            };
            brightness.Value = next.Brightness;
            contrast.Value = next.Contrast;
            color.Value = next.Saturation;
            sharpen.Value = next.Sharpness;
            gamma.Value = next.Gamma;
            preset = false;
        };
        foreach (var slider in new[] { brightness, contrast, color, sharpen, gamma }) slider.ValueChanged += (_, _) =>
        {
            if (!preset) mode.SelectedIndex = 0;
            if (engine != null) Values().Apply(engine);
        };
        bool saved = false;
        w.Body.Put(Txt("슬라이더를 움직이면 현재 영상에 미리 적용됩니다. 저장하면 다음 영상에도 적용됩니다.",
            13, Soft, false, true).Space(0, 14));
        w.Option("취소");
        w.Option("설정 저장", () =>
        {
            var values = Values();
            if (engine != null && !values.Apply(engine)) { w.Warn("재생 엔진이 일부 설정을 적용하지 못했습니다."); return; }
            Db.PutLocal("picture", values);
            picture = values;
            saved = true;
            w.Finish();
        }, true);
        w.ShowForm();
        if (!saved && engine != null) picture.Apply(engine);
        open?.Invoke();
    }
}

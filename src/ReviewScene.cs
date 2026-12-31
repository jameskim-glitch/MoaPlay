using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using static MoaPlay.Ui;

namespace MoaPlay;

// A short preview never seeks the main player, records a play, or moves the
// library's resume position. Use the same audio stream, volume and mute state.
internal sealed class ReviewScene : FrameWindow
{
    internal Player? Engine { get; private set; }
    internal int RowIndex { get; private set; }
    bool protectedPause;
    internal void Protect()
    {
        protectedPause = true;
        if (Engine != null) Engine.Paused = true;
    }
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(45) };
    internal ReviewScene(TranslationCompare owner, Viewer viewer, ReviewDraft draft, int initial, int[] concerns)
        : base("대사 장면 재생")
    {
        RowIndex = initial;
        Owner = owner;
        ShowInTaskbar = false;
        Width = Math.Min(830, SystemParameters.WorkArea.Width - 40);
        Height = Math.Min(687, SystemParameters.WorkArea.Height - 40);
        MinWidth = Math.Min(620, Width);
        MinHeight = Math.Min(460, Height);
        if (viewer.TestQuiet)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -8400;
            Top = -8000;
            ShowActivated = false;
        }
        HeaderContent.Put(Head("대사 장면 재생", 15).Space(16));
        var area = Stage.Put(GridOf("*", "* a a a").Space(14, 10, 14, 14));
        var host = new VideoHost { Focusable = false };
        area.Put(host);
        var pair = area.Put(Col().Space(8, 11, 8, 9), 0, 1);
        var source = pair.Put(Txt("", 15, Soft, false, true));
        var target = pair.Put(Txt("", 18, White, true, true).Space(0, 5));
        source.MaxHeight = target.MaxHeight = 68;
        var state = area.Put(Txt("", 13, Green, true, true).Space(8, 0, 8, 9), 0, 2);
        var tools = area.Put(GridOf("a a * a a"), 0, 3);
        var repeat = tools.Put(Check("앞뒤 3초 포함 반복", false));
        var play = tools.Put(Btn("다시 듣기", null, "active", null, 34).Space(12), 1);
        var next = tools.Put(Btn("다음 의심 대사", null, "", null, 34), 3);
        next.IsEnabled = concerns.Any(n => n != initial);
        tools.Put(Btn("검수로 돌아가기", Close, "primary", null, 34).Space(7), 4);
        bool ready = false, seeking = false;
        double begin = 0, stop = 0;
        void Cue()
        {
            var line = draft.Source[RowIndex];
            begin = Math.Max(0, line.Start + viewer.Movie.SubDelay - 3);
            stop = Math.Max(begin + .05, line.End + viewer.Movie.SubDelay);
            source.Text = line.Text;
            target.Text = draft.Final(RowIndex);
            source.Hint(source.Text);
            target.Hint(target.Text);
            state.Text = $"{RowIndex + 1:N0}번   ·   {line.Range}    앞 3초부터 재생";
        }
        void Replay()
        {
            if (Engine is not { Loaded: true } mpv) return;
            Cue();
            protectedPause = false;
            seeking = mpv.Seek(begin);
            mpv.Paused = false;
        }
        play.Click += (_, _) => Replay();
        next.Click += (_, _) =>
        {
            if (concerns.Length == 0) return;
            RowIndex = concerns.FirstOrDefault(n => n > RowIndex, concerns[0]);
            Replay();
        };
        repeat.Click += (_, _) => { if (repeat.IsChecked == true) Replay(); };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Close(); e.Handled = true; }
            if (e.Key == Key.Space && Engine != null) { protectedPause = false; Engine.Paused = !Engine.Paused; e.Handled = true; }
        };
        Cue();
        string audio = viewer.engine?.Get("aid") ?? "";
        timer.Tick += (_, _) =>
        {
            if (Engine is not { } mpv) return;
            mpv.Pump();
            if (mpv.Error.Length > 0) { state.Text = mpv.Error; timer.Stop(); return; }
            if (!mpv.Loaded) return;
            if (PrivacyScreen.Hidden) { mpv.Paused = true; return; }
            if (!ready)
            {
                ready = true;
                if (int.TryParse(audio, out _)) mpv.Set("aid", audio);
                mpv.Set("sub-visibility", "no");
                mpv.Paused = protectedPause;
            }
            if (protectedPause) return;
            if (seeking)
            {
                if (mpv.Get("seeking") == "yes") return;
                seeking = false;
            }
            bool loop = repeat.IsChecked == true;
            if (!mpv.AtEnd && mpv.Time < stop + (loop ? 3 : .15)) return;
            if (loop) Replay();
            else mpv.Paused = true;
        };
        Loaded += (_, _) =>
        {
            try
            {
                if (Engine != null) return;
                Engine = new(host.Handle, viewer.TestQuiet);
                Engine.Set("volume", Media.Num(viewer.Db.Settings.Volume));
                Engine.Set("mute", viewer.Db.Settings.Muted ? "yes" : "no");
                Engine.Open(viewer.Movie.FilePath, begin, true);
                timer.Start();
            }
            catch (Exception ex) { state.Text = ex.Message; }
        };
        Closed += (_, _) => { timer.Stop(); Engine?.Dispose(); Engine = null; };
    }
}

internal sealed partial class TranslationCompare
{
    void Listen(int line)
    {
        if (Draft == null || Busy || Owner is not Viewer viewer || HasPrompt) return;
        if (viewer.engine != null) viewer.engine.Paused = true;
        var concerns = Concerns();
        var scene = new ReviewScene(this, viewer, Draft, line, concerns);
        scene.ShowForm();
        if (Dispatcher.HasShutdownStarted || !IsVisible) return;
        lastLine = scene.RowIndex;
        if (!scope.Contains(lastLine)) Filter!.SelectedIndex = All;
        page = Math.Max(0, Array.IndexOf(scope, lastLine)) / PageSize;
        Preview();
        int index = Array.IndexOf(VisibleRows, lastLine);
        if (index >= 0) ((Border)rows.Children[index]).BringIntoView();
        SaveDraft();
    }
}

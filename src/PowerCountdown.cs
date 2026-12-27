using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using static MoaPlay.Ui;

namespace MoaPlay;

// Independent of the queue and library: the cancellation button must remain
// reachable even if those windows are closed or minimized.
internal sealed class PowerCountdown : FrameWindow
{
    internal const int Seconds = 60;
    internal int Remaining { get; private set; } = Seconds;
    internal int BatchId { get; }
    readonly DispatcherTimer timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
    readonly TextBlock time = Txt("", 25, Amber, true);
    readonly ProgressBar bar = new() { Maximum = Seconds, Height = 5, Foreground = Paint(Amber), Background = Paint(Line), BorderThickness = new(0) };
    internal readonly Button CancelButton;
    readonly Action<PowerCountdown> inspect;

    internal PowerCountdown(BatchEnd batch, Action<PowerCountdown> check) : base("모아플레이  ·  PC 자동 종료", true)
    {
        inspect = check;
        BatchId = batch.Id;
        Width = 490;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
#if AUDIT
        ShowActivated = ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = -8400;
        Top = -8000;
#else
        ShowInTaskbar = Topmost = true;
#endif
        var body = Stage.Put(Col().Space(24, 16, 24, 24));
        body.Put(Txt("일괄 자막 작업을 마쳤습니다", 15, Green, true));
        var summary = body.Put(Txt(batch.Summary, 13, Soft, false, true).Space(0, 7));
        summary.LineHeight = 20;
        var status = Col(Row(Ui.Icon("power", 28, Amber).Space(0, 0, 12), time), bar.Space(0, 17, 0, 2));
        body.Put(Box(status, "#2C271E", 10, "#695538", 18).Space(0, 18));
        body.Put(Txt("다른 앱에서 작업 중인 문서를 저장하세요.\n이 창을 닫거나 Esc를 누르면 PC 종료가 취소됩니다.",
            14, Soft, false, true).Space(0, 15)).LineHeight = 22;
        CancelButton = body.Put(Btn("PC 종료 취소", Close, "primary", null, 42).Space(0, 19));
        CancelButton.IsDefault = true;
        AutomationProperties.SetName(CancelButton, "PC 종료 취소");
        Display();
        timer.Tick += Tick;
        Loaded += (_, _) => { if (IsVisible) timer.Start(); };
        Closed += (_, _) => { timer.Stop(); timer.Tick -= Tick; };
    }

    void Display()
    {
        time.Text = $"{Remaining}초 후 PC 종료";
        Title = $"모아플레이  ·  {time.Text}";
        bar.Value = Remaining;
    }

    // Count delivered seconds instead of comparing wall-clock timestamps.
    // A clock change or a suspended dispatcher cannot skip the warning period.
    void Tick(object? sender, EventArgs e)
    {
        if (Remaining == 0) return;
        if (!IsVisible || WindowState == WindowState.Minimized)
        {
            timer.Stop();
            inspect(this);
            return;
        }
        Remaining--;
        Display();
        if (Remaining == 0) timer.Stop();
        inspect(this);
    }

#if AUDIT
    internal void Advance(int seconds)
    {
        for (int i = 0; i < seconds; i++) Tick(null, EventArgs.Empty);
    }
#endif
}

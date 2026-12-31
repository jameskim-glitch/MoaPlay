using System.Windows;
using System.Windows.Controls;
using static MoaPlay.Ui;

namespace MoaPlay;

// A cancellable local analysis owned by one dialog. Heavy decoding never
// blocks the dispatcher and a closed or superseded window cannot publish.
internal sealed class AnalysisPanel
{
    internal readonly Sheet Window;
    internal readonly StackPanel Result = Col();
    internal readonly TextBlock State;
    readonly ProgressBar progress;
    readonly Button close;
    CancellationTokenSource? current;
    internal bool Busy => current != null;

    internal AnalysisPanel(Window owner, string title, string help, double width = 610)
    {
        Window = new Sheet(owner, title, Math.Min(width, SystemParameters.WorkArea.Width - 38));
        Window.Body.Put(Txt(help, 14, Soft, false, true)).LineHeight = 22;
        State = Window.Body.Put(Txt("", 13, Green, true, true).Space(0, 14));
        progress = Window.Body.Put(new ProgressBar { Minimum = 0, Maximum = 1, Height = 5, Background = Paint(Line),
            Foreground = Paint(Green), BorderThickness = new(0) }.Space(0, 9, 0, 2));
        progress.ShowIf(false);
        Window.Body.Put(Result.Space(0, 9));
        close = Window.Option("닫기");
        Window.Closed += (_, _) =>
        {
            var active = current;
            current = null;
            if (active != null) _ = active.CancelAsync();
        };
    }

    internal async Task Run<T>(string action, Func<IProgress<double>, CancellationToken, Task<T>> work, Action<T> done)
    {
        if (Busy || !Window.IsVisible) return;
        using var job = new CancellationTokenSource();
        current = job;
        Result.Children.Clear();
        progress.Value = 0;
        progress.ShowIf(true);
        close.Content = "분석 중지";
        State.Text = action + "…";
        State.Foreground = Paint(Green);
        var report = new Progress<double>(value =>
        {
            if (current != job) return;
            progress.Value = Math.Clamp(value, 0, 1);
            State.Text = $"{action}   ·   {progress.Value:P0}";
        });
        try
        {
            var result = await Task.Run(() => work(report, job.Token), job.Token);
            if (current == job && Window.IsVisible) done(result);
        }
        catch (Exception ex)
        {
            if (current != job) return;
            State.Foreground = Paint(Amber);
            State.Text = ex switch
            {
                OperationCanceledException => "파일을 읽는 시간이 길어 분석을 멈췄습니다. 저장 위치를 확인하세요.",
                InvalidDataException or IOException => ex.Message,
                _ => "이 영상을 분석하지 못했습니다. 영상과 엔진 파일을 확인하세요."
            };
            Paths.Log("analysis", ex);
        }
        finally
        {
            if (current == job)
            {
                current = null;
                close.Content = "닫기";
                progress.ShowIf(false);
            }
        }
    }
}

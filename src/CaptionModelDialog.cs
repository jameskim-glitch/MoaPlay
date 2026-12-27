using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using static MoaPlay.Ui;

namespace MoaPlay;

internal sealed class CaptionModelDialog
{
    readonly Sheet window;
    readonly List<(CaptionModel Model, Button Action, TextBlock State)> rows = [];
    readonly Button cancel, close;
    readonly TextBlock activity;
    readonly ProgressBar meter;
    readonly ModelDownload downloader;
    CancellationTokenSource? active;
    bool closing;

    internal static void Show(Window owner) => new CaptionModelDialog(owner, new()).window.ShowDialog();

    internal CaptionModelDialog(Window owner, ModelDownload downloader)
    {
        this.downloader = downloader;
        window = new Sheet(owner, "자막 모델 관리", 560);
        window.Body.Put(Txt("사용할 모델만 선택해 받으세요", 18, White, true));
        window.Body.Put(Txt("앱에 포함된 Whisper turbo로 기본 인식과 정밀 인식을 모두 쓸 수 있습니다.",
            13, Soft, false, true).Space(0, 7, 0, 5)).LineHeight = 21;
        foreach (var model in new[] { CaptionModels.Tri, CaptionModels.Large, CaptionModels.Hy })
        {
            var row = GridOf("* a");
            var info = row.Put(Col().Space(0, 0, 9));
            info.Put(Txt(model.Name, 15, White, true));
            info.Put(Txt(model.Description, 13, Soft, false, true).Space(0, 5));
            var state = info.Put(Txt("", 13, Dim, false, true).Space(0, 6));
            var action = row.Put(Btn("받기", async () => await Run(model), "active", 84, 35), 1);
            rows.Add((model, action, state));
            window.Body.Put(Box(row, Card, 11, Line, 15).Space(0, 10));
        }
        meter = window.Body.Put(new ProgressBar { Minimum = 0, Maximum = 1, Height = 5,
            Foreground = Paint(Green), Background = Paint(Line), BorderThickness = new(0) }.Space(0, 18));
        activity = window.Body.Put(Txt("", 13, Green, true, true).Space(0, 10));
        var hint = window.Body.Put(Txt("받기를 누르면 Hugging Face에서 앱의 Engine 폴더로 내려받습니다.\n영상과 대사는 이 PC에서만 처리합니다.",
            13, Soft, false, true).Space(0, 14));
        hint.LineHeight = 20;
        cancel = window.Option("중지", () => active?.Cancel());
        close = window.Option("닫기");
        window.Closing += (_, e) =>
        {
            if (active == null) return;
            closing = e.Cancel = true;
            active.Cancel();
        };
        Refresh();
    }

    void Refresh()
    {
        foreach (var (model, action, state) in rows)
        {
            bool ready = model.Installed, exists = File.Exists(model.Local);
            state.Text = $"{model.DisplaySize}   ·   " + (ready ? "설치됨" : exists ? "기존 파일의 크기가 다릅니다" : "설치 안 됨");
            state.Foreground = Paint(ready ? Green : exists ? Amber : Dim);
            action.Content = exists ? "검증" : "받기";
            action.Hint(model.Name + " " + action.Content);
            action.IsEnabled = active == null;
        }
        meter.ShowIf(active != null);
        cancel.ShowIf(active != null);
        close.ShowIf(active == null);
        activity.ShowIf(activity.Text.Length > 0);
    }

    async Task Run(CaptionModel model)
    {
        if (active != null) return;
        bool verify = File.Exists(model.Local);
        using var op = new CancellationTokenSource();
        active = op;
        window.Warn("");
        meter.Value = 0;
        meter.IsIndeterminate = true;
        activity.Text = model.Name + (verify ? " 검증 중" : " 다운로드 준비 중");
        Refresh();
        try
        {
            if (verify)
                await ModelDownload.Verify(model, Paths.Tools, op.Token);
            else
            {
                var progress = new Progress<long>(n =>
                {
                    if (active != op || op.IsCancellationRequested) return;
                    meter.IsIndeterminate = false;
                    meter.Value = (double)n / model.Size;
                    activity.Text = $"{model.Name}   ·   {n / 1e9:0.00} / {model.DisplaySize}   ·   {meter.Value:P0}";
                });
                await downloader.Fetch(model, Paths.Tools, progress, op.Token);
            }
            activity.Text = model.Name + (verify ? " 파일이 배포본과 일치합니다." : " 설치 완료   ·   자동 자막에서 선택할 수 있습니다.");
        }
        catch (Exception ex)
        {
            activity.Text = "";
            if (op.IsCancellationRequested) activity.Text = verify ? "검증을 중지했습니다." : "다운로드를 중지했습니다.";
            else window.Warn(ex switch
            {
                InvalidDataException data => data.Message,
                OperationCanceledException or HttpRequestException or HttpIOException or EndOfStreamException =>
                    "모델을 받지 못했습니다. 인터넷 연결을 확인하고 다시 시도하세요.",
                UnauthorizedAccessException => "앱 폴더에 쓸 권한이 없습니다. 쓰기 가능한 폴더에서 실행해 주세요.",
                _ => "파일의 위치와 사용 가능한 디스크 공간을 확인해 주세요."
            });
        }
        finally
        {
            active = null;
            Refresh();
            if (closing) window.Close();
        }
    }
}

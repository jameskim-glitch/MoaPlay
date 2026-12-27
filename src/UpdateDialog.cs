using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using static MoaPlay.Ui;

namespace MoaPlay;

internal sealed class UpdateDialog
{
    internal Sheet Window { get; }
    internal UpdateInstaller? Installer { get; private set; }
    readonly Shell shell;
    readonly UpdateFeed feed;
    readonly string root;
    readonly TextBlock status = Txt("새 버전을 확인하고 있습니다", 19, White, true, true);
    readonly TextBlock detail = Txt("", 13, Soft, false, true);
    readonly TextBlock current = Txt("", 12, Soft);
    readonly StackPanel notes = Col(), summary = Col(), files = Col();
    readonly ProgressBar meter = new() { Minimum = 0, Maximum = 1, Height = 5, Foreground = Paint(Green),
        Background = Paint(Line), BorderThickness = new(0) };
    readonly CheckBox automatic;
    readonly Button check, install, stop, close;
    CancellationTokenSource? running;
    bool closeAfter;
    UpdateRelease? latest;
    UpdatePlan? plan;

    public UpdateDialog(Shell shell, Window owner, UpdateFeed feed, string root)
    {
        this.shell = shell;
        this.feed = feed;
        this.root = root;
        Window = new Sheet(owner, "앱 업데이트", 588);
        var card = Window.Body.Put(Box(null, Card, 12, Line, 18));
        var panel = Col();
        card.Child = panel;
        var version = panel.Put(GridOf("* a"));
        version.Put(Row(Logo(23).Space(0, 0, 9), Txt($"MoaPlay  {UpdateFeed.Installed}", 15, Green, true)));
        version.Put(Txt("Windows  x64", 12, Dim), 1);
        panel.Put(status.Space(0, 16, 0, 6));
        panel.Put(detail);
        panel.Put(meter.Space(0, 14, 0, 8));
        panel.Put(current);
        Window.Body.Put(notes);
        ReleaseNotes.Preview(Window, notes, shell.Announced);
        Window.Body.Put(summary);
        Window.Body.Put(files);
        Window.Body.Put(Rule().Space(0, 20, 0, 17));
        automatic = Window.Body.Put(Check("시작할 때와 실행 중 12시간마다 새 버전 확인", shell.AutoUpdates));
        automatic.Click += (_, _) => shell.SetAutomatic(automatic.IsChecked == true);
        Window.Body.Put(Txt("GitHub에서 정식 버전만 확인합니다. 영상 목록과 경로는 보내지 않습니다.", 13, Soft, false, true).Space(0, 8));
        Window.Body.Put(Btn("GitHub 릴리스 보기  ↗", OpenRelease, "ghost", null, 32).Space(0, 7).At(HorizontalAlignment.Left));
        close = Window.Option("닫기");
        stop = Window.Option("중지", () => running?.Cancel());
        check = Window.Option("다시 확인", async () => await Inspect());
        install = Window.Option("다운로드 후 다시 시작", async () => await Install(), true);
        install.ShowIf(false);
        Window.Closing += (_, e) =>
        {
            if (running == null) return;
            closeAfter = true;
            e.Cancel = true;
            running.Cancel();
        };
        Window.Loaded += async (_, _) => await Inspect();
    }

    static string Size(long bytes) => bytes switch
    {
        >= 1073741824 => $"{bytes / 1073741824d:0.##} GB",
        >= 1048576 => $"{bytes / 1048576d:0.##} MB",
        >= 1024 => $"{bytes / 1024d:0.#} KB",
        _ => $"{bytes} B"
    };
    void OpenRelease()
    {
        try
        {
            string url = latest?.Url ?? UpdateFeed.Site + "/releases/latest";
            using var browser = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch { Window.Warn("브라우저를 열 수 없습니다. GitHub에서 jameskim-glitch/MoaPlay를 검색해 주세요."); }
    }
    void Busy(bool busy)
    {
        close.ShowIf(!busy);
        stop.ShowIf(busy);
        check.ShowIf(!busy);
        install.ShowIf(!busy && plan is { Changes.Length: > 0 });
        automatic.IsEnabled = !busy || !shell.MaintenanceActive;
        meter.ShowIf(busy);
        current.ShowIf(busy);
        meter.IsIndeterminate = busy;
        current.Text = "";
    }
    void Info(string message, string text, string color = White)
    {
        status.Text = message;
        status.Foreground = Paint(color);
        detail.Text = text;
    }
    void Failed(Exception error, bool cancelled)
    {
        string message = error switch
        {
            OperationCanceledException when cancelled => "설치된 파일은 그대로입니다. 다시 확인할 수 있습니다.",
            OperationCanceledException => "서버 응답이 늦습니다. 잠시 후 다시 시도해 주세요.",
            HttpRequestException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests } =>
                "GitHub에서 요청을 일시적으로 제한했습니다. 나중에 다시 확인해 주세요.",
            HttpRequestException => "GitHub에 연결할 수 없습니다. 인터넷 연결을 확인하고 다시 시도해 주세요.",
            UnauthorizedAccessException => "설치 폴더에 쓸 수 없습니다. 쓰기 가능한 일반 폴더에서 다시 시도해 주세요.",
            InvalidDataException e when e.Message.Length > 0 => e.Message,
            IOException => "파일을 열 수 없습니다. 사용 중인 파일과 디스크 여유 공간을 확인해 주세요.",
            JsonException or KeyNotFoundException or InvalidOperationException => "릴리스의 파일 정보를 확인할 수 없습니다. GitHub의 설치 안내를 확인해 주세요.",
            _ => "업데이트를 진행할 수 없습니다. GitHub의 설치 안내를 확인해 주세요."
        };
        Info(cancelled ? "업데이트를 중지했습니다" : "업데이트를 계속할 수 없습니다", message, cancelled ? Soft : Amber);
    }
    void Finish()
    {
        running = null;
        Busy(false);
        if (closeAfter || Installer != null) Window.Close();
    }
    IProgress<UpdateProgress> Reports(CancellationTokenSource operation) => new Progress<UpdateProgress>(p =>
    {
        if (running != operation || operation.IsCancellationRequested) return;
        meter.IsIndeterminate = false;
        meter.Value = p.Total == 0 ? (double)p.Index / p.Count : (double)p.Bytes / p.Total;
        current.Text = $"{p.Index} / {p.Count}   ·   {p.Path}";
        if (p.Total > 0) detail.Text = $"{Size(p.Bytes)} / {Size(p.Total)}   ·   {meter.Value:P0}";
    });
    async Task Inspect()
    {
        if (running != null) return;
        using var operation = new CancellationTokenSource();
        var token = operation.Token;
        running = operation;
        plan = null;
        latest = null;
        files.Children.Clear();
        summary.Children.Clear();
        Window.Warn("");
        Busy(true);
        Info("새 버전을 확인하고 있습니다", "GitHub에서 최신 정식 릴리스를 찾는 중입니다.");
        try
        {
            latest = await feed.Check(token);
            token.ThrowIfCancellationRequested();
            shell.ShowRelease(latest);
            ReleaseNotes.Preview(Window, notes, shell.Announced);
            if (latest.Version <= UpdateFeed.Installed)
            {
                Info("최신 버전을 사용 중입니다", $"마지막 확인   {DateTime.Now:yyyy. MM. dd.  HH:mm}", Green);
                return;
            }
            Info($"{latest.Version} 버전을 사용할 수 있습니다", "설치 폴더에서 변경된 파일을 찾고 있습니다.");
            var progress = Reports(operation);
            var result = await Task.Run(() => feed.Plan(root, latest, progress, token), token);
            token.ThrowIfCancellationRequested();
            UpdateInstaller.RequireVersion(result);
            plan = result;
            Info($"{latest.Version} 버전으로 업데이트", $"바뀐 파일과 누락된 파일 {plan.Changes.Length}개만 받습니다.", Green);
            DisplayPlan(plan);
        }
        catch (Exception e) { Failed(e, token.IsCancellationRequested); }
        finally { Finish(); }
    }
    void DisplayPlan(UpdatePlan result)
    {
        var stats = summary.Put(GridOf("* * *").Space(0, 20, 0, 18));
        void Stat(int index, string title, string value, string color) =>
            stats.Put(Col(Txt(title, 13, Soft), Txt(value, 19, color, true).Space(0, 5)), index);
        Stat(0, "다운로드", Size(result.Transfer), Green);
        Stat(1, "그대로 쓰는 파일", $"{result.Unchanged}개", White);
        Stat(2, "절약할 전송량", Size(result.Saved), White);
        var list = Col();
        foreach (var c in result.Changes)
        {
            var row = list.Put(GridOf("* a").Space(0, 3, 0, 3));
            row.Put(Txt(c.File.Path, 13, Soft).Hint(c.File.Path).Space(0, 0, 12));
            row.Put(Txt(Size(c.File.CompressedSize), 13, White), 1);
        }
        var scroll = Scroll(list);
        scroll.MaxHeight = 144;
        files.Put(Box(scroll, Bg, 9, Line, 12));
        files.Put(Txt("다운로드를 마치면 파일을 검증하고 앱을 다시 엽니다. 영상과 외부 자막, 시청 기록은 유지됩니다.", 13, Soft, false, true).Space(0, 12));
    }

    async Task Install()
    {
        if (running != null || plan == null) return;
        if (!shell.CanMaintain)
        {
            Window.Warn("폴더 스캔, 자막 생성, 작품 정보 조회가 끝난 뒤 진행해 주세요.");
            return;
        }
        if (!Sheet.Confirm(Window, "업데이트 및 다시 시작",
            $"모아플레이 {plan.Release.Version}에 필요한 파일 {plan.Changes.Length}개({Size(plan.Transfer)})를 받고 앱을 다시 열까요?\n\n설정 창에서 아직 저장하지 않은 변경은 사라집니다.", "다운로드 후 다시 시작")) return;
        if (!shell.BeginUpdate()) return;
        using var operation = new CancellationTokenSource();
        var token = operation.Token;
        running = operation;
        Busy(true);
        Window.Warn("");
        Info("변경된 파일을 받고 있습니다", "받은 파일은 설치 전에 다시 확인합니다.");
        UpdateStage? stage = null;
        try
        {
            var progress = Reports(operation);
            stage = UpdateStage.Create(root, plan);
            await Task.Run(() => feed.Download(stage, progress, token), token);
            token.ThrowIfCancellationRequested();
            Info("설치 전 마지막 확인 중입니다", "파일 확인이 끝나면 모아플레이를 다시 엽니다.");
            meter.IsIndeterminate = true;
            current.Text = "";
            Installer = await Task.Run(() => UpdateInstaller.Prepare(stage, token), token);
        }
        catch (Exception e)
        {
            stage?.Cleanup();
            Failed(e, token.IsCancellationRequested);
        }
        finally
        {
            if (Installer == null) shell.EndUpdate();
            Finish();
        }
    }
}

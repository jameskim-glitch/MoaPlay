using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using static MoaPlay.Ui;

namespace MoaPlay;

public partial class Shell
{
    internal CaptionQueueWindow? queueWindow;
    readonly Button queueLink = Btn("자막 작업", null, "active", null, 33);
    void UpdateQueueLink()
    {
        if (queueLink.Parent == null)
        {
            windowLinks.Put(queueLink);
            queueLink.Click += (_, _) =>
            {
                if (Countdown != null) Countdown.BringBack();
                else ShowCaptionQueue();
            };
            queueLink.Hint("자막 작업 목록 열기   ·   진행 상황과 결과 확인");
        }
        queueLink.ShowIf(Jobs.Items.Count != 0);
        string prefix = Jobs.Held ? "자막 일시정지" : Jobs.Paused && Jobs.Current == null ? "자막 대기" : "자막 작업";
        string label = Jobs.InBatch ? $"{prefix}  {Jobs.Done:N0}/{Jobs.Items.Count:N0}" : "자막 작업 결과";
        if (Jobs.PowerOff != BatchPowerOff.Off) label += "  ·  PC 종료 예약";
        if (Countdown != null) label = "PC 종료 안내 보기";
        queueLink.Foreground = Paint(Jobs.PowerOff != BatchPowerOff.Off || Countdown != null ? Amber : Green);
        queueLink.Content = label;
        AutomationProperties.SetName(queueLink, label);
    }

    internal void ShowCaptionQueue()
    {
        if (closing || MaintenanceActive || RestartRequired || PendingInstall != null) return;
        if (queueWindow != null) { queueWindow.BringBack(); return; }
        var window = new CaptionQueueWindow(this);
        queueWindow = window;
        window.Closed += (_, _) => queueWindow = null;
        window.Show();
    }

    internal void StopBatch(Window owner)
    {
        if (!Jobs.InBatch || Jobs.Stopping) return;
        int batch = Jobs.BatchId;
        if (Sheet.Confirm(owner, "일괄 자막 작업 중지", "진행 중인 단계와 나머지 대기 작업을 모두 중지할까요?\n이미 저장한 원문과 한국어 자막은 유지합니다. 중지한 작업은 결과 창에서 다시 시도할 수 있습니다.", "전체 중지", true)
            && Jobs.InBatch && Jobs.BatchId == batch && !closing)
            Jobs.Cancel();
    }
}

// A separate, modeless window. Its lifetime is independent of the queue.
internal sealed class CaptionQueueWindow : FrameWindow
{
    readonly Shell home;
    readonly CaptionTasks jobs;
    CaptionTicket? lastActive;
    readonly TextBlock count = Head("", 21), summary = Txt("", 13, Soft);
    readonly TextBlock title = Txt("", 15, White, true), progress = Txt("", 13, Soft);
    readonly TextBlock clock = Txt("", 12.5, Green, false, true);
    readonly Button hold = Btn("", null, "primary", null, 33);
    readonly TextBlock foot = Txt("", 12.5, Soft, false, true);
    readonly ProgressBar bar = new() { Minimum = 0, Maximum = 100, Height = 5, Background = Paint(Line), Foreground = Paint(Green), BorderThickness = new(0) };
    readonly Button pause = Btn("", null, "active", null, 35);
    readonly Button skip = Btn("현재만 중지", null, "ghost", null, 35);
    readonly Button stop = Btn("전체 중지", null, "danger", null, 35);
    readonly Button retry = Btn("다시 시도", null, "active", null, 35);
    readonly Button remove = Btn("대기에서 제외", null, "ghost", null, 34);
    readonly Button open = Btn("자막 열기", null, "active", null, 34);
    readonly Button clear = Btn("결과 닫기", null, "ghost", null, 35);
    internal readonly ListBox List = new();
    internal readonly BatchPowerOptions Power = new();
    CaptionTicket? Selected => List.SelectedItem as CaptionTicket;

    internal CaptionQueueWindow(Shell shell) : base("자막 작업 목록")
    {
        home = shell;
        jobs = home.Jobs;
        Width = Math.Min(740, SystemParameters.WorkArea.Width - 24);
        Height = Math.Min(710, SystemParameters.WorkArea.Height - 30);
        MinWidth = 638;
        MinHeight = 474;
        Caption.Height = 48;
        HeaderContent.Put(Row(Ui.Icon("cc", 20, Green).Space(20, 0, 10), Head("자막 작업 목록", 17)));
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
#if AUDIT
        if (Environment.GetEnvironmentVariable("MOAPLAY_TEST_ROOT") is { Length: > 0 })
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -8400;
            Top = -8000;
            ShowActivated = ShowInTaskbar = false;
        }
#endif
        var root = Stage.Put(GridOf("*", "a a * a a a").Space(22, 19, 22, 17));
        var top = root.Put(GridOf("* a").Space(0, 0, 0, 15));
        top.Put(count);
        top.Put(Row(skip, pause.Space(5), stop.Space(8), clear, retry.Space(8)), 1);
        var now = GridOf("*", "a a a a");
        var headline = now.Put(GridOf("* a"));
        headline.Put(title);
        headline.Put(hold.Space(8), 1);
        now.Put(bar.Space(0, 12, 0, 9), 0, 1);
        now.Put(progress, 0, 2);
        now.Put(clock.Space(0, 7), 0, 3);
        root.Put(Box(now, "#182529", 10, "#2B4946", 15).Space(0, 0, 0, 12), 0, 1);
        List.Background = Paint("#121820");
        List.BorderThickness = new(0);
        List.Padding = new(4);
        List.ItemTemplate = (DataTemplate)Application.Current.FindResource("CaptionJobLine");
        List.ItemContainerStyle = (Style)Application.Current.FindResource("CaptionRow");
        List.ItemsSource = jobs.Items;
        List.SelectionChanged += (_, _) => Selection();
        List.MouseDoubleClick += (_, _) => OpenSelected();
        ScrollViewer.SetHorizontalScrollBarVisibility(List, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetIsVirtualizing(List, true);
        VirtualizingPanel.SetVirtualizationMode(List, VirtualizationMode.Recycling);
        root.Put(Box(List, "#121820", 9, Line, 2), 0, 2);
        var bottom = root.Put(GridOf("* a").Space(0, 10), 0, 3);
        bottom.Put(summary);
        bottom.Put(Row(remove, open.Space(6)), 1);
        root.Put(Power.Space(0, 10), 0, 4);
        Power.Edited += jobs.SetPowerOff;
        var tail = root.Put(GridOf("* a").Space(0, 10), 0, 5);
        void Fit()
        {
            bool small = ActualHeight < 570;
            root.Margin = small ? new Thickness(17, 8, 17, 8) : new Thickness(22, 19, 22, 17);
            tail.ShowIf(!small || !jobs.InBatch);
        }
        SizeChanged += (_, _) => Fit();
        jobs.Changed += Fit;
        Closed += (_, _) => jobs.Changed -= Fit;
        Fit();
        tail.Put(foot.Space(0, 0, 10));
        tail.Put(Btn("닫기", Close, "", null, 36), 1);
        pause.Click += (_, _) => jobs.TogglePause();
        hold.Click += (_, _) => jobs.ToggleHold();
        hold.Hint("모델을 유지한 채 현재 인식이나 번역을 멈추고 이어서 진행합니다.");
        skip.Click += (_, _) => jobs.SkipCurrent();
        stop.Click += (_, _) => home.StopBatch(this);
        clear.Click += (_, _) => { jobs.Clear(); Close(); };
        open.Click += (_, _) => OpenSelected();
        remove.Click += (_, _) => { if (Selected != null) jobs.RemoveWaiting(Selected); };
        retry.Click += (_, _) =>
        {
            if (home.MaintenanceActive || home.RestartRequired || home.PendingInstall != null || home.importing != null)
            {
                foot.Text = "영상 확인이나 데이터 관리가 끝난 뒤 다시 시도하세요.";
                return;
            }
            if (jobs.Retry() == 0) foot.Text = "목록에 남아 있는 대상 영상이 없습니다.";
        };
        PreviewKeyDown += (_, e) => { if (!HasPrompt && e.Key == Key.Escape) { e.Handled = true; Close(); } };
        jobs.Changed += Update;
        Closed += (_, _) => jobs.Changed -= Update;
        Update();
        Loaded += (_, _) => { if (jobs.Current != null) List.ScrollIntoView(jobs.Current); };
    }

    void OpenSelected()
    {
        if (!open.IsEnabled || Selected is not { } ticket) return;
        if (home.HasPrompt) { home.BringBack(); return; }
        if (home.Db.FindMovie(ticket.Key) is not { } movie) return;
        if (home.PlayerWindow?.HasPrompt == true || home.importing != null)
        {
            foot.Text = "재생 창에서 열린 대화 상자나 스캔을 먼저 마쳐 주세요.";
            home.PlayerWindow?.BringBack();
            return;
        }
        if (ticket.State is not (CaptionState.Review or CaptionState.Saved))
        {
            home.OpenMovie(movie, captions: true);
            return;
        }
        var saved = home.Db.Local<CaptionReport>("reports", ticket.Key, ticket.Outcome.Id);
        var path = saved?.Track ?? ticket.Outcome.Track;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path) || !CaptionRequest.HasSource(movie, path))
        {
            foot.Text = "작업 당시의 자막을 찾지 못했습니다. 영상의 자막 연결을 확인하세요.";
            return;
        }
        home.OpenMovie(movie, captions: true);
        if (home.PlayerWindow is { } viewer && viewer.Movie == movie)
            viewer.OpenReport(path, saved, review: saved?.HasReview == true);
    }

    void Selection()
    {
        remove.ShowIf(jobs.InBatch);
        remove.IsEnabled = Selected?.State == CaptionState.Waiting && !jobs.Stopping;
        open.Content = Selected is { State: CaptionState.Review } ? "검수 열기" : "자막 열기";
        open.IsEnabled = Selected != null && home.Db.FindMovie(Selected.Key) is { Captioned: true };
    }

    internal void ShowPowerResult()
    {
        if (jobs.InBatch || home.PowerResult == "") return;
        foot.Text = home.PowerResult;
        foot.ToolTip = home.PowerResult;
        foot.Foreground = Paint(Amber);
    }

    void Update()
    {
        bool live = jobs.InBatch, active = jobs.Current is { State: CaptionState.Running };
        Power.ShowIf(live);
        Power.IsEnabled = live && !jobs.Stopping && jobs.Remaining > 0;
        if (Power.Choice != jobs.PowerOff) Power.Sync(jobs.PowerOff);
        if (active && lastActive != jobs.Current && IsLoaded && List.SelectedItem == null && !List.IsMouseOver)
            List.ScrollIntoView(jobs.Current!);
        lastActive = jobs.Current;
        int total = jobs.Items.Count;
        count.Text = live ? $"처리 {jobs.Done:N0} / {total:N0}개" : $"처리 결과 {total:N0}개";
        string status = jobs.Stopping ? "중지하는 중" : jobs.Held ? "현재 작업 일시정지" :
            jobs.Paused ? active ? "현재 영상 이후 일시정지" : "일시정지" : "처리 중";
        title.Text = live ? status + (active ? "   ·   " + jobs.Current!.Title : "") :
            total == 0 ? "등록된 작업이 없습니다." : jobs.RetryCount == 0 ? "자막 작업을 마쳤습니다." : "다시 시도할 작업이 있습니다.";
        title.ToolTip = title.Text;
        progress.Text = live ? active ? jobs.Current!.Detail : jobs.Label : jobs.Summary;
        progress.ToolTip = progress.Text;
        clock.ShowIf(live && active);
        clock.Text = jobs.ClockDetail;
        clock.ToolTip = "첫 줄은 현재 인식 또는 번역 단계입니다. 같은 조건으로 끝낸 영상이 있으면 전체 예상도 표시합니다. 일시정지 시간은 제외합니다.";
        hold.ShowIf(live && active);
        hold.IsEnabled = jobs.CanHold;
        hold.Content = jobs.Held ? "현재 작업 계속" : "지금 일시정지";
        AutomationProperties.SetName(hold, (string)hold.Content);
        bar.Value = total == 0 ? 0 : Math.Clamp((jobs.Done * 100.0 + (active ? jobs.Percent : 0)) / total, 0, 100);
        summary.Text = live ? jobs.Summary : "영상을 선택해 저장된 자막을 확인하세요.";
        summary.ToolTip = summary.Text;
        skip.ShowIf(live);
        skip.IsEnabled = active && !jobs.Stopping;
        pause.ShowIf(live);
        pause.IsEnabled = !jobs.Stopping && (jobs.Remaining > 1 || !active || jobs.Paused);
        pause.Content = jobs.Paused ? active ? "일시정지 취소" : "이어서 시작" : "다음부터 일시정지";
        stop.ShowIf(live);
        stop.IsEnabled = !jobs.Stopping;
        retry.ShowIf(!live && jobs.RetryCount > 0);
        retry.IsEnabled = !jobs.Busy;
        retry.Content = $"실패·중지 {jobs.RetryCount:N0}개 다시 시도";
        clear.ShowIf(!live);
        clear.IsEnabled = !jobs.Busy;
        clear.Content = "결과 비우기";
        clear.Hint("이 창의 작업 결과만 지웁니다. 저장한 자막은 유지됩니다.");
        foot.Text = live ? jobs.Paused && !active ? "이어서 시작을 누르면 대기 중인 영상부터 처리합니다." :
            "앱을 종료해도 다시 열어 ‘이어서 시작’을 누르면 마지막으로 저장한 번역 다음 줄부터 처리합니다." :
            "원본 영상과 기존 자막은 그대로 유지됩니다.";
        foot.Foreground = Paint(Soft);
        foot.ToolTip = null;
        ShowPowerResult();
        Selection();
    }
}

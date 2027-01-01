using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using static MoaPlay.Ui;

namespace MoaPlay;

internal sealed class RemovalLine : INotifyPropertyChanged
{
    internal readonly RemovalCandidate Candidate;
    readonly Action<RemovalLine>? changed;
    bool chosen;
    public event PropertyChangedEventHandler? PropertyChanged;
    public bool CanChoose => Candidate.Allowed && changed != null;
    public bool Chosen
    {
        get => chosen;
        set
        {
            if (!CanChoose || value == chosen) return;
            chosen = value;
            PropertyChanged?.Invoke(this, new(nameof(Chosen)));
            changed!(this);
        }
    }
    public string Title => Candidate.Source.Title;
    public string PathName => Candidate.Source.LabelPath;
    public string Info { get; }
    public Brush Ink { get; }

    internal RemovalLine(RemovalCandidate row, bool selected, Action<RemovalLine>? update, string? status = null, bool success = false)
    {
        Candidate = row;
        chosen = row.Allowed && selected;
        changed = update;
        var source = row.Source;
        Ink = Paint(status != null ? success ? Green : Rose : !row.Allowed ? Amber : Soft);
        Info = status ?? (!row.Allowed ? "제외  ·  " + row.Skip :
            (source.Favorite ? "★   " : "") + (source.Marks > 0 ? $"북마크 {source.Marks:N0}   ·   " : "") +
            (source.Grouped ? "묶음   ·   " : "") +
            (row.Mode == RemovalMode.Missing ? "파일 없음" : source.Bytes > 0 ? Times.Bytes(source.Bytes) : "크기 미확인"));
    }
}

internal sealed class RemovalDialog
{
    internal readonly Sheet Window;
    internal int Committed { get; private set; }
    internal readonly Button Review;
    internal RemovalMode Mode { get; private set; }
    internal RemovalLine[] Lines { get; private set; } = [];
    internal bool Busy => running != null;
    internal bool Finished { get; private set; }
    readonly Shell home;
    readonly RemovalSource[] sources;
    readonly bool missingOnly;
    readonly Button[] tabs;
    readonly Grid options = GridOf("* a a");
    readonly Button close, stop, check;
    readonly TextBlock detail = Txt("", 14, Soft, false, true), total = Txt("", 14, White, true);
    readonly TextBlock effect = Txt("", 13, Soft, false, true), progress = Txt("", 13, Green, true);
    readonly ListBox list;
    readonly HashSet<string> uncheckedKeys = [];
    CancellationTokenSource? running;
    bool refreshing, overLimit;

    internal RemovalDialog(Shell owner, RemovalSource[] input, RemovalMode initial, bool missingOnly = false)
    {
        home = owner;
        sources = input;
        this.missingOnly = missingOnly;
        Mode = missingOnly ? RemovalMode.Missing : initial;
        Window = new(owner, "일괄 삭제", Math.Clamp(SystemParameters.WorkArea.Width - 48, 664, 844));
        var body = Window.Body;
        var row = body.Put(GridOf("* * *").Space(0, 0, 0, 12));
        tabs = Enum.GetValues<RemovalMode>().Select(mode =>
        {
            int i = (int)mode;
            var b = row.Put(Btn(RemovalBatch.Titles[i], () => Inspect(mode), "chip", null, 41), i);
            if (i == 1) b.Margin = new(7, 0, 7, 0);
            return b;
        }).ToArray();
        row.ShowIf(!missingOnly);
        if (missingOnly) body.Put(Head("연결 끊긴 항목만 정리", 17).Space(0, 0, 0, 9));
        detail.LineHeight = 21;
        body.Put(detail);
        body.Put(options.Space(0, 10, 0, 7));
        options.Put(total);
        options.Put(Btn("가능한 항목 전체", () => Select(true), "active", null, 31), 1);
        options.Put(Btn("선택 해제", () => Select(false), "ghost", null, 31).Space(6), 2);
        list = new ListBox
        {
            Height = Math.Clamp(Window.MaxHeight - 440, 156, 333), Background = Paint(Bg), BorderThickness = new(0),
            Padding = new(4), ItemTemplate = (DataTemplate)Application.Current.FindResource("RemovalLine"),
            ItemContainerStyle = (Style)Application.Current.FindResource("CaptionRow")
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetIsVirtualizing(list, true);
        VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
        VirtualizingPanel.SetScrollUnit(list, ScrollUnit.Pixel);
        body.Put(Box(list, Bg, 8, Line, 2));
        body.Put(progress.Space(0, 11));
        body.Put(effect.Space(0, 6)).LineHeight = 20;
        close = Window.Option("닫기");
        stop = Window.Option("중지", Stop);
        check = Window.Option("다시 확인", () => Inspect(Mode));
        Review = Window.Option("다음", Confirm, style: "danger");
        Window.Loaded += (_, _) => Inspect(Mode);
        Window.Closing += (_, e) =>
        {
            if (!Busy || Window.Dispatcher.HasShutdownStarted) return;
            e.Cancel = true;
            Stop();
        };
    }

    void Stop()
    {
        if (running == null || running.IsCancellationRequested) return;
        stop.IsEnabled = false;
        progress.Text = "현재 항목을 마친 뒤 중지합니다.";
        running.Cancel();
    }

    void Controls()
    {
        for (int i = 0; i < tabs.Length; i++)
        {
            bool picked = i == (int)Mode;
            bool danger = i == (int)RemovalMode.Recycle;
            var b = tabs[i];
            b.IsEnabled = !Busy && !Finished;
            b.Background = Paint(!picked ? Surface : danger ? "#492930" : Deep);
            b.Foreground = Paint(danger ? Rose : picked ? Green : Soft);
            b.BorderThickness = new(picked ? 1 : 0);
            b.BorderBrush = Paint(danger ? Rose : Green);
            b.FontWeight = picked ? FontWeights.SemiBold : FontWeights.Normal;
        }
        options.ShowIf(!Finished);
        list.IsEnabled = !Busy;
        options.IsEnabled = !Busy && !Finished && Lines.Any(r => r.CanChoose);
        Review.IsEnabled = !Busy && !Finished && !overLimit && Lines.Any(r => r.Chosen);
        close.ShowIf(!Busy);
        check.ShowIf(!Busy && !Finished);
        stop.ShowIf(Busy);
        stop.IsEnabled = Busy;
        Review.ShowIf(!Busy && !Finished);
        Review.Content = Mode == RemovalMode.Recycle ? "휴지통 이동 확인" : "목록 제거 확인";
    }

    void Select(bool all)
    {
        if (Busy || Finished) return;
        refreshing = true;
        foreach (var r in Lines) r.Chosen = all;
        refreshing = false;
        Count();
    }

    void Edit(RemovalLine line)
    {
        if (line.Chosen) uncheckedKeys.Remove(line.Candidate.Source.Key);
        else uncheckedKeys.Add(line.Candidate.Source.Key);
        if (!refreshing) Count();
    }

    RemovalCandidate[] Chosen() => Lines.Where(x => x.Chosen && x.CanChoose).Select(x => x.Candidate).ToArray();
    static string Size(RemovalCandidate[] rows) => Times.Bytes(rows.Sum(r => Math.Max(0L, r.Source.Bytes)));
    void Count()
    {
        var chosen = Chosen();
        int blocked = Lines.Count(r => !r.CanChoose);
        total.Text = $"대상 {chosen.Length:N0} / {sources.Length:N0}개    ·    보호 {blocked:N0}개" +
            (Mode == RemovalMode.Recycle ? "    ·    " + Size(chosen) : "");
        progress.Text = $"즐겨찾기 {chosen.Count(r => r.Source.Favorite):N0}편   ·   북마크 {chosen.Sum(r => (long)r.Source.Marks):N0}개   ·   묶음에 속한 영상 {chosen.Count(r => r.Source.Grouped):N0}편";
        effect.Text = "목록에서 사라지는 영상의 별점, 시청 기록, 북마크와 재생목록 연결도 지워집니다.\n먼저 보관함을 백업합니다. 외부 자막, 표지와 같은 폴더의 다른 파일은 그대로 둡니다.";
        if (!Lines.Any(r => r.CanChoose)) progress.Text = "처리할 수 있는 항목이 없습니다. 각 영상의 제외 사유를 확인하세요.";
        string problem = RecycleSpace.Problem(chosen);
        Window.Warn(problem);
        overLimit = problem != "";
        Review.IsEnabled = chosen.Length > 0 && !Busy && !Finished && !overLimit;
    }

    IProgress<RemovalProgress> Report(CancellationTokenSource owner, string action) => new Progress<RemovalProgress>(p =>
    {
        if (running == owner && !owner.IsCancellationRequested)
            progress.Text = $"{action}   {p.Done:N0} / {p.Total:N0}개   ·   {p.Name}";
    });

    internal async void Inspect(RemovalMode mode)
    {
        if (Busy || Finished || missingOnly && mode != RemovalMode.Missing) return;
        using var request = new CancellationTokenSource();
        running = request;
        Mode = mode;
        Window.Warn("");
        detail.Foreground = Paint(mode == RemovalMode.Recycle ? Rose : Soft);
        detail.Text = mode switch
        {
            RemovalMode.List => "목록에서만 제거하고 원본은 보존합니다. 파일이 그대로면 다시 스캔해도 표시되지 않습니다.\n파일 또는 폴더를 직접 추가하면 다시 등록할 수 있습니다.",
            RemovalMode.Missing => "연결된 드라이브에서 파일이 사라진 항목만 등록을 지웁니다. 원본은 건드리지 않습니다.\n분리된 드라이브, 접근이 거부된 경로, 교체 확인이 필요한 영상은 보호합니다.",
            _ => "체크한 원본 영상만 Windows 휴지통으로 옮기고 성공한 항목만 목록에서 제거합니다.\n휴지통을 쓸 수 없는 위치, 링크와 변경된 파일은 건너뜁니다. 백업에는 원본이 포함되지 않습니다."
        };
        Lines = [];
        list.ItemsSource = null;
        effect.Text = "";
        progress.Text = "선택한 영상을 확인하고 있습니다.";
        total.Text = $"선택한 영상 {sources.Length:N0}개";
        Controls();
        try
        {
            await Media.WaitForThumbnails(request.Token);
            var report = Report(request, "확인 중");
            var candidates = await Task.Run(() => RemovalBatch.Inspect(sources, mode, report, request.Token), request.Token);
            request.Token.ThrowIfCancellationRequested();
            Lines = candidates.Select(c => new RemovalLine(c, !uncheckedKeys.Contains(c.Source.Key), Edit)).ToArray();
            list.ItemsSource = Lines;
            Count();
        }
        catch (OperationCanceledException) { progress.Text = "확인을 중단했습니다. 변경된 항목은 없습니다."; }
        catch (Exception ex) { Window.Warn(ex.Message); progress.Text = "처리할 항목을 확인할 수 없습니다."; }
        finally { running = null; Controls(); }
    }

    internal async void Confirm()
    {
        if (Busy || Finished || !home.CanMaintain || Window.HasPrompt) return;
        var items = Chosen();
        if (items.Length == 0 || RecycleSpace.Problem(items) != "") return;
        var mode = Mode;
        var confirm = new RemovalConfirmation(Window, mode, items.Length, Size(items));
        if (!confirm.Window.ShowForm() || !confirm.Ready || mode != Mode || !home.CanMaintain ||
            !items.SequenceEqual(Chosen())) return;
        using var request = new CancellationTokenSource();
        running = request;
        Controls();
        Window.Warn("");
        progress.Text = "작업 전 백업을 만들고 있습니다.";
        bool started = false;
        BackupFile? backup = null;
        try
        {
            home.Db.AssertRemovalCurrent(items);
            backup = home.Db.SafetyBackup("before-removal", Window);
            request.Token.ThrowIfCancellationRequested();
            if (!home.CanMaintain) throw new IOException(home.MaintenanceHint);
            home.Db.AssertRemovalCurrent(items);
            var report = Report(request, "처리 중");
            progress.Text = "대상 파일을 다시 확인하고 있습니다.";
            started = true;
            RemovalResult Run() => RemovalBatch.Execute(items, mode, report, request.Token);
            var result = await (mode == RemovalMode.Recycle ? WindowsRecycle.OnShellThread(Run) : Task.Run(Run));
            home.Db.RemoveRecords(result.Completed);
            Committed = result.Completed.Length;
            Finished = true;
            ShowResult(result, items, backup);
        }
        catch (OperationCanceledException) when (!started) { Count(); Window.Warn("취소했습니다. 영상과 목록은 그대로입니다."); }
        catch (Exception ex)
        {
            Paths.Log("batch-removal", ex);
            if (!started)
            {
                Count();
                Window.Warn("작업 전 확인에 실패해 시작하지 않았습니다. " + ex.Message);
            }
            else
            {
                Finished = true;
                list.IsHitTestVisible = false;
                progress.Text = $"목록 반영 {Committed:N0}개   ·   보관함과 백업을 확인하세요.";
                effect.Text = "작업 전 보관함 백업   " + backup?.PathName;
                Window.Warn((mode == RemovalMode.Recycle ? "이미 이동한 파일은 Windows 휴지통에서 확인하거나 복원하세요. " : "") + ex.Message);
            }
        }
        finally
        {
            running = null;
            Controls();
            if (Finished && backup != null)
            {
                Window.Option("백업 위치 열기", () =>
                {
                    try
                    {
                        if (!File.Exists(backup.PathName)) { Window.Warn("백업 ZIP 위치를 확인하세요."); return; }
                        Reveal(backup.PathName);
                    }
                    catch (Exception ex) { Window.Warn("탐색기에서 백업을 열 수 없습니다. " + ex.Message); }
                }, style: "active");
            }
        }
    }

    void ShowResult(RemovalResult result, RemovalCandidate[] selected, BackupFile backup)
    {
        var done = result.Completed.Select(x => x.Source.Key).ToHashSet();
        var failed = result.Failed.ToDictionary(x => x.Source.Key);
        Lines = selected.OrderBy(r => done.Contains(r.Source.Key)).Select(r =>
        {
            bool success = done.Contains(r.Source.Key);
            return new RemovalLine(r, success, null, success ?
                Mode == RemovalMode.Recycle ? "휴지통 이동 완료" : "목록 제거 완료" :
                failed.TryGetValue(r.Source.Key, out var error) ? error.Reason : "중지 · 미처리", success);
        }).ToArray();
        list.ItemsSource = Lines;
        if (Lines.Length > 0) list.ScrollIntoView(Lines[0]);
        detail.Text = (result.Stopped ? "일괄 삭제 중지" : "일괄 삭제 완료") +
            $"    ·    성공 {done.Count:N0}개    ·    실패 {failed.Count:N0}개    ·    미처리 {selected.Length - done.Count - failed.Count:N0}개";
        detail.Foreground = Paint(failed.Count == 0 && !result.Stopped ? Green : Amber);
        progress.Text = Mode == RemovalMode.Recycle ? "복원하려면 먼저 Windows 휴지통에서 원본을 복원한 뒤 작업 전 보관함 백업을 여세요." :
            "원본 파일은 그대로입니다. 보관함 정보는 설정 및 백업에서 복원할 수 있습니다.";
        effect.Text = "작업 전 백업   " + backup.PathName;
        effect.Hint(backup.PathName);
    }
}

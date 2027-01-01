using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;
using static MoaPlay.Ui;

namespace MoaPlay;

internal sealed class DataManager
{
    internal readonly Sheet Window;
    readonly Shell home;
    readonly TextBlock status;
    readonly StackPanel actions;
    readonly Button choose, reload, close;
    readonly Dictionary<string, BackupFile> extra = new(StringComparer.OrdinalIgnoreCase);
    CancellationTokenSource? reading;
    internal DataInventory? Current { get; private set; }
    internal bool Working { get; private set; }
    internal bool Restart { get; private set; }
    internal bool LibraryCleared { get; private set; }

    internal DataManager(Shell shell, Sheet parent)
    {
        home = shell;
        Window = new Sheet(parent, "개인정보 및 데이터 관리", 704);
        var intro = Window.Body.Put(GridOf("* a"));
        intro.Put(Row(Icon("check", 16, Green).Space(0, 0, 7),
            Txt("원본 영상과 외부 자막은 그대로 보관합니다.", 14, Green, true)));
        reload = intro.Put(IconBtn("refresh", "용량 다시 계산", () => RefreshData(), 31), 1);
        status = Window.Body.Put(Txt("앱 데이터를 확인하고 있습니다…", 13, Soft, false, true).Space(0, 5, 0, 13));
        actions = Window.Body.Put(Col());
        choose = Window.Option("다른 백업 ZIP 선택", PickBackup);
        choose.Hint("다른 폴더에 저장한 예전 모아플레이 백업을 이번 삭제 목록에 추가");
        close = Window.Option("닫기");
        Window.Closing += (_, e) =>
        {
            if (!Working) return;
            e.Cancel = true;
            // Keep the library isolated until the background reader has exited.
            // A confirmed deletion must finish before the window can close.
            if (reading != null)
            {
                close.IsEnabled = false;
                status.Text = "검사를 중지하고 있습니다…";
                reading.Cancel();
            }
        };
        Window.Loaded += (_, _) => RefreshData();
    }

    void SetWorking(bool value, string message = "", string color = Soft)
    {
        Working = value;
        actions.IsEnabled = reload.IsEnabled = !value;
        close.IsEnabled = !value || reading != null;
        close.Content = value && reading != null ? "검사 중지" : "닫기";
        choose.IsEnabled = !value && Current != null;
        if (message != "")
        {
            status.Text = message;
            status.Foreground = Paint(color);
            AutomationProperties.SetName(status, message);
        }
    }

    void RefreshData() => Read("정리할 수 있는 파일을 확인하고 있습니다…", async token =>
    {
        await Media.WaitForThumbnails(token);
        await Update(cancel: token);
    });

    async void Read(string message, Func<CancellationToken, Task> inspect, bool adding = false)
    {
        if (Working) return;
        using var cancel = new CancellationTokenSource();
        reading = cancel;
        SetWorking(true, message);
        try
        {
            await Task.Yield();
            cancel.Token.ThrowIfCancellationRequested();
            await inspect(cancel.Token);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception e) when (adding)
        {
            SetWorking(false, "백업을 추가하지 못했습니다. " + e.Message, Rose);
        }
        catch (Exception e) { Failed(e); }
        finally
        {
            reading = null;
            SetWorking(false);
            if (cancel.IsCancellationRequested) Window.Close();
        }
    }

    void Failed(Exception error)
    {
        Current = null;
        actions.Children.Clear();
        SetWorking(false, "데이터를 확인하지 못했습니다. " + error.Message + "\n오른쪽 위 새로고침으로 다시 확인해 주세요.", Rose);
    }

    async Task Update(string message = "", string color = Soft, CancellationToken cancel = default)
    {
        if (!home.CanMaintain) throw new IOException("실행 중인 작업을 먼저 마쳐 주세요.");
        var selected = extra.Values.ToArray();
        var scan = await Task.Run(() => new DataInventory(home.Db, selected, cancel: cancel), cancel);
        cancel.ThrowIfCancellationRequested();
        Current = scan;
        actions.Children.Clear();
        string size = DataInventory.Size(scan.Bytes);
        status.Foreground = Paint(color);
        status.Text = message == "" ? "정리할 항목을 선택하면 삭제 범위와 남는 데이터를 먼저 보여 드립니다." : message;
        AutomationProperties.SetName(status, status.Text);
        var figures = GridOf("1.18* * * *");
        void Metric(string label, string value, int column)
        {
            var item = Col(Txt(label, 12.5, Soft), Txt(value, 19, column == 0 ? Green : White, true).Space(0, 4));
            figures.Put(item.Space(column > 0 ? 17 : 0), column);
            if (column != 0)
                figures.Put(Box(null, Line, 0).At(HorizontalAlignment.Left, VerticalAlignment.Stretch), column).Width = 1;
        }
        Metric("앱 파일과 백업", size, 0);
        Metric("등록 영상", $"{scan.Movies:N0}편", 1);
        Metric("북마크", $"{scan.Markers:N0}개", 2);
        Metric("확인한 백업", $"{scan.Backups:N0}개", 3);
        actions.Put(Box(figures, Surface, 10, Line, 15).Space(0, 0, 0, 14));
        AddRow(Cleanup.History, "history", "재생수, 마지막 재생일, 이어볼 위치", $"{scan.History:N0}편");
        AddRow(Cleanup.Images, "grid", "썸네일, 내려받은 표지와 배우 사진");
        AddRow(Cleanup.Unused, "filter", "연결이 끊긴 이미지와 자막 사본, 임시 파일");
        AddRow(Cleanup.Catalog, "download", "온라인 작품 정보, 프로필, 출연작 캐시, 관심 배우·찜");
        AddRow(Cleanup.Backups, "save", $"자동·수동 백업 {scan.Backups:N0}개  ·  다른 위치 {scan.Outside:N0}개");
        AddRow(Cleanup.Library, "library", "등록 폴더와 영상·재생목록을 비우고 설정과 백업 유지", $"{scan.Movies:N0}편");
        var danger = GridOf("38 * a");
        danger.Put(Icon("trash", 20, Rose).At(HorizontalAlignment.Left));
        danger.Put(Col(Txt(Title(Cleanup.Everything), 15, Rose, true),
            Txt("설정, 자막 사본과 확인한 백업까지 지운 뒤 다시 시작합니다.", 13, Soft, false, true).Space(0, 4)), 1);
        var review = danger.Put(Btn("삭제 범위 확인", () => Review(Cleanup.Everything), "danger", null, 36).Space(12), 2);
        review.Tag = Cleanup.Everything;
        review.Hint("모든 앱 데이터 완전 삭제 범위 확인");
        actions.Put(Box(danger, "#261D24", 10, "#51313C", 14).Space(0, 12, 0, 12));
        actions.Put(Txt("다른 위치의 예전 백업이나 옮겨 둔 ZIP은 아래에서 직접 선택하세요. 선택만으로 삭제되지 않습니다.",
            12.5, Soft, false, true)).LineHeight = 18;
        if (extra.Count != 0)
        {
            var hint = actions.Put(GridOf("* a").Space(0, 6));
            hint.Put(Txt($"이번에 선택한 백업 {extra.Count:N0}개", 13, Green));
            hint.Put(Btn("추가 선택 해제", () => { extra.Clear(); RefreshData(); }, "ghost", null, 32), 1);
        }
        if (scan.Issues.Count + scan.Missing.Count > 0)
            actions.Put(Btn($"확인이 필요한 항목 {scan.Issues.Count + scan.Missing.Count:N0}개 보기", () =>
                Sheet.Info(Window, "자동 삭제에서 제외한 항목", Exceptions(scan)), "active", null, 34).Space(0, 7));

        void AddRow(Cleanup mode, string icon, string hint, string? value = null)
        {
            var entry = GridOf("37 * a a");
            entry.Put(Icon(icon, 18, Soft).At(HorizontalAlignment.Left));
            entry.Put(Col(Txt(Title(mode), 14.5, White, true),
                Txt(hint, 12.5, Soft, false, true).Space(0, 4)), 1);
            entry.Put(Txt(value ?? DataInventory.Size(scan.For(mode).Sum(f => f.Bytes)), 13, Soft, true).Space(10, 0, 16), 2);
            var button = entry.Put(Btn("확인", () => Review(mode), "", 68, 33), 3);
            button.IsEnabled = scan.Available(mode);
            button.Tag = mode;
            button.Hint(Title(mode) + " 범위 확인");
            actions.Put(entry.Space(14, 8, 14, 8));
            if (mode != Cleanup.Library) actions.Put(Rule());
        }
    }

    internal static string Title(Cleanup mode) => mode switch
    {
        Cleanup.History => "시청 기록 전체 삭제",
        Cleanup.Images => "이미지 캐시 정리",
        Cleanup.Unused => "미사용 데이터 정리",
        Cleanup.Catalog => "FANZA 데이터 삭제",
        Cleanup.Backups => "백업 파일 삭제",
        Cleanup.Library => "라이브러리 초기화",
        _ => "모든 앱 데이터 완전 삭제"
    };

    internal static string Exceptions(DataInventory scan) =>
        string.Join("\n", scan.Issues.Concat(scan.Missing.Select(x => "찾을 수 없는 백업  ·  " + x)));

    void PickBackup()
    {
        if (Working || Current == null) return;
        var dlg = new OpenFileDialog
        {
            Title = "정리할 모아플레이 백업 선택", Filter = "모아플레이 백업|*.zip",
            Multiselect = true, CheckFileExists = true, AddToRecent = false, DereferenceLinks = false
        };
        if (dlg.ShowDialog(Window) != true) return;
        var chosen = dlg.FileNames;
        Read("선택한 ZIP이 모아플레이 백업인지 확인하고 있습니다…", async token =>
        {
            var checkedFiles = await Task.Run(() => chosen.Select(f => BackupFile.Inspect(f, token)).ToArray(), token);
            foreach (var item in checkedFiles) extra[item.PathName] = item;
            await Update("백업 목록을 갱신했습니다. 삭제 전에 전체 경로를 확인하세요.", Green, token);
        }, true);
    }

    internal async void Review(Cleanup mode)
    {
        if (Working || !home.CanMaintain || Current is not { } scan || !scan.Available(mode)) return;
        var confirm = new CleanupReview(Window, scan, mode);
        if (confirm.Window.ShowForm() != true || !confirm.Ready || !home.CanMaintain) return;
        SetWorking(true, "파일을 다시 대조하고 있습니다. 정리가 끝날 때까지 기다려 주세요…");
        try
        {
            string phrase = confirm.InputBox.Text;
            bool outside = confirm.Consent.IsChecked == true;
            var result = await Task.Run(() => DataCleanup.Apply(home.Db, scan, mode, phrase, outside));
            if (result.Restart)
            {
                Restart = true;
                SetWorking(false);
                Sheet.Info(Window, result.Verified ? "삭제 완료" : "삭제 결과 확인 필요",
                    result.Message + "\n\n확인을 누르면 모아플레이를 다시 시작합니다.");
                Window.Close();
                return;
            }
            LibraryCleared |= mode == Cleanup.Library;
            if (mode == Cleanup.Backups) extra.Clear();
            await Update(result.Message, result.Verified ? Green : Amber);
        }
        catch (Exception e)
        {
            try { await Update("정리를 완료하지 못했습니다. " + e.Message, Rose); }
            catch (Exception later) { Failed(later); }
        }
        finally { SetWorking(false); }
    }
}

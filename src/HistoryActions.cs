using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static MoaPlay.Ui;
namespace MoaPlay;

public partial class Shell
{
    readonly Button historyManage = ActionBtn("history", "시청 기록 관리", null, "active");
    readonly TextBlock historyCount = Txt("", 12.5, Dim);

    void AddHistoryButton()
    {
        var row = GridOf("25 * a");
        row.Put(Ui.Icon("history", 18).At(HorizontalAlignment.Left));
        row.Put(Txt("시청 기록", 14, Soft, true), 1);
        row.Put(historyCount, 2);
        var button = nav.Put(Btn(row, () => OpenHistory(HistoryScope.All), "ghost", null, 41).Space(0, 0, 0, 3));
        button.Padding = new(12, 0, 12, 0);
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.Hint("시청 기록 관리 및 이어보기 숨김 해제");
        AutomationProperties.SetName(button, "시청 기록");
    }
    void OpenHistory(HistoryScope scope)
    {
        if (importing != null)
        {
            Toast("영상 확인이 끝난 뒤 시청 기록을 열어 주세요.");
            return;
        }
        if (scope == HistoryScope.Watching && !Db.Items.Any(m => m.OnWatchingList) && Db.Items.Any(m => m.HiddenFromWatching))
            scope = HistoryScope.Hidden;
        new HistoryDialog(this, scope).Window.ShowForm();
        Refresh(false);
    }

    internal int ApplyHistory(Window owner, IEnumerable<Movie> input, WatchChange change)
    {
        if (importing != null)
        {
            Sheet.Info(owner, "시청 기록", "영상 확인이 끝난 뒤 다시 시도해 주세요.");
            return 0;
        }
        var items = input.Where(m => ReferenceEquals(Db.FindMovie(m.Key), m) && m.CanChangeHistory(change)).DistinctBy(m => m.Key).ToArray();
        if (items.Length == 0)
            return 0;
        if (change == WatchChange.Clear)
        {
            string subject = items.Length == 1 ? $"‘{items[0].DisplayTitle}’의" : $"선택한 영상 {items.Length:N0}편의";
            string details = subject + " 재생수, 마지막 재생일, 이어볼 위치를 지울까요?\n\n" +
                "기록을 지우면 ‘안 본 영상’에 표시됩니다.\n영상·자막·별점·즐겨찾기·태그는 그대로 유지됩니다.\n\n" +
                "시청 기록 삭제는 되돌릴 수 없습니다.\n기존 백업에는 당시의 기록이 남아 있습니다.";
            if (!Sheet.Confirm(owner, "시청 기록 삭제", details, "기록 삭제", true))
                return 0;
        }
        try
        {
            int affected = Db.ChangeHistory(items, change);
            if (PlayerWindow is { } player && items.Contains(player.Movie))
                player.HistoryChanged(change);
            return affected;
        }
        catch (Exception ex)
        {
            Paths.Log("history", ex);
            Sheet.Info(owner, "시청 기록을 저장하지 못했습니다", "변경 사항을 적용하지 못했습니다. 저장 공간과 데이터 폴더를 확인해 주세요.");
            return 0;
        }
    }
    internal static string HistoryNotice(WatchChange change, int count) => change switch
    {
        WatchChange.Finish => $"{count:N0}편을 시청 완료로 표시했습니다. 재생수는 그대로입니다.",
        WatchChange.Unseen => $"{count:N0}편을 안 본 영상으로 표시했습니다. 재생수는 그대로입니다.",
        WatchChange.Hide => $"{count:N0}편을 이어보기에서만 숨겼습니다. 시청 기록에서 다시 표시할 수 있습니다.",
        WatchChange.Show => $"{count:N0}편을 이어보기에 다시 표시했습니다.",
        _ => $"{count:N0}편의 시청 기록을 삭제했습니다. 영상은 보관함에 그대로 있습니다."
    };
    internal void ChangeOneHistory(Movie movie, WatchChange change)
    {
        if (importing != null)
        {
            Toast("영상 확인이 끝난 뒤 시도해 주세요.");
            return;
        }
        int changed = ApplyHistory(this, [movie], change);
        if (changed == 0)
            return;
        Refresh(false);
        Toast(HistoryNotice(change, changed));
    }
}

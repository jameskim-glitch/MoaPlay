using System.Windows;
using System.Windows.Controls;
using static MoaPlay.Ui;

namespace MoaPlay;

public partial class Shell
{
    internal void ChooseRemoval()
    {
        if (HasPrompt || MaintenanceActive || closing || browse != "" || Scope == Section.Bookmarks) return;
        if (selectingCaptions && SelectedCount > 0) ReviewSelected();
        else ToggleCaptionSelection(removal: true);
    }

    internal Movie[] RemovalSelection() => browse != "" || Scope == Section.Bookmarks || !selectingCaptions ? [] :
        VisibleItems.Where(m => captionSelection.Contains(m.Key)).DistinctBy(m => m.Key).ToArray();

    void ReviewSelected()
    {
        if (HasPrompt || MaintenanceActive || closing) return;
        // Resolve pending text changes first. Never act on a hidden selection.
        Refresh(false);
        var chosen = RemovalSelection();
        if (chosen.Length == 0) { Toast("현재 검색 결과에서 삭제할 영상을 선택하세요."); return; }
        OpenRemoval(chosen, false);
    }

    internal void OpenRemoval(Movie[] chosen, bool missingOnly)
    {
        if (HasPrompt || MaintenanceActive || closing || chosen.Length == 0) return;
        if (!CanMaintain || Countdown != null || queueWindow?.HasPrompt == true)
        {
            Toast(Countdown != null ? "PC 종료 예약을 먼저 취소하세요." :
                queueWindow?.HasPrompt == true ? "자막 작업 창의 대화 상자를 먼저 닫아 주세요." : MaintenanceHint);
            return;
        }
        MaintenanceActive = true;
        try
        {
            searchDelay.Stop();
            storeRefresh.Stop();
            resizeDelay.Stop();
            TearDownPage();
            var sources = RemovalBatch.Capture(Db, chosen);
            var mode = missingOnly || Scope == Section.Offline ? RemovalMode.Missing : RemovalMode.List;
            var dialog = new RemovalDialog(this, sources, mode, missingOnly);
            dialog.Window.ShowForm();
            if (dialog.Committed > 0)
            {
                previousScan = null;
                ResetCaptionSelection();
                ClearVisits();
                Jobs.ForgetRemovedTickets();
                Toast($"영상 {dialog.Committed:N0}개를 목록에서 제거했습니다.");
            }
        }
        catch (Exception ex)
        {
            Paths.Log("removal-dialog", ex);
            Sheet.Info(this, "일괄 삭제", ex.Message);
        }
        finally
        {
            MaintenanceActive = false;
            Refresh(false);
        }
    }
}

public sealed partial class CaptionTasks
{
    internal void ForgetRemovedTickets()
    {
        if (Busy || !Items.Any(t => db.FindMovie(t.Key) == null)) return;
        var keep = Items.Where(t => db.FindMovie(t.Key) != null).ToArray();
        Items.Clear();
        foreach (var item in keep) Items.Add(item);
        savedCount = keep.Count(t => t.State == CaptionState.Saved);
        reviewCount = keep.Count(t => t.State == CaptionState.Review);
        skippedCount = keep.Count(t => t.State == CaptionState.Skipped);
        stoppedCount = keep.Count(t => t.State == CaptionState.Stopped);
        failedCount = keep.Count(t => t.State == CaptionState.Failed);
        Changed?.Invoke();
        NotifyHistory();
    }
}

internal sealed class RemovalConfirmation
{
    internal readonly Sheet Window;
    internal readonly TextBox Phrase = Input();
    internal readonly Button Accept;
    internal bool Ready => mode != RemovalMode.Recycle || Phrase.Text.Trim() == "휴지통";
    readonly RemovalMode mode;

    internal RemovalConfirmation(Sheet owner, RemovalMode action, int count, string volume)
    {
        mode = action;
        bool recycle = mode == RemovalMode.Recycle;
        Window = new(owner, "일괄 삭제 확인", 526);
        Window.Body.Put(Txt(recycle ? $"원본 영상 {count:N0}개를 휴지통으로 옮길까요?" :
            mode == RemovalMode.List ? $"영상 {count:N0}개를 목록에서만 제거할까요?" :
            $"연결 끊긴 영상 {count:N0}개의 등록을 지울까요?", 18, recycle ? Rose : White, true, true));
        Window.Body.Put(Txt(recycle
            ? $"총 {volume}의 원본을 Windows 휴지통으로 옮기고 성공한 항목만 목록에서 제거합니다. 휴지통이 가득 차거나 비워지면 원본을 잃을 수 있습니다."
            : "영상 파일은 건드리지 않습니다. 선택한 항목의 별점, 북마크와 시청 기록도 목록에서 사라집니다.",
            14, Soft, false, true).Space(0, 12)).LineHeight = 22;
        Window.Body.Put(Txt("작업 전에 보관함을 백업합니다. 백업에 원본 영상과 외부 자막 파일은 포함되지 않습니다.",
            13, Amber, false, true).Space(0, 10));
        if (recycle) Window.Body.Put(Field("계속하려면 ‘휴지통’을 입력하세요", Phrase).Space(0, 17));
        Window.Option("취소");
        Accept = Window.Option(recycle ? "휴지통으로 이동" : "목록에서 제거", () =>
        {
            if (Ready) Window.Finish();
        }, style: "danger");
        Accept.IsEnabled = Ready;
        Phrase.TextChanged += (_, _) => Accept.IsEnabled = Ready;
    }
}

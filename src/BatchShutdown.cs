using System.Windows;

namespace MoaPlay;

public partial class Shell
{
    internal readonly WindowsPower Power = new();
    internal PowerCountdown? Countdown { get; private set; }
    internal string PowerResult { get; private set; } = "";
    bool keepingAwake, sleepWarning;

    void SetAwake(bool enable)
    {
        if (enable == keepingAwake) return;
        try
        {
            if (!Power.Awake(enable)) throw new IOException("절전 상태 설정 실패");
            keepingAwake = enable;
            sleepWarning = false;
        }
        catch (Exception ex)
        {
            if (sleepWarning) return;
            sleepWarning = true;
            Paths.Log("batch-awake", ex);
            if (enable) Toast("자동 절전을 막을 수 없습니다. Windows 전원 설정을 확인하세요.");
        }
    }

    void PowerChanged()
    {
        if (closing) return;
        if (Jobs.Items.Count == 0 || Jobs.InBatch) PowerResult = "";
        if (Countdown != null && (Jobs.Busy || Jobs.Items.Count == 0 || Countdown.BatchId != Jobs.BatchId))
            CancelPowerOff("작업 목록이 바뀌어 PC 종료를 취소했습니다.");
        SetAwake(Jobs.KeepingAwake || Countdown != null);
    }

    void PowerStatus(string text)
    {
        if (closing) return;
        PowerResult = text;
        queueWindow?.ShowPowerResult();
        Toast(text);
    }

    string PowerBlock(int id)
    {
        if (SavingBackup || PrivacyScreen.Hidden || closing || !IsLoaded || Dispatcher.HasShutdownStarted || Jobs.BatchId != id || Jobs.Busy ||
            Jobs.Items.Count == 0 || MaintenanceActive || RestartRequired || PendingInstall != null ||
            importing != null || CatalogJobs.Busy)
            return "다른 작업이 있어 PC 종료를 취소했습니다.";
        if (PlayerWindow?.HasCaptionDraft == true)
            return "저장하지 않은 자막이 있어 PC 종료를 취소했습니다.";
        if (System.Windows.Interop.ComponentDispatcher.IsThreadModal ||
            HasPrompt || queueWindow?.HasPrompt == true || PlayerWindow?.HasPrompt == true)
            return "확인 중인 창이 있어 PC 종료를 취소했습니다.";
        if (PlayerWindow?.ActivePlayback == true)
            return "영상 재생 중이라 PC 종료를 취소했습니다.";
        return "";
    }

    void EndBatch(BatchEnd end)
    {
        if (closing || end.Id != Jobs.BatchId || Jobs.Busy) return;
        Refresh(false);
        if (end.Choice == BatchPowerOff.Off)
        {
            Toast("자막 작업 종료   ·   " + end.Summary);
            return;
        }
        if (!end.CanPowerOff)
        {
            PowerStatus(end.Interrupted ? "작업을 중지해 PC 종료를 취소했습니다." :
                end.Written == 0 ? "새로 저장한 자막이 없어 PC를 종료하지 않습니다." :
                "실패한 영상이 있어 PC를 종료하지 않습니다. 작업 목록을 확인하세요.");
            return;
        }
        try
        {
            string blocked = PowerBlock(end.Id);
            if (blocked != "") { PowerStatus(blocked); return; }
            var notice = new PowerCountdown(end, CheckCountdown);
            Countdown = notice;
            notice.Closed += (_, _) =>
            {
                if (Countdown != notice) return;
                Countdown = null;
                SetAwake(Jobs.KeepingAwake);
                UpdateQueueLink();
                PowerStatus("PC 종료를 취소했습니다. 저장한 자막은 유지됩니다.");
            };
            SetAwake(true);
            UpdateQueueLink();
            PowerStatus("자막 작업이 끝났습니다. 60초 후 PC를 종료합니다.");
            notice.Show();
        }
        catch (Exception ex)
        {
            Paths.Log("power-countdown", ex);
            CancelPowerOff("종료 안내를 표시할 수 없어 PC 종료를 취소했습니다.");
        }
    }

    void CancelPowerOff(string message)
    {
        var window = Countdown;
        Countdown = null;
        SetAwake(!closing && Jobs.KeepingAwake);
        window?.Close();
        if (closing) return;
        UpdateQueueLink();
        PowerStatus(message);
    }

    async void CheckCountdown(PowerCountdown notice)
    {
        if (Countdown != notice || closing) return;
        try
        {
            if (!notice.IsVisible || notice.WindowState == WindowState.Minimized)
            {
                CancelPowerOff("종료 안내창이 보이지 않아 PC 종료를 취소했습니다.");
                return;
            }
            string reason = PowerBlock(notice.BatchId);
            if (reason != "") { CancelPowerOff(reason); return; }
            if (notice.Remaining != 0) return;

            // Do not start Windows shutdown on a failed final save, an
            // unexpected new checkpoint, or a stale timer from a previous run.
            if (Db.PendingCaptions().Any()) { CancelPowerOff("대기 중인 자막이 있어 PC 종료를 취소했습니다."); return; }
            PlayerWindow?.FlushPlayback();
            Db.SaveSettings();
            if (Countdown != notice || closing) return;
            Countdown = null;
            notice.Close();
            SetAwake(false);
            UpdateQueueLink();
            reason = PowerBlock(notice.BatchId);
            if (reason != "") { PowerStatus(reason); return; }
            PowerStatus("Windows에 PC 종료를 요청했습니다.");
            int result = await Power.Request();
            if (result != 0) throw new IOException("Windows shutdown exit code " + result);
        }
        catch (Exception ex)
        {
            Paths.Log("batch-power-off", ex);
            if (!closing) CancelPowerOff("PC를 자동으로 종료할 수 없습니다. 자막 결과와 Windows 종료 권한을 확인하세요.");
        }
    }
}

public partial class Viewer
{
    internal bool ActivePlayback => seeking || (engine is { Loaded: true, Paused: false, AtEnd: false });
    internal void FlushPlayback() => SavePosition(true);
}

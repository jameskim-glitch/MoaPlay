using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using static MoaPlay.Ui;

namespace MoaPlay;

public partial class Shell
{
    readonly DispatcherTimer backupTimer = new() { Interval = TimeSpan.FromSeconds(25) };
    CancellationTokenSource? makingBackup;
    bool closeAfterBackup;
    internal bool SavingBackup => makingBackup != null;
    void ScheduleBackups()
    {
        backupTimer.Tick += async (_, _) =>
        {
            backupTimer.Interval = TimeSpan.FromMinutes(15);
            if (closing || RestartRequired || MaintenanceActive || PendingInstall != null || SavingBackup ||
                HasPrompt || Jobs.Busy || importing != null || CatalogJobs.Busy || Db.Items.Count == 0) return;
            try
            {
                if (Db.Local<BackupPolicy>("backup-policy") is not { Enabled: true } policy) return;
                var prior = Db.AutomaticBackups().FirstOrDefault(x => string.Equals(Path.GetDirectoryName(x.File.PathName),
                    policy.DirectoryPath, StringComparison.OrdinalIgnoreCase));
                if (prior != null && DateTime.UtcNow - prior.At < TimeSpan.FromDays(policy.Interval) &&
                    File.Exists(prior.File.PathName)) return;
                Toast(await RunBackup(policy));
            }
            catch (Exception ex)
            {
                Paths.Log("auto-backup", ex);
                if (!closing) Toast("자동 백업을 만들지 못했습니다. 저장 폴더와 남은 공간을 확인하세요.");
            }
        };
        Loaded += (_, _) => backupTimer.Start();
        Closed += (_, _) => backupTimer.Stop();
    }

    internal async Task<string> RunBackup(BackupPolicy policy)
    {
        if (SavingBackup || MaintenanceActive || closing || PendingInstall != null || RestartRequired)
            throw new InvalidOperationException("진행 중인 백업이나 데이터 관리를 먼저 마쳐 주세요.");
        using var cancel = new CancellationTokenSource();
        makingBackup = cancel;
        try
        {
            Db.SaveSettings();
            var previous = Db.AutomaticBackups();
            var outcome = await Task.Run(() => RollingBackup.Save(policy, previous, cancel.Token), cancel.Token);
            Db.CommitBackup(outcome);
            return $"자동 백업 저장 완료   ·   이전 백업 정리 {outcome.Removed.Count:N0}개" +
                (outcome.Protected == 0 ? "" : $"   ·   변경되거나 사용 중인 파일 {outcome.Protected:N0}개 보호");
        }
        finally
        {
            makingBackup = null;
            if (closeAfterBackup)
            {
                closeAfterBackup = false;
                _ = Dispatcher.BeginInvoke(new Action(Close));
            }
        }
    }

    internal void AutomaticBackupOptions(Window parent)
    {
        var policy = Db.Local<BackupPolicy>("backup-policy") ?? new();
        var w = new Sheet(parent, "자동 백업 설정", 580);
        var body = w.Body;
        var enable = body.Put(Check("모아플레이가 열려 있는 동안 자동 백업", policy.Enabled));
        body.Put(Txt("마지막 백업에서 지정한 기간이 지나면 앱을 열었을 때와 실행 중에 확인합니다. 영상 원본, 외부 자막과 연결 모델은 포함하지 않습니다.",
            13, Soft, false, true).Space(0, 8)).LineHeight = 20;
        var row = body.Put(GridOf("* * * *").Space(0, 14));
        TextBox FieldAt(string title, int value, int index)
        {
            var input = Input(value.ToString(CultureInfo.InvariantCulture));
            input.MaxLength = index == 3 ? 7 : 4;
            row.Put(Field(title, input).Space(0, 0, index == 3 ? 0 : 9), index);
            return input;
        }
        var period = FieldAt("백업 주기  ·  일", policy.Interval, 0);
        var count = FieldAt("최근 개수  ·  개", policy.Keep, 1);
        var days = FieldAt("보관 기간  ·  일", policy.Days, 2);
        var size = FieldAt("용량  ·  MB", policy.Megabytes, 3);
        body.Put(Txt("용량 0은 제한 없음입니다. 검증한 최신 1개는 항상 남기고 같은 폴더의 자동 백업에만 개수·기간·용량을 적용합니다. 수동 백업과 병합·복원 전 백업은 데이터 관리에서 정리하세요.",
            13, Soft, false, true).Space(0, 10)).LineHeight = 20;
        var dir = body.Put(GridOf("* a a").Space(0, 14));
        dir.Put(Txt("저장 위치", 14, White, true));
        string folder = policy.Folder;
        var path = body.Put(Txt(policy.DirectoryPath, 13, Soft, false, true).Space(0, 6));
        dir.Put(Btn("폴더 선택", () =>
        {
            var picker = new OpenFolderDialog { Title = "자동 백업을 저장할 로컬 폴더", Multiselect = false };
            if (picker.ShowDialog(w) == true) path.Text = folder = picker.FolderName;
        }, "", null, 32), 1);
        dir.Put(Btn("기본 위치", () => { folder = ""; path.Text = new BackupPolicy().DirectoryPath; }, "chip", null, 32).Space(6), 2);
        var last = Db.AutomaticBackups().FirstOrDefault();
        var state = body.Put(Txt(last == null ? "아직 자동 백업이 없습니다." :
            $"최근 백업   {last.At.ToLocalTime():yyyy.MM.dd HH:mm}   ·   {Times.Bytes(last.File.Bytes)}", 13, Green, true, true).Space(0, 15));
        BackupPolicy Read()
        {
            if (!int.TryParse(period.Text, out int every) || !int.TryParse(count.Text, out int keep) || !int.TryParse(days.Text, out int age))
                throw new InvalidDataException("주기, 개수와 기간을 숫자로 입력하세요.");
            if (!int.TryParse(size.Text, out int mb)) throw new InvalidDataException("보관 용량을 MB 단위 숫자로 입력하세요.");
            var value = new BackupPolicy(enable.IsChecked == true, every, keep, age, folder) { Megabytes = mb };
            if (value.Enabled) value.Validate();
            else (value with { Folder = "" }).Validate();
            return value;
        }
        w.Option("지금 백업", async () =>
        {
            if (SavingBackup) return;
            try
            {
                var next = Read();
                next.Validate();
                if (!Sheet.Confirm(w, "자동 백업 만들기", "지금 입력한 위치에 사본을 저장하고 이 폴더의 자동 백업에 보관 설정을 적용합니다.", "지금 백업")) return;
                w.Warn("");
                state.Text = "백업 파일을 만들고 있습니다…";
                state.Text = await RunBackup(next);
            }
            catch (Exception ex) { w.Warn(ex.Message); state.Text = "백업을 완료하지 못했습니다."; }
        }, false, "active");
        w.Option("닫기");
        w.Option("설정 저장", () =>
        {
            try
            {
                Db.PutLocal("backup-policy", Read());
                backupTimer.Stop();
                backupTimer.Interval = TimeSpan.FromSeconds(25);
                backupTimer.Start();
                w.Finish();
            }
            catch (Exception ex) { w.Warn(ex.Message); }
        }, true);
        w.ShowForm();
    }
}

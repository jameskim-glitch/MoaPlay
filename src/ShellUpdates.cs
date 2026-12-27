using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using static MoaPlay.Ui;

namespace MoaPlay;

public partial class Shell
{
    internal UpdateInstaller? PendingInstall { get; private set; }
    readonly DispatcherTimer updateTimer = new() { Interval = TimeSpan.FromSeconds(8) };
    readonly TextBlock updateLabel = Txt("새 버전", 14, Green, true);
    Button updateNotice = null!;
    CancellationTokenSource? automaticCheck;
    internal UpdateFeed Updates { get; } = new();
    internal UpdateRelease? Announced { get; private set; }
    internal Version? Available => Announced?.Version;
    internal bool AutoUpdates => Pref.AutoUpdates;

    void SetupUpdates(StackPanel foot)
    {
        updateNotice = foot.Put(Btn(Row(Icon("download", 17, Green).Space(0, 0, 8), updateLabel),
            () => OpenUpdates(null), "active", null, 39).Space(0, 2, 0, 5));
        updateNotice.ShowIf(false);
        updateTimer.Tick += async (_, _) =>
        {
            updateTimer.Interval = TimeSpan.FromHours(12);
            await AutoCheck(Updates);
        };
#if !AUDIT
        Loaded += (_, _) => { if (AutoUpdates) updateTimer.Start(); };
#endif
    }

    internal void SetAutomatic(bool value)
    {
        Pref.AutoUpdates = value;
        Db.SaveSettings();
        StopUpdates();
        if (!value) ShowRelease(null);
#if !AUDIT
        else
        {
            updateTimer.Interval = TimeSpan.FromHours(12);
            updateTimer.Start();
        }
#endif
    }
    void StopUpdates()
    {
        updateTimer.Stop();
        automaticCheck?.Cancel();
    }
    internal async Task AutoCheck(UpdateFeed feed)
    {
        if (!AutoUpdates || automaticCheck != null || closing || RestartRequired || MaintenanceActive || PendingInstall != null) return;
        using var life = new CancellationTokenSource();
        automaticCheck = life;
        try
        {
            // No file comparisons, file downloads or dialogs on the background timer.
            var release = await feed.Check(life.Token);
            if (!life.IsCancellationRequested && !closing && AutoUpdates && !RestartRequired && PendingInstall == null)
                ShowRelease(release);
        }
        catch { /* Playback and offline use must never depend on the update service. */ }
        finally { automaticCheck = null; }
    }
    internal void ShowRelease(UpdateRelease? release)
    {
        Announced = release != null && release.Version > UpdateFeed.Installed ? release : null;
        updateLabel.Text = $"{Available} 업데이트";
        System.Windows.Automation.AutomationProperties.SetName(updateNotice, updateLabel.Text);
        updateNotice.ShowIf(Available != null && AutoUpdates);
    }

    void UpdateSettingsRow(Sheet settings)
    {
        var row = settings.Body.Put(GridOf("* a").Space(0, 0, 0, 16));
        var info = Txt("", 13, Soft).Space(0, 5);
        void RefreshInfo() => info.Text = $"현재 {UpdateFeed.Installed}   ·   " +
            (Available != null ? $"새 버전 {Available}" : AutoUpdates ? "자동 확인 켜짐" : "자동 확인 꺼짐");
        RefreshInfo();
        row.Put(Col(Txt("앱 업데이트", 15, White, true), info,
            Btn("현재 버전 변경 내역", () => ReleaseNotes.Show(settings), "ghost", null, 30)
                .Space(0, 5).At(HorizontalAlignment.Left)));
        row.Put(ActionBtn("refresh", "업데이트 확인", () => { OpenUpdates(settings); RefreshInfo(); }, "active"), 1);
        settings.Body.Put(Rule().Space(0, 0, 0, 16));
    }

    internal void OpenUpdates(Sheet? settings, UpdateFeed? feed = null, string? testFolder = null)
    {
        if (closing || RestartRequired || PendingInstall != null || MaintenanceActive) return;
        StopUpdates();
        var dialog = new UpdateDialog(this, (Window?)settings ?? this, feed ?? Updates, testFolder ?? UpdateInstaller.Location);
        try { dialog.Window.ShowDialog(); }
        finally
        {
            PendingInstall = dialog.Installer;
            MaintenanceActive = false;
#if !AUDIT
            if (PendingInstall == null && AutoUpdates && !closing)
            {
                updateTimer.Interval = TimeSpan.FromHours(12);
                updateTimer.Start();
            }
#endif
        }
        if (PendingInstall == null) return;
        if (settings != null) settings.Close();
        else Close();
    }

    internal bool BeginUpdate()
    {
        if (!CanMaintain || MaintenanceActive) return false;
        MaintenanceActive = true;
        foreach (var tile in Tiles.Children.OfType<VideoTile>()) tile.StopPreview();
        foreach (var tile in Tiles.Children.OfType<BookmarkTile>()) tile.Frame.CancelPending();
        return true;
    }
    internal void EndUpdate() => MaintenanceActive = false;
}

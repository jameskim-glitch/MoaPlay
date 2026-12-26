#if AUDIT
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace MoaPlay;

public static partial class UiAudit
{
    internal static void RestartChild(App app, string expected, string[] args)
    {
        int status = 1;
        try
        {
            // This branch is compiled only in the test build. Use normal data
            // directory resolution in the child and require the exact empty path.
            if (args.Length != 0 || Paths.Root != expected || !Path.IsPathFullyQualified(expected) ||
                !Directory.Exists(expected) || File.Exists(Paths.Db) || Directory.EnumerateFiles(expected, "*.zip").Any())
                return;
            using var db = new Library();
            var window = new Shell(db);
            Hide(window);
            window.Show();
            if (db.Items.Count == 0 && db.Settings.Folders.Count == 0 && db.Settings.Preview &&
                db.Settings.AutoCatalog && db.KnownBackups().Count == 0 && db.CaptionCopies().Count == 0)
                status = 0;
            window.Close();
        }
        catch { status = 2; }
        finally { app.Shutdown(status); }
    }

    static async Task DataScreen(App app, string sandbox)
    {
        using var db = new Library();
        db.Settings.Preview = db.Settings.AutoCatalog = false;
        db.SaveSettings();
        var items = Enumerable.Range(1, 12).Select(i => new Movie
        {
            FilePath = Path.Combine(sandbox, $"테스트-{i}.mp4"),
            Title = $"테스트 영상 {i}", Plays = i <= 7 ? i : 0, Duration = 60,
            Bookmarks = i <= 5 ? [new(12, null, "주요 장면")] : []
        }).ToArray();
        items[0].SetInfo(new WorkInfo { ProductId = "adn00414", SourceCode = "ADN-414", TitleJa = "テスト" }, false);
        db.Import(items);
        File.WriteAllBytes(Path.Combine(Paths.Cache, Guid.NewGuid().ToString("N") + ".jpg"), new byte[188235]);
        File.WriteAllBytes(Artwork.PathFor(new string('c', 64)), new byte[396001]);
        new FilmCache().Clear();
        string backup = Path.Combine(Paths.Root, "복원전-20261201-123456789.zip");
        string outside = Path.Combine(sandbox, "내 백업.zip");
        Archive.Save(db, backup);
        Archive.Save(db, outside);
        db.RememberBackup(outside);
        var shell = new Shell(db);
        Hide(shell);
        shell.Show();
        Sheet? View(string title) => app.Windows.OfType<Sheet>().FirstOrDefault(w => w.Title == title && w.IsVisible);
        static Button Command(Sheet sheet, string text) => sheet.Commands.Children.OfType<Button>().Single(b => b.Content?.ToString() == text);
        void Schedule(Action action) => app.Dispatcher.BeginInvoke(DispatcherPriority.Background, action);
        Schedule(shell.Settings);
        await Until(() => View("설정 및 백업") != null, "settings opened");
        var settings = View("설정 및 백업")!;
        Snap(settings, "data-settings");
        var button = Children<Button>(settings).Single(b => b.ToolTip?.ToString() == "데이터 관리");
        Schedule(() => Press(button));
        const string title = "개인정보 및 데이터 관리", full = "모든 앱 데이터 완전 삭제";
        static Button[] Options(Sheet w) => Children<Button>(w).Where(b => b.Tag is Cleanup).ToArray();
        await Until(() => View(title) is { } w && Options(w).Count(b => b.IsEnabled) == 7, "seven available data management actions");
        var manager = View(title)!;
        Press(Children<Button>(manager).Single(b => b.ToolTip?.ToString() == "용량 다시 계산"));
        Check(Options(manager).All(b => !b.IsEnabled), "read-only calculation disables deletion");
        Press(Command(manager, "검사 중지"));
        await Until(() => View(title) == null && !shell.MaintenanceActive, "cancel calculation and release library");
        Check(File.Exists(outside) && File.Exists(backup) && db.Items.Count == 12, "read cancellation leaves all data available");
        Schedule(() => Press(button));
        await Until(() => View(title) is { } w && Options(w).Count(b => b.IsEnabled) == 7, "reopen after cancelling read");
        manager = View(title)!;
        Snap(manager, "data-manager");
        Button Select(Cleanup mode) => Options(manager).Single(b => b.Tag is Cleanup tag && tag == mode);
        foreach (var mode in Enum.GetValues<Cleanup>().Where(x => x != Cleanup.Everything))
        {
            string caption = DataManager.Title(mode);
            Schedule(() => Press(Select(mode)));
            await Until(() => View(caption) != null, "review " + mode);
            var window = View(caption)!;
            Check(Command(window, "취소").IsCancel && !window.Commands.Children.OfType<Button>().Any(b => b.IsDefault), "safe default " + mode);
            Press(Command(window, "취소"));
            await Until(() => View(caption) == null && manager.IsEnabled, "cancel " + mode);
        }
        async Task<Sheet> Confirm()
        {
            Schedule(() => Press(Select(Cleanup.Everything)));
            await Until(() => View(full) != null, "full reset review");
            var prompt = View(full)!;
            var input = Children<TextBox>(prompt).Single();
            var consent = Children<CheckBox>(prompt).Single();
            var execute = Command(prompt, "삭제 후 다시 시작");
            Check(!execute.IsEnabled && !execute.IsDefault && consent.IsChecked == false, "no default deletion or implied consent");
            Check(Children<TextBlock>(prompt).Any(t => t.Text == outside), "outside path shown in full");
            input.Text = "완전 삭제";
            consent.IsChecked = true;
            Check(!execute.IsEnabled, "incorrect phrase cannot submit");
            consent.IsChecked = false;
            input.Text = "완전삭제";
            Check(!execute.IsEnabled, "outside backup still requires consent");
            consent.IsChecked = true;
            Check(execute.IsEnabled && Command(prompt, "취소").IsCancel, "both validations enable deletion");
            return prompt;
        }
        var first = await Confirm();
        Snap(first, "data-confirm");
        Press(Command(first, "취소"));
        await Until(() => View(full) == null && manager.IsEnabled, "cancel full reset");
        Check(db.Items.Count == 12 && db.Items.Count(m => m.HasHistory) == 7 && File.Exists(backup) && File.Exists(outside),
            "cancelled actions left everything untouched");
        var last = await Confirm();
        Schedule(() => Press(Command(last, "삭제 후 다시 시작")));
        await Until(() => View("삭제 완료") != null, "UI verified successful full reset", 20000);
        Check(!File.Exists(Paths.Db) && !File.Exists(backup) && !File.Exists(outside), "both kinds of backups and database removed");
        Press(Command(View("삭제 완료")!, "확인"));
        await Until(() => shell.RestartRequired && !shell.IsVisible && !manager.IsVisible && !settings.IsVisible, "clean shutdown requests one restart");
        Check(!File.Exists(Paths.Db), "shutdown does not resave previous settings");
        var start = App.RestartCommand();
        start.Environment.Remove("MOAPLAY_TEST_ROOT");
        start.Environment["MOAPLAY_DATA_DIR"] = start.Environment["MOAPLAY_VERIFY_RESTART"] = Paths.Root;
        using var child = System.Diagnostics.Process.Start(start) ?? throw new IOException("restart failed");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(24));
        await child.WaitForExitAsync(timeout.Token);
        Check(child.ExitCode == 0 && File.Exists(Paths.Db), "new process reopens a default shell without old launch arguments");
        using var clean = new Library();
        Check(clean.Items.Count == 0 && clean.Settings.Folders.Count == 0 && clean.KnownBackups().Count == 0 &&
            !Directory.EnumerateFiles(Paths.Root, "*.zip").Any(), "empty restart without a replacement backup");
    }
}
#endif

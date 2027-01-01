#if AUDIT
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace MoaPlay;

public static partial class UiAudit
{
    static async Task UpdateScreen(App app, string root, AuditUpdateServer server, UpdateFeed feed)
    {
        using var db = new Library();
        db.Settings.Preview = false;
        db.Settings.AutoCatalog = false;
        var shell = new Shell(db);
        Hide(shell);
        shell.Show();
        Sheet? View(string title) => app.Windows.OfType<Sheet>().FirstOrDefault(w => w.Title == title && w.IsVisible);
        void Schedule(Action action) => app.Dispatcher.BeginInvoke(DispatcherPriority.Background, action);
        static Button Command(Sheet sheet, string text) => sheet.Commands.Children.OfType<Button>().Single(b => b.Content?.ToString() == text);
        static bool Has(Sheet w, string s) => Children<TextBlock>(w).Any(t => t.Text.Contains(s, StringComparison.Ordinal));
        int requests = server.Requests;
        shell.SetAutomatic(false);
        await shell.AutoCheck(feed);
        Check(shell.Available == null && server.Requests == requests, "disabled timer sends no request");
        shell.SetAutomatic(true);
        server.Offline = true;
        await shell.AutoCheck(feed);
        Check(shell.Available == null && shell.IsEnabled && View("앱 업데이트") == null, "offline startup is silent");
        server.Offline = false;
        await shell.AutoCheck(feed);
        Check(shell.Available == server.Version, "new release detected");
        await Until(HasVersion, "new release shown in sidebar");
        bool HasVersion() => Children<TextBlock>(shell).Any(t => t.IsVisible && t.Text == $"{server.Version} 업데이트");
        var future = server.Version;
        server.Version = UpdateFeed.Installed;
        await shell.AutoCheck(feed);
        Check(shell.Available == null && !HasVersion(), "current version clears sidebar");
        Schedule(shell.Settings);
        await Until(() => View("설정 및 백업") != null, "settings include updates");
        var settings = View("설정 및 백업")!;
        int beforeNotes = server.Requests;
        var notes = ReleaseNotes.Read(ReleaseNotes.Current);
        Check(notes.Length == 5 && new[] { "FHD", "재출시판", "공식 표지만 받음", "미조회·실패·표지만 다시 찾기", "정보 붙여넣기" }
            .All(title => notes.Any(n => n.Text.Contains(title))), "identifier recovery and local fill in installed notes");
        Schedule(() => Press(Children<Button>(settings).Single(b => b.Content?.ToString() == "현재 버전 변경 내역")));
        await Until(() => View($"{UpdateFeed.Installed} 변경 내역") is { } v && notes.All(n => Has(v, n.Text)), "installed notes available offline");
        View($"{UpdateFeed.Installed} 변경 내역")!.Close();
        Check(beforeNotes == server.Requests, "local notes do not check for updates");
        Check(Children<Button>(settings).Any(b => b.ToolTip?.ToString() == "업데이트 확인"), "manual entry point visible");
        Schedule(() => shell.OpenUpdates(settings, feed, root));
        await Until(() => View("앱 업데이트") is { } w && Has(w, "최신 버전을"), "already up to date");
        var dialog = View("앱 업데이트")!;
        Check(Has(dialog, notes[0].Text) && !Has(dialog, "재생 목록 정렬 개선"), "installed notes match the running build");
        Snap(dialog, "app-update");
        var auto = Children<CheckBox>(dialog).Single();
        auto.IsChecked = false;
        auto.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        Check(!db.Settings.AutoUpdates, "toggle immediately disables background polling");
        server.Offline = true;
        Press(Command(dialog, "다시 확인"));
        await Until(() => Has(dialog, "연결할 수 없습니다"), "manual offline error");
        Check(Has(dialog, notes[1].Text), "current notes stay visible after failed check");
        server.Offline = false;
        server.Version = future;
        File.WriteAllText(Path.Combine(root, "MoaPlay.exe"), "old executable");
        File.WriteAllText(Path.Combine(root, "사용법.html"), "old");
        Press(Command(dialog, "다시 확인"));
        await Until(() => Command(dialog, "다운로드 후 다시 시작").IsVisible && Has(dialog, "MoaPlay.exe"), "newer version lists changed files");
        Check(Has(dialog, "자막 표시 개선") && Has(dialog, "재생 목록 정렬 개선") && !Has(dialog, "example.invalid"), "remote notes shown without active links");
        Schedule(() => Press(Children<Button>(dialog).Single(b => b.Content?.ToString() == "변경 내역 전체 보기")));
        await Until(() => View($"{future} 변경 내역") is { } v && Has(v, "앱에서 업데이트하세요."), "open full upcoming notes");
        View($"{future} 변경 내역")!.Close();
        Snap(dialog, "update-preview");
        int ranges = server.Ranges.Count;
        Schedule(() => Press(Command(dialog, "다운로드 후 다시 시작")));
        await Until(() => View("업데이트 및 다시 시작") != null, "explicit restart confirmation");
        Press(Command(View("업데이트 및 다시 시작")!, "취소"));
        await Until(() => dialog.IsEnabled && View("업데이트 및 다시 시작") == null, "cancel update");
        Check(server.Ranges.Count == ranges && !shell.MaintenanceActive && !shell.AutoUpdates, "no archive downloads before confirmation");
        Press(Command(dialog, "닫기"));
        await Until(() => settings.IsEnabled && !dialog.IsVisible, "return to settings");
        Press(Command(settings, "닫기"));
        await Until(() => shell.IsEnabled && !settings.IsVisible, "return to library");
        shell.Close();
        using var reopened = new Library();
        Check(!reopened.Settings.AutoUpdates && reopened.Items.Count == 0, "automatic check preference persisted");
    }
}
#endif

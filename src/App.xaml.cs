using System.Windows;
using System.Windows.Threading;
using System.Windows.Controls;
using System.IO;

namespace MoaPlay;

public partial class App : Application
{
    Mutex? instance;
    internal const string InstanceName = @"Local\MoaPlay.Library.1";
    // Launch the same executable with no old media arguments or working directory.
    internal static System.Diagnostics.ProcessStartInfo RestartCommand() =>
        new(Environment.ProcessPath ?? throw new IOException())
        {
            UseShellExecute = false,
            WorkingDirectory = AppContext.BaseDirectory
        };
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try
        {
            if (e.Args.Length > 0 && e.Args[0] == "--install-update")
            {
                Shutdown(UpdateInstaller.Worker(e.Args));
                return;
            }
#if AUDIT
            UiAudit.Configure(e.Args);
            if (Environment.GetEnvironmentVariable("MOAPLAY_VERIFY_RESTART") is { Length: > 0 } expected)
            {
                UiAudit.RestartChild(this, expected, e.Args);
                return;
            }
#endif
            if (e.Args.Length == 2 && e.Args[0] == "--caption-session")
            {
                Paths.Init();
                Shutdown(Task.Run(() => Speech.SessionWorker(e.Args[1])).GetAwaiter().GetResult());
                return;
            }
            if (e.Args.Length == 2 && e.Args[0] == "--caption-worker")
            {
                Paths.Init();
                var status = Task.Run(() => Speech.Worker(e.Args[1])).GetAwaiter().GetResult();
                Shutdown(status);
                return;
            }
#if AUDIT
            if (e.Args.Contains("--models-live"))
            {
                UiAudit.ModelRun(this);
                return;
            }
            if (e.Args.Contains("--captions-check"))
            {
                UiAudit.CaptionsRun(this);
                return;
            }
            if (e.Args.Contains("--translation-check"))
            {
                UiAudit.TranslationRun(this);
                return;
            }
            if (e.Args.Contains("--review-check"))
            {
                UiAudit.ReviewRun(this);
                return;
            }
            if (e.Args.Contains("--automation-check"))
            {
                UiAudit.AutomationRun(this);
                return;
            }
            if (e.Args.Contains("--queue-check"))
            {
                UiAudit.QueueRun(this);
                return;
            }
            if (e.Args.Contains("--changes-check"))
            {
                UiAudit.ChangesRun(this);
                return;
            }
            if (e.Args.Contains("--folders-check"))
            {
                UiAudit.FoldersRun(this);
                return;
            }
            if (e.Args.Contains("--works-check"))
            {
                UiAudit.WorksRun(this);
                return;
            }
            if (e.Args.Contains("--ribbon-check"))
            {
                UiAudit.RibbonRun(this);
                return;
            }
            if (e.Args.Contains("--visits-check"))
            {
                UiAudit.VisitsRun(this);
                return;
            }
            if (e.Args.Contains("--rules-check"))
            {
                UiAudit.RulesRun(this);
                return;
            }
            if (e.Args.Contains("--delta-check"))
            {
                UiAudit.DeltaRun(this);
                return;
            }
            if (e.Args.Contains("--health-check"))
            {
                UiAudit.HealthRun(this);
                return;
            }
            if (e.Args.Contains("--restore-check"))
            {
                UiAudit.RestoreRun(this);
                return;
            }
            if (e.Args.Contains("--split-check"))
            {
                UiAudit.SplitRun(this);
                return;
            }
            if (e.Args.Contains("--removal-check"))
            {
                UiAudit.RemovalRun(this);
                return;
            }
            if (e.Args.Contains("--groups-check"))
            {
                UiAudit.GroupsRun(this);
                return;
            }
            if (e.Args.Contains("--watchlist-check"))
            {
                UiAudit.WatchListRun(this);
                return;
            }
            if (e.Args.Contains("--organize-check"))
            {
                UiAudit.OrganizeRun(this);
                return;
            }
            if (e.Args.Contains("--playorder-check"))
            {
                UiAudit.PlaybackOrderRun(this);
                return;
            }
            if (e.Args.Contains("--collection-check"))
            {
                UiAudit.CollectionRun(this);
                return;
            }
            if (e.Args.Contains("--inference-check"))
            {
                UiAudit.InferenceRun(this);
                return;
            }
            if (e.Args.Contains("--librarytools-check"))
            {
                UiAudit.LibraryToolsRun(this);
                return;
            }
            if (e.Args.Contains("--playtools-check"))
            {
                UiAudit.PlayToolsRun(this);
                return;
            }
            if (e.Args.Contains("--terms-check"))
            {
                UiAudit.TermsRun(this);
                return;
            }
            if (e.Args.Contains("--resume-check"))
            {
                UiAudit.ResumeRun(this);
                return;
            }
            if (e.Args.Contains("--batch-check"))
            {
                UiAudit.BatchRun(this);
                return;
            }
            if (e.Args.Contains("--power-check"))
            {
                UiAudit.PowerRun(this);
                return;
            }
            if (e.Args.Contains("--update-check"))
            {
                UiAudit.UpdateRun(this);
                return;
            }
            if (e.Args.Contains("--data-check"))
            {
                UiAudit.DataRun(this);
                return;
            }
            if (e.Args.Contains("--scene-check"))
            {
                UiAudit.SceneRun(this);
                return;
            }
            if (e.Args.Contains("--seek-check"))
            {
                UiAudit.SeekRun(this);
                return;
            }
            if (e.Args.Contains("--films-check") || e.Args.Contains("--films-live"))
            {
                UiAudit.FilmsRun(this, e.Args.Contains("--films-live"));
                return;
            }
            if (e.Args.Contains("--people-check"))
            {
                UiAudit.PeopleRun(this);
                return;
            }
            if (e.Args.Contains("--catalog-check"))
            {
                UiAudit.StoreRun(this);
                return;
            }
            if (e.Args.Contains("--catalog-live"))
            {
                AuditStore.Run(this);
                return;
            }
            if (e.Args.Contains("--ui-test"))
            {
                UiAudit.Run(this);
                return;
            }
            if (e.Args.Any(a=>a.StartsWith("--") && a.EndsWith("-check")))
            {
                Shutdown(2); // A misspelled test option must never launch the normal application.
                return;
            }
#endif
            instance = new Mutex(true, InstanceName, out bool first);
            if (!first)
            {
                MessageBox.Show("모아플레이가 이미 실행 중입니다. 열려 있는 창에서 영상을 추가하세요.", "모아플레이");
                Shutdown();
                return;
            }
            Paths.Init();
            DispatcherUnhandledException += Report;
            var library = new Library();
            var main = new Shell(library);
            MainWindow = main;
            main.Closed += (_, _) =>
            {
                Speech.ReleaseHost();
                library.Dispose();
                if (main.PendingInstall is { } install)
                    install.Commit();
                else if (main.RestartRequired)
                {
                    // Do not pass startup arguments (they may contain the original
                    // media folders). The replacement process gets a fresh library.
                    instance?.Dispose();
                    instance = null;
                    try
                    {
                        using var child = System.Diagnostics.Process.Start(RestartCommand()) ?? throw new IOException();
                    }
                    catch
                    {
                        MessageBox.Show("자동으로 다시 열지 못했습니다. MoaPlay.exe를 직접 실행해 주세요.", "모아플레이");
                    }
                }
                Shutdown();
            };
            main.Show();
            UpdateInstaller.Started();
            string[] paths = e.Args.Where(x => Directory.Exists(x) || File.Exists(x) && Scanner.Video(x)).ToArray();
            if (paths.Length != 0)
                main.Dispatcher.BeginInvoke(() => main.Add(paths));
        }
        catch (Exception ex)
        {
            Paths.Log("startup", ex);
            if (!e.Args.Contains("--caption-worker") && !e.Args.Contains("--caption-session"))
                MessageBox.Show("프로그램을 시작할 수 없습니다.\n" + ex.GetBaseException().Message + "\n\n기록 위치  " + Paths.Root, "모아플레이", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }
    void Report(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Paths.Log("ui", e.Exception);
        e.Handled = true;
        if (e.Exception is OperationCanceledException)
            return;
        MessageBox.Show("요청한 작업을 완료하지 못했습니다.\n" + e.Exception.GetBaseException().Message, "모아플레이", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
    protected override void OnExit(ExitEventArgs e)
    {
        instance?.Dispose();
        Speech.ReleaseHost();
        base.OnExit(e);
    }
}


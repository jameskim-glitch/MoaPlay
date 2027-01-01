using System.Windows;
using System.Windows.Controls;
using static MoaPlay.Ui;

namespace MoaPlay;

// Keep IO, ZIP decoding and hashing off the dispatcher. Only the owning
// command waits. SQLite writes and the final conflict checks stay on the UI
// thread. Cancellation never publishes a partial operation.
internal static class ArchiveWork
{
    internal static T Run<T>(Window? owner, string action, Func<CancellationToken, T> work)
    {
        if (owner == null) return work(default);
        using var stop = new CancellationTokenSource();
        var w = new Sheet(owner, action, 476);
        var status = w.Body.Put(Txt("필요한 파일을 확인하는 중입니다. 영상과 외부 자막은 그대로 유지합니다.", 14, Soft, false, true));
        w.Body.Put(new ProgressBar { Height = 5, IsIndeterminate = true, Foreground = Paint(Green),
            Background = Paint(Line), BorderThickness = new(0) }.Space(0, 16));
        bool complete = false;
        T result = default!;
        Exception? failure = null;
        var cancel = w.Option("취소");
        w.Closing += (_, e) =>
        {
            if (complete || w.Dispatcher.HasShutdownStarted) return;
            e.Cancel = true;
            if (!stop.IsCancellationRequested)
            {
                cancel.IsEnabled = false;
                status.Text = "현재 작업을 안전하게 중지하고 있습니다.";
                stop.Cancel();
            }
        };
        w.Loaded += async (_, _) =>
        {
            try { result = await Task.Run(() => work(stop.Token), stop.Token); }
            catch (Exception ex) { failure = ex; }
            finally
            {
                complete = true;
                if (w.IsVisible) w.Finish();
            }
        };
        if (!w.ShowForm() || !complete || stop.IsCancellationRequested)
            throw new OperationCanceledException("취소했습니다. 보관함은 변경되지 않았습니다.");
        if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        return result;
    }

    internal static (BackupFile File, CollectionArchive Archive) Read(Window? owner, string path, BackupFile? expected = null)
        => Run(owner, "백업 확인", ct =>
        {
            SafeRemoval.CheckParents(path);
            using var guard = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var file = BackupFile.Inspect(path, ct);
            if (expected != null && file != expected) throw new InvalidDataException("백업이 변경되었습니다. 원래 ZIP을 확인하세요.");
            ct.ThrowIfCancellationRequested();
            return (file, Archive.Load(path));
        });
}

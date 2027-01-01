#if AUDIT
using System.Runtime.InteropServices;

namespace MoaPlay;

internal static partial class WindowsRecycle
{
    internal static bool RefusesPermanent(RemovalCandidate sample)
    {
        var guard = new Transfer(sample, CancellationToken.None);
        return guard.PreDeleteItem(0, null!) == Abort && !guard.Approved;
    }

    // This optional test only restores the specific shell item handed back
    // to it. Never enumerate the bin or locate an entry by a reused name.
    internal static bool TestRoundTrip(RemovalCandidate sample, string root)
    {
        string path = sample.Source.PathName;
        if (Path.GetDirectoryName(path) != root || !Path.GetFileName(path).StartsWith("모아플레이 재활용 시험 ") ||
            sample.File == null || RemovalBatch.CheckVideo(sample.Source) != sample.File)
            throw new InvalidOperationException("Unexpected test file");
        IShellItem? recycled = Recycle(sample, CancellationToken.None);
        if (recycled == null || File.Exists(path)) throw new IOException("Missing Recycle Bin receipt");
        var op = Operation();
        var destination = Open(root);
        try
        {
            op.SetOperationFlags(Silent | NoErrorUi | EarlyFailure | NoRecursion | NoConnected);
            op.MoveItem(recycled, destination, Path.GetFileName(path), IntPtr.Zero);
            op.PerformOperations();
            op.GetAnyOperationsAborted(out bool aborted);
            if (aborted || !File.Exists(path)) throw new IOException("Shell restore failed");
        }
        finally
        {
            Marshal.ReleaseComObject(destination);
            Marshal.ReleaseComObject(recycled);
            Marshal.ReleaseComObject(op);
        }
        return true;
    }
}
#endif

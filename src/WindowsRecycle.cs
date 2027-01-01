using System.Runtime.InteropServices;

namespace MoaPlay;

// The only path from an explicit video removal request to the Windows shell.
// Do not replace this with File.Delete, SHFileOperation, or a "try undo" API
// that silently deletes permanently when the bin cannot accept a file.
internal static partial class WindowsRecycle
{
    const uint Silent = 0x4, NoConfirmation = 0x10, AllowUndo = 0x40, NoErrorUi = 0x400;
    const uint NoRecursion = 0x1000, NoConnected = 0x2000, WarnOnPermanent = 0x4000, RecycleOnDelete = 0x80000, EarlyFailure = 0x100000;
    const uint Flags = Silent | NoConfirmation | AllowUndo | NoErrorUi | NoRecursion | NoConnected | WarnOnPermanent | RecycleOnDelete | EarlyFailure;
    const uint TransferRecycle = 0x80; // TSF_DELETE_RECYCLE_IF_POSSIBLE
    const int Abort = unchecked((int)0x80004004);
    static readonly Guid ClassId = new("3AD05575-8857-4850-9277-11B85BDB8E09");

    internal static Task<T> OnShellThread<T>(Func<T> action)
    {
        var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new Thread(() =>
        {
            try
            {
                int init = CoInitializeEx(IntPtr.Zero, 2);
                Marshal.ThrowExceptionForHR(init);
                try { result.TrySetResult(action()); }
                finally { CoUninitialize(); }
            }
            catch (Exception ex) { result.TrySetException(ex); }
        }) { IsBackground = true, Name = "MoaPlay.Recycle" };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        return result.Task;
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    sealed class Transfer : IProgressSink
    {
        readonly RemovalCandidate candidate;
        readonly CancellationToken ct;
        internal bool Approved { get; private set; }
        internal IShellItem? Receipt { get; private set; }
        internal string Refusal { get; private set; } = "";

        internal Transfer(RemovalCandidate row, CancellationToken token) { candidate = row; ct = token; }
        int Reject(string reason) { Refusal = reason; return Abort; }
        public int PreDeleteItem(uint flags, IShellItem item)
        {
            try
            {
                if (ct.IsCancellationRequested || Approved || (flags & TransferRecycle) == 0)
                    return Reject("휴지통을 사용할 수 없거나 작업이 중지되었습니다.");
                item.GetDisplayName(0x80058000, out string path); // SIGDN_FILESYSPATH
                if (!path.Equals(candidate.Source.PathName, StringComparison.OrdinalIgnoreCase) ||
                    RemovalBatch.CheckVideo(candidate.Source) != candidate.File)
                    return Reject("파일 경로나 내용이 변경됐습니다.");
                Approved = true;
                return 0;
            }
            catch (Exception ex) { return Reject(RemovalBatch.Reason(ex)); }
        }
        public int PostDeleteItem(uint flags, IntPtr item, int hr, IShellItem? recycled)
        {
            if (!Approved || hr < 0 || recycled == null) return Reject("휴지통에 들어간 파일을 확인할 수 없습니다.");
            Receipt = recycled;
            return 0;
        }
        public int StartOperations() => ct.IsCancellationRequested ? Abort : 0;
        public int FinishOperations(int result) => 0;
        public int UpdateProgress(uint total, uint done) => 0;
        public int ResetTimer() => 0;
        public int PauseTimer() => 0;
        public int ResumeTimer() => 0;
        public int PreRenameItem(uint flags, IntPtr item, IntPtr name) => Abort;
        public int PostRenameItem(uint flags, IntPtr item, IntPtr name, int hr, IntPtr created) => 0;
        public int PreMoveItem(uint flags, IntPtr item, IntPtr folder, IntPtr name) => Abort;
        public int PostMoveItem(uint flags, IntPtr item, IntPtr folder, IntPtr name, int hr, IntPtr created) => 0;
        public int PreCopyItem(uint flags, IntPtr item, IntPtr folder, IntPtr name) => Abort;
        public int PostCopyItem(uint flags, IntPtr item, IntPtr folder, IntPtr name, int hr, IntPtr created) => 0;
        public int PreNewItem(uint flags, IntPtr folder, IntPtr name) => Abort;
        public int PostNewItem(uint flags, IntPtr folder, IntPtr name, IntPtr template, uint attributes, int hr, IntPtr created) => 0;
    }

    static IFileOperation Operation() => (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(ClassId, true)!)!;
    static IShellItem Open(string path)
    {
        Guid id = typeof(IShellItem).GUID;
        SHCreateItemFromParsingName(path, IntPtr.Zero, in id, out IShellItem item);
        return item;
    }
    internal static bool Move(RemovalCandidate row, CancellationToken ct)
    {
        var result = Recycle(row, ct);
        if (result == null) return false;
        Marshal.ReleaseComObject(result);
        return true;
    }

    static IShellItem? Recycle(RemovalCandidate row, CancellationToken ct)
    {
        if (row.Mode != RemovalMode.Recycle || row.File == null || !row.Allowed ||
            Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
            throw new InvalidOperationException("휴지통 이동을 준비하지 못했습니다.");
        ct.ThrowIfCancellationRequested();
        var guard = new Transfer(row, ct);
        var operation = Operation();
        IShellItem? item = null;
        try
        {
            operation.SetOperationFlags(Flags);
            item = Open(row.Source.PathName);
            operation.DeleteItem(item, guard);
            operation.PerformOperations();
            operation.GetAnyOperationsAborted(out bool aborted);
            if (!aborted && guard.Receipt != null && !File.Exists(row.Source.PathName)) return guard.Receipt;
        }
        catch (COMException) { }
        finally
        {
            if (item != null) Marshal.ReleaseComObject(item);
            Marshal.ReleaseComObject(operation);
            GC.KeepAlive(guard);
        }
        if (guard.Receipt != null) Marshal.ReleaseComObject(guard.Receipt);
        ct.ThrowIfCancellationRequested();
        if (guard.Refusal != "") throw new IOException(guard.Refusal);
        return null;
    }

    [DllImport("ole32.dll")] static extern int CoInitializeEx(IntPtr reserved, uint coinit);
    [DllImport("ole32.dll")] static extern void CoUninitialize();
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false, ExactSpelling = true)]
    static extern void SHCreateItemFromParsingName(string path, IntPtr context, in Guid iid, out IShellItem item);

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem
    {
        void BindToHandler(IntPtr context, in Guid handler, in Guid iid, out IntPtr result);
        void GetParent(out IShellItem parent);
        void GetDisplayName(uint kind, [MarshalAs(UnmanagedType.LPWStr)] out string path);
    }
    [ComImport, Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFileOperation
    {
        void Advise(IProgressSink sink, out uint cookie);
        void Unadvise(uint cookie);
        void SetOperationFlags(uint flags);
        void SetProgressMessage(IntPtr text);
        void SetProgressDialog(IntPtr dialog);
        void SetProperties(IntPtr properties);
        void SetOwnerWindow(IntPtr hwnd);
        void ApplyPropertiesToItem(IShellItem item);
        void ApplyPropertiesToItems(IntPtr items);
        void RenameItem(IShellItem item, IntPtr name, IntPtr sink);
        void RenameItems(IntPtr items, IntPtr name);
        void MoveItem(IShellItem item, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr sink);
        void MoveItems(IntPtr items, IShellItem folder);
        void CopyItem(IShellItem item, IShellItem folder, IntPtr name, IntPtr sink);
        void CopyItems(IntPtr items, IShellItem folder);
        void DeleteItem(IShellItem item, [MarshalAs(UnmanagedType.Interface)] IProgressSink sink);
        void DeleteItems(IntPtr items);
        void NewItem(IShellItem folder, uint flags, IntPtr name, IntPtr template, IntPtr sink);
        void PerformOperations();
        void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }

    [ComVisible(true), Guid("04B0F1A7-9490-44BC-96E1-4296A31252E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IProgressSink
    {
        [PreserveSig] int StartOperations();
        [PreserveSig] int FinishOperations(int result);
        [PreserveSig] int PreRenameItem(uint flags, IntPtr item, IntPtr name);
        [PreserveSig] int PostRenameItem(uint flags, IntPtr item, IntPtr name, int hr, IntPtr created);
        [PreserveSig] int PreMoveItem(uint flags, IntPtr item, IntPtr folder, IntPtr name);
        [PreserveSig] int PostMoveItem(uint flags, IntPtr item, IntPtr folder, IntPtr name, int hr, IntPtr created);
        [PreserveSig] int PreCopyItem(uint flags, IntPtr item, IntPtr folder, IntPtr name);
        [PreserveSig] int PostCopyItem(uint flags, IntPtr item, IntPtr folder, IntPtr name, int hr, IntPtr created);
        [PreserveSig] int PreDeleteItem(uint flags, IShellItem item);
        [PreserveSig] int PostDeleteItem(uint flags, IntPtr item, int hr, IShellItem? recycled);
        [PreserveSig] int PreNewItem(uint flags, IntPtr folder, IntPtr name);
        [PreserveSig] int PostNewItem(uint flags, IntPtr folder, IntPtr name, IntPtr template, uint attributes, int hr, IntPtr created);
        [PreserveSig] int UpdateProgress(uint total, uint done);
        [PreserveSig] int ResetTimer();
        [PreserveSig] int PauseTimer();
        [PreserveSig] int ResumeTimer();
    }
}

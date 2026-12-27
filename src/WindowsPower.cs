using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MoaPlay;

internal sealed class WindowsPower
{
    // Keep the timeout inside MoaPlay. Windows treats a positive /t as /f,
    // which can force other programs to close with unsaved work.
    internal static ProcessStartInfo ShutdownCommand() => new(Path.Combine(Environment.SystemDirectory, "shutdown.exe"))
    {
        UseShellExecute = false,
        CreateNoWindow = true,
        WindowStyle = ProcessWindowStyle.Hidden,
        ArgumentList = { "/s", "/t", "0" }
    };

#if AUDIT
    // No audit binary contains the operation that launches shutdown.exe.
    internal Func<Task<int>> Request = () => throw new InvalidOperationException("시험 빌드에서는 PC를 종료할 수 없습니다.");
    internal Func<bool, bool> Awake = _ => true;
#else
    internal async Task<int> Request()
    {
        using var child = Process.Start(ShutdownCommand()) ?? throw new IOException();
        await child.WaitForExitAsync();
        return child.ExitCode;
    }

    const uint Continuous = 0x80000000, SystemRequired = 1;
    uint previous = Continuous;
    [DllImport("kernel32.dll")]
    static extern uint SetThreadExecutionState(uint flags);

    // Called and released on the same UI thread. No permanent changes to
    // Windows power settings, no request to keep the monitor on.
    internal bool Awake(bool enable)
    {
        uint result = SetThreadExecutionState(enable ? Continuous | SystemRequired : previous);
        if (result == 0) return false;
        if (enable) previous = result | Continuous;
        return true;
    }
#endif
}

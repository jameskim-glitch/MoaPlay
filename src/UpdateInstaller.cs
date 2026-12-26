using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using Microsoft.Win32.SafeHandles;
using static MoaPlay.UpdatePlan;

namespace MoaPlay;

// The running version, copied into a private temporary directory, does the swap.
// No script, path, URL or untrusted command line can instruct it what to install.
internal sealed class UpdateInstaller
{
    const string Handoff = "MOAPLAY_UPDATE_HANDOFF";
    const string PipePrefix = "MoaPlay.Update.";
    const string Signal = @"Local\MoaPlay.Ready.";
    readonly NamedPipeServerStream pipe;
    UpdateInstaller(NamedPipeServerStream pipe) => this.pipe = pipe;
    [DllImport("kernel32.dll")] static extern bool GetNamedPipeClientProcessId(SafePipeHandle handle, out uint pid);
    [DllImport("kernel32.dll")] static extern bool GetNamedPipeServerProcessId(SafePipeHandle handle, out uint pid);
    internal static string Location => Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory));

    internal static void RequireVersion(UpdatePlan plan)
    {
        Require(plan.Release.Version > UpdateFeed.Installed && plan.Changes.Length is > 0 and <= 1024 &&
            plan.Changes[^1].File.Path == "MoaPlay.exe" && plan.Changes[^1].Previous != null,
            "새 실행 파일이 포함된 상위 버전만 설치할 수 있습니다.");
    }

    public static async Task<UpdateInstaller> Prepare(UpdateStage stage, CancellationToken cancel)
    {
        RequireVersion(stage.Plan);
        CheckRoot(stage.Dir);
        string current = Target(stage.Root, "MoaPlay.exe");
        Require(Same(stage.Root, Location) && Same(current, Environment.ProcessPath ?? ""));
        File.Copy(current, stage.Helper, false);
        CheckNode(stage.Helper, false, true);
        Require(await Hash(stage.Helper, cancel).ConfigureAwait(false) == stage.Plan.Changes[^1].Previous);
        var pipe = new NamedPipeServerStream(PipePrefix + stage.Id.ToString("N"), PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        Process? helper = null;
        try
        {
            var command = new ProcessStartInfo(stage.Helper)
            {
                UseShellExecute = false, WorkingDirectory = stage.Dir,
                ArgumentList = { "--install-update", stage.Id.ToString("N") }
            };
            helper = Process.Start(command) ?? throw new IOException();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            deadline.CancelAfter(TimeSpan.FromSeconds(45));
            var connected = pipe.WaitForConnectionAsync(deadline.Token);
            using var monitor = new CancellationTokenSource();
            var exited = helper.WaitForExitAsync(monitor.Token);
            if (await Task.WhenAny(connected, exited).ConfigureAwait(false) == exited)
            {
                deadline.Cancel();
                throw new InvalidDataException("업데이트 도우미를 열 수 없습니다. 앱 폴더의 실행 권한을 확인해 주세요.");
            }
            monitor.Cancel();
            await connected.ConfigureAwait(false);
            Require(GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint pid) && pid == helper.Id);
            byte[] request = JsonSerializer.SerializeToUtf8Bytes(stage.Plan, Json);
            Require(request.Length is > 0 and <= 1048576);
            await pipe.WriteAsync(BitConverter.GetBytes(request.Length), deadline.Token).ConfigureAwait(false);
            await pipe.WriteAsync(request, deadline.Token).ConfigureAwait(false);
            deadline.CancelAfter(TimeSpan.FromMinutes(5));
            byte[] answer = new byte[1];
            await pipe.ReadExactlyAsync(answer, deadline.Token).ConfigureAwait(false);
            Require(answer[0] == 1, "파일을 다시 확인하지 못했습니다. 업데이트를 다시 확인해 주세요.");
            cancel.ThrowIfCancellationRequested();
            return new UpdateInstaller(pipe);
        }
        catch
        {
            pipe.Dispose();
            if (helper != null) helper.WaitForExit(5000);
            throw;
        }
        finally { helper?.Dispose(); }
    }

    // Called only after library settings have been committed and the database closed.
    public void Commit()
    {
        using (pipe)
        {
            try { pipe.WriteByte(2); pipe.Flush(); }
            catch (IOException) { MessageBox.Show("업데이트를 시작하지 못했습니다. 모아플레이를 다시 열어 주세요.", "모아플레이"); }
        }
    }

    static UpdatePlan Receive(NamedPipeClientStream pipe)
    {
        byte[] size = new byte[4];
        pipe.ReadExactly(size);
        int length = BitConverter.ToInt32(size);
        Require(length is > 0 and <= 1048576);
        byte[] bytes = new byte[length];
        pipe.ReadExactly(bytes);
        var plan = JsonSerializer.Deserialize<UpdatePlan>(bytes, Json) ?? throw new InvalidDataException();
        RequireVersion(plan);
        return plan;
    }

    public static int Worker(string[] args)
    {
        if (args.Length != 2 || !Guid.TryParseExact(args[1], "N", out var id)) return 1;
        try
        {
            var parent = Directory.GetParent(Location) ?? throw new InvalidDataException();
            string root = parent.FullName;
            Require(Same(Location, UpdateStage.Folder(root, id)) &&
                Same(Environment.ProcessPath ?? "", Path.Combine(Location, "MoaPlay.exe")));
            CheckRoot(Location);
            using var pipe = new NamedPipeClientStream(".", PipePrefix + id.ToString("N"),
                PipeDirection.InOut, PipeOptions.CurrentUserOnly, System.Security.Principal.TokenImpersonationLevel.Identification);
            pipe.Connect(15000);
            Require(GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint parentId));
            using var original = Process.GetProcessById(checked((int)parentId));
            string exe = Target(root, "MoaPlay.exe");
            Require(Same(exe, original.MainModule?.FileName ?? ""));
            var stage = new UpdateStage(root, id, Receive(pipe));
            try
            {
                stage.Preflight(CancellationToken.None).GetAwaiter().GetResult();
                pipe.WriteByte(1);
                pipe.Flush();
            }
            catch { pipe.WriteByte(0); return 1; }
            if (pipe.ReadByte() != 2) return 1;
            if (!original.WaitForExit(90000))
            {
                MessageBox.Show("기존 창의 종료를 기다리다 업데이트를 중단했습니다. 설치 파일은 그대로입니다.", "모아플레이");
                return 1;
            }
            return Install(stage);
        }
        catch { return 1; }
    }

    static int Install(UpdateStage stage)
    {
        // Another instance may have been opened between closing and swapping.
        using var gate = new Mutex(true, App.InstanceName, out bool first);
        if (!first)
        {
            stage.Cleanup(true);
            MessageBox.Show("다른 모아플레이 창이 열려 업데이트를 건너뛰었습니다. 다시 시도해 주세요.", "모아플레이");
            return 1;
        }
        try
        {
            stage.Apply(() => { gate.Dispose(); return Launch(stage); });
            if (stage.KeepBackups)
                MessageBox.Show("새 버전의 시작이 늦어 이전 파일을 남겨 두었습니다.\n" + stage.Dir, "모아플레이");
            return 0;
        }
        catch
        {
            gate.Dispose();
            if (stage.KeepBackups)
            {
                MessageBox.Show("일부 파일을 되돌릴 수 없습니다. 이전 파일을 보존한 폴더입니다.\n" + stage.Dir, "모아플레이");
                return 1;
            }
            MessageBox.Show("새 버전을 적용하지 못해 기존 파일을 유지했습니다. 모아플레이를 다시 엽니다.", "모아플레이");
            try { Launch(stage); }
            catch { MessageBox.Show("MoaPlay.exe를 직접 다시 열어 주세요.", "모아플레이"); }
            return 1;
        }
        finally
        {
            if (stage.KeepBackups) stage.WriteRecoveryList();
            stage.Cleanup(true);
        }
    }

    static bool Launch(UpdateStage stage)
    {
        string key = stage.Id.ToString("N");
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, Signal + key);
        var start = new ProcessStartInfo(Target(stage.Root, "MoaPlay.exe"))
        {
            UseShellExecute = false, WorkingDirectory = stage.Root
        };
        start.Environment[Handoff] = $"{key}:{Environment.ProcessId}";
        using var child = Process.Start(start) ?? throw new IOException();
        var wait = Stopwatch.StartNew();
        while (!ready.WaitOne(120))
        {
            if (child.HasExited && !ready.WaitOne(0)) throw new IOException();
            if (wait.Elapsed > TimeSpan.FromSeconds(90)) return false;
        }
        return true;
    }

    // Acknowledge only after a new library and the main window have opened.
    // The last file is the running helper, so remove it after its process exits.
    public static void Started()
    {
        var value = Environment.GetEnvironmentVariable(Handoff);
        if (value == null) return;
        Environment.SetEnvironmentVariable(Handoff, null);
        var parts = value.Split(':');
        if (parts.Length != 2 || !Guid.TryParseExact(parts[0], "N", out Guid id) || !int.TryParse(parts[1], out int pid)) return;
        try
        {
            string dir = UpdateStage.Folder(Location, id);
            string file = Path.Combine(dir, "MoaPlay.exe");
            CheckRoot(dir);
            CheckNode(file, false, true);
            var helper = Process.GetProcessById(pid);
            Require(Same(file, helper.MainModule?.FileName ?? ""));
            using var ready = EventWaitHandle.OpenExisting(Signal + parts[0]);
            ready.Set();
            _ = Task.Run(() =>
            {
                using (helper)
                {
                    try
                    {
                        if (!helper.WaitForExit(120000)) return;
                        CheckRoot(dir);
                        CheckNode(file, false, true);
                        File.Delete(file);
                        Directory.Delete(dir, false);
                    }
                    catch { /* Keep any remaining recovery files. */ }
                }
            });
        }
        catch { /* Invalid or stale environment data never authorizes an installation. */ }
    }
}

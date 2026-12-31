using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace MoaPlay;

// Reuse only immutable weights in a single isolated process. A new processor,
// sampling state, context, journal and gate are created for every input.
public static partial class Speech
{
    static object? weights;
    static bool workerSession;
    static int loads;
    internal static bool HasWeights => weights != null;
    internal static T Weights<T>(Func<T> factory) where T : class, IDisposable
    {
        if (!workerSession) return factory();
        if (weights == null) { weights = factory(); loads++; }
        return (T)weights;
    }
    internal static IDisposable? ReleaseAfterJob(IDisposable resource) => workerSession ? null : resource;

    static string ModelId(SpeechJob job)
    {
        bool translation = job.TranslateLines is { Length: > 0 };
        string model;
        if (!translation) model = job.Recognition == RecognitionMode.Large ? CaptionModels.Large.Local : Paths.Whisper;
        else if (CaptionModels.Linked(job.Translation))
            model = JsonSerializer.Serialize(CaptionLink.Inspect(job.Translation, job.LinkedFile!));
        else model = CaptionModels.Translator(job.Translation).Local;
        if (!translation || !CaptionModels.Linked(job.Translation))
        {
            var f = new FileInfo(model);
            model += "|" + (f.Exists ? f.Length : 0) + "|" + f.LastWriteTimeUtc.Ticks;
        }
        return $"{Paths.Root}|{job.Cpu}|{translation}|{model}";
    }

    internal static async Task<int> SessionWorker(string name)
    {
        if (!Guid.TryParseExact(name, "N", out _)) return 2;
        using var stream = new NamedPipeClientStream(".", "MoaPlay.Inference." + name, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await stream.ConnectAsync(15000);
            workerSession = true;
            string? bound = null;
            byte[] message = new byte[32];
            while (true)
            {
                await stream.ReadExactlyAsync(message);
                string id = Encoding.ASCII.GetString(message);
                if (!Guid.TryParseExact(id, "N", out _)) return 2;
                var input = JsonSerializer.Deserialize<SpeechJob>(File.ReadAllText(JsonFile(id, "job")), JsonOptions)!;
                string identity = ModelId(input);
                if (bound != null && bound != identity) return 2;
                bound = identity;
                int result = await Worker(id, input);
                await stream.WriteAsync(new byte[] { (byte)result, (byte)loads });
                if (result != 0) return result;
            }
        }
        catch (EndOfStreamException) { return 0; }
        catch (Exception ex) { Paths.Log("inference", ex); return 1; }
        finally { (weights as IDisposable)?.Dispose(); weights = null; }
    }

    sealed class ModelHost(string identity) : IDisposable
    {
        internal readonly string Identity = identity;
        readonly string name = Guid.NewGuid().ToString("N");
        readonly Process process = new() { StartInfo = new ProcessStartInfo(Environment.ProcessPath!)
            { UseShellExecute = false, CreateNoWindow = true } };
        NamedPipeServerStream? stream;
        internal long LastUse;
        internal bool Alive => stream?.IsConnected == true && !process.HasExited;
        internal async Task<int> Execute(string id, CancellationToken token)
        {
            if (stream == null)
            {
                stream = new("MoaPlay.Inference." + name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                process.StartInfo.ArgumentList.Add("--caption-session");
                process.StartInfo.ArgumentList.Add(name);
                if (!process.Start()) throw new IOException("자막 엔진을 시작할 수 없습니다.");
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
                limit.CancelAfter(TimeSpan.FromSeconds(30));
                try { await stream.WaitForConnectionAsync(limit.Token); }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                { throw new IOException("자막 엔진이 응답하지 않습니다."); }
            }
            await stream.WriteAsync(Encoding.ASCII.GetBytes(id), token);
            byte[] reply = new byte[2];
            await stream.ReadExactlyAsync(reply, token);
            LastUse = Environment.TickCount64;
#if AUDIT
            LastWorker = (process.Id, reply[1]);
#endif
            return reply[0];
        }

        public void Dispose()
        {
            stream?.Dispose();
            Media.Stop(process);
            try { process.WaitForExit(2000); }
            catch (InvalidOperationException) { }
            process.Dispose();
        }
    }

    static ModelHost? host;
#if AUDIT
    internal static (int Id, int Loads) LastWorker;
#endif
    static readonly Timer idle = new(_ => ReleaseHost(true), null, Timeout.Infinite, Timeout.Infinite);
    static void DropHost()
    {
        idle.Change(Timeout.Infinite, Timeout.Infinite);
        host?.Dispose();
        host = null;
    }
    internal static void ReleaseHost(bool afterIdle = false)
    {
        if (!inference.Wait(0)) return;
        try
        {
            if (!afterIdle || host == null || Environment.TickCount64 - host.LastUse >= 14000) DropHost();
        }
        finally { inference.Release(); }
    }
    static Task<int> RunInHost(SpeechJob job, string id, CancellationToken token)
    {
        string key = ModelId(job);
        if (host != null && (!host.Alive || host.Identity != key)) DropHost();
        host ??= new(key);
        return host.Execute(id, token);
    }
}

using System.Diagnostics;
using System.Globalization;

namespace MoaPlay;

// Cooperative pause: leave model weights resident, without suspending native
// threads while they own a lock. The child also notices an abandoned gate.
internal sealed class CaptionGate : IDisposable
{
    const string Prefix = @"Local\MoaPlay.Caption.";
    readonly EventWaitHandle signal;
    readonly Process? parent;
    internal string Id { get; }
    internal bool Held { get; private set; }
    internal CaptionGate()
    {
        Id = Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + "." + Guid.NewGuid().ToString("N");
        signal = new EventWaitHandle(true, EventResetMode.ManualReset, Prefix + Id);
    }
    CaptionGate(string id, int owner)
    {
        Id = id;
        signal = EventWaitHandle.OpenExisting(Prefix + id);
        parent = Process.GetProcessById(owner);
        if (owner != Environment.ProcessId)
        {
            parent.Exited += (_, _) => Environment.Exit(3);
            parent.EnableRaisingEvents = true;
        }
    }
    internal static CaptionGate? Open(string? id)
    {
        if (id == null) return null;
        var parts = id.Split('.');
        if (parts.Length != 2 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var pid)
            || pid <= 0 || !Guid.TryParseExact(parts[1], "N", out _))
            throw new InvalidDataException("작업의 일시정지 정보를 확인할 수 없습니다.");
        return new(id, pid);
    }
    internal void Set(bool hold)
    {
        Held = hold;
        if (hold) signal.Reset(); else signal.Set();
    }
    internal void Wait()
    {
        while (!signal.WaitOne(400))
        {
            // Only a detached inference child can be here after its owner
            // vanished. Never throw back across a native Whisper callback.
            if (parent?.HasExited == true) Environment.Exit(3);
        }
    }
    internal async Task Continue(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        while (Held) await Task.Delay(60, token);
    }
    public void Dispose()
    {
        parent?.Dispose();
        signal.Dispose();
    }
}

internal sealed class CaptionPace
{
    readonly Stopwatch watch = new();
    string model = "";
    int initial, full;
    bool translate, saves;
    internal string Speed { get; private set; } = "";
    internal string Detail { get; private set; } = "";
    internal double SecondsLeft { get; private set; }

    internal void Begin(string name, bool held, int done = 0, int total = 0, bool checkpoint = true)
    {
        initial = done;
        full = total;
        translate = total > 0;
        saves = checkpoint;
        model = name;
        Speed = "";
        SecondsLeft = 0;
        Detail = translate && !saves ? "의심 구간만 재번역 중" : translate ? done > 0 ? $"저장한 {done:N0}줄 다음부터 번역" : "번역 50줄마다 자동 저장" : "음성 인식 준비 중";
        watch.Reset();
        Pause(held);
    }
    internal void Pause(bool hold)
    {
        if (hold) watch.Stop(); else watch.Start();
    }
    internal static string Rate(int n, double seconds) =>
        n > 0 && seconds > 0 ? $"{60 * n / seconds:N1}줄/분" : "";
    internal static string Estimate(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds <= 0 || seconds > 86400 * 365) return "";
        var left = TimeSpan.FromSeconds(Math.Ceiling(seconds));
        var now = DateTime.Now;
        var end = now.Add(left);
        string time = left.TotalHours >= 1 ? $"{(int)left.TotalHours}시간 {left.Minutes}분" :
            left.TotalMinutes >= 1 ? $"{left.Minutes}분 {left.Seconds}초" : $"{left.Seconds}초";
        return $"약 {time} 남음   ·   {(end.Date == now.Date ? end.ToString("HH:mm") : end.ToString("M/d HH:mm"))} 완료 예상";
    }
    internal void Update(SpeechStatus status)
    {
        double elapsed = watch.Elapsed.TotalSeconds;
        int count = Math.Max(0, status.Count - initial);
        if (elapsed >= .25 && count > 0) Speed = model + "   " + Rate(count, elapsed);
        var pieces = new List<string> { Speed.Length > 0 ? Speed : model };
        double n = translate ? count : status.Percent - 1;
        double remaining = translate ? full - status.Count : 99 - status.Percent;
        SecondsLeft = n >= 1 && remaining > 0 && elapsed >= 1 && status.Percent < 100 ? elapsed * remaining / n : 0;
        if (SecondsLeft > 0) pieces.Add(Estimate(SecondsLeft));
        if (translate && saves) pieces.Add(status.Saved > 0 ? $"중간 저장 {status.Saved:N0}줄" : "50줄마다 저장");
        Detail = string.Join("   ·   ", pieces.Where(p => p.Length > 0));
    }
}

// Only extrapolate from complete jobs with the same model and options. Keep
// per-option totals so refreshing the clock never has to walk the film list.
internal sealed class BatchPace
{
    sealed class Timing
    {
        internal int Waiting, Unknown, Samples, SamplesWithLength;
        internal double Duration, SampleLength, Seconds;
        internal double Predict(double duration) => duration > 0 && SampleLength > 0
            ? Seconds * duration / SampleLength : Seconds / Samples;
    }
    readonly Dictionary<BatchOptions, Timing> groups = [];
    readonly Stopwatch watch = new();
    int partial;
    internal void Reset() { groups.Clear(); partial = 0; watch.Reset(); }
    internal void Start() => watch.Restart();
    internal void Pause(bool hold) { if (hold) watch.Stop(); else watch.Start(); }
    internal void Add(CaptionTicket t)
    {
        if (t.Partial) { partial++; return; }
        var options = t.Request.Options;
        if (!groups.TryGetValue(options, out var a)) groups[options] = a = new Timing();
        a.Waiting++;
        if (t.Duration > 0) a.Duration += t.Duration; else a.Unknown++;
    }
    internal double Elapsed => watch.Elapsed.TotalSeconds;
    internal void End(CaptionTicket t, double elapsed)
    {
        if (t.Partial) { partial--; return; }
        var a = groups[t.Request.Options];
        a.Waiting--;
        if (t.Duration > 0) a.Duration -= t.Duration; else a.Unknown--;
        if (elapsed <= 0) return;
        a.Samples++;
        a.Seconds += elapsed;
        if (t.Duration > 0) { a.SampleLength += t.Duration; a.SamplesWithLength++; }
    }
    internal double Remaining(CaptionTicket active, double stage)
    {
        if (partial > 0 || active.State != CaptionState.Running) return 0;
        double seconds = 0;
        foreach (var (key, a) in groups)
        {
            if (a.Waiting == 0) continue;
            if (a.Samples == 0) return 0;
            double avg = a.Seconds / a.Samples;
            seconds += a.SampleLength > 0 && a.SamplesWithLength == a.Samples
                ? a.Duration * a.Seconds / a.SampleLength + a.Unknown * avg : a.Waiting * avg;
            if (key == active.Request.Options)
            {
                double predicted = a.SamplesWithLength == a.Samples ? a.Predict(active.Duration) : avg;
                seconds += Math.Max(stage, predicted - watch.Elapsed.TotalSeconds) - predicted;
            }
        }
        return seconds;
    }
}

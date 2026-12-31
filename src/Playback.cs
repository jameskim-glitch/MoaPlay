using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace MoaPlay;

// mpv owns a child HWND. WPF draws the transport and side panels outside the video surface.
public sealed class VideoHost : HwndHost
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern nint CreateWindowEx(int ex, string cls, string text, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll")] static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll")] static extern bool EnableWindow(nint hwnd, bool enable);
    protected override HandleRef BuildWindowCore(HandleRef parent)
    {
        nint handle = CreateWindowEx(0, "static", "", 0x40000000 | 0x10000000 | 0x02000000 | 0x04000000 | 0x00000004, 0, 0, 2, 2, parent.Handle, 0, 0, 0);
        if (handle == 0)
            throw new System.ComponentModel.Win32Exception();
        EnableWindow(handle, false);
        return new HandleRef(this, handle);
    }
    protected override void DestroyWindowCore(HandleRef hwnd) => DestroyWindow(hwnd.Handle);
}

public sealed class Player : IDisposable
{
    const string Dll = "libmpv-2";
    const UnmanagedType U = UnmanagedType.LPUTF8Str;
    const CallingConvention CC = CallingConvention.Cdecl;
    [DllImport(Dll, CallingConvention = CC)] static extern nint mpv_create();
    [DllImport(Dll, CallingConvention = CC)] static extern int mpv_initialize(nint h);
    [DllImport(Dll, CallingConvention = CC)] static extern void mpv_terminate_destroy(nint h);
    [DllImport(Dll, CallingConvention = CC)] static extern int mpv_set_option_string(nint h, [MarshalAs(U)] string key, [MarshalAs(U)] string value);
    [DllImport(Dll, CallingConvention = CC)] static extern int mpv_set_property_string(nint h, [MarshalAs(U)] string key, [MarshalAs(U)] string value);
    [DllImport(Dll, CallingConvention = CC)] static extern nint mpv_get_property_string(nint h, [MarshalAs(U)] string name);
    [DllImport(Dll, CallingConvention = CC)] static extern int mpv_command(nint h, nint[] args);
    [DllImport(Dll, CallingConvention = CC)] static extern void mpv_free(nint ptr);
    [DllImport(Dll, CallingConvention = CC)] static extern nint mpv_wait_event(nint h, double timeout);
    [DllImport(Dll, CallingConvention = CC)] static extern nint mpv_error_string(int error);
    [StructLayout(LayoutKind.Sequential)]
    struct Event
    {
        public int Id, Error; public ulong User; public nint Data;
    }
    static nint module;
    nint handle;
    public bool Loaded
    {
        get; private set;
    }
    public bool IsClosed => handle == 0;
    public string Error { get; private set; } = "";
    public bool Paused
    {
        get => Get("pause") == "yes"; set => Set("pause", value ? "yes" : "no");
    }
    public bool AtEnd => Get("eof-reached") == "yes";
    public double Time => Number("time-pos");
    public double Duration => Number("duration");
    public double Number(string name) => double.TryParse(Get(name), NumberStyles.Float, CultureInfo.InvariantCulture, out double n) && double.IsFinite(n) ? n : 0;
    static string Reason(int n) => Marshal.PtrToStringUTF8(mpv_error_string(n)) ?? "재생 오류";
    public Player(nint window, bool quiet = false)
    {
        if (module == 0)
        {
            string path = Path.Combine(Paths.Tools, "libmpv-2.dll");
            if (!File.Exists(path))
                throw new FileNotFoundException("Engine 폴더에서 libmpv-2.dll을 찾을 수 없습니다.");
            module = NativeLibrary.Load(path);
            NativeLibrary.SetDllImportResolver(typeof(Player).Assembly, (name, _, _) => name == Dll ? module : 0);
        }
        handle = mpv_create();
        if (handle == 0)
            throw new InvalidOperationException("재생 엔진을 열 수 없습니다.");
        try
        {
            Option("config", "no");
            Option("load-scripts", "no");
            Option("ytdl", "no");
            Option("osc", "no");
            Option("terminal", "no");
            Option("input-default-bindings", "no");
            Option("input-vo-keyboard", "no");
            Option("input-cursor", "no");
            Option("osd-level", "0");
            Option("sub-auto", "no");
            Option("audio-file-auto", "no");
            Option("cover-art-auto", "no");
            Option("autoload-files", "no");
            Option("demuxer-lavf-o", "protocol_whitelist=file,pipe,crypto,data");
            Option("access-references", "no");
            Option("clipboard-backends", "no");
            Option("keep-open", "yes");
            Option("idle", "yes");
            Option("save-position-on-quit", "no");
            Option("sub-font", "Malgun Gothic");
            Option("sub-font-size", "40");
            Option("sub-border-size", "2.2");
            Option("sub-color", "#FFFFFF");
            Option("sub-margin-y", "36");
            Option("sub-codepage", "utf-8:cp949");
            Option("slang", "ko,kor,kr,ja,jpn,en,eng");
            Option("volume-max", "100");
            Option("force-window", "no");
            Option("video-sync", "audio");
            if (window != 0)
            {
                Option("wid", window.ToInt64().ToString(CultureInfo.InvariantCulture), true);
                Option("hwdec", "auto-safe");
                Option("vo", "gpu-next,gpu,direct3d");
                Option("gpu-api", "d3d11");
            }
            else
                Option("vo", "null");
            if (quiet)
                Option("ao", "null");
            int r = mpv_initialize(handle);
            if (r < 0)
                throw new InvalidOperationException(Reason(r));
        }
        catch { Dispose(); throw; }
    }
    void Option(string name, string value, bool required = false)
    {
        int result = mpv_set_option_string(handle, name, value);
        if (required && result < 0)
            throw new InvalidOperationException(Reason(result));
    }
    public string Get(string name)
    {
        if (handle == 0)
            return "";
        nint ptr = mpv_get_property_string(handle, name);
        if (ptr == 0)
            return "";
        try
        {
            return Marshal.PtrToStringUTF8(ptr) ?? "";
        }
        finally { mpv_free(ptr); }
    }
    public bool Set(string name, string value) => handle != 0 && mpv_set_property_string(handle, name, value) >= 0;
    // Short, linked channel windows and a gain ceiling keep quiet speech
    // audible without changing the user's mpv volume or the OS audio mixer.
    internal bool Normalize(bool enabled) => Set("af", enabled
        ? "lavfi=[dynaudnorm=f=150:g=9:p=0.92:m=4:r=0.15]" : "");
    public bool Command(params string[] args)
    {
        if (handle == 0)
            return false;
        var list = new nint[args.Length + 1];
        try
        {
            for (int i = 0; i < args.Length; i++)
                list[i] = Marshal.StringToCoTaskMemUTF8(args[i]);
            return mpv_command(handle, list) >= 0;
        }
        finally { foreach (var ptr in list) if (ptr != 0) Marshal.FreeCoTaskMem(ptr); }
    }
    // .NET can see extended paths that the native media engine may otherwise
    // fail to open. Keep the ordinary path in the library and UI.
    internal static string NativePath(string path)
    {
        if (path.Length < 260 || !Path.IsPathFullyQualified(path) ||
            path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal))
            return path;
        var full = Path.GetFullPath(path);
        return full.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + full[2..] : @"\\?\" + full;
    }
    public void Open(string path, double start, bool pause = false, double? end = null)
    {
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path))
            throw new IOException("영상의 원래 위치를 찾을 수 없습니다.");
        Loaded = false;
        Error = "";
        Paused = pause;
        if (!Command("loadfile", NativePath(path), "replace", "-1", "start=" + Media.Num(Math.Max(0, start)) +
            (end.HasValue ? ",end=" + Media.Num(end.Value) : "")))
            throw new IOException("영상 재생을 시작하지 못했습니다.");
    }
    public void Pump()
    {
        if (handle == 0)
            return;
        for (int i = 0; i < 50; i++)
        {
            var e = Marshal.PtrToStructure<Event>(mpv_wait_event(handle, 0));
            if (e.Id == 0)
                break;
            if (e.Id == 8)
                Loaded = true;
            if (e.Id == 7 && e.Data != 0 && Marshal.ReadInt32(e.Data) == 4)
                Error = "영상을 열 수 없습니다. " + Reason(Marshal.ReadInt32(e.Data, 4));
        }
    }
    public bool Seek(double seconds) => Command("seek", Media.Num(Math.Clamp(seconds, 0, Duration > 0 ? Duration : double.MaxValue)), "absolute+exact");
    public bool Step(double delta) => Command("seek", Media.Num(delta), "relative+exact");
    public bool SelectSubs(string path, double delay = 0)
    {
        if (!Loaded || !File.Exists(path))
            return false;
        for (int i = (int)Number("track-list/count") - 1; i >= 0; i--)
            if (Get($"track-list/{i}/type") == "sub" && Get($"track-list/{i}/external") == "yes")
                Command("sub-remove", Get($"track-list/{i}/id"));
        Set("sub-visibility", "yes");
        Set("sub-delay", Media.Num(delay));
        return Command("sub-add", NativePath(path), "select");
    }
    internal bool AddSecond(string path, double delay)
    {
        if (!Loaded || !File.Exists(path)) return false;
        string primary = Get("sid");
        int prior = (int)Number("track-list/count");
        if (!Command("sub-add", NativePath(path), "auto")) return false;
        for (int i = (int)Number("track-list/count") - 1; i >= prior; i--)
        {
            if (Get($"track-list/{i}/type") != "sub") continue;
            if (primary != Get("sid")) Set("sid", primary);
            return Set("secondary-sid", Get($"track-list/{i}/id")) &&
                Set("secondary-sub-delay", Media.Num(delay));
        }
        return false;
    }
    public void Dispose()
    {
        nint h = Interlocked.Exchange(ref handle, 0);
        if (h != 0)
            mpv_terminate_destroy(h);
        Loaded = false;
    }
}

// Count real playback once per viewing session. Pauses and large seeks do not add watch time.
public sealed class Viewing
{
    double? last;
    double played;
    bool counted;
    internal bool Advanced => played >= 1 || counted;
    public bool Tick(double time, double duration, bool paused, bool seeking, bool end)
    {
        var delta = time - (last ?? time);
        last = time;
        if (!seeking && (!paused || end) && delta > 0 && delta < 1.8)
            played += delta;
        double threshold = duration > 0 ? Math.Min(3, duration * .65) : 3;
        if (!counted && (played >= threshold || end && duration > 0 && duration < 1 && played > 0))
        {
            counted = true;
            return true;
        }
        return false;
    }
    public void Discontinuity() => last = null;
    public void Reset()
    {
        last = null;
        played = 0;
        counted = false;
    }
}


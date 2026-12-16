// What the agent needs from the world besides adb: KiteOS's GLib main loop (idle_add, timeout_add, threads),
// child processes, pings, and finding scrcpy's window. The tests replace it with one that runs everything at once.
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace KitePhone.Agent;

internal class AgentRuntime
{
    readonly SynchronizationContext? _context;
    readonly object _gate = new();
    readonly Dictionary<long, Timer> _timers = [];
    long _nextTimer;

    public AgentRuntime(SynchronizationContext? context) => _context = context;

    /// <summary>KiteOS idle(): run on the agent's (UI) thread.</summary>
    public virtual void Post(Action action)
    {
        if (_context is null)
            Guard(action);
        else
            _context.Post(_ => Guard(action), null);
    }

    /// <summary>KiteOS threading.Thread(...).start(): blocking work off the UI thread.</summary>
    public virtual void Background(Action action) => Task.Run(() => Guard(action));

    static void Guard(Action action)
    {
        try
        {
            action();
        }
        catch (Exception e)
        {
            AgentLog.Write("unexpected: " + e);
        }
    }

    /// <summary>KiteOS GLib.timeout_add(_seconds): TICK on the UI thread after SECONDS, again each time it returns
    /// true. Returns an id for Cancel.</summary>
    public virtual long After(double seconds, Func<bool> tick)
    {
        long id;
        lock (_gate)
            id = ++_nextTimer;
        var period = TimeSpan.FromSeconds(seconds);
        var timer = new Timer(_ => Post(() =>
        {
            lock (_gate)
                if (!_timers.ContainsKey(id))
                    return;
            if (tick())
            {
                lock (_gate)
                    if (_timers.TryGetValue(id, out var t))
                        t.Change(period, Timeout.InfiniteTimeSpan);
            }
            else
                Cancel(id);
        }), null, Timeout.Infinite, Timeout.Infinite);
        lock (_gate)
            _timers[id] = timer;
        timer.Change(period, Timeout.InfiniteTimeSpan);
        return id;
    }

    public virtual void Cancel(long id)
    {
        Timer? t;
        lock (_gate)
            if (_timers.Remove(id, out t))
                t.Dispose();
    }

    /// <summary>Monotonic seconds.</summary>
    public virtual double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    public virtual void Sleep(double seconds) => Thread.Sleep(TimeSpan.FromSeconds(seconds));

    /// <summary>Waits SECONDS or until CT is cancelled (a worker's one-second look, GLib's cancellable wait).</summary>
    public virtual void Wait(CancellationToken ct, double seconds) => ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(seconds));

    /// <summary>A long-lived child; its lines and its end come on the UI thread, in order.</summary>
    public virtual IChildProcess Spawn(ChildSpec spec, Action<string>? onLine, Action<int>? onExit) =>
        ProcessRunner.Start(spec,
            onLine is null ? null : line => Post(() => onLine(line)),
            onExit is null ? null : code => Post(() => onExit(code)));

    /// <summary>A one-shot run of a tool (scrcpy --list-encoders, --list-apps).</summary>
    public virtual RunResult RunTool(string file, IReadOnlyList<string> args, IReadOnlyDictionary<string, string?> env, double timeout) =>
        ProcessRunner.Run(file, args, env, timeout);

    /// <summary>KiteOS measure_link (six pings 0.2 s apart, 1 s each), with the Ping class instead of ping's text.</summary>
    public virtual LinkQuality? MeasureLink(string host)
    {
        var replies = new List<double?>();
        using var ping = new Ping();
        for (var i = 0; i < 6; i++)
        {
            if (i > 0)
                Thread.Sleep(200);
            try
            {
                var r = ping.Send(host, 1000);
                replies.Add(r.Status == IPStatus.Success ? r.RoundtripTime : null);
            }
            catch (Exception e) when (e is PingException or InvalidOperationException or ArgumentException)
            {
                return null;
            }
        }
        return LinkQuality.FromReplies(replies);
    }

    /// <summary>KiteOS host_wifi: this computer's own Wi-Fi link to the phone at HOST, null over a cable.</summary>
    public virtual HostLink? ReadHostWifi(string host) => HostWifi.Read(host);

    /// <summary>KiteOS ping_once: one ping, its round trip in ms, or null.</summary>
    public virtual int? PingOnce(string host)
    {
        try
        {
            using var ping = new Ping();
            var r = ping.Send(host, 1000);
            return r.Status == IPStatus.Success ? (int)r.RoundtripTime : null;
        }
        catch (Exception e) when (e is PingException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>App windows show our own stream (GPU picture, our input) instead of scrcpy.exe's window; scrcpy.exe
    /// again with KITE_PHONE_SCRCPY=1 (a way back while the own picture is new).</summary>
    public virtual bool OwnPicture => Environment.GetEnvironmentVariable("KITE_PHONE_SCRCPY") != "1";

    /// <summary>Our own stream for one window (Stream/PhoneStream.cs).</summary>
    public virtual IChildProcess SpawnStream(KitePhone.Stream.StreamSpec spec, Action<string>? onLine, Action<int>? onExit) =>
        new KitePhone.Stream.PhoneStream(spec, onLine, onExit);

    static bool? hevc;

    /// <summary>Windows can decode H.265 (the HEVC Video Extensions are installed); asked once.</summary>
    public virtual bool HevcDecoder
    {
        get
        {
            if (hevc is { } known)
                return known;
            try
            {
                var found = new Windows.Media.Core.CodecQuery().FindAllAsync(Windows.Media.Core.CodecKind.Video,
                    Windows.Media.Core.CodecCategory.Decoder, Windows.Media.Core.CodecSubtypes.VideoFormatHevc)
                    .AsTask().GetAwaiter().GetResult();
                hevc = found.Count > 0;
            }
            catch (Exception e)
            {
                AgentLog.Write("hevc: " + e.Message);
                hevc = false;
            }
            return hevc.Value;
        }
    }

    /// <summary>scrcpy's top-level visible SDL window of process PID, or zero.</summary>
    public virtual IntPtr FindWindow(int pid) => WindowFinder.Find(pid);

    /// <summary>Opens a file with its Windows default app.</summary>
    public virtual void OpenWithDefaultApp(string path) =>
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
}

/// <summary>Finds scrcpy's window by process id (KiteOS: Wayfire IPC wf.views() by app id).</summary>
internal static class WindowFinder
{
    delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool EnumWindows(EnumWindowsProc enumFunc, IntPtr lParam);

    [DllImport("user32.dll", ExactSpelling = true)]
    static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int GetClassNameW(IntPtr hWnd, char[] className, int maxCount);

    public const string SdlClass = "SDL_app";

    public static IntPtr Find(int pid)
    {
        var found = IntPtr.Zero;
        var name = new char[64];
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out var owner);
            if (owner != (uint)pid || !IsWindowVisible(hwnd))
                return true;
            var n = GetClassNameW(hwnd, name, name.Length);
            if (n > 0 && new string(name, 0, n) == SdlClass)
            {
                found = hwnd;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }
}

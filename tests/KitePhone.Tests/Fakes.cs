// A fake adb and a runtime that runs everything at once, in order (KiteOS tests: FakeAdb, Inline, idle patched).
using KitePhone.Agent;
using KitePhone.Fakes;

namespace KitePhone.Tests;

internal sealed class FakeAdb : IAdb
{
    public string Path => "C:\\fake\\adb.exe";
    public IReadOnlyDictionary<string, string?> Env { get; } = new Dictionary<string, string?> { ["ANDROID_ADB_SERVER_PORT"] = "5039" };
    public readonly List<string> Calls = [];
    /// <summary>serial -> (serialno, model, android, device name), as KiteOS's FakeAdb.props.</summary>
    public readonly Dictionary<string, string[]> Props = [];
    public readonly List<MdnsService> MdnsList = [];
    public string? PairAnswer;
    public readonly List<string> Connected = [];
    /// <summary>Answers by the start of the joined arguments ("shell pm path" -> ...).</summary>
    public readonly Dictionary<string, AdbResult> Answers = [];
    public readonly Dictionary<string, byte[]> Reads = [];

    public AdbResult Run(IReadOnlyList<string> args, string? serial = null, double timeout = 20, bool binary = false,
        CancellationToken ct = default)
    {
        var joined = string.Join(' ', args);
        lock (Calls)
            Calls.Add((serial is null ? "" : serial + "|") + joined);
        if (args[0] == "shell" && args.Count > 1 && args[1].Contains("getprop ro.serialno"))
            return serial is not null && Props.TryGetValue(serial, out var p)
                ? new AdbResult(0, string.Join("\n", p) + "\n", "", [])
                : new AdbResult(1, "", "device offline", []);
        if (args[0] == "mdns")
            return new AdbResult(0, "List of discovered mdns services\n" +
                                    string.Concat(MdnsList.Select(s => $"{s.Instance}\t{s.Type}\t{s.Address}\n")), "", []);
        if (args[0] == "pair")
            return new AdbResult(PairAnswer is null ? 1 : 0,
                PairAnswer is null ? "Failed: Wrong password" : $"Successfully paired to {args[1]} [guid={PairAnswer}]", "", []);
        if (args[0] == "connect")
        {
            Connected.Add(args[1]);
            return new AdbResult(0, "connected to " + args[1], "", []);
        }
        if (args[0] == "exec-out" && args.Count >= 5 && args[1] == "content" && args[3] == "--uri")
            return Reads.TryGetValue(args[4], out var data) ? new AdbResult(0, "", "", data) : new AdbResult(1, "", "no provider", []);
        if (args[0] == "pull")
        {
            File.WriteAllText(args[2], "pulled " + args[1]);
            return new AdbResult(0, "1 file pulled", "", []);
        }
        foreach (var (start, answer) in Answers.OrderByDescending(kv => kv.Key.Length))
            if (joined.StartsWith(start, StringComparison.Ordinal))
                return answer;
        return new AdbResult(0, "", "", []);
    }

    public bool Called(string part) => Calls.Any(c => c.Contains(part, StringComparison.Ordinal));
}

internal class FakeChild(ChildSpec spec, Action<string>? onLine, Action<int>? onExit, int id) : IChildProcess
{
    public ChildSpec Spec { get; } = spec;
    public int Id { get; } = id;
    public bool Stopped;
    public IntPtr StoppedWith;
    public readonly List<string> Written = [];

    public void Stop(IntPtr window = default)
    {
        Stopped = true;
        StoppedWith = window;
    }

    public bool Write(string text)
    {
        Written.Add(text);
        return true;
    }

    public void Line(string line) => onLine?.Invoke(line);
    public void End(int code) => onExit?.Invoke(code);
    public string Args => string.Join(' ', Spec.Args);
}

/// <summary>Our own stream as the agent sees it: a child process (its args say what was asked) and a stream.</summary>
internal sealed class FakeStream(KitePhone.Stream.StreamSpec stream, Action<string>? onLine, Action<int>? onExit, int id)
    : FakeChild(new ChildSpec("stream", ["stream", "--codec=" + stream.Request.Codec, "--start-app=" + stream.Request.StartApp,
        "--new-display=" + stream.Request.NewDisplay], stream.Env), onLine, onExit, id), KitePhone.Stream.IPhoneStream
{
    public readonly List<byte[]> Sent = [];
    public KitePhone.Stream.StreamRequest Request => stream.Request;
    public string Codec => stream.Request.Codec;
    public int FrameWidth => 720;
    public int FrameHeight => 1600;
    public int Session => 1;
    public event Action? SessionChanged { add { } remove { } }
    public bool TryTake(out KitePhone.Stream.StreamPacket packet, int timeoutMs)
    {
        packet = default;
        return false;
    }
    public void Send(byte[] message) => Sent.Add(message);
    public void RequestKeyFrame() { }
    public bool Ended => Stopped;
}

internal sealed class FakeRuntime() : AgentRuntime(null)
{
    public double Clock = 1000;
    public readonly List<(long Id, double Seconds, Func<bool> Tick)> Timers = [];
    public readonly List<FakeChild> Children = [];
    public IntPtr Window = new(4242);
    public string ToolOutput = "";
    public LinkQuality? Quality = null;
    public readonly List<string> Opened = [];
    long _next;

    public override void Post(Action action) => action();
    public override void Background(Action action) => action();
    public override double Now => Clock;
    public override void Sleep(double seconds) => Clock += seconds;
    public override void Wait(CancellationToken ct, double seconds) => Clock += seconds;

    public override long After(double seconds, Func<bool> tick)
    {
        var id = ++_next;
        Timers.Add((id, seconds, tick));
        return id;
    }

    public override void Cancel(long id) => Timers.RemoveAll(t => t.Id == id);

    /// <summary>Runs the timers of SECONDS once (those that return true stay).</summary>
    public int Fire(double seconds)
    {
        var due = Timers.Where(t => Math.Abs(t.Seconds - seconds) < 1e-9).ToList();
        foreach (var t in due)
        {
            if (!Timers.Contains(t))
                continue;
            if (!t.Tick())
                Timers.Remove(t);
        }
        return due.Count;
    }

    public override IChildProcess Spawn(ChildSpec spec, Action<string>? onLine, Action<int>? onExit)
    {
        var c = new FakeChild(spec, onLine, onExit, 9000 + Children.Count);
        Children.Add(c);
        return c;
    }

    public override RunResult RunTool(string file, IReadOnlyList<string> args, IReadOnlyDictionary<string, string?> env, double timeout) =>
        new(0, Encoding.UTF8.GetBytes(ToolOutput), "");

    public override LinkQuality? MeasureLink(string host) => Quality;
    /// <summary>This computer's own Wi-Fi link (null: it is on a cable).</summary>
    public HostLink? Host;
    public override HostLink? ReadHostWifi(string host) => Host;
    public override int? PingOnce(string host) => 7;
    public override IntPtr FindWindow(int pid) => Window;
    /// <summary>The scrcpy.exe path unless a test turns our own client on.</summary>
    public bool Own;
    public override bool OwnPicture => Own;
    public override bool HevcDecoder => Hevc;
    public bool Hevc = true;
    public readonly List<KitePhone.Stream.StreamSpec> Streams = [];
    public override IChildProcess SpawnStream(KitePhone.Stream.StreamSpec spec, Action<string>? onLine, Action<int>? onExit)
    {
        Streams.Add(spec);
        var c = new FakeStream(spec, onLine, onExit, -1 - Streams.Count);
        Children.Add(c);
        return c;
    }
    public override void OpenWithDefaultApp(string path) => Opened.Add(path);

    public IEnumerable<FakeChild> Running(string part) => Children.Where(c => !c.Stopped && c.Args.Contains(part, StringComparison.Ordinal));
}

/// <summary>An agent with fakes all round, in a temporary home (KiteOS test make()).</summary>
internal sealed class Rig
{
    public readonly FakeAdb Adb = new();
    public readonly FakeRuntime Rt = new();
    public readonly FakeFrames Frames = new();
    public readonly FakeLinks Links = new();
    public readonly FakeNotifier Notifier = new() { Quiet = true };
    public readonly FakeClipboard Clipboard = new();
    public readonly FakePower Power = new();
    public readonly FakeAutostart Autostart = new();
    public readonly Places Places = new(Temp.Dir());
    public readonly PhoneAgent Agent;
    public readonly List<(string Kind, string Text)> Messages = [];

    public Rig(Action<Places>? before = null)
    {
        before?.Invoke(Places);
        var tools = new AgentTools("C:\\fake\\adb.exe", "C:\\fake\\scrcpy.exe", "C:\\fake\\scrcpy-server", "C:\\fake\\none.apk", () => true);
        Agent = new PhoneAgent(Frames, Links, Notifier, Clipboard, Power, Autostart, Adb, Rt, Places, tools);
        Agent.Message += (k, t) => Messages.Add((k, t));
    }

    public static Device Dev(string serial, string state = "device") =>
        new(serial, state, serial.Contains(':') || serial.Contains("._adb-tls-connect."));

    public string LastMessage => Messages.Count > 0 ? Messages[^1].Text : "";
}

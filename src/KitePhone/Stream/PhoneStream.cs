// Our own scrcpy client for one phone app's window (or the phone's own screen), in place of scrcpy.exe: the
// macOS edition's StreamSession.swift on Windows. It stands in for scrcpy's process towards the agent (the same
// log lines: the server's own, "INFO: N fps" once a second, "ERROR: ..." on failure; an exit code at the end), and
// hands the frame its video packets and a control channel. The picture (Win/StreamPicture.cs) decodes on the GPU.
//
//   1. adb push scrcpy-server, to a file of its own (the server deletes its file as it starts)
//   2. adb forward tcp:<free port> localabstract:scrcpy_<scid>
//   3. adb shell CLASSPATH=... app_process / com.genymobile.scrcpy.Server 5.0.1 <options>
//   4. connect video (it answers with a dummy byte when the server listens), then control; forward removed
//   5. device name, codec id, session header, then packets
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using KitePhone.Agent;

namespace KitePhone.Stream;

/// <summary>One video packet as it arrived: Annex B data (configuration packets already put in front of the next
/// packet), its presentation time in µs, and when it came (Stopwatch ticks).</summary>
public readonly record struct StreamPacket(byte[] Data, long Pts, bool KeyFrame, long Arrived, int Session);

/// <summary>What a frame needs from a stream: the packets, the frame size, and a way to send control messages.</summary>
public interface IPhoneStream
{
    StreamRequest Request { get; }
    /// <summary>"h264" or "h265", known once connected.</summary>
    string Codec { get; }
    int FrameWidth { get; }
    int FrameHeight { get; }
    /// <summary>Counts the sessions (a new one with every size change); packets carry theirs.</summary>
    int Session { get; }
    /// <summary>A new session began (a new frame size): raised on the stream's own thread.</summary>
    event Action? SessionChanged;
    bool TryTake(out StreamPacket packet, int timeoutMs);
    /// <summary>Queues a control message (ControlMessage.*); touch moves and scrolls may be dropped when it is busy.</summary>
    void Send(byte[] message);
    /// <summary>Asks the phone for a key frame (after the picture had to start again).</summary>
    void RequestKeyFrame();
    bool Ended { get; }
}

/// <summary>Where the tools are: adb (with its server port in Env) and scrcpy-server.</summary>
public sealed record StreamSpec(string Adb, IReadOnlyDictionary<string, string?> Env, string ServerJar, StreamRequest Request);

internal sealed class PhoneStream : IChildProcess, IPhoneStream
{
    /// <summary>Connection attempts behind the tunnel: 100 × 100 ms (scrcpy server.c).</summary>
    const int ConnectAttempts = 100, ConnectDelayMs = 100;
    /// <summary>Packets waiting for a picture that does not take them: start again from a key frame.</summary>
    const int MostWaiting = 120;
    const int MostControlWaiting = 32;
    static int lastId;

    readonly StreamSpec spec;
    readonly Action<string>? onLine;
    readonly Action<int>? onExit;
    readonly BlockingCollection<StreamPacket> packets = new(new ConcurrentQueue<StreamPacket>());
    readonly BlockingCollection<byte[]> control = new(new ConcurrentQueue<byte[]>());
    readonly object gate = new();
    Socket? video, controlSocket;
    Process? server;
    int forwardPort;
    volatile bool stopped;
    int ended;
    long frames;
    volatile int width, height, session;
    string codec = "h264";

    public int Id { get; } = -Interlocked.Increment(ref lastId);      // no process of its own
    public StreamRequest Request => spec.Request;
    public string Codec => codec;
    public int FrameWidth => width;
    public int FrameHeight => height;
    public int Session => session;
    public bool Ended => Volatile.Read(ref ended) != 0;
    public event Action? SessionChanged;

    public PhoneStream(StreamSpec spec, Action<string>? onLine, Action<int>? onExit)
    {
        this.spec = spec;
        this.onLine = onLine;
        this.onExit = onExit;
        new Thread(Run) { IsBackground = true, Name = "phone stream" }.Start();
    }

    // ------------------------------------------------------------------ IChildProcess

    public void Stop(IntPtr window = default)
    {
        if (stopped)
            return;
        stopped = true;
        CloseAll();
        End(0);
    }

    public bool Write(string text) => false;

    // ------------------------------------------------------------------ IPhoneStream

    public bool TryTake(out StreamPacket packet, int timeoutMs)
    {
        try
        {
            return packets.TryTake(out packet, timeoutMs);
        }
        catch (ObjectDisposedException)
        {
            packet = default;
            return false;
        }
    }

    public void Send(byte[] message)
    {
        if (stopped || Ended)
            return;
        if (ControlMessage.Droppable(message) && control.Count > MostControlWaiting)
            return;
        try { control.Add(message); } catch (InvalidOperationException) { }
    }

    public void RequestKeyFrame() => Send(ControlMessage.Reset());

    // ------------------------------------------------------------------ the session thread

    void Line(string line)
    {
        try { onLine?.Invoke(line); } catch (Exception e) { AgentLog.Write("stream line: " + e.Message); }
    }

    void Fail(string why)
    {
        if (stopped)
            return;
        Line("ERROR: " + why);
        CloseAll();
        End(1);
    }

    void End(int code)
    {
        if (Interlocked.Exchange(ref ended, 1) != 0)
            return;
        packets.CompleteAdding();
        control.CompleteAdding();
        try { onExit?.Invoke(code); } catch (Exception e) { AgentLog.Write("stream end: " + e.Message); }
    }

    void Run()
    {
        var r = spec.Request;
        var scid = (uint)Random.Shared.Next(0, int.MaxValue);
        try
        {
            Line($"INFO: KiteOS Phone stream {scid:x8}: {r.Package ?? "screen"}, {r.Codec}, {r.NewDisplay ?? "phone screen"}");
            var push = Adb(30, "push", spec.ServerJar, ServerArgs.DevicePath(scid));
            if (push.Code != 0)
            {
                Fail("Could not push the server: " + push.Out.Trim());
                return;
            }
            forwardPort = FreePort();
            var fwd = Adb(15, "forward", $"tcp:{forwardPort}", "localabstract:" + ServerArgs.SocketName(scid));
            if (fwd.Code != 0)
            {
                forwardPort = 0;
                Fail("Could not open the tunnel: " + fwd.Out.Trim());
                return;
            }
            StartServer(ServerArgs.ShellWords(r, scid));
            if (stopped) return;
            video = ConnectVideo();
            if (video is null)
            {
                Fail("Could not connect to the server on the phone");
                return;
            }
            controlSocket = Connect();
            if (controlSocket is null)
            {
                Fail("Could not connect the control socket");
                return;
            }
            RemoveForward();
            new Thread(SendLoop) { IsBackground = true, Name = "phone control out" }.Start();
            new Thread(DrainDeviceMessages) { IsBackground = true, Name = "phone control in" }.Start();

            var name = StreamProtocol.DeviceName(Read(video, StreamProtocol.DeviceNameLength));
            var id = StreamProtocol.BE32(Read(video, 4), 0);
            switch (StreamProtocol.CodecName(id))
            {
                case "disabled":
                    Fail("Demuxer 'video': stream explicitly disabled by the device");
                    return;
                case "error":
                    Fail("Demuxer 'video': stream configuration error on the device");
                    return;
                case null:
                    Fail($"Demuxer 'video': stream disabled due to unsupported codec 0x{id:x8}");
                    return;
                case var c:
                    codec = c;
                    break;
            }
            var first = StreamProtocol.ParseHeader(Read(video, StreamProtocol.HeaderSize));
            if (!first.Session || first.Width <= 0 || first.Height <= 0)
            {
                Fail("Unexpected packet (not a session header)");
                return;
            }
            width = first.Width;
            height = first.Height;
            session = 1;
            Line($"INFO: Device: {name}; video {codec} {width}x{height}");
            try { SessionChanged?.Invoke(); } catch (Exception e) { AgentLog.Write("stream session: " + e.Message); }
            if (r.StartApp is { Length: > 0 } app)
                Send(ControlMessage.Start(app));
            if (r.ScreenOff)
                Send(ControlMessage.DisplayPower(false));
            new Thread(CountFrames) { IsBackground = true, Name = "phone fps" }.Start();
            Receive(video);
        }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException or InvalidOperationException
                                       or ArgumentException or System.ComponentModel.Win32Exception)
        {
            if (!stopped)
                Fail(e is IOException or SocketException ? "Device disconnected" : e.Message);
        }
    }

    void Receive(Socket s)
    {
        byte[]? config = null;
        var header = new byte[StreamProtocol.HeaderSize];
        while (!stopped)
        {
            ReadInto(s, header);
            var h = StreamProtocol.ParseHeader(header);
            if (h.Session)
            {
                width = h.Width;
                height = h.Height;
                Interlocked.Increment(ref session);
                Line($"INFO: New video size {width}x{height}{(h.ClientResized ? " (the window's)" : "")}");
                try { SessionChanged?.Invoke(); } catch (Exception e) { AgentLog.Write("stream session: " + e.Message); }
                continue;
            }
            if (h.Size <= 0 || h.Size > 64 * 1024 * 1024)
                throw new IOException("bad packet size");
            var data = Read(s, h.Size);
            if (h.Config)
            {
                config = config is null ? data : [.. config, .. data];
                continue;
            }
            if (config is not null)
            {
                data = [.. config, .. data];
                config = null;
            }
            Interlocked.Increment(ref frames);
            if (packets.Count > MostWaiting)
            {
                // the picture fell far behind (or is not there yet): start again from the next key frame
                while (packets.TryTake(out _)) { }
                if (!h.KeyFrame)
                {
                    RequestKeyFrame();
                    continue;
                }
            }
            try { packets.Add(new StreamPacket(data, h.Pts, h.KeyFrame, Stopwatch.GetTimestamp(), session)); }
            catch (InvalidOperationException) { return; }
        }
    }

    /// <summary>scrcpy --print-fps: the frames that came in the last second, once a second.</summary>
    void CountFrames()
    {
        long last = Interlocked.Read(ref frames);
        while (!stopped && !Ended)
        {
            Thread.Sleep(1000);
            var now = Interlocked.Read(ref frames);
            Line($"INFO: {now - last} fps");
            last = now;
        }
    }

    void SendLoop()
    {
        try
        {
            foreach (var m in control.GetConsumingEnumerable())
            {
                var s = controlSocket;
                if (s is null || stopped)
                    return;
                s.Send(m);
            }
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException or InvalidOperationException)
        {
            if (!stopped)
                AgentLog.Write("stream control: " + e.Message);
        }
    }

    /// <summary>Device messages (clipboard, acks) are read so the socket never fills; nothing uses them.</summary>
    void DrainDeviceMessages()
    {
        var b = new byte[4096];
        try
        {
            while (!stopped && controlSocket is { } s && s.Receive(b) > 0) { }
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException) { }
    }

    // ------------------------------------------------------------------ adb, the server, sockets

    sealed record Result(int Code, string Out);

    ProcessStartInfo Psi(IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(spec.Adb)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var (k, v) in spec.Env)
        {
            if (v is null) psi.Environment.Remove(k);
            else psi.Environment[k] = v;
        }
        psi.ArgumentList.Add("-s");
        psi.ArgumentList.Add(spec.Request.Serial);
        foreach (var a in args)
            psi.ArgumentList.Add(a);
        return psi;
    }

    Result Adb(int timeoutS, params string[] args)
    {
        using var p = Process.Start(Psi(args)) ?? throw new InvalidOperationException("adb did not start.");
        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(timeoutS * 1000))
        {
            try { p.Kill(true); } catch (InvalidOperationException) { }
            return new Result(-1, "adb did not answer");
        }
        return new Result(p.ExitCode, outTask.Result + errTask.Result);
    }

    void StartServer(List<string> words)
    {
        var p = Process.Start(Psi(["shell", .. words])) ?? throw new InvalidOperationException("adb did not start.");
        lock (gate)
        {
            if (stopped)
            {
                try { p.Kill(true); } catch (InvalidOperationException) { }
                return;
            }
            server = p;
        }
        p.OutputDataReceived += (_, e) => { if (e.Data is { } l) Line(l); };
        p.ErrorDataReceived += (_, e) => { if (e.Data is { } l) Line(l); };
        p.EnableRaisingEvents = true;
        p.Exited += (_, _) =>
        {
            // the server ended on its own (the phone went, the display could not be made): the stream ends with it
            if (!stopped)
                Task.Delay(500).ContinueWith(_ => Fail("Server connection lost"));
        };
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
    }

    Socket? Connect()
    {
        var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            s.Connect(IPAddress.Loopback, forwardPort);
            return s;
        }
        catch (SocketException)
        {
            s.Dispose();
            return null;
        }
    }

    /// <summary>connect_to_server: up to 100 attempts 100 ms apart, each one reading the dummy byte.</summary>
    Socket? ConnectVideo()
    {
        var one = new byte[1];
        for (int i = 0; i < ConnectAttempts && !stopped; i++)
        {
            if (Connect() is { } s)
            {
                try
                {
                    s.ReceiveTimeout = 2000;
                    if (s.Receive(one) == 1)
                    {
                        s.ReceiveTimeout = 0;
                        return s;
                    }
                }
                catch (SocketException) { }
                s.Dispose();
            }
            if (server is { HasExited: true })
                return null;
            Thread.Sleep(ConnectDelayMs);
        }
        return null;
    }

    static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    void RemoveForward()
    {
        var port = Interlocked.Exchange(ref forwardPort, 0);
        if (port != 0)
            Adb(10, "forward", "--remove", $"tcp:{port}");
    }

    void CloseAll()
    {
        Socket? v, c;
        Process? p;
        lock (gate)
        {
            (v, c, p) = (video, controlSocket, server);
            video = controlSocket = null;
            server = null;
        }
        try { v?.Dispose(); } catch (ObjectDisposedException) { }
        try { c?.Dispose(); } catch (ObjectDisposedException) { }
        if (p is not null)
        {
            try { if (!p.HasExited) p.Kill(true); } catch (InvalidOperationException) { }
            p.Dispose();
        }
        if (forwardPort != 0)
            Task.Run(RemoveForward);
    }

    static byte[] Read(Socket s, int n)
    {
        var b = new byte[n];
        ReadInto(s, b);
        return b;
    }

    static void ReadInto(Socket s, byte[] b)
    {
        int got = 0;
        while (got < b.Length)
        {
            var r = s.Receive(b, got, b.Length - got, SocketFlags.None);
            if (r <= 0)
                throw new IOException("closed");
            got += r;
        }
    }
}

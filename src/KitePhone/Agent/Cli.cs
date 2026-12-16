// KiteOS Phone from the command line, and what the Start shortcuts run (KiteOS usr/bin/phonectl). A thin client of
// the resident instance over its pipe (PipeServer); the instance is started (in the tray) when it is not running.
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using KitePhone.Core;

namespace KitePhone.Agent;

public static class Cli
{
    const string Usage = """
        KitePhone.exe                          (no arguments) the Phone window
          state                                paired phone, its state, open apps
          pair                                 QR pairing: prints the code to scan
          pair-code ADDR CODE                  "Pair device with pairing code" (Android 11+)
          connect ADDR                         connect to ip:port (Wireless debugging)
          apps [PHONE]                         the phone's apps
          refresh [PHONE]                      read the app list again
          launch [PHONE] PKG                   open an app in a window (or bring it forward)
          close [PHONE] PKG                    close that window
          forget [PHONE]                       forget the phone and everything kept for it
          disconnect [PHONE]                   close its windows and drop the Wi-Fi connection
          reconnect [PHONE]                    try to reach a phone that is away, now
          screen [PHONE]                       the phone's own screen in a window
          status [PHONE]                       battery, Wi-Fi, mobile network and the link
          volume [PHONE] LEVEL                 the phone's media volume (status shows its range)
          restart-adb                          restart the connection (adb's server) and look for the phone again
          keys                                 what the phone keys see in each open window
          fit APP-ID                           switch an app between following its window and the phone's
                                               own size (APP-ID: KiteOS.Phone.<phone>.<package>)
          quality APP-ID                       that window's picture quality menu (the title bar's quality
                                               button; that window only)
          set SETTING on|off                   screen-off, sound, prefer-cable, link, notifications,
                                               clipboard, vibrate, start-at-sign-in
          set picture-quality auto|PER-CENT    what app windows open at: auto, 100, 90, 80, 70, 60 or 50
          set max-fps auto|FPS                 the most frames a second app windows stream: auto, 60, 45, 30, 20 or 15
          show                                 the Phone window
          start                                start KiteOS Phone in the tray if a phone is paired
          quit                                 quit KiteOS Phone (its windows close, adb stops); returns
                                               when it has gone, so its folder can be updated

        PHONE can be left out: the phone in use (several can be paired, one is used at a time).
        """;

    static readonly Dictionary<string, string> Settings = new()
    {
        ["screen-off"] = "screen_off", ["sound"] = "sound", ["prefer-cable"] = "prefer_cable", ["link"] = "link",
        ["notifications"] = "notifications", ["clipboard"] = "clipboard", ["vibrate"] = "vibrate",
        ["start-at-sign-in"] = "start_at_sign_in",
    };

    sealed class CliError(string message, int code = 1) : Exception(message)
    {
        public int Code { get; } = code;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool AttachConsole(int processId);

    const int AttachParentProcess = -1;

    /// <summary>Runs one command; returns the exit code (0 done, 1 failed, 2 usage, 130 cancelled).</summary>
    public static int Run(string[] args)
    {
        // a WinExe started from Start or the taskbar has no console: launch failures are told with a toast
        var attached = AttachConsole(AttachParentProcess);
        var hasConsole = attached || GetConsoleWindow() != IntPtr.Zero || Console.IsOutputRedirected;
        try
        {
            Console.OutputEncoding = Encoding.UTF8;
        }
        catch (IOException) { }
        var cmd = args.Length > 0 ? args[0] : "state";
        var rest = args.Skip(1).ToArray();
        try
        {
            return Command(cmd, rest, hasConsole);
        }
        catch (CliError e)
        {
            Console.Error.WriteLine("KitePhone: " + e.Message);
            return e.Code;
        }
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    static extern IntPtr GetConsoleWindow();

    static int Command(string cmd, string[] rest, bool hasConsole)
    {
        if (cmd is "-h" or "--help" or "help" or "/?")
        {
            Console.WriteLine(Usage.TrimEnd());
            return 0;
        }
        if (cmd == "start")
        {
            // at sign-in: nothing runs for phones on a computer that has none paired
            if (Paired())
                Connect(start: true).Dispose();
            return 0;
        }
        if (cmd == "quit")
            return Quit();
        using var pipe = Connect(start: true);
        if (cmd == "show")
        {
            pipe.Call("Show");
            return 0;
        }
        var state = pipe.Call("GetState") as JsonObject ?? throw new CliError("no answer from KiteOS Phone");
        var phones = (state["phones"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        switch (cmd)
        {
            case "state":
                PrintState(state, phones);
                return 0;
            case "pair":
                return Pair(pipe);
            case "pair-code":
                if (rest.Length != 2)
                    throw new CliError("KitePhone.exe pair-code IP:PORT CODE", 2);
                pipe.Call("PairWithCode", rest[0], rest[1]);
                return 0;
            case "connect":
                if (rest.Length != 1)
                    throw new CliError("KitePhone.exe connect IP:PORT", 2);
                pipe.Call("ConnectAddress", rest[0]);
                return 0;
            case "apps":
                foreach (var a in (pipe.Call("ListApps", Pick(phones, rest).Phone) as JsonArray ?? []).OfType<JsonObject>())
                    Console.WriteLine($"{Str(a["package"]),-40} {Str(a["label"])}");
                return 0;
            case "refresh":
                pipe.Call("RefreshApps", Pick(phones, rest).Phone);
                return 0;
            case "launch" or "close":
            {
                var (phone, pkg) = Pick(phones, rest, needPackage: true);
                Told(pipe, hasConsole, () => pipe.Call(cmd == "launch" ? "LaunchApp" : "CloseApp", phone, pkg!));
                return 0;
            }
            case "forget":
                pipe.Call("Forget", Pick(phones, rest).Phone);
                return 0;
            case "disconnect":
                pipe.Call("Disconnect", Pick(phones, rest).Phone);
                return 0;
            case "reconnect":
                pipe.Call("Reconnect", Pick(phones, rest).Phone);
                return 0;
            case "screen":
            {
                var phone = Pick(phones, rest).Phone;
                Told(pipe, hasConsole, () => pipe.Call("MirrorScreen", phone));
                return 0;
            }
            case "restart-adb":
                pipe.Call("RestartConnection");
                return 0;
            case "keys":
                Console.Write(Str(pipe.Call("Keys")));
                return 0;
            case "volume" when rest.Length > 0 && int.TryParse(rest[^1], out var level):
                pipe.Call("SetVolume", Pick(phones, rest[..^1]).Phone, level);
                return 0;
            case "status":
            {
                var st = pipe.Call("GetPhoneStatus", Pick(phones, rest).Phone) as JsonObject;
                PrintStatus(st);
                return 0;
            }
            case "fit":
            {
                var (phone, pkg) = rest.Length == 1 ? ParseAppId(rest[0]) : (null, null);
                if (phone is null || pkg is null)
                    throw new CliError("KitePhone.exe fit KiteOS.Phone.<phone>.<package>", 2);
                Console.WriteLine(Str(pipe.Call("ToggleFit", phone, pkg)));
                return 0;
            }
            case "quality":
            {
                var (phone, pkg) = rest.Length == 1 ? ParseAppId(rest[0]) : (null, null);
                if (phone is null || pkg is null)
                    throw new CliError("KitePhone.exe quality KiteOS.Phone.<phone>.<package>", 2);
                pipe.Call("QualityMenu", phone, pkg);
                return 0;
            }
            case "set" when rest.Length >= 1 && rest[0] == "picture-quality":
                if (rest.Length != 2 || ParseQuality(rest[1]) is not { } quality)
                    throw new CliError("KitePhone.exe set picture-quality auto|100|90|80|70|60|50", 2);
                pipe.Call("SetQuality", quality);
                return 0;
            case "set" when rest.Length >= 1 && rest[0] == "max-fps":
                if (rest.Length != 2 || ParseMaxFps(rest[1]) is not { } maxFps)
                    throw new CliError("KitePhone.exe set max-fps auto|60|45|30|20|15", 2);
                pipe.Call("SetMaxFps", maxFps);
                return 0;
            case "set":
                if (rest.Length != 2 || !Settings.TryGetValue(rest[0], out var name) || rest[1] is not ("on" or "off"))
                    throw new CliError("KitePhone.exe set " + string.Join('|', Settings.Keys) + " on|off", 2);
                pipe.Call("SetSetting", name, rest[1] == "on");
                return 0;
        }
        Console.Error.WriteLine(Usage.TrimEnd());
        return 2;
    }

    /// <summary>A launch from Start has nobody to read an error: it becomes a toast (KiteOS notify()).</summary>
    static void Told(Pipe pipe, bool hasConsole, Action call)
    {
        try
        {
            call();
        }
        catch (CliError e) when (!hasConsole)
        {
            try { pipe.Call("Notify", e.Message); } catch (CliError) { }
            throw;
        }
    }

    /// <summary>`set picture-quality` WORD: "auto" -> 0 (Automatic), "80" or "80%" -> 80; null for anything else.</summary>
    internal static int? ParseQuality(string word) => ParseChoice(word.Trim().TrimEnd('%'), PhoneSettings.QualityChoices);

    /// <summary>`set max-fps` WORD: "auto" -> 0 (Automatic), "45" or "45fps" -> 45; null for anything else.</summary>
    internal static int? ParseMaxFps(string word)
    {
        word = word.Trim();
        if (word.EndsWith("fps", StringComparison.OrdinalIgnoreCase))
            word = word[..^3];
        return ParseChoice(word, PhoneSettings.FpsChoices);
    }

    static int? ParseChoice(string word, int[] choices)
    {
        word = word.Trim().ToLowerInvariant();
        if (word is "auto" or "automatic")
            return 0;
        return int.TryParse(word, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var q) &&
               q > 0 && Array.IndexOf(choices, q) >= 0 ? q : null;
    }

    /// <summary>"KiteOS.Phone.&lt;id&gt;.&lt;pkg&gt;" or KiteOS's "phone.&lt;id&gt;.&lt;pkg&gt;" -> (id, pkg).</summary>
    internal static (string? Phone, string? Package) ParseAppId(string appId)
    {
        string rest;
        if (appId.StartsWith(Paths.AppId + ".", StringComparison.OrdinalIgnoreCase))
            rest = appId[(Paths.AppId.Length + 1)..];
        else if (appId.StartsWith("phone.", StringComparison.Ordinal))
            rest = appId[6..];
        else
            return (null, null);
        var parts = rest.Split('.', 2);
        return parts.Length == 2 && Names.ValidId(parts[0]) && Names.ValidPackage(parts[1]) ? (parts[0], parts[1]) : (null, null);
    }

    /// <summary>KiteOS pick: [PHONE] [PKG] -> (phone, pkg); the phone in use when left out (the agent lists it first).</summary>
    internal static (string Phone, string? Package) Pick(IReadOnlyList<JsonObject> phones, string[] args, bool needPackage = false)
    {
        var ids = phones.Select(p => Str(p["id"])).ToList();
        if (needPackage)
        {
            if (args.Length == 2)
                return (args[0], args[1]);
            if (args.Length == 1 && ids.Count > 0)
                return (ids[0], args[0]);
            throw new CliError("say which app (and which phone)");
        }
        if (args.Length > 0)
            return (args[0], null);
        if (ids.Count > 0)
            return (ids[0], null);
        throw new CliError("no phone is paired");
    }

    static string Str(JsonNode? n) => n is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : n?.ToJsonString() ?? "";
    static bool True(JsonNode? n) => n is JsonValue v && v.GetValueKind() == JsonValueKind.True;

    static void PrintState(JsonObject state, List<JsonObject> phones)
    {
        if (!True(state["installed"]))
            Console.WriteLine("The phone tools are missing: put adb.exe and scrcpy.exe back in the tools folder beside KitePhone.exe.");
        foreach (var ph in phones)
        {
            var android = Str(ph["android"]);
            Console.WriteLine($"{Str(ph["id"])}  {Str(ph["name"])}  Android {(android.Length > 0 ? android : "?")}  " +
                              $"{Str(ph["state"])}{(True(ph["wifi"]) ? " (Wi-Fi)" : "")}");
        }
        if (phones.Count == 0)
            Console.WriteLine("No phone is paired: KitePhone.exe pair");
        foreach (var o in (state["other"] as JsonArray ?? []).OfType<JsonObject>())
            Console.WriteLine($"also connected: {Str(o["serial"])} ({Str(o["why"])})");
        foreach (var s in (state["sessions"] as JsonArray ?? []).OfType<JsonObject>())
            Console.WriteLine($"open: {Str(s["label"])} ({Str(s["package"])})");
        if (phones.Count > 0 && state["settings"] is JsonObject conf)
            Console.WriteLine($"screen-off {(True(conf["screen_off"]) ? "on" : "off")}, sound {(True(conf["sound"]) ? "on" : "off")}");
    }

    static void PrintStatus(JsonObject? st)
    {
        if (st is null)
        {
            Console.WriteLine("Reading the phone: ask again in a moment.");
            return;
        }
        var parts = new List<string>();
        if (st["battery"] is JsonValue b && b.GetValueKind() == JsonValueKind.Number)
            parts.Add($"Battery {b} %" + (True(st["charging"]) ? ", charging" : ""));
        parts.Add(Str(st["wifi"]) is { Length: > 0 } w ? "Wi-Fi " + w : "No Wi-Fi");
        parts.Add(Str(st["mobile"]) is { Length: > 0 } m ? m : "No mobile network");
        Console.WriteLine($"{Str(st["name"])}: {string.Join(" · ", parts)}");
        if (st["link"] is JsonObject link)
        {
            var words = True(link["connected"]) ? "Connected by " + (Str(link["how"]) == "wifi" ? "Wi-Fi" : "cable") : "Not connected";
            if (link["ms"] is JsonValue ms && ms.GetValueKind() == JsonValueKind.Number) words += $" · {ms} ms";
            if (link["fps"] is JsonValue fps && fps.GetValueKind() == JsonValueKind.Number) words += $" · {fps} fps";
            Console.WriteLine(words);
        }
        if (st["media"] is JsonObject media)
            Console.WriteLine($"{(True(media["playing"]) ? "Playing" : "Paused")}: {Str(media["title"])}" +
                              (Str(media["artist"]) is { Length: > 0 } artist ? " · " + artist : ""));
        if (Str(st["ringer"]) is { Length: > 0 } ringer)
            Console.WriteLine("Ringer: " + ringer);
        if (st["volume"] is JsonValue vol && st["volume_max"] is JsonValue vmax)
            Console.WriteLine($"Media volume: {vol} of {vmax}");
    }

    static int Pair(Pipe pipe)
    {
        var payload = Str(pipe.Call("StartPairing"));
        Console.WriteLine("On the phone: Settings > Developer options > Wireless debugging > Pair device with QR code");
        foreach (var row in QrCode.ToHalfBlocks(QrCode.Encode(payload)))
            Console.WriteLine(row);
        var cancelled = false;
        ConsoleCancelEventHandler onCancel = (_, e) =>
        {
            e.Cancel = true;
            cancelled = true;
        };
        Console.CancelKeyPress += onCancel;
        try
        {
            string? last = null;
            while (true)
            {
                if (cancelled)
                {
                    pipe.Call("CancelPairing");
                    return 130;
                }
                var pr = (pipe.Call("GetState") as JsonObject)?["pairing"] as JsonObject;
                var status = pr is null ? "done" : Str(pr["status"]);
                if (status != last)
                {
                    Console.WriteLine(status switch
                    {
                        "waiting" => "Waiting for the phone...", "pairing" => "Pairing...", "connecting" => "Connecting...",
                        "done" => "Paired.", _ => status,
                    });
                    last = status;
                }
                if (status == "failed")
                {
                    Console.WriteLine(Str(pr?["error"]));
                    return 1;
                }
                if (status == "done")
                    return 0;
                Thread.Sleep(1000);
            }
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }
    }

    /// <summary>KiteOS paired(): phones.json lists a phone (read without starting anything).</summary>
    static bool Paired()
    {
        try
        {
            return JsonNode.Parse(File.ReadAllText(Paths.PhonesFile))?["phones"] is JsonObject { Count: > 0 };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }

    // ------------------------------------------------------------------ the pipe
    sealed class Pipe(NamedPipeClientStream stream) : IDisposable
    {
        readonly StreamReader _reader = new(stream, new UTF8Encoding(false), false, 4096, leaveOpen: true);
        readonly StreamWriter _writer = new(stream, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true, NewLine = "\n" };

        public JsonNode? Call(string method, params object[] args)
        {
            var request = new JsonObject
            {
                ["method"] = method,
                ["args"] = new JsonArray(args.Select(a => a switch
                {
                    bool b => (JsonNode)b,
                    int i => (JsonNode)i,
                    _ => (JsonNode)a.ToString()!,
                }).ToArray()),
            };
            string? line;
            try
            {
                _writer.WriteLine(request.ToJsonString());
                var read = _reader.ReadLineAsync();
                if (!read.Wait(TimeSpan.FromMinutes(2)))
                    throw new CliError("KiteOS Phone did not answer.");
                line = read.Result;
            }
            catch (Exception e) when (e is IOException or AggregateException or ObjectDisposedException)
            {
                throw new CliError("KiteOS Phone went away.");
            }
            if (line is null || JsonNode.Parse(line) is not JsonObject reply)
                throw new CliError("KiteOS Phone went away.");
            if (True(reply["ok"]))
                return reply["result"];
            throw new CliError(Str((reply["error"] as JsonObject)?["message"]) is { Length: > 0 } m ? m : "failed");
        }

        public void Dispose()
        {
            _reader.Dispose();
            _writer.Dispose();
            stream.Dispose();
        }
    }

    /// <summary>Asks the resident instance to quit (it is never started for this) and waits until it has gone: its
    /// single-instance mutex is released only after the agent has stopped, so then nothing holds the folder.</summary>
    static int Quit()
    {
        using (var pipe = TryConnect(500))
        {
            if (pipe is null)
            {
                Console.WriteLine("KiteOS Phone is not running.");
                return 0;
            }
            pipe.Call("Quit");
        }
        var until = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < until)
        {
            if (!Mutex.TryOpenExisting(@"Local\" + Paths.PipeName, out var held))
                return 0;
            held.Dispose();
            Thread.Sleep(200);
        }
        throw new CliError("KiteOS Phone did not quit within 20 seconds.");
    }

    /// <summary>Connects to the resident instance, starting it in the tray first when needed (up to 10 s).</summary>
    static Pipe Connect(bool start)
    {
        if (TryConnect(500) is { } pipe)
            return pipe;
        if (!start || Environment.ProcessPath is not { } exe)
            throw new CliError("KiteOS Phone is not running.");
        try
        {
            Process.Start(new ProcessStartInfo(exe) { ArgumentList = { "--tray" }, UseShellExecute = false })?.Dispose();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            throw new CliError("KiteOS Phone would not start: " + e.Message);
        }
        var until = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < until)
        {
            if (TryConnect(500) is { } started)
                return started;
            Thread.Sleep(200);
        }
        throw new CliError("KiteOS Phone did not start.");
    }

    static Pipe? TryConnect(int timeoutMs)
    {
        var stream = new NamedPipeClientStream(".", Paths.PipeName, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
        try
        {
            stream.Connect(timeoutMs);
            return new Pipe(stream);
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException)
        {
            stream.Dispose();
            return null;
        }
    }
}

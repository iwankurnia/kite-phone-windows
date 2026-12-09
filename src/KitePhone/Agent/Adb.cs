// Running adb (KiteOS kitephone/adb.py class Adb): only the adb KiteOS Phone carries (Paths.Adb), with its own server
// port 5039 so an adb server Android Studio runs is neither taken over nor stopped.
using KitePhone.Core;

namespace KitePhone.Agent;

/// <summary>What one run printed. Out is the text (empty for binary runs, see Bytes).</summary>
internal sealed record AdbResult(int Code, string Out, string Err, byte[] Bytes)
{
    public bool Ok => Code == 0;
}

/// <summary>The adb the agent and the Library use (a fake in the tests).</summary>
internal interface IAdb
{
    string Path { get; }
    /// <summary>Environment changes for adb and scrcpy (ANDROID_ADB_SERVER_PORT).</summary>
    IReadOnlyDictionary<string, string?> Env { get; }
    AdbResult Run(IReadOnlyList<string> args, string? serial = null, double timeout = 20, bool binary = false,
        CancellationToken ct = default);
}

internal static class AdbExtensions
{
    /// <summary>`adb -s SERIAL shell WORDS...` (text).</summary>
    public static AdbResult Shell(this IAdb adb, string serial, double timeout, params string[] words) =>
        adb.Run(["shell", .. words], serial, timeout);

    /// <summary>KiteOS Adb.shell: exec-out, no tty, bytes kept as they are.</summary>
    public static AdbResult ExecOut(this IAdb adb, string serial, double timeout, bool binary, params string[] words) =>
        adb.Run(["exec-out", .. words], serial, timeout, binary);

    /// <summary>`content read --uri URI` through exec-out: the bytes, or null when it failed.</summary>
    public static byte[]? Read(this IAdb adb, string serial, string uri, double timeout = 60)
    {
        var r = adb.ExecOut(serial, timeout, true, "content", "read", "--uri", uri);
        return r.Ok ? r.Bytes : null;
    }

    public static bool StartServer(this IAdb adb) => adb.Run(["start-server"], timeout: 30).Ok;
    public static void KillServer(this IAdb adb) => adb.Run(["kill-server"], timeout: 10);

    public static List<Device> Devices(this IAdb adb)
    {
        var r = adb.Run(["devices", "-l"], timeout: 15);
        return r.Ok ? AdbText.ParseDevices(r.Out) : [];
    }

    public static List<MdnsService> Mdns(this IAdb adb)
    {
        var r = adb.Run(["mdns", "services"], timeout: 10);
        return r.Ok ? AdbText.ParseMdns(r.Out) : [];
    }

    public static string? Pair(this IAdb adb, string addr, string code)
    {
        var r = adb.Run(["pair", addr, code], timeout: 30);
        return AdbText.PairOk(r.Out + "\n" + r.Err);
    }

    public static bool Connect(this IAdb adb, string addr)
    {
        var r = adb.Run(["connect", addr], timeout: 20);
        return AdbText.ConnectOk(r.Out + "\n" + r.Err);
    }

    public static void Disconnect(this IAdb adb, string serial) => adb.Run(["disconnect", serial], timeout: 10);

    public static bool Install(this IAdb adb, string serial, string apk)
    {
        var r = adb.Run(["install", "-r", apk], serial, 120);
        return r.Ok && (r.Out + r.Err).Contains("Success", StringComparison.Ordinal);
    }
}

internal sealed class Adb : IAdb
{
    /// <summary>KiteOS adb.PORT; KITE_PHONE_ADB_PORT overrides it (tests).</summary>
    public static string Port => Environment.GetEnvironmentVariable("KITE_PHONE_ADB_PORT") is { Length: > 0 } p ? p : "5039";

    public Adb(string? path = null)
    {
        Path = path ?? Paths.Adb;
        Env = OwnServer();
    }

    public string Path { get; }
    public IReadOnlyDictionary<string, string?> Env { get; }

    /// <summary>KiteOS adb.own_server: our adb port, unless ADB_SERVER_SOCKET points at another computer's server.</summary>
    public static Dictionary<string, string?> OwnServer()
    {
        var env = new Dictionary<string, string?>();
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ADB_SERVER_SOCKET")))
            env["ANDROID_ADB_SERVER_PORT"] = Port;
        return env;
    }

    public static bool RemoteServer => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ADB_SERVER_SOCKET"));

    public AdbResult Run(IReadOnlyList<string> args, string? serial = null, double timeout = 20, bool binary = false,
        CancellationToken ct = default)
    {
        var argv = new List<string>();
        if (serial is not null)
            argv.AddRange(["-s", serial]);
        argv.AddRange(args);
        var r = ProcessRunner.Run(Path, argv, Env, timeout, ct);
        return new AdbResult(r.Code, binary ? "" : Text.Utf8(r.Out), r.Err, binary ? r.Out : []);
    }
}

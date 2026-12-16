// The resident instance's door for the CLI and the Start shortcuts (KiteOS: org.kiteos.Phone1 on the session bus).
// A named pipe only the signed-in user may open; one JSON object a line each way:
//   {"method":"LaunchApp","args":["id","pkg"]}  ->  {"ok":true,"result":...}
//                                               or  {"ok":false,"error":{"name":"NotConnected","message":"..."}}
// Calls run on the UI thread (the thread Start was called on), as the agent expects.
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json.Nodes;
using KitePhone.Core;

namespace KitePhone.Agent;

public sealed class PipeServer : IDisposable
{
    /// <summary>A request line longer than this ends the connection.</summary>
    const int MaxLine = 64 * 1024;
    const int Instances = 8;

    readonly IPhoneAgent _agent;
    readonly INotifier _notifier;
    readonly string _name;
    readonly CancellationTokenSource _stop = new();
    SynchronizationContext? _context;
    bool _started;

    public PipeServer(IPhoneAgent agent, INotifier notifier) : this(agent, notifier, Paths.PipeName)
    {
    }

    internal PipeServer(IPhoneAgent agent, INotifier notifier, string pipeName)
    {
        _agent = agent;
        _notifier = notifier;
        _name = pipeName;
    }

    /// <summary>The CLI asked for the Phone window (`KitePhone.exe show`, a second start of the app).</summary>
    public event Action? ShowRequested;

    /// <summary>The instance should quit: asked by Quit (KitePhone quit) or after RemoveFromThisComputer (the tray's
    /// menu quits by itself).</summary>
    public event Action? QuitRequested;

    internal static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    /// <summary>Starts listening. False when another instance listens already (it owns the pipe).</summary>
    public bool Start()
    {
        if (_started)
            return true;
        _context = SynchronizationContext.Current;
        NamedPipeServerStream first;
        try
        {
            first = Create(first: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        _started = true;
        _ = Task.Run(() => Listen(first));
        return true;
    }

    NamedPipeServerStream Create(bool first)
    {
        var security = new PipeSecurity();
        var me = WindowsIdentity.GetCurrent().User!;
        security.SetOwner(me);
        security.AddAccessRule(new PipeAccessRule(me, PipeAccessRights.FullControl, AccessControlType.Allow));
        var options = PipeOptions.Asynchronous | (first ? PipeOptions.FirstPipeInstance : PipeOptions.None);
        return NamedPipeServerStreamAcl.Create(_name, PipeDirection.InOut, Instances, PipeTransmissionMode.Byte, options,
            0, 0, security);
    }

    async Task Listen(NamedPipeServerStream? pipe)
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                pipe ??= Create(first: false);
                await pipe.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                pipe?.Dispose();
                return;
            }
            catch (IOException)
            {
                pipe?.Dispose();
                pipe = null;
                await Task.Delay(200).ConfigureAwait(false);   // all instances busy
                continue;
            }
            var connected = pipe;
            pipe = null;
            _ = Task.Run(() => Serve(connected));
        }
        pipe?.Dispose();
    }

    async Task Serve(NamedPipeServerStream pipe)
    {
        using (pipe)
        {
            try
            {
                var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true);
                var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true, NewLine = "\n" };
                while (!_stop.IsCancellationRequested)
                {
                    var line = await ReadLine(reader).ConfigureAwait(false);
                    if (line is null)
                        return;
                    var reply = await Handle(line).ConfigureAwait(false);
                    await writer.WriteLineAsync(reply).ConfigureAwait(false);
                }
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
        }
    }

    static async Task<string?> ReadLine(StreamReader reader)
    {
        var sb = new StringBuilder();
        var buf = new char[1];
        while (await reader.ReadAsync(buf.AsMemory()).ConfigureAwait(false) == 1)
        {
            if (buf[0] == '\n')
                return sb.ToString().TrimEnd('\r');
            sb.Append(buf[0]);
            if (sb.Length > MaxLine)
                return null;
        }
        return sb.Length > 0 ? sb.ToString() : null;
    }

    internal async Task<string> Handle(string line)
    {
        string method;
        JsonArray args;
        try
        {
            var doc = JsonNode.Parse(line) as JsonObject ?? throw new JsonException();
            method = doc["method"]?.GetValue<string>() ?? throw new JsonException();
            args = doc["args"] as JsonArray ?? [];
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            return Error("BadRequest", "A request is {\"method\": ..., \"args\": [...]}.");
        }
        try
        {
            var result = await OnUiThread(() => Call(method, args)).ConfigureAwait(false);
            return new JsonObject { ["ok"] = true, ["result"] = result }.ToJsonString(Json);
        }
        catch (PhoneError e)
        {
            return Error(e.Name, e.Message);
        }
        catch (Exception e)
        {
            return Error("Failed", $"{e.GetType().Name}: {e.Message}");   // never take the instance down for one call
        }
    }

    static string Error(string name, string message) =>
        new JsonObject { ["ok"] = false, ["error"] = new JsonObject { ["name"] = name, ["message"] = message } }.ToJsonString(Json);

    /// <summary>Raises QuitRequested on the UI thread once the current answer is on its way (directly when there
    /// is no UI thread, as in tests).</summary>
    void RequestQuit()
    {
        if (_context is null)
            QuitRequested?.Invoke();
        else
            _context.Post(_ => QuitRequested?.Invoke(), null);
    }

    Task<JsonNode?> OnUiThread(Func<Task<JsonNode?>> call)
    {
        if (_context is null)
            return call();
        var done = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _context.Post(async _ =>
        {
            try
            {
                done.TrySetResult(await call());
            }
            catch (Exception e)
            {
                done.TrySetException(e);
            }
        }, null);
        return done.Task;
    }

    static string Str(JsonArray args, int i, string what)
    {
        if (i >= args.Count || args[i] is not JsonValue v || v.GetValueKind() != JsonValueKind.String)
            throw new PhoneError("BadRequest", $"Missing {what}.");
        return v.GetValue<string>();
    }

    static int Int(JsonArray args, int i, string what)
    {
        if (i >= args.Count || args[i] is not JsonValue v || v.GetValueKind() != JsonValueKind.Number)
            throw new PhoneError("BadRequest", $"Missing {what}.");
        return (int)v.GetValue<double>();
    }

    static bool Bool(JsonArray args, int i, string what)
    {
        if (i < args.Count && args[i] is JsonValue v)
        {
            switch (v.GetValueKind())
            {
                case JsonValueKind.True: return true;
                case JsonValueKind.False: return false;
                case JsonValueKind.String when v.GetValue<string>() is "true" or "false":
                    return v.GetValue<string>() == "true";
            }
        }
        throw new PhoneError("BadSetting", "A setting is true or false.");
    }

    static JsonNode? Node<T>(T value) => JsonSerializer.SerializeToNode(value, Json);

    async Task<JsonNode?> Call(string method, JsonArray a)
    {
        var agent = _agent;
        switch (method)
        {
            case "GetState": return Node(agent.State);
            case "Ping": agent.Ping(); return null;
            case "Show": agent.Ping(); ShowRequested?.Invoke(); return null;
            case "Notify": _notifier.Notify(Str(a, 0, "text")); return null;
            case "StartPairing": return await agent.StartPairingAsync();
            case "CancelPairing": agent.CancelPairing(); return null;
            case "PairWithCode": await agent.PairWithCodeAsync(Str(a, 0, "address"), Str(a, 1, "code")); return null;
            case "ConnectAddress": await agent.ConnectAddressAsync(Str(a, 0, "address")); return null;
            case "ListApps": return Node(agent.ListApps(Str(a, 0, "phone")));
            case "RefreshApps": agent.RefreshApps(Str(a, 0, "phone")); return null;
            case "LaunchApp": await agent.LaunchAppAsync(Str(a, 0, "phone"), Str(a, 1, "package")); return null;
            case "CloseApp": agent.CloseApp(Str(a, 0, "phone"), Str(a, 1, "package")); return null;
            case "Forget": agent.Forget(Str(a, 0, "phone")); return null;
            case "Disconnect": agent.Disconnect(Str(a, 0, "phone")); return null;
            case "SetSetting": agent.SetSetting(Str(a, 0, "name"), Bool(a, 1, "value")); return null;
            case "SetQuality": agent.SetQuality(Int(a, 0, "quality")); return null;
            case "SetMaxFps": agent.SetMaxFps(Int(a, 0, "fps")); return null;
            case "Keys": return JsonValue.Create(PhoneKeymap.Describe?.Invoke() ?? "No phone windows are open.\n");
            case "GetPhoneStatus": return Node(agent.GetPhoneStatus(Str(a, 0, "phone")));
            case "Reconnect": agent.Reconnect(Str(a, 0, "phone")); return null;
            case "RestartConnection": agent.RestartConnection(); return null;
            case "SwitchToWifi": await agent.SwitchToWifiAsync(Str(a, 0, "phone")); return null;
            case "MirrorScreen": await agent.MirrorScreenAsync(Str(a, 0, "phone")); return null;
            case "MediaKey": agent.MediaKey(Str(a, 0, "phone"), Str(a, 1, "key")); return null;
            case "ToggleFit": return agent.ToggleFit(Str(a, 0, "phone"), Str(a, 1, "package"));
            case "QualityMenu": agent.QualityMenu(Str(a, 0, "phone"), Str(a, 1, "package")); return null;
            case "SetRinger": agent.SetRinger(Str(a, 0, "phone"), Str(a, 1, "mode")); return null;
            case "SetVolume": agent.SetVolume(Str(a, 0, "phone"), Int(a, 1, "level")); return null;
            case "SetActivePhone": agent.SetActivePhone(Str(a, 0, "phone")); return null;
            case "Quit":
                // as the tray's Quit: the agent stops (windows closed, adb's server stopped) once this answer is sent
                RequestQuit();
                return null;
            case "RemoveFromThisComputer":
                await agent.RemoveFromThisComputerAsync(a.Count > 0 && Bool(a, 0, "keepPairings"));
                // nothing is left to run for: quit once this answer is on its way
                RequestQuit();
                return null;
            default:
                throw new PhoneError("BadRequest", $"No method called {method}.");
        }
    }

    public void Dispose()
    {
        _stop.Cancel();     // not disposed: the listener may still read its token
    }
}

// The agent on its own against a phone or the emulator, with fakes for the Windows side (no windows, no toasts,
// no Start entries): prints GetState, ListApps after RefreshApps, GetPhoneStatus, a Library media page and the
// /sdcard listing, then stops.
//
// Safe beside other users of the same adb server: KITE_PHONE_KEEP_ADB=1 (Stop never kills adb's server),
// KITE_PHONE_NO_COMPANION_INSTALL=1 (the companion is never installed or replaced), sound off (no sound scrcpy),
// a temporary home that is deleted at the end. No app window is opened and nothing is forgotten or disconnected.
//
//   dotnet run, project build/agent/AgentCheck.csproj   (the tools from tools\bundle, adb's port 5039)
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using KitePhone.Agent;
using KitePhone.Core;
using KitePhone.Fakes;

namespace KitePhone.AgentDemo;

internal static class Program
{
    static int Main(string[] args)
    {
        var home = Path.Combine(Path.GetTempPath(), "kitephone-demo-" + Environment.ProcessId);
        Directory.CreateDirectory(home);
        File.WriteAllText(Path.Combine(home, "settings.json"),
            new JsonObject { ["sound"] = false, ["notifications"] = false, ["clipboard"] = false }.ToJsonString());
        Environment.SetEnvironmentVariable("KITE_PHONE_HOME", home);
        Environment.SetEnvironmentVariable("KITE_PHONE_KEEP_ADB", "1");
        Environment.SetEnvironmentVariable("KITE_PHONE_NO_COMPANION_INSTALL", "1");
        if (Environment.GetEnvironmentVariable("KITE_PHONE_TOOLS") is not { Length: > 0 })
            Environment.SetEnvironmentVariable("KITE_PHONE_TOOLS", FindTools());
        try
        {
            return Run(args);      // Paths reads the environment the first time it is used: only from here on
        }
        finally
        {
            AgentLog.File = null;
            try { Directory.Delete(home, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    static string FindTools()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "tools", "bundle", "adb.exe")))
                return Path.Combine(dir.FullName, "tools", "bundle");
        return Path.Combine(AppContext.BaseDirectory, "tools");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Run(string[] args)
    {
        var loop = new Loop();
        SynchronizationContext.SetSynchronizationContext(loop);
        Console.WriteLine($"KitePhone agent demo: tools {Paths.ToolsDir}, adb port {Adb.Port}, home {Paths.Home}");
        var frames = new FakeFrames();
        var notifier = new FakeNotifier();
        var agent = new PhoneAgent(frames, new FakeLinks(), notifier, new FakeClipboard(), new FakePower(), new FakeAutostart());
        agent.Message += (kind, text) => Console.WriteLine($"  [{kind}] {text}");
        agent.Start();
        agent.EnsureTracking();        // as when a phone is plugged in for the first time (the UI's Connect by cable)
        var ok = false;
        try
        {
            if (!loop.RunUntil(() => agent.State.Phones.Any(p => p.Connected), 30))
            {
                Console.WriteLine("No phone connected within 30 s. GetState:");
                Print(agent.State);
                return 1;
            }
            var phone = agent.State.ActivePhone!;
            Console.WriteLine("\n== GetState");
            Print(agent.State);

            Console.WriteLine("\n== RefreshApps, then ListApps");
            agent.RefreshApps(phone.Id);
            loop.RunUntil(() => !agent.Refreshing, 120);
            var apps = agent.ListApps(phone.Id);
            Console.WriteLine($"{apps.Count} apps");
            foreach (var a in apps.Take(12))
                Console.WriteLine($"  {a.Package,-45} {a.Label}{(a.System ? " (system)" : "")}{(a.Icon.Length > 0 ? " [icon]" : "")}");

            Console.WriteLine("\n== GetPhoneStatus");
            var st = agent.GetPhoneStatus(phone.Id);
            if (st is null)
            {
                loop.RunUntil(() => agent.GetPhoneStatus(phone.Id) is not null, 20);
                st = agent.GetPhoneStatus(phone.Id);
            }
            Print(st);

            Console.WriteLine("\n== Library: media page 0..10");
            try
            {
                var page = loop.Wait(agent.Library.MediaAsync(phone.Id, 0, 10), 60);
                Console.WriteLine($"total {page.Total}");
                foreach (var m in page.Items)
                    Console.WriteLine($"  {m.Key} {m.Kind} {m.Name} {m.Size} B {m.Path}");
            }
            catch (PhoneError e)
            {
                Console.WriteLine($"  {e.Name}: {e.Message}");
            }

            Console.WriteLine("\n== Library: /sdcard");
            try
            {
                foreach (var f in loop.Wait(agent.Library.ListAsync(phone.Id, "/sdcard", false), 60))
                    Console.WriteLine($"  {(f.IsFolder ? "[folder]" : f.Size + " B"),-12} {f.Path}");
            }
            catch (PhoneError e)
            {
                Console.WriteLine($"  {e.Name}: {e.Message}");
            }
            ok = true;
        }
        finally
        {
            agent.Stop();
            loop.RunUntil(() => false, 1);       // let the last posts run
            Console.WriteLine($"\nStopped. Frames opened: {frames.Opened.Count}; toasts: {notifier.Toasts.Count}.");
        }
        return ok ? 0 : 1;
    }

    static void Print<T>(T value) => Console.WriteLine(JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));
}

/// <summary>The agent's UI thread for a console: posts queue up and run while the main thread pumps.</summary>
internal sealed class Loop : SynchronizationContext
{
    readonly BlockingCollection<(SendOrPostCallback, object?)> _queue = [];

    public override void Post(SendOrPostCallback d, object? state) => _queue.Add((d, state));

    public override void Send(SendOrPostCallback d, object? state) => throw new NotSupportedException();

    public override SynchronizationContext CreateCopy() => this;

    /// <summary>Runs posts until DONE or SECONDS have gone; true when DONE.</summary>
    public bool RunUntil(Func<bool> done, double seconds)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (true)
        {
            if (done())
                return true;
            var left = end - DateTime.UtcNow;
            if (left <= TimeSpan.Zero)
                return false;
            if (_queue.TryTake(out var item, left < TimeSpan.FromMilliseconds(100) ? left : TimeSpan.FromMilliseconds(100)))
                item.Item1(item.Item2);
        }
    }

    public T Wait<T>(Task<T> task, double seconds)
    {
        if (!RunUntil(() => task.IsCompleted, seconds))
            throw new PhoneError("Failed", "timed out");
        return task.GetAwaiter().GetResult();
    }
}

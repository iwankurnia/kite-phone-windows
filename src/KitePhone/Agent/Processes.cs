// Child processes: one-shot runs (adb commands, scrcpy --list-*) and long-lived ones read line by line
// (scrcpy windows, the events stream, the clipboard bridge, logcat, adb track-devices). No console windows,
// arguments through ArgumentList (never a command line built by concatenation).
using System.Runtime.InteropServices;

namespace KitePhone.Agent;

internal readonly record struct RunResult(int Code, byte[] Out, string Err);

internal static class ProcessRunner
{
    static ProcessStartInfo Info(string file, IEnumerable<string> args, IReadOnlyDictionary<string, string?>? env)
    {
        var psi = new ProcessStartInfo(file)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = System.IO.Path.GetDirectoryName(file) is { Length: > 0 } d && Directory.Exists(d)
                ? d : Environment.CurrentDirectory,
        };
        foreach (var a in args)
            psi.ArgumentList.Add(a);
        if (env is not null)
            foreach (var (k, v) in env)
            {
                if (v is null)
                    psi.Environment.Remove(k);
                else
                    psi.Environment[k] = v;
            }
        return psi;
    }

    /// <summary>KiteOS Adb.run: 124 "timed out" on a timeout, 127 when it would not start.</summary>
    public static RunResult Run(string file, IReadOnlyList<string> args, IReadOnlyDictionary<string, string?>? env,
        double timeoutSeconds, CancellationToken ct = default)
    {
        Process p;
        try
        {
            p = Process.Start(Info(file, args, env)) ?? throw new InvalidOperationException("no process");
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return new RunResult(127, [], e.Message);
        }
        using (p)
        {
            var output = new MemoryStream();
            var outTask = p.StandardOutput.BaseStream.CopyToAsync(output, CancellationToken.None);
            var errTask = p.StandardError.ReadToEndAsync(CancellationToken.None);
            var finished = false;
            try
            {
                finished = p.WaitForExitAsync(ct).Wait(TimeSpan.FromSeconds(timeoutSeconds));
            }
            catch (AggregateException) { }
            if (!finished)
            {
                Kill(p);
                return new RunResult(124, [], ct.IsCancellationRequested ? "cancelled" : "timed out");
            }
            try
            {
                Task.WaitAll([outTask, errTask], TimeSpan.FromSeconds(5));
            }
            catch (AggregateException) { }
            var err = errTask.IsCompletedSuccessfully ? errTask.Result : "";
            return new RunResult(p.ExitCode, output.ToArray(), err);
        }
    }

    public static void Kill(Process p)
    {
        try
        {
            if (!p.HasExited)
                p.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
        catch (NotSupportedException) { }
    }

    /// <summary>A long-lived child read line by line (or in chunks with Raw). Callbacks come on worker threads.</summary>
    public static ChildProcess Start(ChildSpec spec, Action<string>? onLine, Action<int>? onExit)
    {
        var psi = Info(spec.File, spec.Args, spec.Env);
        psi.RedirectStandardOutput = spec.ReadOutput;
        psi.RedirectStandardError = spec.ReadOutput;
        if (spec.Stdin)
        {
            psi.RedirectStandardInput = true;
            psi.StandardInputEncoding = new UTF8Encoding(false);
        }
        if (spec.ReadOutput)
        {
            psi.StandardOutputEncoding = new UTF8Encoding(false);
            psi.StandardErrorEncoding = new UTF8Encoding(false);
        }
        var p = Process.Start(psi) ?? throw new InvalidOperationException("The process did not start.");
        return new ChildProcess(p, spec, onLine, onExit);
    }
}

internal sealed record ChildSpec(string File, IReadOnlyList<string> Args, IReadOnlyDictionary<string, string?> Env)
{
    /// <summary>Text is written to its standard input (the clipboard bridge).</summary>
    public bool Stdin { get; init; }
    /// <summary>Output handed over as it comes, not by line (adb track-devices' length-prefixed blocks).</summary>
    public bool Raw { get; init; }
    /// <summary>False: output is not read at all (the sound-only scrcpy).</summary>
    public bool ReadOutput { get; init; } = true;
    /// <summary>Standard error comes with the output lines (KiteOS STDERR_MERGE); false drops it (STDERR_SILENCE).
    /// Raw output never has it.</summary>
    public bool MergeErrors { get; init; } = true;
}

/// <summary>A child the agent keeps (the fakes in the tests implement it too).</summary>
internal interface IChildProcess
{
    int Id { get; }
    /// <summary>Ends it: with WINDOW, gracefully (WM_CLOSE to its window, killed after 2 s), else killed.</summary>
    void Stop(IntPtr window = default);
    /// <summary>Writes TEXT to its standard input; false when that failed.</summary>
    bool Write(string text);
}

internal sealed class ChildProcess : IChildProcess
{
    readonly Process _p;
    readonly Action<string>? _onLine;
    readonly Action<int>? _onExit;
    int _ended;

    public ChildProcess(Process p, ChildSpec spec, Action<string>? onLine, Action<int>? onExit)
    {
        _p = p;
        _onLine = onLine;
        _onExit = onExit;
        Id = p.Id;
        var readers = new List<Task>();
        if (spec.ReadOutput)
        {
            readers.Add(spec.Raw ? Task.Run(() => ReadRaw(p.StandardOutput)) : Task.Run(() => ReadLines(p.StandardOutput, onLine)));
            // stderr is read either way (a full pipe would stop the child), handed over only when merged
            var errors = spec.MergeErrors && !spec.Raw ? onLine : null;
            readers.Add(Task.Run(() => ReadLines(p.StandardError, errors)));
        }
        Task.Run(async () =>
        {
            try
            {
                await Task.WhenAll(readers).ConfigureAwait(false);
                await p.WaitForExitAsync().ConfigureAwait(false);
            }
            catch (Exception e) when (e is InvalidOperationException or IOException) { }
            End();
        });
    }

    public int Id { get; }

    void End()
    {
        if (Interlocked.Exchange(ref _ended, 1) != 0)
            return;
        int code;
        try
        {
            code = _p.ExitCode;
        }
        catch (InvalidOperationException)
        {
            code = -1;
        }
        _p.Dispose();
        _onExit?.Invoke(code);
    }

    static async Task ReadLines(StreamReader reader, Action<string>? onLine)
    {
        try
        {
            while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
                onLine?.Invoke(line);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
    }

    async Task ReadRaw(StreamReader reader)
    {
        var buf = new char[4096];
        try
        {
            int n;
            while ((n = await reader.ReadAsync(buf, CancellationToken.None).ConfigureAwait(false)) > 0)
                _onLine?.Invoke(new string(buf, 0, n));
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
    }

    public bool Write(string text)
    {
        try
        {
            _p.StandardInput.Write(text);
            _p.StandardInput.Flush();
            return true;
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
        {
            return false;
        }
    }

    public void Stop(IntPtr window = default)
    {
        if (Volatile.Read(ref _ended) != 0)
            return;
        if (window != IntPtr.Zero && PostMessageW(window, WmClose, IntPtr.Zero, IntPtr.Zero))
        {
            Task.Delay(2000).ContinueWith(_ =>
            {
                if (Volatile.Read(ref _ended) == 0)
                    Kill();
            }, TaskScheduler.Default);
            return;
        }
        Kill();
    }

    void Kill()
    {
        try
        {
            ProcessRunner.Kill(_p);
        }
        catch (ObjectDisposedException) { }
    }

    const uint WmClose = 0x0010;

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
}

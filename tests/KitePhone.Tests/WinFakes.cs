// Stand-ins for the Windows side (IAppFrames, IShellLinks, INotifier, IClipboardHost, IPowerInfo, IAutostart), for
// the tests and the agent's console demo (build/agent). They record what they were asked and show nothing.
using KitePhone.Core;

namespace KitePhone.Fakes;

internal sealed class FakeFrames : IAppFrames
{
    public readonly List<AppFrameRequest> Opened = [];
    public readonly List<FakeFrame> Frames = [];
    public (int Width, int Height, double Scale) ScreenSize = (1920, 1040, 1.0);

    public IAppFrame Open(AppFrameRequest request)
    {
        Opened.Add(request);
        var f = new FakeFrame(request.AppId);
        Frames.Add(f);
        return f;
    }

    public (int Width, int Height, double Scale) Screen() => ScreenSize;
}

internal sealed class FakeFrame(string appId) : IAppFrame
{
    public string AppId { get; } = appId;
    public IntPtr Adopted;
    public int Activated;
    public bool Closed;
    public bool? Fit;
    public bool IsOpen => !Closed;

    public KitePhone.Stream.IPhoneStream? Attached;
    public void Adopt(IntPtr scrcpyWindow) => Adopted = scrcpyWindow;
    public void Attach(KitePhone.Stream.IPhoneStream stream) => Attached = stream;
    public void Activate() => Activated++;
    public void Close() => Closed = true;
    public void SetFit(bool fitIsPhone) => Fit = fitIsPhone;
    public int QualityMenus;
    public void ShowQualityMenu() => QualityMenus++;

    public event Action<int, int>? Resized;
    public event Action? BackPressed;
    public event Action? FitPressed;
    public event Action<int>? QualityChosen;
    public event Action<bool>? ScrollKey;
    public event Action? ClosedByUser;

    public void UserCloses()
    {
        Closed = true;
        ClosedByUser?.Invoke();
    }

    public void PressFit() => FitPressed?.Invoke();
    public void PressBack() => BackPressed?.Invoke();
    public void ChooseQuality(int quality) => QualityChosen?.Invoke(quality);

    // the agent ignores these; raised so the compiler sees them used
    public void Nudge()
    {
        Resized?.Invoke(1, 1);
        ScrollKey?.Invoke(true);
    }
}

internal sealed class FakeLinks : IShellLinks
{
    public readonly Dictionary<string, List<string>> Shown = [];
    public int AppShortcut;

    public void EnsureAppShortcut() => AppShortcut++;
    public void SetLaunchers(string phoneId, string phoneName, IReadOnlyList<AppEntry> apps) =>
        Shown[phoneId] = apps.Select(a => a.Package).ToList();
    public void RemoveLaunchers(string phoneId) => Shown.Remove(phoneId);
    public void RemoveAll() => Shown.Clear();
    public string IcoFor(string phoneId, string package, string pngPath) => Path.ChangeExtension(pngPath, ".ico");
}

internal sealed class FakeNotifier : INotifier
{
    public readonly List<string> Toasts = [];
    public readonly Dictionary<string, (string Phone, string Title, string Text, int Buttons)> Notes = [];
    /// <summary>key -> (quiet, when) as last shown.</summary>
    public readonly Dictionary<string, (bool Quiet, long When)> How = [];
    /// <summary>Every show, in order (a replaced one counts again).</summary>
    public int Shows;
    public bool Quiet = false;

    public void Notify(string text)
    {
        Toasts.Add(text);
        if (!Quiet)
            Console.WriteLine("  [toast] " + text);
    }

    public void ShowPhoneNotification(string key, string phoneId, string package, string app, string title, string text,
        string iconPng, string picturePng, IReadOnlyList<(int Index, string Title)> buttons, bool quiet = false,
        long when = 0)
    {
        Notes[key] = (phoneId, title, text, buttons.Count);
        How[key] = (quiet, when);
        Shows++;
    }

    public void RemovePhoneNotification(string key) => Notes.Remove(key);
    public void RemoveAllPhoneNotifications() => Notes.Clear();

    public event Action<string>? Activated;
    public event Action<string, int>? ButtonPressed;
    public event Action<string>? Dismissed;

    public void Click(string key) => Activated?.Invoke(key);
    public void Press(string key, int index) => ButtonPressed?.Invoke(key, index);
    public void Dismiss(string key) => Dismissed?.Invoke(key);
}

internal sealed class FakeClipboard : IClipboardHost
{
    public bool Watching;
    public readonly List<string> Set = [];
    public event Action<string>? Copied;

    public void Start() => Watching = true;
    public void Stop() => Watching = false;
    public void SetText(string text) => Set.Add(text);
    public void Copy(string text) => Copied?.Invoke(text);
}

internal sealed class FakePower : IPowerInfo
{
    public string Mode { get; set; } = "balanced";
    public event Action? Changed;
    public void Change(string mode)
    {
        Mode = mode;
        Changed?.Invoke();
    }
}

internal sealed class FakeAutostart : IAutostart
{
    public bool IsOn { get; private set; }
    public void Set(bool on) => IsOn = on;
}

// KiteOS kite-phone-keys.cpp on Windows: while one of our app frames is the foreground window, the keys
// PhoneKeymap names are taken (press and release) and do what it says (owner, 2026-12-09): with a video in
// the frame, Up / Down a swipe on the phone, Space play / pause (a tap in the middle with no player), Left /
// Right rewind / fast-forward; in every frame Ctrl+Up / Ctrl+Down one mouse-wheel step; everywhere else,
// and while the app's focus is a text field, the keys are the app's. Held: again after 400 ms, then
// every 350 ms (swipes, seeking) or 120 ms (wheel steps); Space does not repeat (the key no longer reaches
// scrcpy, so its own repeat does not run).
//
// The same hook gives the frame F11 (full screen and back, as kite-decor's F11) and Alt+F4 (close the
// frame, not only scrcpy): the keyboard focus is in scrcpy's window, another process's, so these keys
// would otherwise go to scrcpy.
//
// Battery: the hook is installed only while at least one frame is open; a few comparisons per key press;
// the repeat timer runs only while a key is held in a frame, the swipe's 8 ms timer only for its 200 ms.
using KitePhone.Core;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using static KitePhone.Win.Native;

namespace KitePhone.Win;

internal static class PhoneKeys
{
    const uint LLKHF_UP = 0x80;

    static readonly List<AppFrame> frames = [];
    static readonly LowLevelKeyboardProc proc = OnKey;   // kept alive while hooked
    static IntPtr hook;
    static int held;                           // the key taken and held
    static PhoneKeyDecision heldWhat;          // what it does
    static AppFrame? heldFrame;
    static readonly HashSet<int> swallowUp = [];   // other keys whose press we took (F11, F4)
    static DispatcherTimer? delay, repeat;

    /// <summary>`KitePhone keys`: each open frame as the hook sees it.</summary>
    static string Describe() => System.Windows.Application.Current.Dispatcher.Invoke(() =>
    {
        if (frames.Count == 0)
            return "No phone windows are open.\n";
        var fg = Foreground();
        var text = $"Key hook {(hook != IntPtr.Zero ? "on" : "OFF")}; in front: {(fg is null ? "not a phone window" : fg.AppId)}\n";
        foreach (var f in frames)
        {
            var st = PhoneKeymap.StateOf(f.AppId);
            var up = PhoneKeymap.Decide(VK_DOWN, false, false, st).Action;
            var space = PhoneKeymap.Decide(0x20, false, false, st).Action;
            text += $"  {f.AppId}: picture {(f.HasPicture ? "yes" : "NO")}, known {st.Known}, typing {st.Typing}, " +
                    $"player {st.Player}, video {st.Video} -> Down {up}, Space {space}\n";
        }
        return text;
    });

    public static void Register(AppFrame f)
    {
        PhoneKeymap.Describe ??= Describe;
        if (!frames.Contains(f))
            frames.Add(f);
        if (hook == IntPtr.Zero)
            hook = SetWindowsHookEx(WH_KEYBOARD_LL, proc, GetModuleHandle(null), 0);
    }

    public static void Unregister(AppFrame f)
    {
        frames.Remove(f);
        if (heldFrame == f)
            Stop();
        if (frames.Count == 0 && hook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(hook);
            hook = IntPtr.Zero;
            Stop();
            swallowUp.Clear();
        }
    }

    static AppFrame? Foreground()
    {
        if (TestForeground is { } t)
            return frames.Contains(t) ? t : null;
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero)
            return null;
        foreach (var f in frames)
            if (f.Handle == fg)
                return f;
        return null;
    }

    static void Stop()
    {
        held = 0;
        heldWhat = default;
        heldFrame = null;
        delay?.Stop();
        repeat?.Stop();
    }

    static IntPtr OnKey(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && Handle((int)wParam, Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam)))
            return (IntPtr)1;
        return CallNextHookEx(hook, code, wParam, lParam);
    }

    /// <summary>The hook's own handling of one key event, for checks that may not inject real keys.</summary>
    internal static bool Simulate(int vk, bool keyUp) =>
        Handle(keyUp ? WM_KEYUP : WM_KEYDOWN, new KBDLLHOOKSTRUCT { vkCode = (uint)vk, flags = keyUp ? LLKHF_UP : 0 });

    /// <summary>For checks that may not take the foreground from the person: stands in for the
    /// foreground window while set.</summary>
    internal static AppFrame? TestForeground { get; set; }

    internal static bool Hooked => hook != IntPtr.Zero;

    /// <summary>True: the key was ours (taken).</summary>
    static bool Handle(int msg, KBDLLHOOKSTRUCT k)
    {
        int vk = (int)k.vkCode;
        bool up = (k.flags & LLKHF_UP) != 0 || msg is WM_KEYUP or WM_SYSKEYUP;
        if (up)
        {
            if (held != 0 && vk == held)
            {
                Stop();                         // its press was ours
                return true;
            }
            return swallowUp.Remove(vk);
        }

        if (PhoneKeymap.Handles(vk))
        {
            if (held == vk)
                return true;                    // the system's own repeat: ours runs instead
            var f = Foreground();
            if (f is null || !f.HasPicture)
                return false;
            var d = PhoneKeymap.Decide(vk, Held(VK_CONTROL),
                Held(VK_SHIFT) || Held(VK_MENU) || Held(VK_LWIN) || Held(VK_RWIN), PhoneKeymap.StateOf(f.AppId));
            if (d.Action == PhoneKeyAction.Pass)
                return false;
            Stop();
            held = vk;
            heldWhat = d;
            heldFrame = f;
            Act(f);
            if (d.Repeats)
            {
                delay ??= NewTimer(PhoneKeymap.FirstRepeatMs, OnDelay);
                delay.Start();
            }
            return true;
        }

        if (vk == VK_F11 && !Held(VK_SHIFT) && !Held(VK_CONTROL) && !Held(VK_MENU))
        {
            if (swallowUp.Contains(vk))
                return true;                    // held: one toggle per press
            var f = Foreground();
            if (f is null)
                return false;
            swallowUp.Add(vk);
            Dispatcher.CurrentDispatcher.BeginInvoke(f.ToggleFullScreen);
            return true;
        }

        if (vk == VK_F4 && Held(VK_MENU) && !Held(VK_SHIFT) && !Held(VK_CONTROL))
        {
            if (swallowUp.Contains(vk))
                return true;
            var f = Foreground();
            if (f is null)
                return false;
            swallowUp.Add(vk);
            Dispatcher.CurrentDispatcher.BeginInvoke(f.CloseByUser);
            return true;
        }
        return false;
    }

    static void Act(AppFrame f)
    {
        switch (heldWhat.Action)
        {
            case PhoneKeyAction.Swipe:
                f.SwipeStep(held == VK_DOWN);
                break;
            case PhoneKeyAction.Wheel:
                f.ScrollStep(held == VK_UP);
                break;
            case PhoneKeyAction.Media when heldWhat.Media is { } key:
                f.MediaKey(key);
                break;
            case PhoneKeyAction.Tap:
                f.TapMiddle();
                break;
        }
    }

    static DispatcherTimer NewTimer(int ms, EventHandler tick)
    {
        var t = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(ms) };
        t.Tick += tick;
        return t;
    }

    static void OnDelay(object? sender, EventArgs e)
    {
        delay!.Stop();
        if (held == 0)
            return;
        repeat ??= NewTimer(PhoneKeymap.RepeatMs, OnRepeat);
        repeat.Interval = TimeSpan.FromMilliseconds(
            heldWhat.Action == PhoneKeyAction.Wheel ? PhoneKeymap.WheelRepeatMs : PhoneKeymap.RepeatMs);
        repeat.Start();
        OnRepeat(null, EventArgs.Empty);
    }

    static void OnRepeat(object? sender, EventArgs e)
    {
        var f = Foreground();
        if (held == 0 || f is null || f != heldFrame || !f.HasPicture)
        {
            Stop();
            return;
        }
        Act(f);
    }
}

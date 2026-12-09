// KiteOS kite-phone-keys.cpp on Windows: while one of our app frames is the foreground window, Up and Down
// with no Shift, Ctrl, Alt or Windows key held become one mouse-wheel step over the phone's picture (TikTok,
// Reels and Shorts go to the next or previous video, lists scroll): Android apps react to the wheel scrcpy
// sends, not to arrow keys. The key itself is taken, press and release. Held: a step again after 400 ms,
// then every 120 ms (the key no longer reaches scrcpy, so its own repeat does not run).
//
// The same hook gives the frame F11 (full screen and back, as kite-decor's F11) and Alt+F4 (close the
// frame, not only scrcpy): the keyboard focus is in scrcpy's window, another process's, so these keys
// would otherwise go to scrcpy.
//
// Battery: the hook is installed only while at least one frame is open; a few comparisons per key press;
// the repeat timer runs only while Up or Down is held in a frame.
using System.Runtime.InteropServices;
using System.Windows.Threading;
using static KitePhone.Win.Native;

namespace KitePhone.Win;

internal static class PhoneKeys
{
    const int FIRST_REPEAT_MS = 400;          // KiteOS FIRST_REPEAT_MS
    const int REPEAT_MS = 120;                // KiteOS REPEAT_MS
    const uint LLKHF_UP = 0x80;

    static readonly List<AppFrame> frames = [];
    static readonly LowLevelKeyboardProc proc = OnKey;   // kept alive while hooked
    static IntPtr hook;
    static int held;                           // VK_UP or VK_DOWN, taken and held
    static AppFrame? heldFrame;
    static readonly HashSet<int> swallowUp = [];   // other keys whose press we took (F11, F4)
    static DispatcherTimer? delay, repeat;

    public static void Register(AppFrame f)
    {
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

        if (vk is VK_UP or VK_DOWN)
        {
            if (held == vk)
                return true;                    // the system's own repeat: ours runs instead
            if (Held(VK_SHIFT) || Held(VK_CONTROL) || Held(VK_MENU) || Held(VK_LWIN) || Held(VK_RWIN))
                return false;
            var f = Foreground();
            if (f is null || !f.HasPicture)
                return false;
            Stop();
            held = vk;
            heldFrame = f;
            f.ScrollStep(vk == VK_UP);
            delay ??= NewTimer(FIRST_REPEAT_MS, OnDelay);
            delay.Start();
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
        repeat ??= NewTimer(REPEAT_MS, OnRepeat);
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
        f.ScrollStep(held == VK_UP);
    }
}

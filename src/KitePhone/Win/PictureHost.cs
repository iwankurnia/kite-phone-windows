// The picture area of an app frame: a child window of our own (black, in this process) that WPF lays out
// like any element, and scrcpy's SDL window taken into it with SetParent (spike 2026-12-09: scrcpy 5.0.1's
// SDL3 window keeps rendering as a child, and posted mouse messages reach the phone). Our own container
// in between means WPF never subclasses or destroys the other process's window, and the frame keeps
// working when scrcpy ends (its window simply goes).
using System.Runtime.InteropServices;
using System.Windows.Interop;
using static KitePhone.Win.Native;

namespace KitePhone.Win;

internal sealed class PictureHost : HwndHost
{
    const string ClassName = "KiteOS.Phone.Picture";
    static readonly WndProc proc = ContainerProc;      // kept alive for the class
    static bool registered;
    static readonly Dictionary<IntPtr, PictureHost> hosts = [];

    IntPtr container;
    IntPtr child;
    int lastW = -1, lastH = -1;

    /// <summary>The container's client size changed (physical pixels).</summary>
    public event Action<int, int>? PictureResized;
    /// <summary>The adopted window was destroyed (scrcpy ended).</summary>
    public event Action? ChildGone;

    public IntPtr Child => child != IntPtr.Zero && IsWindow(child) ? child : IntPtr.Zero;
    public IntPtr Container => container;

    protected override HandleRef BuildWindowCore(HandleRef parent)
    {
        if (!registered)
        {
            var wc = new WNDCLASSEX
            {
                cbSize = Marshal.SizeOf<WNDCLASSEX>(),
                lpfnWndProc = proc,
                hInstance = GetModuleHandle(null),
                hCursor = LoadCursor(IntPtr.Zero, new IntPtr(32512)),     // IDC_ARROW
                hbrBackground = GetStockObject(BLACK_BRUSH),
                lpszClassName = ClassName,
            };
            RegisterClassEx(ref wc);
            registered = true;
        }
        container = CreateWindowEx(0, ClassName, "", (int)(WS_CHILD | WS_VISIBLE | WS_CLIPCHILDREN | WS_CLIPSIBLINGS),
            0, 0, 1, 1, parent.Handle, IntPtr.Zero, GetModuleHandle(null), IntPtr.Zero);
        hosts[container] = this;
        return new HandleRef(this, container);
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        Release();
        hosts.Remove(hwnd.Handle);
        DestroyWindow(hwnd.Handle);
        container = IntPtr.Zero;
    }

    /// <summary>Takes the top-level window W (scrcpy's) in: a plain child, no caption or frame, no taskbar
    /// button of its own, filling the container.</summary>
    public bool Adopt(IntPtr w)
    {
        if (container == IntPtr.Zero || !IsWindow(w))
            return false;
        long style = (long)GetWindowLongPtr(w, GWL_STYLE);
        style &= ~(WS_POPUP | WS_CAPTION | WS_THICKFRAME | WS_SYSMENU | WS_MINIMIZEBOX | WS_MAXIMIZEBOX);
        style |= WS_CHILD | WS_CLIPSIBLINGS;
        long ex = (long)GetWindowLongPtr(w, GWL_EXSTYLE);
        ex &= ~(WS_EX_APPWINDOW | WS_EX_NOPARENTNOTIFY | WS_EX_WINDOWEDGE | WS_EX_CLIENTEDGE | WS_EX_DLGMODALFRAME |
                WS_EX_STATICEDGE);
        SetWindowLongPtr(w, GWL_STYLE, (IntPtr)style);
        SetWindowLongPtr(w, GWL_EXSTYLE, (IntPtr)ex);
        if (SetParent(w, container) == IntPtr.Zero && GetParent(w) != container)
            return false;
        child = w;
        GetClientRect(container, out var r);
        SetWindowPos(w, IntPtr.Zero, 0, 0, Math.Max(1, r.Width), Math.Max(1, r.Height),
            SWP_NOZORDER | SWP_FRAMECHANGED | SWP_SHOWWINDOW | SWP_NOACTIVATE);
        return true;
    }

    /// <summary>Gives the adopted window back as a hidden, off-screen top-level window before ours go (the
    /// agent ends scrcpy itself), so destroying our container never destroys it from here.</summary>
    public void Release()
    {
        var w = Child;
        child = IntPtr.Zero;
        if (w == IntPtr.Zero)
            return;
        ShowWindow(w, SW_HIDE);
        SetParent(w, IntPtr.Zero);
        long style = (long)GetWindowLongPtr(w, GWL_STYLE);
        style = (style & ~WS_CHILD) | WS_POPUP;
        SetWindowLongPtr(w, GWL_STYLE, (IntPtr)style);
        SetWindowPos(w, IntPtr.Zero, -32000, -32000, 0, 0,
            SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS);
    }

    /// <summary>Keyboard focus into the phone's picture (the input queues are attached by SetParent).</summary>
    public void FocusChild()
    {
        var w = Child;
        if (w != IntPtr.Zero)
            SetFocus(w);
    }

    void OnSize(int w, int h)
    {
        var c = Child;
        if (c != IntPtr.Zero)
        {
            // asynchronous: a busy scrcpy never holds up our window
            SetWindowPos(c, IntPtr.Zero, 0, 0, Math.Max(1, w), Math.Max(1, h),
                SWP_NOZORDER | SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS);
        }
        if (w > 0 && h > 0 && (w != lastW || h != lastH))
        {
            lastW = w;
            lastH = h;
            PictureResized?.Invoke(w, h);
        }
    }

    static IntPtr ContainerProc(IntPtr h, int msg, IntPtr w, IntPtr l)
    {
        hosts.TryGetValue(h, out var self);
        switch (msg)
        {
            case WM_SIZE when self is not null:
                self.OnSize(LoWord(l) & 0xFFFF, HiWord(l) & 0xFFFF);
                break;
            case WM_SETFOCUS when self is not null:
                self.FocusChild();
                return IntPtr.Zero;
            case WM_PARENTNOTIFY when self is not null:
                int what = LoWord(w);
                if (what == WM_DESTROY && l == self.child)
                {
                    self.child = IntPtr.Zero;
                    self.ChildGone?.Invoke();
                }
                else if (what is WM_LBUTTONDOWN or WM_RBUTTONDOWN or WM_MBUTTONDOWN)
                {
                    self.FocusChild();                  // a click on the picture: the keys go to the phone
                }
                break;
        }
        return DefWindowProc(h, msg, w, l);
    }
}

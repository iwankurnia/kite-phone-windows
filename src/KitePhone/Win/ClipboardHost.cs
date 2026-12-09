// This computer's clipboard for the phone's clipboard bridge (KiteOS extras.py: wl-paste --watch, which says
// when the clipboard changes, and wl-copy). Windows: a message-only window registered with
// AddClipboardFormatListener (WM_CLIPBOARDUPDATE, no polling); text only.
//
// Not sent to the phone (KiteOS: CLIPBOARD_STATE=sensitive, a password manager's copy; and what was
// copied before the phone connected): copies marked ExcludeClipboardContentFromMonitorProcessing, or
// CanIncludeInClipboardHistory = 0, or "Clipboard Viewer Ignore"; text this class set itself (recognised by
// the clipboard's sequence number); what is on the clipboard at Start(). The agent keeps KiteOS's echo
// suppression (clip_last) and 150 ms settle (CLIP_SETTLE_MS) on top.
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using static KitePhone.Win.Native;

namespace KitePhone.Win;

public sealed class ClipboardHost : IClipboardHost
{
    const int Tries = 10;                         // the clipboard held open by another program: try again
    const int TryMs = 25;

    HwndSource? window;
    uint ownSequence;
    readonly uint excludeFormat = RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
    readonly uint historyFormat = RegisterClipboardFormat("CanIncludeInClipboardHistory");
    readonly uint ignoreFormat = RegisterClipboardFormat("Clipboard Viewer Ignore");
    DispatcherTimer? retry;
    int retries;

    public event Action<string>? Copied;

    public void Start()
    {
        if (window is not null)
            return;
        window = new HwndSource(new HwndSourceParameters("KiteOS.Phone.Clipboard")
        {
            ParentWindow = HWND_MESSAGE,
            WindowStyle = 0,
            Width = 0,
            Height = 0,
        });
        window.AddHook(OnMessage);
        // only changes from now on are told: what is there already stays here
        AddClipboardFormatListener(window.Handle);
    }

    public void Stop()
    {
        retry?.Stop();
        if (window is null)
            return;
        RemoveClipboardFormatListener(window.Handle);
        window.RemoveHook(OnMessage);
        window.Dispose();
        window = null;
    }

    public void SetText(string text)
    {
        if (text is null)
            return;
        for (int i = 0; i < Tries; i++)
        {
            if (TrySet(text))
                return;
            Thread.Sleep(TryMs);
        }
        Trace.WriteLine("KiteOS Phone: the clipboard stayed busy; the phone's copy was not set here");
    }

    bool TrySet(string text)
    {
        if (!OpenClipboard(window?.Handle ?? IntPtr.Zero))
            return false;
        try
        {
            EmptyClipboard();
            var bytes = (text.Length + 1) * 2;
            var mem = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)bytes);
            if (mem == IntPtr.Zero)
                return true;
            var p = GlobalLock(mem);
            Marshal.Copy(text.ToCharArray(), 0, p, text.Length);
            Marshal.WriteInt16(p, text.Length * 2, 0);
            GlobalUnlock(mem);
            if (SetClipboardData(CF_UNICODETEXT, mem) == IntPtr.Zero)
                GlobalFree(mem);                  // not taken: still ours
        }
        finally
        {
            CloseClipboard();
        }
        ownSequence = GetClipboardSequenceNumber();
        return true;
    }

    IntPtr OnMessage(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == WM_CLIPBOARDUPDATE)
        {
            handled = true;
            retries = 0;
            Read();
        }
        return IntPtr.Zero;
    }

    void Read()
    {
        retry?.Stop();
        if (window is null)
            return;
        if (GetClipboardSequenceNumber() == ownSequence)
            return;                               // what we set ourselves
        var result = TryRead(out var text);
        if (result is null)
        {
            // held open by another program: a little later (not blocking the UI thread)
            if (++retries > Tries)
                return;
            retry ??= new DispatcherTimer(TimeSpan.FromMilliseconds(TryMs), DispatcherPriority.Background,
                (_, _) => Read(), Dispatcher.CurrentDispatcher);
            retry.Start();
            return;
        }
        if (result == true && !string.IsNullOrEmpty(text))
            Copied?.Invoke(text);
    }

    /// <summary>null: busy; false: nothing to send (no text, or marked private); true: TEXT.</summary>
    bool? TryRead(out string text)
    {
        text = "";
        if (!OpenClipboard(window!.Handle))
            return null;
        try
        {
            if ((excludeFormat != 0 && IsClipboardFormatAvailable(excludeFormat)) ||
                (ignoreFormat != 0 && IsClipboardFormatAvailable(ignoreFormat)))
                return false;
            if (historyFormat != 0 && IsClipboardFormatAvailable(historyFormat))
            {
                var hd = GetClipboardData(historyFormat);
                var hp = hd == IntPtr.Zero ? IntPtr.Zero : GlobalLock(hd);
                if (hp != IntPtr.Zero)
                {
                    try
                    {
                        if ((ulong)GlobalSize(hd) >= 4 && Marshal.ReadInt32(hp) == 0)
                            return false;
                    }
                    finally { GlobalUnlock(hd); }
                }
            }
            if (!IsClipboardFormatAvailable(CF_UNICODETEXT))
                return false;
            var data = GetClipboardData(CF_UNICODETEXT);
            if (data == IntPtr.Zero)
                return false;
            var p = GlobalLock(data);
            if (p == IntPtr.Zero)
                return false;
            try
            {
                int max = (int)Math.Min((ulong)GlobalSize(data) / 2, int.MaxValue);
                int len = 0;
                while (len < max && Marshal.ReadInt16(p, len * 2) != 0)
                    len++;
                text = Marshal.PtrToStringUni(p, len);
            }
            finally { GlobalUnlock(data); }
            return true;
        }
        finally
        {
            CloseClipboard();
        }
    }
}

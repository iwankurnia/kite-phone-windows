// The picture of a phone app's frame from our own stream (Stream/PhoneStream.cs), in place of scrcpy's adopted
// window: the macOS edition's PictureView + StreamFrame input on Windows.
//
// Picture: the video packets go into Windows' own decoder (Media Foundation through a MediaStreamSource and a
// MediaPlayer in real-time mode: H.264 and H.265 on the GPU) and are shown through Windows.UI.Composition on a child
// window of our own (a DesktopWindowTarget drawn above it), scaled by the GPU into the window, letterboxed.
// A new video size (the display followed the window, or rotated) gets a new player; the old picture stays until
// the new one shows.
//
// Video buffer (--video-buffer, the agent's choice from the link): each packet is handed to the decoder at
// (its time on the phone + the best offset seen + the buffer), so a bursty Wi-Fi link plays evenly.
//
// Input (scrcpy's defaults: input_manager.c, mouse_sdk.c, keyboard_sdk.c --raw-key-events):
//   left button   the mouse pointer (SC_POINTER_ID_MOUSE), down / move / up; hover moves when no button
//   right button  BACK_OR_SCREEN_ON (BackSent when let go)   middle button   HOME
//   X1 button     APP_SWITCH               X2 button       the notification panel
//   touch screen  real fingers, several at once (WM_POINTER)
//   wheel         INJECT_SCROLL_EVENT (a touchpad tuned: Stream/Scrolling.cs)
//   keys          INJECT_KEYCODE with the meta state, every key; mapped keys first (KeyFirst); Ctrl+Up/Down,
//                 F11 and Alt+F4 stay with PhoneKeys' hook as before
// The flex display follows the picture area: RESIZE_DISPLAY 200 ms after the resizing stops.
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Windows.Interop;
using System.Windows.Threading;
using KitePhone.Core;
using KitePhone.Stream;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Playback;
using Windows.UI.Composition;
using WinRT;
using static KitePhone.Win.Native;

namespace KitePhone.Win;

internal sealed class StreamPicture : HwndHost
{
    const string ClassName = "KiteOS.Phone.StreamPicture";
    const int ResizeDebounceMs = 200;
    /// <summary>Pointer ids of touch-screen fingers: 0x100 + Windows' pointer id (the key mapper's start at 0x1000).</summary>
    const ulong FingerBase = 0x100;

    static readonly WndProc proc = StaticProc;
    static bool registered;
    static readonly Dictionary<IntPtr, StreamPicture> pictures = [];
    static object? queueController;

    readonly IPhoneStream stream;
    readonly ScrollTuner scroll;
    readonly DispatcherTimer scrollTimer, resizeTimer;
    readonly Stopwatch clock = Stopwatch.StartNew();
    IntPtr hwnd;
    Compositor? compositor;
    object? target;
    ContainerVisual? root;
    Player? current, next;
    uint mouseButtons;
    (int W, int H) lastResize;
    bool closed;

    /// <summary>The first picture is on the screen.</summary>
    public event Action? FirstPicture;
    /// <summary>A key before it goes to the phone (vk, down, repeat): true = taken (the key mapper).</summary>
    public Func<int, bool, bool, bool>? KeyFirst;
    /// <summary>The picture lost the keyboard (the key mapper lets go of its fingers).</summary>
    public event Action? FocusLost;
    /// <summary>Back went to the phone (a right click let go, Back(), or Escape let go, which Android takes as Back
    /// when the app does not use it): the agent looks once, a moment later, whether the app is still shown.</summary>
    public event Action? BackSent;
    public bool HasPicture { get; private set; }
    public IPhoneStream Stream => stream;

    public StreamPicture(IPhoneStream stream)
    {
        this.stream = stream;
        scroll = new ScrollTuner(ScrollTuning.Load(Paths.Home));
        scrollTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(16) };
        scrollTimer.Tick += (_, _) => ScrollTick();
        resizeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ResizeDebounceMs) };
        resizeTimer.Tick += (_, _) => { resizeTimer.Stop(); SendResize(); };
        stream.SessionChanged += () => Dispatcher.BeginInvoke(NewSession);
        new Thread(Pump) { IsBackground = true, Name = "phone picture packets" }.Start();
    }

    // ---------------------------------------------------------------- the window and composition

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
        hwnd = CreateWindowEx(0, ClassName, "", (int)(WS_CHILD | WS_VISIBLE | WS_CLIPSIBLINGS), 0, 0, 1, 1,
            parent.Handle, IntPtr.Zero, GetModuleHandle(null), IntPtr.Zero);
        pictures[hwnd] = this;
        try
        {
            StartComposition();
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or InvalidCastException)
        {
            AgentLogWrite("composition: " + e.Message);
        }
        NewSession();
        return new HandleRef(this, hwnd);
    }

    protected override void DestroyWindowCore(HandleRef h)
    {
        Close();
        pictures.Remove(h.Handle);
        DestroyWindow(h.Handle);
        hwnd = IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)] struct DispatcherQueueOptions { public int dwSize, threadType, apartmentType; }
    [DllImport("CoreMessaging.dll")] static extern int CreateDispatcherQueueController(DispatcherQueueOptions o, out IntPtr controller);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int CreateDesktopWindowTargetFn(IntPtr self, IntPtr hwnd, int topmost, out IntPtr target);

    void StartComposition()
    {
        if (Windows.System.DispatcherQueue.GetForCurrentThread() is null)
        {
            // DQTYPE_THREAD_CURRENT, DQTAT_COM_STA: composition needs a dispatcher queue on the UI thread
            Marshal.ThrowExceptionForHR(CreateDispatcherQueueController(
                new DispatcherQueueOptions { dwSize = 12, threadType = 2, apartmentType = 2 }, out var c));
            queueController = c;
        }
        compositor = new Compositor();
        // ICompositorDesktopInterop::CreateDesktopWindowTarget(HWND, BOOL topmost, IDesktopWindowTarget**):
        // drawn above the window's own (black) background
        var unknown = ((IWinRTObject)compositor).NativeObject.ThisPtr;
        var iid = new Guid("29E691FA-4567-4DCA-B319-D0F207EB6807");
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(unknown, in iid, out var interop));
        try
        {
            var vtable = Marshal.ReadIntPtr(interop);
            var create = Marshal.GetDelegateForFunctionPointer<CreateDesktopWindowTargetFn>(
                Marshal.ReadIntPtr(vtable, 3 * IntPtr.Size));
            Marshal.ThrowExceptionForHR(create(interop, hwnd, 1, out var t));
            var dwt = MarshalInspectable<Windows.UI.Composition.Desktop.DesktopWindowTarget>.FromAbi(t);
            Marshal.Release(t);
            target = dwt;
            root = compositor.CreateContainerVisual();
            dwt.Root = root;
        }
        finally
        {
            Marshal.Release(interop);
        }
    }

    // ---------------------------------------------------------------- players

    /// <summary>One decoder and its visual, for one video session (one frame size).</summary>
    sealed class Player(StreamPicture owner, int session, int width, int height, string codec)
    {
        public readonly System.Collections.Concurrent.BlockingCollection<StreamPacket> Queue = new();
        public readonly int Session = session, Width = width, Height = height;
        public MediaPlayer? Media;
        public MediaStreamSource? Source;
        public SpriteVisual? Visual;
        public volatile bool Stopped;
        double offsetMs = double.PositiveInfinity;
        long firstDelivered = -1;

        public void Start()
        {
            var vep = codec == "h265" ? VideoEncodingProperties.CreateHevc() : VideoEncodingProperties.CreateH264();
            vep.Width = (uint)Width;
            vep.Height = (uint)Height;
            Source = new MediaStreamSource(new VideoStreamDescriptor(vep)) { BufferTime = TimeSpan.Zero, IsLive = true, CanSeek = false };
            Source.Starting += (_, e) => e.Request.SetActualStartPosition(TimeSpan.Zero);
            Source.SampleRequested += OnSampleRequested;
            Media = new MediaPlayer { RealTimePlayback = true, IsMuted = true, AutoPlay = true };
            Media.Source = MediaSource.CreateFromMediaStreamSource(Source);
            Media.MediaFailed += (_, e) =>
                owner.Post(() => owner.OnPlayerFailed(this, $"{e.Error} {e.ErrorMessage} {e.ExtendedErrorCode?.HResult:x8}"));
                if (owner.compositor is { } c)
            {
                // the surface is the video's own size, set once: the brush scales it into the window on the GPU.
                // Resizing the surface empties it (a green picture) until the phone sends another frame, and a
                // still app (WhatsApp) sends none (found on a real phone, 2026-12-11)
                Media.SetSurfaceSize(new Windows.Foundation.Size(Width, Height));
                var surface = Media.GetSurface(c);
                var brush = c.CreateSurfaceBrush(surface.CompositionSurface);
                brush.Stretch = CompositionStretch.Fill;
                Visual = c.CreateSpriteVisual();
                Visual.Brush = brush;
                Visual.Opacity = 0;
            }
            Media.PlaybackSession.PlaybackStateChanged += (s, _) =>
            {
                if (s.PlaybackState == MediaPlaybackState.Playing)
                    owner.Post(() => owner.OnPlaying(this));
            };
            Media.Play();
        }

        void OnSampleRequested(MediaStreamSource sender, MediaStreamSourceSampleRequestedEventArgs e)
        {
            // runs on the media pipeline's thread: waits for the next packet of this session
            StreamPacket p;
            while (true)
            {
                if (Stopped || owner.stream.Ended)
                {
                    e.Request.Sample = null;
                    return;
                }
                // only this session's packets come here (Route): never another player's key frame
                if (Queue.TryTake(out p, 500))
                    break;
            }
            Pace(p);
            var now = Stopwatch.GetTimestamp();
            if (firstDelivered < 0)
                firstDelivered = now;
            var sample = MediaStreamSample.CreateFromBuffer(p.Data.AsBuffer(),
                TimeSpan.FromTicks((now - firstDelivered) * TimeSpan.TicksPerSecond / Stopwatch.Frequency));
            sample.KeyFrame = p.KeyFrame;
            e.Request.Sample = sample;
        }

        /// <summary>The video buffer: hands a packet over at its time on the phone plus the smallest offset seen
        /// plus the buffer, so frames that came in a burst play at their own pace.</summary>
        void Pace(StreamPacket p)
        {
            var buffer = owner.stream.Request.VideoBufferMs;
            if (buffer <= 0)
                return;
            var arrivedMs = p.Arrived * 1000.0 / Stopwatch.Frequency;
            var ptsMs = p.Pts / 1000.0;
            offsetMs = Math.Min(offsetMs, arrivedMs - ptsMs);
            var due = ptsMs + offsetMs + buffer;
            var wait = due - Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;
            if (wait > 1)
                Thread.Sleep((int)Math.Min(wait, buffer));
        }

        public void Stop()
        {
            Stopped = true;
            try { Media?.Pause(); } catch (Exception) { }
            Media?.Dispose();
            Media = null;
            Visual?.Dispose();
            Visual = null;
        }
    }

    // ---- one reader hands every packet to the player of its session (a new size's first packet is its
    // configuration and key frame: if the old player took it, the new one could only show green until the phone's
    // next key frame, which a still app never sends; found on a real phone, 2026-12-11)
    readonly object route = new();
    readonly List<Player> routed = [];
    readonly List<StreamPacket> early = [];
    const int MostEarly = 300;

    void Pump()
    {
        while (!closed && !stream.Ended)
        {
            if (!stream.TryTake(out var p, 500))
                continue;
            lock (route)
            {
                if (routed.Find(x => x.Session == p.Session && !x.Stopped) is { } player)
                {
                    player.Queue.Add(p);
                    continue;
                }
                // its player is not made yet: held for it (older sessions' packets are of no more use)
                if (early.Count > 0 && early[^1].Session > p.Session)
                    continue;
                early.RemoveAll(x => x.Session < p.Session);
                if (early.Count >= MostEarly)
                    early.RemoveAt(0);
                early.Add(p);
            }
        }
    }

    void Register(Player player)
    {
        lock (route)
        {
            routed.RemoveAll(x => x.Stopped);
            routed.Add(player);
            foreach (var p in early)
                if (p.Session == player.Session)
                    player.Queue.Add(p);
            early.RemoveAll(x => x.Session <= player.Session);
        }
    }

    void Post(Action a)
    {
        if (!closed)
            Dispatcher.BeginInvoke(() => { if (!closed) a(); });
    }

    /// <summary>A new video session (or the first): a player for its size.</summary>
    void NewSession()
    {
        if (closed || stream.Session == 0 || stream.FrameWidth <= 0)
            return;
        if (next?.Session == stream.Session || current?.Session == stream.Session)
            return;
        next?.Stop();
        next = new Player(this, stream.Session, stream.FrameWidth, stream.FrameHeight, stream.Codec);
        Register(next);
        try
        {
            next.Start();
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or ArgumentException)
        {
            AgentLogWrite("player: " + e.Message);
            return;
        }
        if (next.Visual is { } v && root is not null)
            root.Children.InsertAtTop(v);
        Layout();
        // (a new session starts with its configuration and a key frame: nothing to ask for; asking would reset
        // the capture and start yet another session)
    }

    void OnPlaying(Player p)
    {
        if (p != next && p != current)
            return;
        if (p == next)
        {
            var old = current;
            current = next;
            next = null;
            if (current.Visual is { } v)
                v.Opacity = 1;
            old?.Stop();
        }
        Layout();
        if (!HasPicture)
        {
            HasPicture = true;
            FirstPicture?.Invoke();
        }
    }

    void OnPlayerFailed(Player p, string why)
    {
        AgentLogWrite($"player failed ({p.Width}x{p.Height}): {why}");
        if (p == current || p == next)
        {
            // once more from a key frame
            if (p == next) next = null; else current = null;
            p.Stop();
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                NewSession();
                stream.RequestKeyFrame();       // the new decoder needs a key frame of this session
            });
        }
    }

    /// <summary>The picture letterboxed in the window, scaled by the GPU (the decoder draws at the video's size).</summary>
    void Layout()
    {
        if (hwnd == IntPtr.Zero)
            return;
        GetClientRect(hwnd, out var r);
        foreach (var p in new[] { current, next })
        {
            if (p?.Visual is not { } v || p.Media is null)
                continue;
            var (x, y, w, h) = Fit(p.Width, p.Height, r.Width, r.Height);
            v.Offset = new System.Numerics.Vector3((float)x, (float)y, 0);
            v.Size = new System.Numerics.Vector2((float)w, (float)h);
        }
    }

    /// <summary>The frame scaled to fit the view, centred: (x, y, w, h).</summary>
    internal static (double X, double Y, double W, double H) Fit(int frameW, int frameH, int viewW, int viewH)
    {
        if (frameW <= 0 || frameH <= 0 || viewW <= 0 || viewH <= 0)
            return (0, 0, Math.Max(0, viewW), Math.Max(0, viewH));
        var k = Math.Min((double)viewW / frameW, (double)viewH / frameH);
        double w = frameW * k, h = frameH * k;
        return ((viewW - w) / 2, (viewH - h) / 2, w, h);
    }

    public void Close()
    {
        if (closed)
            return;
        closed = true;
        scrollTimer.Stop();
        resizeTimer.Stop();
        current?.Stop();
        next?.Stop();
        current = next = null;
    }

    // ---------------------------------------------------------------- the flex display

    void OnSize()
    {
        Layout();
        if (stream.Request.Flex)
        {
            resizeTimer.Stop();
            resizeTimer.Start();
        }
    }

    /// <summary>RESIZE_DISPLAY with the picture area in pixels (Windows: one pixel of the screen a pixel of the phone).</summary>
    void SendResize()
    {
        if (closed || hwnd == IntPtr.Zero || stream.Session == 0)
            return;
        GetClientRect(hwnd, out var r);
        if (ServerArgs.DisplayPixels(r.Width, r.Height, share: stream.Request.Share,
            phoneScreen: stream.Request.PhoneScreen) is not { } px || px == lastResize)
            return;
        lastResize = px;
        stream.Send(ControlMessage.Resize(px.W, px.H));
    }

    // ---------------------------------------------------------------- input

    /// <summary>A point of the window (client pixels) as a pixel of the frame; points outside the picture map
    /// outside the frame (the server ignores them), as scrcpy does.</summary>
    ControlMessage.Position? Position(int x, int y)
    {
        int fw = stream.FrameWidth, fh = stream.FrameHeight;
        if (fw <= 0 || fh <= 0 || hwnd == IntPtr.Zero)
            return null;
        GetClientRect(hwnd, out var r);
        var (ox, oy, w, h) = Fit(fw, fh, r.Width, r.Height);
        if (w <= 0 || h <= 0)
            return null;
        return new ControlMessage.Position((int)Math.Floor((x - ox) * fw / w), (int)Math.Floor((y - oy) * fh / h), fw, fh);
    }

    /// <summary>A fraction of the frame (0…1) as its position now (the key mapper).</summary>
    public ControlMessage.Position? FractionPosition(double fx, double fy)
    {
        int fw = stream.FrameWidth, fh = stream.FrameHeight;
        if (fw <= 0 || fh <= 0)
            return null;
        int x = Math.Min((int)Math.Floor(Math.Clamp(fx, 0, 1) * fw), fw - 1);
        int y = Math.Min((int)Math.Floor(Math.Clamp(fy, 0, 1) * fh), fh - 1);
        return new ControlMessage.Position(x, y, fw, fh);
    }

    /// <summary>Where the phone's picture is on the screen (physical pixels, letterboxed), or null.</summary>
    public System.Windows.Rect? PictureScreenRect()
    {
        if (hwnd == IntPtr.Zero || stream.FrameWidth <= 0)
            return null;
        GetClientRect(hwnd, out var r);
        var (x, y, w, h) = Fit(stream.FrameWidth, stream.FrameHeight, r.Width, r.Height);
        var origin = new POINT { X = 0, Y = 0 };
        ClientToScreen(hwnd, ref origin);
        return new System.Windows.Rect(origin.X + x, origin.Y + y, w, h);
    }

    /// <summary>The picture's width / height (a joystick keeps its circle round).</summary>
    public double Aspect => stream.FrameHeight > 0 ? (double)stream.FrameWidth / stream.FrameHeight : 1;

    public void FocusPicture()
    {
        if (hwnd != IntPtr.Zero)
            SetFocus(hwnd);
    }

    /// <summary>Ctrl+Up / Ctrl+Down: one wheel notch over the picture's middle (true = up).</summary>
    public void ScrollStep(bool up)
    {
        if (hwnd == IntPtr.Zero)
            return;
        GetClientRect(hwnd, out var r);
        if (Position(r.Width / 2, r.Height / 2) is { } p)
            stream.Send(ControlMessage.Scroll(p, 0, up ? 1 : -1, 0));
    }

    public void Back()
    {
        stream.Send(ControlMessage.BackOrScreenOnMsg(KeyAction.Down));
        stream.Send(ControlMessage.BackOrScreenOnMsg(KeyAction.Up));
        BackSent?.Invoke();
    }

    void Mouse(MotionAction action, int x, int y, uint actionButton)
    {
        if (Position(x, y) is not { } p)
            return;
        stream.Send(ControlMessage.Touch(action, ControlMessage.PointerMouse, p, action == MotionAction.Up ? 0 : 1,
            actionButton, mouseButtons));
    }

    void Key(KeyAction action, uint keycode, uint meta = 0, uint repeat = 0) =>
        stream.Send(ControlMessage.Keycode(action, keycode, repeat, meta));

    void Wheel(double dh, double dv, IntPtr lParam)
    {
        var pt = new POINT { X = LoWord(lParam), Y = HiWord(lParam) };
        ScreenToClient(hwnd, ref pt);
        lastWheelAt = (pt.X, pt.Y);
        var (h, v) = scroll.Input(dh, dv, clock.Elapsed.TotalMilliseconds);
        SendScroll(h, v);
        if (scroll.NeedsTicks && !scrollTimer.IsEnabled)
            scrollTimer.Start();
    }

    (int X, int Y) lastWheelAt;

    void ScrollTick()
    {
        var (h, v) = scroll.Tick(clock.Elapsed.TotalMilliseconds);
        SendScroll(h, v);
        if (!scroll.NeedsTicks)
            scrollTimer.Stop();
    }

    void SendScroll(float h, float v)
    {
        if ((h == 0 && v == 0) || Position(lastWheelAt.X, lastWheelAt.Y) is not { } p)
            return;
        stream.Send(ControlMessage.Scroll(p, h, v, mouseButtons));
    }

    static KeyCodes.Modifiers Modifiers() => new(
        Down(KeyCodes.VK_LSHIFT), Down(KeyCodes.VK_RSHIFT), Down(KeyCodes.VK_LCONTROL), Down(KeyCodes.VK_RCONTROL),
        Down(KeyCodes.VK_LMENU), Down(KeyCodes.VK_RMENU), (GetKeyState(KeyCodes.VK_CAPITAL) & 1) != 0,
        (GetKeyState(KeyCodes.VK_NUMLOCK) & 1) != 0);

    static bool Down(int vk) => GetKeyState(vk) < 0;

    /// <summary>A key message: true when it was handled here (not passed on to DefWindowProc).</summary>
    bool OnKey(int msg, IntPtr w, IntPtr l)
    {
        int vk = (int)w;
        bool up = msg is WM_KEYUP or WM_SYSKEYUP;
        long lp = l.ToInt64();
        bool extended = (lp & (1 << 24)) != 0;
        int scan = (int)((lp >> 16) & 0xFF);
        bool repeat = !up && (lp & (1 << 30)) != 0;
        scroll.StopGlide();
        // Alt+Space (the window menu) and Alt+F4 are Windows'
        if (msg == WM_SYSKEYDOWN && vk is KeyCodes.VK_SPACE or 0x73)
            return false;
        if (vk is KeyCodes.VK_LWIN or KeyCodes.VK_RWIN)
            return false;
        if (KeyFirst is { } first && first(vk, !up, repeat))
            return true;
        if (KeyCodes.Android(vk, extended, scan) is not { } key)
            return msg is WM_SYSKEYDOWN or WM_SYSKEYUP;
        var meta = KeyCodes.MetaState(Modifiers(), KeyCodes.IsKeypad(vk, extended));
        Key(up ? KeyAction.Up : KeyAction.Down, key, meta, repeat ? (uint)Math.Max(1, lp & 0xFFFF) : 0);
        if (up && vk == KeyCodes.VK_ESCAPE)
            BackSent?.Invoke();
        return true;
    }

    // ---- touch screens (WM_POINTER*)

    const int WM_POINTERUPDATE = 0x0245, WM_POINTERDOWN = 0x0246, WM_POINTERUP = 0x0247,
        WM_POINTERCAPTURECHANGED = 0x024C;
    const int PT_TOUCH = 2, PT_PEN = 3;

    [DllImport("user32.dll")] static extern bool GetPointerType(uint id, out int type);
    readonly HashSet<uint> fingers = [];

    bool OnPointer(int msg, IntPtr w, IntPtr l)
    {
        uint id = (uint)(w.ToInt64() & 0xFFFF);
        if (!GetPointerType(id, out var type) || type is not (PT_TOUCH or PT_PEN))
            return false;
        var pt = new POINT { X = LoWord(l), Y = HiWord(l) };
        ScreenToClient(hwnd, ref pt);
        if (Position(pt.X, pt.Y) is not { } p)
            return true;
        MotionAction action;
        switch (msg)
        {
            case WM_POINTERDOWN:
                fingers.Add(id);
                SetFocus(hwnd);
                scroll.StopGlide();
                action = MotionAction.Down;
                break;
            case WM_POINTERUPDATE:
                if (!fingers.Contains(id))
                    return true;            // hovering pen: nothing
                action = MotionAction.Move;
                break;
            default:
                if (!fingers.Remove(id))
                    return true;
                action = MotionAction.Up;
                break;
        }
        stream.Send(ControlMessage.Touch(action, FingerBase + id, p, action == MotionAction.Up ? 0 : 1, 0, 0));
        return true;
    }

    /// <summary>Mouse messages Windows made from a touch or pen (they are sent as fingers already).</summary>
    [DllImport("user32.dll")] static extern IntPtr GetMessageExtraInfo();
    static bool FromTouch() => ((long)GetMessageExtraInfo() & 0xFFFFFF00) == 0xFF515700;

    [DllImport("user32.dll")] static extern short GetKeyState(int vk);
    [DllImport("user32.dll")] static extern IntPtr SetCapture(IntPtr h);
    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern bool ValidateRect(IntPtr h, IntPtr r);

    const int WM_PAINT = 0x000F, WM_ERASEBKGND = 0x0014, WM_KILLFOCUS = 0x0008, WM_GETDLGCODE = 0x0087,
        WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_CHAR = 0x0102, WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105,
        WM_SYSCHAR = 0x0106, WM_MOUSEMOVE = 0x0200, WM_LBUTTONDOWN = 0x0201, WM_LBUTTONUP = 0x0202,
        WM_LBUTTONDBLCLK = 0x0203, WM_RBUTTONDOWN = 0x0204, WM_RBUTTONUP = 0x0205, WM_RBUTTONDBLCLK = 0x0206,
        WM_MBUTTONDOWN = 0x0207, WM_MBUTTONUP = 0x0208, WM_MOUSEWHEEL = 0x020A, WM_XBUTTONDOWN = 0x020B,
        WM_XBUTTONUP = 0x020C, WM_MOUSEHWHEEL = 0x020E, WM_CAPTURECHANGED = 0x0215, WM_MOUSEACTIVATE = 0x0021;
    const int DLGC_WANTALLKEYS = 0x0004, DLGC_WANTARROWS = 0x0001, DLGC_WANTTAB = 0x0002, DLGC_WANTCHARS = 0x0080;

    static IntPtr StaticProc(IntPtr h, int msg, IntPtr w, IntPtr l)
    {
        if (pictures.TryGetValue(h, out var self) && self.OnMessage(h, msg, w, l) is { } r)
            return r;
        return DefWindowProc(h, msg, w, l);
    }

    IntPtr? OnMessage(IntPtr h, int msg, IntPtr w, IntPtr l)
    {
        int x = LoWord(l), y = HiWord(l);
        switch (msg)
        {
            case WM_ERASEBKGND:
                return (IntPtr)1;
            case WM_SIZE:
                OnSize();
                return IntPtr.Zero;
            case WM_GETDLGCODE:
                return (IntPtr)(DLGC_WANTALLKEYS | DLGC_WANTARROWS | DLGC_WANTTAB | DLGC_WANTCHARS);
            case WM_KILLFOCUS:
                FocusLost?.Invoke();
                return null;
            case WM_KEYDOWN or WM_KEYUP or WM_SYSKEYDOWN or WM_SYSKEYUP:
                return OnKey(msg, w, l) ? IntPtr.Zero : null;
            case WM_CHAR:
                return IntPtr.Zero;                     // the phone makes the characters
            case WM_SYSCHAR:
                return (int)w == ' ' ? null : IntPtr.Zero;   // no beep for Alt+letter
            case WM_POINTERDOWN or WM_POINTERUPDATE or WM_POINTERUP:
                return OnPointer(msg, w, l) ? IntPtr.Zero : null;
            case WM_POINTERCAPTURECHANGED:
                foreach (var id in fingers.ToList())
                    if (Position(0, 0) is { } p0)
                        stream.Send(ControlMessage.Touch(MotionAction.Up, FingerBase + id, p0, 0, 0, 0));
                fingers.Clear();
                return null;
            case WM_LBUTTONDOWN or WM_LBUTTONDBLCLK:
                if (FromTouch()) return IntPtr.Zero;
                SetFocus(h);
                SetCapture(h);
                scroll.StopGlide();
                mouseButtons |= ControlMessage.ButtonPrimary;
                Mouse(MotionAction.Down, x, y, ControlMessage.ButtonPrimary);
                return IntPtr.Zero;
            case WM_LBUTTONUP:
                if (FromTouch()) return IntPtr.Zero;
                if ((mouseButtons & ControlMessage.ButtonPrimary) != 0)
                {
                    mouseButtons &= ~ControlMessage.ButtonPrimary;
                    Mouse(MotionAction.Up, x, y, ControlMessage.ButtonPrimary);
                }
                ReleaseCapture();
                return IntPtr.Zero;
            case WM_CAPTURECHANGED:
                if ((mouseButtons & ControlMessage.ButtonPrimary) != 0 && l != h)
                {
                    // the press was taken away (a window came up): let go where the pointer was
                    mouseButtons &= ~ControlMessage.ButtonPrimary;
                    GetCursorPos(out var c);
                    ScreenToClient(h, ref c);
                    Mouse(MotionAction.Up, c.X, c.Y, ControlMessage.ButtonPrimary);
                }
                return null;
            case WM_MOUSEMOVE:
                if (FromTouch()) return IntPtr.Zero;
                if ((mouseButtons & ControlMessage.ButtonPrimary) != 0)
                    Mouse(MotionAction.Move, x, y, 0);
                else
                    Mouse(MotionAction.HoverMove, x, y, 0);
                return IntPtr.Zero;
            case WM_RBUTTONDOWN or WM_RBUTTONDBLCLK:
                if (FromTouch()) return IntPtr.Zero;
                SetFocus(h);
                stream.Send(ControlMessage.BackOrScreenOnMsg(KeyAction.Down));
                return IntPtr.Zero;
            case WM_RBUTTONUP:
                if (FromTouch()) return IntPtr.Zero;
                stream.Send(ControlMessage.BackOrScreenOnMsg(KeyAction.Up));
                BackSent?.Invoke();
                return IntPtr.Zero;
            case WM_MBUTTONDOWN:
                SetFocus(h);
                Key(KeyAction.Down, AndroidKey.Home);
                return IntPtr.Zero;
            case WM_MBUTTONUP:
                Key(KeyAction.Up, AndroidKey.Home);
                return IntPtr.Zero;
            case WM_XBUTTONDOWN or WM_XBUTTONUP:
            {
                bool down = msg == WM_XBUTTONDOWN;
                if (HiWord(w) == 1)
                    Key(down ? KeyAction.Down : KeyAction.Up, AndroidKey.AppSwitch);
                else if (down)
                    stream.Send(ControlMessage.ExpandNotifications());
                return (IntPtr)1;
            }
            case WM_MOUSEWHEEL:
                Wheel(0, (short)HiWord(w), l);
                return IntPtr.Zero;
            case WM_MOUSEHWHEEL:
                Wheel((short)HiWord(w), 0, l);
                return IntPtr.Zero;
        }
        return null;
    }

    static void AgentLogWrite(string text) => KitePhone.Agent.AgentLog.Write(text);
}

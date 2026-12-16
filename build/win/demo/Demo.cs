// Demo and checks for the Windows integration (build/win). WinDemo.exe <folder>: every <n>.cmd file dropped
// into the folder is one command, run in name order on the UI thread; results go to <folder>\log.txt.
//
//   stream W H [PKG]   an AppFrame with our own stream (no scrcpy.exe): GPU picture, our input (adb port: KITE_DEMO_ADB_PORT,
//                      5037; phone: KITE_DEMO_SERIAL, emulator-5554; frame rate: KITE_DEMO_FPS, 60)
//   frame W H          an AppFrame for Settings (W x H physical px), scrcpy started as the agent will, adopted
//   click X Y          left click posted to scrcpy's window (its client coordinates)
//   button NAME        a title-bar button through UI Automation: back | fit | full | min | max | close
//   scroll up|down     Up / Down through the keyboard hook's own handler (no real keys are injected)
//   hold down MS       Down held for MS ms through the hook handler (key repeat)
//   type TEXT          WM_CHAR per character to scrcpy's window
//   resize W H         the frame's outer size (physical px)
//   full               full screen / back (as F11)
//   capture FILE       PrintWindow of the frame into a PNG
//   info               sizes, focus, styles
//   close              WM_CLOSE to the frame (as the taskbar's Close)
//   tray / flyout / capflyout FILE / tip / fire
//   links-set / links-list / links-remove
//   toast / toast-history / toast-remove
//   power / autostart / clip
//   wifi ADDRESS       this computer's own Wi-Fi link to ADDRESS (HostWifi)
//   quit
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using KitePhone.Core;
using KitePhone.Win;
using Windows.UI.Notifications;

namespace KitePhone.Demo;

public static class Demo
{
    static string dir = "";
    static string log = "";
    static readonly AppFrames frames = new();
    static AppFrame? frame;
    static Process? scrcpy;
    static FakeAgent agent = new();
    static Tray? tray;
    static readonly ShellLinks links = new();
    static Notifier? notifier;
    static ClipboardHost? clip;
    static string iconPng = "";
    static readonly object logLock = new();

    static string Scrcpy => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
        @"..\..\..\..\..\..\..\tools\scrcpy\scrcpy-win64-v5.0.1\scrcpy.exe"));

    [STAThread]
    public static void Main(string[] args)
    {
        dir = args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "windemo");
        Directory.CreateDirectory(dir);
        log = Path.Combine(dir, "log.txt");
        KitePhone.Agent.AgentLog.File = Path.Combine(dir, "agent.log");
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.ThemeMode = ThemeMode.System;
        app.DispatcherUnhandledException += (_, e) =>
        {
            Log("UNHANDLED " + e.Exception);
            e.Handled = true;
        };
        agent.Log = s => Log("agent: " + s);
        // a test icon for the app: a gear on a tile
        iconPng = Path.Combine(dir, "settings.png");
        File.WriteAllBytes(iconPng, Images.Png(Images.Glyph("\uE713", 128, Colors.White, Color.FromRgb(0x5B, 0x5F, 0x66))));
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        t.Tick += (_, _) => Poll();
        t.Start();
        Log($"started pid {Environment.ProcessId}, home {Paths.Home}");
        app.Run();
    }

    static void Log(string s)
    {
        var line = $"{DateTime.Now:HH:mm:ss.fff} {s}";
        lock (logLock)
        {
            for (int i = 0; i < 20; i++)
            {
                try
                {
                    using var f = new FileStream(log, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                    var b = Encoding.UTF8.GetBytes(line + Environment.NewLine);
                    f.Write(b, 0, b.Length);
                    return;
                }
                catch (IOException) { Thread.Sleep(10); }
            }
        }
    }

    static void Poll()
    {
        foreach (var f in Directory.GetFiles(dir, "*.cmd").OrderBy(x => x))
        {
            string cmd;
            try { cmd = File.ReadAllText(f).Trim(); File.Delete(f); }
            catch (IOException) { continue; }
            Log("> " + cmd);
            try { Run(cmd); }
            catch (Exception e) { Log("ERROR " + e); }
        }
    }

    static void Run(string cmd)
    {
        var a = cmd.Split(' ', 2);
        string rest = a.Length > 1 ? a[1] : "";
        var n = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        switch (a[0])
        {
            case "stream": OpenStream(int.Parse(n[0]), int.Parse(n[1]), n.Length > 2 ? n[2] : "com.android.settings"); break;
            case "frame": OpenFrame(int.Parse(n[0]), int.Parse(n[1]), n.Skip(2).ToArray()); break;
            case "click": Click(int.Parse(n[0]), int.Parse(n[1])); break;
            case "wheels":
            {
                // wheels COUNT DELTA EVERY_MS [h]: WM_MOUSEWHEEL (or HWHEEL) over the picture's middle, a touchpad's run
                int count = int.Parse(n[0]), delta = int.Parse(n[1]), every = int.Parse(n[2]);
                int msg = n.Length > 3 && n[3] == "h" ? 0x020E : Native.WM_MOUSEWHEEL;
                var w = frame!.Picture;
                Native.GetClientRect(w, out var r);
                var pt = new Native.POINT { X = r.Width / 2, Y = r.Height / 2 };
                Native.ClientToScreen(w, ref pt);
                int sent = 0;
                var t = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(every) };
                t.Tick += (_, _) =>
                {
                    Native.PostMessage(w, msg, (IntPtr)(int)((uint)(ushort)(short)delta << 16), Native.MakeLParam(pt.X, pt.Y));
                    if (++sent >= count) t.Stop();
                };
                t.Start();
                break;
            }
            case "button": frame?.InvokeButton(rest); break;
            case "scroll":
                PhoneKeys.TestForeground = frame;
                int vk = rest == "up" ? Native.VK_UP : Native.VK_DOWN;
                Log($"hook took down={PhoneKeys.Simulate(vk, false)} up={PhoneKeys.Simulate(vk, true)}");
                PhoneKeys.TestForeground = null;
                break;
            case "hold":
                PhoneKeys.TestForeground = frame;
                Log($"hold took={PhoneKeys.Simulate(Native.VK_DOWN, false)}");
                var release = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(int.Parse(n[1])) };
                release.Tick += (_, _) =>
                {
                    release.Stop();
                    Log($"release took={PhoneKeys.Simulate(Native.VK_DOWN, true)}");
                    PhoneKeys.TestForeground = null;
                };
                release.Start();
                break;
            case "type":
                foreach (var c in rest)
                    Native.PostMessage(frame!.Picture, Native.WM_CHAR, c, (IntPtr)1);
                break;
            case "post":
                // post MSG WPARAM LPARAM (hex or decimal) to scrcpy's window
                Native.PostMessage(frame!.Picture, Convert.ToInt32(n[0], 16), (IntPtr)Convert.ToInt64(n[1], 16), (IntPtr)Convert.ToInt64(n[2], 16));
                break;
            case "key":
                // key VK [SCANCODE]: WM_KEYDOWN + WM_KEYUP posted (no TranslateMessage text)
                int kv = Convert.ToInt32(n[0], 16);
                int sc = n.Length > 1 ? Convert.ToInt32(n[1], 16) : 0;
                Native.PostMessage(frame!.Picture, Native.WM_KEYDOWN, kv, (IntPtr)(1 | (sc << 16)));
                Native.PostMessage(frame!.Picture, Native.WM_KEYUP, kv, unchecked((IntPtr)(int)(0xC0000001 | (uint)(sc << 16))));
                break;
            case "resize":
                Native.SetWindowPos(frame!.Handle, IntPtr.Zero, 0, 0, int.Parse(n[0]), int.Parse(n[1]),
                    Native.SWP_NOMOVE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
                break;
            case "full": frame?.ToggleFullScreen(); break;
            case "restore": frame?.Activate(); break;
            case "editkeys": frame?.Keys?.OpenEditor(); break;
            case "togglekeys": frame?.Keys?.Toggle(); break;
            case "screen":
            {
                // screen FILE: the screen under the frame (the frame and any window over it, such as the key editor)
                Native.GetWindowRect(frame!.Handle, out var wr);
                using var bmp = new System.Drawing.Bitmap(wr.Width, wr.Height);
                using (var g = System.Drawing.Graphics.FromImage(bmp))
                    g.CopyFromScreen(wr.Left, wr.Top, 0, 0, bmp.Size);
                bmp.Save(rest);
                Log("screen " + rest);
                break;
            }
            case "capture": Capture(frame!.Handle, rest); break;
            case "wpfcap": WpfCapture(frame!.Window, rest); break;
            case "piccap": Capture(frame!.Picture, rest); break;
            case "info": Info(); break;
            case "close": Native.PostMessage(frame!.Handle, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero); break;
            case "frameclose": frame?.Close(); break;
            case "tray":
                tray ??= new Tray(agent, () => Log("openPhone"));
                tray.Show();
                break;
            case "flyout": tray?.ToggleFlyout(); break;
            case "capflyout":
                if (tray?.Flyout is { } fl)
                    WpfCapture(fl, rest);
                break;
            case "tip":
                var st = agent.State;
                Log("tooltip: " + PhoneWords.TooltipLine(st.ActivePhone!.Name, true, true, agent.GetPhoneStatus("demo1")));
                Log("link words: " + PhoneWords.LinkWords(agent.Status.Link));
                break;
            case "fire": agent.Fire(); break;
            case "media-key": agent.MediaKey("demo1", "play-pause"); break;
            case "trayhide": tray?.Hide(); break;
            case "links-set":
                links.SetLaunchers("demo1", "Pixel 8", [
                    new AppEntry { Package = "com.android.settings", Label = "Settings", Icon = iconPng },
                    new AppEntry { Package = "com.android.chrome", Label = "Chrome", Icon = "" },
                    new AppEntry { Package = "bad pkg", Label = "Bad" },
                    new AppEntry { Package = "com.example.slash", Label = "A/B: test?" },
                ]);
                ListLinks();
                break;
            case "links-renamed":
                links.SetLaunchers("demo1", "Pixel 8 Pro", [new AppEntry { Package = "com.android.settings", Label = "Settings", Icon = iconPng }]);
                ListLinks();
                break;
            case "links-list": ListLinks(); break;
            case "links-remove":
                links.RemoveLaunchers("demo1");
                ListLinks();
                links.RemoveAll();
                Log("start folder exists after RemoveAll: " + Directory.Exists(Paths.StartMenuDir));
                break;
            case "toast":
                notifier ??= new Notifier(links);
                notifier.Activated += k => Log("toast Activated " + k);
                notifier.ButtonPressed += (k, i) => Log($"toast ButtonPressed {k} {i}");
                notifier.Dismissed += k => Log("toast Dismissed " + k);
                Log("toasts enabled: " + notifier.Enabled);
                notifier.ShowPhoneNotification("0|com.android.settings|1|null|10000", "demo1", "com.android.settings",
                    "Settings", "KiteOS Phone test", "A test toast with one button (it will be removed).", iconPng, "",
                    [(0, "Mark as read")]);
                break;
            case "toast-history":
                var h = ToastNotificationManager.History.GetHistory(Paths.AppId);
                Log($"history: {h.Count} " + string.Join(", ", h.Select(x => $"{x.Tag}/{x.Group}: {x.Content.GetXml()}")));
                break;
            case "toast-remove":
                notifier?.RemovePhoneNotification("0|com.android.settings|1|null|10000");
                break;
            case "agent-toast":
                notifier ??= new Notifier(links);
                notifier.Notify("Pixel 8 is not connected. Unlock it and check that it is on the same Wi-Fi, or plug it in.");
                break;
            case "toast-clear":
                ToastNotificationManager.History.Clear(Paths.AppId);
                break;
            case "power":
                var p = new PowerInfo();
                Log("power mode: " + p.Mode);
                p.Dispose();
                break;
            case "wifi": Log($"own Wi-Fi to {rest}: {KitePhone.Agent.HostWifi.Read(rest)?.ToString() ?? "none (a cable)"}"); break;
            case "autostart":
                var au = new Autostart();
                Log($"autostart before {au.IsOn}");
                au.Set(true);
                Log($"after Set(true) {au.IsOn}");
                au.Set(false);
                Log($"after Set(false) {au.IsOn}");
                break;
            case "clip":
                clip ??= new ClipboardHost();
                clip.Copied += s => Log("clipboard copied: " + s.Length + " chars");
                clip.Start();
                Log("clipboard listener on");
                break;
            case "clipstop": clip?.Stop(); break;
            case "toast-setting":
                Log("setting: " + Windows.UI.Notifications.ToastNotificationManager.CreateToastNotifier(Paths.AppId).Setting);
                break;
            case "loadtest":
                Log($"exists {File.Exists(iconPng)} load {Images.Load(iconPng)?.PixelWidth}");
                try
                {
                    var img = new System.Windows.Media.Imaging.BitmapImage();
                    img.BeginInit();
                    img.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                    img.StreamSource = new MemoryStream(File.ReadAllBytes(iconPng));
                    img.EndInit();
                    Log("direct ok " + img.PixelWidth);
                }
                catch (Exception e) { Log("direct failed " + e); }
                break;
            case "quit": Quit(); break;
            default: Log("unknown command"); break;
        }
    }

    static KitePhone.Stream.PhoneStream? stream;

    static string Tool(string rel) => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, @"..\..\..\..\..\..\..\tools\scrcpy\scrcpy-win64-v5.0.1", rel));

    static void OpenStream(int w, int h, string pkg)
    {
        var (_, _, scale) = frames.Screen();
        var exe = Environment.ProcessPath!;
        frame = (AppFrame)frames.Open(new AppFrameRequest(Paths.AppIdFor("demo1", pkg), pkg, iconPng, w, h, ShowFit: true,
            FitIsPhone: false, $"\"{exe}\" launch demo1 {pkg}", AtSide: true));
        frame.BackPressed += () => Log("event BackPressed");
        frame.ScrollKey += up => Log($"event ScrollKey up={up}");
        frame.ClosedByUser += () => { Log("event ClosedByUser"); stream?.Stop(); };
        int dpi = (int)Math.Round(160 * scale);
        var port = Environment.GetEnvironmentVariable("KITE_DEMO_ADB_PORT") is { Length: > 0 } p ? p : "5037";
        var req = new KitePhone.Stream.StreamRequest
        {
            Serial = Environment.GetEnvironmentVariable("KITE_DEMO_SERIAL") ?? "emulator-5554",
            NewDisplay = $"{w}x{h}/{dpi}", Flex = true, StartApp = pkg,
            MaxFps = int.TryParse(Environment.GetEnvironmentVariable("KITE_DEMO_FPS"), out var fps) ? fps : 60,
            SystemDecorations = false, ImePolicy = "hide",
            Codec = Environment.GetEnvironmentVariable("KITE_DEMO_CODEC") ?? "h264", VideoBufferMs = int.TryParse(Environment.GetEnvironmentVariable("KITE_DEMO_BUFFER"), out var b) ? b : 0,
        };
        if (Environment.GetEnvironmentVariable("KITE_DEMO_FULL_PIXELS") != "1")
            req = KitePhone.Stream.ServerArgs.Shared(req);
        var t0 = DateTime.UtcNow;
        stream = new KitePhone.Stream.PhoneStream(new KitePhone.Stream.StreamSpec(Tool("adb.exe"),
            new Dictionary<string, string?> { ["ANDROID_ADB_SERVER_PORT"] = port }, Tool("scrcpy-server"), req),
            line => Log($"stream +{(DateTime.UtcNow - t0).TotalMilliseconds:0}ms: {line}"),
            code => Log($"stream ended {code}"));
        frame.Attach(stream);
        frame.Own!.FirstPicture += () => Log($"first picture +{(DateTime.UtcNow - t0).TotalMilliseconds:0}ms");
        var hevc = new Windows.Media.Core.CodecQuery().FindAllAsync(Windows.Media.Core.CodecKind.Video,
            Windows.Media.Core.CodecCategory.Decoder, Windows.Media.Core.CodecSubtypes.VideoFormatHevc).AsTask().GetAwaiter().GetResult();
        Log($"stream started ({req.Codec}; HEVC decoders on this PC: {hevc.Count})");
    }

    static void OpenFrame(int w, int h, string[] keyboard)
    {
        var (sw, sh, scale) = frames.Screen();
        Log($"Screen() = {sw}x{sh} scale {scale}");
        var exe = Environment.ProcessPath!;
        frame = (AppFrame)frames.Open(new AppFrameRequest(Paths.AppIdFor("demo1", "com.android.settings"), "Settings",
            iconPng, w, h, ShowFit: true, FitIsPhone: false, $"\"{exe}\" launch demo1 com.android.settings"));
        frame.Resized += (x, y) => Log($"event Resized {x}x{y}");
        frame.BackPressed += () => Log("event BackPressed");
        frame.FitPressed += () => Log("event FitPressed");
        frame.ScrollKey += up => Log($"event ScrollKey up={up}");
        frame.ClosedByUser += () => Log("event ClosedByUser");
        Native.GetWindowRect(frame.Handle, out var wr);
        Native.GetClientRect(frame.Handle, out var cr);
        Log($"frame window {wr.Left},{wr.Top} {wr.Width}x{wr.Height}, client {cr.Width}x{cr.Height}");

        int dpi = (int)Math.Round(160 * scale);
        var psi = new ProcessStartInfo(Scrcpy) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true };
        psi.Environment["ANDROID_ADB_SERVER_PORT"] = "5039";
        foreach (var arg in new[]
        {
            "--serial=emulator-5554", $"--new-display={w}x{h}/{dpi}", "--flex-display", "--no-vd-system-decorations",
            "--display-ime-policy=hide", "--start-app=com.android.settings",
            "--window-title=Settings", "--no-audio", "--max-fps=30", "--window-borderless",
            // (scrcpy refuses --window-width/--window-height with --flex-display: the display's size is the
            // window's)
            "--window-x=-32000", "--window-y=-32000",
        })
            psi.ArgumentList.Add(arg);
        // the agent's keyboard words unless others are given (to compare)
        foreach (var arg in keyboard.Length > 0 ? keyboard : ["--keyboard=sdk", "--prefer-text"])
            psi.ArgumentList.Add(arg);
        scrcpy = Process.Start(psi)!;
        scrcpy.OutputDataReceived += (_, e) => { if (e.Data is { } d) Log("scrcpy: " + d); };
        scrcpy.ErrorDataReceived += (_, e) => { if (e.Data is { } d) Log("scrcpy! " + d); };
        scrcpy.BeginOutputReadLine();
        scrcpy.BeginErrorReadLine();
        Log($"scrcpy pid {scrcpy.Id}");
        var started = DateTime.UtcNow;
        var look = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        look.Tick += (_, _) =>
        {
            var win = FindSdlWindow(scrcpy.Id);
            if (win != IntPtr.Zero)
            {
                look.Stop();
                Log($"found scrcpy window {win:X} after {(DateTime.UtcNow - started).TotalMilliseconds:F0} ms");
                frame.Adopt(win);
                Log($"adopted: picture {frame.Picture:X}, parent {Native.GetParent(win):X}");
            }
            else if ((DateTime.UtcNow - started).TotalSeconds > 15 || scrcpy.HasExited)
            {
                look.Stop();
                Log("no scrcpy window");
            }
        };
        look.Start();
    }

    static IntPtr FindSdlWindow(int pid)
    {
        IntPtr found = IntPtr.Zero;
        var cls = new StringBuilder(64);
        Native.EnumWindows((h, _) =>
        {
            Native.GetWindowThreadProcessId(h, out var p);
            if (p != pid)
                return true;
            cls.Clear();
            Native.GetClassName(h, cls, cls.Capacity);
            if (cls.ToString() == "SDL_app" && Native.IsWindowVisible(h))
            {
                found = h;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    static void Click(int x, int y)
    {
        var w = frame!.Picture;
        var at = Native.MakeLParam(x, y);
        Native.PostMessage(w, Native.WM_MOUSEMOVE, IntPtr.Zero, at);
        Native.PostMessage(w, Native.WM_LBUTTONDOWN, (IntPtr)Native.MK_LBUTTON, at);
        Native.PostMessage(w, Native.WM_LBUTTONUP, IntPtr.Zero, at);
    }

    static void Info()
    {
        if (frame is null)
            return;
        Native.GetWindowRect(frame.Handle, out var wr);
        Native.GetClientRect(frame.Handle, out var cr);
        var pic = frame.Picture;
        Native.GetClientRect(pic, out var pr);
        uint tid = Native.GetWindowThreadProcessId(pic, out _);
        var gti = new Native.GUITHREADINFO { cbSize = Marshal.SizeOf<Native.GUITHREADINFO>() };
        Native.GetGUIThreadInfo(tid, ref gti);
        Log($"frame {wr.Left},{wr.Top} {wr.Width}x{wr.Height} client {cr.Width}x{cr.Height}; picture {pic:X} {pr.Width}x{pr.Height}; " +
            $"style {(long)Native.GetWindowLongPtr(pic, Native.GWL_STYLE):X} ex {(long)Native.GetWindowLongPtr(pic, Native.GWL_EXSTYLE):X}; " +
            $"scrcpy thread focus {gti.hwndFocus:X} active {gti.hwndActive:X}; foreground {Native.GetForegroundWindow():X}; " +
            $"full {frame.IsFullScreen}; hooked {PhoneKeys.Hooked}; open {frame.IsOpen}");
    }

    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);

    static void Capture(IntPtr h, string file)
    {
        Native.GetWindowRect(h, out var r);
        using var bmp = new System.Drawing.Bitmap(Math.Max(1, r.Width), Math.Max(1, r.Height));
        using (var g = System.Drawing.Graphics.FromImage(bmp))
        {
            var dc = g.GetHdc();
            PrintWindow(h, dc, 2);
            g.ReleaseHdc(dc);
        }
        bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png);
        Log($"captured {file} {r.Width}x{r.Height}");
    }

    static void WpfCapture(Window w, string file)
    {
        var v = (System.Windows.Media.Visual)w.Content;
        var fe = (FrameworkElement)w.Content;
        var dpi = VisualTreeHelper.GetDpi(v);
        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap((int)(fe.ActualWidth * dpi.DpiScaleX),
            (int)(fe.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(w.Background, null, new Rect(0, 0, fe.ActualWidth, fe.ActualHeight));
            // absolute viewbox: an element reaching past the window must not shrink the picture
            var brush = new VisualBrush(v)
            {
                ViewboxUnits = BrushMappingMode.Absolute,
                Viewbox = new Rect(0, 0, fe.ActualWidth, fe.ActualHeight),
                Stretch = Stretch.None,
                AlignmentX = AlignmentX.Left,
                AlignmentY = AlignmentY.Top,
            };
            dc.DrawRectangle(brush, null, new Rect(0, 0, fe.ActualWidth, fe.ActualHeight));
        }
        rtb.Render(dv);
        File.WriteAllBytes(file, Images.Png(rtb));
        Log($"wpf captured {file}");
    }

    static void ListLinks()
    {
        if (!Directory.Exists(Paths.StartMenuDir))
        {
            Log("no start folder");
            return;
        }
        foreach (var f in Directory.EnumerateFiles(Paths.StartMenuDir, "*.lnk", SearchOption.AllDirectories))
        {
            var s = ShellInterop.ReadShortcut(f);
            Log($"lnk {Path.GetRelativePath(Paths.StartMenuDir, f)}: {s?.Target} | {s?.Arguments} | {s?.Icon} | {s?.AppId}");
        }
    }

    static void Quit()
    {
        frame?.Close();
        if (scrcpy is { HasExited: false })
        {
            scrcpy.Kill();
            scrcpy.WaitForExit(3000);
        }
        tray?.Hide();
        clip?.Stop();
        Log("quit");
        Application.Current.Shutdown();
    }
}

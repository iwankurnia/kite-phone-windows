// The notification-area icon: KiteOS's taskbar phone pill (kiteshell/phonelink.py + panel.py) and the way
// into Quick settings' phone parts (quick.py PhoneCard, the Phone tile, PhonesPage), here a flyout.
//
// - The icon: a phone, dimmed while the phone in use is not connected; its tooltip is phonelink's
//   tooltip_line ("Pixel 8: connected by Wi-Fi · 23 ms · 30 fps, battery 81 %").
// - Left click: the flyout (TrayFlyout). Right click: the menu (start at sign-in, remove, quit).
// - Battery (phonelink.py): the agent's Changed says when to look again; while the phone is connected its
//   status is asked for again every EVERY s (30), every EVERY_STREAMING s (5) while a window streams (its
//   frame rate is shown); nothing runs while it is not connected.
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using KitePhone.Core;
using Microsoft.Win32;
using static KitePhone.Win.Native;

namespace KitePhone.Win;

public sealed class Tray : ITray
{
    const int EVERY = 30;                         // phonelink.EVERY
    const int EVERY_STREAMING = 5;                // phonelink.EVERY_STREAMING

    readonly IPhoneAgent agent;
    readonly Action openPhone;
    System.Windows.Forms.NotifyIcon? icon;
    IntPtr hicon;
    (bool Connected, bool Light, int Size)? drawn;
    DispatcherTimer? timer;
    TrayFlyout? flyout;
    DateTime flyoutHidden;
    Window? menuAnchor;

    public Tray(IPhoneAgent agent, Action openPhone)
    {
        this.agent = agent;
        this.openPhone = openPhone;
    }

    internal IPhoneAgent Agent => agent;

    public void Show()
    {
        if (icon is not null)
            return;
        icon = new System.Windows.Forms.NotifyIcon();
        icon.MouseUp += OnMouseUp;
        agent.Changed += OnChanged;
        SystemEvents.UserPreferenceChanged += OnPreferences;
        Update();
        icon.Visible = true;
    }

    public void Hide()
    {
        if (icon is null)
            return;
        agent.Changed -= OnChanged;
        SystemEvents.UserPreferenceChanged -= OnPreferences;
        timer?.Stop();
        flyout?.Close();
        flyout = null;
        menuAnchor?.Close();
        menuAnchor = null;
        icon.Visible = false;
        icon.Dispose();
        icon = null;
        if (hicon != IntPtr.Zero)
            DestroyIcon(hicon);
        hicon = IntPtr.Zero;
        drawn = null;
    }

    void OnChanged()
    {
        Update();
        if (flyout is { IsVisible: true })
            flyout.Refresh();
    }

    void OnPreferences(object? sender, UserPreferenceChangedEventArgs e)
    {
        // the taskbar's light or dark: the icon is drawn again
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.VisualStyle or UserPreferenceCategory.Color)
            Application.Current?.Dispatcher.BeginInvoke(Update);
    }

    /// <summary>phonelink on_state / on_status: the icon, the tooltip and the pace of the status reads.</summary>
    void Update()
    {
        if (icon is null)
            return;
        var st = agent.State;
        var phone = st.ActivePhone;
        bool connected = phone is { Connected: true } && st.Settings.Link;
        PhoneStatus? status = null;
        if (connected)
        {
            try { status = agent.GetPhoneStatus(phone!.Id); }
            catch (PhoneError) { }
        }
        DrawIcon(connected);
        string tip = phone is null ? "KiteOS Phone"
            : !st.Settings.Link ? $"{phone.Name}: phone link off"
            : PhoneWords.TooltipLine(phone.Name, connected, phone.Wifi, status);
        icon.Text = tip.Length > 127 ? tip[..126] + "…" : tip;

        if (connected)
        {
            int every = status?.Link.Fps is not null ? EVERY_STREAMING : EVERY;
            if (timer is null)
            {
                timer = new DispatcherTimer(DispatcherPriority.Background);
                timer.Tick += (_, _) => OnTimer();
            }
            if (!timer.IsEnabled || timer.Interval != TimeSpan.FromSeconds(every))
            {
                timer.Interval = TimeSpan.FromSeconds(every);
                timer.Start();
            }
        }
        else
        {
            timer?.Stop();
        }
    }

    void OnTimer()
    {
        var phone = agent.State.ActivePhone;
        if (phone is not { Connected: true })
        {
            timer?.Stop();
            return;
        }
        // the agent answers from what it last read and reads again at most every 10 s; Changed follows
        Update();
    }

    void DrawIcon(bool connected)
    {
        bool light = Theme.SystemUsesLightTheme();
        int size = GetSystemMetricsForDpi(SM_CXSMICON, GetDpiForSystem());
        if (size <= 0)
            size = 16;
        if (drawn == (connected, light, size))
            return;
        var fg = light ? Colors.Black : Colors.White;
        var bmp = Images.Glyph(Images.PhoneGlyph, size, Color.FromArgb(connected ? (byte)255 : (byte)110, fg.R, fg.G, fg.B),
            null, 0.9);
        var h = ToHicon(bmp);
        if (h == IntPtr.Zero)
            return;
        icon!.Icon = System.Drawing.Icon.FromHandle(h);
        if (hicon != IntPtr.Zero)
            DestroyIcon(hicon);
        hicon = h;
        drawn = (connected, light, size);
    }

    static IntPtr ToHicon(BitmapSource src)
    {
        int w = src.PixelWidth, h = src.PixelHeight;
        var pixels = new byte[w * h * 4];
        new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0).CopyPixels(pixels, w * 4, 0);
        using var bmp = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        var data = bmp.LockBits(new System.Drawing.Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.WriteOnly,
            System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        System.Runtime.InteropServices.Marshal.Copy(pixels, 0, data.Scan0, pixels.Length);
        bmp.UnlockBits(data);
        return bmp.GetHicon();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern uint GetDpiForSystem();

    void OnMouseUp(object? sender, System.Windows.Forms.MouseEventArgs e)
    {
        if (e.Button == System.Windows.Forms.MouseButtons.Left)
            ToggleFlyout();
        else if (e.Button == System.Windows.Forms.MouseButtons.Right)
            ShowMenuAtPointer();
    }

    /// <summary>Opens or closes the flyout (a click on the icon that just closed it does not open it again).</summary>
    internal void ToggleFlyout()
    {
        if (flyout is { IsVisible: true })
        {
            flyout.Hide();
            return;
        }
        if ((DateTime.UtcNow - flyoutHidden).TotalMilliseconds < 300)
            return;
        flyout ??= new TrayFlyout(this);
        flyout.Open();
    }

    internal TrayFlyout? Flyout => flyout;

    internal void FlyoutHidden() => flyoutHidden = DateTime.UtcNow;

    internal void OpenPhone()
    {
        flyout?.Hide();
        openPhone();
    }

    /// <summary>The menu: start at sign-in, remove from this computer, quit.</summary>
    internal ContextMenu Menu()
    {
        var m = new ContextMenu();
        var start = new MenuItem
        {
            Header = "Start at sign-in",
            IsCheckable = true,
            IsChecked = agent.State.Settings.StartAtSignIn,
        };
        start.Click += (_, _) => Try(() => agent.SetSetting("start_at_sign_in", start.IsChecked));
        var remove = new MenuItem { Header = "Remove from this computer…" };
        remove.Click += (_, _) => Application.Current.Dispatcher.BeginInvoke(ConfirmRemove);
        var restart = new MenuItem { Header = "Restart the connection" };
        restart.Click += (_, _) => Try(agent.RestartConnection);
        var quit = new MenuItem { Header = "Quit KiteOS Phone" };
        quit.Click += (_, _) => Application.Current.Shutdown();
        m.Items.Add(start);
        m.Items.Add(remove);
        m.Items.Add(new Separator());
        m.Items.Add(restart);
        m.Items.Add(quit);
        return m;
    }

    void ShowMenuAtPointer()
    {
        flyout?.Hide();
        // a menu needs a foreground window of ours to close when the person clicks elsewhere
        menuAnchor ??= new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ShowInTaskbar = false,
            ShowActivated = true,
            Topmost = true,
            Width = 1,
            Height = 1,
            Title = "KiteOS Phone",
        };
        GetCursorPos(out var p);
        menuAnchor.Show();
        var h = new System.Windows.Interop.WindowInteropHelper(menuAnchor).Handle;
        SetWindowPos(h, IntPtr.Zero, p.X, p.Y, 1, 1, SWP_NOZORDER);
        SetForegroundWindow(h);
        menuAnchor.Activate();
        var m = Menu();
        m.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        m.PlacementTarget = menuAnchor;
        m.Closed += (_, _) => menuAnchor?.Hide();
        m.IsOpen = true;
    }

    internal static void Try(Action a)
    {
        try { a(); }
        catch (PhoneError e) { Trace.WriteLine("KiteOS Phone: " + e.Name + ": " + e.Message); }
        catch (InvalidOperationException e) { Trace.WriteLine("KiteOS Phone: " + e.Message); }
    }

    async void ConfirmRemove()
    {
        flyout?.Hide();
        var dialog = new RemoveDialog();
        if (dialog.ShowDialog() != true)
            return;
        try { await agent.RemoveFromThisComputerAsync(dialog.KeepPairings); }
        catch (Exception e) when (e is PhoneError or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Trace.WriteLine("KiteOS Phone: remove: " + e.Message);
        }
        Hide();
        Application.Current.Shutdown();
    }
}

/// <summary>The phone's state in words, as KiteOS says it (status.link_words, phonelink.tooltip_line).</summary>
internal static partial class PhoneWords
{
    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]*(\.[A-Za-z0-9_]+)+$")] internal static partial Regex PkgRe();  // registry.PKG_RE

    /// <summary>status.link_words: "Connected by Wi-Fi · 120 ms · 30 fps" / "Not connected".</summary>
    public static string LinkWords(LinkInfo? link)
    {
        if (link is null || !link.Connected)
            return "Not connected";
        var words = "Connected by " + (link.How == "wifi" ? "Wi-Fi" : "cable");
        if (link.Ms is { } ms)
            words += $" · {ms} ms";               // how long the phone takes to answer
        if (link.Fps is { } fps)
            words += $" · {fps} fps";             // what a window streams now
        return words;
    }

    /// <summary>phonelink.tooltip_line: "Name: connected by Wi-Fi [N Mbit/s] · N ms · N fps, battery N %,
    /// charging" or "Name: not connected".</summary>
    public static string TooltipLine(string name, bool connected, bool wifi, PhoneStatus? st)
    {
        name = string.IsNullOrEmpty(name) ? "Phone" : name;
        if (!connected)
            return $"{name}: not connected";
        var line = $"{name}: connected by {(wifi ? "Wi-Fi" : "cable")}";
        if (wifi && st?.WifiLink is { } speed and > 0)
            line += $" {speed} Mbit/s";
        if (st?.Link.Ms is { } ms)
            line += $" · {ms} ms";
        if (st?.Link.Fps is { } fps)
            line += $" · {fps} fps";
        if (st?.Battery is { } battery)
            line += $", battery {battery} %" + (st.Charging ? ", charging" : "");
        return line;
    }

    // ---- icons, as in Android's status bar (status.wifi_icon / mobile_icon / battery_icon), as Segoe
    // Fluent Icons glyphs
    static readonly string[] WifiBars = ["\uE701", "\uE872", "\uE873", "\uE874", "\uE701"];
    static readonly string[] SignalBars = ["\uEC37", "\uEC38", "\uEC39", "\uEC3A", "\uEC3B"];

    public static (string Glyph, double Opacity) Wifi(PhoneStatus st)
    {
        if (string.IsNullOrEmpty(st.Wifi))
            return ("\uEB5E", 1.0);                // offline
        int bars = Math.Clamp(st.WifiBars ?? 0, 0, 4);
        return (WifiBars[bars], bars == 0 ? 0.4 : 1.0);
    }

    public static string Mobile(PhoneStatus st) => SignalBars[Math.Clamp(st.MobileBars ?? 0, 0, 4)];

    public static string Battery(PhoneStatus st)
    {
        if (st.Battery is not { } level)
            return "\uEBA0";
        int step = Math.Min(100, (int)Math.Round(level / 10.0, MidpointRounding.ToEven) * 10) / 10;
        return char.ConvertFromUtf32((st.Charging ? 0xEBAB : 0xEBA0) + step);
    }
}

// One frame window per phone app (or the phone's own screen), replacing KiteOS's kite-phone-splash, the
// phone parts of kite-decor (Back, Fit, Full screen on a phone window's title bar) and kite-phone-keys.cpp.
//
// - Title bar as kite-decor draws a phone window's (owner, 2026-12-08), in the Windows 11 caption look:
//   Back at the bar's left edge, then the app's icon and its title left-aligned; at the right the fit switch
//   (not on the phone's own screen), full screen, then minimise, maximise and close (kite-decor
//   button_at_index: "a phone window's full screen comes left of minimise, its fit switch last").
// - Its own taskbar button, icon and pin: the window's AppUserModelID and relaunch properties are set
//   before it is first shown (KiteOS: the app id phone.<id>.<pkg> and its .desktop).
// - Until the first picture (or scrcpy's window) comes, the frame waits out of sight (cloaked: DWM still draws
//   it, so the picture starts as usual) and KiteOS's kite-phone-splash shows in its place: only the app's icon
//   on a round backdrop with a ring turning round it (LaunchSplash.cs; owner, 2026-12-15: "show loading only
//   with app icon"), centred where the picture will be, so the window opens centred on the icon: at the bottom right
//   of the screen, above the taskbar (Core/SideCard.cs; owner, 2026-12-16), the phone's own screen in the middle. After
//   LONGEST_S (20 s) without a picture the frame shows itself with "Could not open <name>." and a Close button.
//   Should Windows refuse to cloak it, the frame shows at once with the icon, name and spinner inside, as before.
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using KitePhone.Core;
using static KitePhone.Win.Native;

namespace KitePhone.Win;

public sealed class AppFrames : IAppFrames
{
    public IAppFrame Open(AppFrameRequest request)
    {
        var frame = new AppFrame(request);
        frame.Show();
        return frame;
    }

    /// <summary>KiteOS sessions.screen(): the work area of the monitor under the pointer (where the next
    /// frame opens), physical pixels, and its scale.</summary>
    public (int Width, int Height, double Scale) Screen()
    {
        var (_, work, scale) = MonitorInfo(MonitorUnderCursor());
        return (work.Width, work.Height, scale);
    }
}

public sealed partial class AppFrame : IAppFrame
{
    const double TitleH = 32;                 // kite-decor's bar: 32 px
    const double ButtonW = 46;                // Windows 11 caption buttons (kite-decor BUTTON_WIDTH)
    const int LONGEST_S = 20;                 // kite-phone-splash LONGEST_S

    [GeneratedRegex("^[a-z0-9]{1,16}$")] private static partial Regex IdRe();                       // registry.ID_RE
    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]*(\.[A-Za-z0-9_]+)+$")] private static partial Regex PkgRe(); // registry.PKG_RE

    readonly AppFrameRequest req;
    readonly Window win;
    readonly Grid root, titleBar, picture;
    readonly Border hotStrip;
    readonly StackPanel splash;
    readonly FrameworkElement ring;
    readonly TextBlock titleText;
    readonly Button back, quality, keys, fit, full, min, max, close;
    readonly Popup reveal;
    readonly DispatcherTimer splashTimer, revealTimer;
    readonly ImageSource? icon;
    /// <summary>The launch splash in the frame's place, while the frame is cloaked (out of sight).</summary>
    LaunchSplash? launch;
    bool cloaked;
    string icoPath = "";
    PictureHost? host;
    StreamPicture? own;
    FrameKeys? ownKeys;
    IntPtr hwnd;
    bool fitIsPhone, fullScreen, closing, closed, programmatic;
    int qualityNow;
    WINDOWPLACEMENT saved;

    public string AppId => req.AppId;
    public bool IsOpen => !closed;
    public event Action<int, int>? Resized;
    public event Action? BackPressed;
    public event Action? FitPressed;
    public event Action<int>? QualityChosen;
    public event Action<bool>? ScrollKey;
    public event Action? ClosedByUser;

    internal IntPtr Handle => hwnd;
    internal bool HasPicture => own is not null || host?.Child is { } c && c != IntPtr.Zero;
    /// <summary>Our own stream's picture, when the frame shows one (not scrcpy's window).</summary>
    internal StreamPicture? Own => own;
    internal FrameKeys? Keys => ownKeys;
    /// <summary>The adopted scrcpy window (for checks), or zero.</summary>
    internal IntPtr Picture => own?.Handle ?? host?.Child ?? IntPtr.Zero;
    internal Window Window => win;

    internal AppFrame(AppFrameRequest request)
    {
        req = request;
        fitIsPhone = request.FitIsPhone;
        qualityNow = request.Quality;
        icon = Images.AppIcon(request.IconPng);

        win = new Window
        {
            Title = request.Title,
            Icon = icon,
            WindowStartupLocation = WindowStartupLocation.Manual,
            UseLayoutRounding = true,
            MinWidth = 240,
            MinHeight = 200,
        };
        win.Bind(Control.BackgroundProperty, "SolidBackgroundFillColorBaseBrush", Brushes.Black);
        // The title bar is ours, drawn where the system's caption was (WndProc: WM_NCCALCSIZE gives the top
        // to the client, WM_NCHITTEST makes our bar a caption). The system keeps its own frame on the other
        // edges: Windows 11's invisible resize borders outside the window, its border and shadow. (WPF's
        // WindowChrome puts the resize borders inside the client area, under the picture, which is another
        // process's window and takes the mouse there; with NonClientFrameEdges it lays the content out a
        // frame too wide.)

        // ---- the title bar
        titleBar = new Grid { Height = TitleH };
        titleBar.Bind(Panel.BackgroundProperty, "SolidBackgroundFillColorBaseBrush", Brushes.Black);
        back = Caption("\uE72B", "Back", OnBack);
        var appIcon = new System.Windows.Controls.Image
        {
            Source = icon,
            Width = 16,
            Height = 16,
            Margin = new Thickness(6, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        RenderOptions.SetBitmapScalingMode(appIcon, BitmapScalingMode.HighQuality);
        titleText = new TextBlock
        {
            Text = request.Title,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        // KiteOS kite-decor's quality button (a gauge, left of the keyboard button): the picture quality menu
        quality = Caption(QualityGlyph, "Picture quality", ShowQualityMenu);
        quality.Visibility = Visibility.Collapsed;         // with our own picture only
        keys = Caption("\uE765", "Mapped keys", () => ownKeys?.ShowMenu(keys!));
        keys.Visibility = Visibility.Collapsed;            // with our own picture only
        fit = Caption("", "", () => FitPressed?.Invoke());
        full = Caption("\uE740", "Full screen", EnterFullScreen);
        min = Caption("\uE921", "Minimise", () => win.WindowState = WindowState.Minimized);
        max = Caption("\uE922", "Maximise", ToggleMaximise);
        close = Caption("\uE8BB", "Close", CloseByUser);
        close.Uid = "close";
        var parts = new UIElement[] { back, appIcon, titleText, quality, keys, fit, full, min, max, close };
        for (int i = 0; i < parts.Length; i++)
        {
            titleBar.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = parts[i] == titleText ? new GridLength(1, GridUnitType.Star) : GridLength.Auto,
            });
            Grid.SetColumn(parts[i], i);
            titleBar.Children.Add(parts[i]);
        }
        fit.Visibility = request.ShowFit ? Visibility.Visible : Visibility.Collapsed;
        ShowFit();

        // ---- full screen: a strip at the top edge reveals a bar with the way back (the picture, another
        // process's window, would hide anything of ours drawn over it, so the bar is a popup)
        hotStrip = new Border { Height = 2, Background = Brushes.Black, Visibility = Visibility.Collapsed };
        var exit = new Button
        {
            Template = Theme.SubtleButton,
            Padding = new Thickness(10, 6, 12, 6),
            Focusable = false,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    Theme.GlyphText("\uE73F", 12),
                    new TextBlock { Text = "Exit full screen", Margin = new Thickness(8, 0, 0, 0), FontSize = 12 },
                },
            },
        };
        exit.Click += (_, _) => ExitFullScreen();
        var revealBar = new Border
        {
            CornerRadius = new CornerRadius(0, 0, 8, 8),
            Padding = new Thickness(6, 4, 6, 6),
            BorderThickness = new Thickness(1, 0, 1, 1),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    new TextBlock
                    {
                        Text = request.Title,
                        FontSize = 12,
                        Margin = new Thickness(8, 0, 12, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                        MaxWidth = 300,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                    },
                    exit,
                },
            },
        };
        revealBar.Bind(Border.BackgroundProperty, "SolidBackgroundFillColorBaseBrush", Brushes.Black);
        revealBar.Bind(Border.BorderBrushProperty, "SurfaceStrokeColorFlyoutBrush", Brushes.Gray);
        revealBar.Bind(TextElement.ForegroundProperty, "TextFillColorPrimaryBrush", Brushes.White);
        reveal = new Popup
        {
            Child = revealBar,
            AllowsTransparency = true,
            StaysOpen = true,
            Placement = PlacementMode.Relative,
        };
        revealTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
        revealTimer.Tick += (_, _) =>
        {
            revealTimer.Stop();
            if (!revealBar.IsMouseOver && !hotStrip.IsMouseOver)
                reveal.IsOpen = false;
        };
        hotStrip.MouseEnter += (_, _) => ShowReveal();
        revealBar.MouseLeave += (_, _) => revealTimer.Start();
        hotStrip.MouseLeave += (_, _) => revealTimer.Start();

        // ---- the picture area, with the splash until scrcpy's window comes
        picture = new Grid { ClipToBounds = true };
        picture.Bind(Panel.BackgroundProperty, "SolidBackgroundFillColorBaseBrush", Brushes.Black);
        ring = Theme.ProgressRing(28, Theme.Find("AccentFillColorDefaultBrush", Brushes.DodgerBlue));
        var splashIcon = new System.Windows.Controls.Image { Source = icon, Width = 96, Height = 96 };
        RenderOptions.SetBitmapScalingMode(splashIcon, BitmapScalingMode.HighQuality);
        splash = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                splashIcon,
                new TextBlock
                {
                    Text = request.Title,
                    FontSize = 20,                       // kite-phone-splash-name: 15 pt
                    Margin = new Thickness(0, 16, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                },
                ring,
            },
        };
        ring.Margin = new Thickness(0, 24, 0, 0);
        picture.Children.Add(splash);

        root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(hotStrip, 1);
        Grid.SetRow(picture, 2);
        root.Children.Add(titleBar);
        root.Children.Add(hotStrip);
        root.Children.Add(picture);
        root.Bind(TextElement.ForegroundProperty, "TextFillColorPrimaryBrush", Brushes.White);
        win.Content = root;
        reveal.PlacementTarget = root;

        splashTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(LONGEST_S) };
        splashTimer.Tick += (_, _) => SplashFailed();

        win.SourceInitialized += (_, _) =>
        {
            hwnd = new WindowInteropHelper(win).Handle;
            HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
            SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        };
        win.Activated += (_, _) => OnActive(true);
        win.Deactivated += (_, _) => OnActive(false);
        win.StateChanged += (_, _) => OnState();
        win.LocationChanged += (_, _) => ownKeys?.PlaceEditor();
        win.DpiChanged += (_, _) => OnState();
        win.Closing += (_, e) =>
        {
            if (closing)
                return;
            closing = true;
            if (!programmatic)
                ClosedByUser?.Invoke();
        };
        win.Closed += (_, _) => OnClosed();
    }

    Button Caption(string glyph, string tip, Action click)
    {
        var b = new Button
        {
            Template = Theme.CaptionButton,
            Width = ButtonW,
            Height = TitleH,
            Focusable = false,
            Content = Theme.GlyphText(glyph, 10),
            ToolTip = tip,
            Background = Brushes.Transparent,
        };
        b.SetResourceReference(Control.ForegroundProperty, "TextFillColorPrimaryBrush");
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>Opens the window: identity first (before it is ever shown), then the size asked for, in its
    /// place on the monitor under the pointer (Place).</summary>
    internal void Show()
    {
        hwnd = new WindowInteropHelper(win).EnsureHandle();
        SetIdentity();
        Place();
        // out of sight until the first picture: the launch splash stands in for it
        cloaked = Cloak(true);
        if (cloaked)
            splash.Visibility = Visibility.Collapsed;      // its spinner would turn unseen
        PhoneKeys.Register(this);
        splashTimer.Start();
        win.Show();
        if (cloaked)
            ShowLaunchSplash();
    }

    bool Cloak(bool on)
    {
        int value = on ? 1 : 0;
        return DwmSetWindowAttribute(hwnd, DWMWA_CLOAK, ref value, sizeof(int)) == 0;
    }

    /// <summary>The icon-only splash, centred on the frame's picture area (so the window opens centred on the
    /// icon), with the app's identity: the taskbar shows the app's icon from the start.</summary>
    void ShowLaunchSplash()
    {
        try
        {
            var ls = new LaunchSplash(req.Title, icon, req.SplashFps);
            var h = new WindowInteropHelper(ls).EnsureHandle();
            ShellInterop.SetWindowIdentity(h, req.AppId, string.IsNullOrEmpty(req.RelaunchCommand) ? null : req.RelaunchCommand,
                req.Title, icoPath == "" ? null : icoPath + ",0");
            int bar = (int)Math.Round(TitleH * GetDpiForWindow(hwnd) / 96.0);
            // twice: the first move may bring it to another monitor's DPI (WPF then rescales it)
            for (int i = 0; i < 2; i++)
            {
                GetClientRect(hwnd, out var cr);
                var at = new POINT();
                ClientToScreen(hwnd, ref at);
                GetWindowRect(h, out var sr);
                var (x, y) = SplashLook.Origin(at.X, at.Y, cr.Width, cr.Height, bar, sr.Width);
                SetWindowPos(h, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
            }
            ls.ClosedByUser += () =>
            {
                if (launch == ls)
                    launch = null;
                CloseByUser();
            };
            launch = ls;
            ls.Show();
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException)
        {
            Trace.WriteLine("KiteOS Phone: launch splash: " + e.Message);
            Reveal();
        }
    }

    /// <summary>The frame takes the splash's place: in sight again (still where it was put, centred on the icon),
    /// and the splash goes. Active if the splash was (someone clicked it).</summary>
    void Reveal()
    {
        if (cloaked)
        {
            cloaked = false;
            Cloak(false);
        }
        if (launch is { } ls)
        {
            launch = null;
            bool wasActive = ls.IsActive;
            ls.CloseByFrame();
            if (wasActive && !closed)
                win.Activate();
        }
    }

    void SetIdentity()
    {
        string ico = "";
        const string prefix = Paths.AppId + ".";
        if (req.AppId.StartsWith(prefix, StringComparison.Ordinal))
        {
            var rest = req.AppId[prefix.Length..];
            int dot = rest.IndexOf('.');
            if (dot > 0)
            {
                string id = rest[..dot], pkg = rest[(dot + 1)..];
                if (IdRe().IsMatch(id) && (PkgRe().IsMatch(pkg) || pkg == "screen") && !string.IsNullOrEmpty(req.IconPng))
                    ico = Images.IcoFrom(req.IconPng, Paths.IcoFile(id, pkg));
            }
        }
        if (ico == "")
            ico = Images.GenericPhoneIco();
        icoPath = ico;
        ShellInterop.SetWindowIdentity(hwnd, req.AppId, string.IsNullOrEmpty(req.RelaunchCommand) ? null : req.RelaunchCommand,
            req.Title, ico == "" ? null : ico + ",0");
    }

    /// <summary>An app's window to the bottom right of the work area (SideCard), the phone's own screen to its middle.
    /// What shows of the window is its client area: the resize borders round it are invisible.</summary>
    void Place()
    {
        var (_, work, scale) = MonitorInfo(MonitorUnderCursor());
        int bar = (int)Math.Round(TitleH * scale);
        int cw = Math.Clamp(req.ClientWidth, 1, work.Width);
        int ch = Math.Clamp(req.ClientHeight + bar, 1, work.Height);
        // twice: the first move may bring the window to another monitor's DPI (WPF then rescales it)
        for (int i = 0; i < 2; i++)
        {
            GetWindowRect(hwnd, out var wr);
            GetClientRect(hwnd, out var cr);
            int extraW = Math.Max(0, wr.Width - cr.Width), extraH = Math.Max(0, wr.Height - cr.Height);
            var (x, y) = req.AtSide
                ? SideCard.Spot(cw, ch, work.Left, work.Top, work.Width, work.Height, scale)
                : (work.Left + (work.Width - cw) / 2, work.Top + (work.Height - ch) / 2);
            SetWindowPos(hwnd, IntPtr.Zero, x - extraW / 2, y, cw + extraW, ch + extraH, SWP_NOZORDER | SWP_NOACTIVATE);
        }
    }

    // ---------------------------------------------------------------- IAppFrame

    public void Adopt(IntPtr scrcpyWindow)
    {
        if (closed || scrcpyWindow == IntPtr.Zero)
            return;
        splashTimer.Stop();
        if (host is null)
        {
            host = new PictureHost();
            host.PictureResized += (w, h) => Resized?.Invoke(w, h);
            picture.Children.Add(host);
        }
        splash.Visibility = Visibility.Collapsed;
        Reveal();
        win.UpdateLayout();
        void Take()
        {
            if (closed || host is null || !host.Adopt(scrcpyWindow))
                return;
            if (win.IsActive)
                FocusPicture();
        }
        if (host.Container != IntPtr.Zero)
            Take();
        else
            host.Loaded += (_, _) => Take();
    }

    public void Attach(KitePhone.Stream.IPhoneStream stream)
    {
        if (closed)
            return;
        ownKeys?.Close();
        own?.Close();
        if (own is not null)
            picture.Children.Remove(own);
        own = new StreamPicture(stream);
        ownKeys = new FrameKeys(own, win);
        ownKeys.ActiveChanged += ShowKeys;
        keys.Visibility = Visibility.Visible;
        quality.Visibility = qualityNow > 0 ? Visibility.Visible : Visibility.Collapsed;
        quality.ToolTip = $"Picture quality: {qualityNow} %";
        ShowKeys(ownKeys.Active);
        own.SizeChanged += (_, _) => ownKeys?.PlaceEditor();
        // Back from the picture (a right click, Escape) or the title bar: the agent checks the app is still shown
        var mine = own;
        own.BackSent += () =>
        {
            if (own == mine)
                BackPressed?.Invoke();
        };
        own.FirstPicture += () =>
        {
            splashTimer.Stop();
            splash.Visibility = Visibility.Collapsed;
            Reveal();
            if (win.IsActive)
                own?.FocusPicture();
        };
        // the picture sits under the splash until its first frame is on the screen
        picture.Children.Insert(0, own);
        if (win.IsActive)
            win.Dispatcher.BeginInvoke(DispatcherPriority.Input, FocusPicture);
    }

    /// <summary>The keyboard button is lit while mapped keys are on.</summary>
    void ShowKeys(bool active)
    {
        keys.Content = Theme.GlyphText("\uE765", 12);
        keys.Opacity = active ? 1 : 0.45;
        keys.ToolTip = active ? "Mapped keys: on" : "Mapped keys: off";
    }

    void FocusPicture()
    {
        if (own is not null)
            own.FocusPicture();
        else
            host?.FocusChild();
    }

    public void Activate()
    {
        if (closed)
            return;
        if (win.WindowState == WindowState.Minimized)
            ShowWindow(hwnd, SW_RESTORE);
        win.Activate();
    }

    public void Close()
    {
        if (closed || closing)
            return;
        programmatic = true;
        win.Close();
    }

    /// <summary>Segoe Fluent Icons' SpeedHigh: a gauge, as kite-decor's quality button.</summary>
    internal const string QualityGlyph = "\uEC4A";

    /// <summary>KiteOS quality_menu: "Picture quality", then the steps with the window's own ticked; another step
    /// goes to the agent, which reopens the window at it (about a second). With our own picture only.</summary>
    public void ShowQualityMenu()
    {
        if (closed || own is null || qualityNow <= 0)
            return;
        Activate();                 // from KitePhone.exe quality the window may be behind others
        var menu = new ContextMenu { PlacementTarget = quality, Placement = PlacementMode.Bottom };
        menu.Items.Add(new MenuItem { Header = "Picture quality", IsEnabled = false });
        foreach (var q in KitePhone.Stream.ServerArgs.QualitySteps)
        {
            var item = new MenuItem { Header = $"{q} %", IsCheckable = true, IsChecked = q == qualityNow };
            item.Click += (_, _) =>
            {
                if (q != qualityNow)
                    QualityChosen?.Invoke(q);
            };
            menu.Items.Add(item);
        }
        menu.Closed += (_, _) => FocusPicture();
        menu.IsOpen = true;
    }

    public void SetFit(bool fitIsPhone)
    {
        this.fitIsPhone = fitIsPhone;
        ShowFit();
    }

    // ---------------------------------------------------------------- behaviour

    /// <summary>kite-decor's fit switch shows what a click does: kept at the phone's size → "Fit to the
    /// window" (corners pulled apart); following the window → "Phone size" (a phone).</summary>
    void ShowFit()
    {
        fit.Content = Theme.GlyphText(fitIsPhone ? "\uE9A6" : Images.PhoneGlyph, fitIsPhone ? 10 : 12);
        fit.ToolTip = fitIsPhone ? "Fit to the window" : "Phone size";
    }

    void OnActive(bool active)
    {
        string key = active ? "TextFillColorPrimaryBrush" : "TextFillColorTertiaryBrush";
        titleText.SetResourceReference(TextBlock.ForegroundProperty, key);
        foreach (var b in new[] { back, quality, keys, fit, full, min, max, close })
            b.SetResourceReference(Control.ForegroundProperty, key);
        if (active)
        {
            // after WPF has put its own keyboard focus back: the keys go to the phone
            win.Dispatcher.BeginInvoke(DispatcherPriority.Input, () => FocusPicture());
        }
    }

    void OnState()
    {
        bool maximised = win.WindowState == WindowState.Maximized && !fullScreen;
        max.Content = Theme.GlyphText(maximised ? "\uE923" : "\uE922", 10);
        max.ToolTip = maximised ? "Restore" : "Maximise";
    }

    void ToggleMaximise() =>
        win.WindowState = win.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    internal void CloseByUser()
    {
        if (closed || closing)
            return;
        win.Close();                              // Closing raises ClosedByUser
    }

    void SplashFailed()
    {
        splashTimer.Stop();
        if (closed)
            return;
        if (HasPicture)
        {
            // our own picture is there but has drawn nothing yet: the frame in sight, with its spinner and its
            // own Close, rather than the splash on its own
            if (own is { HasPicture: false })
                splash.Visibility = Visibility.Visible;
            Reveal();
            return;
        }
        // the frame comes into sight with the words, in the splash's place
        splash.Visibility = Visibility.Visible;
        Reveal();
        splash.Children.Remove(ring);
        var text = new TextBlock
        {
            Text = $"Could not open {req.Title}.",
            Margin = new Thickness(0, 20, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
        };
        var button = new Button
        {
            Content = "Close",
            MinWidth = 96,
            Margin = new Thickness(0, 16, 0, 0),
            Padding = new Thickness(12, 5, 12, 6),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        button.Click += (_, _) => CloseByUser();
        splash.Children.Add(text);
        splash.Children.Add(button);
    }

    /// <summary>kite-decor BACK → kite-phone-keys send_back: a right click in the picture's middle, which
    /// scrcpy turns into Android's Back (its default mouse binding).</summary>
    void OnBack()
    {
        if (own is not null)
        {
            own.Back();             // BackSent -> BackPressed
            own.FocusPicture();
            return;
        }
        var w = Picture;
        if (w != IntPtr.Zero)
        {
            var (cx, cy) = Middle(w);
            var at = MakeLParam(cx, cy);
            PostMessage(w, WM_MOUSEMOVE, IntPtr.Zero, at);
            PostMessage(w, WM_RBUTTONDOWN, (IntPtr)MK_RBUTTON, at);
            PostMessage(w, WM_RBUTTONUP, IntPtr.Zero, at);
            FocusPicture();
        }
        BackPressed?.Invoke();
    }

    /// <summary>kite-phone-keys wheel() (Ctrl+Up / Ctrl+Down): one wheel notch over the picture's middle (true = up). The pointer
    /// is not moved: the messages go to scrcpy's window with the middle as the position.</summary>
    internal void ScrollStep(bool up)
    {
        if (own is not null)
        {
            own.ScrollStep(up);
            ScrollKey?.Invoke(up);
            return;
        }
        var w = Picture;
        if (w != IntPtr.Zero)
        {
            var (cx, cy) = Middle(w);
            PostMessage(w, WM_MOUSEMOVE, IntPtr.Zero, MakeLParam(cx, cy));
            var p = new POINT { X = cx, Y = cy };
            ClientToScreen(w, ref p);
            int delta = up ? 120 : -120;            // KiteOS STEP_V120; Down = the next video
            PostMessage(w, WM_MOUSEWHEEL, (IntPtr)(int)((uint)(ushort)(short)delta << 16), MakeLParam(p.X, p.Y));
        }
        ScrollKey?.Invoke(up);
    }

    static (int X, int Y) Middle(IntPtr w)
    {
        GetClientRect(w, out var r);
        return (r.Width / 2, r.Height / 2);
    }

    // ---- full screen (kite-decor FULLSCREEN: Wayfire's fullscreen_request; F11 returns)

    internal void ToggleFullScreen()
    {
        if (fullScreen)
            ExitFullScreen();
        else
            EnterFullScreen();
    }

    void EnterFullScreen()
    {
        if (fullScreen || closed || hwnd == IntPtr.Zero)
            return;
        saved = new WINDOWPLACEMENT { length = System.Runtime.InteropServices.Marshal.SizeOf<WINDOWPLACEMENT>() };
        GetWindowPlacement(hwnd, ref saved);
        fullScreen = true;
        titleBar.Visibility = Visibility.Collapsed;
        hotStrip.Visibility = Visibility.Visible;
        win.WindowStyle = WindowStyle.None;
        win.ResizeMode = ResizeMode.NoResize;
        if (win.WindowState != WindowState.Normal)
            win.WindowState = WindowState.Normal;
        var (mon, _, _) = MonitorInfo(MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST));
        SetWindowPos(hwnd, HWND_TOP, mon.Left, mon.Top, mon.Width, mon.Height, SWP_FRAMECHANGED | SWP_NOOWNERZORDER);
        FocusPicture();
    }

    void ExitFullScreen()
    {
        if (!fullScreen || closed)
            return;
        fullScreen = false;
        reveal.IsOpen = false;
        revealTimer.Stop();
        hotStrip.Visibility = Visibility.Collapsed;
        titleBar.Visibility = Visibility.Visible;
        win.WindowStyle = WindowStyle.SingleBorderWindow;
        win.ResizeMode = ResizeMode.CanResize;
        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        SetWindowPlacement(hwnd, ref saved);
        OnState();
        FocusPicture();
    }

    void ShowReveal()
    {
        if (!fullScreen)
            return;
        revealTimer.Stop();
        reveal.Child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        reveal.HorizontalOffset = Math.Max(0, (root.ActualWidth - reveal.Child.DesiredSize.Width) / 2);
        reveal.VerticalOffset = 0;
        reveal.IsOpen = true;
    }

    internal bool IsFullScreen => fullScreen;

    /// <summary>Clicks a title-bar button through UI Automation (its real Click handler), for checks:
    /// back | quality | keys | fit | full | min | max | close.</summary>
    internal void InvokeButton(string which)
    {
        var b = which switch
        {
            "back" => back, "quality" => quality, "keys" => keys, "fit" => fit, "full" => full, "min" => min, "max" => max, "close" => close,
            _ => null,
        };
        if (b is not null && new System.Windows.Automation.Peers.ButtonAutomationPeer(b)
                .GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)
                is System.Windows.Automation.Provider.IInvokeProvider invoke)
            invoke.Invoke();
    }

    // ---- the window's messages: our title bar in the system's caption, snap layouts on the maximise
    // button, identity removed at the end

    /// <summary>The system's frame thickness (resize border plus padding), physical pixels.</summary>
    static int FrameY(IntPtr h)
    {
        uint dpi = GetDpiForWindow(h);
        return GetSystemMetricsForDpi(SM_CYSIZEFRAME, dpi) + GetSystemMetricsForDpi(SM_CXPADDEDBORDER, dpi);
    }

    IntPtr WndProc(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        switch (msg)
        {
            case WM_NCCALCSIZE when w != IntPtr.Zero && !fullScreen:
            {
                // the system's frame on the left, right and bottom; the top (its caption) is ours.
                // Maximised, the window reaches past the screen's edges by the frame: the top too.
                var before = System.Runtime.InteropServices.Marshal.PtrToStructure<RECT>(l);
                DefWindowProc(h, msg, w, l);
                var after = System.Runtime.InteropServices.Marshal.PtrToStructure<RECT>(l);
                after.Top = before.Top + (IsZoomed(h) ? FrameY(h) : 0);
                System.Runtime.InteropServices.Marshal.StructureToPtr(after, l, false);
                handled = true;
                return IntPtr.Zero;
            }
            case WM_NCHITTEST when !fullScreen:
            {
                var r = DefWindowProc(h, msg, w, l);
                if ((int)r != HTCLIENT)
                {
                    handled = true;                 // the system's resize borders
                    return r;
                }
                var p = new POINT { X = LoWord(l), Y = HiWord(l) };
                ScreenToClient(h, ref p);
                int frame = FrameY(h);
                if (!IsZoomed(h) && p.Y >= 0 && p.Y < frame)
                {
                    GetClientRect(h, out var cr);
                    handled = true;
                    return (IntPtr)(p.X < frame * 2 ? HTTOPLEFT : p.X >= cr.Width - frame * 2 ? HTTOPRIGHT : HTTOP);
                }
                if (OverMaximise(l))
                {
                    if (max.Tag as string != "pressed")
                        max.Tag = "hot";
                    handled = true;
                    return (IntPtr)HTMAXBUTTON;
                }
                if (max.Tag is not null)
                    max.Tag = null;
                double scale = GetDpiForWindow(h) / 96.0;
                if (titleBar.IsVisible && p.Y < TitleH * scale && !OverButton(new Point(p.X / scale, p.Y / scale)))
                {
                    handled = true;
                    return (IntPtr)HTCAPTION;
                }
                break;
            }
            case WM_NCMOUSELEAVE:
                max.Tag = null;
                break;
            case WM_NCLBUTTONDOWN or WM_NCLBUTTONDBLCLK when (int)w == HTMAXBUTTON:
                max.Tag = "pressed";
                handled = true;
                return IntPtr.Zero;
            case WM_NCLBUTTONUP when (int)w == HTMAXBUTTON:
                bool was = max.Tag as string == "pressed";
                max.Tag = null;
                handled = true;
                if (was)
                    ToggleMaximise();
                return IntPtr.Zero;
            case WM_DESTROY:
                ShellInterop.SetWindowIdentity(h, null, null, null, null);
                break;
        }
        return IntPtr.Zero;
    }

    bool OverButton(Point dip)
    {
        for (var d = titleBar.InputHitTest(dip) as DependencyObject; d is not null; d = VisualTreeHelper.GetParent(d))
            if (d is Button)
                return true;
        return false;
    }

    bool OverMaximise(IntPtr l)
    {
        if (!max.IsVisible || max.ActualWidth <= 0)
            return false;
        try
        {
            var p = max.PointFromScreen(new Point(LoWord(l), HiWord(l)));
            return p.X >= 0 && p.Y >= 0 && p.X < max.ActualWidth && p.Y < max.ActualHeight;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    void OnClosed()
    {
        closed = true;
        splashTimer.Stop();
        if (launch is { } ls)
        {
            launch = null;
            ls.CloseByFrame();
        }
        revealTimer.Stop();
        reveal.IsOpen = false;
        PhoneKeys.Unregister(this);
        host?.Release();
        ownKeys?.Close();
        own?.Close();
    }
}

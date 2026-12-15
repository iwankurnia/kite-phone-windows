// KiteOS kite-phone-splash (kite-phone 1.3.10; owner, 2026-12-15: "show loading only with app icon"): what a phone
// app shows at once, while the phone starts it: only the app's icon on a round backdrop, with a ring turning round
// it, and no window around it. Its own borderless window: transparent round the disc (a layered window, so Windows
// draws no frame, border, shadow or title bar of its own; KiteOS 2026-12-15 fixed a 1 px line its hidden title bar
// drew over the icon, and here there is no title bar at all). It carries the app's identity, so the taskbar shows
// the app's icon from the start; the app's frame (AppFrames.cs) waits out of sight, centred on it, and takes its
// place with the first picture.
//
// Battery: the ring turns at 30 frames a second, 15 in Battery saver, for the second or two it is up; nothing runs
// once it is closed.
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using KitePhone.Core;
using static KitePhone.Win.Native;

namespace KitePhone.Win;

internal sealed class LaunchSplash : Window
{
    readonly RotateTransform turn = new(0, SplashLook.Side / 2, SplashLook.Side / 2);
    readonly DoubleAnimation spin;
    bool gone;

    /// <summary>The person closed it (the taskbar's Close window, Alt+F4): the app's window goes with it.</summary>
    public event Action? ClosedByUser;

    public LaunchSplash(string title, ImageSource? icon, int framesPerSecond)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        BorderThickness = new Thickness(0);
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        ShowInTaskbar = true;
        ShowActivated = false;
        Topmost = true;
        Title = title;
        Icon = icon;
        Width = SplashLook.Side;
        Height = SplashLook.Side;
        UseLayoutRounding = true;
        Content = Draw(icon);
        spin = new DoubleAnimation(0, 360, TimeSpan.FromSeconds(SplashLook.TurnSeconds)) { RepeatBehavior = RepeatBehavior.Forever };
        Timeline.SetDesiredFrameRate(spin, framesPerSecond);
        Loaded += (_, _) => turn.BeginAnimation(RotateTransform.AngleProperty, spin);
        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            // no border colour and square corners: nothing of Windows' own round the disc
            int none = DWMWA_COLOR_NONE, square = DWMWCP_DONOTROUND;
            DwmSetWindowAttribute(h, DWMWA_BORDER_COLOR, ref none, sizeof(int));
            DwmSetWindowAttribute(h, DWMWA_WINDOW_CORNER_PREFERENCE, ref square, sizeof(int));
            HwndSource.FromHwnd(h)?.AddHook(WndProc);
        };
        Closing += (_, _) =>
        {
            if (gone)
                return;
            gone = true;
            ClosedByUser?.Invoke();
        };
        Closed += (_, _) => turn.BeginAnimation(RotateTransform.AngleProperty, null);
    }

    /// <summary>The app's window has taken its place (or gave up): closed without raising ClosedByUser.</summary>
    public void CloseByFrame()
    {
        if (gone)
            return;
        gone = true;
        Close();
    }

    static IntPtr WndProc(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == WM_DESTROY)
            ShellInterop.SetWindowIdentity(h, null, null, null, null);
        return IntPtr.Zero;
    }

    /// <summary>KiteOS draw: a soft shadow, the disc in the theme's base colour, the ring's faint track, the turning
    /// arc in the accent colour, and the icon.</summary>
    Canvas Draw(ImageSource? icon)
    {
        const double c = SplashLook.Side / 2;
        var canvas = new Canvas { Width = SplashLook.Side, Height = SplashLook.Side, Background = Brushes.Transparent };
        for (int i = SplashLook.Shadow; i >= 1; i--)
        {
            var (radius, opacity) = SplashLook.ShadowRing(i);
            canvas.Children.Add(Circle(c, c + 1.5, radius, Colour(Colors.Black, opacity), null));
        }
        canvas.Children.Add(Circle(c, c, SplashLook.Disc,
            Colour(ThemeColour("SolidBackgroundFillColorBaseBrush", Colors.White), SplashLook.DiscOpacity), null));
        var track = Circle(c, c, SplashLook.Ring, null,
            Colour(ThemeColour("TextFillColorPrimaryBrush", Color.FromRgb(0x1A, 0x1A, 0x1A)), SplashLook.TrackOpacity));
        canvas.Children.Add(track);

        var (start, end) = SplashLook.ArcEnds(c, c);
        var figure = new PathFigure { StartPoint = new Point(start.X, start.Y), IsClosed = false, IsFilled = false };
        figure.Segments.Add(new ArcSegment(new Point(end.X, end.Y), new Size(SplashLook.Ring, SplashLook.Ring), 0,
            SplashLook.Arc > Math.PI, SweepDirection.Clockwise, true));
        var accent = ThemeColour("AccentFillColorDefaultBrush", Color.FromRgb(0x00, 0x5F, 0xB8));
        canvas.Children.Add(new System.Windows.Shapes.Path
        {
            Data = new PathGeometry([figure]),
            Stroke = Frozen(new SolidColorBrush(accent)),
            StrokeThickness = SplashLook.Line,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            RenderTransform = turn,
        });

        var image = new System.Windows.Controls.Image { Source = icon, Width = SplashLook.Icon, Height = SplashLook.Icon };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        Canvas.SetLeft(image, c - SplashLook.Icon / 2);
        Canvas.SetTop(image, c - SplashLook.Icon / 2);
        canvas.Children.Add(image);
        return canvas;
    }

    static System.Windows.Shapes.Path Circle(double cx, double cy, double r, Color? fill, Color? stroke) => new()
    {
        Data = new EllipseGeometry(new Point(cx, cy), r, r),
        Fill = fill is { } f ? Frozen(new SolidColorBrush(f)) : null,
        Stroke = stroke is { } s ? Frozen(new SolidColorBrush(s)) : null,
        StrokeThickness = stroke is null ? 0 : SplashLook.Line,
    };

    static Color ThemeColour(string key, Color fallback) =>
        Theme.Find(key, Brushes.Transparent) is SolidColorBrush { Color: var colour } brush && brush != Brushes.Transparent
            ? colour : fallback;

    /// <summary>The colour's red, green and blue at OPACITY (the theme's own alpha is not kept, as KiteOS's rgba).</summary>
    static Color Colour(Color c, double opacity) => Color.FromArgb((byte)Math.Round(255 * opacity), c.R, c.G, c.B);

    static Brush Frozen(Brush b)
    {
        b.Freeze();
        return b;
    }
}

// The launch splash's measures (KiteOS kite-phone-splash, kite-phone 1.3.10; owner, 2026-12-15: "show loading only
// with app icon"): while the phone starts an app, only its icon on a round backdrop with a ring turning round it,
// and no window around it. Pure numbers here (the tests check them); Win/LaunchSplash.cs draws them.
namespace KitePhone.Core;

public static class SplashLook
{
    /// <summary>The icon, in device-independent pixels (KiteOS ICON).</summary>
    public const double Icon = 96;
    /// <summary>The ring's radius round the icon, and its width (KiteOS RING, LINE).</summary>
    public const double Ring = 62, Line = 3.5;
    /// <summary>The round backdrop, so the icon reads on any window or wallpaper (KiteOS DISC = RING + 9).</summary>
    public const double Disc = Ring + 9;
    /// <summary>Its soft shadow, in rings of one pixel (KiteOS SHADOW).</summary>
    public const int Shadow = 8;
    /// <summary>The square the splash takes: the disc, its shadow and 2 px to spare (KiteOS SIDE).</summary>
    public const double Side = 2 * (Disc + Shadow + 2);
    /// <summary>One turn of the ring, in seconds (KiteOS TURN_S).</summary>
    public const double TurnSeconds = 1.1;
    /// <summary>The turning part of the ring, in radians (KiteOS ARC: 0.6 π).</summary>
    public const double Arc = Math.PI * 0.6;
    /// <summary>The disc in the theme's base colour at 96 %, the ring's track in the text colour at 14 %.</summary>
    public const double DiscOpacity = 0.96, TrackOpacity = 0.14;

    /// <summary>KiteOS frame_ms: 30 frames a second, 15 in Battery saver (power mode "saving"); it is up a second or
    /// two.</summary>
    public static int FrameRate(string? powerMode) => powerMode == "saving" ? 15 : 30;

    /// <summary>The shadow's ring I (SHADOW down to 1): its radius and how dark it is (black at that opacity),
    /// drawn from the outside in, 1.5 px below the disc (KiteOS draw).</summary>
    public static (double Radius, double Opacity) ShadowRing(int i) =>
        (Disc + i, 0.044 * (Shadow - i + 1) / Shadow);

    /// <summary>The turning arc before it turns: from the top of the ring, clockwise by ARC (y grows downwards, as
    /// cairo's angles), round a centre at (CX, CY). The splash turns it round the centre.</summary>
    public static ((double X, double Y) Start, (double X, double Y) End) ArcEnds(double cx, double cy)
    {
        const double from = -Math.PI / 2;
        return ((cx + Ring * Math.Cos(from), cy + Ring * Math.Sin(from)),
                (cx + Ring * Math.Cos(from + Arc), cy + Ring * Math.Sin(from + Arc)));
    }

    /// <summary>Where the splash goes so that the app's window opens centred on its icon (KiteOS: "the app's own
    /// window opens centred on the icon"): the splash's top left, physical pixels, for an app window whose client
    /// area is LEFT, TOP, WIDTH × HEIGHT with a title bar of BAR at its top, and a splash of SIDE pixels.</summary>
    public static (int X, int Y) Origin(int left, int top, int width, int height, int bar, int side)
    {
        int cx = left + width / 2;
        int cy = top + bar + Math.Max(0, height - bar) / 2;
        return (cx - side / 2, cy - side / 2);
    }
}

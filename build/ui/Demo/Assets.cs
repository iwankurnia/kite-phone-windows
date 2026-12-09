// Generated pictures for the demo: app icons, photo thumbnails, a wallpaper (in a temp folder, made once).
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace KitePhone.Demo;

internal static class Assets
{
    public static readonly string Dir = Path.Combine(Path.GetTempPath(), "KitePhoneUiDemo");
    public static string Icon(int i) => Path.Combine(Dir, "icons", $"app{i}.png");
    public static string Thumb(int i) => Path.Combine(Dir, "thumbs", $"t{i}.jpg");
    public static string Wallpaper => Path.Combine(Dir, "wallpaper.jpg");

    public static readonly string[] AppNames =
    [
        "Camera", "Chrome", "Clock", "Contacts", "Calendar", "Gmail", "Maps", "Messages", "Phone", "Photos",
        "Play Store", "Settings", "Spotify", "WhatsApp", "Telegram", "YouTube", "YouTube Music", "Netflix", "TikTok",
        "Instagram", "Files", "Calculator", "Keep Notes", "Drive", "Translate", "Weather", "Banking", "Grab",
        "Gojek", "Tokopedia", "Shopee", "Outlook", "Teams", "Authenticator", "Duolingo", "Strava", "Kindle",
        "Podcasts", "Recorder", "A very long app name that does not fit",
    ];

    static readonly Color[] Colours =
    [
        Color.FromRgb(0xE5, 0x39, 0x35), Color.FromRgb(0x1E, 0x88, 0xE5), Color.FromRgb(0x43, 0xA0, 0x47),
        Color.FromRgb(0xFB, 0x8C, 0x00), Color.FromRgb(0x8E, 0x24, 0xAA), Color.FromRgb(0x00, 0x89, 0x7B),
        Color.FromRgb(0x6D, 0x4C, 0x41), Color.FromRgb(0x39, 0x49, 0xAB), Color.FromRgb(0xD8, 0x1B, 0x60),
        Color.FromRgb(0x00, 0xAC, 0xC1),
    ];

    public static void Make()
    {
        Directory.CreateDirectory(Path.Combine(Dir, "icons"));
        Directory.CreateDirectory(Path.Combine(Dir, "thumbs"));
        var face = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        for (int i = 0; i < AppNames.Length; i++)
        {
            if (File.Exists(Icon(i))) continue;
            if (i % 9 == 8) continue;                      // some apps without an icon: the generic phone icon
            var c = Colours[i % Colours.Length];
            Save(Icon(i), 128, 128, dc =>
            {
                dc.DrawRoundedRectangle(new LinearGradientBrush(c, Darker(c), 45), null, new Rect(4, 4, 120, 120), 30, 30);
                var t = new FormattedText(AppNames[i][..1], CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, 64,
                    Brushes.White, 1.0);
                dc.DrawText(t, new Point(64 - t.Width / 2, 64 - t.Height / 2));
            }, png: true);
        }
        for (int i = 0; i < 500; i++)
        {
            if (File.Exists(Thumb(i))) continue;
            var a = Colours[i % Colours.Length];
            var b = Colours[(i * 7 + 3) % Colours.Length];
            bool tall = i % 3 == 0;
            int w = tall ? 150 : 200, h = tall ? 200 : 150;
            Save(Thumb(i), w, h, dc =>
            {
                dc.DrawRectangle(new LinearGradientBrush(a, b, i * 37 % 360), null, new Rect(0, 0, w, h));
                dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(0x70, 255, 255, 255)), null,
                    new Point(w * (0.25 + i % 5 * 0.12), h * 0.35), 18 + i % 4 * 6, 18 + i % 4 * 6);
                dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(0x50, 0, 0, 0)), null, new Rect(0, h * 0.7, w, h * 0.3));
            }, png: false);
        }
        if (!File.Exists(Wallpaper))
            Save(Wallpaper, 540, 1200, dc =>
            {
                dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(0x0F, 0x2A, 0x5C), Color.FromRgb(0xC0, 0x4A, 0x7A), 70),
                    null, new Rect(0, 0, 540, 1200));
                dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(0x90, 0xFF, 0xD1, 0x80)), null, new Point(380, 420), 150, 150);
                dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(0xB0, 0x10, 0x18, 0x30)), null, new Rect(0, 820, 540, 380));
            }, png: false);
    }

    static Color Darker(Color c) => Color.FromRgb((byte)(c.R * 0.6), (byte)(c.G * 0.6), (byte)(c.B * 0.6));

    static void Save(string path, int w, int h, Action<DrawingContext> draw, bool png)
    {
        var v = new DrawingVisual();
        using (var dc = v.RenderOpen()) draw(dc);
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(v);
        BitmapEncoder enc = png ? new PngBitmapEncoder() : new JpegBitmapEncoder { QualityLevel = 85 };
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var f = File.Create(path);
        enc.Save(f);
    }
}

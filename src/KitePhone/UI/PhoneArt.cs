// KiteOS kite-phone PhoneArt and QRCode, drawn with WPF.
using System.Windows;
using KitePhone.Core;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace KitePhone.UI;

/// <summary>The phone, drawn as Phone Link shows one: a rounded frame and its screen showing the phone's own
/// wallpaper while it is connected (the accent colour until the wallpaper has been read), dark while it is
/// away. A click opens the phone's own screen here.</summary>
internal sealed class PhoneArt : FrameworkElement
{
    public static readonly DependencyProperty FrameBrushProperty = DependencyProperty.Register(
        nameof(FrameBrush), typeof(Brush), typeof(PhoneArt),
        new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty AccentBrushProperty = DependencyProperty.Register(
        nameof(AccentBrush), typeof(Brush), typeof(PhoneArt),
        new FrameworkPropertyMetadata(Brushes.SteelBlue, FrameworkPropertyMetadataOptions.AffectsRender));

    public Brush FrameBrush { get => (Brush)GetValue(FrameBrushProperty); set => SetValue(FrameBrushProperty, value); }
    public Brush AccentBrush { get => (Brush)GetValue(AccentBrushProperty); set => SetValue(AccentBrushProperty, value); }

    // KiteOS: pw, ph = 88, 172 inside a 96 x 176 area
    const double W = 96, H = 180, Pw = 88, Ph = 176, Frame = 16, Screen = 12;

    bool connected;
    BitmapImage? wallpaper;
    (string Path, DateTime Time)? wallpaperFrom;

    public PhoneArt()
    {
        Width = W;
        Height = H;
        HorizontalAlignment = HorizontalAlignment.Center;
        SetResourceReference(FrameBrushProperty, "TextFillColorPrimaryBrush");
        SetResourceReference(AccentBrushProperty, "AccentFillColorDefaultBrush");
        Focusable = false;
    }

    public bool Connected
    {
        get => connected;
        set
        {
            if (value == connected) return;
            connected = value;
            Cursor = value ? Cursors.Hand : null;
            InvalidateVisual();
        }
    }

    /// <summary>KiteOS PhoneArt.set_wallpaper: read again only when the file changed.</summary>
    public void SetWallpaper(string path)
    {
        (string, DateTime)? key = null;
        try
        {
            if (!string.IsNullOrEmpty(path) && File.Exists(path)) key = (path, File.GetLastWriteTimeUtc(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        if (Nullable.Equals(key, wallpaperFrom)) return;
        wallpaperFrom = key;
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleY;
        wallpaper = key is { } k ? Images.Decode(k.Item1, (int)(Ph * 2 * Math.Max(1, scale)), shortSideIsWidth: false) : null;
        InvalidateVisual();
    }

    static Geometry Rounded(Rect r, double radius) => new RectangleGeometry(r, radius, radius);

    protected override void OnRender(DrawingContext dc)
    {
        double x = (ActualWidth - Pw) / 2, y = (ActualHeight - Ph) / 2;
        var frameColour = (FrameBrush as SolidColorBrush)?.Color ?? Colors.Gray;
        var frame = new SolidColorBrush(Color.FromArgb((byte)(0.85 * frameColour.A), frameColour.R, frameColour.G, frameColour.B));
        dc.DrawGeometry(frame, null, Rounded(new Rect(x, y, Pw, Ph), Frame));             // the frame
        var screen = new Rect(x + 4, y + 4, Pw - 8, Ph - 8);                            // the screen
        var screenShape = Rounded(screen, Screen);
        if (connected && wallpaper is not null)
        {
            // the wallpaper fills the screen, its middle shown (as the phone's home screen shows it)
            double k = Math.Max(screen.Width / wallpaper.Width, screen.Height / wallpaper.Height);
            double w = wallpaper.Width * k, h = wallpaper.Height * k;
            dc.PushClip(screenShape);
            dc.DrawImage(wallpaper, new Rect(screen.X + (screen.Width - w) / 2, screen.Y + (screen.Height - h) / 2, w, h));
            dc.Pop();
        }
        else if (connected)
        {
            var a = (AccentBrush as SolidColorBrush)?.Color ?? Colors.SteelBlue;
            var dark = Color.FromRgb((byte)(a.R * 0.55), (byte)(a.G * 0.55), (byte)(a.B * 0.75));
            dc.DrawGeometry(new LinearGradientBrush(a, dark, new Point(0, 0), new Point(1, 1)), null, screenShape);
        }
        else
        {
            dc.DrawGeometry(new SolidColorBrush(Color.FromRgb(0x29, 0x29, 0x2E)), null, screenShape);
        }
        // the camera
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(0xD9, 0, 0, 0)), null, new Point(x + Pw / 2, y + 12), 2.8, 2.8);
    }
}

/// <summary>The pairing QR code: black on white even in dark mode (phones read dark on light), with a quiet zone
/// (KiteOS QRCode, border=2 modules; Windows uses four for cameras that need more).</summary>
internal sealed class QrView : FrameworkElement
{
    bool[,]? matrix;
    const int Quiet = 4;

    public QrView()
    {
        Width = 232;
        Height = 232;
        HorizontalAlignment = HorizontalAlignment.Center;
        SnapsToDevicePixels = true;
    }

    public void ShowText(string text)
    {
        bool[,]? m = null;
        if (!string.IsNullOrEmpty(text))
        {
            try { m = KitePhone.Agent.QrCode.Encode(text); }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException) { m = null; }
        }
        matrix = m;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (matrix is null) return;
        int n = matrix.GetLength(0) + 2 * Quiet;
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        // whole device pixels per module, so the code stays crisp
        double cell = Math.Floor(Math.Min(ActualWidth, ActualHeight) * scale / n) / scale;
        if (cell <= 0) return;
        double ox = Math.Round((ActualWidth - cell * n) / 2 * scale) / scale;
        double oy = Math.Round((ActualHeight - cell * n) / 2 * scale) / scale;
        dc.DrawRectangle(Brushes.White, null, new Rect(ox, oy, cell * n, cell * n));
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            for (int y = 0; y < matrix.GetLength(0); y++)
                for (int x = 0; x < matrix.GetLength(1); x++)
                {
                    if (!matrix[y, x]) continue;
                    double px = ox + (x + Quiet) * cell, py = oy + (y + Quiet) * cell;
                    ctx.BeginFigure(new Point(px, py), true, true);
                    ctx.LineTo(new Point(px + cell, py), false, false);
                    ctx.LineTo(new Point(px + cell, py + cell), false, false);
                    ctx.LineTo(new Point(px, py + cell), false, false);
                }
        }
        g.Freeze();
        dc.DrawGeometry(Brushes.Black, null, g);
    }
}

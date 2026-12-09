// Pictures for the Phone window: app icons, the wallpaper, photo thumbnails. Always read whole into memory
// (BitmapCacheOption.OnLoad) so no file stays locked, decoded at the size shown, and frozen so a
// background thread may decode them (KiteOS: GdkPixbuf.new_from_file_at_size).
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace KitePhone.UI;

internal static class Images
{
    // app icons: few and small, kept while the window lives; keyed by path, size and the file's time
    static readonly Dictionary<string, ImageSource?> icons = [];

    /// <summary>A picture decoded to about PX pixels on its short side; null if it cannot be read.</summary>
    public static BitmapImage? Decode(string path, int px, bool shortSideIsWidth = true)
    {
        try
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bi.UriSource = new Uri(path, UriKind.Absolute);
            if (px > 0)
            {
                if (shortSideIsWidth) bi.DecodePixelWidth = px;
                else bi.DecodePixelHeight = px;
            }
            bi.EndInit();
            bi.Freeze();
            return bi;
        }
        catch (Exception e) when (e is IOException or NotSupportedException or UnauthorizedAccessException
                                      or ArgumentException or InvalidOperationException or FileFormatException)
        {
            return null;
        }
    }

    /// <summary>An app icon (a square PNG) for SIZE device-independent pixels, sharp on this screen.</summary>
    public static ImageSource? Icon(string path, double size, Visual? on = null)
    {
        if (string.IsNullOrEmpty(path)) return null;
        double scale = on is not null ? VisualTreeHelper.GetDpi(on).DpiScaleX : 1.0;
        int px = (int)Math.Ceiling(size * Math.Max(1.0, scale));
        DateTime stamp;
        try { stamp = File.GetLastWriteTimeUtc(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
        string key = $"{path}|{px}|{stamp.Ticks}";
        if (icons.TryGetValue(key, out var got)) return got;
        var img = Decode(path, px);
        if (icons.Count > 2000) icons.Clear();
        icons[key] = img;
        return img;
    }

    static ImageSource? phone;

    /// <summary>The generic phone icon (KiteOS "phone" theme icon) for apps without their own.</summary>
    public static ImageSource GenericPhone => phone ??= MakePhone();

    static DrawingImage MakePhone()
    {
        // a rounded tile in a neutral grey (readable on light and dark) with a phone drawn on it
        var group = new DrawingGroup();
        var tile = new SolidColorBrush(Color.FromRgb(0x6E, 0x7B, 0x8B));
        tile.Freeze();
        group.Children.Add(new GeometryDrawing(tile, null, new RectangleGeometry(new Rect(0, 0, 48, 48), 11, 11)));
        var white = new Pen(Brushes.White, 2.4);
        white.Freeze();
        group.Children.Add(new GeometryDrawing(null, white, new RectangleGeometry(new Rect(16, 9, 16, 30), 3.5, 3.5)));
        group.Children.Add(new GeometryDrawing(Brushes.White, null, new EllipseGeometry(new Point(24, 34.5), 1.4, 1.4)));
        group.Freeze();
        var d = new DrawingImage(group);
        d.Freeze();
        return d;
    }
}

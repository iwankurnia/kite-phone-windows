// Pictures for the Windows integration: app icons loaded without locking their files, resized copies, the
// generic phone icon (KiteOS's "phone" icon), and an ICO writer (PNG-compressed entries) for shortcuts,
// window relaunch icons and toasts. WPF imaging only; call on the UI thread (RenderTargetBitmap needs STA).
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using KitePhone.Core;

namespace KitePhone.Win;

internal static class Images
{
    public static readonly FontFamily Glyphs = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    /// <summary>A PNG or JPEG read into memory (the file stays free to be replaced), or null.</summary>
    public static BitmapSource? Load(string? path, int decodeWidth = 0)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
            return null;
        try
        {
            var bytes = File.ReadAllBytes(path);
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            if (decodeWidth > 0)
                img.DecodePixelWidth = decodeWidth;
            img.StreamSource = new MemoryStream(bytes);
            img.EndInit();
            img.Freeze();
            return img;
        }
        catch (Exception e) when (e is IOException or NotSupportedException or ArgumentException
                                      or InvalidOperationException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>A square copy SIZE pixels wide, high-quality scaled, aspect kept, centred.</summary>
    public static BitmapSource Resize(BitmapSource src, int size)
    {
        var dv = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.HighQuality);
        using (var dc = dv.RenderOpen())
        {
            double w = src.PixelWidth, h = src.PixelHeight;
            double k = size / Math.Max(w, h);
            double dw = w * k, dh = h * k;
            dc.DrawImage(src, new Rect((size - dw) / 2, (size - dh) / 2, dw, dh));
        }
        var rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        return rtb;
    }

    /// <summary>One Segoe Fluent Icons glyph as a bitmap (SIZE px square), optionally on a rounded tile.</summary>
    public static BitmapSource Glyph(string glyph, int size, Color fg, Color? tile = null, double glyphScale = 0.62)
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            if (tile is { } t)
            {
                double r = size * 0.22;
                dc.DrawRoundedRectangle(new SolidColorBrush(t), null, new Rect(0, 0, size, size), r, r);
            }
            var ft = new FormattedText(glyph, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(Glyphs, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
                size * glyphScale, new SolidColorBrush(fg), 1.0);
            dc.DrawText(ft, new Point((size - ft.Width) / 2, (size - ft.Height) / 2));
        }
        var rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        return rtb;
    }

    public const string PhoneGlyph = "\uE8EA";
    /// <summary>The generic phone icon (an app without a picture of its own, the phone's screen).</summary>
    public static readonly Color PhoneTile = Color.FromRgb(0x33, 0x6E, 0xD6);

    static BitmapSource? genericPhone;
    public static BitmapSource GenericPhone => genericPhone ??= Glyph(PhoneGlyph, 128, Colors.White, PhoneTile);

    /// <summary>The app's picture, or the generic phone icon.</summary>
    public static BitmapSource AppIcon(string? png) => Load(png) ?? GenericPhone;

    public static byte[] Png(BitmapSource src)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(src));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    static readonly int[] IcoSizes = [256, 48, 32, 16];

    /// <summary>Writes an .ico with PNG-compressed 256/48/32/16 entries (atomically).</summary>
    public static void WriteIco(BitmapSource src, string path)
    {
        var pngs = IcoSizes.Select(s => Png(Resize(src, s))).ToArray();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write))
        using (var w = new BinaryWriter(f))
        {
            w.Write((ushort)0);                 // reserved
            w.Write((ushort)1);                 // icon
            w.Write((ushort)pngs.Length);
            int offset = 6 + 16 * pngs.Length;
            for (int i = 0; i < pngs.Length; i++)
            {
                int s = IcoSizes[i];
                w.Write((byte)(s >= 256 ? 0 : s));
                w.Write((byte)(s >= 256 ? 0 : s));
                w.Write((byte)0);               // colours
                w.Write((byte)0);
                w.Write((ushort)1);             // planes
                w.Write((ushort)32);            // bits per pixel
                w.Write(pngs[i].Length);
                w.Write(offset);
                offset += pngs[i].Length;
            }
            foreach (var p in pngs)
                w.Write(p);
        }
        File.Move(tmp, path, true);
    }

    /// <summary>PNG → ICO, reused while the .ico is newer than the PNG; the generic phone icon when the
    /// PNG is missing or unreadable. Returns the .ico path ("" if it could not be written).</summary>
    public static string IcoFrom(string? png, string ico)
    {
        try
        {
            bool havePng = !string.IsNullOrEmpty(png) && File.Exists(png);
            if (File.Exists(ico) && (!havePng || File.GetLastWriteTimeUtc(ico) >= File.GetLastWriteTimeUtc(png!)))
                return ico;
            WriteIco(havePng ? (Load(png) ?? GenericPhone) : GenericPhone, ico);
            return ico;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return File.Exists(ico) ? ico : "";
        }
    }

    /// <summary>The generic phone icon as an .ico (shared by every phone).</summary>
    public static string GenericPhoneIco() => IcoFrom(null, Path.Combine(Paths.Home, "icons", "phone.ico"));
}

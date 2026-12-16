// Small builders for the Phone window (KiteOS kiteui: label, pill_button, round_button, Card, Row, banner,
// pill_group, search_entry). Colours only from the Fluent theme's resources, so light, dark and the accent
// colour follow Windows; text sizes follow Windows' "Text size" setting (Ui.TextScale).
using System.Windows;
using KitePhone.Core;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace KitePhone.UI;

/// <summary>KiteOS kite-phone's words (STATE_WORDS, PAIR_WORDS, OTHER_WORDS).</summary>
internal static class Words
{
    // KiteOS kite-phone STATE_WORDS
    public static readonly IReadOnlyDictionary<string, string> States = new Dictionary<string, string>
    {
        ["device"] = "Connected", ["away"] = "Not connected", ["offline"] = "Connecting",
        ["unauthorized"] = "Waiting for the phone to allow this computer", ["connecting"] = "Connecting",
        ["authorizing"] = "Connecting",
    };

    // KiteOS kite-phone PAIR_WORDS
    public static readonly IReadOnlyDictionary<string, string> Pairing = new Dictionary<string, string>
    {
        ["waiting"] = "Waiting for the phone to scan the code...",
        ["pairing"] = "Pairing...",
        ["connecting"] = "Paired. Connecting...",
        ["done"] = "Paired.",
    };

    // KiteOS kite-phone OTHER_WORDS
    public static readonly IReadOnlyDictionary<string, string> Other = new Dictionary<string, string>
    {
        ["unauthorized"] = "A phone is plugged in. Allow USB debugging on its screen.",
        ["no-permissions"] = "A phone is plugged in, but this computer may not use it. Unplug it and plug it in again.",
        ["second-phone"] = "Another phone is connected. KiteOS works with one phone at a time: forget the paired " +
                           "phone first to use this one.",
    };

    public static string State(string state) => States.TryGetValue(state, out var w) ? w : state;

    /// <summary>KiteOS library.human_size: 1000-based, "12.3 MB", "512 bytes".</summary>
    public static string Size(long? bytes)
    {
        if (bytes is not { } n0) return "";
        double n = n0;
        foreach (var unit in new[] { "bytes", "KB", "MB", "GB" })
        {
            if (n < 1000 || unit == "GB")
                return unit == "bytes" ? $"{(long)n} {unit}" : n.ToString("0.#", System.Globalization.CultureInfo.CurrentCulture) + " " + unit;
            n /= 1000.0;
        }
        return "";
    }

    /// <summary>KiteOS library.app_size: its own size and data (usage access), else its APK size.</summary>
    public static long AppSize(PackageInfo a) => a.AppBytes > 0 || a.DataBytes > 0 ? a.AppBytes + a.DataBytes : 0;

    /// <summary>KiteOS library.removable: apps a person installed, and updates of the phone's own.</summary>
    public static bool Removable(PackageInfo a) => !a.System || a.UpdatedSystem;

    // KiteOS adb.valid_address: ip:port typed by a person
    public static bool ValidAddress(string address)
    {
        var m = System.Text.RegularExpressions.Regex.Match(address ?? "",
            @"^(\d{1,3})\.(\d{1,3})\.(\d{1,3})\.(\d{1,3}):(\d{1,5})$");
        if (!m.Success) return false;
        for (int i = 1; i <= 4; i++)
            if (int.Parse(m.Groups[i].Value) > 255) return false;
        int port = int.Parse(m.Groups[5].Value);
        return port > 0 && port <= 65535;
    }

    public const string BadAddress = "Type the address as the phone shows it, like 192.168.1.20:37123.";
    public const string BadCode = "The pairing code is the six digits the phone shows.";
}

internal enum TextKind { Body, Strong, Muted, Caption, Title, PageTitle, Section }

internal enum ButtonKind { Standard, Accent, Flat, Danger }

internal static class Ui
{
    /// <summary>Windows' "Text size" (Settings > Accessibility), 1.0 to 2.25; the demo can force it.</summary>
    public static double TextScale { get; set; } = ReadTextScale();

    static double ReadTextScale()
    {
        try { return Math.Clamp(new global::Windows.UI.ViewManagement.UISettings().TextScaleFactor, 1.0, 2.25); }
        catch { return 1.0; }
    }

    public static double Px(double size) => Math.Round(size * TextScale, 1);

    public static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    // Segoe Fluent Icons code points (checked against the font, 2026-12-09)
    public const string GPhone = "", GRefresh = "", GSearch = "", GSettings = "",
        GBack = "", GUp = "", GChevronDown = "", GClose = "", GMore = "",
        GFolder = "", GFile = "", GSave = "", GSend = "", GAdd = "",
        GNewFolder = "", GDelete = "", GOpen = "", GRename = "", GStop = "",
        GPicture = "", GVideo = "", GMusic = "", GZip = "", GWarning = "",
        GInfo = "", GError = "", GPackage = "", GApps = "", GCheck = "",
        GRing = "", GVibrate = "", GMute = "", GPrevious = "", GPlay = "",
        GPause = "", GNext = "", GWifiOff = "", GBatteryUnknown = "", GDownload = "",
        GGauge = "\uEC4A", GSdCard = "\uE7F1", GUsb = "\uE88E";

    // KiteOS status.wifi_icon / mobile_icon / battery_icon, as Segoe Fluent glyphs
    public static string WifiGlyph(PhoneStatus? st)
    {
        if (st is null || string.IsNullOrEmpty(st.Wifi)) return GWifiOff;
        return Math.Clamp(st.WifiBars ?? 0, 0, 4) switch { 0 or 1 => "", 2 => "", 3 => "", _ => "" };
    }

    public static string MobileGlyph(PhoneStatus? st)
    {
        int bars = st is not null && !string.IsNullOrEmpty(st.Mobile) ? Math.Clamp(st.MobileBars ?? 0, 0, 4) : 0;
        return char.ConvertFromUtf32(0xE86C + bars);
    }

    public static string BatteryGlyph(PhoneStatus? st)
    {
        if (st?.Battery is not { } level) return GBatteryUnknown;
        int step = Math.Min(10, (int)Math.Round(level / 10.0, MidpointRounding.ToEven));
        if (st.Charging) return step >= 9 ? "" : char.ConvertFromUtf32(0xE85A + step);
        return step >= 10 ? "" : char.ConvertFromUtf32(0xE850 + step);
    }

    public static T Themed<T>(this T fe, DependencyProperty dp, string key) where T : FrameworkElement
    {
        fe.SetResourceReference(dp, key);
        return fe;
    }

    public static TextBlock Glyph(string glyph, double size = 16, string brush = "TextFillColorPrimaryBrush")
    {
        var t = new TextBlock
        {
            Text = glyph, FontFamily = IconFont, FontSize = Px(size), VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return t;
    }

    public static TextBlock Text(string text, TextKind kind = TextKind.Body, bool wrap = false)
    {
        var t = new TextBlock { Text = text, TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap };
        string brush = "TextFillColorPrimaryBrush";
        switch (kind)
        {
            case TextKind.Body: t.FontSize = Px(14); break;
            case TextKind.Strong: t.FontSize = Px(14); t.FontWeight = FontWeights.SemiBold; break;
            case TextKind.Muted: t.FontSize = Px(13); brush = "TextFillColorSecondaryBrush"; break;
            case TextKind.Caption: t.FontSize = Px(12); brush = "TextFillColorSecondaryBrush"; break;
            case TextKind.Title: t.FontSize = Px(20); t.FontWeight = FontWeights.SemiBold; break;
            case TextKind.PageTitle: t.FontSize = Px(28); t.FontWeight = FontWeights.SemiBold; break;
            case TextKind.Section:
                t.FontSize = Px(14); t.FontWeight = FontWeights.SemiBold; t.Margin = new Thickness(2, 18, 0, 6); break;
        }
        if (!wrap) t.TextTrimming = TextTrimming.CharacterEllipsis;
        t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return t;
    }

    /// <summary>The content of a button: an icon and words (either may be missing).</summary>
    public static object ButtonContent(string? text, string? glyph, double glyphSize = 14)
    {
        if (glyph is null) return new TextBlock { Text = text, FontSize = Px(14) };
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        var g = new TextBlock
        {
            Text = glyph, FontFamily = IconFont, FontSize = Px(glyphSize), VerticalAlignment = VerticalAlignment.Center,
        };
        sp.Children.Add(g);
        if (!string.IsNullOrEmpty(text))
            sp.Children.Add(new TextBlock
            {
                Text = text, FontSize = Px(14), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            });
        return sp;
    }

    /// <summary>Sets a button's words, keeping its icon.</summary>
    public static void SetButtonText(Button b, string text)
    {
        if (b.Content is Panel p && p.Children.OfType<TextBlock>().FirstOrDefault(t => t.FontFamily != IconFont) is { } words)
            words.Text = text;
        else if (b.Content is TextBlock tb && tb.FontFamily != IconFont) tb.Text = text;
        else b.Content = text;
    }

    /// <summary>Sets a button's icon, keeping its words.</summary>
    public static void SetButtonGlyph(ButtonBase b, string glyph)
    {
        if (b.Content is Panel p && p.Children.OfType<TextBlock>().FirstOrDefault(t => t.FontFamily == IconFont) is { } icon)
            icon.Text = glyph;
        else if (b.Content is TextBlock tb && tb.FontFamily == IconFont) tb.Text = glyph;
    }

    public static Button Button(string text, string? glyph = null, ButtonKind kind = ButtonKind.Standard,
        RoutedEventHandler? click = null)
    {
        var b = new Button { Content = ButtonContent(text, glyph), MinHeight = Px(32) };
        switch (kind)
        {
            case ButtonKind.Accent: b.SetResourceReference(FrameworkElement.StyleProperty, "AccentButtonStyle"); break;
            case ButtonKind.Flat: b.SetResourceReference(FrameworkElement.StyleProperty, "KiteFlatButton"); break;
            case ButtonKind.Danger:
                b.Loaded += (_, _) =>
                {
                    if (b.TryFindResource(typeof(Button)) is Style baseStyle && b.Tag as string != "danger")
                    {
                        b.Tag = "danger";
                        var s = new Style(typeof(Button), baseStyle);
                        s.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("SystemFillColorCriticalBrush")));
                        // dark words on the light red of dark mode, white on the deep red of light mode
                        s.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("TextOnAccentFillColorPrimaryBrush")));
                        s.Setters.Add(new Setter(Control.BorderBrushProperty, Brushes.Transparent));
                        b.Style = s;
                        // the words carry their own colour, as the base template sets its own on the content
                        var words = b.Content is Panel p ? p.Children.OfType<TextBlock>() : b.Content is TextBlock one ? [one] : [];
                        foreach (var t in words)
                            t.SetResourceReference(TextBlock.ForegroundProperty, "TextOnAccentFillColorPrimaryBrush");
                    }
                };
                break;
        }
        if (click is not null) b.Click += click;
        return b;
    }

    public static Button RoundButton(string glyph, string tip, RoutedEventHandler? click = null, double size = 14)
    {
        var b = new Button
        {
            Content = new TextBlock { Text = glyph, FontFamily = IconFont, FontSize = Px(size) },
            ToolTip = tip, Width = Px(32), Height = Px(32),
        };
        AutomationName(b, tip);
        b.SetResourceReference(FrameworkElement.StyleProperty, "KiteRoundButton");
        b.Width = Px(32);
        b.Height = Px(32);
        if (click is not null) b.Click += click;
        return b;
    }

    public static void AutomationName(DependencyObject d, string name) =>
        System.Windows.Automation.AutomationProperties.SetName(d, name);

    public static Border Card(UIElement? child = null, Thickness? padding = null)
    {
        var b = new Border { Child = child, Padding = padding ?? new Thickness(0) };
        b.SetResourceReference(FrameworkElement.StyleProperty, "KiteCard");
        return b;
    }

    public static CheckBox Switch(string name)
    {
        var c = new CheckBox();
        c.SetResourceReference(FrameworkElement.StyleProperty, "KiteSwitch");
        AutomationName(c, name);
        return c;
    }

    /// <summary>A template whose whole visual is one element of type T (it builds itself and follows its
    /// DataContext), so lists virtualise and recycle without XAML templates.</summary>
    public static DataTemplate TemplateOf<T>() where T : FrameworkElement =>
        new() { VisualTree = new FrameworkElementFactory(typeof(T)) };

    /// <summary>A spinning icon while ON (only then: no animation runs otherwise; KiteOS pages.scanning).</summary>
    public static void Spin(FrameworkElement icon, bool on)
    {
        if (icon.RenderTransform is not RotateTransform rt)
        {
            if (!on) return;
            icon.RenderTransformOrigin = new Point(0.5, 0.5);
            icon.RenderTransform = rt = new RotateTransform();
        }
        if (on)
        {
            if (icon.Tag as string == "spinning") return;
            icon.Tag = "spinning";
            rt.BeginAnimation(RotateTransform.AngleProperty,
                new DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.9)) { RepeatBehavior = RepeatBehavior.Forever });
        }
        else if (icon.Tag as string == "spinning")
        {
            icon.Tag = null;
            rt.BeginAnimation(RotateTransform.AngleProperty, null);
            rt.Angle = 0;
        }
    }

    public static T? Ancestor<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d is not null and not T)
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as T;
    }

    public static string When(long unixSeconds, bool shortMonth) =>
        unixSeconds <= 0 ? "" : DateTimeOffset.FromUnixTimeSeconds(unixSeconds).LocalDateTime
            .ToString(shortMonth ? "d MMM yyyy, HH:mm" : "d MMMM yyyy, HH:mm");
}

/// <summary>A row of a card: icon, title, subtitle, control (KiteOS kiteui.Row).</summary>
internal sealed class RowView : Grid
{
    public TextBlock Title { get; }
    public TextBlock Subtitle { get; }

    public RowView(string title, string subtitle, UIElement? icon = null, UIElement? control = null)
    {
        MinHeight = Ui.Px(56);
        Margin = new Thickness(16, 8, 12, 8);
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (icon is FrameworkElement fi)
        {
            fi.Margin = new Thickness(0, 0, 14, 0);
            fi.VerticalAlignment = VerticalAlignment.Center;
            Children.Add(fi);
        }
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        Title = Ui.Text(title, TextKind.Body);
        Subtitle = Ui.Text(subtitle, TextKind.Caption, wrap: true);
        Subtitle.Visibility = string.IsNullOrEmpty(subtitle) ? Visibility.Collapsed : Visibility.Visible;
        words.Children.Add(Title);
        words.Children.Add(Subtitle);
        SetColumn(words, 1);
        Children.Add(words);
        if (control is FrameworkElement fc)
        {
            fc.Margin = new Thickness(12, 0, 0, 0);
            fc.VerticalAlignment = VerticalAlignment.Center;
            SetColumn(fc, 2);
            Children.Add(fc);
        }
    }

    public void SetSubtitle(string text)
    {
        Subtitle.Text = text;
        Subtitle.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }
}

/// <summary>A card of rows with lines between them (KiteOS kiteui.Card).</summary>
internal sealed class CardList : Border
{
    readonly StackPanel rows = new();

    public CardList()
    {
        SetResourceReference(StyleProperty, "KiteCard");
        Child = rows;
    }

    public T Add<T>(T row) where T : UIElement
    {
        if (rows.Children.Count > 0)
        {
            var line = new Border { Height = 1 };
            line.SetResourceReference(BackgroundProperty, "CardStrokeColorDefaultBrush");
            rows.Children.Add(line);
        }
        rows.Children.Add(row);
        return row;
    }

    public void SetRowVisible(UIElement row, bool on)
    {
        int i = rows.Children.IndexOf(row);
        if (i < 0) return;
        row.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (i > 0) rows.Children[i - 1].Visibility = row.Visibility;
    }

    public void Clear() => rows.Children.Clear();
}

/// <summary>A pill group (KiteOS kiteui.pill_group): one choice of several, in a soft pill.</summary>
internal sealed class PillGroup : Border
{
    readonly Dictionary<string, RadioButton> buttons = [];
    bool quiet;
    public event Action<string>? Changed;
    public string ActiveId { get; private set; }

    public PillGroup(IEnumerable<(string Id, string Label)> items, string? active = null, string? name = null)
    {
        SetResourceReference(StyleProperty, "KiteSoftPill");
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        string group = "pill" + Guid.NewGuid().ToString("N");
        foreach (var (id, label) in items)
        {
            var rb = new RadioButton { Content = new TextBlock { Text = label, FontSize = Ui.Px(14) }, GroupName = group };
            rb.SetResourceReference(StyleProperty, "KitePillSegment");
            rb.Checked += (_, _) =>
            {
                ActiveId = id;
                if (!quiet) Changed?.Invoke(id);
            };
            buttons[id] = rb;
            row.Children.Add(rb);
        }
        if (name is not null) Ui.AutomationName(this, name);
        Child = row;
        ActiveId = active ?? buttons.Keys.First();
        Select(ActiveId);
    }

    /// <summary>Chooses ID without raising Changed.</summary>
    public void Select(string id)
    {
        if (!buttons.TryGetValue(id, out var rb)) return;
        quiet = true;
        rb.IsChecked = true;
        ActiveId = id;
        quiet = false;
    }
}

/// <summary>A search box with its icon and placeholder (KiteOS kiteui.search_entry).</summary>
internal sealed class SearchBox : Grid
{
    public TextBox Box { get; } = new();
    public event Action? Changed;
    public string Term => Box.Text.Trim();

    public SearchBox(string placeholder, double width = 220)
    {
        Width = Ui.Px(width);
        VerticalAlignment = VerticalAlignment.Center;
        Box.Padding = new Thickness(Ui.Px(30), Box.Padding.Top, 8, Box.Padding.Bottom);
        Box.FontSize = Ui.Px(14);
        Ui.AutomationName(Box, placeholder);
        var hint = Ui.Text(placeholder, TextKind.Body);
        hint.SetResourceReference(TextBlock.ForegroundProperty, "TextControlPlaceholderForeground");
        hint.IsHitTestVisible = false;
        hint.VerticalAlignment = VerticalAlignment.Center;
        hint.Margin = new Thickness(Ui.Px(32), 0, 8, 0);
        var icon = Ui.Glyph(Ui.GSearch, 13, "TextFillColorSecondaryBrush");
        icon.HorizontalAlignment = HorizontalAlignment.Left;
        icon.Margin = new Thickness(11, 0, 0, 0);
        icon.IsHitTestVisible = false;
        Children.Add(Box);
        Children.Add(hint);
        Children.Add(icon);
        Box.TextChanged += (_, _) =>
        {
            hint.Visibility = Box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            Changed?.Invoke();
        };
        Box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && Box.Text.Length > 0) { Box.Clear(); e.Handled = true; }
        };
    }
}

/// <summary>A banner (KiteOS kiteui.banner): warning, error or a plain note, optionally closable.</summary>
internal sealed class Banner : Border
{
    public string Text { get; }
    /// <summary>"... is not connected": goes by itself once the phone is back (KiteOS show_banner kite_away).</summary>
    public bool Away { get; init; }

    public Banner(string text, string? kind, Action? close = null)
    {
        Text = text;
        CornerRadius = new CornerRadius(6);
        BorderThickness = new Thickness(1);
        Padding = new Thickness(14, 10, close is null ? 14 : 6, 10);
        Margin = new Thickness(0, 8, 0, 0);
        SetResourceReference(BorderBrushProperty, "InfoBarBorderBrush");
        var (bg, glyph, iconBrush) = kind switch
        {
            "warning" => ("InfoBarWarningSeverityBackgroundBrush", Ui.GWarning, "SystemFillColorCautionBrush"),
            "error" => ("InfoBarErrorSeverityBackgroundBrush", Ui.GError, "SystemFillColorCriticalBrush"),
            _ => ("InfoBarInformationalSeverityBackgroundBrush", Ui.GInfo, "AccentFillColorDefaultBrush"),
        };
        SetResourceReference(BackgroundProperty, bg);
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = Ui.Glyph(glyph, 16, iconBrush);
        icon.VerticalAlignment = VerticalAlignment.Top;
        icon.Margin = new Thickness(0, 2, 12, 0);
        g.Children.Add(icon);
        var words = Ui.Text(text, TextKind.Body, wrap: true);
        words.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(words, 1);
        g.Children.Add(words);
        if (close is not null)
        {
            var x = Ui.RoundButton(Ui.GClose, "Close", (_, _) => close(), 12);
            x.VerticalAlignment = VerticalAlignment.Top;
            x.Margin = new Thickness(8, -4, 0, -4);
            Grid.SetColumn(x, 2);
            g.Children.Add(x);
        }
        Child = g;
    }
}

/// <summary>
/// A capsule's corner radius: half the element's height. WPF, unlike CSS, does not cap a large radius at half
/// the height but scales the corners into an ellipse, so pills bind their CornerRadius to ActualHeight via this.
/// </summary>
public sealed class PillRadius : System.Windows.Data.IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        new CornerRadius(value is double h && h > 0 ? h / 2 : 0);

    public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        throw new NotSupportedException();

    /// <summary>Keeps a border built in code a capsule as its height changes.</summary>
    public static void Keep(Border border) =>
        border.SizeChanged += (_, e) => border.CornerRadius = new CornerRadius(e.NewSize.Height / 2);
}

/// <summary>
/// Two parts on one row, LEFT at the start and RIGHT at the end; when both do not fit side by side (a narrow
/// window, large text) RIGHT moves to a line of its own under LEFT, like the page head's buttons, so nothing
/// overlaps or is cut.
/// </summary>
internal sealed class FitRow : Grid
{
    const double Gap = 12;
    readonly FrameworkElement left, right;
    bool below;

    public FitRow(FrameworkElement left, FrameworkElement right)
    {
        this.left = left;
        this.right = right;
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        left.HorizontalAlignment = HorizontalAlignment.Left;
        left.VerticalAlignment = VerticalAlignment.Center;
        right.VerticalAlignment = VerticalAlignment.Center;
        Children.Add(left);
        Children.Add(right);
        Place(false);
        SizeChanged += (_, _) => Fit();
        right.SizeChanged += (_, _) => Fit();
    }

    /// <summary>The width a part wants, unclipped: a row of things (a horizontal StackPanel measures its children
    /// without a width limit) is the sum of theirs; a part with a set width is that width.</summary>
    static double Natural(FrameworkElement e) => e switch
    {
        StackPanel { Orientation: Orientation.Horizontal } p =>
            p.Children.OfType<UIElement>().Where(c => c.Visibility != Visibility.Collapsed).Sum(c => c.DesiredSize.Width),
        _ when !double.IsNaN(e.Width) => e.Width + e.Margin.Left + e.Margin.Right,
        _ => e.DesiredSize.Width,
    };

    void Fit()
    {
        if (ActualWidth <= 0) return;
        bool want = Natural(left) + Gap + Natural(right) > ActualWidth;
        if (want != below) Place(want);
    }

    void Place(bool under)
    {
        below = under;
        SetRow(right, under ? 1 : 0);
        SetColumn(right, under ? 0 : 1);
        SetColumnSpan(right, under ? 2 : 1);
        right.HorizontalAlignment = under ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        right.Margin = new Thickness(under ? 0 : Gap, under ? 8 : 0, 0, 0);
    }
}

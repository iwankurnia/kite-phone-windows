// The Windows 11 look for the frames, the tray flyout and its dialog, from the Fluent theme's resources
// (Application.ThemeMode = System is set by the composition root). Every brush has a fallback, so a key
// missing from the theme never leaves a control without a colour.
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace KitePhone.Win;

internal static class Theme
{
    /// <summary>Sets PROPERTY to the theme resource KEY (following theme changes), or FALLBACK without it.</summary>
    public static T Bind<T>(this T e, DependencyProperty property, string key, Brush fallback) where T : FrameworkElement
    {
        e.SetValue(property, fallback);
        if (Application.Current?.TryFindResource(key) is Brush)
            e.SetResourceReference(property, key);
        return e;
    }

    public static Brush Find(string key, Brush fallback) =>
        Application.Current?.TryFindResource(key) as Brush ?? fallback;

    public static bool IsDark
    {
        get
        {
            if (Application.Current?.TryFindResource("ApplicationBackgroundColor") is Color c)
                return c.R + c.G + c.B < 384;
            return !SystemUsesLightTheme(apps: true);
        }
    }

    /// <summary>HKCU Personalize: AppsUseLightTheme / SystemUsesLightTheme (the taskbar's).</summary>
    public static bool SystemUsesLightTheme(bool apps = false)
    {
        try
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue(apps ? "AppsUseLightTheme" : "SystemUsesLightTheme") is int v && v != 0;
        }
        catch (Exception e) when (e is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static TextBlock GlyphText(string glyph, double size = 16) => new()
    {
        Text = glyph,
        FontFamily = Images.Glyphs,
        FontSize = size,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    static readonly Dictionary<string, object> parsed = [];

    static T Parse<T>(string name, string xaml)
    {
        if (!parsed.TryGetValue(name, out var o))
        {
            const string ns = "xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
                              "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'";
            o = XamlReader.Parse(xaml.Replace("NS", ns));
            parsed[name] = o;
        }
        return (T)o;
    }

    // Brushes for the templates below, with fallbacks resolved once (the templates use DynamicResource for
    // the theme's own keys; a missing key leaves the default, so the fallbacks are put into the
    // application's resources when the theme has none).
    static bool fallbacksAdded;

    static void EnsureFallbacks()
    {
        if (fallbacksAdded || Application.Current is null)
            return;
        fallbacksAdded = true;
        var d = new ResourceDictionary();
        void Add(string key, Color c)
        {
            if (Application.Current.TryFindResource(key) is null)
                d[key] = new SolidColorBrush(c);
        }
        bool dark = !SystemUsesLightTheme(apps: true);
        Add("TextFillColorPrimaryBrush", dark ? Colors.White : Color.FromRgb(0x1B, 0x1B, 0x1B));
        Add("TextFillColorSecondaryBrush", dark ? Color.FromArgb(0xC5, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x9E, 0, 0, 0));
        Add("TextFillColorDisabledBrush", dark ? Color.FromArgb(0x5D, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x5C, 0, 0, 0));
        Add("SubtleFillColorSecondaryBrush", dark ? Color.FromArgb(0x0F, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x09, 0, 0, 0));
        Add("SubtleFillColorTertiaryBrush", dark ? Color.FromArgb(0x0A, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x06, 0, 0, 0));
        Add("SubtleFillColorTransparentBrush", Colors.Transparent);
        Add("AccentFillColorDefaultBrush", SystemParameters.WindowGlassColor);
        Add("ToggleSwitchFillOn", SystemParameters.WindowGlassColor);
        Add("ToggleSwitchFillOff", Colors.Transparent);
        Add("ToggleSwitchStrokeOff", dark ? Color.FromArgb(0x8B, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x72, 0, 0, 0));
        Add("ToggleSwitchKnobFillOff", dark ? Color.FromArgb(0xC5, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x9E, 0, 0, 0));
        Add("ToggleSwitchKnobFillOn", dark ? Colors.Black : Colors.White);
        Add("ControlFillColorDefaultBrush", dark ? Color.FromArgb(0x0F, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xB3, 0xFF, 0xFF, 0xFF));
        Add("ControlStrokeColorDefaultBrush", dark ? Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x0F, 0, 0, 0));
        if (d.Count > 0)
            Application.Current.Resources.MergedDictionaries.Add(d);
    }

    /// <summary>A Windows 11 caption button: 46 wide, the bar's height, a subtle fill on hover; Tag "hot" or
    /// "pressed" shows the same states for the maximise button, whose hover the system tracks (snap
    /// layouts). Tag "close" makes the red close button.</summary>
    public static ControlTemplate CaptionButton
    {
        get
        {
            EnsureFallbacks();
            return Parse<ControlTemplate>("caption", """
            <ControlTemplate NS TargetType="Button">
              <Border x:Name="bg" Background="Transparent">
                <ContentPresenter x:Name="cp" HorizontalAlignment="Center" VerticalAlignment="Center"
                                  TextElement.Foreground="{TemplateBinding Foreground}"/>
              </Border>
              <ControlTemplate.Triggers>
                <Trigger Property="IsMouseOver" Value="True">
                  <Setter TargetName="bg" Property="Background" Value="{DynamicResource SubtleFillColorSecondaryBrush}"/>
                </Trigger>
                <Trigger Property="Tag" Value="hot">
                  <Setter TargetName="bg" Property="Background" Value="{DynamicResource SubtleFillColorSecondaryBrush}"/>
                </Trigger>
                <Trigger Property="IsPressed" Value="True">
                  <Setter TargetName="bg" Property="Background" Value="{DynamicResource SubtleFillColorTertiaryBrush}"/>
                </Trigger>
                <Trigger Property="Tag" Value="pressed">
                  <Setter TargetName="bg" Property="Background" Value="{DynamicResource SubtleFillColorTertiaryBrush}"/>
                </Trigger>
                <MultiTrigger>
                  <MultiTrigger.Conditions>
                    <Condition Property="IsMouseOver" Value="True"/>
                    <Condition Property="Uid" Value="close"/>
                  </MultiTrigger.Conditions>
                  <Setter TargetName="bg" Property="Background" Value="#C42B1C"/>
                  <Setter TargetName="cp" Property="TextElement.Foreground" Value="White"/>
                </MultiTrigger>
                <MultiTrigger>
                  <MultiTrigger.Conditions>
                    <Condition Property="IsPressed" Value="True"/>
                    <Condition Property="Uid" Value="close"/>
                  </MultiTrigger.Conditions>
                  <Setter TargetName="bg" Property="Background" Value="#C83C31"/>
                  <Setter TargetName="cp" Property="TextElement.Foreground" Value="#E6FFFFFF"/>
                </MultiTrigger>
              </ControlTemplate.Triggers>
            </ControlTemplate>
            """);
        }
    }

    /// <summary>A subtle (borderless) button with a rounded hover fill, as Windows 11's flyout buttons.</summary>
    public static ControlTemplate SubtleButton
    {
        get
        {
            EnsureFallbacks();
            return Parse<ControlTemplate>("subtle", """
            <ControlTemplate NS TargetType="ButtonBase">
              <Border x:Name="bg" Background="Transparent" CornerRadius="4" Padding="{TemplateBinding Padding}">
                <ContentPresenter HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}"
                                  VerticalAlignment="{TemplateBinding VerticalContentAlignment}"/>
              </Border>
              <ControlTemplate.Triggers>
                <Trigger Property="IsMouseOver" Value="True">
                  <Setter TargetName="bg" Property="Background" Value="{DynamicResource SubtleFillColorSecondaryBrush}"/>
                </Trigger>
                <Trigger Property="IsPressed" Value="True">
                  <Setter TargetName="bg" Property="Background" Value="{DynamicResource SubtleFillColorTertiaryBrush}"/>
                </Trigger>
                <Trigger Property="IsEnabled" Value="False">
                  <Setter Property="Opacity" Value="0.45"/>
                </Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate>
            """);
        }
    }

    /// <summary>Windows 11's toggle switch (40 × 20), as a ToggleButton template.</summary>
    public static ControlTemplate Switch
    {
        get
        {
            EnsureFallbacks();
            return Parse<ControlTemplate>("switch", """
            <ControlTemplate NS TargetType="ToggleButton">
              <Grid Background="Transparent">
                <Border x:Name="track" Width="40" Height="20" CornerRadius="10" BorderThickness="1"
                        Background="{DynamicResource ToggleSwitchFillOff}" BorderBrush="{DynamicResource ToggleSwitchStrokeOff}"/>
                <Ellipse x:Name="knob" Width="12" Height="12" HorizontalAlignment="Left" Margin="4,0,0,0"
                         Fill="{DynamicResource ToggleSwitchKnobFillOff}"/>
              </Grid>
              <ControlTemplate.Triggers>
                <Trigger Property="IsChecked" Value="True">
                  <Setter TargetName="track" Property="Background" Value="{DynamicResource ToggleSwitchFillOn}"/>
                  <Setter TargetName="track" Property="BorderBrush" Value="{DynamicResource ToggleSwitchFillOn}"/>
                  <Setter TargetName="knob" Property="Fill" Value="{DynamicResource ToggleSwitchKnobFillOn}"/>
                  <Setter TargetName="knob" Property="Margin" Value="24,0,0,0"/>
                </Trigger>
                <Trigger Property="IsMouseOver" Value="True">
                  <Setter TargetName="knob" Property="Width" Value="14"/>
                  <Setter TargetName="knob" Property="Height" Value="14"/>
                </Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate>
            """);
        }
    }

    public static ToggleButton NewSwitch() => new()
    {
        Template = Switch,
        Width = 40,
        Height = 20,
        Focusable = false,
        Cursor = System.Windows.Input.Cursors.Hand,
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>An indeterminate progress ring (a turning arc, as Windows 11's), SIZE wide. It turns only
    /// while visible: the storyboard is stopped when it is hidden or unloaded.</summary>
    public static FrameworkElement ProgressRing(double size, Brush brush)
    {
        double r = size / 2 - 1.5;
        var arc = new PathFigure { StartPoint = new Point(size / 2, size / 2 - r), IsClosed = false };
        arc.Segments.Add(new ArcSegment(new Point(size / 2 + r, size / 2), new Size(r, r), 0, false,
            SweepDirection.Clockwise, true));
        var path = new System.Windows.Shapes.Path
        {
            Data = new PathGeometry([arc]),
            Stroke = brush,
            StrokeThickness = 3,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Width = size,
            Height = size,
            RenderTransformOrigin = new Point(0.5, 0.5),
        };
        var rotate = new RotateTransform();
        path.RenderTransform = rotate;
        var spin = new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.2)) { RepeatBehavior = RepeatBehavior.Forever };
        void Run(bool on)
        {
            if (on)
                rotate.BeginAnimation(RotateTransform.AngleProperty, spin);
            else
                rotate.BeginAnimation(RotateTransform.AngleProperty, null);
        }
        path.Loaded += (_, _) => Run(path.IsVisible);
        path.Unloaded += (_, _) => Run(false);
        path.IsVisibleChanged += (_, e) => Run((bool)e.NewValue);
        return path;
    }
}

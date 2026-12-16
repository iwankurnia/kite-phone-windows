// What app windows open at, at the right end of the tabs' row (KiteOS kite-phone build_picture, kite-phone 1.3.17;
// owner, 2026-12-16: "on the front page on the top right, align with tab"; Picture quality was in Phone settings): a
// drop-down each for picture quality and maximum frame rate, or in a narrow window one button with both. A window's own
// quality button still changes that window only.
using System.Windows;
using KitePhone.Core;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace KitePhone.UI;

internal sealed class PictureChoices : Grid
{
    const string QualityTip = "Picture quality of the app windows you open",
        FpsTip = "Maximum frame rate of the app windows you open", BothTip = "Picture quality and maximum frame rate";
    /// <summary>The room kept between the tabs and the drop-downs.</summary>
    const double Apart = 16;

    readonly StackPanel wide = new() { Orientation = Orientation.Horizontal };
    readonly TextBlock qualityWords = Words(), fpsWords = Words();
    readonly Button small;
    readonly Action<int> setQuality, setMaxFps;
    PhoneSettings conf = new();

    public PictureChoices(Action<int> setQuality, Action<int> setMaxFps)
    {
        this.setQuality = setQuality;
        this.setMaxFps = setMaxFps;
        HorizontalAlignment = HorizontalAlignment.Right;
        VerticalAlignment = VerticalAlignment.Center;
        // the gauge, as on an app window's own quality button
        wide.Children.Add(DropDown(qualityWords, Ui.GGauge, QualityTip, QualityItems));
        wide.Children.Add(DropDown(fpsWords, null, FpsTip, FpsItems));
        small = Ui.RoundButton(Ui.GGauge, BothTip, (_, _) =>
            Open(small!, [.. QualityItems(), new Separator(), .. FpsItems()]), 16);
        small.Visibility = Visibility.Collapsed;
        Children.Add(wide);
        Children.Add(small);
        Show(conf);
    }

    static TextBlock Words() => new() { FontSize = Ui.Px(13), VerticalAlignment = VerticalAlignment.Center };

    static Button DropDown(TextBlock words, string? glyph, string tip, Func<IEnumerable<Control>> items)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        if (glyph is not null)
        {
            var g = Ui.Glyph(glyph, 16);
            g.Margin = new Thickness(0, 0, 6, 0);
            row.Children.Add(g);
        }
        row.Children.Add(words);
        var down = Ui.Glyph(Ui.GChevronDown, 8, "TextFillColorSecondaryBrush");
        down.Margin = new Thickness(6, 2, 0, 0);
        row.Children.Add(down);
        var b = new Button { Content = row, ToolTip = tip, Height = Ui.Px(32), Padding = new Thickness(8, 0, 8, 0) };
        b.SetResourceReference(StyleProperty, "KiteFlatButton");
        b.Click += (_, _) => Open(b, items());
        return b;
    }

    static void Open(Button from, IEnumerable<Control> items)
    {
        var menu = new ContextMenu { PlacementTarget = from, Placement = PlacementMode.Bottom };
        foreach (var i in items)
            menu.Items.Add(i);
        menu.IsOpen = true;
    }

    IEnumerable<Control> QualityItems() => PhoneSettings.QualityChoices.Select(q =>
        Item(q == 0 ? "Automatic quality" : $"{q} %", q == conf.Quality, () => setQuality(q)));

    IEnumerable<Control> FpsItems() => PhoneSettings.FpsChoices.Select(f =>
        Item(f == 0 ? "Automatic frame rate" : $"{f} fps", f == conf.MaxFps, () => setMaxFps(f)));

    static Control Item(string text, bool now, Action choose)
    {
        var item = new MenuItem { Header = text, IsCheckable = true, IsChecked = now };
        item.Click += (_, _) =>
        {
            if (!now)
                choose();
        };
        return item;
    }

    /// <summary>The choices as they are now (KiteOS show_picture).</summary>
    public void Show(PhoneSettings settings)
    {
        conf = settings;
        qualityWords.Text = conf.Quality > 0 ? $"{conf.Quality} %" : "Auto";
        fpsWords.Text = conf.MaxFps > 0 ? $"{conf.MaxFps} fps" : "Auto fps";
        Ui.AutomationName(wide.Children[0], $"{QualityTip}: {qualityWords.Text}");
        Ui.AutomationName(wide.Children[1], $"{FpsTip}: {fpsWords.Text}");
    }

    /// <summary>KiteOS fit_picture: the two drop-downs while they fit right of the tabs, which keep their place in the
    /// true centre of BAR (its width); else the one button. RIGHT: what Windows' own buttons take.</summary>
    public void Fit(double bar, double tabs, double right)
    {
        double room = (bar - tabs) / 2 - right - Apart;
        wide.Visibility = Visibility.Visible;
        wide.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        bool fold = wide.DesiredSize.Width > room;
        wide.Visibility = fold ? Visibility.Collapsed : Visibility.Visible;
        small.Visibility = fold ? Visibility.Visible : Visibility.Collapsed;
    }

    internal bool Folded => small.Visibility == Visibility.Visible;
}

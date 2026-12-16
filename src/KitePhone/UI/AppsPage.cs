// The Apps tab (KiteOS kite-phone build_apps' right side, fill_apps): "Apps" stays at the top while the grid
// scrolls (Start's line and soft shadow once the grid has moved under it), a search box, the rescan (turning
// while the agent reads the apps), and 48 px tiles; a click opens the app in its own window. A red badge on a
// tile's icon counts that app's phone notifications shown here (owner, 2026-12-15: PhoneInfo.Notes, which the agent
// changes when one comes or goes; nothing is polled).
using System.Windows;
using KitePhone.Core;
using System.Windows.Controls;
using System.Windows.Media;

namespace KitePhone.UI;

internal sealed class AppsPage : UserControl
{
    readonly IPageHost host;
    readonly SearchBox search = new("Search apps");
    readonly Button again;
    readonly WrapPanel tiles = new() { Orientation = Orientation.Horizontal };
    readonly TextBlock empty = Ui.Text("", TextKind.Muted, wrap: true);
    readonly ScrollViewer scroller = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    readonly Border line = new() { Height = 1 };
    readonly Border shade = new() { Height = 8, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    IReadOnlyList<AppEntry> apps = [];
    PhoneInfo? phone;
    string? look;                       // what the grid shows now (KiteOS apps_look)
    string? appsFor;
    /// <summary>package -> its tile's badge (the tiles shown now).</summary>
    readonly Dictionary<string, (Border Badge, TextBlock Count)> badges = [];
    static readonly Brush BadgeBrush = Freeze(new SolidColorBrush((Color)ColorConverter.ConvertFromString(PhoneNotes.BadgeColour)));

    public AppsPage(IPageHost host)
    {
        this.host = host;
        var title = Ui.Text("Apps", TextKind.Title);
        title.VerticalAlignment = VerticalAlignment.Center;
        again = Ui.RoundButton(Ui.GRefresh, "Read the phone's apps again", (_, _) =>
        {
            if (phone is null) return;
            Ui.Spin((FrameworkElement)again!.Content, true);
            try { host.Agent.RefreshApps(phone.Id); }
            catch (PhoneError e) { host.Note(e.Message, "error"); Ui.Spin((FrameworkElement)again.Content, false); }
        });
        again.Margin = new Thickness(6, 0, 0, 0);
        search.Changed += () => Fill(force: false);
        var head = new DockPanel { Margin = new Thickness(24, 16, 24, 10) };
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        right.Children.Add(search);
        right.Children.Add(again);
        DockPanel.SetDock(right, Dock.Right);
        head.Children.Add(right);
        head.Children.Add(title);
        line.SetResourceReference(Border.BackgroundProperty, "DividerStrokeColorDefaultBrush");
        line.Opacity = 0;
        shade.Background = new LinearGradientBrush(Color.FromArgb(0x14, 0, 0, 0), Color.FromArgb(0, 0, 0, 0), 90);

        empty.TextAlignment = TextAlignment.Center;
        empty.HorizontalAlignment = HorizontalAlignment.Center;
        empty.Margin = new Thickness(24, 24, 24, 0);
        empty.MaxWidth = 520;
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        body.Children.Add(empty);
        body.Children.Add(tiles);
        scroller.Content = body;
        scroller.ScrollChanged += (_, _) =>
        {
            bool under = scroller.VerticalOffset > 0;
            line.Opacity = under ? 1 : 0;
            shade.Visibility = under ? Visibility.Visible : Visibility.Collapsed;
        };

        var g = new Grid();
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        g.Children.Add(head);
        Grid.SetRow(line, 1);
        g.Children.Add(line);
        Grid.SetRow(scroller, 2);
        g.Children.Add(scroller);
        Grid.SetRow(shade, 2);
        g.Children.Add(shade);
        Content = g;
    }

    /// <summary>The phone and its apps from the state (KiteOS show_phone + on_apps).</summary>
    public void Show(PhoneInfo ph, IReadOnlyList<AppEntry> list)
    {
        bool first = apps.Count == 0 || appsFor != ph.Id;
        phone = ph;
        apps = list;
        appsFor = ph.Id;
        // the Apps tab's rescan turns while the agent reads the apps
        Ui.Spin((FrameworkElement)again.Content, ph.Refreshing);
        Fill(force: false);
        ShowBadges();
        if (first && list.Count > 0) scroller.ScrollToTop();
    }

    /// <summary>KiteOS show_badges: each tile's count of the phone's notifications from its app ("9+" above nine).</summary>
    void ShowBadges()
    {
        var counts = phone?.Notes;
        foreach (var (package, (badge, text)) in badges)
        {
            int n = counts is not null && counts.TryGetValue(package, out var c) ? c : 0;
            text.Text = PhoneNotes.BadgeText(n);
            badge.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    static Brush Freeze(Brush b)
    {
        b.Freeze();
        return b;
    }

    /// <summary>The window went to a screen of another scale: the icons read again at its pixels (KiteOS 1.3.15:
    /// sharp on every screen).</summary>
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (phone is not null) Fill(force: true);
    }

    /// <summary>The icon of a package of the phone in use, for What is playing.</summary>
    public string IconOf(string package) => apps.FirstOrDefault(a => a.Package == package)?.Icon ?? "";

    void Fill(bool force)
    {
        string term = search.Term.ToLowerInvariant();
        var shown = apps.Where(a => term.Length == 0 || a.Label.Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
                                    a.Package.Contains(term, StringComparison.Ordinal)).ToList();
        bool connected = phone is { Connected: true };
        // the same tiles as now: nothing redrawn (the agent says Changed after every status read)
        string now = $"{connected}|{phone?.Refreshing}|{apps.Count > 0}|" +
                     string.Join("\n", shown.Select(a => $"{a.Package}\t{a.Label}\t{a.Icon}"));
        if (!force && now == look) return;
        look = now;
        tiles.Children.Clear();
        badges.Clear();
        if (!connected)
        {
            // no apps while the phone is away (KiteOS, owner 2026-12-07), as in Start
            shown = [];
            empty.Text = "The phone is not connected. Its apps show here when it is.";
        }
        else if (apps.Count == 0)
            empty.Text = phone!.Refreshing ? "Reading the phone's apps..." : "The phone's apps show here once it is connected.";
        else if (shown.Count == 0)
            empty.Text = "No app is called that.";
        empty.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var a in shown) tiles.Children.Add(Tile(a));
        ShowBadges();
    }

    Button Tile(AppEntry a)
    {
        var box = new StackPanel { Width = Ui.Px(92) };
        var img = new Image
        {
            Width = 48, Height = 48, HorizontalAlignment = HorizontalAlignment.Center,
            Source = Images.Icon(a.Icon, 48, this) ?? Images.GenericPhone,
        };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        // the badge on the icon's top right, standing half out past its corner (KiteOS .kite-phone-badge)
        var count = new TextBlock
        {
            Foreground = Brushes.White, FontWeight = FontWeights.Bold, FontSize = 10,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
        };
        var badge = new Border
        {
            Background = BadgeBrush, CornerRadius = new CornerRadius(8), MinWidth = 16, Height = 16,
            Padding = new Thickness(3, 0, 3, 0), HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, Visibility = Visibility.Collapsed,
            Child = count,
        };
        var icon = new Grid { Width = 64, HorizontalAlignment = HorizontalAlignment.Center };
        icon.Children.Add(img);
        icon.Children.Add(badge);
        badges[a.Package] = (badge, count);
        box.Children.Add(icon);
        var name = Ui.Text(a.Label);
        name.TextAlignment = TextAlignment.Center;
        name.HorizontalAlignment = HorizontalAlignment.Center;
        name.MaxWidth = Ui.Px(88);
        name.Margin = new Thickness(0, 6, 0, 0);
        box.Children.Add(name);
        var b = new Button { Content = box, ToolTip = a.Label, Margin = new Thickness(2) };
        b.SetResourceReference(StyleProperty, "KiteTile");
        Ui.AutomationName(b, a.Label);
        b.Click += (_, _) => host.Launch(a.Package);
        return b;
    }
}

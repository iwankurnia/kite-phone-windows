// The tray icon's flyout, above the notification area in the Windows 11 flyout look. KiteOS quick.py:
// - PhoneCard (while the phone is connected): name, link line (status.link_words), its Wi-Fi, mobile
//   network and battery as in Android's status bar, and what it plays with previous / play-pause / next.
//   A click opens the Phone window. Status is asked for every EVERY s (15) only while the flyout is open.
// - The Phone tile: the phone link on and off (SetSetting link), its subtitle the phone's name, "Not
//   connected" or "Phone".
// - PhonesPage: the paired phones, the one in use marked "In use · Connected | Not connected | Phone link
//   off", the others "Paired"; a click takes one into use. "Open Phone".
// - "…": the tray menu (start at sign-in, remove from this computer, quit).
// It closes when it loses the focus, as Windows' own flyouts do.
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using KitePhone.Core;
using static KitePhone.Win.Native;

namespace KitePhone.Win;

internal sealed class TrayFlyout : Window
{
    const int EVERY = 15;                         // quick.PhoneCard.EVERY
    const double Margin12 = 12;

    readonly Tray tray;
    readonly IPhoneAgent agent;
    readonly DispatcherTimer timer;
    // PhoneCard
    readonly Border card;
    readonly TextBlock cardName, cardLink, batteryText;
    readonly TextBlock wifiGlyph, mobileGlyph, batteryGlyph;
    readonly Border media;
    readonly Image mediaIcon;
    readonly TextBlock mediaTitle, mediaArtist, playGlyph;
    readonly Button playButton;
    // the Phone tile and the phones
    readonly Border linkRow;
    readonly TextBlock linkSub;
    readonly ToggleButton linkSwitch;
    readonly TextBlock phonesHeader, message;
    readonly StackPanel phonesList;
    readonly Button more;
    string? phoneId;
    bool refreshing;

    public TrayFlyout(Tray tray)
    {
        this.tray = tray;
        agent = tray.Agent;
        Title = "KiteOS Phone";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        SizeToContent = SizeToContent.Height;
        Width = 360;
        UseLayoutRounding = true;
        this.Bind(BackgroundProperty, "SolidBackgroundFillColorBaseBrush", Brushes.Black);
        this.Bind(BorderBrushProperty, "SurfaceStrokeColorFlyoutBrush", Brushes.Gray);
        this.Bind(TextElement.ForegroundProperty, "TextFillColorPrimaryBrush", Brushes.White);
        BorderThickness = new Thickness(1);
        FontSize = 14;

        // ---- PhoneCard
        cardName = new TextBlock { FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        cardLink = Secondary(new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, MaxHeight = 34 });
        wifiGlyph = Theme.GlyphText("\uE701", 16);
        mobileGlyph = Theme.GlyphText("\uEC3B", 16);
        batteryGlyph = Theme.GlyphText("\uEBAA", 16);
        batteryText = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };
        var pill = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { wifiGlyph, Spaced(mobileGlyph), Spaced(batteryGlyph), batteryText },
        };
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var phoneGlyph = Theme.GlyphText(Images.PhoneGlyph, 20);
        phoneGlyph.Margin = new Thickness(0, 0, 12, 0);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { cardName, cardLink } };
        Grid.SetColumn(words, 1);
        Grid.SetColumn(pill, 2);
        pill.Margin = new Thickness(8, 0, 0, 0);
        head.Children.Add(phoneGlyph);
        head.Children.Add(words);
        head.Children.Add(pill);
        var headButton = new Button
        {
            Template = Theme.SubtleButton,
            Content = head,
            Padding = new Thickness(8),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Focusable = false,
            ToolTip = "Open Phone",
        };
        headButton.Click += (_, _) => tray.OpenPhone();

        mediaIcon = new Image { Width = 28, Height = 28, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(mediaIcon, BitmapScalingMode.HighQuality);
        mediaTitle = new TextBlock { FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
        mediaArtist = Secondary(new TextBlock { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis });
        var mediaWords = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { mediaTitle, mediaArtist } };
        // Windows 11 media flyout glyphs (solid transport icons)
        playGlyph = Theme.GlyphText("\uF5B0", 14);
        playButton = MediaButton(playGlyph, "Play", "play-pause");
        var mediaGrid = new Grid();
        foreach (var w in new GridLength[] { GridLength.Auto, new(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto, GridLength.Auto })
            mediaGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        var prev = MediaButton(Theme.GlyphText("\uF8AC", 14), "Previous", "previous");
        var next = MediaButton(Theme.GlyphText("\uF8AD", 14), "Next", "next");
        UIElement[] mediaParts = [mediaIcon, mediaWords, prev, playButton, next];
        for (int i = 0; i < mediaParts.Length; i++)
        {
            Grid.SetColumn(mediaParts[i], i);
            mediaGrid.Children.Add(mediaParts[i]);
        }
        media = new Border { Padding = new Thickness(8, 6, 4, 6), Child = mediaGrid, Visibility = Visibility.Collapsed };
        card = Card(new StackPanel { Children = { headButton, media } });
        card.Padding = new Thickness(4);

        // ---- the Phone tile (the link)
        linkSub = Secondary(new TextBlock { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis });
        linkSwitch = Theme.NewSwitch();
        linkSwitch.ToolTip = "Phone link";
        linkSwitch.Click += (_, _) =>
        {
            if (!refreshing)
                Tray.Try(() => agent.SetSetting("link", linkSwitch.IsChecked == true));
        };
        var linkGrid = new Grid();
        linkGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        linkGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        linkGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var linkGlyph = Theme.GlyphText(Images.PhoneGlyph, 16);
        linkGlyph.Margin = new Thickness(0, 0, 12, 0);
        var linkWords = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children = { new TextBlock { Text = "Phone" }, linkSub },
        };
        Grid.SetColumn(linkWords, 1);
        Grid.SetColumn(linkSwitch, 2);
        linkGrid.Children.Add(linkGlyph);
        linkGrid.Children.Add(linkWords);
        linkGrid.Children.Add(linkSwitch);
        linkRow = Card(linkGrid);

        // ---- PhonesPage
        phonesHeader = Secondary(new TextBlock
        {
            Text = "Phones",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(4, 4, 0, 4),
        });
        phonesList = new StackPanel();
        message = Secondary(new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 4, 4, 8) });

        // ---- the foot: Open Phone and "…"
        var open = new Button
        {
            Template = Theme.SubtleButton,
            Padding = new Thickness(10, 6, 10, 6),
            Focusable = false,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children = { Theme.GlyphText(Images.PhoneGlyph, 14), new TextBlock { Text = "Open Phone", Margin = new Thickness(8, 0, 0, 0) } },
            },
        };
        open.Click += (_, _) => tray.OpenPhone();
        more = new Button
        {
            Template = Theme.SubtleButton,
            Padding = new Thickness(10, 8, 10, 8),
            Focusable = false,
            Content = Theme.GlyphText("\uE712", 14),
            ToolTip = "More",
        };
        more.Click += (_, _) =>
        {
            var m = tray.Menu();
            m.PlacementTarget = more;
            m.Placement = PlacementMode.Top;
            m.IsOpen = true;
        };
        var foot = new Grid();
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(more, 2);
        foot.Children.Add(open);
        foot.Children.Add(more);
        var footBorder = new Border { Padding = new Thickness(8, 6, 8, 6), Child = foot, BorderThickness = new Thickness(0, 1, 0, 0) };
        footBorder.Bind(Border.BackgroundProperty, "SolidBackgroundFillColorSecondaryBrush", Brushes.Black);
        footBorder.Bind(Border.BorderBrushProperty, "DividerStrokeColorDefaultBrush", Brushes.Gray);

        var body = new StackPanel
        {
            Margin = new Thickness(Margin12, Margin12, Margin12, 8),
            Children = { card, linkRow, phonesHeader, phonesList, message },
        };
        card.Margin = new Thickness(0, 0, 0, 8);
        linkRow.Margin = new Thickness(0, 0, 0, 8);
        var dock = new DockPanel();
        DockPanel.SetDock(footBorder, Dock.Bottom);
        dock.Children.Add(footBorder);
        dock.Children.Add(body);
        Content = dock;

        timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(EVERY) };
        timer.Tick += (_, _) => Refresh();
        Deactivated += (_, _) => Hide();
        IsVisibleChanged += (_, e) =>
        {
            if ((bool)e.NewValue)
            {
                timer.Start();
            }
            else
            {
                timer.Stop();
                tray.FlyoutHidden();
            }
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
                Hide();
        };
        SourceInitialized += (_, _) =>
        {
            int round = DWMWCP_ROUND;
            DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
        };
    }

    static T Secondary<T>(T t) where T : FrameworkElement =>
        t.Bind(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush", Brushes.Gray);

    static FrameworkElement Spaced(FrameworkElement e)
    {
        e.Margin = new Thickness(8, 0, 0, 0);
        return e;
    }

    static Border Card(UIElement child)
    {
        var b = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 10, 12, 10), Child = child, BorderThickness = new Thickness(1) };
        b.Bind(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush", Brushes.DimGray);
        b.Bind(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush", Brushes.Gray);
        return b;
    }

    Button MediaButton(TextBlock glyph, string tip, string key)
    {
        var b = new Button
        {
            Template = Theme.SubtleButton,
            Content = glyph,
            Width = 32,
            Height = 32,
            Focusable = false,
            ToolTip = tip,
            VerticalAlignment = VerticalAlignment.Center,
        };
        b.Click += (_, _) =>
        {
            if (phoneId is null)
                return;
            Tray.Try(() => agent.MediaKey(phoneId, key));
            // quick.PhoneCard.after_key: the agent reads the phone again a moment after the key
            var again = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
            again.Tick += (_, _) =>
            {
                again.Stop();
                if (IsVisible)
                    Refresh();
            };
            again.Start();
        };
        return b;
    }

    /// <summary>Shows it above the notification area, at the bottom right of the work area of the monitor
    /// the pointer is on (or by a taskbar at the top, at the top right).</summary>
    public void Open()
    {
        Refresh();
        var mon = MonitorUnderCursor();
        var (monitor, work, _) = MonitorInfo(mon);
        Left = -32000;
        Top = -32000;
        Show();
        var h = new WindowInteropHelper(this).Handle;
        for (int i = 0; i < 2; i++)               // twice: the move may bring another DPI (WPF then rescales)
        {
            UpdateLayout();
            GetWindowRect(h, out var r);
            int gap = (int)Math.Round(12 * MonitorInfo(mon).Scale);
            int x = work.Right - r.Width - gap;
            int y = work.Top > monitor.Top ? work.Top + gap : work.Bottom - r.Height - gap;
            SetWindowPos(h, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER);
        }
        Activate();
        SetForegroundWindow(h);
    }

    /// <summary>quick.PhoneCard.on_state / on_status, the Phone tile and PhonesPage.refresh.</summary>
    public void Refresh()
    {
        refreshing = true;
        try { Fill(); }
        finally { refreshing = false; }
    }

    void Fill()
    {
        var st = agent.State;
        var phones = st.Phones;
        var active = st.ActivePhone;
        bool link = st.Settings.Link;
        phoneId = active?.Id;

        // PhoneCard: only while the phone is connected and its battery is known
        PhoneStatus? ps = null;
        if (active is { Connected: true } && link)
        {
            try { ps = agent.GetPhoneStatus(active.Id); }
            catch (PhoneError) { }
        }
        if (ps is not null && ps.Link.Connected && ps.Battery is not null)
        {
            cardName.Text = string.IsNullOrEmpty(ps.Name) ? active!.Name : ps.Name;
            cardLink.Text = PhoneWords.LinkWords(ps.Link);
            var (wg, wo) = PhoneWords.Wifi(ps);
            wifiGlyph.Text = wg;
            wifiGlyph.Opacity = wo;
            wifiGlyph.ToolTip = string.IsNullOrEmpty(ps.Wifi) ? "No Wi-Fi" : "Wi-Fi " + ps.Wifi;
            mobileGlyph.Text = PhoneWords.Mobile(ps);
            mobileGlyph.ToolTip = ps.Mobile;
            mobileGlyph.Visibility = string.IsNullOrEmpty(ps.Mobile) ? Visibility.Collapsed : Visibility.Visible;
            batteryGlyph.Text = PhoneWords.Battery(ps);
            batteryText.Text = $"{ps.Battery} %";
            batteryGlyph.ToolTip = batteryText.ToolTip = ps.Charging ? "Charging" : null;
            ShowMedia(ps.Media);
            card.Visibility = Visibility.Visible;
        }
        else
        {
            card.Visibility = Visibility.Collapsed;
        }

        // the Phone tile: only with a phone paired
        linkRow.Visibility = phones.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        linkSwitch.IsChecked = link;
        bool connected = active is { Connected: true } && link;
        linkSub.Text = connected ? active!.Name : link ? "Not connected" : "Phone";
        linkRow.ToolTip = "Phone link: " + (link ? "on" : "off");

        // PhonesPage
        phonesHeader.Visibility = phones.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        message.Text = phones.Count > 0 ? "" : "No phone is paired. Open Phone to pair one.";
        message.Visibility = phones.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        phonesList.Children.Clear();
        foreach (var ph in phones)
            phonesList.Children.Add(PhoneRow(ph, ph.Id == active?.Id, link));
    }

    UIElement PhoneRow(PhoneInfo ph, bool inUse, bool link)
    {
        string sub = inUse
            ? "In use · " + (ph.Connected ? "Connected" : link ? "Not connected" : "Phone link off")
            : "Paired";
        var marker = new Border
        {
            Width = 3,
            Height = 16,
            CornerRadius = new CornerRadius(1.5),
            Margin = new Thickness(0, 0, 9, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = inUse ? Visibility.Visible : Visibility.Hidden,
        };
        marker.Bind(Border.BackgroundProperty, "AccentFillColorDefaultBrush", Brushes.DodgerBlue);
        var glyph = Theme.GlyphText(Images.PhoneGlyph, 16);
        glyph.Margin = new Thickness(0, 0, 12, 0);
        var words = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = string.IsNullOrEmpty(ph.Name) ? "Phone" : ph.Name, TextTrimming = TextTrimming.CharacterEllipsis },
                Secondary(new TextBlock { Text = sub, FontSize = 12 }),
            },
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Children = { marker, glyph, words } };
        var b = new Button
        {
            Template = Theme.SubtleButton,
            Content = row,
            Padding = new Thickness(4, 6, 8, 6),
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Focusable = false,
        };
        b.Click += (_, _) =>
        {
            if (!inUse)
                Tray.Try(() => agent.SetActivePhone(ph.Id));
        };
        return b;
    }

    void ShowMedia(MediaInfo? m)
    {
        if (m is null || string.IsNullOrEmpty(m.Title))
        {
            media.Visibility = Visibility.Collapsed;
            return;
        }
        mediaTitle.Text = m.Title;
        mediaArtist.Text = string.Join(" · ", new[] { m.Artist, m.Album }.Where(x => !string.IsNullOrEmpty(x)));
        var png = phoneId is not null && PhoneWords.PkgRe().IsMatch(m.Package) ? Paths.IconFile(phoneId, m.Package) : null;
        mediaIcon.Source = Images.Load(png, 56) ?? Images.Glyph("\uE8D6", 56, Theme.IsDark ? Colors.White : Colors.Black);
        playGlyph.Text = m.Playing ? "\uF8AE" : "\uF5B0";
        playButton.ToolTip = m.Playing ? "Pause" : "Play";
        media.Visibility = Visibility.Visible;
    }
}

/// <summary>"Remove from this computer…": what goes, and whether the paired phones are kept.</summary>
internal sealed class RemoveDialog : Window
{
    readonly CheckBox keep;
    public bool KeepPairings => keep.IsChecked == true;

    public RemoveDialog()
    {
        Title = "Remove KiteOS Phone";
        SizeToContent = SizeToContent.Height;
        Width = 460;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = true;
        Topmost = true;
        this.Bind(BackgroundProperty, "SolidBackgroundFillColorBaseBrush", Brushes.White);
        this.Bind(TextElement.ForegroundProperty, "TextFillColorPrimaryBrush", Brushes.Black);
        Icon = Images.GenericPhone;

        var heading = new TextBlock
        {
            Text = "Remove KiteOS Phone from this computer?",
            FontSize = 20,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12),
        };
        var body = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = "KiteOS Phone closes and removes everything it keeps outside its own folder: its Start menu " +
                   "shortcuts, starting at sign-in, its notifications, and its data in " +
                   Paths.Home + " (settings, app icons and, unless you keep them, your paired phones).\n\n" +
                   "The folder with KitePhone.exe stays; delete it yourself afterwards.\n\n" +
                   "To take this computer's access away on the phone too: Developer options > Wireless " +
                   "debugging > Paired devices, and Revoke USB debugging authorisations.",
        };
        keep = new CheckBox { Content = "Keep my paired phones", Margin = new Thickness(0, 16, 0, 0) };
        var remove = new Button { Content = "Remove", MinWidth = 100, Padding = new Thickness(12, 5, 12, 6), IsDefault = true };
        remove.Bind(BackgroundProperty, "AccentFillColorDefaultBrush", Brushes.DodgerBlue);
        remove.Bind(ForegroundProperty, "TextOnAccentFillColorPrimaryBrush", Brushes.White);
        var cancel = new Button { Content = "Cancel", MinWidth = 100, Padding = new Thickness(12, 5, 12, 6), IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        remove.Click += (_, _) => DialogResult = true;
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { remove, cancel },
        };
        var foot = new Border { Padding = new Thickness(24, 16, 24, 16), Child = buttons, BorderThickness = new Thickness(0, 1, 0, 0) };
        foot.Bind(Border.BackgroundProperty, "SolidBackgroundFillColorSecondaryBrush", Brushes.WhiteSmoke);
        foot.Bind(Border.BorderBrushProperty, "DividerStrokeColorDefaultBrush", Brushes.LightGray);
        var dock = new DockPanel();
        DockPanel.SetDock(foot, Dock.Bottom);
        dock.Children.Add(foot);
        dock.Children.Add(new StackPanel { Margin = new Thickness(24, 20, 24, 20), Children = { heading, body, keep } });
        Content = dock;
    }
}

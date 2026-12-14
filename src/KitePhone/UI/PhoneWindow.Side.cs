// The phone page: the phone's column at the left (KiteOS build_apps' side, show_phone, on_status, show_now,
// on_ring, on_reconnect, on_switch_phone) and the tabs' pages at the right.
using System.Windows;
using KitePhone.Core;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace KitePhone.UI;

public sealed partial class PhoneWindow
{
    PhoneArt art = null!;
    TextBlock phoneName = null!, phoneAndroid = null!, phoneState = null!;
    Button switchButton = null!, reconnectButton = null!, restartButton = null!;
    const string RestartText = "Restart the phone link";
    const int RestartBack = 3;      // seconds before the button comes back: the agent finds the phone again
    Border statusPill = null!, ringerPill = null!, nowCard = null!;
    TextBlock wifiIcon = null!, mobileIcon = null!, batteryIcon = null!, batteryText = null!;
    readonly Dictionary<string, ToggleButton> ringButtons = [];
    // the phone's media volume (owner, 2026-12-10): a slider under the status, sent once it rests
    Border volumePill = null!;
    Slider volumeSlider = null!;
    TextBlock volumeIcon = null!;
    DispatcherTimer? volumeSend;
    Image nowIcon = null!;
    TextBlock nowTitle = null!, nowArtist = null!;
    Button nowPlay = null!;
    TextBlock sessionsLabel = null!;
    CardList sessionsCard = null!;
    string stateLine = "", linkWords = "";
    bool updating;                      // the ringer set from the status, not a click
    string? sessionsLook;

    FrameworkElement BuildMain()
    {
        // the phone, drawn; a click shows its own screen here
        art = new PhoneArt { Margin = new Thickness(0, 0, 0, 4) };
        art.MouseLeftButtonUp += (_, _) =>
        {
            if (phone is { Connected: true } ph) CallAsync(() => agent.MirrorScreenAsync(ph.Id));
        };

        // what the phone plays, under its picture (KiteOS, owner 2026-12-08)
        nowIcon = new Image { Width = 32, Height = 32, VerticalAlignment = VerticalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(nowIcon, BitmapScalingMode.HighQuality);
        nowTitle = Ui.Text("", TextKind.Strong);
        nowArtist = Ui.Text("", TextKind.Caption);
        var nowWords = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 2, 0) };
        nowWords.Children.Add(nowTitle);
        nowWords.Children.Add(nowArtist);
        var nowButtons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var (glyph, tip, key) in new[] { (Ui.GPrevious, "Previous", "previous"), (Ui.GPlay, "Play", "play-pause"), (Ui.GNext, "Next", "next") })
        {
            var b = Ui.RoundButton(glyph, tip, (_, _) => MediaKey(key), 12);
            b.Width = b.Height = Ui.Px(28);
            nowButtons.Children.Add(b);
            if (key == "play-pause") nowPlay = b;
        }
        var nowGrid = new Grid();
        nowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        nowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        nowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        nowGrid.Children.Add(nowIcon);
        Grid.SetColumn(nowWords, 1);
        nowGrid.Children.Add(nowWords);
        Grid.SetColumn(nowButtons, 2);
        nowGrid.Children.Add(nowButtons);
        nowCard = Ui.Card(nowGrid, new Thickness(10, 8, 6, 8));
        nowCard.Visibility = Visibility.Collapsed;
        Ui.AutomationName(nowCard, "What is playing");

        // name, Android, Switch phone / Add a phone
        phoneName = Ui.Text("Phone", TextKind.Title, wrap: true);
        phoneName.TextAlignment = TextAlignment.Center;
        phoneName.MaxHeight = Ui.Px(20) * 2.8;          // a long name on two lines, then cut
        phoneName.TextTrimming = TextTrimming.CharacterEllipsis;
        phoneAndroid = Ui.Text("", TextKind.Muted);
        phoneAndroid.HorizontalAlignment = HorizontalAlignment.Center;
        switchButton = Ui.Button("Switch phone", Ui.GChevronDown, ButtonKind.Flat, (_, _) => OnSwitchPhone());
        switchButton.HorizontalAlignment = HorizontalAlignment.Center;
        // the chevron after the words, as a drop-down's
        if (switchButton.Content is StackPanel sp && sp.Children.Count == 2)
        {
            var g = sp.Children[0];
            sp.Children.RemoveAt(0);
            ((FrameworkElement)g).Margin = new Thickness(8, 1, 0, 0);
            ((TextBlock)g).FontSize = Ui.Px(10);
            ((FrameworkElement)sp.Children[0]).Margin = default;
            sp.Children.Add(g);
        }

        // the phone's own state as in Android's status bar: one soft pill (Wi-Fi, mobile, battery)
        wifiIcon = Ui.Glyph(Ui.GWifiOff, 16);
        mobileIcon = Ui.Glyph(Ui.MobileGlyph(null), 16);
        batteryIcon = Ui.Glyph(Ui.GBatteryUnknown, 16);
        batteryText = Ui.Text("", TextKind.Caption);
        batteryText.VerticalAlignment = VerticalAlignment.Center;
        batteryText.Margin = new Thickness(5, 0, 0, 0);
        batteryText.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        var statusRow = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (w, m) in new (TextBlock, double)[] { (wifiIcon, 0), (mobileIcon, 10), (batteryIcon, 10) })
        {
            w.Margin = new Thickness(m, 0, 0, 0);
            w.Background = Brushes.Transparent;         // tooltips over the whole glyph box
            statusRow.Children.Add(w);
        }
        statusRow.Children.Add(batteryText);
        statusPill = new Border { Child = statusRow, Padding = new Thickness(12, 6, 12, 6), Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
        statusPill.SetResourceReference(StyleProperty, "KiteSoftPill");
        statusPill.Padding = new Thickness(12, 6, 12, 6);

        // ring, vibrate or silent, as the phone is now: three icons in a soft pill beside the status
        var ringRow = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (mode, glyph, tip) in new[] { ("normal", Ui.GRing, "Ring"), ("vibrate", Ui.GVibrate, "Vibrate"), ("silent", Ui.GMute, "Mute") })
        {
            var b = new ToggleButton
            {
                Content = new TextBlock { Text = glyph, FontFamily = Ui.IconFont, FontSize = Ui.Px(14) }, ToolTip = tip,
            };
            b.SetResourceReference(StyleProperty, "KiteRoundButton");
            b.Width = Ui.Px(32);
            b.Height = Ui.Px(26);
            Ui.AutomationName(b, tip);
            b.Click += (_, _) => OnRing(b, mode);
            ringButtons[mode] = b;
            ringRow.Children.Add(b);
        }
        ringerPill = new Border { Child = ringRow, Margin = new Thickness(8, 0, 0, 0), Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
        ringerPill.SetResourceReference(StyleProperty, "KiteSoftPill");
        var pills = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        pills.Children.Add(statusPill);
        pills.Children.Add(ringerPill);

        // the phone's media volume as it is: full while phone windows are open (the companion turns it up for
        // this computer), and the slider moves with it (owner, 2026-12-10)
        volumeIcon = new TextBlock { Text = VolumeGlyph(1, 1), FontFamily = Ui.IconFont, FontSize = Ui.Px(14), VerticalAlignment = VerticalAlignment.Center };
        volumeIcon.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        volumeSlider = new Slider
        {
            Minimum = 0, Maximum = 15, SmallChange = 1, LargeChange = 1, IsSnapToTickEnabled = true, TickFrequency = 1,
            Width = Ui.Px(196), Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
        };
        Ui.AutomationName(volumeSlider, "Phone media volume");
        volumeSlider.ValueChanged += (_, _) => OnVolume();
        var volumeRow = new StackPanel { Orientation = Orientation.Horizontal };
        volumeRow.Children.Add(volumeIcon);
        volumeRow.Children.Add(volumeSlider);
        volumePill = new Border { Child = volumeRow, Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Center };
        volumePill.SetResourceReference(StyleProperty, "KiteSoftPill");
        volumePill.Padding = new Thickness(14, 2, 14, 2);

        phoneState = Ui.Text("", TextKind.Muted, wrap: true);
        phoneState.TextAlignment = TextAlignment.Center;
        phoneState.HorizontalAlignment = HorizontalAlignment.Center;

        // while the phone is away: try to reach it now
        reconnectButton = Ui.Button("Reconnect", click: (_, _) => OnReconnect());
        reconnectButton.HorizontalAlignment = HorizontalAlignment.Center;
        reconnectButton.MinWidth = Ui.Px(120);
        reconnectButton.Visibility = Visibility.Collapsed;

        sessionsLabel = Ui.Text("Open on this computer", TextKind.Section);
        sessionsLabel.Visibility = Visibility.Collapsed;
        sessionsCard = new CardList { Visibility = Visibility.Collapsed };

        var top = new StackPanel { Margin = new Thickness(20, 16, 20, 16) };
        foreach (var (w, gap) in new (FrameworkElement, double)[]
                 {
                     (art, 0), (nowCard, 12), (phoneName, 14), (phoneAndroid, 2), (switchButton, 4), (pills, 10), (volumePill, 8),
                     (phoneState, 10), (reconnectButton, 12), (sessionsLabel, 6), (sessionsCard, 0),
                 })
        {
            w.Margin = new Thickness(w.Margin.Left, w.Margin.Top + gap, w.Margin.Right, w.Margin.Bottom);
            top.Children.Add(w);
        }
        var sideScroll = new ScrollViewer { Content = top, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        // Restart the phone link, on the front page above Phone settings (owner, 2026-12-15, as KiteOS 2.3.6):
        // the tray's Restart the connection (adb's server stops and starts, and the phone is looked for again)
        restartButton = Ui.Button(RestartText, Ui.GRefresh, ButtonKind.Flat, (_, _) => OnRestartLink());
        restartButton.HorizontalAlignment = HorizontalAlignment.Center;
        restartButton.Margin = new Thickness(0, 6, 0, 0);
        restartButton.ToolTip = "When sound, apps or notifications get stuck. The phone's open apps here close, and it "
                                + "connects again by itself.";
        var settingsButton = Ui.Button("Phone settings", Ui.GSettings, ButtonKind.Flat, (_, _) => OpenSettings(true));
        settingsButton.HorizontalAlignment = HorizontalAlignment.Center;
        settingsButton.Margin = new Thickness(0, 2, 0, 14);
        var foot = new StackPanel();
        foot.Children.Add(restartButton);
        foot.Children.Add(settingsButton);
        var side = new Grid { Width = Ui.Px(300) };
        side.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        side.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        side.Children.Add(sideScroll);
        Grid.SetRow(foot, 1);
        side.Children.Add(foot);

        // the right side: the apps, the photos, the files, the app manager (the tabs), on a layer as Windows
        // 11 apps lay their content over Mica
        var content = new Grid();
        foreach (var p in new FrameworkElement[] { appsPage, photosPage, filesPage, managePage })
        {
            p.Visibility = p == appsPage ? Visibility.Visible : Visibility.Collapsed;
            content.Children.Add(p);
        }
        var layer = new Border
        {
            Child = content, CornerRadius = new CornerRadius(8, 0, 0, 0), BorderThickness = new Thickness(1, 1, 0, 0),
            ClipToBounds = true,
        };
        layer.SetResourceReference(Border.BackgroundProperty, "LayerFillColorDefaultBrush");
        layer.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");

        var main = new Grid();
        main.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        main.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        main.Children.Add(side);
        Grid.SetColumn(layer, 1);
        main.Children.Add(layer);
        return main;
    }

    bool LinkOn => state.Settings.Link;

    /// <summary>KiteOS show_phone.</summary>
    void ShowPhone()
    {
        var ph = phone!;
        if (ph.Connected && MsgBox.Children.OfType<Banner>().FirstOrDefault() is { Away: true })
            MsgBox.Children.Clear();
        reconnectButton.Visibility = ph.Connected ? Visibility.Collapsed : Visibility.Visible;
        reconnectButton.IsEnabled = true;
        Ui.SetButtonText(reconnectButton, LinkOn ? "Reconnect" : "Turn on");
        string words = LinkOn ? Words.State(ph.State) : "Phone link is off";
        photosPage.SetPhone(ph);
        filesPage.SetPhone(ph);
        managePage.SetPhone(ph);
        if (ph.Connected) words += ph.Wifi ? " by Wi-Fi" : " by cable";
        if (ph.Refreshing) words += ". Reading its apps...";
        phoneAndroid.Text = ph.Android.Length > 0 ? $"Android {ph.Android}" : "";
        phoneAndroid.Visibility = ph.Android.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        art.Connected = ph.Connected;
        art.SetWallpaper(ph.Wallpaper);
        art.ToolTip = ph.Connected ? "Show the phone's screen here" : null;
        phoneName.Text = ph.Name;
        Ui.SetButtonText(switchButton, phones.Count > 1 ? "Switch phone" : "Add a phone");
        stateLine = words;
        if (!ph.Connected)
        {
            linkWords = "";
            statusPill.Visibility = Visibility.Collapsed;
            ringerPill.Visibility = Visibility.Collapsed;
            volumePill.Visibility = Visibility.Collapsed;
            nowCard.Visibility = Visibility.Collapsed;
        }
        ShowStateLine();
        ShowSessions();
        IReadOnlyList<AppEntry> list = [];
        try { list = agent.ListApps(ph.Id); }
        catch (PhoneError) { }
        appsPage.Show(ph, list);
        if (IsVisible && WindowState != WindowState.Minimized && page == "main") AskStatus();
    }

    void ShowStateLine() => phoneState.Text = stateLine + linkWords;

    /// <summary>KiteOS: "Open on this computer", each with Close.</summary>
    void ShowSessions()
    {
        string look = string.Join("\n", state.Sessions.Select(s => $"{s.Phone}|{s.Package}|{s.Label}"));
        if (look == sessionsLook) return;
        sessionsLook = look;
        sessionsCard.Clear();
        foreach (var s in state.Sessions)
        {
            var close = Ui.Button("Close", kind: ButtonKind.Flat, click: (_, _) => Call(() => agent.CloseApp(s.Phone, s.Package)));
            var row = new RowView(s.Label, "Open in a window", null, close) { MinHeight = Ui.Px(44), Margin = new Thickness(12, 4, 6, 4) };
            sessionsCard.Add(row);
        }
        bool any = state.Sessions.Count > 0;
        sessionsCard.Visibility = sessionsLabel.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
    }

    // ------------------------------------------------------------ the phone's status
    /// <summary>KiteOS ask_status: battery, Wi-Fi, mobile and the link (the agent reads the phone only when
    /// asked; a read it starts says Changed when done).</summary>
    void AskStatus()
    {
        if (phone is null) return;
        PhoneStatus? st = null;
        try { st = agent.GetPhoneStatus(phone.Id); }
        catch (PhoneError) { }
        OnStatus(st);
    }

    /// <summary>KiteOS on_status.</summary>
    void OnStatus(PhoneStatus? st)
    {
        if (st is null || !st.Link.Connected || st.Battery is null)
        {
            statusPill.Visibility = Visibility.Collapsed;
            nowCard.Visibility = Visibility.Collapsed;
            ringerPill.Visibility = Visibility.Collapsed;
            volumePill.Visibility = Visibility.Collapsed;
            return;
        }
        wifiIcon.Text = Ui.WifiGlyph(st);
        wifiIcon.ToolTip = st.Wifi.Length > 0 ? $"Wi-Fi {st.Wifi}" : "No Wi-Fi";
        mobileIcon.Text = Ui.MobileGlyph(st);
        mobileIcon.ToolTip = st.Mobile.Length > 0 ? st.Mobile : "No mobile network";
        mobileIcon.Visibility = st.Mobile.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        wifiIcon.Margin = default;
        batteryIcon.Text = Ui.BatteryGlyph(st);
        batteryText.Text = $"{st.Battery} %";
        batteryIcon.ToolTip = batteryText.ToolTip = $"Battery {st.Battery} %" + (st.Charging ? ", charging" : "");
        statusPill.Visibility = Visibility.Visible;
        ShowNow(st.Media);
        if (st.Ringer.Length > 0) ShowRinger(st.Ringer);
        ringerPill.Visibility = st.Ringer.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowVolume(st.Volume, st.VolumeMax);
        // the link's answer time joins the line under the status
        if (st.Link.Ms is { } ms)
        {
            linkWords = $" · {ms} ms" + (st.Link.Fps is { } fps ? $" · {fps} fps" : "");
            ShowStateLine();
        }
    }

    /// <summary>KiteOS show_now: what the phone plays.</summary>
    void ShowNow(MediaInfo? media)
    {
        if (media is null || media.Title.Length == 0)
        {
            nowCard.Visibility = Visibility.Collapsed;
            return;
        }
        nowTitle.Text = media.Title;
        nowArtist.Text = string.Join(" · ", new[] { media.Artist, media.Album }.Where(x => x.Length > 0));
        nowArtist.Visibility = nowArtist.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        nowTitle.ToolTip = nowArtist.Text.Length > 0 ? $"{media.Title}\n{nowArtist.Text}" : media.Title;
        nowIcon.Source = Images.Icon(appsPage.IconOf(media.Package), 32, this) ?? Images.GenericPhone;
        Ui.SetButtonGlyph(nowPlay, media.Playing ? Ui.GPause : Ui.GPlay);
        nowPlay.ToolTip = media.Playing ? "Pause" : "Play";
        Ui.AutomationName(nowPlay, media.Playing ? "Pause" : "Play");
        nowCard.Visibility = Visibility.Visible;
    }

    void MediaKey(string key)
    {
        if (phone is not { } ph) return;
        Call(() => agent.MediaKey(ph.Id, key));
        // the agent reads the phone again a moment after the key
        After(TimeSpan.FromMilliseconds(1200), AskStatus);
    }

    /// <summary>KiteOS on_ring: a click on the chosen one keeps it.</summary>
    void OnRing(ToggleButton b, string mode)
    {
        if (updating) return;
        ShowRinger(mode);
        if (b.IsChecked != true) return;
        if (phone is { } ph) Call(() => agent.SetRinger(ph.Id, mode));
    }

    /// <summary>The phone's media volume as it said it; not while the slider is being moved or about to send.</summary>
    void ShowVolume(int? level, int? max)
    {
        if (level is not { } l || max is not { } m || m <= 0)
        {
            volumePill.Visibility = Visibility.Collapsed;
            return;
        }
        if (volumeSlider.IsMouseCaptureWithin || volumeSend?.IsEnabled == true)
            return;
        updating = true;
        volumeSlider.Maximum = m;
        volumeSlider.Value = l;
        updating = false;
        ShowVolumeIcon();
        volumePill.Visibility = Visibility.Visible;
    }

    void ShowVolumeIcon()
    {
        int l = (int)volumeSlider.Value, m = (int)volumeSlider.Maximum;
        volumeIcon.Text = VolumeGlyph(l, m);
        volumeSlider.ToolTip = volumeIcon.ToolTip = l == 0 ? "Phone media volume: off" : $"Phone media volume: {l} of {m}";
    }

    static string VolumeGlyph(double level, double max) =>
        level <= 0 ? "\uE74F" : level < max / 3 ? "\uE993" : level < max * 2 / 3 ? "\uE994" : "\uE995";

    /// <summary>The slider moved: sent to the phone once it rests for 150 ms (a drag sends one level, not each).
    /// Only a move by hand (the pointer on it, or its keys): the slider once sent 0 by itself as the window opened,
    /// muting the phone (2026-12-10).</summary>
    void OnVolume()
    {
        if (updating) return;
        ShowVolumeIcon();
        if (!volumeSlider.IsMouseCaptureWithin && !volumeSlider.IsKeyboardFocusWithin)
            return;
        if (volumeSend is null)
        {
            volumeSend = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            volumeSend.Tick += (_, _) =>
            {
                volumeSend.Stop();
                if (phone is { } ph) Call(() => agent.SetVolume(ph.Id, (int)volumeSlider.Value));
            };
        }
        volumeSend.Stop();
        volumeSend.Start();
    }

    void ShowRinger(string mode)
    {
        updating = true;
        foreach (var (m, b) in ringButtons) b.IsChecked = m == mode;
        updating = false;
    }

    /// <summary>KiteOS on_reconnect.</summary>
    void OnReconnect()
    {
        if (phone is not { } ph) return;
        if (!LinkOn)
        {
            // Phone link is switched off (tray): on again
            Call(() => agent.SetSetting("link", true));
            return;
        }
        reconnectButton.IsEnabled = false;
        Ui.SetButtonText(reconnectButton, "Reconnecting...");
        Call(() => agent.Reconnect(ph.Id));
        // the agent says Changed when it connects, or a Message when it cannot
        After(TimeSpan.FromSeconds(ReconnectRefresh), Refresh);
    }

    /// <summary>KiteOS on_restart_link: the connection restarts in the background; the agent says Changed
    /// when the phone is back, or a Message when it cannot be restarted.</summary>
    void OnRestartLink()
    {
        restartButton.IsEnabled = false;
        Ui.SetButtonText(restartButton, "Restarting the phone link...");
        Call(agent.RestartConnection);
        After(TimeSpan.FromSeconds(RestartBack), () =>
        {
            Ui.SetButtonText(restartButton, RestartText);
            restartButton.IsEnabled = true;
            Refresh();
        });
    }

    /// <summary>KiteOS on_switch_phone: the paired phones (the one in use ticked) and Add a phone.</summary>
    void OnSwitchPhone()
    {
        if (phones.Count < 2)
        {
            AddPhone();
            return;
        }
        var menu = new ContextMenu { PlacementTarget = switchButton, Placement = PlacementMode.Bottom };
        foreach (var ph in phones)
        {
            var item = new MenuItem { Header = ph.Name, IsCheckable = true, IsChecked = ph.Active };
            string id = ph.Id;
            bool on = ph.Active;
            item.Click += (_, _) => { if (!on) Call(() => agent.SetActivePhone(id)); else item.IsChecked = true; };
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var add = new MenuItem { Header = "Add a phone...", Icon = Ui.Glyph(Ui.GAdd, 14) };
        add.Click += (_, _) => AddPhone();
        menu.Items.Add(add);
        menu.IsOpen = true;
    }

    void After(TimeSpan wait, Action act)
    {
        var t = new DispatcherTimer { Interval = wait };
        t.Tick += (_, _) =>
        {
            t.Stop();
            act();
        };
        t.Start();
    }
}

// KiteOS kite-phone build_settings / show_settings / fill_phones / forget: Phone settings.
using System.Windows;
using KitePhone.Core;
using System.Windows.Controls;

namespace KitePhone.UI;

internal sealed class SettingsPage : UserControl
{
    readonly PhoneWindow win;
    readonly CardList connCard = new();
    readonly RowView connRow;
    readonly Button disconnect;
    readonly TextBox address = new() { Width = Ui.Px(190) };
    readonly RowView wifiRow;
    readonly CheckBox cable = Ui.Switch("Use the cable when it is plugged in");
    readonly CheckBox screenOff = Ui.Switch("Turn off the phone's screen");
    readonly CheckBox sound = Ui.Switch("Play the phone's sound here");
    readonly ComboBox quality = new() { MinWidth = Ui.Px(140) };
    readonly CheckBox notes = Ui.Switch("Phone notifications");
    readonly CheckBox clip = Ui.Switch("Share the clipboard");
    readonly CheckBox vibrate = Ui.Switch("Vibrate while connected");
    readonly CheckBox signIn = Ui.Switch("Start at sign-in");
    readonly CardList phonesCard = new();
    bool updating;                      // switches set from the state, not by a click
    PhoneInfo? phone;

    public SettingsPage(PhoneWindow win)
    {
        this.win = win;
        // Connection
        disconnect = Ui.Button("Disconnect", kind: ButtonKind.Flat, click: (_, _) =>
        {
            if (phone is not null) win.Call(() => win.Agent.Disconnect(phone.Id));
        });
        connRow = connCard.Add(new RowView("Connection", "", Ui.Glyph(Ui.GPhone, 20), disconnect));
        var connect = Ui.Button("Connect", click: (_, _) => ConnectAddress());
        connect.Margin = new Thickness(8, 0, 0, 0);
        address.FontSize = Ui.Px(14);
        address.VerticalContentAlignment = VerticalAlignment.Center;
        Ui.AutomationName(address, "IP address and port");
        address.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) ConnectAddress(); };
        var addr = new StackPanel { Orientation = Orientation.Horizontal };
        var field = PairPage.Field(address, "192.168.1.20:37123");
        field.Margin = new Thickness(0);
        addr.Children.Add(field);
        addr.Children.Add(connect);
        connCard.Add(new RowView("Connect by address",
            "On the phone: Developer options > Wireless debugging > IP address & Port", null, addr));
        connCard.Add(new RowView("Use the cable when it is plugged in",
            "Off: the phone stays on Wi-Fi with the cable in, for example while it only charges.", null, cable));
        var toWifi = Ui.Button("Switch to Wi-Fi", click: (_, _) =>
        {
            if (phone is not null) win.CallAsync(() => win.Agent.SwitchToWifiAsync(phone.Id));
        });
        wifiRow = connCard.Add(new RowView("Carry on over Wi-Fi",
            "Moves the connection to Wi-Fi through the cable, without pairing again; then you can unplug it.", null, toWifi));
        var help = Ui.Text("The phone connects by itself when Wireless debugging is on and both are on the same Wi-Fi, " +
                           "or when it is plugged in with USB debugging on. Its apps show in Start only while it is " +
                           "connected.", TextKind.Caption, wrap: true);
        help.Margin = new Thickness(2, 8, 0, 0);

        // While its apps are open
        var openCard = new CardList();
        openCard.Add(new RowView("Turn off the phone's screen", "Its own screen stays dark while its apps are open here. " +
            "The phone is kept awake either way, so the windows do not go black.", null, screenOff));
        openCard.Add(new RowView("Play the phone's sound here", "Takes effect for apps opened after the change.", null, sound));
        // each app window opens at this (owner, 2026-12-15); the title bar's quality button still changes one window
        foreach (var q in PhoneSettings.QualityChoices)
            quality.Items.Add(new ComboBoxItem { Content = q == 0 ? "Automatic" : $"{q} %", Tag = q });
        Ui.AutomationName(quality, "Picture quality");
        quality.SelectionChanged += (_, _) =>
        {
            if (!updating && quality.SelectedItem is ComboBoxItem { Tag: int q })
                win.Call(() => win.Agent.SetQuality(q));
        };
        openCard.Add(new RowView("Picture quality", "What app windows open at. Lower is lighter on the battery. The " +
            "quality button in a window's title bar changes that window only.", null, quality));

        // Shared with this computer
        var shareCard = new CardList();
        shareCard.Add(new RowView("Phone notifications", "The phone's notifications show here while it is connected. " +
            "Closing one here closes it on the phone too.", null, notes));
        shareCard.Add(new RowView("Share the clipboard", "Text copied on the phone can be pasted here, and the other way " +
            "round. A password manager's copies stay here.", null, clip));
        shareCard.Add(new RowView("Vibrate while connected", "A ringing phone vibrates instead while it is connected, and " +
            "rings again when it goes.", null, vibrate));

        // On this computer (Windows only: KiteOS starts the agent at login by XDG autostart)
        var pcCard = new CardList();
        pcCard.Add(new RowView("Start at sign-in", "KiteOS Phone waits in the notification area from sign-in, so the " +
            "phone's apps are in Start as soon as it connects.", null, signIn));

        // This phone
        var phoneCard = new CardList();
        phoneCard.Add(new RowView("Read the app list again", "After you install or remove apps on the phone", null,
            Ui.Button("Read", click: (_, _) => { if (phone is not null) win.Call(() => win.Agent.RefreshApps(phone.Id)); })));
        phoneCard.Add(new RowView("Forget this phone", "It is removed from this computer with its app list and icons.", null,
            Ui.Button("Forget...", kind: ButtonKind.Danger, click: (_, _) => win.Forget(null))));

        foreach (var (box, name) in new[] { (cable, "prefer_cable"), (screenOff, "screen_off"), (sound, "sound"),
                     (notes, "notifications"), (clip, "clipboard"), (vibrate, "vibrate"), (signIn, "start_at_sign_in") })
        {
            box.Checked += (_, _) => Switched(name, true);
            box.Unchecked += (_, _) => Switched(name, false);
        }

        var page = new StackPanel { MaxWidth = Ui.Px(720), Margin = new Thickness(24, 20, 24, 32) };
        var title = Ui.Text("Phone settings", TextKind.PageTitle);
        title.Margin = new Thickness(0, 0, 0, 4);
        page.Children.Add(title);
        page.Children.Add(Ui.Text("Connection", TextKind.Section));
        page.Children.Add(connCard);
        page.Children.Add(help);
        page.Children.Add(Ui.Text("While its apps are open", TextKind.Section));
        page.Children.Add(openCard);
        page.Children.Add(Ui.Text("Shared with this computer", TextKind.Section));
        page.Children.Add(shareCard);
        page.Children.Add(Ui.Text("On this computer", TextKind.Section));
        page.Children.Add(pcCard);
        page.Children.Add(Ui.Text("This phone", TextKind.Section));
        page.Children.Add(phoneCard);
        page.Children.Add(Ui.Text("Phones", TextKind.Section));
        page.Children.Add(phonesCard);
        Content = new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    void Switched(string name, bool on)
    {
        if (!updating) win.Call(() => win.Agent.SetSetting(name, on));
    }

    void ConnectAddress()
    {
        string a = address.Text.Trim();
        if (!Words.ValidAddress(a)) { win.ShowBanner(Words.BadAddress, "error"); return; }
        win.CallAsync(() => win.Agent.ConnectAddressAsync(a));
    }

    /// <summary>KiteOS show_settings.</summary>
    public void Show(AgentState state, PhoneInfo ph, IReadOnlyList<PhoneInfo> phones)
    {
        phone = ph;
        var conf = state.Settings;
        updating = true;
        screenOff.IsChecked = conf.ScreenOff;
        sound.IsChecked = conf.Sound;
        cable.IsChecked = conf.PreferCable;
        notes.IsChecked = conf.Notifications;
        clip.IsChecked = conf.Clipboard;
        vibrate.IsChecked = conf.Vibrate;
        signIn.IsChecked = conf.StartAtSignIn;
        // a value that is not one of the choices shows as Automatic (the agent opens windows at that too)
        quality.SelectedItem = quality.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Tag is int q && q == conf.Quality)
                               ?? quality.Items[0];
        updating = false;
        string text;
        if (ph.Connected && ph.Wifi)
            text = "Connected by Wi-Fi" + (ph.Address.Length > 0 ? $" ({ph.Address})" : "");
        else if (ph.Connected)
            text = "Connected by cable";
        else
            text = Words.State(ph.State);
        connRow.Title.Text = ph.Name;
        connRow.SetSubtitle(text);
        disconnect.Visibility = ph.Connected && ph.Wifi ? Visibility.Visible : Visibility.Collapsed;
        connCard.SetRowVisible(wifiRow, ph.Connected && !ph.Wifi);
        FillPhones(phones);
    }

    string? phonesLook;

    /// <summary>KiteOS fill_phones: each paired phone, Use and Forget; Add a phone.</summary>
    void FillPhones(IReadOnlyList<PhoneInfo> phones)
    {
        string look = string.Join("\n", phones.Select(p => $"{p.Id}|{p.Name}|{p.Active}|{p.State}|{p.Android}"));
        if (look == phonesLook) return;
        phonesLook = look;
        phonesCard.Clear();
        foreach (var ph in phones)
        {
            var controls = new StackPanel { Orientation = Orientation.Horizontal };
            if (!ph.Active)
            {
                var use = Ui.Button("Use", click: (_, _) => win.Call(() => win.Agent.SetActivePhone(ph.Id)));
                use.Margin = new Thickness(0, 0, 6, 0);
                controls.Children.Add(use);
            }
            controls.Children.Add(Ui.Button("Forget...", kind: ButtonKind.Flat, click: (_, _) => win.Forget(ph)));
            string words = ph.Active ? "In use · " + Words.State(ph.State)
                : ph.Android.Length > 0 ? $"Paired · Android {ph.Android}" : "Paired";
            phonesCard.Add(new RowView(ph.Name, words, Ui.Glyph(Ui.GPhone, 20), controls));
        }
        phonesCard.Add(new RowView("Add a phone", "Pair another phone. One phone is connected at a time: choose it here " +
            "or from the KiteOS Phone icon in the notification area.", null,
            Ui.Button("Add a phone...", click: (_, _) => win.AddPhone())));
    }
}

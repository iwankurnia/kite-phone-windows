// Checks of the Phone window's behaviour on the pretend agent (UiCheck.exe --selftest). Results go to
// %TEMP%\KitePhoneUiDemo\selftest.txt; the exit code is the number of failures.
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using KitePhone.Core;
using KitePhone.UI;

namespace KitePhone.Demo;

internal static class SelfTest
{
    static readonly List<string> log = [];
    static int failures;

    static void Check(bool ok, string what)
    {
        log.Add((ok ? "ok    " : "FAIL  ") + what);
        if (!ok) failures++;
    }

    static T? Named<T>(DependencyObject root, string name) where T : DependencyObject =>
        DemoMain.Find<T>(root).FirstOrDefault(e => AutomationProperties.GetName(e) == name);

    static IEnumerable<string> Texts(DependencyObject root) =>
        DemoMain.Find<TextBlock>(root).Where(t => t.IsVisible).Select(t => t.Text);

    public static int Run()
    {
        // words and glyphs (KiteOS library.human_size, adb.valid_address, status icons)
        Check(Words.Size(512) == "512 bytes", "size 512 bytes");
        Check(Words.Size(1500) == 1.5.ToString(System.Globalization.CultureInfo.CurrentCulture) + " KB", "size 1.5 KB (in the person's own number format)");
        Check(Words.Size(2_000_000) == "2 MB", "size 2 MB");
        Check(Words.Size(734_003_200) == "734 MB", "size 734 MB");
        Check(Words.ValidAddress("192.168.1.20:37123"), "address ok");
        Check(!Words.ValidAddress("192.168.1.256:5555") && !Words.ValidAddress("192.168.1.2") && !Words.ValidAddress("1.2.3.4:0"),
            "addresses refused");
        Check(Ui.BatteryGlyph(new PhoneStatus { Battery = 76, Charging = true }) == "", "battery 76 % charging glyph");
        Check(Ui.BatteryGlyph(new PhoneStatus { Battery = 100 }) == "", "battery full glyph");
        Check(Ui.WifiGlyph(new PhoneStatus { Wifi = "x", WifiBars = 4 }) == "", "wifi 4 bars glyph");
        Check(Ui.WifiGlyph(new PhoneStatus()) == Ui.GWifiOff, "no wifi glyph");

        var agent = new FakeAgent(away: false, noPhones: false);
        var w = new PhoneWindow(agent) { Title = "KitePhone UI selftest", Left = -20000, Top = -20000, ShowActivated = false };
        int code = 0;
        w.Loaded += async (_, _) =>
        {
            try { await Steps(w, agent); }
            catch (Exception e) { Check(false, "exception: " + e); }
            File.WriteAllLines(Path.Combine(Assets.Dir, "selftest.txt"), log.Append($"{failures} failure(s)"));
            code = failures;
            w.Close();
        };
        Application.Current.Run(w);
        return code;
    }

    static async Task Steps(PhoneWindow w, FakeAgent agent)
    {
        await Task.Delay(400);
        Check(agent.Pings >= 1, "Ping when the window is shown");
        Check(agent.StatusReads >= 1, "status read when the phone page is shown");
        Check(Texts(w).Contains("Galaxy S24"), "phone name shown");
        Check(Texts(w).Any(t => t.StartsWith("Connected by Wi-Fi · 19 ms · 58 fps")), "state line with ms and fps");
        Check(Texts(w).Contains("76 %"), "battery shown");
        Check(Texts(w).Contains("Bohemian Rhapsody"), "what is playing shown");
        Check(Texts(w).Contains("Queen · A Night at the Opera"), "artist · album");
        Check(Texts(w).Contains(Words.Other["unauthorized"]), "other-device banner");
        Check(Texts(w).Contains("Open on this computer") && Texts(w).Contains("WhatsApp"), "open apps listed");
        Check(Texts(w).Contains("Camera") && Texts(w).Contains("YouTube Music"), "app tiles shown");

        // a message, then the not-connected banner going by itself when the phone is back
        agent.Say("paired", "Pixel 8");
        Check(Texts(w).Contains("Pixel 8 is paired."), "paired banner");
        agent.Say("error", "Galaxy S24 is not connected. Unlock it and check that it is on the same Wi-Fi, or plug it in.");
        Check(Texts(w).Any(t => t.Contains("is not connected")), "not-connected banner shown");
        agent.RefreshApps("a1b2c3");             // a Changed with the phone connected
        Check(!Texts(w).Any(t => t.Contains("is not connected")), "not-connected banner cleared on return");
        Check(Texts(w).Any(t => t.Contains("Reading its apps...")), "Reading its apps in the state line");

        // the status is not read while minimised
        int reads = agent.StatusReads;
        w.WindowState = WindowState.Minimized;
        await Task.Delay(100);
        agent.SetSetting("vibrate", true);       // a Changed
        Check(agent.StatusReads == reads, "no status read while minimised");
        w.WindowState = WindowState.Normal;
        await Task.Delay(100);
        Check(agent.StatusReads > reads, "status read again when restored");

        // ringer follows the phone, a click sets it
        var vibrate = Named<System.Windows.Controls.Primitives.ToggleButton>(w, "Vibrate");
        Check(vibrate?.IsChecked == true, "ringer shows vibrate");

        // what app windows open at, beside the tabs (owner, 2026-12-16)
        var picture = DemoMain.Find<PictureChoices>(w).Single();
        Check(picture.IsVisible && Texts(w).Contains("Auto") && Texts(w).Contains("Auto fps"), "picture choices beside the tabs");
        agent.SetQuality(70);
        agent.SetMaxFps(45);
        Check(Texts(w).Contains("70 %") && Texts(w).Contains("45 fps"), "picture choices follow the state");
        double Middle(FrameworkElement e) => e.TranslatePoint(new Point(e.ActualWidth / 2, 0), w).X;
        var pills = DemoMain.Find<PillGroup>(w).First(p => AutomationProperties.GetName(p) == "Pages");
        double was = w.Width;
        foreach (var width in new[] { 1400.0, w.MinWidth })
        {
            w.Width = width;
            await Task.Delay(150);
            double tabsEnd = pills.TranslatePoint(new Point(pills.ActualWidth, 0), w).X;
            double start = picture.TranslatePoint(new Point(0, 0), w).X, end = start + picture.ActualWidth;
            Check(Math.Abs(Middle(pills) - Middle((FrameworkElement)w.Content)) < 1.5, $"tabs in the true centre at {width}");
            Check(start > tabsEnd + 8 && end <= w.ActualWidth - 138, $"picture choices between the tabs and Windows' buttons at {width} (folded: {picture.Folded})");
        }
        w.Width = was;

        // settings: switches follow the state and set it
        w.OpenSettings(true);
        await Task.Delay(100);
        Check(!picture.IsVisible && !Texts(w).Contains("Picture quality"), "picture choices only with the tabs, not in settings");
        Check(Texts(w).Contains("Phone settings"), "settings page");
        var sound = Named<CheckBox>(w, "Play the phone's sound here");
        Check(sound?.IsChecked == true, "sound switch follows the state");
        if (sound is not null) sound.IsChecked = false;
        Check(!agent.State.Settings.Sound, "sound switch sets the setting");
        var signIn = Named<CheckBox>(w, "Start at sign-in");
        if (signIn is not null) signIn.IsChecked = false;
        Check(!agent.State.Settings.StartAtSignIn, "start at sign-in sets the setting");
        Check(Texts(w).Contains("In use · Connected") && Texts(w).Contains("Paired · Android 15"), "phones list");
        Check(Texts(w).Contains("Connected by Wi-Fi (192.168.1.20:37123)"), "connection row");
        w.OpenSettings(false);

        // the photos page reads its first page and thumbnails only when shown
        w.SelectTab("photos");
        await Task.Delay(900);
        Check(Texts(w).Contains("500"), "photos count");
        Check(DemoMain.Find<FrameworkElement>(w).Count(e => e.GetType().Name == "TileView" && e.IsVisible) is > 10 and < 200,
            "photo tiles virtualised (only those on screen made)");

        var tileView = DemoMain.Find<FrameworkElement>(w).Where(e => e.GetType().Name == "TileView" && e.IsVisible).Skip(3).FirstOrDefault();
        if (tileView is not null)
        {
            tileView.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0,
                System.Windows.Input.MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
            tileView.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0,
                System.Windows.Input.MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
        }
        var chosenTile = tileView?.GetType().GetField("tile", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
            ?.GetValue(tileView) as PhotoTile;
        Check(chosenTile?.IsSelected == true, "a click chooses a photo");
        Check(Texts(w).Contains("Save to Pictures"), "Save to Pictures shown");
        w.SelectTab("files");
        await Task.Delay(400);
        Check(Texts(w).Contains("DCIM") && !Texts(w).Contains(".thumbnails"), "files listed, hidden ones not");
        var hidden = Named<CheckBox>(w, "Hidden files");
        if (hidden is not null) hidden.IsChecked = true;
        await Task.Delay(100);
        Check(Texts(w).Contains(".thumbnails"), "hidden files shown with the switch");

        w.SelectTab("manage");
        await Task.Delay(600);
        Check(Texts(w).Any(t => t.StartsWith("Version ")), "manage lists apps with versions");

        // Add a phone: the pairing page with the QR code, Back cancels
        w.SelectTab("apps");
        w.AddPhone();
        await agent.StartPairingAsync();
        await Task.Delay(100);
        Check(Texts(w).Contains("Pair a phone") && Texts(w).Contains(Words.Pairing["waiting"]), "pairing page waiting");
        Check(DemoMain.Find<FrameworkElement>(w).Any(e => e.GetType().Name == "QrView" && e.IsVisible), "QR code shown");
        var back = Named<Button>(w, "Back");
        back?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        await Task.Delay(100);
        Check(agent.State.Pairing is null && Texts(w).Contains("Galaxy S24"), "Back cancels pairing and returns");

        // an error from the agent shows as the banner, the window carries on
        w.Call(() => throw new PhoneError("LinkOff", "The phone link is off. Switch Phone on first."));
        Check(Texts(w).Contains("The phone link is off. Switch Phone on first."), "PhoneError shown as a banner");
    }
}

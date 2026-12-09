// KiteOS kite-phone build_pair / show_pairing: the warning, the QR code to scan, its status, and "Use a code or
// an address instead" for phones whose camera cannot scan.
using System.Windows;
using KitePhone.Core;
using System.Windows.Controls;

namespace KitePhone.UI;

internal sealed class PairPage : UserControl
{
    readonly PhoneWindow win;
    readonly QrView qr = new();
    readonly TextBlock status = Ui.Text("", TextKind.Strong, wrap: true);
    readonly Button start;
    readonly Button cancel;
    readonly TextBox address = new();
    readonly TextBox code = new() { MaxLength = 6 };

    public PairPage(PhoneWindow win)
    {
        this.win = win;
        var title = Ui.Text("Pair a phone", TextKind.PageTitle);
        title.Margin = new Thickness(0, 0, 0, 12);
        var warning = new Banner("Pairing lets this computer control the phone fully: see its screen, open its apps and " +
                                 "type into them. Pair only your own phone with your own computer. KiteOS Phone also puts a " +
                                 "small app on the phone that lists its apps with their icons; it has no internet access.",
            "warning") { Margin = new Thickness(0, 0, 0, 16) };
        var qrCard = new Border { Child = qr, Padding = new Thickness(8), HorizontalAlignment = HorizontalAlignment.Center, Background = System.Windows.Media.Brushes.White, CornerRadius = new CornerRadius(8) };
        qrCard.Margin = new Thickness(0, 4, 0, 12);
        status.TextAlignment = TextAlignment.Center;
        status.HorizontalAlignment = HorizontalAlignment.Center;
        start = Ui.Button("Pair a phone", kind: ButtonKind.Accent, click: (_, _) => win.StartPairing());
        start.MinWidth = Ui.Px(140);
        cancel = Ui.Button("Cancel", kind: ButtonKind.Flat, click: (_, _) => win.Call(() => win.Agent.CancelPairing()));
        cancel.MinWidth = Ui.Px(110);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 18) };
        buttons.Children.Add(start);
        buttons.Children.Add(cancel);
        var steps = Ui.Text(
            "On the phone (Android 11 or newer): Settings > About phone, tap Build number seven times. " +
            "Then Settings > System > Developer options > Wireless debugging: switch it on, then " +
            "Pair device with QR code, and scan this. Both must be on the same Wi-Fi.\n\n" +
            "Or plug the phone in with a cable, switch on USB debugging in Developer options and " +
            "allow this computer on the phone's screen.", TextKind.Muted, wrap: true);

        // pairing code / address for phones whose camera cannot scan
        var manual = new StackPanel { Margin = new Thickness(0, 8, 0, 4) };
        manual.Children.Add(Ui.Text("Pair device with pairing code, or connect to a phone already paired, using what " +
                                    "the phone shows:", TextKind.Muted, wrap: true));
        manual.Children.Add(Field(address, "IP address and port, like 192.168.1.20:37123"));
        manual.Children.Add(Field(code, "Six-digit code (for pairing)"));
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        row.Children.Add(Ui.Button("Pair with code", click: (_, _) => PairWithCode()));
        var connect = Ui.Button("Connect", kind: ButtonKind.Flat, click: (_, _) => Connect());
        connect.Margin = new Thickness(8, 0, 0, 0);
        row.Children.Add(connect);
        manual.Children.Add(row);
        var expander = new Expander { Header = Ui.Text("Use a code or an address instead"), Content = manual, Margin = new Thickness(0, 16, 0, 0) };

        var page = new StackPanel { MaxWidth = Ui.Px(560), Margin = new Thickness(24, 20, 24, 32) };
        foreach (var w in new UIElement[] { title, warning, qrCard, status, buttons, steps, expander }) page.Children.Add(w);
        Content = new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        qrCard.Visibility = Visibility.Collapsed;
        qrHolder = qrCard;
    }

    readonly Border qrHolder;

    internal static Grid Field(TextBox box, string placeholder)
    {
        box.FontSize = Ui.Px(14);
        Ui.AutomationName(box, placeholder);
        var hint = Ui.Text(placeholder);
        hint.SetResourceReference(TextBlock.ForegroundProperty, "TextControlPlaceholderForeground");
        hint.IsHitTestVisible = false;
        hint.VerticalAlignment = VerticalAlignment.Center;
        hint.Margin = new Thickness(12, 0, 8, 0);
        box.TextChanged += (_, _) => hint.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var g = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        g.Children.Add(box);
        g.Children.Add(hint);
        return g;
    }

    // KiteOS agent.m_PairWithCode's checks, before the call (the agent checks again)
    void PairWithCode()
    {
        string a = address.Text.Trim(), c = code.Text.Trim();
        if (!Words.ValidAddress(a)) { win.ShowBanner(Words.BadAddress, "error"); return; }
        if (!(c.Length == 6 && c.All(char.IsAsciiDigit))) { win.ShowBanner(Words.BadCode, "error"); return; }
        win.CallAsync(() => win.Agent.PairWithCodeAsync(a, c), win.Refresh);
    }

    void Connect()
    {
        string a = address.Text.Trim();
        if (!Words.ValidAddress(a)) { win.ShowBanner(Words.BadAddress, "error"); return; }
        win.CallAsync(() => win.Agent.ConnectAddressAsync(a));
    }

    /// <summary>KiteOS show_pairing.</summary>
    public void Show(PairingInfo? pr)
    {
        string st = pr?.Status ?? "";
        bool active = pr is not null && st is "waiting" or "pairing" or "connecting" or "done";
        bool showQr = active && st == "waiting" && !string.IsNullOrEmpty(pr!.Payload);
        qr.ShowText(showQr ? pr!.Payload : "");
        qrHolder.Visibility = showQr ? Visibility.Visible : Visibility.Collapsed;
        if (pr is not null && st == "failed")
            status.Text = string.IsNullOrEmpty(pr.Error) ? "Pairing did not work." : pr.Error;
        else if (active)
            status.Text = Words.Pairing.TryGetValue(st, out var w) ? w : "";
        else
            status.Text = "";
        status.Visibility = status.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        start.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        Ui.SetButtonText(start, pr is not null && st == "failed" ? "Try again" : "Pair a phone");
        cancel.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
    }
}

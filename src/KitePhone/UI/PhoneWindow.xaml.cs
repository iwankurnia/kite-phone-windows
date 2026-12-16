// KiteOS Phone's window: a client of the agent (KiteOS kite-phone, a client of kite-phoned): it shows what the
// agent knows and asks it to do things; it keeps no state of its own.
//
// Battery (KiteOS): Ping every 120 s while the window is shown, so the agent does not idle out; the phone's
// status every 15 s only while the phone page is shown and the window is not minimised; State is read again
// on Changed. Nothing else polls.
using System.ComponentModel;
using System.Windows;
using KitePhone.Core;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;

namespace KitePhone.UI;

public sealed partial class PhoneWindow : Window, IPageHost
{
    const int StatusEvery = 15;         // KiteOS STATUS_EVERY: the phone status is asked again this often
    const int PingEvery = 120;          // KiteOS: keep the agent from ending while this window is open
    const int ReconnectRefresh = 8;     // KiteOS on_reconnect: refresh after 8 s

    readonly IPhoneAgent agent;
    AgentState state = new();
    PhoneInfo? phone;                   // the phone in use
    IReadOnlyList<PhoneInfo> phones = [];
    bool wantSettings;                  // the settings page was opened
    bool adding;                        // pairing another phone (Add a phone)
    string page = "";

    readonly FrameworkElement toolsPage;
    readonly PairPage pairPage;
    readonly FrameworkElement mainPage;
    readonly SettingsPage settingsPage;
    readonly AppsPage appsPage;
    readonly PhotosPage photosPage;
    readonly FilesPage filesPage;
    readonly ManagePage managePage;
    readonly PillGroup tabs;
    readonly PictureChoices picture;
    /// <summary>What Windows' minimise, maximise and close take at the title bar's right end, and a gap.</summary>
    const double CaptionButtons = 3 * 46 + 6;
    string tab = "apps";
    readonly Button backButton;

    readonly DispatcherTimer pingTimer = new() { Interval = TimeSpan.FromSeconds(PingEvery) };
    readonly DispatcherTimer statusTimer = new() { Interval = TimeSpan.FromSeconds(StatusEvery) };
    string? otherLook;

    public PhoneWindow(IPhoneAgent agent)
    {
        this.agent = agent;
        InitializeComponent();
        ApplyTextScale();

        // the title bar: Back (settings, Add a phone), the app's icon and name
        backButton = Ui.RoundButton(Ui.GBack, "Back", (_, _) => GoBack());
        backButton.Margin = new Thickness(0, 0, 6, 0);
        WindowChrome.SetIsHitTestVisibleInChrome(backButton, true);
        TitleLeft.Children.Add(backButton);
        var appIcon = Ui.Glyph(Ui.GPhone, 16, "AccentTextFillColorPrimaryBrush");
        appIcon.Margin = new Thickness(6, 0, 10, 0);
        TitleLeft.Children.Add(appIcon);
        var caption = Ui.Text("Phone", TextKind.Caption);
        caption.VerticalAlignment = VerticalAlignment.Center;
        appIcon.VerticalAlignment = VerticalAlignment.Center;
        TitleLeft.Children.Add(caption);
        // Apps, Photos, Files and Manage in the title bar's true centre (the family's pill group)
        tabs = new PillGroup([("apps", "Apps"), ("photos", "Photos"), ("files", "Files"), ("manage", "Manage")], "apps", "Pages");
        tabs.Changed += ShowTab;
        TabsHost.Content = tabs;
        picture = new PictureChoices(q => Call(() => agent.SetQuality(q)), f => Call(() => agent.SetMaxFps(f)));
        PictureHost.Content = picture;
        PictureHost.Margin = new Thickness(0, 0, CaptionButtons, 0);
        TitleBar.SizeChanged += (_, _) => FitPicture();
        tabs.SizeChanged += (_, _) => FitPicture();

        toolsPage = BuildTools();
        pairPage = new PairPage(this);
        appsPage = new AppsPage(this);
        photosPage = new PhotosPage(this);
        filesPage = new FilesPage(this);
        managePage = new ManagePage(this);
        mainPage = BuildMain();
        settingsPage = new SettingsPage(this);
        foreach (var p in new[] { toolsPage, pairPage, mainPage, settingsPage })
        {
            p.Visibility = Visibility.Collapsed;
            Pages.Children.Add(p);
        }

        agent.Changed += Refresh;
        agent.Message += OnMessage;
        pingTimer.Tick += (_, _) => Call(agent.Ping);
        statusTimer.Tick += (_, _) => OnStatusTimer();
        IsVisibleChanged += (_, _) => Watch();
        StateChanged += (_, _) =>
        {
            FitMaximised();
            Watch();
        };
        Closed += (_, _) =>
        {
            agent.Changed -= Refresh;
            agent.Message -= OnMessage;
            pingTimer.Stop();
            statusTimer.Stop();
        };
        Refresh();
    }

    // ------------------------------------------------------------ IPageHost
    public IPhoneAgent Agent => agent;
    Window IPageHost.Owner => this;
    void IPageHost.Note(string text, string? kind) => ShowBanner(text, kind);

    public void Launch(string package)
    {
        if (phone is { } ph) CallAsync(() => agent.LaunchAppAsync(ph.Id, package));
    }

    // ------------------------------------------------------------ the window
    /// <summary>Closing hides the window when the application runs on (ShutdownMode.OnExplicitShutdown, the
    /// tray): the one instance is shown again by the next request. When the application ends it really closes.</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || Application.Current is null || Application.Current.Dispatcher.HasShutdownStarted) return;
        // only a resident application (the tray keeps it running) keeps the window for later
        if (Application.Current.ShutdownMode != ShutdownMode.OnExplicitShutdown) return;
        e.Cancel = true;
        Hide();
    }

    /// <summary>Text sizes follow Windows' "Text size" (the theme's own control text too).</summary>
    void ApplyTextScale()
    {
        foreach (var key in new[] { "ControlContentThemeFontSize", "ContentControlFontSize", "BodyTextBlockFontSize" })
            Resources[key] = Ui.Px(14);
        FontSize = Ui.Px(14);
        double title = Math.Max(48, Ui.Px(14) + 34);
        TitleRow.Height = new GridLength(title);
        Chrome.CaptionHeight = title;
    }

    /// <summary>A maximised window reaches past the screen by its frame: keep the content on the screen.</summary>
    void FitMaximised()
    {
        var t = SystemParameters.WindowResizeBorderThickness;
        Root.Margin = WindowState == WindowState.Maximized ? new Thickness(t.Left + 4, t.Top + 4, t.Right + 4, t.Bottom + 4) : default;
    }

    /// <summary>Keep-alive and status polling only while they are needed (KiteOS ping, on_status_timer).</summary>
    void Watch()
    {
        bool shown = IsVisible && WindowState != WindowState.Minimized;
        if (IsVisible) { if (!pingTimer.IsEnabled) { pingTimer.Start(); Call(agent.Ping); } }
        else pingTimer.Stop();
        bool status = shown && page == "main" && phone is not null;
        if (status && !statusTimer.IsEnabled)
        {
            statusTimer.Start();
            AskStatus();
        }
        else if (!status) statusTimer.Stop();
    }

    void OnStatusTimer()
    {
        if (IsVisible && WindowState != WindowState.Minimized && phone is not null && page == "main") AskStatus();
        else statusTimer.Stop();
    }

    // ------------------------------------------------------------ agent
    /// <summary>Runs an agent call; its error shows as the banner (never ends the window).</summary>
    internal void Call(Action act)
    {
        try { act(); }
        catch (PhoneError e) { ShowBanner(e.Message, "error"); }
        catch (Exception e) when (e is InvalidOperationException or IOException or TimeoutException)
        {
            ShowBanner(e.Message, "error");
        }
    }

    internal async void CallAsync(Func<Task> act, Action? done = null)
    {
        try
        {
            await act();
            done?.Invoke();
        }
        catch (PhoneError e) { ShowBanner(e.Message, "error"); }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is InvalidOperationException or IOException or TimeoutException)
        {
            ShowBanner(e.Message, "error");
        }
    }

    void OnMessage(string kind, string text)
    {
        if (kind == "paired")
        {
            adding = false;
            ShowBanner($"{text} is paired.", null);
            Refresh();
        }
        else ShowBanner(text, kind == "error" ? "error" : null);
    }

    internal void Refresh()
    {
        try { state = agent.State; }
        catch (PhoneError e) { ShowBanner(e.Message, "error"); return; }
        OnState();
    }

    void OnState()
    {
        // every paired phone, the one in use first
        var active = state.ActivePhone;
        phones = active is null ? state.Phones : [active, .. state.Phones.Where(p => p != active)];
        phone = active;
        ShowOther();
        picture.Show(state.Settings);
        FitPicture();
        if (!state.Installed) ShowPage("tools");
        else if (phone is null || adding)
        {
            ShowPage("pair");
            pairPage.Show(state.Pairing);
        }
        else
        {
            ShowPage(wantSettings ? "settings" : "main");
            ShowPhone();
            settingsPage.Show(state, phone, phones);
        }
        Watch();
    }

    void ShowPage(string name)
    {
        if (name == page) { UpdateTitle(); return; }
        page = name;
        toolsPage.Visibility = name == "tools" ? Visibility.Visible : Visibility.Collapsed;
        pairPage.Visibility = name == "pair" ? Visibility.Visible : Visibility.Collapsed;
        mainPage.Visibility = name == "main" ? Visibility.Visible : Visibility.Collapsed;
        settingsPage.Visibility = name == "settings" ? Visibility.Visible : Visibility.Collapsed;
        // the library pages read only while they are shown
        photosPage.ShowNow(name == "main" && tab == "photos");
        filesPage.ShowNow(name == "main" && tab == "files");
        managePage.ShowNow(name == "main" && tab == "manage");
        UpdateTitle();
    }

    void FitPicture()
    {
        if (TitleBar.ActualWidth > 0 && tabs.ActualWidth > 0)
            picture.Fit(TitleBar.ActualWidth, tabs.ActualWidth, CaptionButtons);
    }

    void UpdateTitle()
    {
        tabs.Visibility = picture.Visibility = page == "main" ? Visibility.Visible : Visibility.Collapsed;
        backButton.Visibility = page == "settings" || (page == "pair" && phone is not null) ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Shows a tab: apps, photos, files or manage.</summary>
    internal void SelectTab(string name)
    {
        tabs.Select(name);
        ShowTab(name);
    }

    void ShowTab(string name)
    {
        tab = name;
        appsPage.Visibility = name == "apps" ? Visibility.Visible : Visibility.Collapsed;
        photosPage.Visibility = name == "photos" ? Visibility.Visible : Visibility.Collapsed;
        filesPage.Visibility = name == "files" ? Visibility.Visible : Visibility.Collapsed;
        managePage.Visibility = name == "manage" ? Visibility.Visible : Visibility.Collapsed;
        photosPage.ShowNow(name == "photos");
        filesPage.ShowNow(name == "files");
        managePage.ShowNow(name == "manage");
    }

    // ------------------------------------------------------------ banners
    /// <summary>KiteOS show_banner: the newest message, closable; "... is not connected" goes by itself once
    /// the phone is back.</summary>
    internal void ShowBanner(string text, string? kind)
    {
        MsgBox.Children.Clear();
        Banner? b = null;
        b = new Banner(text, kind, () => MsgBox.Children.Remove(b)) { Away = text.Contains("is not connected") };
        MsgBox.Children.Add(b);
    }

    /// <summary>KiteOS show_other: a note for each other device plugged in (unauthorised, ...).</summary>
    void ShowOther()
    {
        string look = string.Join("\n", state.Other.Select(o => o.Serial + "|" + o.Why));
        if (look == otherLook) return;
        otherLook = look;
        OtherBox.Children.Clear();
        foreach (var o in state.Other)
            OtherBox.Children.Add(new Banner(Words.Other.TryGetValue(o.Why, out var w) ? w : o.Why, "warning"));
    }

    // ------------------------------------------------------------ pages
    FrameworkElement BuildTools()
    {
        // Only seen when the tools KiteOS Phone carries are gone (a broken copy): it ships scrcpy and adb itself.
        var box = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 520 };
        var icon = Ui.Glyph(Ui.GPhone, 48, "TextFillColorSecondaryBrush");
        icon.Margin = new Thickness(0, 0, 0, 12);
        box.Children.Add(icon);
        var head = Ui.Text("The phone tools are missing", TextKind.Title);
        head.HorizontalAlignment = HorizontalAlignment.Center;
        box.Children.Add(head);
        var text = Ui.Text("The phone tools that come with KiteOS Phone are missing. Put the tools folder back beside " +
                           "KitePhone.exe (download KiteOS Phone again).", TextKind.Muted, wrap: true);
        text.TextAlignment = TextAlignment.Center;
        text.Margin = new Thickness(0, 8, 0, 0);
        box.Children.Add(text);
        return box;
    }

    /// <summary>KiteOS start_pairing.</summary>
    internal void StartPairing() => CallAsync(async () => { await agent.StartPairingAsync(); }, Refresh);

    /// <summary>KiteOS add_phone: pair another phone: the pairing page, with Back.</summary>
    internal void AddPhone()
    {
        adding = true;
        wantSettings = false;
        ShowPage("pair");
        pairPage.Show(state.Pairing);
        Watch();
    }

    void GoBack()
    {
        if (adding)
        {
            adding = false;
            if (state.Pairing is not null) Call(agent.CancelPairing);
            Refresh();
        }
        else OpenSettings(false);
    }

    internal void OpenSettings(bool on)
    {
        wantSettings = on;
        if (phone is not null && state.Installed)
        {
            ShowPage(on ? "settings" : "main");
            if (on) settingsPage.Show(state, phone, phones);
            Watch();
        }
    }

    /// <summary>KiteOS forget: confirm, then forget it.</summary>
    internal void Forget(PhoneInfo? which)
    {
        var p = which ?? phone;
        if (p is null) return;
        if (Dialog.Confirm(this, $"Forget {p.Name}?",
                "Its windows close and its app list, icons and launchers are removed from this computer. To pair it " +
                "again you scan a new code.", "Forget", destructive: true))
            Call(() => agent.Forget(p.Id));
    }
}

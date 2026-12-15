// Toasts (KiteOS extras.py show_note / on_note_signal over org.freedesktop.Notifications, and notify-send -a
// Phone for the agent's own messages). Windows: WinRT toasts under the AppUserModelID Paths.AppId, which an
// unpackaged app may use once a Start shortcut carries it (IShellLinks.EnsureAppShortcut).
//
// A phone notification: the app's name as the attribution line, title as the first line (KiteOS summary:
// title, else the app's name), text as the second, and as the picture beside it (appLogoOverride) the
// sender's picture when the phone sent one, else the app's icon. A click on the body opens the app here
// ("open|<key>", KiteOS action "default"); up to 3 buttons press the phone's ("press|<key>|<index>",
// KiteOS "press-<index>"). The same key replaces (Tag/Group from a hash of the key). Dismissed by the
// person (UserCanceled, KiteOS reason 2) closes it on the phone; timed out or hidden does not.
//
// One already in the phone's tray when it connected (companion 1.0.44 "earlier", owner 2026-12-15) goes quietly
// into the notification centre: SuppressPopup, silent audio, and the phone's own time as the displayTimestamp.
// A reconnect sends those again: the same key replaces the toast already there, so none shows twice.
//
// Clicks come back through the toast object's own Activated event while this process runs (there is no
// COM activator: a toast clicked in the notification centre after KiteOS Phone ended does nothing), so the
// phone's toasts left from an earlier run are cleared at start.
using System.Security.Cryptography;
using System.Windows.Threading;
using System.Xml;
using Windows.UI.Notifications;
using KitePhone.Core;

namespace KitePhone.Win;

public sealed class Notifier : INotifier
{
    const string PhoneGroup = "phone";
    const string AgentGroup = "agent";
    const int NOTES_KEPT = 200;                   // KiteOS extras.NOTES_KEPT

    readonly IShellLinks links;
    readonly Dispatcher ui;
    ToastNotifier? notifier;
    bool ready;
    int agentCount;
    // key -> its toast (kept so its events stay connected), oldest first
    readonly Dictionary<string, ToastNotification> toasts = [];
    readonly LinkedList<string> order = new();

    public event Action<string>? Activated;
    public event Action<string, int>? ButtonPressed;
    public event Action<string>? Dismissed;

    public Notifier(IShellLinks shellLinks)
    {
        links = shellLinks;
        ui = Dispatcher.CurrentDispatcher;
        Ensure();
        // old ones cannot be acted on after a restart (their phone keys are gone)
        try { ToastNotificationManager.History.Clear(Paths.AppId); }
        catch (Exception e) { Trace.WriteLine("KiteOS Phone: toasts: " + e.Message); }
    }

    bool Ensure()
    {
        if (ready)
            return notifier is not null;
        ready = true;
        links.EnsureAppShortcut();
        try { notifier = ToastNotificationManager.CreateToastNotifier(Paths.AppId); }
        catch (Exception e)
        {
            Trace.WriteLine("KiteOS Phone: toasts unavailable: " + e.Message);
            notifier = null;
        }
        return notifier is not null;
    }

    /// <summary>Whether Windows lets KiteOS Phone show toasts (Settings > System > Notifications).</summary>
    public bool Enabled
    {
        get
        {
            try { return Ensure() && notifier!.Setting == NotificationSetting.Enabled; }
            catch (Exception) { return false; }
        }
    }

    public void Notify(string text)
    {
        if (!Ensure() || string.IsNullOrWhiteSpace(text))
            return;
        var xml = Xml(w =>
        {
            w.WriteStartElement("toast");
            w.WriteStartElement("visual");
            w.WriteStartElement("binding");
            w.WriteAttributeString("template", "ToastGeneric");
            w.WriteElementString("text", "Phone");            // notify-send -a Phone ... Phone <text>
            w.WriteElementString("text", text);
            w.WriteEndElement();
            w.WriteEndElement();
            w.WriteEndElement();
        });
        var toast = new ToastNotification(xml) { Tag = "m" + (agentCount++ % 20), Group = AgentGroup };
        Show(toast);
    }

    public void ShowPhoneNotification(string key, string phoneId, string package, string app, string title,
        string text, string iconPng, string picturePng, IReadOnlyList<(int Index, string Title)> buttons,
        bool quiet = false, long when = 0)
    {
        if (!Ensure() || string.IsNullOrEmpty(key))
            return;
        // the sender's picture (a contact's photo) when there is one, else the app's icon
        string logo = File.Exists(picturePng) ? picturePng : File.Exists(iconPng) ? iconPng : "";
        string summary = string.IsNullOrEmpty(title) ? app : title;
        var xml = Xml(w =>
        {
            w.WriteStartElement("toast");
            w.WriteAttributeString("launch", "open|" + key);
            w.WriteAttributeString("activationType", "foreground");
            if (quiet && PhoneNotes.DisplayTimestamp(when, DateTimeOffset.UtcNow) is { } stamp)
                w.WriteAttributeString("displayTimestamp", stamp);
            w.WriteStartElement("visual");
            w.WriteStartElement("binding");
            w.WriteAttributeString("template", "ToastGeneric");
            w.WriteElementString("text", Clip(summary, 200));
            if (!string.IsNullOrEmpty(text))
                w.WriteElementString("text", Clip(text, 1000));
            if (logo != "")
            {
                w.WriteStartElement("image");
                w.WriteAttributeString("placement", "appLogoOverride");
                w.WriteAttributeString("src", new Uri(logo).AbsoluteUri);
                w.WriteEndElement();
            }
            if (!string.IsNullOrEmpty(app))
            {
                w.WriteStartElement("text");
                w.WriteAttributeString("placement", "attribution");
                w.WriteString(Clip(app, 100));
                w.WriteEndElement();
            }
            w.WriteEndElement();
            w.WriteEndElement();
            if (quiet)
            {
                w.WriteStartElement("audio");
                w.WriteAttributeString("silent", "true");
                w.WriteEndElement();
            }
            var list = buttons.Where(b => !string.IsNullOrWhiteSpace(b.Title)).Take(3).ToList();
            if (list.Count > 0)
            {
                w.WriteStartElement("actions");
                foreach (var (index, label) in list)
                {
                    w.WriteStartElement("action");
                    w.WriteAttributeString("content", Clip(label, 60));
                    w.WriteAttributeString("arguments", $"press|{key}|{index}");
                    w.WriteAttributeString("activationType", "foreground");
                    w.WriteEndElement();
                }
                w.WriteEndElement();
            }
            w.WriteEndElement();
        });

        Forget(key);
        // quiet: straight into the notification centre, no pop-up
        var toast = new ToastNotification(xml) { Tag = TagOf(key), Group = PhoneGroup, SuppressPopup = quiet };
        toast.Activated += (_, args) =>
        {
            var a = (args as ToastActivatedEventArgs)?.Arguments ?? "";
            ui.BeginInvoke(() => OnActivated(a));
        };
        toast.Dismissed += (_, args) =>
        {
            if (args.Reason == ToastDismissalReason.UserCanceled)
                ui.BeginInvoke(() =>
                {
                    Forget(key);
                    Dismissed?.Invoke(key);
                });
        };
        toasts[key] = toast;
        order.AddLast(key);
        while (order.Count > NOTES_KEPT)
            Forget(order.First!.Value);
        Show(toast);
    }

    public void RemovePhoneNotification(string key)
    {
        Forget(key);
        try { ToastNotificationManager.History.Remove(TagOf(key), PhoneGroup, Paths.AppId); }
        catch (Exception e) { Trace.WriteLine("KiteOS Phone: toast remove: " + e.Message); }
    }

    public void RemoveAllPhoneNotifications()
    {
        toasts.Clear();
        order.Clear();
        try { ToastNotificationManager.History.RemoveGroup(PhoneGroup, Paths.AppId); }
        catch (Exception e) { Trace.WriteLine("KiteOS Phone: toast remove: " + e.Message); }
    }

    void OnActivated(string args)
    {
        if (args.StartsWith("open|", StringComparison.Ordinal))
        {
            Activated?.Invoke(args[5..]);
        }
        else if (args.StartsWith("press|", StringComparison.Ordinal))
        {
            // the key may hold "|" itself (Android's keys do): the index is after the last one
            int bar = args.LastIndexOf('|');
            if (bar > 6 && int.TryParse(args[(bar + 1)..], out var index))
                ButtonPressed?.Invoke(args[6..bar], index);
        }
    }

    void Show(ToastNotification toast)
    {
        try { notifier!.Show(toast); }
        catch (Exception e) { Trace.WriteLine("KiteOS Phone: toast: " + e.Message); }
    }

    void Forget(string key)
    {
        if (toasts.Remove(key))
            order.Remove(key);
    }

    /// <summary>A short tag from the key (Windows allows 64 characters; 16 is safe everywhere).</summary>
    static string TagOf(string key) =>
        Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(key)))[..16].ToLowerInvariant();

    /// <summary>Text from the phone made safe for the toast's XML (no characters XML cannot hold) and short.</summary>
    static string Clip(string s, int n)
    {
        var sb = new StringBuilder(Math.Min(s.Length, n + 1));
        for (int i = 0; i < s.Length && sb.Length < n; i++)
        {
            char c = s[i];
            if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
            {
                if (sb.Length + 2 > n)
                    break;
                sb.Append(c).Append(s[++i]);
            }
            else if (XmlConvert.IsXmlChar(c))
            {
                sb.Append(c);
            }
        }
        return sb.Length < s.Length && sb.Length >= n ? sb.ToString(0, Math.Max(0, n - 1)) + "…" : sb.ToString();
    }

    static Windows.Data.Xml.Dom.XmlDocument Xml(Action<XmlWriter> write)
    {
        var sb = new StringBuilder();
        using (var w = XmlWriter.Create(sb, new XmlWriterSettings { OmitXmlDeclaration = true }))
            write(w);
        var doc = new Windows.Data.Xml.Dom.XmlDocument();
        doc.LoadXml(sb.ToString());
        return doc;
    }
}

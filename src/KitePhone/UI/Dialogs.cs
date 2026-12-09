// Confirm and ask-for-a-name dialogs in the window's own look (KiteOS kiteui.confirm, kiteui.ask_text).
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;

namespace KitePhone.UI;

internal sealed class Dialog : Window
{
    readonly TextBox? entry;

    Dialog(Window? owner, string title, string? text, string ok, bool destructive, string? value)
    {
        Title = "Phone";
        Owner = owner;
        WindowStartupLocation = owner is not null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        SizeToContent = SizeToContent.Height;
        Width = Ui.Px(440);

        var body = new StackPanel { Margin = new Thickness(24, 20, 24, 24) };
        var head = Ui.Text(title, TextKind.Title, wrap: true);
        head.Margin = new Thickness(0, 0, 0, 10);
        body.Children.Add(head);
        if (!string.IsNullOrEmpty(text))
            body.Children.Add(Ui.Text(text, TextKind.Body, wrap: true));
        if (value is not null)
        {
            entry = new TextBox { Text = value, FontSize = Ui.Px(14), Margin = new Thickness(0, 4, 0, 0) };
            Ui.AutomationName(entry, title);
            body.Children.Add(entry);
        }

        var okButton = Ui.Button(ok, kind: destructive ? ButtonKind.Danger : ButtonKind.Accent);
        okButton.MinWidth = Ui.Px(110);
        okButton.IsDefault = !destructive || value is not null;
        okButton.Click += (_, _) => DialogResult = true;
        var cancel = Ui.Button("Cancel");
        cancel.MinWidth = Ui.Px(110);
        cancel.IsCancel = true;
        cancel.Margin = new Thickness(8, 0, 0, 0);
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 24, 0, 0),
        };
        buttons.Children.Add(okButton);
        buttons.Children.Add(cancel);
        body.Children.Add(buttons);
        Content = body;

        Loaded += (_, _) =>
        {
            if (entry is not null)
            {
                entry.Focus();
                // the name without its extension chosen, as Explorer does
                int dot = entry.Text.LastIndexOf('.');
                entry.Select(0, dot > 0 ? dot : entry.Text.Length);
            }
            else (destructive ? cancel : okButton).Focus();
        };
    }

    /// <summary>KiteOS kiteui.confirm: true when OK was chosen.</summary>
    public static bool Confirm(Window? owner, string title, string text, string ok, bool destructive) =>
        new Dialog(owner, title, text, ok, destructive, null).ShowDialog() == true;

    /// <summary>KiteOS kiteui.ask_text: the text typed, or null.</summary>
    public static string? AskText(Window? owner, string title, string value, string ok)
    {
        var d = new Dialog(owner, title, null, ok, false, value);
        return d.ShowDialog() == true ? d.entry!.Text.Trim() : null;
    }
}

/// <summary>Windows' known folders (KiteOS: GLib user special dirs).</summary>
internal static class KnownFolders
{
    static readonly Guid DownloadsId = new("374DE290-123F-4565-9164-39C4925E467B");

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int SHGetKnownFolderPath(in Guid rfid, uint flags, IntPtr token, out IntPtr path);

    /// <summary>The person's Downloads folder (FOLDERID_Downloads), wherever it was moved to.</summary>
    public static string Downloads()
    {
        try
        {
            if (SHGetKnownFolderPath(DownloadsId, 0, IntPtr.Zero, out var p) == 0)
            {
                try { return Marshal.PtrToStringUni(p) ?? Fallback(); }
                finally { Marshal.FreeCoTaskMem(p); }
            }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
        return Fallback();

        static string Fallback() => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    /// <summary>Pictures > Phone (KiteOS pages.pictures_dir()/Phone).</summary>
    public static string PicturesPhone() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Phone");
}

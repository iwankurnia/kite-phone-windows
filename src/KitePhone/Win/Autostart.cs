// Start in the tray at sign-in (KiteOS: the XDG autostart entry org.kiteos.Phone.agent.desktop running
// `phonectl start`). HKCU\Software\Microsoft\Windows\CurrentVersion\Run\KiteOS Phone = "<exe>" --tray.
// The exe is portable: "on" only while the value still names this exe; Set(true) writes it again.
using Microsoft.Win32;
using KitePhone.Core;

namespace KitePhone.Win;

public sealed class Autostart : IAutostart
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ValueName = "KiteOS Phone";

    static string Command => $"\"{Environment.ProcessPath ?? Path.Combine(Paths.AppDir, "KitePhone.exe")}\" --tray";

    public bool IsOn
    {
        get
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(RunKey);
                return k?.GetValue(ValueName) is string v && string.Equals(v, Command, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception e) when (e is System.Security.SecurityException or IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    public void Set(bool on)
    {
        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
            if (on)
                k.SetValue(ValueName, Command, RegistryValueKind.String);
            else if (k.GetValue(ValueName) is not null)
                k.DeleteValue(ValueName, false);
        }
        catch (Exception e) when (e is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
            Trace.WriteLine("KiteOS Phone: start at sign-in: " + e.Message);
        }
    }
}

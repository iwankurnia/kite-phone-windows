// The phone's notifications as the Phone window and the toasts see them (KiteOS kitephone/sessions.py note_counts and
// badge_text; kiteshell notify's x-kite-time): pure helpers, no Windows parts, so the tests and the UI check use them.
using System.Globalization;

namespace KitePhone.Core;

public static class PhoneNotes
{
    /// <summary>The badge's red (KiteOS .kite-phone-badge, #e0323b), with white bold text.</summary>
    public const string BadgeColour = "#E0323B";

    /// <summary>A tile's badge: "" for none, "1".."9", "9+" above nine (as KiteOS's bell and Start).</summary>
    public static string BadgeText(int count) => count <= 0 ? "" : count > 9 ? "9+" : count.ToString(CultureInfo.InvariantCulture);

    /// <summary>{package: how many of PHONE's notifications from it are shown here now} from the notifications kept
    /// (phone, package): posted and not yet removed or dismissed. Ones without a package count for none.</summary>
    public static Dictionary<string, int> Counts(IEnumerable<(string Phone, string Package)> notes, string phoneId)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (phone, package) in notes)
            if (phone == phoneId && package.Length > 0)
                counts[package] = counts.GetValueOrDefault(package) + 1;
        return counts;
    }

    /// <summary>The toast's displayTimestamp for a notification the phone says came at WHEN (ms since 1970): ISO 8601
    /// in UTC, or null when the phone did not say (0), or said something before 2000 or later than NOW (a clock
    /// that is off: Windows' own time is shown then).</summary>
    public static string? DisplayTimestamp(long when, DateTimeOffset now)
    {
        if (when <= 0)
            return null;
        DateTimeOffset at;
        try
        {
            at = DateTimeOffset.FromUnixTimeMilliseconds(when);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
        if (at.Year < 2000 || at > now.AddMinutes(1))
            return null;
        return at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
    }
}

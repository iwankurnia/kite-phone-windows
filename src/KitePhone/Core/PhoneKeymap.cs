// KiteOS kite-phone-keymap.hpp + kite-phone-swipe.hpp on Windows: what a key does in a phone app's frame
// (owner, 2026-12-09). With a video in the frame (the app has a media player, or a video view covers half
// of it):
//
//   Up / Down             a swipe on the phone: a finger from the middle through 40 % of the height,
//                         200 ms, let go while moving (Down: the finger goes up, the next video)
//   Space                 play / pause: the phone's media key, or a tap in the middle with no player
//   Left / Right          rewind / fast-forward (media keys: the player seeks)
//
// and in every phone frame Ctrl+Up / Ctrl+Down is one mouse-wheel step. Everywhere else the keys are the
// app's, and so is every key while the app's focus is a text field. The phone's companion (1.0.29+) says
// what its apps are doing (its events stream); the agent keeps it here. With nothing said (an older
// companion, the phone's own screen, the stream gone) only Ctrl+Up and Ctrl+Down are taken. Shift, Alt or
// the Windows key held: nothing is taken.
namespace KitePhone.Core;

public enum PhoneKeyAction { Pass, Swipe, Wheel, Media, Tap }

public readonly record struct PhoneKeyDecision(PhoneKeyAction Action, string? Media = null, bool Repeats = false);

/// <summary>What the phone says about one app: Known (it says it at all), Typing (its focus is a text
/// field), Player (it has a media player, playing or paused), Video (a video view covers half its window).</summary>
public readonly record struct PhoneAppState(bool Known, bool Typing, bool Player, bool Video);

/// <summary>What the companion says the apps shown here are doing: package lists.</summary>
public sealed record ShownApps(IReadOnlyList<string> Typing, IReadOnlyList<string> Players, IReadOnlyList<string> Videos)
{
    public static readonly ShownApps None = new([], [], []);
}

public static class PhoneKeymap
{
    public const int VK_SPACE = 0x20, VK_LEFT = 0x25, VK_UP = 0x26, VK_RIGHT = 0x27, VK_DOWN = 0x28;

    // kite-phone-swipe.hpp
    public const double SwipeFraction = 0.4;
    public const int SwipeMs = 200;
    public const int SwipeTickMs = 8;
    public const int FirstRepeatMs = 400;
    public const int RepeatMs = 350;
    public const int WheelRepeatMs = 120;

    /// <summary>Where the finger is ELAPSED ms into a swipe, in pixels from where it touched (negative = up).</summary>
    public static double SwipeOffset(double height, double elapsedMs, bool downKey)
    {
        double part = elapsedMs <= 0 ? 0 : elapsedMs >= SwipeMs ? 1 : elapsedMs / SwipeMs;
        return (downKey ? -1 : 1) * SwipeFraction * height * part;
    }

    public static bool SwipeDone(double elapsedMs) => elapsedMs >= SwipeMs;

    /// <summary>VK pressed with CTRL (and OTHER: Shift, Alt or Windows) in a frame whose app is in STATE.</summary>
    public static PhoneKeyDecision Decide(int vk, bool ctrl, bool other, PhoneAppState state)
    {
        if (other || state.Typing)
            return default;
        bool media = state.Known && (state.Player || state.Video);
        return vk switch
        {
            VK_UP or VK_DOWN when ctrl => new(PhoneKeyAction.Wheel, null, true),
            VK_UP or VK_DOWN when media => new(PhoneKeyAction.Swipe, null, true),
            VK_SPACE when !ctrl && media => state.Player ? new(PhoneKeyAction.Media, "play-pause") : new(PhoneKeyAction.Tap),
            VK_LEFT when !ctrl && media && state.Player => new(PhoneKeyAction.Media, "rewind", true),
            VK_RIGHT when !ctrl && media && state.Player => new(PhoneKeyAction.Media, "fast-forward", true),
            _ => default,
        };
    }

    public static bool Handles(int vk) => vk is VK_UP or VK_DOWN or VK_SPACE or VK_LEFT or VK_RIGHT;

    // ---- what the apps are doing, per phone (the agent sets it from the companion's events)

    static readonly object gate = new();
    static readonly Dictionary<string, ShownApps> shown = [];

    /// <summary>The companion said (hello, apps) what the apps shown here are doing; null = not said / gone.</summary>
    /// <summary>`KitePhone keys`: what the key hook sees in each open frame (set by the hook's host).</summary>
    public static Func<string>? Describe { get; set; }

    /// <summary>What the phones last said, for `KitePhone keys`.</summary>
    public static string Shown()
    {
        lock (gate)
            return shown.Count == 0 ? "  (no phone has said anything)\n" : string.Concat(shown.Select(kv =>
                $"  {kv.Key}: typing [{string.Join(", ", kv.Value.Typing)}] players [{string.Join(", ", kv.Value.Players)}] videos [{string.Join(", ", kv.Value.Videos)}]\n"));
    }

    public static void SetApps(string phoneId, ShownApps? apps)
    {
        lock (gate)
        {
            if (apps is null)
                shown.Remove(phoneId);
            else
                shown[phoneId] = apps;
        }
    }

    /// <summary>What the phone says about the app of an app id phone.&lt;phone&gt;.&lt;package&gt;. The phone's
    /// own screen ("screen") is never known.</summary>
    public static PhoneAppState StateOf(string appId)
    {
        var (phone, package) = SplitAppId(appId);
        if (phone.Length == 0 || package.Length == 0 || package == "screen")
            return default;
        lock (gate)
            return shown.TryGetValue(phone, out var a)
                ? new(true, a.Typing.Contains(package), a.Players.Contains(package), a.Videos.Contains(package))
                : default;
    }

    /// <summary>"KiteOS.Phone.&lt;phone&gt;.&lt;package&gt;" (this app's frames, Paths.AppIdFor) or KiteOS's
    /// "phone.&lt;phone&gt;.&lt;package&gt;" -> (phone, package); ("", "") when it is not one. 1.0.5 and 1.0.6
    /// knew only KiteOS's form, so no frame was ever known and only Ctrl+Up / Ctrl+Down worked (2026-12-10).</summary>
    public static (string Phone, string Package) SplitAppId(string appId)
    {
        int start;
        if (appId.StartsWith(Paths.AppId + ".", StringComparison.Ordinal))
            start = Paths.AppId.Length + 1;
        else if (appId.StartsWith("phone.", StringComparison.Ordinal))
            start = 6;
        else
            return ("", "");
        int dot = appId.IndexOf('.', start);
        if (dot <= start || dot == appId.Length - 1)
            return ("", "");
        var phone = appId[start..dot];
        foreach (var c in phone)
            if (!(c is >= 'a' and <= 'z' or >= '0' and <= '9'))
                return ("", "");
        return (phone, appId[(dot + 1)..]);
    }
}

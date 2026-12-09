// KiteOS kite-phone-keymap.hpp on Windows: what a key does in a phone app's frame. Every key reaches the app
// as typed (owner, 2026-12-10: detecting typing, videos and pagers on the phone was too complicated and
// unreliable, and is gone), except
//
//   Ctrl+Up / Ctrl+Down   one mouse-wheel step, held: again after 400 ms, then every 120 ms
//
// Shift, Alt or the Windows key held as well: nothing is taken.
namespace KitePhone.Core;

public enum PhoneKeyAction { Pass, Wheel }

public readonly record struct PhoneKeyDecision(PhoneKeyAction Action, bool Repeats = false);

public static class PhoneKeymap
{
    public const int VK_UP = 0x26, VK_DOWN = 0x28;

    public const int FirstRepeatMs = 400;
    public const int WheelRepeatMs = 120;

    /// <summary>VK pressed with CTRL (and OTHER: Shift, Alt or Windows) in a phone app's frame.</summary>
    public static PhoneKeyDecision Decide(int vk, bool ctrl, bool other) =>
        ctrl && !other && vk is VK_UP or VK_DOWN ? new(PhoneKeyAction.Wheel, true) : default;

    public static bool Handles(int vk) => vk is VK_UP or VK_DOWN;

    /// <summary>`KitePhone keys`: what the key hook sees (set by the hook's host).</summary>
    public static Func<string>? Describe { get; set; }
}

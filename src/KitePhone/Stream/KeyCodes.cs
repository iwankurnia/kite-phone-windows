// A Windows key as an Android key event, as a hardware keyboard's would reach the app (what scrcpy did for us with
// --keyboard=sdk --raw-key-events: keyboard_sdk.c convert_keycode / convert_meta_state). Windows' virtual keys for
// letters already follow the keyboard layout (AZERTY's A key is VK_A); the rest are the key's place.
namespace KitePhone.Stream;

public static class AndroidKey
{
    public const uint Home = 3, Back = 4, DpadUp = 19, DpadDown = 20, DpadLeft = 21, DpadRight = 22, A = 29,
        Digit0 = 7, Comma = 55, Period = 56, AltLeft = 57, AltRight = 58, ShiftLeft = 59, ShiftRight = 60, Tab = 61,
        Space = 62, Enter = 66, Del = 67, Grave = 68, Minus = 69, EqualsKey = 70, LeftBracket = 71, RightBracket = 72,
        Backslash = 73, Semicolon = 74, Apostrophe = 75, Slash = 76, Menu = 82, PageUp = 92, PageDown = 93,
        Escape = 111, ForwardDel = 112, CtrlLeft = 113, CtrlRight = 114, CapsLock = 115, ScrollLock = 116,
        Break = 121, MoveHome = 122, MoveEnd = 123, Insert = 124, F1 = 131, NumLock = 143, Numpad0 = 144,
        NumpadDivide = 154, NumpadMultiply = 155, NumpadSubtract = 156, NumpadAdd = 157, NumpadDot = 158,
        NumpadEnter = 160, AppSwitch = 187, Sysrq = 120;
}

public static class AndroidMeta
{
    public const uint ShiftOn = 0x1, AltOn = 0x2, AltLeftOn = 0x10, AltRightOn = 0x20, ShiftLeftOn = 0x40,
        ShiftRightOn = 0x80, CtrlOn = 0x1000, CtrlLeftOn = 0x2000, CtrlRightOn = 0x4000, CapsLockOn = 0x100000,
        NumLockOn = 0x200000;
}

public static class KeyCodes
{
    public const int VK_BACK = 0x08, VK_TAB = 0x09, VK_RETURN = 0x0D, VK_SHIFT = 0x10, VK_CONTROL = 0x11,
        VK_MENU = 0x12, VK_PAUSE = 0x13, VK_CAPITAL = 0x14, VK_ESCAPE = 0x1B, VK_SPACE = 0x20, VK_PRIOR = 0x21,
        VK_NEXT = 0x22, VK_END = 0x23, VK_HOME = 0x24, VK_LEFT = 0x25, VK_UP = 0x26, VK_RIGHT = 0x27, VK_DOWN = 0x28,
        VK_SNAPSHOT = 0x2C, VK_INSERT = 0x2D, VK_DELETE = 0x2E, VK_LWIN = 0x5B, VK_RWIN = 0x5C, VK_APPS = 0x5D,
        VK_NUMPAD0 = 0x60, VK_MULTIPLY = 0x6A, VK_ADD = 0x6B, VK_SUBTRACT = 0x6D, VK_DECIMAL = 0x6E,
        VK_DIVIDE = 0x6F, VK_F1 = 0x70, VK_F12 = 0x7B, VK_NUMLOCK = 0x90, VK_SCROLL = 0x91, VK_LSHIFT = 0xA0,
        VK_RSHIFT = 0xA1, VK_LCONTROL = 0xA2, VK_RCONTROL = 0xA3, VK_LMENU = 0xA4, VK_RMENU = 0xA5,
        VK_OEM_1 = 0xBA, VK_OEM_PLUS = 0xBB, VK_OEM_COMMA = 0xBC, VK_OEM_MINUS = 0xBD, VK_OEM_PERIOD = 0xBE,
        VK_OEM_2 = 0xBF, VK_OEM_3 = 0xC0, VK_OEM_4 = 0xDB, VK_OEM_5 = 0xDC, VK_OEM_6 = 0xDD, VK_OEM_7 = 0xDE,
        VK_OEM_102 = 0xE2;

    /// <summary>The Android key for a key event. VK is the message's key (VK_SHIFT, VK_CONTROL, VK_MENU are told
    /// left from right by EXTENDED and SCAN, as the message gives them); null: not sent (Windows keys, media keys).</summary>
    public static uint? Android(int vk, bool extended = false, int scan = 0)
    {
        if (vk is >= 0x41 and <= 0x5A)
            return AndroidKey.A + (uint)(vk - 0x41);
        if (vk is >= 0x30 and <= 0x39)
            return AndroidKey.Digit0 + (uint)(vk - 0x30);
        if (vk is >= VK_NUMPAD0 and <= VK_NUMPAD0 + 9)
            return AndroidKey.Numpad0 + (uint)(vk - VK_NUMPAD0);
        if (vk is >= VK_F1 and <= VK_F12)
            return AndroidKey.F1 + (uint)(vk - VK_F1);
        return vk switch
        {
            VK_RETURN => extended ? AndroidKey.NumpadEnter : AndroidKey.Enter,
            VK_TAB => AndroidKey.Tab,
            VK_SPACE => AndroidKey.Space,
            VK_BACK => AndroidKey.Del,
            VK_DELETE => AndroidKey.ForwardDel,
            VK_ESCAPE => AndroidKey.Escape,
            VK_INSERT => AndroidKey.Insert,
            VK_HOME => AndroidKey.MoveHome,
            VK_END => AndroidKey.MoveEnd,
            VK_PRIOR => AndroidKey.PageUp,
            VK_NEXT => AndroidKey.PageDown,
            VK_LEFT => AndroidKey.DpadLeft,
            VK_RIGHT => AndroidKey.DpadRight,
            VK_UP => AndroidKey.DpadUp,
            VK_DOWN => AndroidKey.DpadDown,
            VK_OEM_1 => AndroidKey.Semicolon,
            VK_OEM_PLUS => AndroidKey.EqualsKey,
            VK_OEM_COMMA => AndroidKey.Comma,
            VK_OEM_MINUS => AndroidKey.Minus,
            VK_OEM_PERIOD => AndroidKey.Period,
            VK_OEM_2 => AndroidKey.Slash,
            VK_OEM_3 => AndroidKey.Grave,
            VK_OEM_4 => AndroidKey.LeftBracket,
            VK_OEM_5 => AndroidKey.Backslash,
            VK_OEM_6 => AndroidKey.RightBracket,
            VK_OEM_7 => AndroidKey.Apostrophe,
            VK_OEM_102 => AndroidKey.Backslash,
            VK_MULTIPLY => AndroidKey.NumpadMultiply,
            VK_ADD => AndroidKey.NumpadAdd,
            VK_SUBTRACT => AndroidKey.NumpadSubtract,
            VK_DECIMAL => AndroidKey.NumpadDot,
            VK_DIVIDE => AndroidKey.NumpadDivide,
            VK_NUMLOCK => AndroidKey.NumLock,
            VK_SCROLL => AndroidKey.ScrollLock,
            VK_PAUSE => AndroidKey.Break,
            VK_SNAPSHOT => AndroidKey.Sysrq,
            VK_APPS => AndroidKey.Menu,
            VK_CAPITAL => AndroidKey.CapsLock,
            VK_SHIFT => scan == 0x36 ? AndroidKey.ShiftRight : AndroidKey.ShiftLeft,
            VK_LSHIFT => AndroidKey.ShiftLeft,
            VK_RSHIFT => AndroidKey.ShiftRight,
            VK_CONTROL => extended ? AndroidKey.CtrlRight : AndroidKey.CtrlLeft,
            VK_LCONTROL => AndroidKey.CtrlLeft,
            VK_RCONTROL => AndroidKey.CtrlRight,
            VK_MENU => extended ? AndroidKey.AltRight : AndroidKey.AltLeft,
            VK_LMENU => AndroidKey.AltLeft,
            VK_RMENU => AndroidKey.AltRight,
            _ => null,
        };
    }

    /// <summary>Keys of the number pad (Num Lock is reported on for them, as scrcpy does).</summary>
    public static bool IsKeypad(int vk, bool extended) =>
        vk is >= VK_NUMPAD0 and <= VK_DIVIDE || (vk == VK_RETURN && extended);

    /// <summary>Which modifier keys are down and which locks are on (GetKeyState).</summary>
    public readonly record struct Modifiers(bool LShift, bool RShift, bool LCtrl, bool RCtrl, bool LAlt, bool RAlt,
        bool CapsLock, bool NumLock);

    /// <summary>convert_meta_state + autocomplete_metastate.</summary>
    public static uint MetaState(Modifiers m, bool keypad = false)
    {
        uint s = 0;
        if (m.LShift) s |= AndroidMeta.ShiftLeftOn;
        if (m.RShift) s |= AndroidMeta.ShiftRightOn;
        if (m.LCtrl) s |= AndroidMeta.CtrlLeftOn;
        if (m.RCtrl) s |= AndroidMeta.CtrlRightOn;
        if (m.LAlt) s |= AndroidMeta.AltLeftOn;
        if (m.RAlt) s |= AndroidMeta.AltRightOn;
        if (m.CapsLock) s |= AndroidMeta.CapsLockOn;
        if (m.NumLock || keypad) s |= AndroidMeta.NumLockOn;
        if ((s & (AndroidMeta.ShiftLeftOn | AndroidMeta.ShiftRightOn)) != 0) s |= AndroidMeta.ShiftOn;
        if ((s & (AndroidMeta.CtrlLeftOn | AndroidMeta.CtrlRightOn)) != 0) s |= AndroidMeta.CtrlOn;
        if ((s & (AndroidMeta.AltLeftOn | AndroidMeta.AltRightOn)) != 0) s |= AndroidMeta.AltOn;
        return s;
    }
}

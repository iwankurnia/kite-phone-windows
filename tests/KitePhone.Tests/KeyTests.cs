// Ports of KiteOS compositor/kite-wayfire/tests/phone-keymap.cpp and phone-swipe.cpp, plus the companion's
// "apps" events (tests/shell/test_phone_extras.py test_apps_events_parsed).
using KitePhone.Agent;
using KitePhone.Core;
using static KitePhone.Core.PhoneKeymap;

namespace KitePhone.Tests;

public static class KeyTests
{
    static readonly PhoneAppState YouTube = new(true, false, true, true);   // a player and a video view
    static readonly PhoneAppState TikTok = new(true, false, false, true);   // a video view, no player
    static readonly PhoneAppState Music = new(true, false, true, false);    // a player, no video view
    static readonly PhoneAppState Chat = new(true, false, false, false);    // nothing going on
    static readonly PhoneAppState Unknown = default;                         // older companion, the mirror

    static bool Is(PhoneKeyDecision d, PhoneKeyAction a, string? media = null, bool repeats = false) =>
        d.Action == a && d.Media == media && d.Repeats == repeats;

    public static void KeysWithAPlayer()
    {
        Assert.True(Is(Decide(VK_DOWN, false, false, YouTube), PhoneKeyAction.Swipe, null, true), "Down swipes");
        Assert.True(Is(Decide(VK_UP, false, false, YouTube), PhoneKeyAction.Swipe, null, true), "Up swipes");
        Assert.True(Is(Decide(VK_SPACE, false, false, YouTube), PhoneKeyAction.Media, "play-pause"), "Space plays");
        Assert.True(Is(Decide(VK_LEFT, false, false, YouTube), PhoneKeyAction.Media, "rewind", true), "Left rewinds");
        Assert.True(Is(Decide(VK_RIGHT, false, false, YouTube), PhoneKeyAction.Media, "fast-forward", true), "Right forward");
        Assert.True(Is(Decide(VK_SPACE, false, false, Music), PhoneKeyAction.Media, "play-pause"), "a player alone counts");
        Assert.True(Is(Decide(VK_DOWN, true, false, YouTube), PhoneKeyAction.Wheel, null, true), "Ctrl+Down: the wheel");
    }

    public static void KeysWithAVideoViewOnly()
    {
        Assert.True(Is(Decide(VK_DOWN, false, false, TikTok), PhoneKeyAction.Swipe, null, true), "Down swipes");
        Assert.True(Is(Decide(VK_SPACE, false, false, TikTok), PhoneKeyAction.Tap), "Space taps the middle");
        Assert.True(Is(Decide(VK_LEFT, false, false, TikTok), PhoneKeyAction.Pass), "Left is the app's");
        Assert.True(Is(Decide(VK_RIGHT, false, false, TikTok), PhoneKeyAction.Pass), "Right is the app's");
    }

    public static void KeysWithNoVideo()
    {
        foreach (var s in new[] { Chat, Unknown })
        {
            foreach (var vk in new[] { VK_UP, VK_DOWN, VK_SPACE, VK_LEFT, VK_RIGHT })
                Assert.True(Is(Decide(vk, false, false, s), PhoneKeyAction.Pass), $"{vk:x} is the app's");
            Assert.True(Is(Decide(VK_DOWN, true, false, s), PhoneKeyAction.Wheel, null, true), "Ctrl+Down: the wheel");
            Assert.True(Is(Decide(VK_UP, true, false, s), PhoneKeyAction.Wheel, null, true), "Ctrl+Up: the wheel");
        }
    }

    public static void KeysWhileTyping()
    {
        var typing = new PhoneAppState(true, true, true, true);
        foreach (var vk in new[] { VK_UP, VK_DOWN, VK_SPACE, VK_LEFT, VK_RIGHT })
        {
            Assert.True(Is(Decide(vk, false, false, typing), PhoneKeyAction.Pass), "typing: the app's");
            Assert.True(Is(Decide(vk, true, false, typing), PhoneKeyAction.Pass), "typing: Ctrl too");
        }
        Assert.True(Is(Decide(VK_DOWN, false, true, YouTube), PhoneKeyAction.Pass), "Shift+Down is the app's");
        Assert.True(Is(Decide(VK_SPACE, true, false, YouTube), PhoneKeyAction.Pass), "Ctrl+Space is the app's");
        Assert.True(Is(Decide(0x41, false, false, YouTube), PhoneKeyAction.Pass), "letters are the app's");
    }

    public static void AppStateFromTheCompanion()
    {
        SetApps("aq1", new ShownApps(["com.whatsapp"], ["com.google.android.youtube"],
            ["com.google.android.youtube", "com.zhiliaoapp.musically"]));
        try
        {
            Assert.Equal(new PhoneAppState(true, false, true, true), StateOf("phone.aq1.com.google.android.youtube"));
            Assert.Equal(new PhoneAppState(true, false, false, true), StateOf("phone.aq1.com.zhiliaoapp.musically"));
            Assert.Equal(new PhoneAppState(true, true, false, false), StateOf("phone.aq1.com.whatsapp"));
            Assert.Equal(new PhoneAppState(true, false, false, false), StateOf("phone.aq1.com.zhiliaoapp.musically.lite"));
            Assert.Equal(default(PhoneAppState), StateOf("phone.aq1.screen"));            // the mirror: never known
            Assert.Equal(default(PhoneAppState), StateOf("phone.other.com.whatsapp"));    // that phone says nothing
            Assert.Equal(default(PhoneAppState), StateOf("phone.A!1.com.whatsapp"));      // not a phone id
            // this app's own frames: the id they really carry
            Assert.Equal(new PhoneAppState(true, false, true, true), StateOf(Paths.AppIdFor("aq1", "com.google.android.youtube")));
            Assert.Equal(new PhoneAppState(true, true, false, false), StateOf(Paths.AppIdFor("aq1", "com.whatsapp")));
            Assert.Equal(default(PhoneAppState), StateOf(Paths.ScreenAppId("aq1")));
        }
        finally
        {
            SetApps("aq1", null);
        }
        Assert.Equal(default(PhoneAppState), StateOf("phone.aq1.com.whatsapp"));         // the stream gone
    }

    public static void SwipeNumbers()
    {
        Assert.Equal(0.0, SwipeOffset(1000, 0, true));
        Assert.Equal(-200.0, SwipeOffset(1000, 100, true));      // Down: the finger goes up
        Assert.Equal(400.0, SwipeOffset(1000, 200, false));      // Up: down, 40 % of the height
        Assert.Equal(400.0, SwipeOffset(1000, 900, false));      // never further
        Assert.True(!SwipeDone(199) && SwipeDone(200));
    }

    public static void AppsEventsParsed()
    {
        var hello = Companion.ParseEvent("""{"type":"hello","ringer":"normal","apps":{"typing":["com.b","com.a","bad name"],"players":["com.v"],"videos":5}}""")!;
        Assert.True(hello.Type == "hello" && hello.Ringer == "normal");
        Assert.Seq(["com.a", "com.b"], hello.Apps!.Typing);
        Assert.Seq(["com.v"], hello.Apps.Players);
        Assert.Equal(0, hello.Apps.Videos.Count);
        Assert.True(Companion.ParseEvent("""{"type":"hello","ringer":"normal"}""") is { Apps: null });   // an older companion
        var apps = Companion.ParseEvent("""{"type":"apps","videos":["com.zhiliaoapp.musically"]}""")!;
        Assert.True(apps.Type == "apps" && apps.Apps!.Typing.Count == 0 && apps.Apps!.Players.Count == 0);
        Assert.Seq(["com.zhiliaoapp.musically"], apps.Apps!.Videos);
        Assert.Seq(["play-pause", "next", "previous", "rewind", "fast-forward"], StatusText.MediaKeys);
    }
}

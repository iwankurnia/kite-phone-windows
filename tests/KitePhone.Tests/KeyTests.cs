// Ports of KiteOS compositor/kite-wayfire/tests/phone-keymap.cpp, plus the companion's events stream
// (tests/shell/test_phone_extras.py).
using KitePhone.Agent;
using KitePhone.Core;
using static KitePhone.Core.PhoneKeymap;

namespace KitePhone.Tests;

public static class KeyTests
{
    const int VK_SPACE = 0x20, VK_LEFT = 0x25, VK_RIGHT = 0x27;

    /// <summary>Owner, 2026-12-10: no detection; every key is the app's but Ctrl+Up / Ctrl+Down.</summary>
    public static void KeysAreTheApps()
    {
        foreach (var vk in new[] { VK_UP, VK_DOWN, VK_SPACE, VK_LEFT, VK_RIGHT, 0x41 })
            Assert.Equal(PhoneKeyAction.Pass, Decide(vk, false, false).Action);
        Assert.Equal(new PhoneKeyDecision(PhoneKeyAction.Wheel, true), Decide(VK_DOWN, true, false));
        Assert.Equal(new PhoneKeyDecision(PhoneKeyAction.Wheel, true), Decide(VK_UP, true, false));
        foreach (var vk in new[] { VK_SPACE, VK_LEFT, VK_RIGHT })
            Assert.Equal(PhoneKeyAction.Pass, Decide(vk, true, false).Action);
        Assert.Equal(PhoneKeyAction.Pass, Decide(VK_DOWN, true, true).Action);    // Shift, Alt or Windows too
        Assert.True(Handles(VK_UP) && Handles(VK_DOWN) && !Handles(VK_SPACE) && !Handles(VK_LEFT));
    }

    public static void EventsParsed()
    {
        var hello = Companion.ParseEvent("""{"type":"hello","ringer":"normal","apps":{"typing":["com.a"]}}""")!;
        Assert.True(hello.Type == "hello" && hello.Ringer == "normal");
        Assert.True(Companion.ParseEvent("""{"type":"hello","ringer":"normal"}""") is { Type: "hello" });
        Assert.Null(Companion.ParseEvent("""{"type":"apps","videos":["com.zhiliaoapp.musically"]}"""));   // older companions: ignored
        Assert.Seq(["play-pause", "next", "previous", "rewind", "fast-forward"], StatusText.MediaKeys);
    }

    // the phone's media volume (companion 1.0.37)
    public static void VolumeSaidAndSet()
    {
        var hello = Companion.ParseEvent("""{"type":"hello","ringer":"vibrate","media":7,"mediaMax":15}""")!;
        Assert.True(hello is { Ringer: "vibrate", Volume: 7, VolumeMax: 15 }, "hello carries the volume");
        Assert.True(Companion.ParseEvent("""{"type":"hello","ringer":"normal"}""") is { Volume: null }, "older companions: none");
        Assert.True(Companion.ParseEvent("""{"type":"media","level":0,"max":25}""") is { Type: "media", Volume: 0, VolumeMax: 25, Ringer: null });
        Assert.True(Companion.ParseEvent("""{"type":"media","level":"x","max":25}""") is { Volume: null }, "not a number");
        Assert.Seq(["am", "broadcast", "-n", Companion.Commands, "-a", "org.kiteos.phone.companion.MEDIA", "--ei", "level", "9"],
            Companion.VolumeArgs(9));
        Assert.Equal("0", Companion.VolumeArgs(-3)[^1]);
    }
}

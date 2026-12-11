// Mapped keys: ports of the macOS app's keymap and KeyPlanner/TouchPlayer behaviour (Keys\Keymap.cs, Keys\KeyPlanner.cs).
using KitePhone.Keys;

namespace KitePhone.Tests;

/// <summary>A scheduler that runs nothing until told to move time forward.</summary>
internal sealed class FakeClock
{
    readonly List<(int Due, int Seq, Action Work)> pending = [];
    int seq;
    public int Now { get; private set; }
    public int Pending => pending.Count;

    public void Schedule(int ms, Action work) => pending.Add((Now + ms, seq++, work));

    public void Advance(int ms)
    {
        var until = Now + ms;
        while (true)
        {
            var next = pending.Where(p => p.Due <= until).OrderBy(p => p.Due).ThenBy(p => p.Seq).FirstOrDefault();
            if (next.Work is null)
                break;
            pending.Remove(next);
            Now = next.Due;
            next.Work();
        }
        Now = until;
    }
}

public static class KeymapTests
{
    const int A = 0x41, B = 0x42, C = 0x43, D = 0x44, W = 0x57, S = 0x53, Q = 0x51, E = 0x45;
    const ulong P0 = 0x1000, P1 = 0x1001, P2 = 0x1002;

    static KeyPoint Pt(double x, double y) => new(x, y);

    static bool Near(double a, double b) => Math.Abs(a - b) < 1e-9;

    static KeyPlanner Planner(params KeyBinding[] bindings) => new(new Keymap(true, null, bindings));

    static readonly KeyBinding Stick = KeyBinding.Joystick([W, A, S, D], Pt(0.5, 0.5), 0.2);

    // ------------------------------------------------------------------ planning

    public static void TapPlansDownAndUp()
    {
        var k = Planner(KeyBinding.Hold(B, Pt(0.1, 0.1)), KeyBinding.Tap(A, Pt(0.3, 0.4)));
        var o = k.KeyDown(A);
        Assert.True(o.Consumed);
        Assert.Seq([new TouchStep(0, TouchPhase.Down, P1, 0.3, 0.4), new TouchStep(40, TouchPhase.Up, P1, 0.3, 0.4)], o.Steps);
        Assert.Null(o.Macro);
        Assert.Equal(KeyOutcome.Consume([]), k.KeyUp(A));
        Assert.Equal(KeyOutcome.FallThrough, k.KeyUp(A), "a second key-up is not ours");
    }

    public static void DoubleTapHasAGap()
    {
        var o = Planner(KeyBinding.Tap(A, Pt(0.25, 0.5), taps: 2)).KeyDown(A);
        Assert.Seq([0, 40, 120, 160], o.Steps.Select(s => s.AtMs));
        Assert.Seq([TouchPhase.Down, TouchPhase.Up, TouchPhase.Down, TouchPhase.Up], o.Steps.Select(s => s.Phase));
        Assert.True(o.Steps.All(s => s.Pointer == P0 && s.X == 0.25 && s.Y == 0.5));
    }

    public static void SwipeMovesEvery16Ms()
    {
        var o = Planner(KeyBinding.Swipe(A, Pt(0.5, 0.7), Pt(0.5, 0.3))).KeyDown(A);
        // 180 ms: down, 11 moves (180 / 16), up
        Assert.Equal(13, o.Steps.Count);
        Assert.Equal(new TouchStep(0, TouchPhase.Down, P0, 0.5, 0.7), o.Steps[0]);
        var moves = o.Steps.Skip(1).Take(11).ToList();
        Assert.True(moves.All(s => s.Phase == TouchPhase.Move));
        Assert.Equal(180 * 1 / 11, moves[0].AtMs);
        Assert.Equal(180, moves[^1].AtMs);
        Assert.True(Near(0.7 + (0.3 - 0.7) / 11, moves[0].Y), "first move a step along");
        Assert.True(Near(0.3, moves[^1].Y), "last move at the end");
        Assert.Equal(new TouchStep(180, TouchPhase.Up, P0, 0.5, 0.3), o.Steps[^1]);
        // a very short swipe still moves once
        var quick = KeyPlanner.Swipe(P0, Pt(0, 0), Pt(1, 1), 10);
        Assert.Seq([0, 10, 10], quick.Select(s => s.AtMs));
    }

    public static void HoldDownUntilLetGo()
    {
        var k = Planner(KeyBinding.Hold(A, Pt(0.2, 0.8)));
        Assert.Seq([new TouchStep(0, TouchPhase.Down, P0, 0.2, 0.8)], k.KeyDown(A).Steps);
        Assert.Equal(KeyOutcome.Consume([]), k.KeyDown(A, isRepeat: true), "repeats are consumed, nothing played");
        Assert.Seq([new TouchStep(0, TouchPhase.Up, P0, 0.2, 0.8)], k.KeyUp(A).Steps);
    }

    public static void JoystickDiagonalsAndCentre()
    {
        var k = Planner(Stick);
        var up = k.KeyDown(W);
        Assert.Seq([new TouchStep(0, TouchPhase.Down, P0, 0.5, 0.5), new TouchStep(16, TouchPhase.Move, P0, 0.5, 0.3)], up.Steps);
        var diag = k.KeyDown(D);
        Assert.Equal(1, diag.Steps.Count);
        var r = 0.2 / Math.Sqrt(2);
        Assert.True(diag.Steps[0].Phase == TouchPhase.Move && Near(0.5 + r, diag.Steps[0].X) && Near(0.5 - r, diag.Steps[0].Y), "up-right");
        // down too: up and down cancel, right is left
        var right = k.KeyDown(S).Steps[0];
        Assert.True(Near(0.7, right.X) && Near(0.5, right.Y), "opposites cancel");
        var centre = k.KeyUp(D);
        Assert.Seq([new TouchStep(0, TouchPhase.Move, P0, 0.5, 0.5)], centre.Steps, "up and down cancel: the centre, still down");
        var downOnly = k.KeyUp(W).Steps.Single();
        Assert.True(Near(0.5, downOnly.X) && Near(0.7, downOnly.Y), "down alone");
        var last = k.KeyUp(S);
        Assert.Seq([new TouchStep(0, TouchPhase.Move, P0, 0.5, 0.5), new TouchStep(16, TouchPhase.Up, P0, 0.5, 0.5)], last.Steps);
    }

    public static void JoystickKeepsItsCircleRound()
    {
        var held = new HashSet<int> { 3 };
        // wide picture (2:1): the radius is of the height, so half as much of the width
        var wide = KeyPlanner.StickPoint(Pt(0.5, 0.5), 0.2, held, 2);
        Assert.True(Near(0.6, wide.X) && Near(0.5, wide.Y));
        var downWide = KeyPlanner.StickPoint(Pt(0.5, 0.5), 0.2, new HashSet<int> { 2 }, 2);
        Assert.True(Near(0.7, downWide.Y));
        // tall picture (1:2): the radius is of the width, half as much of the height
        var tall = KeyPlanner.StickPoint(Pt(0.5, 0.5), 0.2, new HashSet<int> { 2 }, 0.5);
        Assert.True(Near(0.6, tall.Y));
        Assert.True(Near(0.7, KeyPlanner.StickPoint(Pt(0.5, 0.5), 0.2, held, 0.5).X));
        // a nonsense aspect counts as square; the point stays on the picture
        Assert.True(Near(0.7, KeyPlanner.StickPoint(Pt(0.5, 0.5), 0.2, held, double.NaN).X));
        Assert.Equal(1.0, KeyPlanner.StickPoint(Pt(0.95, 0.5), 0.2, held, 1).X);
        Assert.Equal(Pt(0.4, 0.4), KeyPlanner.StickPoint(Pt(0.4, 0.4), 0.2, new HashSet<int>(), 1));
    }

    public static void MacroIgnoredWhilePlaying()
    {
        var steps = new[] { new MacroStep(0, TouchPhase.Down, 0.1, 0.2), new MacroStep(300, TouchPhase.Up, 0.1, 0.2) };
        var k = Planner(KeyBinding.Tap(B, Pt(0.5, 0.5)), KeyBinding.Macro(A, steps));
        var first = k.KeyDown(A);
        Assert.Equal(1, first.Macro);
        Assert.Seq([new TouchStep(0, TouchPhase.Down, P1, 0.1, 0.2), new TouchStep(300, TouchPhase.Up, P1, 0.1, 0.2)], first.Steps);
        k.KeyUp(A);
        var again = k.KeyDown(A);
        Assert.True(again.Consumed && again.Steps.Count == 0 && again.Macro is null, "ignored while playing");
        k.KeyUp(A);
        k.MacroFinished(1);
        Assert.Equal(1, k.KeyDown(A).Macro);
    }

    public static void ModifierCombinationsFallThrough()
    {
        var k = Planner(KeyBinding.Tap(A, Pt(0.5, 0.5)));
        Assert.Equal(KeyOutcome.FallThrough, k.KeyDown(A, ctrl: true));
        Assert.Equal(KeyOutcome.FallThrough, k.KeyDown(A, alt: true));
        Assert.Equal(KeyOutcome.FallThrough, k.KeyDown(A, win: true));
        Assert.Equal(KeyOutcome.FallThrough, k.KeyDown(B), "not mapped");
        Assert.True(k.KeyDown(A, isRepeat: true).Consumed && k.KeyDown(A, isRepeat: true).Steps.Count == 0,
            "a repeat of a key held from before mapping came on is swallowed");
        Assert.Equal(0, k.Down.Count);
        Assert.Equal(2, k.KeyDown(A).Steps.Count);
        Assert.Equal(KeyOutcome.Consume([]), k.KeyDown(A, ctrl: true), "once ours, its repeats stay ours");
    }

    public static void OffOrEmptyMapsNothing()
    {
        var off = new KeyPlanner(new Keymap(false, null, [KeyBinding.Tap(A, Pt(0.5, 0.5))]));
        Assert.False(off.Active);
        Assert.Equal(KeyOutcome.FallThrough, off.KeyDown(A));
        Assert.False(new KeyPlanner().Active);
        var k = Planner(KeyBinding.Hold(A, Pt(0.5, 0.5)));
        k.KeyDown(A);
        k.SetKeymap(new Keymap());
        Assert.Equal(KeyOutcome.FallThrough, k.KeyUp(A), "a new keymap forgets what was held");
    }

    // ------------------------------------------------------------------ the keymap

    public static void PutTakesKeysFromOthers()
    {
        var map = new Keymap(true, null, [KeyBinding.Tap(Q, Pt(0.1, 0.1)), Stick, KeyBinding.Tap(E, Pt(0.9, 0.9))]);
        var removed = map.Put(KeyBinding.Tap(S, Pt(0.5, 0.5)));
        Assert.Seq([Stick], removed, "the joystick goes whole");
        Assert.Seq([Q, E, S], map.Bindings.Select(b => b.Keys.Single()));
        Assert.Null(map.IndexOf(W));
        Assert.Equal(2, map.IndexOf(S));
        // replacing in place keeps the place
        var removed2 = map.Put(KeyBinding.Hold(C, Pt(0.2, 0.2)), replacing: 0);
        Assert.Equal(0, removed2.Count);
        Assert.Seq([C, E, S], map.Bindings.Select(b => b.Keys.Single()));
        // replacing one with a key another has
        map.Put(KeyBinding.Tap(E, Pt(0.3, 0.3)), replacing: 2);
        Assert.Seq([C, E], map.Bindings.Select(b => b.Keys.Single()));
        Assert.Equal(Pt(0.3, 0.3), map.Bindings[1].At);
    }

    public static void JsonIsLenient()
    {
        const string json = """
            {"version": 1, "enabled": false, "preset": "TikTok", "bindings": [
              {"kind": "tap", "keys": [65], "at": {"x": 0.5, "y": 0.5}},
              {"kind": "teleport", "keys": [66], "at": {"x": 0.5, "y": 0.5}},
              {"kind": "tap", "keys": ["C"], "at": {"x": 0.5, "y": 0.5}},
              {"kind": "swipe", "keys": [68], "at": {"x": 0.5, "y": 0.5}},
              {"kind": "hold", "keys": [69], "at": {"x": 0.5}},
              {"kind": "macro", "keys": [70], "at": {"x": 0, "y": 0}, "steps": [{"t": 0, "phase": "wiggle", "x": 0, "y": 0}]},
              "nonsense",
              {"kind": "hold", "keys": [71], "at": {"x": 0.2, "y": 0.3}, "to": null, "future": true}
            ]}
            """;
        var map = Keymap.FromJson(json);
        Assert.False(map.Enabled);
        Assert.Equal("TikTok", map.Preset);
        Assert.Seq([KeyBinding.Tap(A, Pt(0.5, 0.5)), KeyBinding.Hold(0x47, Pt(0.2, 0.3))], map.Bindings);
        var bare = Keymap.FromJson("""{"bindings": 3, "enabled": "yes"}""");
        Assert.True(bare.Enabled && bare.Preset is null && bare.Bindings.Count == 0 && bare.Version == 1);
        Assert.Throws<JsonException>(() => Keymap.FromJson("[1]"));
        Assert.Throws<JsonException>(() => Keymap.FromJson("{nope"));
    }

    public static void JsonRoundTrips()
    {
        var map = KeymapPresets.Video("YouTube");
        map.Put(Stick);
        map.Put(KeyBinding.Macro(B, [new MacroStep(0, TouchPhase.Down, 0.1, 0.1), new MacroStep(50, TouchPhase.Up, 0.2, 0.2)]));
        map.Put(KeyBinding.Hold(C, Pt(0.3, 0.3)));
        var json = map.ToJson();
        Assert.Contains("\"durationMs\": 180", json);
        Assert.Contains("\"kind\": \"joystick\"", json);
        Assert.Contains("\"phase\": \"down\"", json);
        Assert.False(json.Contains("\"to\": null"), "absent optionals are left out");
        var back = Keymap.FromJson(json);
        Assert.Equal("YouTube", back.Preset);
        Assert.Seq(map.Bindings, back.Bindings);
    }

    public static void BindingsSanitised()
    {
        var tap = (KeyBinding.Tap(A, Pt(-1, double.NaN), taps: 5)).Sanitised!;
        Assert.Equal(Pt(0, 0.5), tap.At);
        Assert.Equal(1, tap.Taps);
        Assert.Equal(5000, KeyBinding.Swipe(A, Pt(0, 0), Pt(2, 2), 99_999).Sanitised!.DurationMs);
        Assert.Equal(Pt(1, 1), KeyBinding.Swipe(A, Pt(0, 0), Pt(2, 2)).Sanitised!.To);
        Assert.Equal(20, KeyBinding.Swipe(A, Pt(0, 0), Pt(1, 1), 1).Sanitised!.DurationMs);
        Assert.Null((KeyBinding.Swipe(A, Pt(0, 0), Pt(1, 1)) with { To = null }).Sanitised, "a swipe needs an end");
        Assert.Null((KeyBinding.Tap(A, Pt(0, 0)) with { Keys = [A, B] }).Sanitised, "one key");
        Assert.Null(KeyBinding.Joystick([W, A, S, W], Pt(0.5, 0.5), 0.2).Sanitised, "four different keys");
        Assert.Null(KeyBinding.Joystick([W, A, S, D], Pt(0.5, 0.5), double.PositiveInfinity).Sanitised);
        Assert.Equal(1.0, KeyBinding.Joystick([W, A, S, D], Pt(0.5, 0.5), 3).Sanitised!.Radius);
        Assert.Equal(0.01, KeyBinding.Joystick([W, A, S, D], Pt(0.5, 0.5), 0).Sanitised!.Radius);
        Assert.Null(KeyBinding.Macro(A, []).Sanitised, "a macro needs touches");
        var macro = KeyBinding.Macro(A,
        [
            new MacroStep(500, TouchPhase.Move, 0.4, 0.4),
            new MacroStep(-5, TouchPhase.Down, 1.5, 0.3),
            new MacroStep(500, TouchPhase.Move, 0.6, 0.6),
            new MacroStep(999_999, TouchPhase.Move, 0.7, 0.7),
        ]).Sanitised!;
        Assert.Seq(
        [
            new MacroStep(0, TouchPhase.Down, 1, 0.3),
            new MacroStep(500, TouchPhase.Move, 0.4, 0.4),
            new MacroStep(500, TouchPhase.Move, 0.6, 0.6),
            new MacroStep(120_000, TouchPhase.Move, 0.7, 0.7),
            new MacroStep(120_000, TouchPhase.Up, 0.7, 0.7),
        ], macro.Steps, "sorted (stably), clamped, an up added at the end");
        var long_ = KeyBinding.Macro(A, Enumerable.Range(0, 5000).Select(i => new MacroStep(i, TouchPhase.Move, 0.5, 0.5)).ToList());
        Assert.Equal(4001, long_.Sanitised!.Steps!.Count, "4000 kept, then the up");
    }

    public static void PresetsByPackage()
    {
        Assert.Equal("TikTok", KeymapPresets.Preset("com.zhiliaoapp.musically")!.Preset);
        Assert.Equal("TikTok", KeymapPresets.Preset("com.ss.android.ugc.trill")!.Preset);
        Assert.Equal("Instagram", KeymapPresets.Preset("com.instagram.android")!.Preset);
        Assert.Null(KeymapPresets.Preset("com.example.notes"));
        var yt = KeymapPresets.Preset("com.google.android.youtube")!;
        Assert.Seq(
        [
            KeyBinding.Swipe(0x28, Pt(0.5, 0.7), Pt(0.5, 0.3)),
            KeyBinding.Swipe(0x26, Pt(0.5, 0.3), Pt(0.5, 0.7)),
            KeyBinding.Tap(0x20, Pt(0.5, 0.5)),
            KeyBinding.Tap(0x25, Pt(0.25, 0.5), taps: 2),
            KeyBinding.Tap(0x27, Pt(0.75, 0.5), taps: 2),
        ], yt.Bindings);
    }

    public static void KeyNamesAndMappableKeys()
    {
        Assert.Equal("A", KeyNames.Label(0x41));
        Assert.Equal("7", KeyNames.Label(0x37));
        Assert.Equal("Space", KeyNames.Label(KeyNames.Space));
        Assert.Equal("↑", KeyNames.Label(KeyNames.Up));
        Assert.Equal("F1", KeyNames.Label(0x70));
        Assert.Equal("F12", KeyNames.Label(0x7B));
        Assert.Equal("Pad 1", KeyNames.Label(0x61));
        Assert.Equal(";", KeyNames.Label(0xBA));
        Assert.Equal("'", KeyNames.Label(0xDE));
        Assert.Equal("#13", KeyNames.Label(0x0D));
        foreach (var vk in new[] { 0x41, 0x5A, 0x30, 0x39, 0xBB, 0xBC, 0xBD, 0xBE, 0xE2, 0x20, 0x25, 0x26, 0x27, 0x28, 0x70, 0x7B, 0x60, 0x69 })
            Assert.True(KeyNames.IsMappable(vk), $"{vk:X} mappable");
        // Escape, Enter, Tab, Backspace, Delete, Shift, Ctrl, Alt, Windows, F13, numpad operators
        foreach (var vk in new[] { 0x1B, 0x0D, 0x09, 0x08, 0x2E, 0x10, 0x11, 0x12, 0x5B, 0xA0, 0xA2, 0x7C, 0x6A })
            Assert.False(KeyNames.IsMappable(vk), $"{vk:X} not mappable");
    }

    // ------------------------------------------------------------------ the store

    public static void StoreKeysAndLoadOrder()
    {
        Assert.True(KeymapStore.IsValidKey("com.zhiliaoapp.musically") && KeymapStore.IsValidKey(KeymapStore.ScreenKey));
        foreach (var bad in new[] { "", ".hidden", "..\\evil", "a/b", "a b", "ä.app", new string('a', 256) })
            Assert.False(KeymapStore.IsValidKey(bad), $"<{bad}> refused");
        var dir = Path.Combine(Temp.Dir(), "keys");
        Assert.Null(KeymapStore.File("../x", dir));
        Assert.Throws<ArgumentException>(() => KeymapStore.Save(new Keymap(), "a/b", dir));

        // no file, no preset: empty, nothing written
        var none = KeymapStore.Load("com.example.notes", dir);
        Assert.True(none.Enabled && none.Bindings.Count == 0 && none.Preset is null);
        Assert.False(File.Exists(Path.Combine(dir, "com.example.notes.json")));

        // a preset is copied into its file
        var tiktok = KeymapStore.Load("com.zhiliaoapp.musically", dir);
        var path = Path.Combine(dir, "com.zhiliaoapp.musically.json");
        Assert.Equal("TikTok", tiktok.Preset);
        Assert.True(File.Exists(path), "preset copied");

        // then its own file wins
        tiktok.Enabled = false;
        tiktok.Version = 7;
        tiktok.Put(KeyBinding.Hold(A, Pt(0.1, 0.9)));
        KeymapStore.Save(tiktok, "com.zhiliaoapp.musically", dir);
        Assert.Equal(1, Directory.GetFiles(dir).Length, "no temporary file left");
        var again = KeymapStore.Load("com.zhiliaoapp.musically", dir);
        Assert.False(again.Enabled);
        Assert.Equal(1, again.Version, "saved as the current version");
        Assert.Equal(6, again.Bindings.Count);

        // a broken file: the preset again
        File.WriteAllText(path, "{broken");
        Assert.Equal(5, KeymapStore.Load("com.zhiliaoapp.musically", dir).Bindings.Count);
        Assert.True(File.ReadAllText(path).Contains("TikTok"), "rewritten from the preset");

        // the screen's own keymap
        KeymapStore.Save(new Keymap(true, null, [KeyBinding.Tap(A, Pt(0.5, 0.5))]), KeymapStore.ScreenKey, dir);
        Assert.Equal(1, KeymapStore.Load(KeymapStore.ScreenKey, dir).Bindings.Count);
    }

    // ------------------------------------------------------------------ the player

    sealed class Recorder
    {
        public readonly List<string> Sent = [];
        public readonly FakeClock Clock = new();
        public readonly TouchPlayer Player;
        public readonly List<int> Finished = [];

        public Recorder()
        {
            Player = new TouchPlayer((phase, p, x, y) => Sent.Add(FormattableString.Invariant($"{Clock.Now} {phase} {p:X} {x} {y}")), Clock.Schedule);
            Player.OnMacroFinished = Finished.Add;
        }
    }

    public static void PlayerPlaysOnTime()
    {
        var r = new Recorder();
        r.Player.Run(KeyPlanner.Tap(P0, Pt(0.5, 0.25), 0));
        Assert.Seq(["0 Down 1000 0.5 0.25"], r.Sent, "time 0 at once");
        Assert.True(r.Player.Fingers.ContainsKey(P0));
        r.Clock.Advance(39);
        Assert.Equal(1, r.Sent.Count);
        r.Clock.Advance(1);
        Assert.Seq(["0 Down 1000 0.5 0.25", "40 Up 1000 0.5 0.25"], r.Sent);
        Assert.Equal(0, r.Player.Fingers.Count);
        r.Player.Run([]);
        Assert.Equal(2, r.Sent.Count);
    }

    public static void NewerPlanCancelsTheOldersRest()
    {
        var r = new Recorder();
        r.Player.Run(KeyPlanner.Swipe(P0, Pt(0.5, 0.7), Pt(0.5, 0.3), 180));
        r.Clock.Advance(50);
        var before = r.Sent.Count;
        // pressed again mid-swipe: the finger is lifted first, then the new plan starts
        r.Player.Run(KeyPlanner.Tap(P0, Pt(0.1, 0.1), 0));
        Assert.True(r.Sent[before].StartsWith("50 Up 1000 0.5", StringComparison.Ordinal), "lifted where it was");
        Assert.Equal("50 Down 1000 0.1 0.1", r.Sent[before + 1]);
        r.Clock.Advance(500);
        Assert.Seq(["90 Up 1000 0.1 0.1"], r.Sent.Skip(before + 2), "the swipe's rest dropped");
        // another finger's plan does not touch this one's
        r.Player.Run([new TouchStep(0, TouchPhase.Down, P1, 0.9, 0.9)]);
        r.Player.Run(KeyPlanner.Tap(P2, Pt(0.2, 0.2), 0));
        r.Clock.Advance(100);
        Assert.True(r.Player.Fingers.ContainsKey(P1) && !r.Player.Fingers.ContainsKey(P2));
    }

    public static void ReleaseAllLiftsAndDrops()
    {
        var r = new Recorder();
        r.Player.Run([new TouchStep(0, TouchPhase.Down, P1, 0.3, 0.3)]);
        r.Player.Run(KeyPlanner.Swipe(P0, Pt(0.5, 0.7), Pt(0.5, 0.3), 180));
        r.Clock.Advance(20);
        r.Player.ReleaseAll();
        Assert.Equal(0, r.Player.Fingers.Count);
        var ups = r.Sent.Where(s => s.Contains(" Up ")).ToList();
        Assert.Equal(2, ups.Count);
        var count = r.Sent.Count;
        r.Clock.Advance(1000);
        Assert.Equal(count, r.Sent.Count, "nothing after the release");
    }

    public static void MacroFinishedHeard()
    {
        var k = Planner(KeyBinding.Macro(A, [new MacroStep(0, TouchPhase.Down, 0.5, 0.5), new MacroStep(100, TouchPhase.Move, 0.6, 0.5),
            new MacroStep(200, TouchPhase.Up, 0.6, 0.5)]));
        var r = new Recorder();
        r.Player.OnMacroFinished = i =>
        {
            r.Finished.Add(i);
            k.MacroFinished(i);
        };
        var o = k.KeyDown(A);
        r.Player.Run(o.Steps, o.Macro);
        k.KeyUp(A);
        r.Clock.Advance(199);
        Assert.Equal(0, r.Finished.Count);
        Assert.Equal(0, k.KeyDown(A).Steps.Count, "still playing");
        k.KeyUp(A);
        r.Clock.Advance(1);
        Assert.Seq([0], r.Finished);
        Assert.Equal(0, k.Playing.Count);
        // cancelled before its end: never heard as finished
        var again = k.KeyDown(A);
        r.Player.Run(again.Steps, again.Macro);
        r.Player.ReleaseAll();
        r.Clock.Advance(1000);
        Assert.Seq([0], r.Finished);
    }
}

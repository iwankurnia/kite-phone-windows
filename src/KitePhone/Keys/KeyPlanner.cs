// Mapped keys at play time: KeyPlanner turns a key event into timed touches (pure, tested), TouchPlayer plays them on
// their time through a callback that maps the fractions to the frame's pixels and sends them (scrcpy
// INJECT_TOUCH_EVENTs). A port of KiteOS Phone for macOS (KitePhoneStream/KeyMapper.swift).
//
// Every binding touches with a finger of its own (pointer id 0x1000 + its place in the keymap), apart from the
// mouse's and from each other, so a joystick, a hold and a tap can be down together.
// Timing: a tap is down, up 40 ms later; a double tap two of them with 80 ms between; a swipe moves every ~16 ms
// along its line over its duration (180 ms by default), then up; a macro plays its recorded touches.
using System.Windows.Threading;

namespace KitePhone.Keys;

/// <summary>One touch to send <c>AtMs</c> after the plan starts (X and Y as fractions of the picture).</summary>
public readonly record struct TouchStep(int AtMs, TouchPhase Phase, ulong Pointer, double X, double Y);

/// <summary>What a key event did: not mapped (the key goes on to PhoneKeymap), or consumed with touches to play.</summary>
public sealed record KeyOutcome(bool Consumed, IReadOnlyList<TouchStep> Steps, int? Macro = null)
{
    public static readonly KeyOutcome FallThrough = new(false, []);

    /// <summary>Consumed, with these touches; <paramref name="macro"/> is the macro (its binding's index) they play,
    /// whose end the planner must hear of.</summary>
    public static KeyOutcome Consume(IReadOnlyList<TouchStep> steps, int? macro = null) => new(true, steps, macro);

    public bool Equals(KeyOutcome? other) =>
        other is not null && Consumed == other.Consumed && Macro == other.Macro && Steps.SequenceEqual(other.Steps);

    public override int GetHashCode() => HashCode.Combine(Consumed, Macro, Steps.Count);
}

public sealed class KeyPlanner
{
    public const ulong PointerBase = 0x1000;
    public const int TapMs = 40;
    public const int DoubleTapGapMs = 80;
    public const int MoveEveryMs = 16;

    readonly HashSet<int> down = [];
    readonly HashSet<int> playing = [];
    readonly Dictionary<int, HashSet<int>> stickHeld = [];   // joystick index → directions held (0 up, 1 left, 2 down, 3 right)
    readonly HashSet<int> stickTouching = [];

    public KeyPlanner(Keymap? keymap = null) => Keymap = keymap?.Clone() ?? new Keymap();

    /// <summary>The keymap in use (a copy of the one given: change it through <see cref="SetKeymap"/>).</summary>
    public Keymap Keymap { get; private set; }

    /// <summary>Mapped keys pressed and consumed (their key-ups are ours too).</summary>
    public IReadOnlySet<int> Down => down;

    /// <summary>Macros playing (a new press of one is ignored).</summary>
    public IReadOnlySet<int> Playing => playing;

    /// <summary>Mapping applies: switched on and something mapped.</summary>
    public bool Active => Keymap.Enabled && Keymap.Bindings.Count > 0;

    public static ulong Pointer(int index) => PointerBase + (ulong)index;

    /// <summary>A new keymap (opened, edited, switched): whatever was held is forgotten (the player lets go of it).</summary>
    public void SetKeymap(Keymap map)
    {
        Keymap = map.Clone();
        ReleaseAll();
    }

    public void ReleaseAll()
    {
        down.Clear();
        playing.Clear();
        stickHeld.Clear();
        stickTouching.Clear();
    }

    public void MacroFinished(int index) => playing.Remove(index);

    /// <summary>A key pressed. <paramref name="aspect"/> is the picture's width / height (a joystick keeps its circle
    /// round). Ctrl, Alt and Windows combinations are never mapped (they stay the PC's or the phone's shortcuts);
    /// Shift is ignored.</summary>
    public KeyOutcome KeyDown(int vk, bool ctrl = false, bool alt = false, bool win = false, bool isRepeat = false,
        double aspect = 1)
    {
        if (down.Contains(vk))
            return KeyOutcome.Consume([]);                          // the key's own repeats
        if (!Active || ctrl || alt || win || Keymap.IndexOf(vk) is not int i)
            return KeyOutcome.FallThrough;
        if (isRepeat)
            return KeyOutcome.Consume([]);                          // held from before mapping came on
        down.Add(vk);
        var b = Keymap.Bindings[i];
        var p = Pointer(i);
        switch (b.Kind)
        {
            case KeyBindingKind.Tap:
                var steps = Tap(p, b.At, 0);
                if (b.TapCount == 2)
                    steps.AddRange(Tap(p, b.At, TapMs + DoubleTapGapMs));
                return KeyOutcome.Consume(steps);
            case KeyBindingKind.Swipe:
                return KeyOutcome.Consume(Swipe(p, b.At, b.To ?? b.At, b.SwipeMs));
            case KeyBindingKind.Hold:
                return KeyOutcome.Consume([new TouchStep(0, TouchPhase.Down, p, b.At.X, b.At.Y)]);
            case KeyBindingKind.Joystick:
                var dir = IndexOfKey(b, vk);
                if (dir < 0)
                    return KeyOutcome.Consume([]);
                if (!stickHeld.TryGetValue(i, out var held))
                    stickHeld[i] = held = [];
                held.Add(dir);
                return KeyOutcome.Consume(Stick(i, b, aspect));
            case KeyBindingKind.Macro:
                if (playing.Contains(i) || b.Steps is not { Count: > 0 } macro)
                    return KeyOutcome.Consume([]);
                playing.Add(i);
                return KeyOutcome.Consume(macro.Select(s => new TouchStep(s.T, s.Phase, p, s.X, s.Y)).ToList(), i);
            default:
                return KeyOutcome.Consume([]);
        }
    }

    public KeyOutcome KeyUp(int vk, double aspect = 1)
    {
        if (!down.Remove(vk))
            return KeyOutcome.FallThrough;
        if (Keymap.IndexOf(vk) is not int i)
            return KeyOutcome.Consume([]);
        var b = Keymap.Bindings[i];
        switch (b.Kind)
        {
            case KeyBindingKind.Hold:
                return KeyOutcome.Consume([new TouchStep(0, TouchPhase.Up, Pointer(i), b.At.X, b.At.Y)]);
            case KeyBindingKind.Joystick:
                var dir = IndexOfKey(b, vk);
                if (dir >= 0 && stickHeld.TryGetValue(i, out var held))
                    held.Remove(dir);
                return KeyOutcome.Consume(Stick(i, b, aspect));
            default:
                return KeyOutcome.Consume([]);
        }
    }

    static int IndexOfKey(KeyBinding b, int vk)
    {
        for (var d = 0; d < b.Keys.Count; d++)
            if (b.Keys[d] == vk)
                return d;
        return -1;
    }

    // ------------------------------------------------------------------ the shapes

    internal static List<TouchStep> Tap(ulong p, KeyPoint at, int from) =>
    [
        new(from, TouchPhase.Down, p, at.X, at.Y),
        new(from + TapMs, TouchPhase.Up, p, at.X, at.Y),
    ];

    internal static List<TouchStep> Swipe(ulong p, KeyPoint a, KeyPoint b, int ms)
    {
        var steps = new List<TouchStep> { new(0, TouchPhase.Down, p, a.X, a.Y) };
        var n = Math.Max(1, ms / MoveEveryMs);
        for (var k = 1; k <= n; k++)
        {
            var f = (double)k / n;
            steps.Add(new TouchStep(ms * k / n, TouchPhase.Move, p, a.X + (b.X - a.X) * f, a.Y + (b.Y - a.Y) * f));
        }
        steps.Add(new TouchStep(ms, TouchPhase.Up, p, b.X, b.Y));
        return steps;
    }

    /// <summary>Where a joystick's finger is for the directions held: on its circle (diagonals too), or the centre
    /// when opposite keys cancel out.</summary>
    public static KeyPoint StickPoint(KeyPoint centre, double radius, IReadOnlySet<int> held, double aspect)
    {
        double vx = 0, vy = 0;
        if (held.Contains(0))
            vy -= 1;
        if (held.Contains(2))
            vy += 1;
        if (held.Contains(1))
            vx -= 1;
        if (held.Contains(3))
            vx += 1;
        var len = Math.Sqrt(vx * vx + vy * vy);
        if (len <= 0)
            return centre;
        vx /= len;
        vy /= len;
        // the radius is a fraction of the shorter side: as fractions of each side
        var a = double.IsFinite(aspect) && aspect > 0 ? aspect : 1;
        var rx = a < 1 ? radius : radius / a;
        var ry = a < 1 ? radius * a : radius;
        return new KeyPoint(centre.X + vx * rx, centre.Y + vy * ry).Clamped;
    }

    List<TouchStep> Stick(int i, KeyBinding b, double aspect)
    {
        var p = Pointer(i);
        IReadOnlySet<int> held = stickHeld.TryGetValue(i, out var h) ? h : new HashSet<int>();
        var c = b.At;
        if (held.Count == 0)
        {
            if (!stickTouching.Remove(i))
                return [];
            return [new(0, TouchPhase.Move, p, c.X, c.Y), new(MoveEveryMs, TouchPhase.Up, p, c.X, c.Y)];
        }
        var t = StickPoint(c, b.Radius ?? 0.1, held, aspect);
        if (stickTouching.Add(i))
            return [new(0, TouchPhase.Down, p, c.X, c.Y), new(MoveEveryMs, TouchPhase.Move, p, t.X, t.Y)];
        return [new(0, TouchPhase.Move, p, t.X, t.Y)];
    }
}

/// <summary>Plays planned touches on their time. A plan starting with a down on a finger that is still down lets it
/// go first (a tap pressed again during its double tap); a newer plan for a finger cancels the older one's rest.
/// Used on one thread (the window's).</summary>
public sealed class TouchPlayer
{
    readonly Action<TouchPhase, ulong, double, double> touch;
    readonly Action<int, Action> schedule;
    readonly Dictionary<ulong, int> generation = [];
    readonly Dictionary<ulong, KeyPoint> fingers = [];

    /// <param name="touch">Sends one touch: phase, pointer id, x and y as fractions (0…1) of the picture; the caller
    /// maps them to the frame's pixels.</param>
    /// <param name="schedule">Runs work after so many ms; by default a one-shot DispatcherTimer on the current
    /// thread's dispatcher.</param>
    public TouchPlayer(Action<TouchPhase, ulong, double, double> touch, Action<int, Action>? schedule = null)
    {
        this.touch = touch;
        this.schedule = schedule ?? DispatcherSchedule(Dispatcher.CurrentDispatcher);
    }

    /// <summary>Hears a macro's last touch played (its binding's index): pass it to KeyPlanner.MacroFinished.</summary>
    public Action<int>? OnMacroFinished { get; set; }

    /// <summary>Fingers down and where they are.</summary>
    public IReadOnlyDictionary<ulong, KeyPoint> Fingers => fingers;

    static Action<int, Action> DispatcherSchedule(Dispatcher dispatcher) => (ms, work) =>
    {
        var timer = new DispatcherTimer(DispatcherPriority.Normal, dispatcher) { Interval = TimeSpan.FromMilliseconds(ms) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            work();
        };
        timer.Start();
    };

    public void Run(IReadOnlyList<TouchStep> steps, int? macro = null)
    {
        if (steps.Count == 0)
            return;
        var gens = new Dictionary<ulong, int>();
        foreach (var p in steps.Select(s => s.Pointer).Distinct())
        {
            var g = generation.GetValueOrDefault(p) + 1;
            generation[p] = g;
            gens[p] = g;
            if (steps.First(s => s.Pointer == p).Phase == TouchPhase.Down && fingers.TryGetValue(p, out var at))
                Touch(TouchPhase.Up, p, at);
        }
        // steps of the same time go together, in their order
        var groups = steps.OrderBy(s => s.AtMs).GroupBy(s => s.AtMs).Select(g => (Time: g.Key, Steps: g.ToList())).ToList();
        var lastTime = groups[^1].Time;
        foreach (var (time, group) in groups)
        {
            void Work()
            {
                var live = false;
                foreach (var s in group)
                {
                    if (generation.GetValueOrDefault(s.Pointer) != gens[s.Pointer])
                        continue;
                    live = true;
                    Touch(s.Phase, s.Pointer, new KeyPoint(s.X, s.Y));
                }
                if (time == lastTime && macro is int m && live)
                    OnMacroFinished?.Invoke(m);
            }
            if (time <= 0)
                Work();
            else
                schedule(time, Work);
        }
    }

    /// <summary>Lets go of every finger and drops what is still to come (focus lost, mapping off, stream restarted).</summary>
    public void ReleaseAll()
    {
        foreach (var p in generation.Keys.ToList())
            generation[p]++;
        foreach (var (p, at) in fingers.ToList())
            Touch(TouchPhase.Up, p, at);
        fingers.Clear();
    }

    void Touch(TouchPhase phase, ulong p, KeyPoint at)
    {
        if (phase == TouchPhase.Up)
            fingers.Remove(p);
        else
            fingers[p] = at;
        touch(phase, p, at.X, at.Y);
    }
}

// Mapped keys ("like a macro"): a key on the PC plays touches on the phone. One keymap per Android app (by package;
// the same app on another phone shares it), stored as <Paths.Home>\keys\<package>.json, with presets for the video
// apps. Points are fractions (0…1) of the picture, so they survive resizing, the fit switch and full screen.
// A port of KiteOS Phone for macOS (KitePhoneCore/Keymap.swift); keys are Windows virtual-key codes here.
//
//   tap       a touch down and up at a point (taps: 2 = a quick double tap)
//   swipe     down at `at`, moves along the line to `to` over durationMs, up
//   hold      down while the key is held, up when it is let go
//   joystick  four keys (up, left, down, right) drag one finger from the centre by `radius`; diagonals when two
//             are held; back to the centre and up when all are let go
//   macro     recorded touches played back with their timing
//
// KeyPlanner plans the touches, TouchPlayer plays them (KeyPlanner.cs).
using System.Text.Encodings.Web;
using KitePhone.Core;

namespace KitePhone.Keys;

/// <summary>A point as fractions of the picture (0…1, top-left origin).</summary>
public readonly record struct KeyPoint(double X, double Y)
{
    /// <summary>In 0…1; a point that is not a number goes to the centre.</summary>
    public KeyPoint Clamped => new(Math.Clamp(double.IsFinite(X) ? X : 0.5, 0, 1), Math.Clamp(double.IsFinite(Y) ? Y : 0.5, 0, 1));
}

public enum TouchPhase { Down, Move, Up }

/// <summary>One recorded touch of a macro: <c>T</c> ms after the macro starts.</summary>
public readonly record struct MacroStep(int T, TouchPhase Phase, double X, double Y);

public enum KeyBindingKind { Tap, Swipe, Hold, Joystick, Macro }

public sealed record KeyBinding
{
    public const int DefaultSwipeMs = 180;
    public const int MaxMacroSteps = 4000;
    public const int MaxMacroMs = 120_000;

    public KeyBindingKind Kind { get; init; }
    /// <summary>Windows virtual-key codes: one key; a joystick's four in the order up, left, down, right.</summary>
    public IReadOnlyList<int> Keys { get; init; } = [];
    /// <summary>The tap or hold point, a swipe's start, a joystick's centre, a macro's marker (its first touch).</summary>
    public KeyPoint At { get; init; }
    /// <summary>A swipe's end.</summary>
    public KeyPoint? To { get; init; }
    /// <summary>A tap: 1, or 2 for a double tap.</summary>
    public int? Taps { get; init; }
    /// <summary>A swipe's length in time.</summary>
    public int? DurationMs { get; init; }
    /// <summary>A joystick's reach, as a fraction of the picture's shorter side.</summary>
    public double? Radius { get; init; }
    /// <summary>A macro's touches.</summary>
    public IReadOnlyList<MacroStep>? Steps { get; init; }

    public static KeyBinding Tap(int key, KeyPoint p, int taps = 1) =>
        new() { Kind = KeyBindingKind.Tap, Keys = [key], At = p, Taps = taps };

    public static KeyBinding Swipe(int key, KeyPoint from, KeyPoint to, int ms = DefaultSwipeMs) =>
        new() { Kind = KeyBindingKind.Swipe, Keys = [key], At = from, To = to, DurationMs = ms };

    public static KeyBinding Hold(int key, KeyPoint p) => new() { Kind = KeyBindingKind.Hold, Keys = [key], At = p };

    public static KeyBinding Joystick(IReadOnlyList<int> keys, KeyPoint centre, double radius) =>
        new() { Kind = KeyBindingKind.Joystick, Keys = [.. keys], At = centre, Radius = radius };

    public static KeyBinding Macro(int key, IReadOnlyList<MacroStep> steps) =>
        new()
        {
            Kind = KeyBindingKind.Macro, Keys = [key], Steps = [.. steps],
            At = steps.Count > 0 ? new KeyPoint(steps[0].X, steps[0].Y) : new KeyPoint(0.5, 0.5),
        };

    public int SwipeMs => Math.Clamp(DurationMs ?? DefaultSwipeMs, 20, 5000);
    public int TapCount => Taps == 2 ? 2 : 1;

    /// <summary>The binding made safe to play (fractions in 0…1, counts and times in range), or null when it cannot be.</summary>
    public KeyBinding? Sanitised
    {
        get
        {
            var b = this with { At = At.Clamped, To = To?.Clamped };
            switch (Kind)
            {
                case KeyBindingKind.Tap:
                    if (Keys.Count != 1)
                        return null;
                    return b with { Taps = TapCount };
                case KeyBindingKind.Hold:
                    return Keys.Count == 1 ? b : null;
                case KeyBindingKind.Swipe:
                    if (Keys.Count != 1 || b.To is null)
                        return null;
                    return b with { DurationMs = SwipeMs };
                case KeyBindingKind.Joystick:
                    if (Keys.Count != 4 || Keys.Distinct().Count() != 4 || Radius is not double r || !double.IsFinite(r))
                        return null;
                    return b with { Radius = Math.Clamp(r, 0.01, 1) };
                case KeyBindingKind.Macro:
                    if (Keys.Count != 1 || Steps is not { Count: > 0 })
                        return null;
                    var s = Steps.Take(MaxMacroSteps)
                        .Select(m =>
                        {
                            var p = new KeyPoint(m.X, m.Y).Clamped;
                            return new MacroStep(Math.Clamp(m.T, 0, MaxMacroMs), m.Phase, p.X, p.Y);
                        })
                        .OrderBy(m => m.T)                 // stable: equal times keep their order
                        .ToList();
                    if (s[^1].Phase != TouchPhase.Up)
                        s.Add(s[^1] with { Phase = TouchPhase.Up });
                    return b with { Steps = s };
                default:
                    return null;
            }
        }
    }

    public bool Equals(KeyBinding? other) =>
        other is not null && Kind == other.Kind && Keys.SequenceEqual(other.Keys) && At == other.At && To == other.To
        && Taps == other.Taps && DurationMs == other.DurationMs && Radius == other.Radius
        && (Steps is null ? other.Steps is null : other.Steps is not null && Steps.SequenceEqual(other.Steps));

    public override int GetHashCode() => HashCode.Combine(Kind, Keys.Count > 0 ? Keys[0] : -1, At, To, Taps, DurationMs, Radius, Steps?.Count);
}

public sealed class Keymap
{
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;
    /// <summary>Mapped keys on (the title bar's keyboard). Remembered per app.</summary>
    public bool Enabled { get; set; }
    /// <summary>The preset it was copied from ("TikTok"), null for none.</summary>
    public string? Preset { get; set; }
    public List<KeyBinding> Bindings { get; set; }

    public Keymap(bool enabled = true, string? preset = null, IEnumerable<KeyBinding>? bindings = null)
    {
        Enabled = enabled;
        Preset = preset;
        Bindings = bindings is null ? [] : [.. bindings];
    }

    /// <summary>A copy that can be changed without changing this one (bindings are immutable records).</summary>
    public Keymap Clone() => new(Enabled, Preset, Bindings) { Version = Version };

    /// <summary>The binding that uses this key, if any.</summary>
    public int? IndexOf(int key)
    {
        var i = Bindings.FindIndex(b => b.Keys.Contains(key));
        return i < 0 ? null : i;
    }

    /// <summary>Puts a binding in, taking its keys away from the bindings that had them (a joystick that loses one
    /// of its keys goes as a whole). Returns the bindings it replaced.</summary>
    public List<KeyBinding> Put(KeyBinding binding, int? replacing = null)
    {
        var removed = new List<KeyBinding>();
        var kept = new List<KeyBinding>();
        int? insertAt = null;
        for (var i = 0; i < Bindings.Count; i++)
        {
            var b = Bindings[i];
            if (i == replacing)
            {
                insertAt = kept.Count;
                continue;
            }
            if (b.Keys.Any(binding.Keys.Contains))
            {
                removed.Add(b);
                continue;
            }
            kept.Add(b);
        }
        if (insertAt is int at)
            kept.Insert(at, binding);
        else
            kept.Add(binding);
        Bindings = kept;
        return removed;
    }

    // ------------------------------------------------------------------ JSON (the Mac's Codable names)

    /// <summary>Lenient: a binding that does not read (a kind from a newer version, a broken entry) is left out, not
    /// the file; bindings are sanitised. Throws JsonException when the text is not a JSON object.</summary>
    public static Keymap FromJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new JsonException("a keymap is a JSON object");
        var map = new Keymap
        {
            Version = root.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n)
                ? n : CurrentVersion,
            // anything but false (absent, true, not a boolean) reads as the default: on
            Enabled = !root.TryGetProperty("enabled", out var e) || e.ValueKind != JsonValueKind.False,
            Preset = root.TryGetProperty("preset", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null,
        };
        if (root.TryGetProperty("bindings", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in list.EnumerateArray())
            {
                KeyBinding? b;
                try
                {
                    b = ReadBinding(item);
                }
                catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException)
                {
                    continue;
                }
                if (b?.Sanitised is { } safe)
                    map.Bindings.Add(safe);
            }
        }
        return map;
    }

    public string ToJson()
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions
               { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            // keys sorted, as the Mac writes them (.sortedKeys); absent optionals left out
            w.WriteStartObject();
            w.WriteStartArray("bindings");
            foreach (var b in Bindings)
                WriteBinding(w, b);
            w.WriteEndArray();
            w.WriteBoolean("enabled", Enabled);
            if (Preset is not null)
                w.WriteString("preset", Preset);
            w.WriteNumber("version", Version);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    static KeyBinding ReadBinding(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object)
            throw new JsonException("a binding is an object");
        var kind = Required(e, "kind").GetString() switch
        {
            "tap" => KeyBindingKind.Tap,
            "swipe" => KeyBindingKind.Swipe,
            "hold" => KeyBindingKind.Hold,
            "joystick" => KeyBindingKind.Joystick,
            "macro" => KeyBindingKind.Macro,
            var k => throw new JsonException($"unknown kind {k}"),
        };
        var keysEl = Required(e, "keys");
        if (keysEl.ValueKind != JsonValueKind.Array)
            throw new JsonException("keys is an array");
        var keys = new List<int>();
        foreach (var k in keysEl.EnumerateArray())
        {
            var code = ReadInt(k);
            if (code is < 0 or > 0xFFFF)
                throw new JsonException("a key code is 0…65535");
            keys.Add(code);
        }
        List<MacroStep>? steps = null;
        if (Optional(e, "steps") is { } stepsEl)
        {
            if (stepsEl.ValueKind != JsonValueKind.Array)
                throw new JsonException("steps is an array");
            steps = [];
            foreach (var s in stepsEl.EnumerateArray())
            {
                if (s.ValueKind != JsonValueKind.Object)
                    throw new JsonException("a step is an object");
                steps.Add(new MacroStep(ReadInt(Required(s, "t")), ReadPhase(Required(s, "phase")),
                    ReadDouble(Required(s, "x")), ReadDouble(Required(s, "y"))));
            }
        }
        return new KeyBinding
        {
            Kind = kind,
            Keys = keys,
            At = ReadPoint(Required(e, "at")),
            To = Optional(e, "to") is { } to ? ReadPoint(to) : null,
            Taps = Optional(e, "taps") is { } taps ? ReadInt(taps) : null,
            DurationMs = Optional(e, "durationMs") is { } ms ? ReadInt(ms) : null,
            Radius = Optional(e, "radius") is { } r ? ReadDouble(r) : null,
            Steps = steps,
        };
    }

    static JsonElement Required(JsonElement e, string name) =>
        Optional(e, name) ?? throw new JsonException($"{name} is missing");

    /// <summary>The property, or null when it is absent or null (Swift's decodeIfPresent).</summary>
    static JsonElement? Optional(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? v : null;

    static int ReadInt(JsonElement e) =>
        e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out var n) ? n : throw new JsonException("not a whole number");

    static double ReadDouble(JsonElement e) =>
        e.ValueKind == JsonValueKind.Number && e.TryGetDouble(out var d) ? d : throw new JsonException("not a number");

    static KeyPoint ReadPoint(JsonElement e) =>
        e.ValueKind == JsonValueKind.Object
            ? new KeyPoint(ReadDouble(Required(e, "x")), ReadDouble(Required(e, "y")))
            : throw new JsonException("a point is an object");

    static TouchPhase ReadPhase(JsonElement e) => e.ValueKind == JsonValueKind.String
        ? e.GetString() switch
        {
            "down" => TouchPhase.Down,
            "move" => TouchPhase.Move,
            "up" => TouchPhase.Up,
            var p => throw new JsonException($"unknown phase {p}"),
        }
        : throw new JsonException("a phase is a string");

    internal static string PhaseName(TouchPhase p) => p switch
    {
        TouchPhase.Down => "down",
        TouchPhase.Move => "move",
        _ => "up",
    };

    static string KindName(KeyBindingKind k) => k.ToString().ToLowerInvariant();

    static void WritePoint(Utf8JsonWriter w, string name, KeyPoint p)
    {
        w.WriteStartObject(name);
        w.WriteNumber("x", p.X);
        w.WriteNumber("y", p.Y);
        w.WriteEndObject();
    }

    static void WriteBinding(Utf8JsonWriter w, KeyBinding b)
    {
        w.WriteStartObject();
        WritePoint(w, "at", b.At);
        if (b.DurationMs is int ms)
            w.WriteNumber("durationMs", ms);
        w.WriteStartArray("keys");
        foreach (var k in b.Keys)
            w.WriteNumberValue(k);
        w.WriteEndArray();
        w.WriteString("kind", KindName(b.Kind));
        if (b.Radius is double r)
            w.WriteNumber("radius", r);
        if (b.Steps is { } steps)
        {
            w.WriteStartArray("steps");
            foreach (var s in steps)
            {
                w.WriteStartObject();
                w.WriteString("phase", PhaseName(s.Phase));
                w.WriteNumber("t", s.T);
                w.WriteNumber("x", s.X);
                w.WriteNumber("y", s.Y);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        if (b.Taps is int taps)
            w.WriteNumber("taps", taps);
        if (b.To is KeyPoint to)
            WritePoint(w, "to", to);
        w.WriteEndObject();
    }
}

/// <summary>The keymaps an app starts with (copied into its own file the first time it is used, then editable).</summary>
public static class KeymapPresets
{
    /// <summary>The video apps: ↓ next video (swipe up 40 % of the height through the centre), ↑ previous, Space
    /// play/pause (a tap in the centre), ← / → a quick double tap at a quarter / three quarters of the width (YouTube's
    /// 10 s seek; harmless elsewhere).</summary>
    public static Keymap Video(string name) => new(true, name,
    [
        KeyBinding.Swipe(KeyNames.Down, new KeyPoint(0.5, 0.7), new KeyPoint(0.5, 0.3)),
        KeyBinding.Swipe(KeyNames.Up, new KeyPoint(0.5, 0.3), new KeyPoint(0.5, 0.7)),
        KeyBinding.Tap(KeyNames.Space, new KeyPoint(0.5, 0.5)),
        KeyBinding.Tap(KeyNames.Left, new KeyPoint(0.25, 0.5), taps: 2),
        KeyBinding.Tap(KeyNames.Right, new KeyPoint(0.75, 0.5), taps: 2),
    ]);

    /// <summary>package → preset name</summary>
    public static readonly IReadOnlyDictionary<string, string> Names = new Dictionary<string, string>
    {
        ["com.ss.android.ugc.trill"] = "TikTok",
        ["com.zhiliaoapp.musically"] = "TikTok",
        ["com.instagram.android"] = "Instagram",
        ["com.google.android.youtube"] = "YouTube",
    };

    public static Keymap? Preset(string package) => Names.TryGetValue(package, out var name) ? Video(name) : null;
}

/// <summary>Where keymaps live and how they are read and written.</summary>
public static class KeymapStore
{
    /// <summary>The key the phone's own screen is stored under (not a package: it has no dot).</summary>
    public const string ScreenKey = "screen";

    public static string Dir => Path.Combine(Paths.Home, "keys");

    /// <summary>An Android package name or <see cref="ScreenKey"/>; anything else (a path, a stray character) is refused.</summary>
    public static bool IsValidKey(string key) =>
        !string.IsNullOrEmpty(key) && key.Length <= 255 && !key.StartsWith('.')
        && key.All(c => char.IsAsciiLetterOrDigit(c) || c == '.' || c == '_');

    public static string? File(string key) => File(key, Dir);

    internal static string? File(string key, string dir) => IsValidKey(key) ? Path.Combine(dir, key + ".json") : null;

    /// <summary>The app's keymap: its own file; else its preset, copied into its file now; else an empty one.</summary>
    public static Keymap Load(string key) => Load(key, Dir);

    internal static Keymap Load(string key, string dir)
    {
        if (File(key, dir) is { } path)
        {
            try
            {
                return Keymap.FromJson(System.IO.File.ReadAllText(path));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        }
        if (KeymapPresets.Preset(key) is { } preset)
        {
            try
            {
                Save(preset, key, dir);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
            return preset;
        }
        return new Keymap();
    }

    public static void Save(Keymap map, string key) => Save(map, key, Dir);

    /// <summary>Written atomically: a temporary file next to it, then moved over it.</summary>
    internal static void Save(Keymap map, string key, string dir)
    {
        var path = File(key, dir) ?? throw new ArgumentException($"not a keymap key: {key}", nameof(key));
        Directory.CreateDirectory(dir);
        var m = map.Clone();
        m.Version = Keymap.CurrentVersion;
        var tmp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            System.IO.File.WriteAllText(tmp, m.ToJson(), new UTF8Encoding(false));
            System.IO.File.Move(tmp, path, overwrite: true);
        }
        finally
        {
            if (System.IO.File.Exists(tmp))
                System.IO.File.Delete(tmp);
        }
    }
}

/// <summary>The PC keys (Windows virtual-key codes) a keymap may use and their names on the markers.</summary>
public static class KeyNames
{
    public const int Up = 0x26, Down = 0x28, Left = 0x25, Right = 0x27;
    public const int Space = 0x20;
    public const int Escape = 0x1B;

    static readonly Dictionary<int, string> Names = Build();

    static Dictionary<int, string> Build()
    {
        var t = new Dictionary<int, string>();
        for (var c = 'A'; c <= 'Z'; c++)
            t[c] = c.ToString();                                 // VK_A…VK_Z are the letters' codes
        for (var c = '0'; c <= '9'; c++)
            t[c] = c.ToString();                                 // VK_0…VK_9 likewise
        // the OEM keys by their character on a US layout
        t[0xBA] = ";";   // VK_OEM_1
        t[0xBB] = "=";   // VK_OEM_PLUS
        t[0xBC] = ",";   // VK_OEM_COMMA
        t[0xBD] = "-";   // VK_OEM_MINUS
        t[0xBE] = ".";   // VK_OEM_PERIOD
        t[0xBF] = "/";   // VK_OEM_2
        t[0xC0] = "`";   // VK_OEM_3
        t[0xDB] = "[";   // VK_OEM_4
        t[0xDC] = "\\";  // VK_OEM_5
        t[0xDD] = "]";   // VK_OEM_6
        t[0xDE] = "'";   // VK_OEM_7
        t[0xE2] = "\\";  // VK_OEM_102: the ISO key beside left Shift, a backslash on a US layout
        t[Space] = "Space";
        t[Up] = "↑";
        t[Down] = "↓";
        t[Left] = "←";
        t[Right] = "→";
        for (var i = 0; i < 12; i++)
            t[0x70 + i] = $"F{i + 1}";                           // VK_F1…VK_F12
        for (var i = 0; i < 10; i++)
            t[0x60 + i] = $"Pad {i}";                            // VK_NUMPAD0…VK_NUMPAD9
        return t;
    }

    /// <summary>Keys that may be mapped: letters, digits, punctuation, Space, the arrows, F1–F12 and the keypad's
    /// digits. Escape (leaves the editor), Enter, Tab, Backspace, Delete and the modifiers are never mapped.</summary>
    public static bool IsMappable(int vk) => Names.ContainsKey(vk);

    public static string Label(int vk) => Names.TryGetValue(vk, out var n) ? n : $"#{vk}";
}

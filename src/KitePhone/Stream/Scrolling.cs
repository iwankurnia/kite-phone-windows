// Touchpad scrolling in a phone window, as KiteOS tuned it with the owner (kite-os docs/phone/SMOOTHER-STREAMING.md
// §3, plug-ins 0.5.23 kite-phone-keys + kite-phone-glide.hpp; the macOS edition's ScrollAxisLock):
//
//   - a mouse wheel's notches pass as they are;
//   - a precision touchpad's small steps (not whole notches of 120) are scaled by `speed` (1 = one Windows notch,
//     one Android scroll step) and sent as fractions of a notch;
//   - one axis per gesture: the first `decide` units (both axes together) choose vertical or horizontal, and the
//     rest of the gesture moves only that way;
//   - a glide after a quick flick: Windows sends nothing when the fingers lift, so the lift is the moment no step
//     has come for `liftMs`; if the fingers moved at least `glideFrom` notches a second over the last 80 ms, a glide
//     of `glide` (40 %) of that speed follows, falling to a third every `glideTime` ms, at most 1.5 s. New
//     scrolling, a click or a key stops it.
//
// The values can be tuned without a new build in %LOCALAPPDATA%\KitePhone\scroll.ini (key=value, read when a
// window opens): speed, glide, glide_from, glide_time.
using System.Globalization;

namespace KitePhone.Stream;

public sealed record ScrollTuning(double Speed = 1.0, double Glide = 0.4, double GlideFrom = 15, double GlideTimeMs = 250)
{
    public const string FileName = "scroll.ini";

    /// <summary>key=value lines; unknown keys and bad numbers are ignored.</summary>
    public static ScrollTuning Parse(string? text)
    {
        var t = new ScrollTuning();
        foreach (var raw in (text ?? "").Split('\n'))
        {
            var line = raw.Trim();
            var eq = line.IndexOf('=');
            if (eq <= 0 || line.StartsWith('#'))
                continue;
            if (!double.TryParse(line[(eq + 1)..].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ||
                !double.IsFinite(v) || v < 0)
                continue;
            t = line[..eq].Trim().ToLowerInvariant() switch
            {
                "speed" when v > 0 => t with { Speed = Math.Min(v, 20) },
                "glide" => t with { Glide = Math.Min(v, 1) },
                "glide_from" => t with { GlideFrom = v },
                "glide_time" when v >= 10 => t with { GlideTimeMs = Math.Min(v, 3000) },
                _ => t,
            };
        }
        return t;
    }

    public static ScrollTuning Load(string dir)
    {
        try
        {
            var path = Path.Combine(dir, FileName);
            return File.Exists(path) ? Parse(File.ReadAllText(path)) : new ScrollTuning();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new ScrollTuning();
        }
    }
}

public sealed class ScrollTuner(ScrollTuning tuning)
{
    public const double WheelDelta = 120;
    /// <summary>A gap this long between steps starts a new gesture.</summary>
    public const double GestureGapMs = 120;
    /// <summary>No step for this long: the fingers have lifted.</summary>
    public const double LiftMs = 60;
    /// <summary>The fingers' speed at the lift is taken over this much of the gesture.</summary>
    public const double SpeedWindowMs = 80;
    /// <summary>Units (both axes together) before a gesture's direction is chosen (about 3 points of finger).</summary>
    public const double DecideUnits = 12;
    public const double GlideMostMs = 1500;
    /// <summary>A glide slower than this (notches a second) has ended.</summary>
    public const double GlideLeast = 0.5;

    enum Axis { Undecided, Horizontal, Vertical }

    public ScrollTuning Tuning { get; } = tuning;

    Axis axis;
    double sumH, sumV;
    double lastAt = double.NegativeInfinity;
    bool gesture, precise;
    readonly List<(double At, double Notches)> recent = [];
    // the glide
    bool gliding;
    double glideStart, glideLast, glideSpeed;
    bool glideVertical;

    /// <summary>True while the caller should call Tick about every 16 ms (a gesture may end in a glide, or one runs).</summary>
    public bool NeedsTicks => gesture || gliding;
    public bool Gliding => gliding;

    /// <summary>One WM_MOUSEWHEEL (V) or WM_MOUSEHWHEEL (H) delta at NOW (ms): the notches to send now (h, v), in
    /// scrcpy's directions (v positive = the wheel turned away, h positive = right).</summary>
    public (float H, float V) Input(double deltaH, double deltaV, double now)
    {
        StopGlide();
        var fine = deltaH % WheelDelta != 0 || deltaV % WheelDelta != 0;
        var continuing = gesture && now - lastAt < GestureGapMs;
        if (!fine && !(continuing && precise))
        {
            // a mouse wheel: whole notches, no lock, no glide
            gesture = false;
            lastAt = now;
            return ((float)(deltaH / WheelDelta), (float)(deltaV / WheelDelta));
        }
        if (!continuing)
        {
            axis = Axis.Undecided;
            sumH = sumV = 0;
            recent.Clear();
        }
        gesture = true;
        precise = true;
        lastAt = now;
        double h = deltaH, v = deltaV;
        if (axis == Axis.Undecided)
        {
            sumH += deltaH;
            sumV += deltaV;
            if (Math.Abs(sumH) + Math.Abs(sumV) < DecideUnits)
                return (0, 0);
            axis = Math.Abs(sumH) > Math.Abs(sumV) ? Axis.Horizontal : Axis.Vertical;
            (h, v) = (sumH, sumV);                      // what was held back goes with this step
        }
        if (axis == Axis.Horizontal) v = 0; else h = 0;
        var k = Tuning.Speed / WheelDelta;
        var notches = (axis == Axis.Horizontal ? h : v) * k;
        recent.Add((now, notches));
        recent.RemoveAll(r => now - r.At > SpeedWindowMs);
        return ((float)(h * k), (float)(v * k));
    }

    /// <summary>Time passes: the glide's next step (h, v), or zero.</summary>
    public (float H, float V) Tick(double now)
    {
        if (gesture && !gliding && now - lastAt >= LiftMs)
        {
            gesture = false;
            // the fingers' speed over the last SpeedWindowMs before they lifted, notches a second
            var window = recent.Where(r => lastAt - r.At <= SpeedWindowMs).ToList();
            var span = Math.Max(16, window.Count > 1 ? window[^1].At - window[0].At : 16);
            var speed = window.Sum(r => r.Notches) * 1000 / span;
            recent.Clear();
            if (Math.Abs(speed) >= Tuning.GlideFrom && Tuning.Glide > 0)
            {
                gliding = true;
                glideStart = glideLast = now;
                glideSpeed = speed * Tuning.Glide;
                glideVertical = axis != Axis.Horizontal;
            }
            return (0, 0);
        }
        if (!gliding)
            return (0, 0);
        var tau = Tuning.GlideTimeMs / Math.Log(3);    // a third every glide_time ms
        var t0 = glideLast - glideStart;
        var t1 = now - glideStart;
        glideLast = now;
        // the distance covered between t0 and t1 of v(t) = v0 e^(-t/tau)
        var moved = glideSpeed * tau / 1000 * (Math.Exp(-t0 / tau) - Math.Exp(-t1 / tau));
        if (t1 > GlideMostMs || Math.Abs(glideSpeed * Math.Exp(-t1 / tau)) < GlideLeast)
            gliding = false;
        return glideVertical ? (0, (float)moved) : ((float)moved, 0);
    }

    /// <summary>A click, a key, or new scrolling: no more glide.</summary>
    public void StopGlide() => gliding = false;
}

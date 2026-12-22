using System;
using System.Numerics;

namespace XIVGolf.Course;

/// <summary>The wind right now: the direction it blows towards (compass degrees), its speed, and whether it is random.</summary>
public readonly record struct WindNow(float Bearing, float Kmh, bool Random)
{
    public static readonly WindNow Calm = new(0, 0, false);

    /// <summary>Wind as a velocity in y/s (1 yalm ≈ 1 m, so y/s = km/h ÷ 3.6).</summary>
    public Vector3 Velocity
    {
        get
        {
            var b = Bearing * (MathF.PI / 180f);
            return new Vector3(MathF.Sin(b), 0, -MathF.Cos(b)) * (Kmh / 3.6f);
        }
    }
}

/// <summary>
/// Produces the wind for the live hole. Fixed wind is simply the hole's setting. Random wind picks a new speed and
/// direction inside the hole's ranges when a hole starts and after every shot (<see cref="NextShot"/>), blends to it
/// over a moment, and never changes while the ball is moving (a change asked for mid-flight waits for it to stop).
/// </summary>
public sealed class WindController
{
    /// <summary>A short blend after a change, so the wind streaks and the HUD don't jump.</summary>
    private const float BlendSeconds = 1.5f;

    private readonly Random rng = new();
    private HoleData? hole;
    private int? settingsHash;

    private float fromBearing, fromKmh, toBearing, toKmh;
    private double blendStart = double.MinValue;
    private bool newWindPending;
    private WindNow last = WindNow.Calm;

    /// <summary>A shot finished: random wind picks a new one for the next shot (once the ball is at rest).</summary>
    public void NextShot() => newWindPending = true;

    /// <summary>A hole (re)started: random wind starts straight at a fresh value, even on the same hole.</summary>
    public void NewHole()
    {
        hole = null;
        newWindPending = false;
    }

    public WindNow Update(HoleData? live, bool ballInFlight)
    {
        if (live == null)
            return last = WindNow.Calm;

        if (!live.WindRandom)
        {
            hole = live;
            settingsHash = null; // switching back to random later starts a fresh random wind
            newWindPending = false;
            return last = new WindNow(Normalize(live.WindBearing), MathF.Max(0, live.WindKmh), false);
        }

        var now = Environment.TickCount64 / 1000.0;
        var hash = HashCode.Combine(live.WindMinKmh, live.WindMaxKmh, live.WindAnyDirection, live.WindArcFrom, live.WindArcTo);

        // New hole or its random settings were edited: start straight at a fresh random wind
        // (even mid-flight: the old hole's wind must not linger).
        var reset = !ReferenceEquals(live, hole) || hash != settingsHash;
        if (reset)
        {
            hole = live;
            settingsHash = hash;
            (toBearing, toKmh) = Pick(live);
            (fromBearing, fromKmh) = (toBearing, toKmh);
            blendStart = double.MinValue;
            newWindPending = false;
        }

        // Keep the wind steady during a shot.
        if (ballInFlight && last.Random && !reset)
            return last;

        if (newWindPending)
        {
            newWindPending = false;
            var current = Blend(now);
            (fromBearing, fromKmh) = (current.Bearing, current.Kmh);
            (toBearing, toKmh) = Pick(live);
            blendStart = now;
        }

        return last = Blend(now);
    }

    private WindNow Blend(double now)
    {
        var t = (float)Math.Clamp((now - blendStart) / BlendSeconds, 0, 1);
        t = t * t * (3 - (2 * t)); // smoothstep
        var delta = ((toBearing - fromBearing + 540f) % 360f) - 180f; // shortest way round
        return new WindNow(Normalize(fromBearing + (delta * t)), fromKmh + ((toKmh - fromKmh) * t), true);
    }

    private (float Bearing, float Kmh) Pick(HoleData h)
    {
        var lo = MathF.Min(h.WindMinKmh, h.WindMaxKmh);
        var hi = MathF.Max(h.WindMinKmh, h.WindMaxKmh);
        var kmh = lo + ((float)rng.NextDouble() * (hi - lo));

        float bearing;
        if (h.WindAnyDirection)
        {
            bearing = (float)rng.NextDouble() * 360f;
        }
        else
        {
            // Clockwise arc from WindArcFrom to WindArcTo (e.g. 300 → 60 goes through north).
            var span = ((h.WindArcTo - h.WindArcFrom) % 360f + 360f) % 360f;
            bearing = h.WindArcFrom + ((float)rng.NextDouble() * span);
        }

        return (Normalize(bearing), MathF.Max(0, kmh));
    }

    private static float Normalize(float deg) => ((deg % 360f) + 360f) % 360f;
}

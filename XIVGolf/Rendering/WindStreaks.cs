using System;
using System.Collections.Generic;
using System.Numerics;

namespace XIVGolf.Rendering;

/// <summary>
/// Stylised wind: a handful of short, softly curved wisps drifting with the wind around the player at waist height.
/// Each wisp is a few points along a slight arc with a slow ripple running down it; it fades in, drifts and fades
/// out. More wind means more, faster and slightly longer wisps.
/// Purely visual: the ball uses the wind vector from the hole, not these particles.
/// </summary>
public sealed class WindStreaks
{
    /// <summary>Points along one wisp (segments = points - 1).</summary>
    private const int Points = 7;

    /// <summary>Brightest a wisp gets (the overlay's line colour is multiplied by this).</summary>
    private const float MaxAlpha = 0.3f;

    private const float FadeIn = 0.6f;
    private const float FadeOut = 0.9f;

    private readonly Random rng = new();
    private readonly List<Streak> streaks = new();

    /// <summary>Finished strands kept for reuse, so spawning doesn't allocate every few frames.</summary>
    private readonly Stack<Streak> pool = new();

    /// <summary>Wind frame of the last update (the wisps are laid out along it when drawn).</summary>
    private Vector3 windDir = Vector3.UnitX;

    private Vector3 windSide = Vector3.UnitZ;

    private sealed class Streak
    {
        public Vector3 Head;          // leading end (downwind)
        public float Age;
        public float Life;
        public float Length;          // yalms, along the wind
        public float Bend;            // sideways bow of the arc at its middle (signed)
        public float Rise;            // upward bow of the arc at its middle
        public float WavePhase;
        public float WaveSpeed;       // rad/s
        public float Bob;             // phase of the slow up/down drift
    }

    /// <param name="center">Where to show the wind (the player's feet).</param>
    /// <param name="wind">Wind velocity, y/s.</param>
    /// <param name="density">User setting, 0..2.</param>
    public void Update(float dt, Vector3 center, Vector3 wind, float density)
    {
        dt = Math.Clamp(dt, 0f, 0.1f);
        var speed = wind.Length();
        if (speed < 0.3f || density <= 0f)
        {
            foreach (var s in streaks)
                pool.Push(s);
            streaks.Clear();
            return;
        }

        var dir = wind / speed;
        var cross = Vector3.Cross(dir, Vector3.UnitY);
        var side = cross.LengthSquared() > 1e-8f ? Vector3.Normalize(cross) : Vector3.UnitX; // straight up/down wind
        windDir = dir;
        windSide = side;

        // Visual drift speed: a bit faster than the real wind so light breezes still read as movement.
        var drift = dir * MathF.Max(2.5f, speed * 1.3f);

        // 1 km/h ≈ 0.28 y/s. Around 6 strands in a light breeze, up to ~30 in a gale.
        var target = (int)(Math.Clamp(3 + (speed * 1.6f), 3, 30) * density);

        for (var i = streaks.Count - 1; i >= 0; i--)
        {
            var s = streaks[i];
            s.Age += dt;
            if (s.Age >= s.Life || Vector3.DistanceSquared(s.Head, center) > 30f * 30f)
            {
                streaks.RemoveAt(i);
                pool.Push(s);
                continue;
            }

            s.Head += drift * dt;
        }

        while (streaks.Count < target)
            streaks.Add(Spawn(center, dir, side, speed));
    }

    private Streak Spawn(Vector3 center, Vector3 dir, Vector3 side, float windSpeed)
    {
        // Spawn mostly upwind of the player so strands drift across the view, at waist height above the feet.
        var along = -8f + ((float)rng.NextDouble() * 12f);
        var across = -10f + ((float)rng.NextDouble() * 20f);
        var up = 0.95f + ((float)rng.NextDouble() * 0.3f);

        var s = pool.Count > 0 ? pool.Pop() : new Streak();
        s.Head = center + (dir * along) + (side * across) + new Vector3(0, up, 0);
        s.Age = 0;
        s.Life = 1.8f + ((float)rng.NextDouble() * 1.6f);
        s.Length = (0.7f + ((float)rng.NextDouble() * 0.6f)) * Math.Clamp(0.8f + (windSpeed * 0.04f), 0.8f, 1.4f);
        s.Bend = (rng.NextDouble() < 0.5 ? -1f : 1f) * (0.06f + ((float)rng.NextDouble() * 0.1f));
        s.Rise = -0.03f + ((float)rng.NextDouble() * 0.08f);
        s.WavePhase = (float)rng.NextDouble() * MathF.Tau;
        s.WaveSpeed = 2.5f + ((float)rng.NextDouble() * 2.5f);
        s.Bob = (float)rng.NextDouble() * MathF.Tau;
        return s;
    }

    /// <summary>Draws every wisp as a short curved polyline, faint at both ends and fading in and out over its life.</summary>
    public void Draw(Action<Vector3, Vector3, float, float> line)
    {
        var dir = windDir;
        var side = windSide;
        foreach (var s in streaks)
        {
            // Smooth fade in at birth and out at death.
            var life = Math.Clamp(MathF.Min(s.Age / FadeIn, (s.Life - s.Age) / FadeOut), 0f, 1f);
            life = life * life * (3f - (2f * life));
            if (life < 0.02f)
                continue;

            // Gentle up/down drift of the whole wisp, and a ripple travelling from head to tail.
            var bob = MathF.Sin(s.Bob + (s.Age * 1.3f)) * 0.06f;
            var wave = s.WavePhase + (s.Age * s.WaveSpeed);

            var prev = Vector3.Zero;
            for (var i = 0; i < Points; i++)
            {
                var u = i / (float)(Points - 1);          // 0 at the head, 1 at the tail
                var arc = MathF.Sin(u * MathF.PI);        // 0 at both ends, 1 in the middle
                var ripple = MathF.Sin(wave - (u * 3.2f)) * 0.035f * u;
                var p = s.Head
                    - (dir * (s.Length * u))
                    + (side * ((s.Bend * arc) + ripple))
                    + new Vector3(0, bob + (s.Rise * arc) + (ripple * 0.5f), 0);

                if (i > 0)
                {
                    // Segment midpoint along the wisp: brightest a little behind the head, tapering to both ends.
                    var um = (i - 0.5f) / (Points - 1);
                    var taper = MathF.Sin(MathF.Pow(um, 0.8f) * MathF.PI);
                    var alpha = MaxAlpha * life * taper;
                    if (alpha >= 0.02f)
                        line(prev, p, alpha, 1f + (0.8f * taper));
                }

                prev = p;
            }
        }
    }
}

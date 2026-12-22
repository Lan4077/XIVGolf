using System;
using System.Collections.Generic;
using System.Numerics;
using XIVGolf.Surfaces;

namespace XIVGolf.Physics;

/// <summary>
/// How far the ball goes at each pad power with the club in hand, on flat ground with no wind and no spin: the carry of
/// a lofted shot (<see cref="TrajectoryPredictor"/>), or the roll of a putt on the ball's lie. It gives the power meter
/// and the aim arrow their yalm marks and the pin tick. Rebuilt only when the club, the lie's grip or the physics change.
/// </summary>
public sealed class CarryTable
{
    /// <summary>Pad powers sampled (0, 1/Steps, ..., 1).</summary>
    private const int Steps = 40;

    /// <summary>Below this launch angle the shot is a putt: it rolls, it doesn't fly.</summary>
    private const float PuttLoft = 0.5f;

    private readonly float[] distance = new float[Steps + 1];
    private readonly List<Vector3> scratch = new();
    private (int Loft, int Scale, int Grip, int Physics)? key;

    /// <summary>The table holds usable distances (false e.g. when a putt has no lie to roll on).</summary>
    public bool Valid { get; private set; }

    /// <summary>The club in hand is the putter: distances are rolls, not carries.</summary>
    public bool Putt { get; private set; }

    /// <summary>
    /// Brings the table up to date for the launch angle <paramref name="loft"/>, the club's power scale (pad 100% =
    /// this fraction of the normal maximum speed) and the grip of the lie (rolling resistance; ≤ 0 = unknown).
    /// </summary>
    public void Refresh(float loft, float powerScale, float rollingResistance, BallPhysicsSettings s)
    {
        var physics = HashCode.Combine(
            HashCode.Combine(s.Gravity, s.AirDrag, s.SpinPerDegree, s.SpinPeakAngle, s.MaxSpinRpm, s.SpinDecay),
            HashCode.Combine(s.MagnusStrength, s.MaxLiftCoefficient, s.MaxLaunchSpeed));
        var putt = loft < PuttLoft;
        var k = ((int)MathF.Round(loft * 2f), (int)MathF.Round(powerScale * 1000f), putt ? (int)MathF.Round(rollingResistance * 1000f) : 0, physics);
        if (key == k)
            return;
        key = k;
        Putt = putt;

        if (putt)
        {
            // On flat ground a rolling ball only loses speed to rolling resistance: d = v² / (2 · rr · g).
            var decel = rollingResistance * s.Gravity;
            Valid = decel > 1e-4f;
            for (var i = 0; i <= Steps; i++)
            {
                var v = (i / (float)Steps) * powerScale * s.MaxLaunchSpeed;
                distance[i] = Valid ? v * v / (2f * decel) : 0f;
            }

            return;
        }

        for (var i = 0; i <= Steps; i++)
            distance[i] = TrajectoryPredictor.Simulate(0f, loft, (i / (float)Steps) * powerScale, 0f, Vector3.Zero, s, scratch);
        Valid = distance[Steps] > 0.5f;
    }

    /// <summary>The distance at pad power <paramref name="pad"/> (0..1), yalms.</summary>
    public float DistanceAt(float pad)
    {
        var t = Math.Clamp(pad, 0f, 1f) * Steps;
        var i = Math.Min((int)t, Steps - 1);
        return distance[i] + ((distance[i + 1] - distance[i]) * (t - i));
    }

    /// <summary>The pad power (0..1) that goes <paramref name="yalms"/>, or null when even 100% falls short.</summary>
    public float? PadPowerFor(float yalms)
    {
        if (!Valid || !(yalms > 0f) || yalms > distance[Steps])
            return null;
        for (var i = 1; i <= Steps; i++)
        {
            if (distance[i] < yalms)
                continue;
            var span = distance[i] - distance[i - 1];
            var t = span > 1e-5f ? (yalms - distance[i - 1]) / span : 1f;
            return (i - 1 + Math.Clamp(t, 0f, 1f)) / Steps;
        }

        return null;
    }

    /// <summary>
    /// Refreshes the table for the club in hand and the ball's lie (the grip of the surface it rests on; grass until
    /// the ball has touched anything).
    /// </summary>
    public void RefreshFor(Configuration config, Ball ball, bool putter, float powerScale)
    {
        float grip;
        lock (ball.Sync)
            grip = ball.HasContact ? ball.ContactSurface.RollingResistance : 0f;
        if (!(grip > 1e-4f))
            grip = config.Surfaces.Profiles.TryGetValue(SurfaceKind.Grass, out var grass) ? grass.RollingResistance : 0.15f;
        Refresh(putter ? 0f : config.AimLoft, powerScale, grip, config.Physics);
    }
}

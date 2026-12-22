using System;
using System.Collections.Generic;
using System.Numerics;

namespace XIVGolf.Physics;

/// <summary>
/// Predicts a shot's flight (the carry) with the same flight model as <see cref="Ball"/> (<see cref="FlightModel"/>):
/// gravity, quadratic air drag, Magnus lift from backspin and sidespin, and wind. No collisions: the flight ends when
/// the ball comes back down to its launch height. Pure maths at a fixed step of its own, safe to call from anywhere;
/// <see cref="Ball"/> itself is not touched.
/// </summary>
public static class TrajectoryPredictor
{
    /// <summary>Simulation step, seconds.</summary>
    public const float StepSeconds = 1f / 60f;

    /// <summary>Longest flight simulated, seconds.</summary>
    public const float MaxSeconds = 10f;

    /// <summary>One point is recorded every this many steps (plus the landing point).</summary>
    public const int RecordEvery = 3;

    /// <summary>
    /// Simulates a shot launched from the origin. <paramref name="points"/> is cleared and filled with the flight path
    /// relative to the launch point (first point = origin, last point = where it comes back to launch height, or where
    /// the simulation stopped). Returns the horizontal carry, yalms (0 if the ball never rises).
    /// </summary>
    /// <param name="bearingDegrees">Compass bearing (0 = north, -Z).</param>
    /// <param name="loftDegrees">Launch angle above the horizon.</param>
    /// <param name="power01">Power 0..1.</param>
    /// <param name="sideSpin">Spin bar -1..1 (+ curves right).</param>
    /// <param name="wind">Wind velocity, y/s (horizontal).</param>
    public static float Simulate(float bearingDegrees, float loftDegrees, float power01, float sideSpin, Vector3 wind,
        BallPhysicsSettings s, List<Vector3> points)
    {
        points.Clear();
        points.Add(Vector3.Zero);

        if (!float.IsFinite(bearingDegrees) || !float.IsFinite(loftDegrees) || !float.IsFinite(power01) || !float.IsFinite(sideSpin))
            return 0f;

        // Launch, as in Ball.Hit.
        FlightModel.Launch(bearingDegrees, loftDegrees, power01, sideSpin, s, out var velocity, out var spin, out _);

        if (velocity.Y <= 0f)
            return 0f;

        var g = new Vector3(0, -s.Gravity, 0);
        var position = Vector3.Zero;
        var maxSteps = (int)(MaxSeconds / StepSeconds);
        for (var step = 1; step <= maxSteps; step++)
        {
            // Same order as Ball.Step while flying: velocity, spin decay, then move.
            velocity += FlightModel.Acceleration(velocity, spin, wind, g, s) * StepSeconds;
            spin = FlightModel.DecaySpin(spin, StepSeconds, s);
            var previous = position;
            position += velocity * StepSeconds;

            if (position.Y <= 0f && velocity.Y < 0f)
            {
                // Back at launch height: the landing point, interpolated on the height.
                var span = previous.Y - position.Y;
                var t = span > 1e-6f ? previous.Y / span : 1f;
                var landing = Vector3.Lerp(previous, position, Math.Clamp(t, 0f, 1f));
                landing.Y = 0f;
                points.Add(landing);
                return new Vector2(landing.X, landing.Z).Length();
            }

            if (step % RecordEvery == 0)
                points.Add(position);
        }

        // Still in the air after MaxSeconds (e.g. a huge tailwind): the path as far as it got.
        if (points[^1] != position)
            points.Add(position);
        return new Vector2(position.X, position.Z).Length();
    }
}

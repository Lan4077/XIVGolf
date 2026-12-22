using System;
using System.Numerics;

namespace XIVGolf.Physics;

/// <summary>
/// The ball's flight maths, shared by the simulation (<see cref="Ball"/>) and the shot preview
/// (<see cref="TrajectoryPredictor"/>) so both always fly the same way. Pure functions, no state.
/// </summary>
internal static class FlightModel
{
    /// <summary>Real golf ball radius (m ≈ y), used for the spin ratio. The collision radius is a separate setting.</summary>
    public const float RealBallRadius = 0.0214f;

    /// <summary>What a full strike above or below centre adds beyond the club's own backspin (rpm at full power).</summary>
    private const float TopBackRpm = 1500f;

    /// <summary>0.5·ρ_air·A/m for a golf ball (1.2 kg/m³, 1.43e-3 m², 45.9 g). Lift accel = AeroFactor·CL·|v|².</summary>
    private const float AeroFactor = 0.01869f;

    /// <summary>
    /// Launch velocity and spin for a hit. <paramref name="sideSpin"/> is -1..1 from the spin bar (+ curves right).
    /// The backspin axis is horizontal, perpendicular to the shot, and stays fixed in space during the flight;
    /// sidespin is spin around the vertical (negative y-spin × forward velocity points to the right).
    /// </summary>
    /// <param name="backspinRpm">The backspin part, rpm (for the shot stats); negative = topspin.</param>
    /// <param name="backSpin">
    /// Where the ball is struck, -1 (top: topspin, a lower flight and more roll) .. +1 (bottom: double the club's
    /// backspin and more, a higher flight that bites on landing); 0 = the club's own backspin.
    /// </param>
    public static void Launch(float bearingDegrees, float loftDegrees, float power01, float sideSpin, BallPhysicsSettings s,
        out Vector3 velocity, out Vector3 spin, out float backspinRpm, float backSpin = 0f)
    {
        var power = Math.Clamp(power01, 0f, 1f);
        velocity = Ball.LaunchDirection(bearingDegrees, loftDegrees) * (power * s.MaxLaunchSpeed);

        var clubRpm = s.SpinRpmFor(loftDegrees, power01);
        backspinRpm = clubRpm + (Math.Clamp(backSpin, -1f, 1f) * (clubRpm + (TopBackRpm * power)));
        var axis = Vector3.Cross(Ball.LaunchDirection(bearingDegrees, 0f), Vector3.UnitY);
        spin = axis * (backspinRpm * MathF.Tau / 60f);

        var sideRpm = Math.Clamp(sideSpin, -1f, 1f) * s.MaxSideSpinRpm * power;
        spin += new Vector3(0, -sideRpm * MathF.Tau / 60f, 0);
    }

    /// <summary>Gravity + quadratic air drag + Magnus lift from the ball's spin, all relative to the moving air (wind).</summary>
    public static Vector3 Acceleration(Vector3 velocity, Vector3 spin, Vector3 wind, Vector3 gravity, BallPhysicsSettings s)
    {
        var v = velocity - wind;
        var speed = v.Length();
        var a = gravity - (MathF.Max(s.AirDrag, 0f) * speed * v);

        var w = spin.Length();
        if (w > 1e-3f && speed > 0.5f)
        {
            var magnus = Vector3.Cross(spin, v); // backspin × forward velocity = "up" relative to the path
            var len = magnus.Length();
            if (len > 1e-6f)
            {
                var spinRatio = RealBallRadius * w / speed;
                var cl = MathF.Min(s.MaxLiftCoefficient, s.MagnusStrength * spinRatio);
                a += magnus / len * (AeroFactor * cl * speed * speed);
            }
        }

        return a;
    }

    /// <summary>Spin after <paramref name="dt"/> seconds of air friction.</summary>
    public static Vector3 DecaySpin(Vector3 spin, float dt, BallPhysicsSettings s) => spin * MathF.Exp(-s.SpinDecay * dt);
}

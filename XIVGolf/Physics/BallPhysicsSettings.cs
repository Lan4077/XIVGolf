using System;

namespace XIVGolf.Physics;

/// <summary>
/// Tunable physics constants. Units are yalms (≈ metres) and seconds.
/// Public fields (not properties) so the UI can bind sliders to them with <c>ref</c>.
/// </summary>
[Serializable]
public sealed class BallPhysicsSettings
{
    /// <summary>Downward acceleration, y/s².</summary>
    public float Gravity = 9.81f;

    /// <summary>Collision radius of the ball. A real golf ball is 0.021 m; a little bigger is kinder to thin seams in the mesh.</summary>
    public float Radius = 0.05f;

    /// <summary>Quadratic air drag coefficient k in a = -k·|v|·v. Real golf ball ≈ 0.0047.</summary>
    public float AirDrag = 0.0047f;

    // ---- Backspin (Magnus lift) ----
    // A hit gives the ball backspin around a horizontal axis. Spin + speed make lift perpendicular to the flight path
    // (Magnus effect): a = 0.5·ρ·A/m · CL · |v|², with lift coefficient CL = MagnusStrength · (r·ω / |v|), capped.

    /// <summary>Backspin per degree of launch angle at full power, rpm/°. Real clubs: driver ≈ 3000 rpm, wedge ≈ 9000.</summary>
    public float SpinPerDegree = 200f;

    /// <summary>
    /// Launch angle with the most spin. Steeper launches get less spin, down to none at 90°, because backspin lift
    /// points "up and back" relative to the flight path and would drag a near-vertical ball backwards.
    /// </summary>
    public float SpinPeakAngle = 35f;

    /// <summary>
    /// Sidespin at ±100% on the spin bar at full power, rpm (scaled by power). Sidespin tilts the lift sideways and
    /// curves the ball: + curves right (fade/slice), − curves left (draw/hook). 2000 rpm ≈ 65 y of curve on a full drive.
    /// </summary>
    public float MaxSideSpinRpm = 2000f;

    /// <summary>Upper limit on backspin, rpm.</summary>
    public float MaxSpinRpm = 8000f;

    /// <summary>Fraction of spin lost per second in flight (real balls lose ~4 %/s).</summary>
    public float SpinDecay = 0.04f;

    /// <summary>Lift coefficient per unit spin ratio (r·ω/|v|). Measured golf-ball data is roughly 1.5–2.</summary>
    public float MagnusStrength = 1.5f;

    /// <summary>Largest lift coefficient allowed. Real golf balls top out around 0.2–0.3.</summary>
    public float MaxLiftCoefficient = 0.2f;

    /// <summary>Fraction of the impact (normal) speed kept after a bounce. 0 = dead stop, 1 = perfectly elastic.</summary>
    public float Restitution = 0.30f;

    /// <summary>
    /// Coulomb friction during a bounce: how much the impact bites into the sliding (tangential) speed.
    /// One impact never removes more than 2/7 of the sliding speed (the ball starts rolling instead).
    /// </summary>
    public float BounceFriction = 0.80f;

    /// <summary>
    /// How much of the ball's spin acts when it lands or bounces: 0 = none (spin was simply lost before 0.10.1),
    /// 1 = a solid sphere's. Backspin bites and can pull the ball back; spin left after a bounce carries on.
    /// </summary>
    public float BounceSpin = 1f;

    /// <summary>
    /// Rolling resistance coefficient: deceleration while rolling is RollingResistance · g · cos(slope).
    /// ~0.06 = fast green, ~0.15 = fairway, ~0.3 = rough.
    /// </summary>
    public float RollingResistance = 0.15f;

    /// <summary>
    /// A slow ball on a slope no steeper than this stays put (static friction). It also stays on steeper slopes
    /// if rolling resistance alone can hold it there (tan(slope) ≤ 1.4·RollingResistance).
    /// </summary>
    public float MaxRestSlopeDegrees = 8f;

    /// <summary>Below this speed (y/s) a rolling ball is allowed to come to rest.</summary>
    public float StopSpeed = 0.15f;

    /// <summary>Impacts slower than this (normal speed, y/s) don't bounce: the ball settles and starts rolling.</summary>
    public float LandingSpeed = 1.0f;

    /// <summary>Surfaces steeper than this are treated as walls: the ball bounces off but never rolls on them.</summary>
    public float MaxRollSlopeDegrees = 60f;

    /// <summary>Fixed simulation step, in steps per second.</summary>
    public int TickRate = 120;

    /// <summary>Ball speed at 100% power, y/s. Scaled for FFXIV zones: a full drive carries ~130-160 y (a real pro drive would be ~70).</summary>
    public float MaxLaunchSpeed = 45f;

    /// <summary>Backspin (rpm) for a shot with this launch angle and power (0..1).</summary>
    public float SpinRpmFor(float launchDegrees, float power01)
    {
        var a = Math.Max(launchDegrees, 0f);
        var peak = Math.Clamp(SpinPeakAngle, 1f, 89f);
        var factor = a <= peak ? a : peak * Math.Max(0f, (90f - a) / (90f - peak));
        return Math.Min(MaxSpinRpm, SpinPerDegree * factor) * Math.Clamp(power01, 0f, 1f);
    }

    public void ResetToDefaults()
    {
        var d = new BallPhysicsSettings();
        Gravity = d.Gravity;
        Radius = d.Radius;
        AirDrag = d.AirDrag;
        SpinPerDegree = d.SpinPerDegree;
        SpinPeakAngle = d.SpinPeakAngle;
        MaxSpinRpm = d.MaxSpinRpm;
        MaxSideSpinRpm = d.MaxSideSpinRpm;
        SpinDecay = d.SpinDecay;
        MagnusStrength = d.MagnusStrength;
        MaxLiftCoefficient = d.MaxLiftCoefficient;
        Restitution = d.Restitution;
        BounceFriction = d.BounceFriction;
        BounceSpin = d.BounceSpin;
        RollingResistance = d.RollingResistance;
        MaxRestSlopeDegrees = d.MaxRestSlopeDegrees;
        StopSpeed = d.StopSpeed;
        LandingSpeed = d.LandingSpeed;
        MaxRollSlopeDegrees = d.MaxRollSlopeDegrees;
        TickRate = d.TickRate;
        MaxLaunchSpeed = d.MaxLaunchSpeed;
    }
}

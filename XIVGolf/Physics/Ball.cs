using System;
using System.Collections.Generic;
using System.Numerics;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;
using XIVGolf.Geometry;
using XIVGolf.Surfaces;

namespace XIVGolf.Physics;

public enum BallState
{
    /// <summary>Not on the course.</summary>
    None,

    /// <summary>At rest on a surface: can be hit.</summary>
    Resting,

    /// <summary>In contact with a walkable surface, rolling (and possibly slowing to a stop).</summary>
    Rolling,

    /// <summary>In the air (after a hit, a bounce, or rolling off an edge).</summary>
    Flying,

    /// <summary>Dropped into the cup.</summary>
    InHole,
}

/// <summary>The cup the ball can drop into.</summary>
public readonly record struct CupTarget(Vector3 Center, Vector3 Normal, float Radius, float CaptureSpeed);

/// <summary>Numbers for the shot currently in progress (or the last one).</summary>
public sealed class ShotStats
{
    public Vector3 Start { get; init; }
    public float LaunchSpeed { get; init; }
    public float LoftDegrees { get; init; }
    public float BearingDegrees { get; init; }
    public float SpinRpm { get; init; }

    /// <summary>Sidespin from the spin bar, -1..1 (+ = curves right).</summary>
    public float SideSpin { get; init; }

    public float Duration { get; set; }
    public float AirTime { get; set; }
    public float Apex { get; set; }
    public int Bounces { get; set; }
    public float? Carry { get; set; }
    public float Total { get; set; }
    public bool Finished { get; set; }
    public bool Lost { get; set; }
    public bool Holed { get; set; }

    /// <summary>The ball has touched something (ground, wall, water...) since it was hit.</summary>
    public bool Touched { get; set; }

    /// <summary>Ended in a hazard (water). The ball went back to its last lie.</summary>
    public bool InHazard { get; set; }
    public Vector3? HazardPoint { get; set; }

    /// <summary>Which hazard: Water, OutOfBounds, or any kind the player marked as a hazard.</summary>
    public SurfaceKind HazardKind { get; set; }
}

/// <summary>
/// The golf ball: a sphere simulated at a fixed time step against the zone's static collision mesh.
///
/// Model (per step):
///  • Flying: gravity + quadratic air drag + Magnus lift from backspin (spin set by launch angle, decaying); continuous collision by casting a ray along the motion.
///  • Impact: velocity split into normal / tangential parts. The normal part bounces back scaled by restitution;
///    the tangential part loses speed to Coulomb friction proportional to the impact. Gentle impacts on walkable
///    surfaces don't bounce: the ball starts rolling.
///  • Rolling: the ball is snapped onto the surface and moves in its plane. Acceleration down the slope is
///    5/7·g·sin(slope) (solid sphere rolling without slipping) against rolling resistance μr·g·cos(slope).
///  • Rest (static friction): a slow ball on a slope no steeper than MaxRestSlope stops and stays.
/// </summary>
public sealed class Ball
{
    private const float GroundSnapDistance = 0.03f;
    private const float TrailInterval = 1f / 30f;
    private const int MaxTrailPoints = 6000;
    private const float MaxShotSeconds = 90f;
    private const float LostBelowLie = 300f;

    /// <summary>Height above the target point of the first ground probe when placing the ball (see <see cref="Place"/>).</summary>
    private const float PlaceProbeLow = 0.5f;

    /// <summary>
    /// Largest fraction of sliding speed one impact can remove. A solid sphere hitting a surface stops slipping once
    /// its sliding speed drops to 5/7 of the incoming value (the rest goes into spin), so friction takes at most 2/7.
    /// </summary>
    private const float MaxFrictionLoss = 2f / 7f;

    /// <summary>How far off a surface the corner check (see <see cref="Move"/>) starts, so it can't hit that surface.</summary>
    private const float CornerProbeStart = 0.001f;

    private readonly List<Vector3> trail = new();

    /// <summary>
    /// Events of the current call (step, stop, ...), raised in order once it has finished and the lock is released,
    /// so handlers never see the ball half-way through a state change.
    /// </summary>
    private readonly List<PendingEvent> pendingEvents = new();
    private float trailTimer;

    /// <summary>
    /// Downhill pull (g·sin(slope)) of the previous rolling step; zero after a flight, a hit or a teleport.
    /// When it flips direction under a slow ball, the ball is sitting in a crease (a V-shaped dip) and may rest there.
    /// </summary>
    private Vector3 lastSlopePull;

    /// <summary>Time the ball has been moving without a shot in progress (after placing it, or after a shot ended).</summary>
    private float looseMotionTime;

    /// <summary>Lock this when reading the ball from another thread (the overlay does).</summary>
    public object Sync { get; } = new();

    public BallState State { get; private set; } = BallState.None;
    public Vector3 Position { get; private set; }
    public Vector3 Velocity { get; private set; }

    /// <summary>Angular velocity, rad/s: backspin around a horizontal axis plus sidespin around the vertical. Cleared on every impact.</summary>
    public Vector3 Spin { get; private set; }

    public float SpinRpm => Spin.Length() * (60f / MathF.Tau);
    public uint Territory { get; private set; }

    /// <summary>Where the ball last came to rest (or was placed). Lost balls return here.</summary>
    public Vector3 LastLie { get; private set; }

    /// <summary>
    /// The ball is lying in a hazard without a shot to blame (e.g. placed or teed up over water). It can't be hit
    /// from there; place it again or go back to a checkpoint.
    /// </summary>
    public bool RestingInHazard { get; private set; }

    public bool HasContact { get; private set; }
    public Vector3 ContactNormal { get; private set; } = Vector3.UnitY;
    public ColliderType ContactCollider { get; private set; }
    public ulong ContactMaterial { get; private set; }

    /// <summary>What the ball is on (or last touched): surface kind, id and the values used.</summary>
    public SurfaceResponse ContactSurface { get; private set; }

    public ShotStats? Shot { get; private set; }

    /// <summary>Wind velocity (y/s, horizontal) acting on the ball in flight. Set from the hole being played.</summary>
    public Vector3 Wind { get; set; }

    /// <summary>The active cup, if any. The ball drops in when it crosses it slowly enough.</summary>
    public CupTarget? Cup { get; set; }

    /// <summary>Accumulated rolling rotation (radians), used to spin a custom ball texture.</summary>
    public float RollAngle { get; private set; }
    public IReadOnlyList<Vector3> Trail => trail;

    public bool IsPlaced => State != BallState.None;
    public bool IsMoving => State is BallState.Rolling or BallState.Flying;

    /// <summary>
    /// Raised on the framework thread when a shot ends (ball stopped, lost, in a hazard or holed). Like the other ball
    /// events, it is raised after the step (or call) that caused it has finished, outside <see cref="Sync"/>.
    /// </summary>
    public event Action<Ball, ShotStats>? ShotFinished;

    /// <summary>Raised when the ball drops into the cup (after ShotFinished for that shot).</summary>
    public event Action<Ball>? Holed;

    /// <summary>The ball caught the rim and spun out (raised after the step, like the others).</summary>
    public event Action<Ball>? LippedOut;

    /// <summary>The last hole ended with a gimme (<see cref="TapIn"/>), not a shot dropping in.</summary>
    public bool LastHoleTapIn { get; private set; }

    /// <summary>Set by a lip-out until the ball is clear of the cup again: it can't drop in on the way out.</summary>
    private bool onRim;

    /// <summary>A rolling ball up to this many times the capture speed catches the rim and spins out; faster ones skim straight over.</summary>
    private const float LipOutSpeedFactor = 1.8f;

    /// <summary>Speed a lip-out keeps.</summary>
    private const float LipOutKeep = 0.6f;

    /// <summary>
    /// Raised when a shot in flight first touches something that isn't a hazard (ground, or a wall), with the impact
    /// speed. Carry is measured at the same moment.
    /// </summary>
    public event Action<Ball, float>? FirstLanding;

    // ------------------------------------------------------------------ placement / hitting

    /// <summary>
    /// Puts the ball at <paramref name="position"/>. With <paramref name="snapToGround"/> it is dropped onto the
    /// surface below; otherwise it starts exactly there and falls if it is in the air.
    /// </summary>
    public void Place(Vector3 position, uint territory, BallPhysicsSettings s, IWorldCollider world, bool snapToGround)
    {
        lock (Sync)
        {
            Territory = territory;
            Velocity = Vector3.Zero;
            Spin = Vector3.Zero;
            Shot = null;
            trail.Clear();
            HasContact = false;
            RestingInHazard = false;
            lastSlopePull = Vector3.Zero;
            looseMotionTime = 0;
            onRim = false;

            // Cast from just above the point first, so a spot under a table, bench or low arch doesn't snap onto its
            // top; then from higher up, for points that are slightly below the ground.
            if (snapToGround &&
                (world.Raycast(position + new Vector3(0, PlaceProbeLow, 0), -Vector3.UnitY, PlaceProbeLow + 100f, out var ground) ||
                 world.Raycast(position + new Vector3(0, 2f, 0), -Vector3.UnitY, 2f + 100f, out ground)))
            {
                SetContact(ground);
                Position = ground.Point + (ground.Normal * s.Radius);
                State = BallState.Rolling; // let the physics decide if it can stay on this slope
            }
            else
            {
                Position = position;
                State = BallState.Flying;
            }

            LastLie = Position;
        }
    }

    public void Remove()
    {
        lock (Sync)
        {
            State = BallState.None;
            Velocity = Vector3.Zero;
            Spin = Vector3.Zero;
            Shot = null;
            trail.Clear();
            lastSlopePull = Vector3.Zero;
            looseMotionTime = 0;
        }
    }

    /// <summary>Stops the ball where it is (debug).</summary>
    public void Stop()
    {
        try
        {
            lock (Sync)
            {
                if (!IsPlaced || State == BallState.InHole)
                    return;
                Velocity = Vector3.Zero;
                Spin = Vector3.Zero;
                State = BallState.Resting;
                LastLie = Position;
                looseMotionTime = 0;
                if (Shot is { Finished: false })
                    FinishShot(lost: false);
            }
        }
        finally
        {
            RaisePendingEvents();
        }
    }

    public void ReturnToLastLie()
    {
        try
        {
            lock (Sync)
            {
                if (!IsPlaced)
                    return;

                // Taking the ball back while a shot is still going counts as a lost ball (stroke and distance),
                // so it can't be used to dodge a hazard the ball is heading for.
                if (Shot is { Finished: false })
                    FinishShot(lost: true);

                RestingInHazard = false;
                Position = LastLie;
                Velocity = Vector3.Zero;
                Spin = Vector3.Zero;
                State = BallState.Rolling; // re-settles on the surface next step
                HasContact = false;
                lastSlopePull = Vector3.Zero;
                looseMotionTime = 0;
            }
        }
        finally
        {
            RaisePendingEvents();
        }
    }

    /// <summary>
    /// Direction for a shot. Bearing is a compass angle: 0° = north (-Z), 90° = east (+X), 180° = south (+Z), 270° = west.
    /// Loft is the launch angle above the horizon.
    /// </summary>
    public static Vector3 LaunchDirection(float bearingDegrees, float loftDegrees)
    {
        var b = bearingDegrees * (MathF.PI / 180f);
        var l = loftDegrees * (MathF.PI / 180f);
        var horizontal = new Vector3(MathF.Sin(b), 0, -MathF.Cos(b));
        return (horizontal * MathF.Cos(l)) + (Vector3.UnitY * MathF.Sin(l));
    }

    /// <summary>Compass bearing (degrees, 0 = north) of a horizontal direction.</summary>
    public static float BearingOf(Vector3 direction)
    {
        var deg = MathF.Atan2(direction.X, -direction.Z) * (180f / MathF.PI);
        return deg < 0 ? deg + 360f : deg;
    }

    /// <summary>
    /// Hits the ball. Only possible while it is at rest. <paramref name="sideSpin"/> is -1..1 from the spin bar
    /// (+ curves right, − curves left).
    /// </summary>
    public bool Hit(float bearingDegrees, float loftDegrees, float power01, BallPhysicsSettings s, float sideSpin = 0f, float backSpin = 0f)
    {
        lock (Sync)
        {
            if (State != BallState.Resting || RestingInHazard)
                return false;

            // A NaN from a bad input would poison the ball's position (and everything derived from it) for good.
            if (!float.IsFinite(bearingDegrees) || !float.IsFinite(loftDegrees) || !float.IsFinite(power01) || !float.IsFinite(sideSpin) || !float.IsFinite(backSpin))
                return false;

            FlightModel.Launch(bearingDegrees, loftDegrees, power01, sideSpin, s, out var velocity, out var spin, out var rpm, backSpin);
            Velocity = velocity;
            Spin = spin;
            State = BallState.Flying;
            HasContact = false;
            lastSlopePull = Vector3.Zero;
            looseMotionTime = 0;
            onRim = false;

            Shot = new ShotStats
            {
                Start = Position,
                LaunchSpeed = Math.Clamp(power01, 0f, 1f) * s.MaxLaunchSpeed,
                LoftDegrees = loftDegrees,
                BearingDegrees = bearingDegrees,
                SpinRpm = rpm,
                SideSpin = Math.Clamp(sideSpin, -1f, 1f),
            };

            trail.Clear();
            trail.Add(Position);
            trailTimer = 0;
            return true;
        }
    }

    // ------------------------------------------------------------------ simulation

    /// <summary>Advances the simulation by one fixed step, then raises the events that happened during it.</summary>
    public void Step(float dt, BallPhysicsSettings s, IWorldCollider world, ISurfaceResolver surfaces)
    {
        try
        {
            lock (Sync)
                StepLocked(dt, s, world, surfaces);
        }
        finally
        {
            RaisePendingEvents();
        }
    }

    private void StepLocked(float dt, BallPhysicsSettings s, IWorldCollider world, ISurfaceResolver surfaces)
    {
        if (!IsMoving)
            return;

        var g = new Vector3(0, -s.Gravity, 0);
        var before = Position;

        if (State == BallState.Flying)
            lastSlopePull = Vector3.Zero;

        if (State == BallState.Rolling)
            StepRolling(dt, s, world, surfaces, g);

        if (State == BallState.Rolling || State == BallState.Flying)
        {
            if (State == BallState.Flying)
            {
                Velocity += FlightModel.Acceleration(Velocity, Spin, Wind, g, s) * dt;
                Spin = FlightModel.DecaySpin(Spin, dt, s);
                if (Shot != null && Shot.Carry == null)
                    Shot.AirTime += dt;
            }

            Move(Velocity * dt, s, world, surfaces);
        }

        UpdateShot(dt);
        RecordTrail(dt);

        if ((State is BallState.Rolling or BallState.Resting) && HasContact)
            RollAngle = (RollAngle + (Vector3.Distance(before, Position) / MathF.Max(s.Radius, 0.01f))) % MathF.Tau;

        if (Cup is { } cup && TryCapture(cup, s))
            return;

        // Safety nets: lost ball, or a shot that never settles (e.g. stuck in a crevice).
        if (Position.Y < LastLie.Y - LostBelowLie)
        {
            LoseBall();
        }
        else if (Shot is { Finished: false } shot && shot.Duration > MaxShotSeconds)
        {
            Velocity = Vector3.Zero;
            if (HasContact)
                SetResting();
            else
                LoseBall(); // still in the air (e.g. bouncing around in a crevice): it must not rest mid-air
        }
        else if (IsMoving && Shot is not { Finished: false } && (looseMotionTime += dt) > MaxShotSeconds)
        {
            // Same for a ball moving without a shot (placed, or re-settling after one) that never settles.
            Velocity = Vector3.Zero;
            Spin = Vector3.Zero;
            if (HasContact)
            {
                SetResting();
            }
            else
            {
                // Nothing underneath (e.g. placed over a void, falling and coming back forever): take it off the course.
                State = BallState.None;
                trail.Clear();
                looseMotionTime = 0;
            }
        }
    }

    private void StepRolling(float dt, BallPhysicsSettings s, IWorldCollider world, ISurfaceResolver surfaces, Vector3 g)
    {
        var r = s.Radius;
        var probeDir = HasContact ? -ContactNormal : -Vector3.UnitY;

        if (!world.Raycast(Position, probeDir, r + GroundSnapDistance, out var ground) ||
            !IsRollable(ground.Normal, s))
        {
            // Rolled off an edge (or onto something too steep): it's airborne now.
            State = BallState.Flying;
            HasContact = false;
            lastSlopePull = Vector3.Zero;
            return;
        }

        SetContact(ground);
        var surface = Sanitize(surfaces.Resolve(ground, s));
        ContactSurface = surface;
        if (surface.Hazard)
        {
            EnterHazard();
            return;
        }

        var n = ground.Normal;
        Position = ground.Point + (n * r);

        // Keep only the in-plane part of the velocity.
        var v = Velocity - (Vector3.Dot(Velocity, n) * n);

        var normalG = -Vector3.Dot(g, n);          // g·cos(slope)
        var slopeG = g + (normalG * n);            // g·sin(slope), pointing downhill

        // Static friction: a slow ball stays put on a gentle slope, or on any slope where gravity can't
        // overcome rolling resistance (otherwise it would sit there "rolling" at zero speed forever).
        // It also stays at the bottom of a V-shaped dip whose sides are too steep to hold it on their own (it would
        // jitter across the crease forever): there the downhill pull flips direction from one step to the next.
        // The pull also flips when a ball creeps over a ridge; there the ball was moving against the old pull
        // (uphill) instead of with it, and it must roll on down the other side.
        var slopePull = slopeG.Length() * (5f / 7f);
        var slow = v.Length() < s.StopSpeed;
        var inValley = slow && Vector3.Dot(lastSlopePull, slopeG) < 0 && Vector3.Dot(lastSlopePull, Velocity) > 0;
        lastSlopePull = slopeG;
        var canHold = inValley || SlopeDegrees(n) <= s.MaxRestSlopeDegrees || slopePull <= surface.RollingResistance * normalG;
        if (slow && canHold)
        {
            Velocity = Vector3.Zero;
            SetResting();
            return;
        }

        v += slopeG * (5f / 7f) * dt;

        // Rolling resistance always opposes motion and can only slow the ball down to zero, never reverse it.
        // (Never negative: with a wall angle over 90° in a hand-edited config, normalG could be.)
        var resist = MathF.Max(surface.RollingResistance * normalG * dt, 0f);
        var speed = v.Length();
        v = speed <= resist ? Vector3.Zero : v * ((speed - resist) / speed);

        Velocity = v;
    }

    /// <summary>Moves the ball along <paramref name="displacement"/>, handling up to a few collisions on the way.</summary>
    /// <summary>
    /// What friction takes off the contact slip in one impact: <paramref name="maxFraction"/> of it at most (2/7 on
    /// rigid ground, where the ball then rolls), and never more than <paramref name="cap"/> (Coulomb friction).
    /// </summary>
    private static Vector3 FrictionTake(Vector3 slip, float maxFraction, float cap)
    {
        var length = slip.Length();
        if (length < 1e-6f || !(cap > 0f))
            return Vector3.Zero;
        return slip * (MathF.Min(length * maxFraction, cap) / length);
    }

    private void Move(Vector3 displacement, BallPhysicsSettings s, IWorldCollider world, ISurfaceResolver surfaces)
    {
        var r = s.Radius;
        var remaining = displacement;

        for (var i = 0; i < 4; i++)
        {
            var len = remaining.Length();
            if (len < 1e-6f)
                return;

            var dir = remaining / len;
            if (!world.Raycast(Position, dir, len + r, out var hit))
            {
                Position += remaining;
                return;
            }

            // Stop where the sphere touches the surface, but not inside other geometry close behind it: in a corner
            // the full radius along this normal can reach into the neighbouring wall, and the next ray would start
            // behind it. Then the ball sits halfway between the two.
            var clearance = r;
            if (world.Raycast(hit.Point + (hit.Normal * CornerProbeStart), hit.Normal, r, out var behind))
                clearance = MathF.Min(r, (behind.Distance + CornerProbeStart) * 0.5f);
            var contact = hit.Point + (hit.Normal * clearance);
            var travelled = MathF.Min(Vector3.Distance(Position, contact), len);
            Position = contact;

            var speedBefore = Velocity.Length();
            Collide(hit, s, surfaces);

            // Spend the rest of this step's distance in the new direction, scaled by the speed lost in the impact.
            var left = len - travelled;
            remaining = speedBefore > 1e-6f && left > 0
                ? Velocity * (left / speedBefore)
                : Vector3.Zero;

            // Stopped by the impact (e.g. went into a hazard and back to the last lie): nothing left to move.
            if (Velocity == Vector3.Zero)
                return;
        }
    }

    private void Collide(in SurfaceHit hit, BallPhysicsSettings s, ISurfaceResolver surfaces)
    {
        var n = hit.Normal;
        var vn = Vector3.Dot(Velocity, n);
        if (vn >= 0)
            return; // already moving away from this surface

        if (Shot != null)
            Shot.Touched = true;

        var surface = Sanitize(surfaces.Resolve(hit, s));
        ContactSurface = surface;
        if (surface.Hazard)
        {
            SetContact(hit);
            EnterHazard();
            return;
        }

        // Rigid ground can take at most 2/7 of the sliding speed; soft ground (sand, snow) can take more.
        var maxSlideLoss = MaxFrictionLoss + (Math.Clamp(surface.Softness, 0f, 1f) * (1f - MaxFrictionLoss));

        var vt = Velocity - (vn * n);
        var rollable = IsRollable(n, s);

        // The spin that takes part in this impact (BounceSpin 0 = none, all of it is lost as before 0.10.1), and how
        // fast it moves the bottom of the ball over the surface: backspin pushes it forward, so friction holds the
        // ball back harder (it bites, and can even pull back). Spin around the normal doesn't touch the surface.
        var spin = Spin * Math.Clamp(s.BounceSpin, 0f, 2f);
        var spinSlip = Vector3.Cross(n, spin) * FlightModel.RealBallRadius;

        // Rolling over a gentle crease (terrain is tessellated): follow the new surface, keep the speed.
        if (State == BallState.Rolling && rollable && HasContact && Vector3.Dot(n, ContactNormal) > 0.866f)
        {
            Spin = Vector3.Zero;
            var speed = Velocity.Length();
            var vtLen = vt.Length();
            Velocity = vtLen > 1e-6f ? vt * (speed / vtLen) : Vector3.Zero;
            SetContact(hit);
            return;
        }

        if (State == BallState.Flying && Shot is { Carry: null } shot)
        {
            shot.Carry = HorizontalDistance(shot.Start, Position);
            pendingEvents.Add(new PendingEvent(BallEventKind.FirstLanding, shot, -vn));
        }

        // Soft landing on walkable ground: no bounce, start rolling (the touchdown still costs some speed). Rolling
        // doesn't model spin, so whatever the touchdown didn't use is gone.
        if (-vn < s.LandingSpeed && rollable)
        {
            Velocity = vt - FrictionTake(vt + spinSlip, maxSlideLoss, surface.BounceFriction * -vn);
            Spin = Vector3.Zero;
            State = BallState.Rolling;
            SetContact(hit);
            return;
        }

        // Bounce.
        if (Shot != null)
            Shot.Bounces++;

        // Friction works on the slip of the contact point (sliding + spin). It can only slow it until the ball rolls
        // without slipping; for a solid sphere that keeps at least 5/7 of it. (Uncapped, steep impacts lost ALL
        // lateral speed and bounced straight up.)
        var slip = vt + spinSlip;
        var taken = FrictionTake(slip, maxSlideLoss, surface.BounceFriction * (1f + surface.Restitution) * -vn);
        vt -= taken;

        // The same friction turns the ball (solid sphere: Δω = 5/2 · n × Δv / r), at most until it rolls; on soft
        // ground the extra grip only costs speed. Spin left after the bounce carries into the next hop.
        var spinPart = taken;
        var rollingLimit = slip.Length() * MaxFrictionLoss;
        if (spinPart.Length() > rollingLimit)
            spinPart *= rollingLimit / spinPart.Length();
        Spin = s.BounceSpin > 0f ? spin + (Vector3.Cross(n, spinPart) * (2.5f / FlightModel.RealBallRadius)) : Vector3.Zero;

        Velocity = vt + (n * (-vn * surface.Restitution));
        State = BallState.Flying;
        HasContact = false;
        lastSlopePull = Vector3.Zero;
    }

    // ------------------------------------------------------------------ helpers

    private void SetResting()
    {
        // Came to rest somewhere the player can't play from (out of bounds): that's where the shot is lost.
        if (HasContact && ContactSurface.HazardOnRest)
        {
            EnterHazard();
            return;
        }

        State = BallState.Resting;
        Spin = Vector3.Zero;
        LastLie = Position;
        RestingInHazard = false;
        looseMotionTime = 0;
        if (Shot is { Finished: false })
            FinishShot(lost: false);
    }

    /// <summary>
    /// Drops the ball into the cup if its centre is over the cup, it is (nearly) on the surface, and it is moving
    /// across the cup slowly enough. Faster balls skim over or lip out, like in real golf.
    /// </summary>
    private bool TryCapture(CupTarget cup, BallPhysicsSettings s)
    {
        // Only a shot can end in the cup (placing or dropping the ball onto it doesn't count).
        if (State is BallState.None or BallState.InHole || Shot is not { Finished: false })
            return false;

        var up = cup.Normal.LengthSquared() > 0.5f ? Vector3.Normalize(cup.Normal) : Vector3.UnitY;
        var d = Position - cup.Center;
        var height = Vector3.Dot(d, up);
        var lateral = d - (up * height);
        if (lateral.Length() > cup.Radius || height > s.Radius + 0.2f || height < -1f)
        {
            if (lateral.Length() > cup.Radius)
                onRim = false; // clear of the cup: the next pass may drop in (or lip out) again
            return false;
        }

        if (onRim)
            return false; // spinning out after a lip-out

        var v = Velocity;
        var horizontal = v - (up * Vector3.Dot(v, up));
        var acrossCup = horizontal.Length();
        if (acrossCup > cup.CaptureSpeed)
        {
            LipOut(cup, up, lateral, horizontal, acrossCup);
            return false;
        }

        Velocity = Vector3.Zero;
        Spin = Vector3.Zero;
        HasContact = false;
        Position = cup.Center - (up * 0.05f);
        State = BallState.InHole;
        LastHoleTapIn = false;

        Shot!.Holed = true;
        FinishShot(lost: false);
        pendingEvents.Add(new PendingEvent(BallEventKind.Holed, Shot, 0f));
        return true;
    }

    /// <summary>
    /// The ball went into a hazard (water, out of bounds, or anything marked as a hazard). During a shot: the shot ends and the ball goes back to its last lie.
    /// Without a shot (e.g. placed or dropped onto water): it just stops there.
    /// </summary>
    /// <summary>
    /// A rolling ball a little too fast for the cup catches the rim: it whips round it and leaves at an angle, away
    /// from the side of the cup it passed, slower. The closer to the capture speed, the longer it rides the rim and
    /// the bigger the turn (75° down to 30°).
    /// </summary>
    private void LipOut(CupTarget cup, Vector3 up, Vector3 lateral, Vector3 horizontal, float speed)
    {
        if (State != BallState.Rolling || speed > cup.CaptureSpeed * LipOutSpeedFactor)
            return;

        onRim = true;
        var dir = horizontal / speed;
        var side = Vector3.Cross(up, dir);
        var sign = Vector3.Dot(lateral, side) >= 0f ? 1f : -1f;
        var t = Math.Clamp((speed - cup.CaptureSpeed) / (cup.CaptureSpeed * (LipOutSpeedFactor - 1f)), 0f, 1f);
        var angle = (75f - (45f * t)) * (MathF.PI / 180f);
        var turned = (dir * MathF.Cos(angle)) + (side * (sign * MathF.Sin(angle)));
        Velocity = (turned * (speed * LipOutKeep)) + (up * Vector3.Dot(Velocity, up));
        pendingEvents.Add(new PendingEvent(BallEventKind.LipOut, Shot, 0f));
    }

    /// <summary>
    /// A gimme: the resting ball is knocked into the cup without a shot (the caller has counted the stroke).
    /// Raises <see cref="Holed"/>; <see cref="LastHoleTapIn"/> tells the handlers it wasn't a shot dropping in.
    /// </summary>
    public bool TapIn(Vector3 cupCenter, Vector3 cupNormal)
    {
        try
        {
            lock (Sync)
            {
                if (State != BallState.Resting)
                    return false;

                var up = cupNormal.LengthSquared() > 0.5f ? Vector3.Normalize(cupNormal) : Vector3.UnitY;
                Velocity = Vector3.Zero;
                Spin = Vector3.Zero;
                HasContact = false;
                Position = cupCenter - (up * 0.05f);
                State = BallState.InHole;
                LastHoleTapIn = true;
                pendingEvents.Add(new PendingEvent(BallEventKind.Holed, Shot, 0f));
            }
        }
        finally
        {
            RaisePendingEvents();
        }

        return true;
    }

    private void EnterHazard()
    {
        Velocity = Vector3.Zero;
        Spin = Vector3.Zero;

        if (Shot is { Finished: false } shot)
        {
            shot.Carry ??= HorizontalDistance(shot.Start, Position);
            shot.InHazard = true;
            shot.HazardPoint = Position;
            shot.HazardKind = ContactSurface.Kind;
            FinishShot(lost: true);
            Position = LastLie;
            State = BallState.Rolling; // re-settles at the lie next step
            HasContact = false;
            lastSlopePull = Vector3.Zero;
        }
        else
        {
            // No shot: stop here, but keep the last good lie (so later hazards don't send the ball back into this one).
            State = BallState.Resting;
            RestingInHazard = true;
        }
    }

    private void LoseBall()
    {
        // Finish first (like EnterHazard), so ShotFinished handlers see where the shot ended.
        if (Shot is { Finished: false })
            FinishShot(lost: true);

        Position = LastLie;
        Velocity = Vector3.Zero;
        Spin = Vector3.Zero;
        State = BallState.Rolling;
        HasContact = false;
        lastSlopePull = Vector3.Zero;
    }

    private void FinishShot(bool lost)
    {
        var shot = Shot!;
        shot.Finished = true;
        shot.Lost = lost;
        shot.Total = lost ? 0 : HorizontalDistance(shot.Start, Position);
        shot.Carry ??= shot.Total;
        pendingEvents.Add(new PendingEvent(BallEventKind.ShotFinished, shot, 0f));
    }

    // ------------------------------------------------------------------ events

    private enum BallEventKind
    {
        ShotFinished,
        Holed,
        FirstLanding,
        LipOut,
    }

    private readonly record struct PendingEvent(BallEventKind Kind, ShotStats? Shot, float ImpactSpeed);

    /// <summary>Raises the queued events in the order they happened. Called after the lock is released.</summary>
    private void RaisePendingEvents()
    {
        PendingEvent[] events;
        lock (Sync)
        {
            if (pendingEvents.Count == 0)
                return;

            // Copied first: a handler may call back into the ball (which queues and raises its own events).
            events = pendingEvents.ToArray();
            pendingEvents.Clear();
        }

        foreach (var e in events)
        {
            switch (e.Kind)
            {
                case BallEventKind.ShotFinished:
                    ShotFinished?.Invoke(this, e.Shot!);
                    break;
                case BallEventKind.Holed:
                    Holed?.Invoke(this);
                    break;
                case BallEventKind.FirstLanding:
                    FirstLanding?.Invoke(this, e.ImpactSpeed);
                    break;
                case BallEventKind.LipOut:
                    LippedOut?.Invoke(this);
                    break;
            }
        }
    }

    private void UpdateShot(float dt)
    {
        if (Shot is not { Finished: false } shot)
            return;
        shot.Duration += dt;
        shot.Apex = MathF.Max(shot.Apex, Position.Y - shot.Start.Y);
        shot.Total = HorizontalDistance(shot.Start, Position);
    }

    private void RecordTrail(float dt)
    {
        if (Shot is not { Finished: false })
            return;
        trailTimer += dt;
        if (trailTimer < TrailInterval || trail.Count >= MaxTrailPoints)
            return;
        trailTimer = 0;
        trail.Add(Position);
    }

    private void SetContact(in SurfaceHit hit)
    {
        HasContact = true;
        ContactNormal = hit.Normal;
        ContactCollider = hit.ColliderType;
        ContactMaterial = hit.Material;
    }

    public static float SlopeDegrees(Vector3 normal) => SurfaceHit.SlopeOf(normal);

    /// <summary>
    /// Keeps surface values in the range the physics expects, whatever was typed into the settings (Ctrl+click on a
    /// slider) or the config file: negative resistance/friction would speed the ball up, restitution ≥ 1 would make
    /// every bounce gain energy. Values inside the UI ranges pass through unchanged.
    /// </summary>
    private static SurfaceResponse Sanitize(SurfaceResponse r) => r with
    {
        Restitution = Math.Clamp(r.Restitution, 0f, 0.95f),
        BounceFriction = MathF.Max(r.BounceFriction, 0f),
        RollingResistance = MathF.Max(r.RollingResistance, 0f),
    };

    private static bool IsRollable(Vector3 normal, BallPhysicsSettings s) =>
        SlopeDegrees(normal) <= s.MaxRollSlopeDegrees;

    private static float HorizontalDistance(Vector3 a, Vector3 b)
    {
        var dx = b.X - a.X;
        var dz = b.Z - a.Z;
        return MathF.Sqrt((dx * dx) + (dz * dz));
    }
}

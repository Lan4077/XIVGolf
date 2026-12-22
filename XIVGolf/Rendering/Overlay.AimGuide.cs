using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using XIVGolf.Physics;
using XIVGolf.Windows;
using static XIVGolf.Windows.Palette;

namespace XIVGolf.Rendering;

/// <summary>
/// The aim guide around a resting ball: a ring round the ball with a red notch towards the pin, and a launch arrow
/// leaving the ball centre along the real launch vector (aim bearing tilted up by the loft, with a small gravity sag).
/// Each property of the arrow shows one thing: direction and tilt = aim and loft; fill colour = power (the shot
/// window's power gradient filling it from the ball like a charging bar); sideways bend = spin (only while the spin
/// sweeps); length = fixed. At a putt it lies on the terrain; lofted, a soft shadow band on the ground under it shows
/// its height. Walking up to the ball the ring is the (dashed) address circle with a footsteps glyph; inside it
/// shrinks to the aim ring and the arrow appears. Without a camera position no stretch is dimmed as hidden.
/// </summary>
public sealed partial class Overlay
{
    /// <summary>Radius of the aim ring round the ball, yalms.</summary>
    private const float AimRingRadius = 0.6f;

    private const int AimRingSegments = 48;

    /// <summary>World length of the launch arrow at every loft and power, yalms (shortened when it would stand too tall on screen).</summary>
    private const float ArrowLength = 4.5f;

    /// <summary>The arrow never rises more than this fraction of the screen's height (from the third-person camera a
    /// steep 4.5 y arrow stood up like a stick, over the pin and checkpoint labels); the loft stays exact.</summary>
    private const float ArrowMaxScreenRise = 0.18f;

    /// <summary>Shortest the arrow gets when its height is capped, yalms.</summary>
    private const float ArrowMinLength = 1.5f;

    /// <summary>The arrow's world length this frame (eased towards the capped length).</summary>
    private float arrowLength = ArrowLength;

    private float arcLengthKey = ArrowLength;

    /// <summary>The tip sags below the straight launch line by this fraction of the height it gains.</summary>
    private const float ArrowSag = 0.1f;

    /// <summary>World width of the arrow at the ball and at its tip, yalms (clamped on screen, see the Px constants).</summary>
    private const float ArrowBaseWidth = 0.045f;

    private const float ArrowTipWidth = 0.017f;

    // Screen-width clamps of the arrow at the ball and at the tip, pixels (× global scale).
    private const float ArrowBaseMinPx = 5f;
    private const float ArrowBaseMaxPx = 11f;
    private const float ArrowTipMinPx = 2f;
    private const float ArrowTipMaxPx = 4.5f;

    /// <summary>Opacity of the unfilled (idle cream) part of the arrow.</summary>
    private const float ArrowIdleAlpha = 0.45f;

    /// <summary>How long the power fill flashes when the power locks, seconds.</summary>
    private const float LockFlashSeconds = 0.3f;

    /// <summary>Ground heights under the arrow are sampled at this many stations over its horizontal span.</summary>
    private const int ArcStations = 8;

    /// <summary>Segments of the drawn arrow (and of its ground shadow).</summary>
    private const int ArcSegments = 16;

    /// <summary>Steepest launch drawn (the shot window's loft slider ends here too).</summary>
    private const float ArrowMaxLoft = 80f;

    /// <summary>Sideways bend of the arrow's tip at ±100% spin while the spin sweeps, yalms.</summary>
    private const float ArrowBendMax = 0.5f;

    /// <summary>Height of a ground-hugging arrow and of the shadow band above the cached ground, yalms.</summary>
    private const float ArcLift = 0.04f;

    /// <summary>Ground samples round the address circle (walk-up ring).</summary>
    private const int AddressSamples = 16;

    /// <summary>Animated ring radius (address circle ↔ aim ring); negative until first drawn.</summary>
    private float aimRingRadius = -1f;

    private Vector3 aimBall = new(float.NaN);

    /// <summary>0..1 fade of the arrow and notch (in while the ball can be hit).</summary>
    private float aimFade;

    /// <summary>0..1 fade of the "on line" gold.</summary>
    private float onLineFade;

    /// <summary>Where the idle highlight flowing along the arrow is, 0..1.</summary>
    private float arcFlow;

    /// <summary>0..1 strength of the flowing highlight (only while idle: no power or spin sweep, no locked power).</summary>
    private float arcFlowOn;

    /// <summary>Eased live spin (-1 draw .. +1 fade) bending the arrow while the spin sweeps, 0 otherwise.</summary>
    private float arcCurve;

    /// <summary>0..1 of the arrow's length filled with the power gradient (the sweeping or locked power).</summary>
    private float arrowFill;

    /// <summary>1 → 0 over <see cref="LockFlashSeconds"/> after the power locks.</summary>
    private float lockFlash;

    private bool powerWasLocked;

    /// <summary>The arrow (at its drawn height) and its shadow on the ground, rebuilt every frame the arrow shows.</summary>
    private readonly Vector3[] arcPts = new Vector3[ArcSegments + 1];

    private readonly Vector3[] arcShadowPts = new Vector3[ArcSegments + 1];

    /// <summary>Horizontal, to the right of the aim: the fallback "across" direction for on-screen widths.</summary>
    private Vector3 arcSide = Vector3.UnitX;

    /// <summary>Displayed loft, degrees, eased towards the configured one (a preset change swings the arrow up/down).</summary>
    private float aimLoft = float.NaN;

    // Per frame, from aimLoft: tan of the launch angle, the tip's sag below the launch line, how far the arrow may leave
    // the ground (0 at a flat putt, so it lies on the terrain), its horizontal span and its launch height (ball centre).
    private float arcTan;
    private float arcSag;
    private float arcRaise;
    private float arcSpan = ArrowLength;
    private float arcBaseY;

    // Ground heights under the arrow, cached for the ball position, the aim bearing (to 0.75°) and the loft (to 0.5°).
    // The stations spread over the horizontal span of the cached loft.
    private readonly float[] arcGroundY = new float[ArcStations];
    private readonly bool[] arcFresh = new bool[ArcStations];
    private Vector3 arcKey = new(float.NaN);
    private float arcBearingKey;
    private float arcLoftKey = float.NaN;
    private float arcStationGap = ArrowLength / (ArcStations - 1);

    // Occlusion per arc station: last line-of-sight result and a smoothed 0 (seen) .. 1 (hidden).
    private readonly bool[] arcHidden = new bool[ArcStations];
    private readonly float[] arcDim = new float[ArcStations];
    private int arcSightNext;

    // Address circle ground heights, cached for the ball position and radius.
    private readonly float[] addressY = new float[AddressSamples];
    private readonly bool[] addressFresh = new bool[AddressSamples];
    private Vector3 addressKey = new(float.NaN);
    private float addressKeyRadius = float.NaN;

    /// <summary>"12°" beside the pin notch, rebuilt only when the rounded angle changes.</summary>
    private string notchLabel = string.Empty;

    private int notchLabelKey = int.MinValue;

    /// <param name="camera">Null when unknown (see <see cref="DrawFrame"/>).</param>
    /// <summary>The aim was on line last frame, and when it last went off line (for the on-line tick).</summary>
    private bool aimWasOnLine;
    private float aimOffLineAt = float.MinValue;

    /// <summary>Off line for less than this and back on: no second tick (s).</summary>
    private const float OnLineTickRearm = 0.6f;

    private void DrawAimGuide(ImDrawListPtr dl, Vector3 ballPos, Vector3 normal, Vector3? camera)
    {
        // Aim comes from where the player stands (character → ball).
        var address = plugin.Address();
        var bearing = address.BallReady ? address.Bearing : Config.AimBearing;
        var dt = Math.Clamp(ImGui.GetIO().DeltaTime, 0f, 0.1f);
        // Reduced effects: time stands still for the decorative motion (pulses, the footsteps' bob, the flowing dash).
        var calm = Config.ReducedEffects;
        var time = calm ? 0f : (float)(ImGui.GetTime() % 3600.0);

        if (!(normal.Y > 0.2f))
            normal = Vector3.UnitY;
        normal = Vector3.Normalize(normal);
        var ground = ballPos - (normal * Config.Physics.Radius);

        // One ring, two states: the address circle while walking up, the aim ring once close enough.
        var addressR = MathF.Max(Config.Shot.AddressDistance, AimRingRadius + 0.25f);
        var inside = address.BallReady && address.Distance <= Config.Shot.AddressDistance;
        var target = inside ? AimRingRadius : addressR;
        if (aimRingRadius < 0f || Moved(aimBall, ballPos, 0.05f))
        {
            aimRingRadius = target; // a new lie: no animation from the old one
            aimFade = 0f;
        }

        aimBall = ballPos;
        aimRingRadius = calm ? target : aimRingRadius + ((target - aimRingRadius) * (1f - MathF.Exp(-dt * 10f)));
        var walk = Math.Clamp((aimRingRadius - AimRingRadius) / (addressR - AimRingRadius), 0f, 1f);

        aimFade = Approach(aimFade, address.CanHit ? 1f : 0f, dt * 6f);
        var strength = aimFade * (1f - walk);

        // Relation to the pin of the hole in play.
        var hasPin = false;
        var pinBearing = 0f;
        var rel = 0f;
        if (plugin.Course.LiveHole?.Cup is { } cup && new Vector2(cup.X - ballPos.X, cup.Z - ballPos.Z).LengthSquared() > 0.09f)
        {
            hasPin = true;
            pinBearing = Ball.BearingOf(cup - ballPos);
            rel = Ui.Wrap180(bearing - pinBearing);
        }

        // No "on line" aid (no angle, no glow, no tick): lining up with the pin is the player's job, by eye.
        var glow = 0f;

        // Power state from the shot window: the fill follows the sweeping marker, stays at a locked power (with a short
        // flash as it locks) and drains away when the shot is reset or cancelled.
        var shotWindow = plugin.ShotWindow;
        var powerSweep = shotWindow.PowerSweepActive;
        var powerLocked = shotWindow.PowerLocked;
        if (powerLocked && !powerWasLocked)
            lockFlash = 1f;
        powerWasLocked = powerLocked;
        lockFlash = MathF.Max(0f, lockFlash - (dt / LockFlashSeconds));
        // The fill mirrors the pad (0..100% of the club in hand), so the putter's full pad also fills the arrow.
        arrowFill = powerSweep || powerLocked
            ? Math.Clamp(shotWindow.LivePower / MathF.Max(shotWindow.PowerScale, 0.01f), 0f, 1f)
            : Approach(arrowFill, 0f, dt * 4f);

        if (walk > 0.001f)
            RefreshAddressHeights(ballPos, ground.Y, addressR);

        var arcOn = strength > 0.01f && Config.Shot.ShowArrow;
        if (arcOn)
        {
            var flat = Ball.LaunchDirection(bearing, 0);

            // Launch elevation = the loft the shot will use (Ball.LaunchDirection(bearing, loft)), eased.
            var loftTarget = Math.Clamp(Config.AimLoft, 0f, 89f);
            aimLoft = float.IsNaN(aimLoft) ? loftTarget : aimLoft + ((loftTarget - aimLoft) * (1f - MathF.Exp(-dt * 12f)));
            var loftRad = MathF.Min(aimLoft, ArrowMaxLoft) * (MathF.PI / 180f);
            arrowLength += (CappedArrowLength(ballPos, bearing) - arrowLength) * (1f - MathF.Exp(-dt * 8f));
            arcTan = MathF.Tan(loftRad);
            arcSpan = arrowLength * MathF.Cos(loftRad);
            arcSag = ArrowSag * arrowLength * MathF.Sin(loftRad);
            arcRaise = SmoothStep(1.5f, 2.5f, aimLoft); // below ~2° (a putt) the arrow lies on the ground

            // The launch starts at the ball centre.
            arcBaseY = ballPos.Y;

            RefreshArcHeights(ballPos, ground.Y, bearing, loftTarget, flat);
            RefreshArcSight(camera, ballPos, flat, dt);

            // Live curve preview, only while the spin sweeps (+ = fade, curves right; - = draw, curves left).
            var curveTarget = shotWindow.SpinSweepActive ? Math.Clamp(shotWindow.LiveSpin, -1f, 1f) : 0f;
            arcCurve += (curveTarget - arcCurve) * (1f - MathF.Exp(-dt * 14f));

            // The flowing highlight runs about once a second, only while nothing is being charged or swept.
            var idle = !powerSweep && !powerLocked && !shotWindow.SpinSweepActive;
            arcFlowOn = Approach(arcFlowOn, idle && !calm ? 1f : 0f, dt * 6f);
            arcFlow = (arcFlow + dt) % 1f;

            BuildArc(ballPos, flat);
            DrawArrowShadow(dl, camera, strength);
        }
        else
        {
            arcCurve = 0f;
        }

        DrawAimRing(dl, ground, normal, aimRingRadius, walk, time, glow);

        if (arcOn)
        {
            DrawAimArrow(dl, camera, strength, glow);

            // The pad's marks on the arrow (25 / 50 / 75% and the pin power): the fill crosses them in step with the pad.
            var marks = shotWindow.CarryMarks() != null;
            var pinPower = shotWindow.PinPadPower();
            if (marks || pinPower != null)
                DrawArrowNotches(dl, camera, strength, pinPower, marks);
        }

        // Arcade aid: where the power would land (flat, no wind), until the hit. With the spin set before the shot
        // there's no locked step (letting go hits), so the ring follows the power while it's held.
        var ringPower = powerLocked || (powerSweep && shotWindow.Input.Picking);
        if (Config.Shot.CarryRing && ringPower && strength > 0.01f)
            DrawCarryRing(dl, ballPos, bearing, strength);


        if (address.BallReady && !inside && walk > 0.5f)
            DrawFootsteps(dl, ground, normal, aimRingRadius, walk, bearing, time, SmoothStep(0.5f, 1f, walk));
    }

    // ------------------------------------------------------------------ ring

    /// <summary>
    /// A point of the ring at compass angle <paramref name="angle"/> (radians, 0 = north): on the ball's ground plane,
    /// blended towards the sampled address-circle heights as the ring opens up (<paramref name="walk"/> 0..1).
    /// </summary>
    private Vector3 RingPoint(Vector3 ground, Vector3 normal, float angle, float radius, float walk)
    {
        var dx = MathF.Sin(angle) * radius;
        var dz = -MathF.Cos(angle) * radius;
        var y = ground.Y - (((normal.X * dx) + (normal.Z * dz)) / normal.Y);
        if (walk > 0f)
            y += (AddressHeightAt(angle) - y) * walk;
        return new Vector3(ground.X + dx, y + 0.03f, ground.Z + dz);
    }

    private void DrawAimRing(ImDrawListPtr dl, Vector3 ground, Vector3 normal, float radius, float walk, float time, float glow)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var dashed = walk > 0.35f;
        var spin = dashed ? time * 0.3f : 0f; // the dashes march slowly round the ball

        Span<Vector3> pts = stackalloc Vector3[AimRingSegments + 1];
        for (var k = 0; k <= AimRingSegments; k++)
            pts[k] = RingPoint(ground, normal, spin + (k * MathF.Tau / AimRingSegments), radius, walk);

        var alpha = 0.95f - (0.25f * walk);
        var dark = Pack(RingDark, DarkAlpha(0.55f) * alpha);
        var ringCol = Mix(Cream, OnLineGold, glow, alpha);

        if (!dashed)
        {
            // A faint shaded disc inside the ring so it reads as lying on the ground.
            var disc = true;
            for (var k = 0; k < AimRingSegments && disc; k++)
                disc = projector.Project(pts[k], out ringPoints[k]);
            if (disc)
                dl.AddConvexPolyFilled(ref ringPoints[0], AimRingSegments, Rgba(0, 0, 0, 0.1f * (1f - walk)));

            Polyline3D(dl, pts, AimRingSegments, true, dark, 3.75f * scale);
            Polyline3D(dl, pts, AimRingSegments, true, ringCol, (1.75f + glow) * scale);
            return;
        }

        for (var k = 0; k < AimRingSegments; k += 2)
            Line3D(dl, pts[k], pts[k + 1], dark, 3.75f * scale);
        for (var k = 0; k < AimRingSegments; k += 2)
            Line3D(dl, pts[k], pts[k + 1], ringCol, 1.75f * scale);
    }

    /// <summary>Samples the ground round the address circle (only when the ball or the radius changed).</summary>
    private void RefreshAddressHeights(Vector3 ballPos, float groundY, float radius)
    {
        if (Moved(addressKey, ballPos, 0.02f) || !(MathF.Abs(addressKeyRadius - radius) <= 0.01f))
        {
            addressKey = ballPos;
            addressKeyRadius = radius;
            for (var k = 0; k < AddressSamples; k++)
            {
                addressY[k] = groundY;
                addressFresh[k] = false;
            }
        }

        for (var k = 0; k < AddressSamples; k++)
        {
            if (addressFresh[k])
                continue;

            var a = k * MathF.Tau / AddressSamples;
            var x = ballPos.X + (MathF.Sin(a) * radius);
            var z = ballPos.Z - (MathF.Cos(a) * radius);
            if (!SampleGround(x, z, groundY, groundY, out var y, 2f, 3f))
                return; // budget spent: continue next frame

            addressY[k] = y;
            addressFresh[k] = true;
        }
    }

    /// <summary>Address circle ground height at a compass angle (radians), between the two nearest samples.</summary>
    private float AddressHeightAt(float angle)
    {
        var f = angle / (MathF.Tau / AddressSamples);
        f -= AddressSamples * MathF.Floor(f / AddressSamples); // 0 .. AddressSamples
        var i = Math.Min((int)f, AddressSamples - 1);
        var j = (i + 1) % AddressSamples;
        return addressY[i] + ((addressY[j] - addressY[i]) * (f - i));
    }

    // ------------------------------------------------------------------ pin notch

    /// <summary>A small red notch on the ring pointing at the pin (gold and pulsing when on line), with the angle off it.</summary>
    private void DrawPinNotch(ImDrawListPtr dl, Vector3 ground, Vector3 normal, float radius, float walk, float pinBearing,
        float rel, float glow, float alpha, bool showAngle)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var angle = pinBearing * (MathF.PI / 180f);
        var half = 0.1f / radius;
        if (!projector.Project(RingPoint(ground, normal, angle - half, radius, walk), out var s1) ||
            !projector.Project(RingPoint(ground, normal, angle + half, radius, walk), out var s2) ||
            !projector.Project(RingPoint(ground, normal, angle, radius + 0.22f, walk), out var tip))
            return;

        // Dark outline (the triangle grown by a pixel or two), then the fill.
        var c = (s1 + s2 + tip) / 3f;
        var grow = 1.75f * scale;
        dl.AddTriangleFilled(Grow(s1, c, grow), Grow(s2, c, grow), Grow(tip, c, grow), Pack(RingDark, DarkAlpha(0.7f) * alpha));
        dl.AddTriangleFilled(s1, s2, tip, Mix(NotchRed, OnLineGold, glow, alpha));

        if (!showAngle)
            return;

        var deg = (int)MathF.Round(MathF.Abs(rel));
        if (deg != notchLabelKey || notchLabel.Length == 0)
        {
            notchLabelKey = deg;
            notchLabel = Ui.Inv($"{deg}°");
        }

        // A small pill just past the notch's tip, pushed out along the notch's direction on screen.
        var dir = tip - ((s1 + s2) * 0.5f);
        dir = dir.LengthSquared() > 0.25f ? Vector2.Normalize(dir) : new Vector2(0, -1);
        using (plugin.Fonts.Caption.Push())
        {
            var ts = ImGui.CalcTextSize(notchLabel);
            var halfBox = (ts * 0.5f) + (new Vector2(5f, 1.5f) * scale);
            var extent = (MathF.Abs(dir.X) * halfBox.X) + (MathF.Abs(dir.Y) * halfBox.Y);
            var center = tip + (dir * ((4f * scale) + extent));
            LabelLayer(dl, true);
            dl.AddRectFilled(center - halfBox, center + halfBox, Pack(MarkerDark, 0.72f * alpha), halfBox.Y);
            dl.AddText(ImGui.GetFont(), ImGui.GetFontSize(), center - (ts * 0.5f), Pack(Cream, alpha), notchLabel);
            LabelLayer(dl, false);
        }
    }

    /// <summary><paramref name="p"/> pushed <paramref name="by"/> pixels away from <paramref name="center"/>.</summary>
    private static Vector2 Grow(Vector2 p, Vector2 center, float by)
    {
        var d = p - center;
        var len = d.Length();
        return len > 1e-3f ? p + (d * (by / len)) : p;
    }

    // ------------------------------------------------------------------ walk-up glyph

    /// <summary>Footsteps on the address circle at the player's side, bobbing gently: "walk up to the ball".</summary>
    private void DrawFootsteps(ImDrawListPtr dl, Vector3 ground, Vector3 normal, float radius, float walk, float bearing, float time, float alpha)
    {
        // The player stands opposite the aim bearing (the aim runs from the character through the ball).
        var angle = (bearing + 180f) * (MathF.PI / 180f);
        if (!projector.Project(RingPoint(ground, normal, angle, radius, walk), out var s))
            return;

        var scale = ImGuiHelpers.GlobalScale;
        var bob = MathF.Sin(time * 4f) * 1.5f * scale;
        DrawFootprints(dl, s - new Vector2(0f, (14f * scale) + bob), 9f * scale, Pack(OutlineDark, DarkAlpha(0.7f) * alpha), Pack(Cream, 0.9f * alpha));
    }

    /// <summary>A filled ellipse (ImGui 1.88 has none): <paramref name="radii"/> before rotating by <paramref name="rotation"/> radians.</summary>
    private static void FillEllipse(ImDrawListPtr dl, Vector2 c, Vector2 radii, uint col, float rotation, int segments)
    {
        Span<Vector2> pts = stackalloc Vector2[segments];
        var (sin, cos) = MathF.SinCos(rotation);
        for (var i = 0; i < segments; i++)
        {
            var a = i * MathF.Tau / segments;
            var x = MathF.Cos(a) * radii.X;
            var y = MathF.Sin(a) * radii.Y;
            pts[i] = c + new Vector2((x * cos) - (y * sin), (x * sin) + (y * cos));
        }

        dl.AddConvexPolyFilled(ref pts[0], segments, col);
    }

    /// <summary>
    /// Two footprints, drawn (not a font icon) in the overlay's own cream-on-dark style: each a sole and a heel, the
    /// right one a step ahead. <paramref name="size"/> is a sole's length.
    /// </summary>
    private static void DrawFootprints(ImDrawListPtr dl, Vector2 center, float size, uint dark, uint fill)
    {
        var o = Ui.Px(1.2f);
        for (var pass = 0; pass < 2; pass++)
        {
            var col = pass == 0 ? dark : fill;
            var grow = pass == 0 ? o : 0f;
            for (var foot = 0; foot < 2; foot++)
            {
                var side = foot == 0 ? -1f : 1f;
                var c = center + new Vector2(side * size * 0.38f, foot == 0 ? size * 0.25f : -size * 0.25f);
                FillEllipse(dl, c - new Vector2(0f, size * 0.18f), new Vector2((size * 0.26f) + grow, (size * 0.36f) + grow), col, side * 0.12f, 14);
                FillEllipse(dl, c + new Vector2(side * size * 0.02f, size * 0.34f), new Vector2((size * 0.18f) + grow, (size * 0.17f) + grow), col, 0f, 12);
            }
        }
    }

    // ------------------------------------------------------------------ launch arrow

    private static float ArrowLerp(float a, float b, float t) => a + ((b - a) * t);

    /// <summary>
    /// Samples the ground at the arrow's stations (station 0 is the ball's own ground, no raycast). Heights are kept for
    /// the ball position; when only the aim turns (by more than 0.75°) or the loft changes (by more than 0.5°) the old
    /// heights stay until re-sampled, so the arrow never pops flat.
    /// </summary>
    private void RefreshArcHeights(Vector3 ballPos, float groundY, float bearing, float loft, Vector3 flat)
    {
        var moved = Moved(arcKey, ballPos, 0.02f);
        if (moved)
        {
            arcKey = ballPos;
            for (var i = 0; i < ArcStations; i++)
            {
                arcGroundY[i] = groundY;
                arcFresh[i] = false;
                arcHidden[i] = false;
                arcDim[i] = 0f;
            }
        }

        if (moved || !(MathF.Abs(Ui.Wrap180(bearing - arcBearingKey)) <= 0.75f) || !(MathF.Abs(loft - arcLoftKey) <= 0.5f) ||
            !(MathF.Abs(arrowLength - arcLengthKey) <= 0.15f))
        {
            // Stations over the arrow's horizontal span at this loft and length (steeper = shorter span).
            arcBearingKey = bearing;
            arcLoftKey = loft;
            arcLengthKey = arrowLength;
            var span = arrowLength * MathF.Cos(MathF.Min(loft, ArrowMaxLoft) * (MathF.PI / 180f));
            arcStationGap = MathF.Max(span / (ArcStations - 1), 0.01f);
            for (var i = 0; i < ArcStations; i++)
                arcFresh[i] = false;
        }

        for (var i = 0; i < ArcStations; i++)
        {
            if (arcFresh[i])
                continue;

            if (i == 0)
            {
                arcGroundY[0] = groundY;
                arcFresh[0] = true;
                continue;
            }

            // Each station searches around the previous one's height, so the arrow follows slopes and steps.
            var refY = arcGroundY[i - 1];
            var d = i * arcStationGap;
            if (!SampleGround(ballPos.X + (flat.X * d), ballPos.Z + (flat.Z * d), refY, refY, out var y, 2f, 3f))
                return; // budget spent: continue next frame

            arcGroundY[i] = y;
            arcFresh[i] = true;
        }
    }

    /// <summary>Round-robin line-of-sight checks of the arrow stations (a couple per frame), smoothed. None without a camera.</summary>
    private void RefreshArcSight(Vector3? camera, Vector3 ballPos, Vector3 flat, float dt)
    {
        if (!Config.DimOccludedBall || camera is not { } eye)
        {
            for (var i = 0; i < ArcStations; i++)
                arcDim[i] = 0f;
            return;
        }

        for (var n = 0; n < ArcStations; n++)
        {
            var i = arcSightNext % ArcStations;
            var x = MathF.Min(i * arcStationGap, arcSpan);
            var at = new Vector3(ballPos.X + (flat.X * x), ArcHeight(x) + 0.1f, ballPos.Z + (flat.Z * x));
            if (!TrySight(eye, at, out var visible))
                break;

            arcHidden[i] = !visible;
            arcSightNext = (i + 1) % ArcStations;
        }

        var k = 1f - MathF.Exp(-dt * 8f);
        for (var i = 0; i < ArcStations; i++)
            arcDim[i] += ((arcHidden[i] ? 1f : 0f) - arcDim[i]) * k;
    }

    /// <summary>
    /// The arrow's world length: <see cref="ArrowLength"/>, or shorter when the full arrow would rise more than
    /// <see cref="ArrowMaxScreenRise"/> of the screen's height (projected straight, without the sag). The loft is
    /// never changed, only the length.
    /// </summary>
    private float CappedArrowLength(Vector3 ballPos, float bearing)
    {
        var dir = Ball.LaunchDirection(bearing, MathF.Min(aimLoft, ArrowMaxLoft));
        if (!projector.Project(ballPos, out var from) || !projector.Project(ballPos + (dir * ArrowLength), out var to))
            return ArrowLength;
        var rise = from.Y - to.Y;
        var cap = ArrowMaxScreenRise * projector.ViewportSize.Y;
        if (!(rise > cap))
            return ArrowLength;
        return Math.Clamp(ArrowLength * cap / rise, ArrowMinLength, ArrowLength);
    }

    /// <summary>Arc station value <paramref name="x"/> from the ball (horizontally), linearly interpolated.</summary>
    private float ArcStationLerp(float[] values, float x)
    {
        var f = Math.Clamp(x / arcStationGap, 0f, ArcStations - 1f);
        var i = Math.Min((int)f, ArcStations - 2);
        return values[i] + ((values[i + 1] - values[i]) * (f - i));
    }

    /// <summary>
    /// Height of the arrow <paramref name="x"/> from the ball (horizontally, 0..<see cref="arcSpan"/>): the straight
    /// launch line from the ball centre with a small sag growing to <see cref="arcSag"/> at the tip, never below the
    /// cached terrain, and blended fully onto the terrain for a putt.
    /// </summary>
    private float ArcHeight(float x)
    {
        var groundY = ArcStationLerp(arcGroundY, x) + ArcLift;
        var u = arcSpan > 1e-3f ? Math.Clamp(x / arcSpan, 0f, 1f) : 0f;
        var launchY = arcBaseY + (x * arcTan) - (arcSag * u * u);
        return groundY + (MathF.Max(0f, launchY - groundY) * arcRaise);
    }

    /// <summary>
    /// Fills <see cref="arcPts"/> and <see cref="arcShadowPts"/>: evenly spaced along the aim over the arrow's
    /// horizontal span, bent sideways by the live spin (growing with distance², + = right), the arrow at its height
    /// and the shadow on the cached ground below it.
    /// </summary>
    private void BuildArc(Vector3 ballPos, Vector3 flat)
    {
        var right = Vector3.Cross(flat, Vector3.UnitY); // to the right when facing the aim; + spin (fade) curves this way
        arcSide = right;
        var bend = arcCurve * ArrowBendMax;
        for (var i = 0; i <= ArcSegments; i++)
        {
            var u = i / (float)ArcSegments;
            var x = arcSpan * u;
            var side = bend * u * u;
            var px = ballPos.X + (flat.X * x) + (right.X * side);
            var pz = ballPos.Z + (flat.Z * x) + (right.Z * side);
            arcPts[i] = new Vector3(px, ArcHeight(x), pz);
            arcShadowPts[i] = new Vector3(px, ArcStationLerp(arcGroundY, x) + ArcLift, pz);
        }
    }

    /// <summary>A projected point close enough to the viewport to draw to (not flung far off by a point near the camera).</summary>
    private bool NearViewport(Vector2 p)
    {
        var size = projector.ViewportSize;
        var min = projector.ViewportPos - size;
        var max = projector.ViewportPos + (size * 2f);
        return p.X >= min.X && p.Y >= min.Y && p.X <= max.X && p.Y <= max.Y;
    }

    /// <summary>Projects arrow points; a point behind the camera (or flung far off screen) is marked not ok.</summary>
    private void ProjectArc(Vector3[] pts, Span<Vector2> screen, Span<bool> ok)
    {
        for (var i = 0; i <= ArcSegments; i++)
            ok[i] = projector.Project(pts[i], out screen[i]) && NearViewport(screen[i]);
    }

    /// <summary>Segment i → i + 1 can be drawn: both ends in front of the camera and not absurdly long on screen.</summary>
    private bool ArcSegmentOk(ReadOnlySpan<Vector2> s, ReadOnlySpan<bool> ok, int i)
    {
        if (!ok[i] || !ok[i + 1])
            return false;
        var limit = MathF.Max(projector.ViewportSize.X, projector.ViewportSize.Y);
        return Vector2.DistanceSquared(s[i], s[i + 1]) <= limit * limit;
    }

    /// <summary>Across the strip at point i on screen: perpendicular to the mean direction of its drawable neighbouring segments.</summary>
    private Vector2 ArcAcross(ReadOnlySpan<Vector2> s, ReadOnlySpan<bool> ok, int i)
    {
        var t = Vector2.Zero;
        if (i < ArcSegments && ArcSegmentOk(s, ok, i))
            t += UnitOrZero(s[i + 1] - s[i]);
        if (i > 0 && ArcSegmentOk(s, ok, i - 1))
            t += UnitOrZero(s[i] - s[i - 1]);
        t = UnitOrZero(t);
        return new Vector2(-t.Y, t.X);
    }

    /// <summary>
    /// On-screen width (pixels) of a world width <paramref name="worldWidth"/> at <paramref name="world"/> (projected at
    /// <paramref name="screen"/>), measured across the view so it never foreshortens, clamped to [min, max].
    /// </summary>
    private float ArrowPx(Vector3 world, Vector2 screen, Vector3? camera, float worldWidth, float minPx, float maxPx)
    {
        var side = camera is { } eye ? Vector3.Cross(world - eye, Vector3.UnitY) : Vector3.Zero;
        var len = side.Length();
        side = len > 1e-3f ? side / len : arcSide; // looking straight down (or no camera): across the aim
        var px = projector.Project(world + (side * worldWidth), out var o) ? Vector2.Distance(o, screen) : minPx;
        return float.IsFinite(px) ? Math.Clamp(px, minPx, maxPx) : minPx;
    }

    /// <summary>Full on-screen width of the arrow at fraction <paramref name="u"/> of its length (tapered, clamped).</summary>
    private float ArrowWidthPx(Vector3 world, Vector2 screen, Vector3? camera, float u, float scale) =>
        ArrowPx(world, screen, camera, ArrowLerp(ArrowBaseWidth, ArrowTipWidth, u),
            ArrowLerp(ArrowBaseMinPx, ArrowTipMinPx, u) * scale, ArrowLerp(ArrowBaseMaxPx, ArrowTipMaxPx, u) * scale);

    /// <summary>One piece of a tapered strip: from <paramref name="a"/> to <paramref name="b"/>, half-widths along the given normals.</summary>
    private static void ArcQuad(ImDrawListPtr dl, Vector2 a, Vector2 b, Vector2 na, Vector2 nb, float ha, float hb, uint col) =>
        dl.AddQuadFilled(a + (na * ha), b + (nb * hb), b - (nb * hb), a - (na * ha), col);

    /// <summary>
    /// A soft shadow band on the ground under a lofted arrow (none below ~2°): a dark strip about 1.5× the arrow's
    /// width, no outline, built from three nested low-alpha strips so its edges are soft; it fades towards the tip and
    /// as the arrow rises above it.
    /// </summary>
    private void DrawArrowShadow(ImDrawListPtr dl, Vector3? camera, float strength)
    {
        var show = strength * SmoothStep(1.5f, 3f, aimLoft);
        if (show < 0.02f)
            return;

        const int n = ArcSegments;
        var scale = ImGuiHelpers.GlobalScale;
        Span<Vector2> s = stackalloc Vector2[n + 1];
        Span<bool> ok = stackalloc bool[n + 1];
        Span<Vector2> across = stackalloc Vector2[n + 1];
        Span<float> half = stackalloc float[n + 1];
        Span<float> fade = stackalloc float[n + 1];
        ProjectArc(arcShadowPts, s, ok);

        for (var i = 0; i <= n; i++)
        {
            var u = i / (float)n;
            half[i] = ok[i] ? 0.75f * ArrowWidthPx(arcShadowPts[i], s[i], camera, u, scale) : 0f; // 1.5× width / 2
            var height = arcPts[i].Y - arcShadowPts[i].Y;
            var dim = ArcStationLerp(arcDim, arcSpan * u);
            fade[i] = show * (1f - (0.6f * u)) * (1f - (0.7f * SmoothStep(0.2f, 3f, height))) * (1f - (0.65f * dim));
            across[i] = ArcAcross(s, ok, i);
        }

        // Three nested strips (full, ~70% and ~45% of the band's width): the centre builds up to about a quarter alpha.
        for (var pass = 0; pass < 3; pass++)
        {
            var w = pass == 0 ? 1f : pass == 1 ? 0.7f : 0.45f;
            for (var i = 0; i < n; i++)
            {
                if (!ArcSegmentOk(s, ok, i))
                    continue;
                var a = (fade[i] + fade[i + 1]) * 0.5f;
                ArcQuad(dl, s[i], s[i + 1], across[i], across[i + 1], half[i] * w, half[i + 1] * w, Pack(PlateDark, DarkAlpha(0.1f) * a));
            }
        }
    }

    /// <summary>
    /// Colour of the arrow's fill at fraction <paramref name="u"/> of its length: the power gradient where the power
    /// fill reaches (brightened by the lock flash), idle cream beyond it.
    /// </summary>
    private uint ArrowFillColor(float u, bool powered, float alpha)
    {
        if (!powered)
            return Pack(Cream, ArrowIdleAlpha * alpha);

        return Mix(ShotWindow.PowerRgb(u), FlashWhite, 0.6f * lockFlash, 0.95f * alpha);
    }

    /// <summary>
    /// Small notches across the arrow at the pad's 25 / 50 / 75% (cream on a dark outline) and a gold one at the power
    /// that reaches the pin, so the arrow and the pad read as one meter. A notch on a hidden or off-screen stretch is
    /// skipped.
    /// </summary>
    private void DrawArrowNotches(ImDrawListPtr dl, Vector3? camera, float strength, float? pinPower, bool marks)
    {
        const int n = ArcSegments;
        var scale = ImGuiHelpers.GlobalScale;
        Span<Vector2> s = stackalloc Vector2[n + 1];
        Span<bool> ok = stackalloc bool[n + 1];
        ProjectArc(arcPts, s, ok);

        // The notches to draw: 25 / 50 / 75% (unless the pin notch is right there) and the pin power.
        Span<float> at = stackalloc float[4];
        var count = 0;
        for (var k = 1; k < 4 && marks; k++)
        {
            if (!(pinPower is { } near && MathF.Abs(near - (k / 4f)) < 0.04f))
                at[count++] = k / 4f;
        }

        var pinIndex = -1;
        if (pinPower is { } pin)
        {
            pinIndex = count;
            at[count++] = pin;
        }

        for (var j = 0; j < count; j++)
        {
            var u = at[j];
            var isPin = j == pinIndex;
            var i = Math.Clamp((int)(u * n), 0, n - 1);
            if (!ArcSegmentOk(s, ok, i))
                continue;
            var t = (u * n) - i;
            var m = Vector2.Lerp(s[i], s[i + 1], t);
            var across = UnitOrZero(Vector2.Lerp(ArcAcross(s, ok, i), ArcAcross(s, ok, i + 1), t));
            if (across == Vector2.Zero)
                continue;
            var world = Vector3.Lerp(arcPts[i], arcPts[i + 1], t);
            var half = (0.5f * ArrowWidthPx(world, m, camera, u, scale)) + (3f * scale);
            var alpha = strength * (1f - (0.65f * ArcStationLerp(arcDim, arcSpan * u)));
            var width = isPin ? 2.2f : 1.3f;
            dl.AddLine(m - (across * (half + scale)), m + (across * (half + scale)), Pack(OutlineDark, DarkAlpha(0.75f) * alpha), (width + 2f) * scale);
            dl.AddLine(m - (across * half), m + (across * half), Pack(isPin ? OnLineGold : Cream, 0.95f * alpha), width * scale);
        }
    }

    /// <summary>Radius of the carry ring: this share of the carry (so it stays visible far away), within 0.9..4 y.</summary>
    private const float CarryRingShare = 0.05f;

    private const int CarryRingDashes = 24;

    private Vector3 carryRingKey = new(float.NaN);
    private float carryRingY;

    /// <summary>
    /// The carry ring (Arcade preset): a soft dashed ring on the ground at the locked power's carry along the aim, flat
    /// and without wind, so it plans the shot but never predicts the result. None for a putt (it would be the roll).
    /// </summary>
    private void DrawCarryRing(ImDrawListPtr dl, Vector3 ballPos, float bearing, float strength)
    {
        var shotWindow = plugin.ShotWindow;
        if (shotWindow.CarryDistances() is not { Putt: false } table)
            return;
        var carryYalms = table.DistanceAt(shotWindow.LivePower / MathF.Max(shotWindow.PowerScale, 0.01f));
        if (carryYalms < 1f)
            return;

        var flat = Ball.LaunchDirection(bearing, 0f);
        var center = ballPos + (flat * carryYalms);

        // The ground there, sampled once per spot (flat fallback: the ball's own ground).
        if (Moved(carryRingKey, center, 0.05f))
        {
            carryRingKey = center;
            carryRingY = ballPos.Y - Config.Physics.Radius;
            if (SampleGround(center.X, center.Z, carryRingY, carryRingY, out var y, 6f, 12f))
                carryRingY = y;
        }

        center.Y = carryRingY + ArcLift;
        var radius = Math.Clamp(carryYalms * CarryRingShare, 0.9f, 4f);
        var scale = ImGuiHelpers.GlobalScale;
        var t = Config.ReducedEffects ? 0f : (float)(ImGui.GetTime() % 3600.0);
        for (var k = 0; k < CarryRingDashes; k++)
        {
            // Dashes drift slowly round the ring.
            var a0 = ((k + (t * 0.25f)) / CarryRingDashes) * MathF.Tau;
            var a1 = a0 + (MathF.Tau / CarryRingDashes * 0.55f);
            var p0 = center + new Vector3(MathF.Cos(a0) * radius, 0f, MathF.Sin(a0) * radius);
            var p1 = center + new Vector3(MathF.Cos(a1) * radius, 0f, MathF.Sin(a1) * radius);
            Line3D(dl, p0, p1, Pack(OutlineDark, DarkAlpha(0.5f) * strength), 3.5f * scale);
            Line3D(dl, p0, p1, Pack(Cream, 0.85f * strength), 1.6f * scale);
        }
    }

    /// <summary>
    /// The launch arrow: a tapered strip (≈8 px at the ball to ≈3 px near the tip, from a world width clamped on
    /// screen) over a ~2 px wider dark strip, built from one quad per segment; filled from the ball with the power
    /// gradient up to the sweeping/locked power and idle cream beyond; fading a little over its last fifth; a filled
    /// arrowhead at the tip (pulsing gold when on line); a highlight dash flowing out along it only while idle.
    /// Segments with an end behind the camera or far off screen are skipped, never stretched. Hidden stretches are
    /// dimmed.
    /// </summary>
    private void DrawAimArrow(ImDrawListPtr dl, Vector3? camera, float strength, float glow)
    {
        const int n = ArcSegments;
        var scale = ImGuiHelpers.GlobalScale;
        Span<Vector2> s = stackalloc Vector2[n + 1];
        Span<bool> ok = stackalloc bool[n + 1];
        Span<Vector2> across = stackalloc Vector2[n + 1];
        Span<float> half = stackalloc float[n + 1];
        Span<float> fade = stackalloc float[n + 1];
        ProjectArc(arcPts, s, ok);

        for (var i = 0; i <= n; i++)
        {
            var u = i / (float)n;
            half[i] = ok[i] ? 0.5f * ArrowWidthPx(arcPts[i], s[i], camera, u, scale) : 0f;
            fade[i] = strength * (1f - (0.35f * SmoothStep(0.8f, 1f, u))) * (1f - (0.65f * ArcStationLerp(arcDim, arcSpan * u)));
            across[i] = ArcAcross(s, ok, i);
        }

        // Dark strip underneath, ~2 px wider on each side.
        var outline = 2f * scale;
        for (var i = 0; i < n; i++)
        {
            if (!ArcSegmentOk(s, ok, i))
                continue;
            var a = (fade[i] + fade[i + 1]) * 0.5f;
            ArcQuad(dl, s[i], s[i + 1], across[i], across[i + 1], half[i] + outline, half[i + 1] + outline, Pack(OutlineDark, DarkAlpha(0.6f) * a));
        }

        // The fill: power gradient from the ball up to arrowFill, idle cream beyond (the segment holding the fill's edge
        // is split there, so the edge moves smoothly with the marker).
        var fill = arrowFill;
        for (var i = 0; i < n; i++)
        {
            if (!ArcSegmentOk(s, ok, i))
                continue;

            var u0 = i / (float)n;
            var u1 = (i + 1) / (float)n;
            var a = (fade[i] + fade[i + 1]) * 0.5f;
            if (!(fill > u0) || fill >= u1)
            {
                var powered = fill >= u1;
                ArcQuad(dl, s[i], s[i + 1], across[i], across[i + 1], half[i], half[i + 1], ArrowFillColor((u0 + u1) * 0.5f, powered, a));
                continue;
            }

            var t = (fill - u0) / (u1 - u0);
            var m = Vector2.Lerp(s[i], s[i + 1], t);
            var nm = UnitOrZero(Vector2.Lerp(across[i], across[i + 1], t));
            var hm = ArrowLerp(half[i], half[i + 1], t);
            ArcQuad(dl, s[i], m, across[i], nm, half[i], hm, ArrowFillColor((u0 + fill) * 0.5f, true, a));
            ArcQuad(dl, m, s[i + 1], nm, across[i + 1], hm, half[i + 1], ArrowFillColor((fill + u1) * 0.5f, false, a));
        }

        // The idle highlight: a short brighter dash flowing outwards, fading in at the ball and out at the tip.
        const float dash = 0.09f;
        var flowFade = arcFlowOn * SmoothStep(0f, 0.12f, arcFlow) * (1f - SmoothStep(0.82f, 1f, arcFlow));
        if (flowFade > 0.01f)
        {
            for (var i = 0; i < n; i++)
            {
                var h = 1f - (MathF.Abs(((i + 0.5f) / n) - arcFlow) / dash);
                if (h <= 0f || !ArcSegmentOk(s, ok, i))
                    continue;
                var a = (fade[i] + fade[i + 1]) * 0.5f * h * flowFade;
                ArcQuad(dl, s[i], s[i + 1], across[i], across[i + 1], half[i] * 0.6f, half[i + 1] * 0.6f, Rgba(255, 255, 250, 0.6f * a));
            }
        }

        // The arrowhead at the tip, along the last segment on screen, in the fill's colour there.
        if (!ArcSegmentOk(s, ok, n - 1))
            return;

        var dir = s[n] - s[n - 1];
        if (!(dir.LengthSquared() > 0.25f))
            return; // looking straight along the arrow: no direction to show

        dir = Vector2.Normalize(dir);
        var perp = new Vector2(-dir.Y, dir.X);
        var headAlpha = strength * (1f - (0.65f * ArcStationLerp(arcDim, arcSpan)));
        var pulse = 1f + (0.12f * glow);
        var len = ((8f * scale) + (2.5f * half[n])) * pulse;
        var end = s[n];
        var tip = end + (dir * (len * 0.8f));
        var left = end - (dir * (len * 0.25f)) + (perp * (len * 0.55f));
        var right = end - (dir * (len * 0.25f)) - (perp * (len * 0.55f));
        if (glow > 0.01f)
            dl.AddCircleFilled(end + (dir * (len * 0.2f)), len * 1.1f, Pack(OnLineGold, 0.3f * glow * headAlpha), 16);

        var c = (tip + left + right) / 3f;
        dl.AddTriangleFilled(Grow(tip, c, outline), Grow(left, c, outline), Grow(right, c, outline), Pack(OutlineDark, DarkAlpha(0.7f) * headAlpha));

        // Filled to the tip: the gradient's end colour (with the lock flash); otherwise cream, a little stronger than
        // the idle strip so the direction reads. On line it pulses gold.
        var headPowered = fill >= 0.999f;
        var rgb = headPowered ? Vector3.Lerp(ShotWindow.PowerRgb(1f), FlashWhite, 0.6f * lockFlash) : Cream;
        var baseAlpha = headPowered ? 0.95f : 0.6f;
        dl.AddTriangleFilled(tip, left, right, Mix(rgb, OnLineGold, glow, ArrowLerp(baseAlpha, 0.95f, glow) * headAlpha));
    }
}

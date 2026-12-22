using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using XIVGolf.Course;
using XIVGolf.Physics;
using XIVGolf.Windows;
using static XIVGolf.Windows.Palette;

namespace XIVGolf.Rendering;

/// <summary>
/// The course in the world: for each hole its tee (Overlay.Tee.cs), the cup with its waving flag, the checkpoints
/// with their activation areas and, near the cup, the ring where a drop would be refused.
/// </summary>
public sealed partial class Overlay
{
    /// <summary>Smallest on-screen radius of the cup (before UI scaling), so it stays a readable patch from afar.</summary>
    private const float CupMinPixels = 4f;

    /// <summary>Columns the flag is split into along its length (more = smoother wave).</summary>
    private const int FlagColumns = 5;

    private const float FlagLength = 0.9f;
    private const float FlagHeight = 0.5f;

    // Set by DrawCourse at the start of every frame, read while drawing the holes.

    /// <summary>Course labels include coordinates (debug mode).</summary>
    private bool showCoords;

    /// <summary>Checkpoint activation areas stay visible after they're reached (editor, or the debug option).</summary>
    private bool showCheckpointRadius;

    /// <summary>Last pin distance label and the distance (in tenths of a yalm) it was made from.</summary>
    private string pinLabel = string.Empty;

    private int pinLabelKey = int.MinValue;

    /// <summary>
    /// Draws the holes of the current course (the hole in play only, or every hole while editing / in debug mode).
    /// Returns true when the ball rests on the live hole's tee before its first stroke (it then sits on a peg).
    /// </summary>
    private bool DrawCourse(ImDrawListPtr dl, Vector3? camera, Vector3? playerPos)
    {
        var course = plugin.Course;
        var holes = course.Current.Holes;
        if (holes.Count == 0 || !course.CurrentInThisZone)
            return false;

        // The course is drawn only while the editor is on screen or a game / test round runs: a course left open in
        // the editor (after "< Menu" or closing the window) is not drawn.
        var editing = plugin.EditorActive;
        if (!editing && course.Game == null && course.Round == null)
            return false;

        // Editor: every hole (others dimmed), names and checkpoint radii. Playing: only the hole in play.
        // Coordinates only in debug mode.
        var debugLabels = Config.DebugMode && course.Settings.ShowCourseLabels;
        showCoords = debugLabels;
        showCheckpointRadius = editing || (Config.DebugMode && course.Settings.ShowCheckpointRadius);

        var live = course.LiveHole;
        var round = course.Round;
        Vector3? ball = null;
        var ballResting = false;
        lock (plugin.Ball.Sync)
        {
            if (plugin.Ball.IsPlaced)
            {
                ball = plugin.Ball.Position;
                ballResting = plugin.Ball.State == BallState.Resting;
            }
        }

        var teePeg = false;
        var labels = editing || debugLabels;
        for (var i = 0; i < holes.Count; i++)
        {
            var hole = holes[i];
            var isLive = ReferenceEquals(hole, live);
            if (!isLive && !editing && !Config.DebugMode)
                continue;
            var alpha = isLive ? 1f : 0.45f;
            var playing = round is { Finished: false } r && r.HoleIndex == i;

            if (hole.Tee is { } tee)
                teePeg |= DrawTee(dl, hole, tee, i, alpha, labels, isLive, playing ? round : null, ball, ballResting, playerPos);

            if (hole.Cup is { } cup)
            {
                DrawCup(dl, camera, hole, i, cup, ball, alpha, labels, isLive);

                // Where a drop would be refused: the no-drop sphere around the cup (its equator). Only while this hole
                // is being played, the ball is at rest and the player is near the sphere's edge.
                if (isLive && playing && ballResting && playerPos is { } me && course.Settings.NoDropRadius > 0.1f)
                    DrawNoDropRing(dl, cup, course.Settings.NoDropRadius, me);
            }

            // Checkpoints are shown for the hole being played / edited only, to keep the view readable.
            if (!isLive)
                continue;

            for (var c = 0; c < hole.Checkpoints.Count; c++)
            {
                var cp = hole.Checkpoints[c];
                var reached = playing && round!.Reached.Contains(c);
                var isReturn = playing && round!.LastCheckpoint == c;
                DrawCheckpoint(dl, camera, playerPos, cp, reached, isReturn, true);
            }
        }

        return teePeg;
    }

    /// <summary>Horizontal unit vector across the view at <paramref name="at"/> (world X without a camera, or looking straight down).</summary>
    private static Vector3 AcrossView(Vector3? camera, Vector3 at)
    {
        var side = camera is { } cam ? Vector3.Cross(at - cam, Vector3.UnitY) : Vector3.Zero;
        return side.LengthSquared() > 1e-6f ? Vector3.Normalize(side) : Vector3.UnitX;
    }

    // ------------------------------------------------------------------ cup and flag

    /// <summary>"64 y" (or "4.2 y" under 10 y): ball-to-cup distance, rebuilt only when the rounded value changes.</summary>
    private string PinDistanceLabel(float distance)
    {
        var key = (int)MathF.Round(distance * 10f);
        if (key != pinLabelKey || pinLabel.Length == 0)
        {
            pinLabelKey = key;
            pinLabel = Ui.Yalms(key / 10f);
        }

        return pinLabel;
    }

    /// <param name="showDistance">Show the ball-to-cup distance at the flag (hole in play).</param>
    private void DrawCup(ImDrawListPtr dl, Vector3? camera, HoleData hole, int index, Vector3 cup, Vector3? ball, float alpha, bool labels, bool showDistance)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var n = hole.CupNormal;
        Basis(n, out var t1, out var t2);
        var center = cup + (n * 0.01f);
        var r = hole.CupRadius;

        // Horizontal direction across the view (sizes the cup on screen and orients the flag).
        var side = AcrossView(camera, cup);

        // The cup: a flat dark ellipse on the ground plane with a light rim (outlined dark for bright ground).
        if (projector.Project(center, out var sc))
        {
            if (projector.Project(center + (side * r), out var se))
            {
                var px = Vector2.Distance(sc, se);
                var minPx = CupMinPixels * scale;
                if (px > 1e-3f && px < minPx)
                    r *= minPx / px;
            }

            // Soft shadow round the flag's base, so the pin stands in the ground.
            DrawContactShadow(dl, cup, n, r * 1.7f, 0.55f * alpha);

            const int segments = 24;
            Span<Vector2> ring = stackalloc Vector2[segments];
            var projected = true;
            for (var k = 0; k < segments && projected; k++)
            {
                var a = k * MathF.Tau / segments;
                projected = projector.Project(center + (((t1 * MathF.Cos(a)) + (t2 * MathF.Sin(a))) * r), out var q);
                ring[k] = q;
            }

            if (projected)
            {
                var fill = Rgba(10, 10, 10, 0.95f * alpha);
                for (var k = 0; k < segments; k++)
                    dl.AddTriangleFilled(sc, ring[k], ring[(k + 1) % segments], fill);

                var rimShadow = Rgba(0, 0, 0, 0.6f * alpha);
                var rim = Rgba(245, 245, 240, alpha);
                for (var k = 0; k < segments; k++)
                    dl.AddLine(ring[k], ring[(k + 1) % segments], rimShadow, 3.5f * scale);
                for (var k = 0; k < segments; k++)
                    dl.AddLine(ring[k], ring[(k + 1) % segments], rim, 1.5f * scale);
            }
            else
            {
                DrawCircle3D(dl, center, t1, t2, r, Rgba(245, 245, 240, alpha), 1.5f * scale);
            }
        }

        // Flagstick with a red flag and the hole number.
        const float stick = 2.4f;
        var top = cup + new Vector3(0, stick, 0);
        Line3D(dl, cup, top, Rgba(0, 0, 0, 0.5f * alpha), 4f * scale);
        Line3D(dl, cup, top, Pack(PoleWhite, alpha), 2f * scale);

        if (DrawFlag(dl, top, side, FlagLength, FlagHeight, FlagRed, 0f, alpha, out var a1, out var a2, out var mid))
        {
            // The hole number only while the flag is big enough to hold it (at range the digit spilled onto the sky),
            // with a dark shadow so it reads on the red cloth and its folds.
            if (Vector2.Distance(a1, a2) >= 16f * scale)
            {
                var number = $"{index + 1}";
                dl.AddText(mid - Px(4, 7) + new Vector2(1f, 1f), Rgba(40, 0, 0, 0.8f * alpha), number);
                dl.AddText(mid - Px(4, 7), Rgba(255, 255, 255, alpha), number);
            }

            // Distance from the ball on a dark plate just past the flag's free end (the editor label below already
            // carries it).
            if (showDistance && !labels && ball is { } ballAt)
            {
                var text = PinDistanceLabel(Vector3.Distance(ballAt, cup));
                var ts = PlateTextSize(text);
                var gap = 12f * scale; // clears the plate's padding
                var x = a2.X >= a1.X ? a2.X + gap : a2.X - gap - ts.X;
                DrawPlate(dl, new Vector2(x, a2.Y - (ts.Y * 0.5f)), text, Pack(PinLabelRed, alpha), alpha, cup);
            }
        }

        if (!labels || !projector.Project(top, out var st))
            return;

        var dist = ball is { } b ? Ui.Inv($"\n{Vector3.Distance(b, cup):F1} y from ball") : string.Empty;
        var coords = showCoords ? "\n" + Ui.Inv($"X {cup.X:F3}   Y {cup.Y:F3}   Z {cup.Z:F3}   r {hole.CupRadius:F2}") : string.Empty;
        DrawLabel(dl, st + Px(10, -30), $"{hole.Name}  par {hole.Par}" + coords + dist, Pack(PinLabelRed, alpha), alpha);
    }

    /// <summary>
    /// A pennant: a triangle of <paramref name="length"/> × <paramref name="height"/> hanging from
    /// <paramref name="top"/> towards <paramref name="side"/>, split into a few strips whose free end ripples with a
    /// small travelling sine (and a little shading so the ripple reads even when it runs towards the camera). The
    /// ripple scales with the flag's size; <paramref name="timeOffset"/> (seconds) keeps several flags out of step.
    /// Outputs the projected hoist top, the free tip and a middle point.
    /// </summary>
    private bool DrawFlag(ImDrawListPtr dl, Vector3 top, Vector3 side, float length, float height, Vector3 rgb, float timeOffset,
        float alpha, out Vector2 hoist, out Vector2 tip, out Vector2 middle, bool hollow = false)
    {
        hoist = tip = middle = default;
        var normal = Vector3.Cross(side, Vector3.UnitY); // across the flag's plane (horizontal)
        // Reduced effects: the flag hangs in one still pose (same shape, no motion).
        var time = (Config.ReducedEffects ? 0.6f : (Environment.TickCount64 % 600_000) / 1000f) + timeOffset;
        var size = length / FlagLength; // 1 for the cup flag

        Span<Vector2> upper = stackalloc Vector2[FlagColumns + 1];
        Span<Vector2> lower = stackalloc Vector2[FlagColumns + 1];
        Span<float> shade = stackalloc float[FlagColumns + 1];
        for (var k = 0; k <= FlagColumns; k++)
        {
            var u = k / (float)FlagColumns;                  // 0 at the stick, 1 at the free end
            var phase = (time * 4.2f) - (u * 4.5f);
            var amp = u * size * (0.07f + (0.02f * MathF.Sin(time * 0.9f)));
            var wave = normal * (MathF.Sin(phase) * amp);
            var droop = new Vector3(0, MathF.Sin(phase + 1.3f) * 0.025f * size * u, 0);
            var shorten = side * ((1f - MathF.Cos(phase)) * 0.02f * size * u); // the length foreshortens as it ripples

            var along = top + (side * (length * u)) - shorten + wave + droop;
            var topEdge = along - new Vector3(0, height * 0.5f * u, 0);            // hoist top → tip
            var bottomEdge = along - new Vector3(0, height * (1f - (0.5f * u)), 0); // hoist bottom → tip

            if (!projector.Project(topEdge, out upper[k]) || !projector.Project(bottomEdge, out lower[k]))
                return false;
            shade[k] = MathF.Cos(phase) * MathF.Min(1f, u * 3f);
        }

        // Hollow (an open checkpoint): a faint fill inside a solid outline, so open and reached differ by shape too,
        // never by colour alone.
        for (var k = 0; k < FlagColumns; k++)
        {
            var f = 1f - (0.14f * (0.5f + (0.5f * ((shade[k] + shade[k + 1]) * 0.5f))));
            dl.AddQuadFilled(upper[k], upper[k + 1], lower[k + 1], lower[k], Pack(rgb * f, hollow ? 0.22f * alpha : alpha));
        }

        if (hollow)
        {
            var edge = Pack(rgb, alpha);
            var w = 1.6f * ImGuiHelpers.GlobalScale;
            for (var k = 0; k < FlagColumns; k++)
            {
                dl.AddLine(upper[k], upper[k + 1], edge, w);
                dl.AddLine(lower[k], lower[k + 1], edge, w);
            }

            dl.AddLine(upper[FlagColumns], lower[FlagColumns], edge, w);
        }

        hoist = upper[0];
        tip = upper[FlagColumns];
        middle = (upper[0] + lower[0] + upper[FlagColumns]) / 3f;
        return true;
    }

    /// <summary>
    /// Where a drop would be refused: the equator of the no-drop sphere around the cup, dashed red. Fades in as the
    /// player comes within a few yards of its edge and is fully shown inside it.
    /// </summary>
    private void DrawNoDropRing(ImDrawListPtr dl, Vector3 cup, float radius, Vector3 player)
    {
        const float fadeDistance = 5f;
        var t = Math.Clamp((radius + fadeDistance - Vector3.Distance(player, cup)) / fadeDistance, 0f, 1f);
        if (t <= 0f)
            return;

        const int segments = 72;
        var ringCol = Rgba(255, 90, 80, 0.45f * t);
        var width = 1.5f * ImGuiHelpers.GlobalScale;
        for (var k = 0; k < segments; k += 2)
        {
            var a0 = k * MathF.Tau / segments;
            var a1 = (k + 1) * MathF.Tau / segments;
            Line3D(dl, cup + new Vector3(MathF.Cos(a0) * radius, 0.1f, MathF.Sin(a0) * radius),
                cup + new Vector3(MathF.Cos(a1) * radius, 0.1f, MathF.Sin(a1) * radius), ringCol, width);
        }
    }

    // ------------------------------------------------------------------ checkpoints

    private void DrawCheckpoint(ImDrawListPtr dl, Vector3? camera, Vector3? player, CheckpointData cp, bool reached, bool isReturn, bool labels)
    {
        var p = cp.Position;
        var scale = ImGuiHelpers.GlobalScale;
        var flagRgb = isReturn ? CheckpointReturn : reached ? CheckpointReached : CheckpointOpen;
        var flagCol = Pack(flagRgb, 1f);

        // Activation area on the ground: the checkpoint's circle or rectangle (height doesn't matter), shown while it
        // can still be reached. Thin and faint; clearer as the player gets near its edge.
        if (showCheckpointRadius || !reached)
        {
            var near = 0.4f;
            if (player is { } me)
                near = 1f - Math.Clamp((cp.EdgeDistanceXZ(me) - 3f) / 25f, 0f, 1f);

            var lineAlpha = 0.1f + (0.3f * near);
            if (cp.Shape == CheckpointShape.Rectangle)
            {
                // Rectangle outline at the checkpoint's height: a dark stroke under the blue line.
                var count = FillRectLoop(cp, 0.05f);
                DrawWorldLoop(dl, count, Rgba(0, 0, 0, DarkAlpha(0.5f) * lineAlpha), 3f * scale);
                DrawWorldLoop(dl, count, Pack(CheckpointOpen, lineAlpha), 1.25f * scale);
            }
            else
            {
                DrawGroundRing(dl, p, cp.Radius, 0.05f, Pack(CheckpointOpen, lineAlpha), 1.25f * scale);
            }
        }

        // Little flag on a pole, with a soft contact shadow at its foot.
        const float pole = 1.2f;
        var top = p + new Vector3(0, pole, 0);
        DrawContactShadow(dl, p, Vector3.UnitY, 0.12f, 0.8f);
        Line3D(dl, p, top, Rgba(0, 0, 0, 0.5f), 3.5f);
        Line3D(dl, p, top, Rgba(200, 200, 200, 1f), 1.5f);

        // Waves like the cup's flag (same pennant, smaller), out of step per checkpoint so a row of them doesn't march.
        DrawFlag(dl, top, AcrossView(camera, p), 0.5f, 0.3f, flagRgb, (p.X * 0.37f) + (p.Z * 0.23f), 1f, out _, out _, out _, hollow: !reached && !isReturn);

        if (!labels || !projector.Project(top, out var st))
            return;

        // The flag colour already tells "not reached"; reached checkpoints get a drawn check mark after the name.
        var text = isReturn ? cp.Name + "  (return point)" : cp.Name;
        if (showCoords)
            text += "\n" + Ui.Inv($"X {p.X:F3}   Y {p.Y:F3}   Z {p.Z:F3}   ") + CheckpointSizeText(cp);

        // Same dark plate as the pin distance and carry labels, in AXIS.
        using (plugin.Fonts.Body.Push())
        {
            var lineHeight = ImGui.GetTextLineHeight();
            var check = reached ? lineHeight * 0.8f : 0f;
            var labelPos = st + Px(10, -24);
            labelPos += DrawLabel(dl, labelPos, text, flagCol, 1f, check > 0f ? check + (4f * scale) : 0f, top);
            if (check <= 0f)
                return;

            // Two strokes, at the end of the first line (or of the widest line in debug mode), after DrawLabel's
            // text inset.
            var c = labelPos + new Vector2(LabelTextInset + ImGui.CalcTextSize(text).X + (4f * scale) + (check * 0.5f), lineHeight * 0.5f);
            var mid = c + new Vector2(-0.12f * check, 0.28f * check);
            var width = 2f * scale;
            LabelLayer(dl, true);
            dl.AddLine(c + new Vector2(-0.42f * check, 0f), mid, flagCol, width);
            dl.AddLine(mid, c + new Vector2(0.42f * check, -0.34f * check), flagCol, width);
            LabelLayer(dl, false);
        }
    }

    /// <summary>"r 15y" for a circle checkpoint, "20 × 10 y" (width × length) for a rectangle.</summary>
    private static string CheckpointSizeText(CheckpointData cp) =>
        cp.Shape == CheckpointShape.Rectangle ? Ui.Inv($"{cp.Width:F0} × {cp.Length:F0} y") : Ui.Inv($"r {cp.Radius:F0} y");
}

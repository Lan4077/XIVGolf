using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using XIVGolf.Course;
using XIVGolf.Physics;
using XIVGolf.Surfaces;
using XIVGolf.Windows;
using static XIVGolf.Windows.Palette;

namespace XIVGolf.Rendering;

/// <summary>
/// The tee: a dark green rounded driving-range mat lying on the terrain (facing <see cref="HoleData.TeeYaw"/>) with a light rim on a
/// dark outline and a soft edge shadow, a tee peg under the ball for the first stroke and a small sign. Every mark has
/// a light and a dark part, so it reads on pale stone and dark grass alike. It all fades out once the ball has left
/// the tee. The mat, its rim and the peg are drawn as per-vertex meshes that fade where they lie behind the player's
/// own body (see <see cref="BodyFade"/>).
/// </summary>
public sealed partial class Overlay
{
    // Teeing ground in local coordinates round the tee: "along" the hole (+ towards the cup) and "across" (+ right).
    private const float TeeFront = 0.6f;
    private const float TeeBack = -1.4f;
    private const float TeeHalfAcross = 1.5f;
    private const float TeeCorner = 0.45f;

    /// <summary>Segments per rounded corner.</summary>
    private const int TeeCornerSteps = 5;

    /// <summary>Outline points: four corner arcs plus a mid-point on each straight edge (so long edges bend over terrain).</summary>
    private const int TeeOutlinePoints = (4 * (TeeCornerSteps + 1)) + 4;

    private const float TeeFadePerSecond = 2.5f;

    /// <summary>The sign shows when the player is within this distance of the tee (fading over the last 4 y).</summary>
    private const float TeeSignDistance = 12f;

    /// <summary>Reused screen outline of the teeing ground, and the body fade at each of its points.</summary>
    private readonly Vector2[] teePoly = new Vector2[TeeOutlinePoints];

    private readonly float[] teePolyFade = new float[TeeOutlinePoints];

    // The mat's fill is a grid of cells across × along the hole (corners rounded by moving the outer grid points onto
    // the corner arcs), so its alpha can change smoothly round the player's body.
    private const int TeeMeshAcross = 16;
    private const int TeeMeshAlong = 10;
    private const int TeeMeshVerts = (TeeMeshAcross + 1) * (TeeMeshAlong + 1);

    /// <summary>Rows of each mowing stripe (so it follows the ground and fades smoothly).</summary>
    private const int TeeStripeRows = 8;

    /// <summary>The body fade applies while the player's feet are within this distance of the mat (and this height).</summary>
    private const float TeeBodyNear = 1f;

    private const float TeeBodyNearHeight = 3f;

    /// <summary>Mat corner (2.05 y from the tee) plus <see cref="TeeBodyNear"/>: the peg fades within this of the feet.</summary>
    private const float TeePegBodyNear = 3.1f;

    private readonly Vector2[] teeMesh = new Vector2[TeeMeshVerts];
    private readonly float[] teeMeshFade = new float[TeeMeshVerts];
    private readonly Vector2[] teeStripe = new Vector2[(TeeStripeRows + 1) * 2];
    private readonly float[] teeStripeFade = new float[(TeeStripeRows + 1) * 2];

    /// <summary>While projecting the teeing ground: the player stands on or near it, so its vertices get the body fade.</summary>
    private bool teeBodyFade;

    // Ground under the live hole's teeing ground: 3 × 3 heights (back / middle / front × left / centre / right).
    private readonly float[] teeGridY = new float[9];
    private readonly bool[] teeGridFresh = new bool[9];
    private Vector3 teeGridKey = new(float.NaN);
    private Vector3 teeGridDirKey = new(float.NaN);

    /// <summary>The ground under the middle of the live teeing ground is grass (the mat gets a bluer, darker green).</summary>
    private bool teeOnGrass;

    /// <summary>Fade of the live hole's teeing ground (1 before the first stroke, fading to 0 after it).</summary>
    private float teeFade;

    private HoleData? teeFadeHole;

    private string teeSign = string.Empty;
    private int teeSignHole = -1;
    private int teeSignPar = -1;
    private int teeSignDistance = -1;

    /// <summary>
    /// One hole's teeing ground, its sign (live hole) or label (editor / debug). Returns true when the ball rests on
    /// this (live) tee before the hole's first stroke, so <see cref="DrawBall"/> puts it on a peg.
    /// </summary>
    /// <param name="round">The round being played on this hole, if any.</param>
    private bool DrawTee(ImDrawListPtr dl, HoleData hole, Vector3 tee, int index, float alpha, bool labels,
        bool isLive, Round? round, Vector3? ball, bool ballResting, Vector3? playerPos)
    {
        var labelAlpha = alpha;
        var editing = plugin.EditorActive;
        var ballAtTee = ball is { } bp && HorizontalDistance(bp, tee) < 0.35f && MathF.Abs(bp.Y - tee.Y) < 0.75f;
        var noStroke = round == null || round.Strokes == 0;
        var pegUnderBall = false;

        if (isLive)
        {
            // Shown until the first stroke of the hole (or, outside a round, while the ball sits on the tee).
            var shown = editing || ball == null || (round != null ? round.Strokes == 0 : ballAtTee);
            if (!ReferenceEquals(teeFadeHole, hole))
            {
                teeFadeHole = hole;
                teeFade = shown ? 1f : 0f;
            }

            var dt = Math.Clamp(ImGui.GetIO().DeltaTime, 0f, 0.1f);
            teeFade = Approach(teeFade, shown ? 1f : 0f, dt * TeeFadePerSecond);
            alpha *= teeFade;

            pegUnderBall = ballResting && ballAtTee && noStroke;
        }

        if (alpha > 0.01f)
        {
            var along = Ball.LaunchDirection(hole.TeeYaw, 0f); // the way the box faces, set in the editor
            var across = Vector3.Cross(along, Vector3.UnitY); // to its right

            // Only the hole in play follows the terrain (others, shown in the editor, lie flat at the tee's height).
            if (isLive)
                RefreshTeeGrid(tee, along, across);

            DrawTeeingGround(dl, tee, along, across, isLive, isLive && teeOnGrass, alpha);

            if (isLive && !labels && playerPos is { } me)
            {
                var near = Math.Clamp((TeeSignDistance - HorizontalDistance(me, tee)) / 4f, 0f, 1f) * alpha;
                if (near > 0.01f && projector.Project(TeePoint(tee, along, across, TeeBack, 0f, 0.35f, true), out var ss))
                {
                    var text = TeeSignText(index, hole);
                    var ts = PlateTextSize(text);
                    DrawPlate(dl, ss - (ts * 0.5f), text, Rgba(245, 240, 220, near), near);
                }
            }
        }

        if (labels && projector.Project(tee + new Vector3(0, 0.4f, 0), out var st))
            DrawLabel(dl, st + Px(8, -6), $"Tee {index + 1}" + (showCoords ? "\n" + Ui.Inv($"X {tee.X:F3}   Y {tee.Y:F3}   Z {tee.Z:F3}") : string.Empty), Pack(BallWhite, labelAlpha), labelAlpha);

        return pegUnderBall;
    }

    /// <summary>"HOLE 1 · PAR 3 · 26 y", rebuilt only when one of its numbers changes.</summary>
    private string TeeSignText(int index, HoleData hole)
    {
        var dist = hole.Cup is { } cup && hole.Tee is { } tee ? (int)MathF.Round(Vector3.Distance(tee, cup)) : -1;
        if (index != teeSignHole || hole.Par != teeSignPar || dist != teeSignDistance || teeSign.Length == 0)
        {
            teeSignHole = index;
            teeSignPar = hole.Par;
            teeSignDistance = dist;
            teeSign = Ui.Inv($"HOLE {index + 1}, PAR {hole.Par}"); // no distance: the hole card has it
        }

        return teeSign;
    }

    // ------------------------------------------------------------------ ground under the tee

    /// <summary>Samples the 3 × 3 ground grid of the teeing ground (only when the tee or the hole direction changed).</summary>
    private void RefreshTeeGrid(Vector3 tee, Vector3 along, Vector3 across)
    {
        if (Moved(teeGridKey, tee, 0.01f) || Moved(teeGridDirKey, along, 0.01f))
        {
            teeGridKey = tee;
            teeGridDirKey = along;
            teeOnGrass = false;
            for (var k = 0; k < 9; k++)
            {
                teeGridY[k] = tee.Y;
                teeGridFresh[k] = false;
            }
        }

        for (var k = 0; k < 9; k++)
        {
            if (teeGridFresh[k])
                continue;

            var a = TeeBack + ((k / 3) * (TeeFront - TeeBack) * 0.5f);
            var c = -TeeHalfAcross + ((k % 3) * TeeHalfAcross);
            var p = tee + (along * a) + (across * c);
            if (!SampleGround(p.X, p.Z, tee.Y, tee.Y, out var y, 1f, 1.5f))
                return; // budget spent: continue next frame

            // A sample far off the tee's height is a wall or a drop: keep the tee's height there.
            teeGridY[k] = MathF.Abs(y - tee.Y) <= 0.8f ? y : tee.Y;
            teeGridFresh[k] = true;

            // The middle sample tells what the tee stands on (classified once per re-sample, not every frame).
            if (k == 4)
                teeOnGrass = lastSampleHit && plugin.Surfaces.Classify(lastSampleMaterial).Kind == SurfaceKind.Grass;
        }
    }

    /// <summary>Ground height at local (<paramref name="a"/>, <paramref name="c"/>): bilinear over the grid, or the tee's height.</summary>
    private float TeeGroundY(float a, float c, float teeY, bool useGrid)
    {
        if (!useGrid)
            return teeY;

        var fa = Math.Clamp((a - TeeBack) / ((TeeFront - TeeBack) * 0.5f), 0f, 2f);
        var fc = Math.Clamp((c + TeeHalfAcross) / TeeHalfAcross, 0f, 2f);
        var ia = Math.Min((int)fa, 1);
        var ic = Math.Min((int)fc, 1);
        var ta = fa - ia;
        var tc = fc - ic;
        var y00 = teeGridY[(ia * 3) + ic];
        var y01 = teeGridY[(ia * 3) + ic + 1];
        var y10 = teeGridY[((ia + 1) * 3) + ic];
        var y11 = teeGridY[((ia + 1) * 3) + ic + 1];
        var near = y00 + ((y01 - y00) * tc);
        var far = y10 + ((y11 - y10) * tc);
        return near + ((far - near) * ta);
    }

    private Vector3 TeePoint(Vector3 tee, Vector3 along, Vector3 across, float a, float c, float lift, bool useGrid)
    {
        var p = tee + (along * a) + (across * c);
        p.Y = TeeGroundY(a, c, tee.Y, useGrid) + lift;
        return p;
    }

    // ------------------------------------------------------------------ teeing ground

    /// <summary>
    /// The teeing ground: a dark green driving-range mat (bluer and darker on grass) with a soft dark shadow just
    /// outside its edge, four very faint mowing stripes along the hole and a two-tone rim (dark stroke, light on top).
    /// All of it is drawn as meshes with per-vertex alpha, faded where it lies behind the player's body.
    /// </summary>
    private void DrawTeeingGround(ImDrawListPtr dl, Vector3 tee, Vector3 along, Vector3 across, bool useGrid, bool onGrass, float alpha)
    {
        var scale = ImGuiHelpers.GlobalScale;
        teeBodyFade = BodyNearTee(tee, along, across);
        if (!ProjectTeeOutline(tee, along, across, 0f, useGrid) || !ProjectTeeMesh(tee, along, across, useGrid))
            return;

        // Screen bounds of the outline (they size the soft edge shadow).
        var min = teePoly[0];
        var max = teePoly[0];
        for (var k = 1; k < TeeOutlinePoints; k++)
        {
            min = Vector2.Min(min, teePoly[k]);
            max = Vector2.Max(max, teePoly[k]);
        }

        var extent = MathF.Min(max.X - min.X, max.Y - min.Y);
        var soft = scale * Math.Clamp(extent / (100f * scale), 0.3f, 1f);

        // Soft edge shadow: wide, faint dark strokes along the edge (the fill covers their inner half), about 6 px of
        // dark gradient fading outwards; narrower when the whole tee is small on screen.
        var black = Rgba(0, 0, 0, 0f);
        DrawTeeOutlineStrip(dl, black, DarkAlpha(0.07f) * alpha, 12f * soft);
        DrawTeeOutlineStrip(dl, black, DarkAlpha(0.09f) * alpha, 8f * soft);
        DrawTeeOutlineStrip(dl, black, DarkAlpha(0.12f) * alpha, 4.5f * soft);

        if (onGrass)
            DrawTeeMesh(dl, Rgba(18, 82, 66, 0f), 0.45f * alpha);
        else
            DrawTeeMesh(dl, Rgba(32, 112, 50, 0f), 0.4f * alpha);

        // Mowing stripes along the hole: four bands between the rounded corners, alternately a touch lighter and
        // darker, each in rows so they follow the ground.
        const int bands = 4;
        var inner = TeeHalfAcross - TeeCorner;
        var bandWidth = 2f * inner / bands;
        for (var b = 0; b < bands; b++)
        {
            var c0 = -inner + (b * bandWidth);
            var c1 = c0 + bandWidth;
            if (b % 2 == 0)
                DrawTeeStripe(dl, tee, along, across, TeeBack + 0.06f, TeeFront - 0.06f, c0, c1, useGrid, Rgba(255, 255, 240, 0f), 0.045f * alpha);
            else
                DrawTeeStripe(dl, tee, along, across, TeeBack + 0.06f, TeeFront - 0.06f, c0, c1, useGrid, black, 0.05f * alpha);
        }

        // Two-tone rim: dark stroke, light stroke on top.
        DrawTeeOutlineStrip(dl, Rgba(12, 14, 12, 0f), DarkAlpha(0.55f) * alpha, 3f * scale);
        DrawTeeOutlineStrip(dl, Rgba(240, 248, 225, 0f), 0.8f * alpha, 1.5f * scale);
    }

    /// <summary>The player's feet are on the mat or within <see cref="TeeBodyNear"/> of it (and a body fade is available).</summary>
    private bool BodyNearTee(Vector3 tee, Vector3 along, Vector3 across)
    {
        if (!bodyValid)
            return false;

        var rel = bodyFeet - tee;
        if (MathF.Abs(rel.Y) > TeeBodyNearHeight)
            return false;

        var a = (rel.X * along.X) + (rel.Z * along.Z);
        var c = (rel.X * across.X) + (rel.Z * across.Z);
        return a >= TeeBack - TeeBodyNear && a <= TeeFront + TeeBodyNear && MathF.Abs(c) <= TeeHalfAcross + TeeBodyNear;
    }

    /// <summary>Alpha factor of a tee vertex: <see cref="BodyFade"/> while <see cref="teeBodyFade"/>, else 1.</summary>
    private float TeeVertexFade(Vector2 screen, Vector3 world) => teeBodyFade ? BodyFade(screen, world) : 1f;

    /// <summary>
    /// Projects the mat's fill grid into <see cref="teeMesh"/> (with its body fade in <see cref="teeMeshFade"/>).
    /// False if any point is behind the camera.
    /// </summary>
    private bool ProjectTeeMesh(Vector3 tee, Vector3 along, Vector3 across, bool useGrid)
    {
        const float lift = 0.015f;
        var centerA = (TeeFront + TeeBack) * 0.5f;
        var straightA = ((TeeFront - TeeBack) * 0.5f) - TeeCorner;
        var straightC = TeeHalfAcross - TeeCorner;

        var k = 0;
        for (var i = 0; i <= TeeMeshAlong; i++)
        {
            var a = TeeBack + ((TeeFront - TeeBack) * i / TeeMeshAlong);
            for (var j = 0; j <= TeeMeshAcross; j++, k++)
            {
                var c = -TeeHalfAcross + (2f * TeeHalfAcross * j / TeeMeshAcross);

                // Round the corners: a grid point outside a corner's arc moves onto the arc.
                var arcA = Math.Clamp(a, centerA - straightA, centerA + straightA);
                var arcC = Math.Clamp(c, -straightC, straightC);
                var da = a - arcA;
                var dc = c - arcC;
                var d = MathF.Sqrt((da * da) + (dc * dc));
                var pa = a;
                var pc = c;
                if (d > TeeCorner)
                {
                    pa = arcA + (da * TeeCorner / d);
                    pc = arcC + (dc * TeeCorner / d);
                }

                var world = TeePoint(tee, along, across, pa, pc, lift, useGrid);
                if (!projector.Project(world, out teeMesh[k]))
                    return false;
                teeMeshFade[k] = TeeVertexFade(teeMesh[k], world);
            }
        }

        return true;
    }

    /// <summary>The mat's fill from <see cref="teeMesh"/>: <paramref name="rgb"/> at <paramref name="alpha"/> × each vertex's fade.</summary>
    private void DrawTeeMesh(ImDrawListPtr dl, uint rgb, float alpha)
    {
        const int cols = TeeMeshAcross + 1;
        dl.PrimReserve(TeeMeshAcross * TeeMeshAlong * 6, TeeMeshVerts);
        var first = (int)dl.VtxCurrentIdx; // after PrimReserve, which may start a new vertex offset
        var uv = ImGui.GetFontTexUvWhitePixel();
        for (var k = 0; k < TeeMeshVerts; k++)
            dl.PrimWriteVtx(teeMesh[k], uv, WithAlpha(rgb, alpha * teeMeshFade[k]));

        for (var i = 0; i < TeeMeshAlong; i++)
        {
            for (var j = 0; j < TeeMeshAcross; j++)
            {
                var v = first + (i * cols) + j;
                WriteQuadIdx(dl, v, v + 1, v + cols + 1, v + cols);
            }
        }
    }

    /// <summary>One mowing stripe (local <paramref name="a0"/>..<paramref name="a1"/> × <paramref name="c0"/>..<paramref name="c1"/>) in rows, with per-vertex fade.</summary>
    private void DrawTeeStripe(ImDrawListPtr dl, Vector3 tee, Vector3 along, Vector3 across, float a0, float a1, float c0, float c1, bool useGrid, uint rgb, float alpha)
    {
        const float lift = 0.02f;
        const int verts = (TeeStripeRows + 1) * 2;
        for (var i = 0; i <= TeeStripeRows; i++)
        {
            var a = a0 + ((a1 - a0) * i / TeeStripeRows);
            for (var s = 0; s < 2; s++)
            {
                var k = (i * 2) + s;
                var world = TeePoint(tee, along, across, a, s == 0 ? c0 : c1, lift, useGrid);
                if (!projector.Project(world, out teeStripe[k]))
                    return;
                teeStripeFade[k] = TeeVertexFade(teeStripe[k], world);
            }
        }

        dl.PrimReserve(TeeStripeRows * 6, verts);
        var first = (int)dl.VtxCurrentIdx;
        var uv = ImGui.GetFontTexUvWhitePixel();
        for (var k = 0; k < verts; k++)
            dl.PrimWriteVtx(teeStripe[k], uv, WithAlpha(rgb, alpha * teeStripeFade[k]));

        for (var i = 0; i < TeeStripeRows; i++)
        {
            var v = first + (i * 2);
            WriteQuadIdx(dl, v, v + 1, v + 3, v + 2);
        }
    }

    /// <summary>
    /// A closed stroke along <see cref="teePoly"/>, <paramref name="thickness"/> px wide with a 1 px anti-aliased
    /// fringe (like ImGui's own thick lines), its alpha following <see cref="teePolyFade"/> smoothly along the outline.
    /// </summary>
    private void DrawTeeOutlineStrip(ImDrawListPtr dl, uint rgb, float alpha, float thickness)
    {
        const int n = TeeOutlinePoints;
        if (alpha <= 0.002f)
            return;

        var core = MathF.Max((thickness * 0.5f) - 0.5f, 0f);
        var outer = core + 1f;
        var clear = WithAlpha(rgb, 0f);

        dl.PrimReserve(n * 18, n * 4);
        var first = (int)dl.VtxCurrentIdx;
        var uv = ImGui.GetFontTexUvWhitePixel();
        for (var k = 0; k < n; k++)
        {
            var p = teePoly[k];
            var normal = MiterNormal(teePoly[(k + n - 1) % n], p, teePoly[(k + 1) % n], out var miter);
            var col = WithAlpha(rgb, alpha * teePolyFade[k]);
            dl.PrimWriteVtx(p - (normal * (outer * miter)), uv, clear);
            dl.PrimWriteVtx(p - (normal * (core * miter)), uv, col);
            dl.PrimWriteVtx(p + (normal * (core * miter)), uv, col);
            dl.PrimWriteVtx(p + (normal * (outer * miter)), uv, clear);
        }

        for (var k = 0; k < n; k++)
        {
            var a = first + (k * 4);
            var b = first + (((k + 1) % n) * 4);
            for (var s = 0; s < 3; s++)
                WriteQuadIdx(dl, a + s, b + s, b + s + 1, a + s + 1);
        }
    }

    /// <summary>
    /// Projects the teeing ground's rounded outline, grown by <paramref name="grow"/> yalms, into <see cref="teePoly"/>
    /// (with its body fade in <see cref="teePolyFade"/>). False if any point is behind the camera.
    /// </summary>
    private bool ProjectTeeOutline(Vector3 tee, Vector3 along, Vector3 across, float grow, bool useGrid)
    {
        const float lift = 0.015f;
        var centerA = (TeeFront + TeeBack) * 0.5f;
        var halfA = ((TeeFront - TeeBack) * 0.5f) + grow;
        var halfC = TeeHalfAcross + grow;
        var r = TeeCorner + grow;

        var n = 0;
        for (var m = 0; m < 4; m++)
        {
            // Corner m sweeps 90° from m × 90°: (+a, +c), (−a, +c), (−a, −c), (+a, −c).
            var sa = m is 0 or 3 ? 1f : -1f;
            var sc = m < 2 ? 1f : -1f;
            var ca = centerA + (sa * (halfA - r));
            var cc = sc * (halfC - r);
            for (var s = 0; s <= TeeCornerSteps; s++)
            {
                var phi = (m + (s / (float)TeeCornerSteps)) * (MathF.PI * 0.5f);
                if (!ProjectTeeOutlinePoint(TeePoint(tee, along, across, ca + (MathF.Cos(phi) * r), cc + (MathF.Sin(phi) * r), lift, useGrid), n++))
                    return false;
            }

            // Mid-point of the straight edge to the next corner.
            var m2 = (m + 1) % 4;
            var phiEnd = (m + 1) * (MathF.PI * 0.5f);
            var sa2 = m2 is 0 or 3 ? 1f : -1f;
            var sc2 = m2 < 2 ? 1f : -1f;
            var endA = ca + (MathF.Cos(phiEnd) * r);
            var endC = cc + (MathF.Sin(phiEnd) * r);
            var startA = centerA + (sa2 * (halfA - r)) + (MathF.Cos(phiEnd) * r);
            var startC = (sc2 * (halfC - r)) + (MathF.Sin(phiEnd) * r);
            if (!ProjectTeeOutlinePoint(TeePoint(tee, along, across, (endA + startA) * 0.5f, (endC + startC) * 0.5f, lift, useGrid), n++))
                return false;
        }

        return true;
    }

    private bool ProjectTeeOutlinePoint(Vector3 world, int n)
    {
        if (!projector.Project(world, out teePoly[n]))
            return false;
        teePolyFade[n] = TeeVertexFade(teePoly[n], world);
        return true;
    }

    // ------------------------------------------------------------------ peg

    /// <summary>
    /// A tee peg under the ball (first stroke only): a small white cup just below the ball and a tapered stem into
    /// the ground, drawn in screen space from the world vertical so it foreshortens with the camera. Scales with the
    /// ball's drawn size, so it keeps the ball's minimum pixel size.
    /// </summary>
    /// <param name="px">The ball's drawn radius in pixels (after its minimum size).</param>
    /// <param name="rawPx">The ball's projected radius in pixels (before the minimum).</param>
    private void DrawTeePeg(ImDrawListPtr dl, Vector3 ballPos, Vector2 center, float px, float rawPx, float radius, float alpha)
    {
        const float stemLength = 0.1f; // below the ball's bottom
        if (radius <= 0f || rawPx <= 1e-3f || !projector.Project(ballPos - new Vector3(0, radius + stemLength, 0), out var below))
            return;

        var down = below - center;
        var len = down.Length();
        if (len < 1e-3f)
            return;
        down /= len;

        // 1 seen from the side, 0 from straight above (the peg then hides under the ball).
        var side = Math.Clamp(len / ((radius + stemLength) * rawPx / radius), 0f, 1f);
        if (side < 0.15f)
            return;

        var perYalm = px / radius;
        var across = new Vector2(-down.Y, down.X);
        var scale = ImGuiHelpers.GlobalScale;

        var cupTop = center + (down * (px * 0.78f * side));
        var cupBottom = cupTop + (down * MathF.Max(0.035f * perYalm * side, 2f * scale));
        var stemEnd = center + (down * MathF.Max((radius + stemLength) * perYalm * side, (px * side) + (5f * scale)));
        var cupHalf = px * 0.62f;
        var neckHalf = MathF.Max(px * 0.16f, 0.9f * scale);
        var tipHalf = MathF.Max(px * 0.05f, 0.5f * scale);

        // Faint where it lies behind the player's body (the factor at the peg's middle).
        if (bodyValid && HorizontalDistance(bodyFeet, ballPos) <= TeePegBodyNear && MathF.Abs(bodyFeet.Y - ballPos.Y) <= TeeBodyNearHeight)
            alpha *= BodyFade((cupTop + stemEnd) * 0.5f, ballPos - new Vector3(0, radius + (stemLength * 0.5f), 0));

        // Dark outline first (the same shapes a pixel wider and longer), then the white peg.
        var o = MathF.Max(1f, 1.5f * scale);
        var outline = Pack(OutlineDark, DarkAlpha(0.75f) * alpha);
        dl.AddQuadFilled(cupTop - (across * (cupHalf + o)) - (down * o), cupTop + (across * (cupHalf + o)) - (down * o),
            cupBottom + (across * (neckHalf + o)), cupBottom - (across * (neckHalf + o)), outline);
        dl.AddQuadFilled(cupBottom - (across * (neckHalf + o)), cupBottom + (across * (neckHalf + o)),
            stemEnd + (across * (tipHalf + o)) + (down * o), stemEnd - (across * (tipHalf + o)) + (down * o), outline);

        dl.AddQuadFilled(cupBottom - (across * neckHalf), cupBottom + (across * neckHalf),
            stemEnd + (across * tipHalf), stemEnd - (across * tipHalf), Rgba(232, 232, 226, alpha));
        dl.AddQuadFilled(cupTop - (across * cupHalf), cupTop + (across * cupHalf),
            cupBottom + (across * neckHalf), cupBottom - (across * neckHalf), Rgba(250, 250, 245, alpha));
    }
}

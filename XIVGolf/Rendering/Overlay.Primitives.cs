using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using XIVGolf.Course;
using XIVGolf.Geometry;
using XIVGolf.Windows;
using static XIVGolf.Windows.Palette;

namespace XIVGolf.Rendering;

/// <summary>
/// Drawing primitives of the overlay: 3D lines and polylines clipped at the camera's near plane, ground rings and
/// loops, per-vertex meshes, label plates and outlined text, plus small colour and maths helpers. Colours are packed
/// with <see cref="Palette.Rgba"/> / <see cref="Palette.Pack"/>.
/// </summary>
public sealed partial class Overlay
{
    private const int CheckpointRingSegments = 96;

    /// <summary>
    /// Scratch screen points shared by <see cref="DrawWorldLoop"/>, <see cref="Polyline3D"/> and the aim ring's disc
    /// (one closed ring or its visible runs). No draw keeps them past its own call.
    /// </summary>
    private readonly Vector2[] ringPoints = new Vector2[CheckpointRingSegments + 1];

    /// <summary>Reused world points of a closed ground loop (ring or rectangle), see <see cref="DrawWorldLoop"/>.</summary>
    private readonly Vector3[] loopWorld = new Vector3[CheckpointRingSegments];

    // ------------------------------------------------------------------ 3D lines

    private void Line3D(ImDrawListPtr dl, Vector3 a, Vector3 b, uint col, float thickness)
    {
        if (projector.ProjectSegment(a, b, out var sa, out var sb))
            dl.AddLine(sa, sb, col, thickness);
    }

    /// <summary>
    /// A polyline through world points: one ImGui polyline when all are in front of the camera, else near-plane
    /// clipped segments. Uses <see cref="ringPoints"/> (at most its length in points).
    /// </summary>
    private void Polyline3D(ImDrawListPtr dl, ReadOnlySpan<Vector3> pts, int count, bool closed, uint col, float thickness)
    {
        count = Math.Min(count, ringPoints.Length);
        var all = true;
        for (var k = 0; k < count && all; k++)
            all = projector.Project(pts[k], out ringPoints[k]);

        if (all)
        {
            dl.AddPolyline(ref ringPoints[0], count, col, closed ? ImDrawFlags.Closed : ImDrawFlags.None, thickness);
            return;
        }

        for (var k = 0; k < count - 1; k++)
            Line3D(dl, pts[k], pts[k + 1], col, thickness);
        if (closed)
            Line3D(dl, pts[count - 1], pts[0], col, thickness);
    }

    private void DrawCircle3D(ImDrawListPtr dl, Vector3 center, Vector3 t1, Vector3 t2, float radius, uint col, float thickness, int segments = 24)
    {
        var prev = center + (t1 * radius);
        for (var i = 1; i <= segments; i++)
        {
            var a = i * MathF.Tau / segments;
            var next = center + (((t1 * MathF.Cos(a)) + (t2 * MathF.Sin(a))) * radius);
            Line3D(dl, prev, next, col, thickness);
            prev = next;
        }
    }

    private void DrawTriangle(ImDrawListPtr dl, in Triangle tri, uint fill, uint edge)
    {
        if (projector.Project(tri.A, out var a) && projector.Project(tri.B, out var b) && projector.Project(tri.C, out var c))
            dl.AddTriangleFilled(a, b, c, fill);
        Line3D(dl, tri.A, tri.B, edge, 1.5f);
        Line3D(dl, tri.B, tri.C, edge, 1.5f);
        Line3D(dl, tri.C, tri.A, edge, 1.5f);
    }

    // ------------------------------------------------------------------ ground rings and loops

    /// <summary>
    /// A thin continuous horizontal ring of <paramref name="radius"/> around <paramref name="center"/>. Drawn as one
    /// polyline when fully in front of the camera, otherwise as visible runs joined by near-plane clipped segments.
    /// </summary>
    private void DrawGroundRing(ImDrawListPtr dl, Vector3 center, float radius, float lift, uint col, float thickness)
    {
        const int segments = CheckpointRingSegments;
        for (var k = 0; k < segments; k++)
        {
            var a = k * MathF.Tau / segments;
            loopWorld[k] = center + new Vector3(MathF.Cos(a) * radius, lift, MathF.Sin(a) * radius);
        }

        DrawWorldLoop(dl, segments, col, thickness);
    }

    /// <summary>
    /// Fills <see cref="loopWorld"/> with the outline of a rectangle checkpoint at its height (+ <paramref name="lift"/>),
    /// each edge split into pieces of about 2 y. Returns the number of points.
    /// </summary>
    private int FillRectLoop(CheckpointData cp, float lift)
    {
        Span<Vector3> corners = stackalloc Vector3[4];
        cp.CornersXZ(corners);
        const int maxPerEdge = CheckpointRingSegments / 4;
        var n = 0;
        for (var e = 0; e < 4; e++)
        {
            var a = corners[e];
            var b = corners[(e + 1) % 4];
            var steps = Math.Clamp((int)MathF.Ceiling(HorizontalDistance(a, b) / 2f), 1, maxPerEdge);
            for (var s = 0; s < steps; s++)
            {
                var p = Vector3.Lerp(a, b, s / (float)steps);
                p.Y += lift;
                loopWorld[n++] = p;
            }
        }

        return n;
    }

    /// <summary>
    /// A closed loop through the first <paramref name="count"/> points of <see cref="loopWorld"/>: one polyline when
    /// fully in front of the camera, otherwise visible runs joined by near-plane clipped segments.
    /// </summary>
    private void DrawWorldLoop(ImDrawListPtr dl, int count, uint col, float thickness)
    {
        count = Math.Min(count, loopWorld.Length);
        if (count < 2)
            return;

        var run = 0;
        var whole = true;
        var prev = Vector3.Zero;
        var prevOk = false;
        for (var k = 0; k <= count; k++)
        {
            var w = loopWorld[k < count ? k : 0];
            if (projector.Project(w, out var s))
            {
                if (k > 0 && !prevOk)
                    Line3D(dl, prev, w, col, thickness); // comes back in front of the camera
                ringPoints[run++] = s;
                prevOk = true;
            }
            else
            {
                whole = false;
                if (prevOk)
                    Line3D(dl, prev, w, col, thickness); // goes behind the camera
                FlushRingRun(dl, ref run, col, thickness);
                prevOk = false;
            }

            prev = w;
        }

        if (whole)
            dl.AddPolyline(ref ringPoints[0], count, col, ImDrawFlags.Closed, thickness);
        else
            FlushRingRun(dl, ref run, col, thickness);
    }

    private void FlushRingRun(ImDrawListPtr dl, ref int run, uint col, float thickness)
    {
        if (run >= 2)
            dl.AddPolyline(ref ringPoints[0], run, col, ImDrawFlags.None, thickness);
        run = 0;
    }

    // ------------------------------------------------------------------ per-vertex meshes

    /// <summary><paramref name="rgb"/> (a colour packed with <see cref="Palette.Rgba"/>; its alpha is ignored) with alpha <paramref name="a"/>.</summary>
    private static uint WithAlpha(uint rgb, float a) => ((uint)(Math.Clamp(a, 0f, 1f) * 255f) << 24) | (rgb & 0x00FFFFFFu);

    /// <summary>Two triangles (a, b, c) and (a, c, d) by vertex index. Call after <c>PrimReserve</c>.</summary>
    private static void WriteQuadIdx(ImDrawListPtr dl, int a, int b, int c, int d)
    {
        dl.PrimWriteIdx((ushort)a);
        dl.PrimWriteIdx((ushort)b);
        dl.PrimWriteIdx((ushort)c);
        dl.PrimWriteIdx((ushort)a);
        dl.PrimWriteIdx((ushort)c);
        dl.PrimWriteIdx((ushort)d);
    }

    /// <summary>
    /// Unit normal at <paramref name="p"/> of a polyline through <paramref name="prev"/>, <paramref name="p"/> and
    /// <paramref name="next"/> (the bisector of both segments' normals), and the miter length factor for it.
    /// </summary>
    private static Vector2 MiterNormal(Vector2 prev, Vector2 p, Vector2 next, out float miter)
    {
        miter = 1f;
        var d0 = UnitOrZero(p - prev);
        var d1 = UnitOrZero(next - p);
        if (d0 == Vector2.Zero)
            d0 = d1;
        if (d1 == Vector2.Zero)
            d1 = d0;
        if (d0 == Vector2.Zero)
            return Vector2.UnitY;

        var n0 = new Vector2(-d0.Y, d0.X);
        var n1 = new Vector2(-d1.Y, d1.X);
        var m = n0 + n1;
        var len = m.Length();
        if (len < 1e-4f)
            return n0; // the line turns straight back

        m /= len;
        miter = 1f / MathF.Max(Vector2.Dot(m, n0), 0.4f); // capped on sharp turns
        return m;
    }

    // ------------------------------------------------------------------ labels and text

    /// <summary>Space between a label's coloured bar and its text: <see cref="DrawLabel"/>'s text starts this far right of its position.</summary>
    private static float LabelTextInset => Ui.Px(2f);

    /// <summary>Labels this far from the camera (yalms) and beyond are drawn at <see cref="FarLabelAlpha"/>.</summary>
    private const float FarLabelDistance = 80f;

    private const float FarLabelAlpha = 0.6f;

    /// <summary>
    /// Text on a dark box with a coloured bar on its left. <paramref name="extraWidth"/> widens the box past the text
    /// (room for a drawn mark after it). Plates never overlap: one that would cover a plate already drawn this frame
    /// moves up above it (4 px apart), with a thin leader line back to where it belongs. With <paramref name="world"/>
    /// (the labelled point) a label far from the camera fades to 60%. Returns how far the label moved.
    /// </summary>
    private Vector2 DrawLabel(ImDrawListPtr dl, Vector2 pos, string text, uint accent, float alpha, float extraWidth = 0f, Vector3? world = null)
    {
        var size = ImGui.CalcTextSize(text) + new Vector2(extraWidth, 0);
        var pad = Px(6, 4);
        // Far labels recede: the plate and its bar fade, the text itself stays readable (contrast on its own plate).
        var textAlpha = alpha;
        if (world is { } w && frameEye is { } eye)
            alpha *= 1f - ((1f - FarLabelAlpha) * SmoothStep(FarLabelDistance - 10f, FarLabelDistance, Vector3.Distance(eye, w)));

        // Layout: move up past any plate this one would cover (a few rounds: moving can land on another).
        var anchor = pos;
        var gap = Ui.Px(4f);
        for (var round = 0; round < 6; round++)
        {
            var min = pos - pad;
            var max = pos + size + pad;
            var moved = false;
            foreach (var r in placedLabels)
            {
                if (min.X < r.Max.X && max.X > r.Min.X && min.Y < r.Max.Y + gap && max.Y > r.Min.Y - gap)
                {
                    pos.Y -= max.Y - (r.Min.Y - gap);
                    moved = true;
                    break;
                }
            }

            if (!moved)
                break;
        }

        placedLabels.Add((pos - pad, pos + size + pad));

        LabelLayer(dl, true);
        if (pos != anchor)
        {
            // Leader: from the plate's bottom-left corner back to where it would have been.
            var from = new Vector2(pos.X - pad.X + Ui.Px(1.5f), pos.Y + size.Y + pad.Y);
            var to = new Vector2(anchor.X - pad.X + Ui.Px(1.5f), anchor.Y + (size.Y * 0.5f));
            dl.AddLine(from, to, Pack(PlateDark, 0.6f * alpha), Ui.Px(3f));
            dl.AddLine(from, to, (accent & 0x00FFFFFFu) | ((uint)(0.8f * alpha * 255f) << 24), Ui.Px(1.2f));
        }

        dl.AddRectFilled(pos - pad, pos + size + pad, Pack(PlateDark, 0.78f * MathF.Max(alpha, 0.9f * textAlpha)), Ui.Px(4f));
        dl.AddRectFilled(pos - pad, new Vector2(pos.X - pad.X + Ui.Px(3f), pos.Y + size.Y + pad.Y), accent, Ui.Px(2f));

        // Explicit font: the one pushed by the caller (e.g. AXIS in DrawPlate), else ImGui's default.
        dl.AddText(ImGui.GetFont(), ImGui.GetFontSize(), pos + new Vector2(LabelTextInset, 0), Pack(PlateText, 0.85f * textAlpha), text);
        LabelLayer(dl, false);
        return pos - anchor;
    }

    /// <summary>The rectangle overlaps a label plate already drawn this frame (4 px apart counts as touching).</summary>
    private bool OverlapsPlacedLabel(Vector2 min, Vector2 max)
    {
        var gap = Ui.Px(4f);
        foreach (var r in placedLabels)
        {
            if (min.X < r.Max.X + gap && max.X > r.Min.X - gap && min.Y < r.Max.Y + gap && max.Y > r.Min.Y - gap)
                return true;
        }

        return false;
    }

    /// <summary>
    /// <see cref="DrawLabel"/> in the game's AXIS font (the default font while it's still loading): the dark plate
    /// used for in-world HUD labels (checkpoint names, pin distance, carry).
    /// </summary>
    private Vector2 DrawPlate(ImDrawListPtr dl, Vector2 pos, string text, uint accent, float alpha, Vector3? world = null)
    {
        using (plugin.Fonts.Body.Push())
            return DrawLabel(dl, pos, text, accent, alpha, world: world);
    }

    /// <summary>Size of <see cref="DrawPlate"/>'s text (without the plate's padding).</summary>
    private Vector2 PlateTextSize(string text)
    {
        using (plugin.Fonts.Body.Push())
            return ImGui.CalcTextSize(text);
    }

    /// <summary>
    /// Text with a dark outline, readable on bright ground, in the current font scaled by
    /// <paramref name="sizeScale"/> (measure it with <c>ImGui.CalcTextSize(text) * sizeScale</c>).
    /// </summary>
    private static void DrawOutlinedText(ImDrawListPtr dl, Vector2 pos, uint col, string text, float sizeScale = 1f)
    {
        var font = ImGui.GetFont();
        var size = ImGui.GetFontSize() * sizeScale;
        var o = MathF.Max(1f, MathF.Round(ImGuiHelpers.GlobalScale * sizeScale));
        var shadow = Rgba(0, 0, 0, 0.85f * (((col >> 24) & 0xFF) / 255f));
        dl.AddText(font, size, pos + new Vector2(-o, -o), shadow, text);
        dl.AddText(font, size, pos + new Vector2(o, -o), shadow, text);
        dl.AddText(font, size, pos + new Vector2(-o, o), shadow, text);
        dl.AddText(font, size, pos + new Vector2(o, o), shadow, text);
        dl.AddText(font, size, pos + new Vector2(0, -o), shadow, text);
        dl.AddText(font, size, pos + new Vector2(0, o), shadow, text);
        dl.AddText(font, size, pos + new Vector2(-o, 0), shadow, text);
        dl.AddText(font, size, pos + new Vector2(o, 0), shadow, text);
        dl.AddText(font, size, pos, col, text);
    }

    // ------------------------------------------------------------------ small helpers

    /// <summary>A screen offset in pixels at 100% UI scale, scaled like <see cref="Ui.Px"/>.</summary>
    private static Vector2 Px(float x, float y) => new(Ui.Px(x), Ui.Px(y));

    /// <summary>Linear mix of two RGB colours (0..255) with alpha.</summary>
    private static uint Mix(Vector3 a, Vector3 b, float t, float alpha) => Pack(Vector3.Lerp(a, b, Math.Clamp(t, 0f, 1f)), alpha);

    /// <summary>Two unit vectors perpendicular to <paramref name="n"/> and to each other.</summary>
    private static void Basis(Vector3 n, out Vector3 t1, out Vector3 t2)
    {
        var reference = MathF.Abs(n.Y) < 0.99f ? Vector3.UnitY : Vector3.UnitX;
        t1 = Vector3.Normalize(Vector3.Cross(n, reference));
        t2 = Vector3.Cross(n, t1);
    }

    private static float HorizontalDistance(Vector3 a, Vector3 b) => new Vector2(b.X - a.X, b.Z - a.Z).Length();

    private static Vector2 UnitOrZero(Vector2 v)
    {
        var len = v.Length();
        return len > 1e-4f ? v / len : Vector2.Zero;
    }

    private static float SmoothStep(float e0, float e1, float x)
    {
        var t = Math.Clamp((x - e0) / (e1 - e0), 0f, 1f);
        return t * t * (3f - (2f * t));
    }

    /// <summary><paramref name="value"/> moved towards <paramref name="target"/> by at most <paramref name="step"/>.</summary>
    private static float Approach(float value, float target, float step) =>
        value < target ? MathF.Min(target, value + step) : MathF.Max(target, value - step);
}

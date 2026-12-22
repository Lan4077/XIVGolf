using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using XIVGolf.Geometry;
using XIVGolf.Physics;
using static XIVGolf.Windows.Palette;

namespace XIVGolf.Rendering;

/// <summary>
/// Arcade-golf aids: the green-reading grid (a light grid laid over the ground between a resting ball and the cup,
/// with dots drifting downhill: faster and warmer where it's steeper) and the hole intro (an arc flown from the tee
/// to the pin when a hole starts).
/// </summary>
public sealed partial class Overlay
{
    // ------------------------------------------------------------------ green-reading grid

    /// <summary>The grid shows while the resting ball is within this many yalms of the cup (horizontally).</summary>
    private const float GridRange = 20f;

    /// <summary>Most grid points per side.</summary>
    private const int GridMax = 24;

    /// <summary>Ground raycasts per frame while the grid fills in (its own budget; it fills once per lie).</summary>
    private const int GridRaysPerFrame = 48;

    /// <summary>Steeper than this (degrees) isn't green: the point is left out (walls, steps, the cup's own rim).</summary>
    private const float GridMaxSlope = 25f;

    private readonly float[] gridHeight = new float[GridMax * GridMax];
    private readonly bool[] gridValid = new bool[GridMax * GridMax];
    private int gridNu, gridNv, gridFilled;
    private float gridCell;
    private Vector3 gridOrigin, gridU, gridV, gridBall, gridCup;
    private uint gridTerritory;

    private void DrawGreenGrid(ImDrawListPtr dl)
    {
        if (!Config.ShowGreenGrid || plugin.Course.LiveHole?.Cup is not { } cup)
            return;

        Vector3 ball;
        lock (plugin.Ball.Sync)
        {
            if (plugin.Ball.State != BallState.Resting || plugin.Ball.Territory != Plugin.ClientState.TerritoryType)
                return;
            ball = plugin.Ball.Position - new Vector3(0, Config.Physics.Radius, 0);
        }

        var toCup = new Vector2(cup.X - ball.X, cup.Z - ball.Z);
        var dist = toCup.Length();
        if (dist > GridRange || dist < 0.3f || MathF.Abs(cup.Y - ball.Y) > 4f)
            return;

        if (Vector3.DistanceSquared(ball, gridBall) > 0.0025f || Vector3.DistanceSquared(cup, gridCup) > 0.0025f ||
            gridTerritory != Plugin.ClientState.TerritoryType)
            LayOutGrid(ball, cup, toCup / dist, dist);

        FillGrid((ball.Y + cup.Y) * 0.5f);
        if (gridFilled < gridNu * gridNv)
            return; // still sampling (a few frames)

        var scale = ImGuiHelpers.GlobalScale;
        var lift = new Vector3(0, 0.03f, 0);
        var line = Pack(Cream, 0.16f);

        // The grid: a line between every two neighbouring points that are both on the green.
        for (var i = 0; i < gridNu; i++)
        {
            for (var j = 0; j < gridNv; j++)
            {
                if (!gridValid[Index(i, j)])
                    continue;
                var p = GridPoint(i, j) + lift;
                if (i + 1 < gridNu && gridValid[Index(i + 1, j)])
                    Line3D(dl, p, GridPoint(i + 1, j) + lift, line, 1f * scale);
                if (j + 1 < gridNv && gridValid[Index(i, j + 1)])
                    Line3D(dl, p, GridPoint(i, j + 1) + lift, line, 1f * scale);
            }
        }

        // The dots: one per cell, drifting downhill across it; faster and warmer the steeper it is.
        var time = (float)ImGui.GetTime();
        var calm = Config.ReducedEffects;
        for (var i = 1; i < gridNu - 1; i++)
        {
            for (var j = 1; j < gridNv - 1; j++)
            {
                if (!gridValid[Index(i, j)] || !gridValid[Index(i - 1, j)] || !gridValid[Index(i + 1, j)] ||
                    !gridValid[Index(i, j - 1)] || !gridValid[Index(i, j + 1)])
                    continue;

                // Rise per yalm along the grid's two axes; downhill is against it.
                var gu = (gridHeight[Index(i + 1, j)] - gridHeight[Index(i - 1, j)]) / (2f * gridCell);
                var gv = (gridHeight[Index(i, j + 1)] - gridHeight[Index(i, j - 1)]) / (2f * gridCell);
                var grade = MathF.Sqrt((gu * gu) + (gv * gv));
                var slope = MathF.Atan(grade) * (180f / MathF.PI);
                if (slope < 0.4f)
                    continue;

                var downhill = -((gridU * gu) + (gridV * gv)) / grade;
                var speed = Math.Clamp(0.25f + (slope * 0.15f), 0.25f, 1.6f);
                var phase = calm ? 0.5f : Frac((time * speed) + Hash(i, j));
                var offset = (phase - 0.5f) * gridCell;
                var p = GridPoint(i, j) + (downhill * offset) + new Vector3(0, (-grade * offset) + 0.04f, 0);
                if (!projector.Project(p, out var s))
                    continue;

                var alpha = calm ? 0.8f : MathF.Sin(phase * MathF.PI) * 0.9f;
                var color = slope < 1.5f ? Cream : slope < 3f ? LabelGold : WarningRed;
                dl.AddCircleFilled(s, 2.6f * scale, Rgba(0, 0, 0, DarkAlpha(0.35f) * alpha));
                dl.AddCircleFilled(s, 1.8f * scale, Pack(color, alpha));
            }
        }
    }

    /// <summary>
    /// A grid aligned with the putt: from 2 y behind the ball to 3 y past the cup, wide enough for the break.
    /// </summary>
    private void LayOutGrid(Vector3 ball, Vector3 cup, Vector2 dir, float dist)
    {
        gridBall = ball;
        gridCup = cup;
        gridTerritory = Plugin.ClientState.TerritoryType;
        gridU = new Vector3(dir.X, 0, dir.Y);
        gridV = new Vector3(-dir.Y, 0, dir.X);

        var length = dist + 5f;
        var width = MathF.Max(4f, dist * 0.5f);
        gridCell = Math.Clamp(MathF.Max(length, width) / (GridMax - 1), 0.4f, 1.5f);
        gridNu = Math.Min(GridMax, (int)MathF.Ceiling(length / gridCell) + 1);
        gridNv = Math.Min(GridMax, (int)MathF.Ceiling(width / gridCell) + 1);
        gridOrigin = ball - (gridU * 2f) - (gridV * ((gridNv - 1) * gridCell * 0.5f));
        gridFilled = 0;
    }

    private void FillGrid(float refY)
    {
        var total = gridNu * gridNv;
        if (gridFilled > total)
            return; // filled and checked for ledges
        for (var rays = 0; rays < GridRaysPerFrame && gridFilled < total; rays++, gridFilled++)
        {
            var i = gridFilled / gridNv;
            var j = gridFilled % gridNv;
            var p = gridOrigin + (gridU * (i * gridCell)) + (gridV * (j * gridCell));
            var k = Index(i, j);
            gridValid[k] = WorldCollision.FindGround(new Vector3(p.X, refY, p.Z), out var hit, 3f, 6f) &&
                           float.IsFinite(hit.Point.Y) && hit.SlopeDegrees <= GridMaxSlope;
            gridHeight[k] = gridValid[k] ? hit.Point.Y : refY;
        }

        if (gridFilled < total)
            return;

        // A big step between neighbours is a ledge, not a slope: leave both sides of it out of the dots.
        for (var i = 0; i + 1 < gridNu; i++)
        {
            for (var j = 0; j < gridNv; j++)
            {
                if (MathF.Abs(gridHeight[Index(i + 1, j)] - gridHeight[Index(i, j)]) > gridCell * 0.5f)
                    gridValid[Index(i + 1, j)] = gridValid[Index(i, j)] = false;
            }
        }

        for (var i = 0; i < gridNu; i++)
        {
            for (var j = 0; j + 1 < gridNv; j++)
            {
                if (MathF.Abs(gridHeight[Index(i, j + 1)] - gridHeight[Index(i, j)]) > gridCell * 0.5f)
                    gridValid[Index(i, j + 1)] = gridValid[Index(i, j)] = false;
            }
        }

        gridFilled = total + 1; // done (and the ledge pass doesn't run again)
    }

    private int Index(int i, int j) => (i * GridMax) + j;

    private Vector3 GridPoint(int i, int j)
    {
        var p = gridOrigin + (gridU * (i * gridCell)) + (gridV * (j * gridCell));
        p.Y = gridHeight[Index(i, j)];
        return p;
    }

    private static float Frac(float x) => x - MathF.Floor(x);

    /// <summary>A fixed 0..1 offset per cell, so the dots don't all move in step.</summary>
    private static float Hash(int i, int j) => Frac(MathF.Sin((i * 12.9898f) + (j * 78.233f)) * 43758.547f);

    // ------------------------------------------------------------------ hole intro

    /// <summary>The intro arc: grows from the tee to the pin, holds, fades (seconds).</summary>
    private const float IntroGrow = 1.2f, IntroHold = 1.6f, IntroFade = 0.9f;

    private const int IntroSegments = 48;

    private void DrawHoleIntro(ImDrawListPtr dl)
    {
        if (plugin.Feedback.HoleIntroAt is not { } at || plugin.Course.Round is not { Finished: false } ||
            plugin.Course.LiveHole is not { Tee: { } tee, Cup: { } cup })
            return;

        var age = (Environment.TickCount64 - at) / 1000f;
        if (age < 0f || age > IntroGrow + IntroHold + IntroFade)
            return;

        var grown = Config.ReducedEffects ? 1f : Math.Clamp(age / IntroGrow, 0f, 1f);
        grown = 1f - ((1f - grown) * (1f - grown));
        var alpha = age <= IntroGrow + IntroHold ? 1f : 1f - ((age - IntroGrow - IntroHold) / IntroFade);
        var dist = HorizontalDistance(tee, cup);
        var apex = Math.Clamp(dist * 0.18f, 2f, 40f);
        var scale = ImGuiHelpers.GlobalScale;
        var dark = Rgba(0, 0, 0, DarkAlpha(0.45f) * alpha);
        var gold = Pack(LabelGold, 0.95f * alpha);

        var last = IntroPoint(tee, cup, apex, 0f);
        var steps = Math.Max(1, (int)MathF.Ceiling(IntroSegments * grown));
        for (var k = 1; k <= steps; k++)
        {
            var p = IntroPoint(tee, cup, apex, MathF.Min(grown, k / (float)IntroSegments));
            Line3D(dl, last, p, dark, 4f * scale);
            Line3D(dl, last, p, gold, 2f * scale);
            last = p;
        }

        // The pin answers once the arc reaches it.
        if (grown >= 1f)
        {
            var k = Math.Clamp((age - IntroGrow) / 0.8f, 0f, 1f);
            var radius = 0.4f + (1.2f * k);
            DrawGroundRing(dl, cup, radius, 0.04f, Pack(LabelGold, alpha * (1f - k)), 2f * scale);
        }
    }

    private static Vector3 IntroPoint(Vector3 tee, Vector3 cup, float apex, float t) =>
        Vector3.Lerp(tee, cup, t) + new Vector3(0, 4f * apex * t * (1f - t), 0);
}

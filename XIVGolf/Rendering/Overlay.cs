using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using XIVGolf.Geometry;
using XIVGolf.Physics;
using static XIVGolf.Windows.Palette;

namespace XIVGolf.Rendering;

/// <summary>
/// Draws the golf game in 3D over the game world, on ImGui's background draw list. This file runs the frame and
/// fixes the draw order; the parts live in the other partial files:
/// <list type="bullet">
/// <item>Overlay.Ball.cs: the ball, its trail and texture, the landing mark, the off-screen arrows;</item>
/// <item>Overlay.Course.cs: cups and flags, checkpoints, the no-drop ring;</item>
/// <item>Overlay.Tee.cs: the teeing ground and the tee peg;</item>
/// <item>Overlay.AimGuide.cs: the aim ring and launch arrow round a resting ball;</item>
/// <item>Overlay.Club.cs: the club in your character's hands during a golf swing;</item>
/// <item>Overlay.Ground.cs: the per-frame raycast budget, contact shadows, the own-body fade;</item>
/// <item>Overlay.Primitives.cs: 3D lines, rings and loops, labels and plates, small maths;</item>
/// <item>Overlay.Picking.cs and Overlay.Inspector.cs: placing with the mouse, debug tools.</item>
/// </list>
/// </summary>
public sealed partial class Overlay
{
    private readonly Plugin plugin;
    private readonly Projector projector = new();
    private readonly WindStreaks windStreaks = new();

    /// <summary>Draws one wind strand segment on <see cref="windDrawList"/> (created once, not every frame).</summary>
    private readonly Action<Vector3, Vector3, float, float> windLine;

    private ImDrawListPtr windDrawList;

    /// <summary>True while <see cref="Draw"/> has split the draw list into its ground and label layers.</summary>
    private bool labelsSplit;

    /// <summary>Plates already drawn this frame (screen rectangles, padding included), for <see cref="DrawLabel"/>'s layout.</summary>
    private readonly System.Collections.Generic.List<(Vector2 Min, Vector2 Max)> placedLabels = new();

    /// <summary>The camera this frame (null when it can't be read): labels far from it fade a little.</summary>
    private Vector3? frameEye;

    public Overlay(Plugin plugin)
    {
        this.plugin = plugin;
        windLine = (a, b, alpha, thickness) => Line3D(windDrawList, a, b, Rgba(235, 245, 255, alpha), thickness);
    }

    /// <summary>Surface under the mouse while pick mode is on (also shown in the window).</summary>
    public SurfaceHit? PickHover { get; private set; }

    private Configuration Config => plugin.Configuration;

    public void Draw()
    {
        PickHover = null;

        if (!Plugin.ClientState.IsLoggedIn || !WorldCollision.IsAvailable)
            return;
        if (!projector.Update())
            return;

        // Two layers: ground marks (0) and labels / plates (1), merged at the end, so no ring or arc line ever runs
        // over a plate whatever order things are drawn in.
        var dl = ImGui.GetBackgroundDrawList();
        dl.ChannelsSplit(2);
        labelsSplit = true;
        try
        {
            DrawFrame(dl);
        }
        finally
        {
            labelsSplit = false;
            dl.ChannelsMerge();
        }
    }

    /// <summary>Switches to the label layer (<paramref name="on"/>) or back to the ground layer.</summary>
    private void LabelLayer(ImDrawListPtr dl, bool on)
    {
        if (labelsSplit)
            dl.ChannelsSetCurrent(on ? 1 : 0);
    }

    /// <summary>Alpha of a dark outline or shadow under a ground mark, scaled by the "ground marks contrast" setting.</summary>
    private float DarkAlpha(float alpha) => Math.Clamp(alpha * Math.Clamp(Config.GroundMarkContrast, 0.5f, 2f), 0f, 1f);

    /// <summary>
    /// One frame, in draw order (ImGui has no depth test: within a layer, later marks cover earlier ones): the debug
    /// ground marker, the course, the wind, the landing mark, the ball with its helpers, the off-screen arrows, then
    /// mouse picking or the surface inspector.
    /// </summary>
    private void DrawFrame(ImDrawListPtr dl)
    {
        var playerPos = Plugin.ObjectTable.LocalPlayer?.Position;
        ResetRaycastBudget();

        if (Config.DebugMode && Config.ShowGroundUnderPlayer && playerPos is { } feet)
            DrawGroundUnderPlayer(dl, feet);

        // Null when the camera position can't be read: occlusion tests and camera-facing orientation are then skipped.
        Vector3? camera = WorldCollision.TryGetCameraPosition(out var cameraPos) ? cameraPos : (Vector3?)null;
        frameEye = camera;
        placedLabels.Clear();
        UpdateBodyMask(camera);

        // The course first: under the ball, and it tells whether the ball rests on the tee before the first stroke
        // (DrawBall then puts it on a peg).
        var teePeg = DrawCourse(dl, camera, playerPos);
        DrawGreenGrid(dl);
        DrawHoleIntro(dl);

        if (Config.ShowWindStreaks && playerPos is { } center)
        {
            windStreaks.Update(ImGui.GetIO().DeltaTime, center, plugin.Course.Wind.Velocity, Config.WindStreakDensity);
            windDrawList = dl;
            windStreaks.Draw(windLine);
        }

        var ball = plugin.Ball;
        BallSnapshot snap = default;
        var showBall = false;
        lock (ball.Sync)
        {
            if (ball.IsPlaced && ball.Territory == Plugin.ClientState.TerritoryType)
            {
                snap = BallSnapshot.From(ball, Config.ShowTrail, ref trailBuffer);
                showBall = true;
            }

            TrackLanding(ball);
        }

        DrawLandingMark(dl);
        // (No "CARRY / ROLL" plate by the ball: the shot HUD's summary says it.)
        DrawNewLieMark(dl);

        if (showBall)
        {
            DrawBall(dl, snap, playerPos, camera, teePeg);

            var fb = Config.Feedback;
            if (fb.ShowBallArrow && snap.State != BallState.InHole &&
                (!fb.BallArrowOnlyInRound || plugin.Course.Round is { Finished: false }))
                DrawBallArrow(dl, snap.Position, snap.State is BallState.Flying or BallState.Rolling, playerPos);
        }

        DrawClub(dl, camera);

        // Arrow to the pin of the hole in play (game or test) when it's off-screen.
        if (Config.Feedback.ShowPinArrow && plugin.Course.Round is { Finished: false } && plugin.Course.LiveHole?.Cup is { } pin)
            DrawEdgeArrow(dl, pin + new Vector3(0, 1.2f, 0), Pack(PinArrowRed, 0.95f), pinArrowLabel, playerPos);

        if (plugin.PickMode)
        {
            DrawPickMode(dl);
        }
        else
        {
            leftWasDown = true;
            rightWasDown = true;
        }

        // Debug: what the surface under the mouse is (pick mode shows its own label there instead).
        if (InspectSurface && Config.DebugMode && !plugin.PickMode)
            DrawSurfaceInspector(dl, playerPos);
    }
}

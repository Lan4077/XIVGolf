using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using XIVGolf.Course;
using XIVGolf.Physics;
using XIVGolf.Windows;
using static XIVGolf.Windows.Palette;

namespace XIVGolf.Rendering;

/// <summary>
/// Golf markers on the game's minimap (the <c>_NaviMap</c> addon): the ball, the checkpoints of the hole, the cup's
/// flag (on the rim when it's off the map) and the predicted shot (a dotted flight path with a landing target; no
/// text on the minimap). Drawn in a click-through ImGui window laid exactly over the addon.
///
/// Reading the minimap (addon position/scale, the rotating map node, the zoom image node, the north-lock checkbox, the
/// map's size factor) and the world → minimap maths are ported from the MiniMappingway plugin by JayceOfSpades
/// (https://github.com/jaycewhite/MiniMappingway, Manager/NaviMapManager.cs, Utility/MarkerUtility.cs,
/// Windows/NaviMapWindow.cs), updated for Dalamud API 15 / current FFXIVClientStructs. Thanks!
/// </summary>
public sealed unsafe class MiniMap
{
    /// <summary>Unscaled size of the _NaviMap addon, pixels (MiniMappingway).</summary>
    private const float NaviMapSize = 218f;

    /// <summary>Radius of the round map as a fraction of the addon's size (MiniMappingway's clamp radius).</summary>
    private const float MapRadiusFraction = 0.315f;

    /// <summary>The map's pivot sits this far (unscaled pixels) above the addon's centre (MiniMappingway).</summary>
    private const float PivotLift = 5f;

    // Node ids in _NaviMap (MiniMappingway): the rotating map, the component holding the zoomed map image and the image
    // inside it, the north-lock checkbox.
    private const uint RotationNodeId = 8;
    private const uint ZoomComponentNodeId = 18;
    private const uint ZoomImageNodeId = 6;
    private const uint LockNodeId = 4;

    /// <summary>A putt (launch angle below this) has no flight: only a dotted aim line is shown.</summary>
    private const float PuttLoft = 2f;

    /// <summary>Carries shorter than this get no landing target.</summary>
    private const float MinCarry = 1f;

    private const ImGuiWindowFlags WindowFlags =
        ImGuiWindowFlags.NoInputs | ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground |
        ImGuiWindowFlags.NoBringToFrontOnFocus | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav |
        ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoDocking;

    /// <summary>Power steps marked on the idle "range finder" path (100% is its landing target).</summary>
    private static readonly float[] TickPowers = { 0.25f, 0.5f, 0.75f };

    private readonly Plugin plugin;

    // ---- minimap state, read every frame

    /// <summary>The minimap's nodes weren't where expected (logged once); markers are skipped while that lasts.</summary>
    private bool layoutWarned;

    private float naviScale = 1f;
    private float zoom = 1f;
    private float rotation;
    private bool northLocked = true;
    private float sizeFactor = 1f;
    private uint sizeFactorMapId = uint.MaxValue;

    /// <summary>Top-left of the addon on screen and its size, pixels.</summary>
    private Vector2 mapPos;

    private float mapSize;

    /// <summary>Screen position of the player on the minimap (its pivot), the round map's radius, and yalms → pixels.</summary>
    private Vector2 center;

    private float radius;
    private float pxPerYalm;
    private float rotCos = 1f;
    private float rotSin;
    private Vector3 player;

    /// <summary>Size unit for the markers: the addon's own scale.</summary>
    private float unit = 1f;

    // ---- prediction cache (recomputed only when its rounded inputs change)

    private readonly record struct PredictionKey(int Bearing, int Loft, int Power, int Spin, int WindX, int WindZ, int Physics, bool Idle);

    private PredictionKey? predictionKey;
    private readonly List<Vector3> path = new();
    private readonly List<Vector3> scratch = new();
    private float carry;

    /// <summary>Idle mode: landing points (relative to the ball) of the <see cref="TickPowers"/> shots; NaN = none.</summary>
    private readonly Vector3[] ticks = new Vector3[3];

    // ---- per-frame buffers

    private readonly List<Vector2> screenPath = new();
    private readonly List<Vector2> dotPoints = new();
    private readonly List<uint> dotColors = new();

    public MiniMap(Plugin plugin)
    {
        this.plugin = plugin;
        for (var i = 0; i < ticks.Length; i++)
            ticks[i] = new Vector3(float.NaN);
    }

    private Configuration Config => plugin.Configuration;

    public void Draw()
    {
        if (!Config.ShowMiniMapMarkers || !Plugin.ClientState.IsLoggedIn || GameBusy())
            return;

        var ball = plugin.Ball;
        Vector3 ballPos;
        BallState state;
        Vector3 wind;
        lock (ball.Sync)
        {
            if (!ball.IsPlaced || ball.Territory != Plugin.ClientState.TerritoryType)
                return;
            ballPos = ball.Position;
            state = ball.State;
            wind = ball.Wind;
        }

        if (Plugin.ObjectTable.LocalPlayer?.Position is not { } me)
            return;
        player = me;

        if (!ReadNaviMap())
            return;

        ImGuiHelpers.ForceNextWindowMainViewport();
        ImGui.SetNextWindowPos(mapPos);
        ImGui.SetNextWindowSize(new Vector2(mapSize, mapSize));
        using (ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, Vector2.Zero))
        using (ImRaii.PushStyle(ImGuiStyleVar.WindowBorderSize, 0f))
        using (ImRaii.PushStyle(ImGuiStyleVar.WindowMinSize, Vector2.One))
        {
            try
            {
                if (ImGui.Begin("##XIVGolfMiniMap", WindowFlags))
                    DrawMarkers(ImGui.GetWindowDrawList(), ballPos, state, wind);
            }
            finally
            {
                ImGui.End();
            }
        }
    }

    /// <summary>Loading screens, cutscenes, group pose, or the game's UI hidden (Scroll Lock, etc.).</summary>
    private static bool GameBusy()
    {
        var c = Plugin.Condition;
        return c[ConditionFlag.BetweenAreas] || c[ConditionFlag.BetweenAreas51] ||
               c[ConditionFlag.OccupiedInCutSceneEvent] || c[ConditionFlag.WatchingCutscene] ||
               c[ConditionFlag.WatchingCutscene78] || Plugin.ClientState.IsGPosing ||
               Plugin.GameGui.GameUiHidden || Plugin.GameGui.GetAddonByName("FadeMiddle").IsVisible;
    }

    // ------------------------------------------------------------------ reading the minimap (after MiniMappingway)

    /// <summary>Reads the minimap addon's placement, scale, zoom and rotation. False when it isn't shown.</summary>
    private bool ReadNaviMap()
    {
        var addon = Plugin.GameGui.GetAddonByName<AtkUnitBase>("_NaviMap");
        if (addon == null || addon->UldManager.LoadedState != AtkLoadState.Loaded)
            return false;
        if (!addon->IsVisible || addon->VisibilityFlags != 0)
            return false;

        naviScale = addon->Scale;
        if (!(naviScale > 0.05f) || !float.IsFinite(naviScale))
            return false;

        // The map turns with the camera unless "lock north" is ticked: then the map node's rotation doesn't apply.
        // (FFXIVClientStructs now names that checkbox; MiniMappingway's node 4 is the fallback.)
        var lockBox = ((FFXIVClientStructs.FFXIV.Client.UI.AddonNaviMap*)addon)->LockNorthCheckbox;
        if (lockBox != null)
        {
            northLocked = ((AtkComponentButton*)lockBox)->IsChecked;
        }
        else
        {
            var lockNode = addon->GetNodeById(LockNodeId);
            var lockComponent = lockNode != null ? lockNode->GetComponent() : null;
            northLocked = lockComponent != null && ((AtkComponentButton*)lockComponent)->IsChecked;
        }

        // The rotating map and the zoomed map image (a component node holding an image node). If the addon's layout
        // isn't what we expect (a game update moved the nodes), markers would land in the wrong places: skip them.
        var rotationNode = addon->GetNodeById(RotationNodeId);
        var zoomNode = addon->GetNodeById(ZoomComponentNodeId);
        var zoomComponent = zoomNode != null && (ushort)zoomNode->Type >= 1000 ? zoomNode->GetComponent() : null;
        var zoomImage = zoomComponent != null ? zoomComponent->GetImageNodeById(ZoomImageNodeId) : null;
        if (rotationNode == null || zoomImage == null || zoomImage->AtkResNode.Type != NodeType.Image)
        {
            if (!layoutWarned)
            {
                layoutWarned = true;
                Plugin.Log.Warning($"Minimap layout not as expected (rotation node {RotationNodeId}: {(rotationNode != null ? "ok" : "missing")}, " +
                                   $"zoom image {ZoomComponentNodeId}/{ZoomImageNodeId}: {(zoomImage != null ? "ok" : "missing")}); minimap markers are off.");
            }

            return false;
        }

        if (float.IsFinite(rotationNode->Rotation))
            rotation = rotationNode->Rotation;

        // Zoom: the scale of the map image inside the map component.
        if (zoomImage->AtkResNode.ScaleX > 0.01f && float.IsFinite(zoomImage->AtkResNode.ScaleX))
            zoom = zoomImage->AtkResNode.ScaleX;

        UpdateSizeFactor();

        mapSize = NaviMapSize * naviScale;
        mapPos = ImGuiHelpers.MainViewport.Pos + new Vector2(addon->X, addon->Y);
        center = mapPos + new Vector2(mapSize * 0.5f, (mapSize * 0.5f) - (PivotLift * naviScale));
        radius = mapSize * MapRadiusFraction;
        pxPerYalm = sizeFactor * naviScale * zoom;
        unit = Math.Clamp(naviScale, 0.5f, 4f);

        var angle = northLocked ? 0f : rotation;
        rotCos = MathF.Cos(angle);
        rotSin = MathF.Sin(angle);
        return pxPerYalm > 1e-4f && float.IsFinite(pxPerYalm);
    }

    /// <summary>The current map's size factor (Map sheet SizeFactor / 100), looked up again when the map changes.</summary>
    private void UpdateSizeFactor()
    {
        var agent = AgentMap.Instance();
        if (agent == null)
            return;

        var mapId = agent->CurrentMapId;
        if (mapId == sizeFactorMapId)
            return;

        sizeFactorMapId = mapId;
        var factor = 0f;
        var row = Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Map>().GetRowOrDefault(mapId);
        if (row is { } map && map.SizeFactor > 0)
            factor = map.SizeFactor / 100f;
        else if (agent->CurrentMapSizeFactor > 0)
            factor = agent->CurrentMapSizeFactor / 100f;
        sizeFactor = factor > 0f ? factor : 1f;
    }

    /// <summary>
    /// World → minimap screen position: offset from the player (X east, Z south) in pixels, turned with the map when
    /// it isn't locked to north (MiniMappingway's CalculateCirclePosition / RotateForMiniMap).
    /// </summary>
    private Vector2 ToMap(Vector3 world)
    {
        var p = new Vector2(world.X - player.X, world.Z - player.Z) * pxPerYalm;
        return center + new Vector2((rotCos * p.X) - (rotSin * p.Y), (rotSin * p.X) + (rotCos * p.Y));
    }

    /// <summary>The point is on the round map, at least <paramref name="margin"/> pixels inside its rim.</summary>
    private bool OnMap(Vector2 p, float margin)
    {
        var r = MathF.Max(radius - margin, 0f);
        return Vector2.DistanceSquared(p, center) <= r * r;
    }

    // ------------------------------------------------------------------ markers

    private void DrawMarkers(ImDrawListPtr dl, Vector3 ballPos, BallState state, Vector3 wind)
    {
        var time = (float)(ImGui.GetTime() % 3600.0);
        var course = plugin.Course;
        var live = course.LiveHole;
        var cup = live?.Cup;

        // The predicted shot, under everything else.
        if (state == BallState.Resting)
            DrawPrediction(dl, ballPos, wind, cup, time);

        if (live != null)
        {
            var round = course.Round;
            var playing = round is { Finished: false } r && ReferenceEquals(course.Hole(r.HoleIndex), live);
            for (var c = 0; c < live.Checkpoints.Count; c++)
            {
                var reached = playing && round!.Reached.Contains(c);
                var isReturn = playing && round!.LastCheckpoint == c;
                DrawCheckpoint(dl, live.Checkpoints[c], reached, isReturn);
            }
        }

        if (cup is { } pin)
            DrawCup(dl, pin, time);

        if (state != BallState.InHole)
            DrawBall(dl, ballPos, state is BallState.Flying or BallState.Rolling, time);
    }

    private void DrawBall(ImDrawListPtr dl, Vector3 ballPos, bool moving, float time)
    {
        var u = unit;
        var p = ToMap(ballPos);
        var inset = 3.5f * u;
        var onMap = OnMap(p, inset);
        if (!onMap)
            p = ClampToRim(p, inset);

        if (moving)
        {
            // A soft ring widening out from the ball while it flies or rolls.
            var t = (time * 1.4f) % 1f;
            var ringR = (3f + (5f * t)) * u;
            if (OnMap(p, ringR))
                dl.AddCircle(p, ringR, Rgba(255, 255, 255, 0.55f * (1f - t) * (1f - t)), 20, 1.2f * u);
        }

        var pulse = moving ? 1f + (0.12f * MathF.Sin(time * 9f)) : 1f;
        var alpha = onMap ? 1f : 0.75f;
        dl.AddCircleFilled(p, 4.1f * u * pulse, Pack(MarkerDark, 0.85f * alpha), 16);
        dl.AddCircleFilled(p, 2.9f * u * pulse, Rgba(255, 255, 255, alpha), 16);
    }

    private void DrawCheckpoint(ImDrawListPtr dl, CheckpointData cp, bool reached, bool isReturn)
    {
        var u = unit;
        var p = ToMap(cp.Position);
        var r = 3.4f * u;
        if (!OnMap(p, r + (1.5f * u)))
            return;

        var rgb = isReturn ? CheckpointReturn : reached ? CheckpointReached : CheckpointOpen;

        // Its activation area, faintly, while it can still be reached (only when it fits on the map): a circle, or a
        // rectangle turned with the map like everything else.
        if (!reached)
        {
            if (cp.Shape == CheckpointShape.Rectangle)
            {
                if (cp.ExtentXZ * pxPerYalm > r * 2f)
                {
                    Span<Vector3> corners = stackalloc Vector3[4];
                    cp.CornersXZ(corners);
                    var q0 = ToMap(corners[0]);
                    var q1 = ToMap(corners[1]);
                    var q2 = ToMap(corners[2]);
                    var q3 = ToMap(corners[3]);
                    if (OnMap(q0, 1f) && OnMap(q1, 1f) && OnMap(q2, 1f) && OnMap(q3, 1f))
                        dl.AddQuad(q0, q1, q2, q3, Pack(CheckpointOpen, 0.22f), 1f * u);
                }
            }
            else
            {
                var area = cp.Radius * pxPerYalm;
                if (area > r * 2f && OnMap(p, area + 1f))
                    dl.AddCircle(p, area, Pack(CheckpointOpen, 0.22f), 40, 1f * u);
            }
        }

        dl.AddCircleFilled(p, r + (1.3f * u), Pack(MarkerDark, 0.8f), 16);
        dl.AddCircleFilled(p, r, Pack(rgb, reached ? 0.95f : 0.35f), 16);
        dl.AddCircle(p, r, Pack(rgb, 1f), 16, 1.4f * u);

        if (reached && !isReturn)
        {
            // A small white check mark.
            var mid = p + new Vector2(-0.4f * u, 1.3f * u);
            var white = Rgba(255, 255, 255, 1f);
            dl.AddLine(p + new Vector2(-1.9f * u, -0.1f * u), mid, white, 1.2f * u);
            dl.AddLine(mid, p + new Vector2(2f * u, -1.8f * u), white, 1.2f * u);
        }
        else if (isReturn)
        {
            dl.AddCircleFilled(p, 1.3f * u, Rgba(255, 255, 255, 0.95f), 10);
        }
    }

    /// <summary>The cup's flag; on the rim (like the game's quest markers) with a pointer when it's off the map.</summary>
    private void DrawCup(ImDrawListPtr dl, Vector3 cup, float time)
    {
        var u = unit;
        var p = ToMap(cup);
        var poleTop = p - new Vector2(0, 13f * u);
        if (OnMap(p, 3f * u) && OnMap(poleTop + new Vector2(4f * u, 0), 1f * u))
        {
            DrawFlagIcon(dl, p, u, time, 1f);
            return;
        }

        // Off the map: a dark bubble on the rim holding a small flag, and a red pointer towards the pin.
        var d = p - center;
        var dir = d.LengthSquared() > 1e-6f ? Vector2.Normalize(d) : new Vector2(0, -1);
        var side = new Vector2(-dir.Y, dir.X);
        var bubble = center + (dir * (radius - (10f * u)));
        var tip = center + (dir * (radius - (0.5f * u)));
        var b1 = center + (dir * (radius - (5f * u))) + (side * 3.6f * u);
        var b2 = center + (dir * (radius - (5f * u))) - (side * 3.6f * u);

        var dark = Pack(MarkerDark, 0.85f);
        dl.AddTriangle(tip, b1, b2, dark, 2.2f * u);
        dl.AddTriangleFilled(tip, b1, b2, Pack(FlagRed, 1f));
        dl.AddCircleFilled(bubble, 6.2f * u, Pack(MarkerDark, 0.78f), 20);
        dl.AddCircle(bubble, 6.2f * u, Pack(FlagRed, 0.9f), 20, 1.2f * u);
        DrawFlagIcon(dl, bubble + new Vector2(-1.2f * u, 4f * u), 0.62f * u, time, 1f);
    }

    /// <summary>
    /// A golf flag: a white pole with a red, gently waving pennant, all outlined dark. <paramref name="foot"/> is where
    /// the pole stands; <paramref name="u"/> is its size unit (the pole is 13 units tall).
    /// </summary>
    private static void DrawFlagIcon(ImDrawListPtr dl, Vector2 foot, float u, float time, float alpha)
    {
        var top = foot - new Vector2(0, 13f * u);
        var wave = MathF.Sin(time * 3.2f) * 0.6f * u;
        var hoistLow = top + new Vector2(0, 5.8f * u);
        var fly = top + new Vector2(8.5f * u, (2.9f * u) + wave);

        var dark = Pack(MarkerDark, 0.85f * alpha);

        // Cup at the foot.
        dl.AddCircleFilled(foot, 2.3f * u, dark, 12);
        dl.AddCircleFilled(foot, 1.2f * u, Pack(PoleWhite, 0.9f * alpha), 10);

        // Pole.
        dl.AddLine(foot, top - new Vector2(0, 0.8f * u), dark, 3.2f * u);
        dl.AddLine(foot, top, Pack(PoleWhite, alpha), 1.4f * u);

        // Pennant (outline first: its stroke shows round the fill).
        dl.AddTriangle(top, fly, hoistLow, dark, 2.4f * u);
        dl.AddTriangleFilled(top, fly, hoistLow, Pack(FlagRed, alpha));
    }

    // ------------------------------------------------------------------ predicted shot

    private void DrawPrediction(ImDrawListPtr dl, Vector3 ballPos, Vector3 wind, Vector3? cup, float time)
    {
        var address = plugin.Address();
        if (!address.BallReady)
            return;

        var shotWindow = plugin.ShotWindow;
        var powerKnown = shotWindow.PowerSweepActive || shotWindow.PowerLocked;
        var power = powerKnown ? Math.Clamp(shotWindow.LivePower, 0f, 1f) : shotWindow.PowerScale;
        var spin = shotWindow.SpinSweepActive ? Math.Clamp(shotWindow.LiveSpin, -1f, 1f) : 0f;
        var bearing = address.Bearing;
        var loft = Math.Clamp(Config.AimLoft, 0f, 89f);
        var alpha = address.CanHit ? 1f : 0.5f;
        var u = unit;

        // Whole degrees, as in the aim guide and the shot window.
        const bool onLine = false; // no "on line" aid

        if (loft < PuttLoft)
        {
            // A putt: no flight, just a dotted aim line running off the map.
            path.Clear();
            path.Add(Vector3.Zero);
            path.Add(Ball.LaunchDirection(bearing, 0f) * (radius * 1.2f / pxPerYalm));
            predictionKey = null;
            DrawDottedPath(dl, ballPos, powerKnown, power, alpha * 0.8f, time);
            return;
        }

        UpdatePrediction(bearing, loft, power, spin, wind, !powerKnown);
        if (path.Count < 2)
            return;

        DrawDottedPath(dl, ballPos, powerKnown, power, alpha, time);

        // Range-finder ticks at 25 / 50 / 75% power while no power is chosen yet.
        if (!powerKnown)
        {
            for (var i = 0; i < ticks.Length; i++)
            {
                if (float.IsNaN(ticks[i].X))
                    continue;
                var tp = ToMap(ballPos + ticks[i]);
                if (!OnMap(tp, 3f * u))
                    continue;
                var along = tp - ToMap(ballPos);
                along = along.LengthSquared() > 1e-6f ? Vector2.Normalize(along) : new Vector2(0, -1);
                var across = new Vector2(-along.Y, along.X) * (2.8f * u);
                dl.AddLine(tp - across, tp + across, Pack(MarkerDark, 0.8f * alpha), 3f * u);
                dl.AddLine(tp - across, tp + across, Pack(Cream, 0.9f * alpha), 1.3f * u);
            }
        }

        if (carry < MinCarry)
            return;

        // Landing target: a ring with a centre dot.
        var landing = ToMap(ballPos + path[^1]);
        var endRgb = onLine ? OnLineGold : powerKnown ? ShotWindow.PowerRgb(power) : Cream;
        var ringR = 3.8f * u;
        if (OnMap(landing, ringR + (1f * u)))
        {
            dl.AddCircle(landing, ringR, Pack(MarkerDark, 0.85f * alpha), 20, 3f * u);
            dl.AddCircle(landing, ringR, Pack(endRgb, alpha), 20, 1.4f * u);
            dl.AddCircleFilled(landing, 1.1f * u, Pack(endRgb, alpha), 8);
        }
    }

    /// <summary>Re-simulates the shot only when its (rounded) inputs change.</summary>
    private void UpdatePrediction(float bearing, float loft, float power, float spin, Vector3 wind, bool idle)
    {
        var s = Config.Physics;
        var physics = HashCode.Combine(
            HashCode.Combine(s.Gravity, s.AirDrag, s.SpinPerDegree, s.SpinPeakAngle, s.MaxSpinRpm, s.MaxSideSpinRpm, s.SpinDecay),
            HashCode.Combine(s.MagnusStrength, s.MaxLiftCoefficient, s.MaxLaunchSpeed));
        var key = new PredictionKey(
            (int)MathF.Round(bearing * 2f),
            (int)MathF.Round(loft * 2f),
            (int)MathF.Round(power * 200f),
            (int)MathF.Round(spin * 100f),
            (int)MathF.Round(wind.X * 10f),
            (int)MathF.Round(wind.Z * 10f),
            physics,
            idle);
        if (predictionKey is { } old && old == key)
            return;
        predictionKey = key;

        // Simulate the rounded values, so the same key always gives the same path.
        var b = key.Bearing / 2f;
        var l = key.Loft / 2f;
        var p = key.Power / 200f;
        var sp = key.Spin / 100f;
        var w = new Vector3(key.WindX / 10f, 0f, key.WindZ / 10f);
        carry = TrajectoryPredictor.Simulate(b, l, p, sp, w, s, path);

        for (var i = 0; i < ticks.Length; i++)
        {
            ticks[i] = new Vector3(float.NaN);
            if (!idle)
                continue;
            var tickCarry = TrajectoryPredictor.Simulate(b, l, TickPowers[i], 0f, w, s, scratch);
            if (tickCarry >= MinCarry && scratch.Count > 1)
                ticks[i] = scratch[^1];
        }
    }

    /// <summary>
    /// The path as evenly spaced dots flowing away from the ball, each with a dark outline: the power gradient from 0 at
    /// the ball to the chosen power at the landing when power is known, cream otherwise. Dots off the map are skipped.
    /// </summary>
    private void DrawDottedPath(ImDrawListPtr dl, Vector3 ballPos, bool powerKnown, float power, float alpha, float time)
    {
        var u = unit;
        screenPath.Clear();
        foreach (var p in path)
            screenPath.Add(ToMap(ballPos + p));

        var total = 0f;
        for (var i = 1; i < screenPath.Count; i++)
            total += Vector2.Distance(screenPath[i - 1], screenPath[i]);
        if (total < 1f)
            return;

        var gap = 4.6f * u;
        var phase = (time * 9f * u) % gap;
        var dotR = 1.25f * u;
        var margin = dotR + (0.8f * u);

        dotPoints.Clear();
        dotColors.Clear();
        var segment = 1;
        var segStart = 0f;
        var segLen = Vector2.Distance(screenPath[0], screenPath[1]);
        for (var dist = phase + (gap * 0.5f); dist < total; dist += gap)
        {
            while (segment < screenPath.Count - 1 && dist > segStart + segLen)
            {
                segStart += segLen;
                segment++;
                segLen = Vector2.Distance(screenPath[segment - 1], screenPath[segment]);
            }

            var t = segLen > 1e-5f ? Math.Clamp((dist - segStart) / segLen, 0f, 1f) : 0f;
            var q = Vector2.Lerp(screenPath[segment - 1], screenPath[segment], t);
            if (!OnMap(q, margin))
                continue;

            var f = dist / total;
            var rgb = powerKnown ? ShotWindow.PowerRgb(f * power) : Cream;

            // Fade in just off the ball so the first dots don't sit on it.
            var near = Math.Clamp((dist - (4f * u)) / (4f * u), 0f, 1f);
            dotPoints.Add(q);
            dotColors.Add(Pack(rgb, alpha * (0.35f + (0.65f * near)) * (powerKnown ? 1f : 0.85f)));
        }

        var dark = Pack(MarkerDark, 0.7f * alpha);
        for (var i = 0; i < dotPoints.Count; i++)
            dl.AddCircleFilled(dotPoints[i], dotR + (0.9f * u), dark, 10);
        for (var i = 0; i < dotPoints.Count; i++)
            dl.AddCircleFilled(dotPoints[i], dotR, dotColors[i], 10);
    }

    // ------------------------------------------------------------------ helpers

    private Vector2 ClampToRim(Vector2 p, float inset)
    {
        var d = p - center;
        var len = d.Length();
        var r = MathF.Max(radius - inset, 0f);
        return len > r && len > 1e-6f ? center + (d * (r / len)) : p;
    }
}

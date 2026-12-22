using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using XIVGolf.Course;
using XIVGolf.Geometry;
using XIVGolf.Physics;

namespace XIVGolf.Windows;

/// <summary>Developer tabs: debug tools (ball placement, manual shot, telemetry), physics, display, rules.</summary>
public sealed partial class SettingsWindow
{
    private static readonly (string Name, float Loft, float Power)[] LoftPresets =
    {
        ("Putt", 0f, 5f),
        ("Chip", 45f, 20f),
        ("Iron", 25f, 60f),
        ("Drive", 12f, 100f),
    };

    /// <summary>Fine power steps (percent) for the manual shot.</summary>
    private static readonly float[] PowerSteps = { -1f, -0.1f, 0.1f, 1f };

    private Vector3 manualPos;

    private void DrawDebugToolsTab()
    {
        if (!WorldCollision.IsAvailable || !Plugin.ClientState.IsLoggedIn)
        {
            ImGui.TextColored(Ui.Bad, "World collision is not available (not logged in or zone still loading).");
            return;
        }

        // One raycast per frame through the cursor, with an info plate next to it (not saved; debug mode only).
        var inspect = plugin.Overlay.InspectSurface;
        if (ImGui.Checkbox("Inspect surface under mouse", ref inspect))
            plugin.Overlay.InspectSurface = inspect;
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Surface info at the cursor");
        ImGui.Spacing();

        var inGame = CourseMgr.Game != null;
        ImGui.TextColored(inGame ? Ui.Bad : Ui.Dim, inGame ? "Ball tools are off during a game." : "Moving the ball here doesn't count as a stroke or penalty.");
        using (ImRaii.Disabled(inGame))
        {
            DrawPlacement();
            ImGui.Spacing();
            if (ImGui.CollapsingHeader("Manual shot (no aiming by position)"))
                DrawShotSetup();
        }

        ImGui.Spacing();
        DrawTelemetry();
    }

    private void DrawPlacement()
    {
        Ui.Section("Ball");

        if (ImGui.Button("Ball at my feet"))
            plugin.PlaceBallAtPlayer();

        ImGui.SameLine();
        var pickingBall = plugin.PickMode && plugin.PickTarget == PickTarget.Ball;
        // Picking is an active state: gold, like the editor's pick buttons.
        if (Ui.SelectableButton(pickingBall ? "Click the ground... (cancel)" : "Place with mouse", pickingBall))
        {
            if (pickingBall)
                plugin.PickMode = false;
            else
                plugin.StartPick(PickTarget.Ball);
        }

        using (ImRaii.Disabled(!Ball.IsPlaced))
        {
            ImGui.SameLine();
            if (ImGui.Button("Back to last lie"))
                Ball.ReturnToLastLie();
            ImGui.SameLine();
            if (ImGui.Button("Remove"))
                Ball.Remove();
        }

        ImGui.SetNextItemWidth(Ui.Px(260f));
        ImGui.InputFloat3("##ballxyz", ref manualPos, 0f, 0f, "%.3f");
        ImGui.SameLine();
        if (ImGui.Button("Ball at X/Y/Z"))
            plugin.PlaceBall(manualPos, Config.SnapBallToGround);
        ImGui.SameLine();
        if (Ui.SmallButton("me") && plugin.PlayerPosition is { } me)
            manualPos = me;

        var snap = Config.SnapBallToGround;
        if (ImGui.Checkbox("Drop onto the ground below X/Y/Z (off = start there and fall)", ref snap))
        {
            Config.SnapBallToGround = snap;
            Config.Save();
        }

        if (plugin.PickMode && plugin.Overlay.PickHover is { } h)
            ImGui.TextDisabled(Ui.Inv($"Under cursor: {Plugin.Fmt(h.Point)}  ({h.ColliderType}, slope {h.SlopeDegrees:F1}°)"));
    }

    private void DrawShotSetup()
    {
        Ui.Section("Shot");
        var changed = false;

        // Direction
        var bearing = Config.AimBearing;
        ImGui.SetNextItemWidth(ItemWidth);
        if (ImGui.SliderFloat("Direction", ref bearing, 0f, 360f, "%.0f°"))
        {
            Config.AimBearing = bearing % 360f;
            changed = true;
        }

        ImGui.SameLine();
        ImGui.TextColored(Ui.Dim, Ui.Compass(Config.AimBearing));

        if (Ui.SmallButton("-5°"))
        {
            Config.AimBearing = (Config.AimBearing + 355f) % 360f;
            changed = true;
        }

        ImGui.SameLine();
        if (Ui.SmallButton("-1°"))
        {
            Config.AimBearing = (Config.AimBearing + 359f) % 360f;
            changed = true;
        }

        ImGui.SameLine();
        if (Ui.SmallButton("+1°"))
        {
            Config.AimBearing = (Config.AimBearing + 1f) % 360f;
            changed = true;
        }

        ImGui.SameLine();
        if (Ui.SmallButton("+5°"))
        {
            Config.AimBearing = (Config.AimBearing + 5f) % 360f;
            changed = true;
        }

        ImGui.SameLine();
        if (Ui.SmallButton("Camera"))
            plugin.AimWithCamera();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Aim with camera");

        ImGui.SameLine();
        if (Ui.SmallButton("Facing"))
            plugin.AimWithFacing();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Aim with facing");

        // Loft
        var loft = Config.AimLoft;
        ImGui.SetNextItemWidth(ItemWidth);
        if (ImGui.SliderFloat("Launch angle", ref loft, 0f, 80f, "%.0f°"))
        {
            Config.AimLoft = loft;
            changed = true;
        }

        // Power
        var power = Config.AimPowerPercent;
        ImGui.SetNextItemWidth(ItemWidth);
        if (ImGui.SliderFloat("Power", ref power, 0f, 100f, "%.1f%%"))
        {
            Config.AimPowerPercent = power;
            changed = true;
        }

        foreach (var step in PowerSteps)
        {
            if (Ui.SmallButton(step > 0 ? Ui.Inv($"+{step:0.#}%") : Ui.Inv($"{step:0.#}%")))
            {
                Config.AimPowerPercent = Math.Clamp(MathF.Round((Config.AimPowerPercent + step) * 10f) / 10f, 0f, 100f);
                changed = true;
            }

            ImGui.SameLine();
        }

        ImGui.TextColored(Ui.Dim, Ui.Inv($"{Config.AimPowerPercent / 100f * Config.Physics.MaxLaunchSpeed:F2} y/s, {Config.Physics.SpinRpmFor(Config.AimLoft, Config.AimPowerPercent / 100f):F0} rpm spin"));

        foreach (var preset in LoftPresets)
        {
            if (Ui.SmallButton(Ui.Inv($"{preset.Name} ({preset.Loft:F0}°, {preset.Power:F0}%)")))
            {
                Config.AimLoft = preset.Loft;
                Config.AimPowerPercent = preset.Power;
                changed = true;
            }

            ImGui.SameLine();
        }

        ImGui.NewLine();

        if (changed)
            Config.Save();

        // Hit
        BallState state;
        lock (Ball.Sync)
            state = Ball.State;
        var canHit = state == BallState.Resting;
        ImGui.Spacing();
        using (ImRaii.Disabled(!canHit))
        using (ImRaii.PushColor(ImGuiCol.Button, new Vector4(0.15f, 0.55f, 0.2f, 1f)))
        {
            if (ImGui.Button("HIT", new Vector2(Ui.Px(120f), Ui.Px(36f))))
                plugin.HitBall();
        }

        ImGui.SameLine();
        ImGui.TextColored(Ui.Dim, state switch
        {
            BallState.None => "Place a ball first.",
            BallState.Resting => "Ready.",
            _ => "Ball is moving...",
        });

        if (state is BallState.Rolling or BallState.Flying)
        {
            ImGui.SameLine();
            if (Ui.SmallButton("Stop ball"))
                Ball.Stop();
        }
    }

    private void DrawTelemetry()
    {
        BallState state;
        Vector3 pos, vel, normal, lie;
        bool contact;
        string surface;
        ShotStats? shot;
        float spinRpm;
        lock (Ball.Sync)
        {
            if (!Ball.IsPlaced)
                return;
            spinRpm = Ball.SpinRpm;
            state = Ball.State;
            pos = Ball.Position;
            vel = Ball.Velocity;
            contact = Ball.HasContact;
            normal = Ball.ContactNormal;
            lie = Ball.LastLie;
            surface = contact ? Ui.Inv($"{Ball.ContactSurface.Kind} (id {Ball.ContactSurface.SurfaceId}), {Ball.ContactCollider}, material 0x{Ball.ContactMaterial:X}") : "-";
            shot = Ball.Shot;
        }

        Ui.Section("Ball state");
        ImGui.Text(Ui.Inv($"State     {state}"));
        ImGui.Text(Ui.Inv($"Position  X {pos.X,9:F3}   Y {pos.Y,9:F3}   Z {pos.Z,9:F3}"));
        ImGui.Text(Ui.Inv($"Speed     {vel.Length():F2} y/s   (horizontal {new Vector2(vel.X, vel.Z).Length():F2}, vertical {vel.Y:F2})"));
        if (state == BallState.Flying)
            ImGui.Text(Ui.Inv($"Spin      {spinRpm:F0} rpm total spin"));
        ImGui.Text(contact
            ? Ui.Inv($"Surface   slope {Ball.SlopeDegrees(normal):F1}°  |  {surface}")
            : "Surface   in the air");
        if (plugin.PlayerPosition is { } me)
            ImGui.Text(Ui.Inv($"Distance  {Vector3.Distance(me, pos):F1}y from you, {Vector3.Distance(lie, pos):F1}y from last lie"));

        if (shot == null)
            return;

        ImGui.Spacing();
        Ui.Section(shot.Finished ? (shot.InHazard ? $"Last shot (hazard: {shot.HazardKind})" : shot.Lost ? "Last shot (ball lost)" : "Last shot") : "Shot in progress");
        ImGui.Text(Ui.Inv($"Launch    {shot.LaunchSpeed:F1} y/s, {shot.LoftDegrees:F0}° loft, {shot.SpinRpm:F0} rpm, bearing {shot.BearingDegrees:F0}° {Ui.Compass(shot.BearingDegrees)}"));
        ImGui.Text(Ui.Inv($"Carry     {(shot.Carry is { } c ? c.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + "y" : "-")}     Total  {shot.Total:F1}y"));
        ImGui.Text(Ui.Inv($"Apex      {shot.Apex:F1}y     Air time  {shot.AirTime:F2}s     Bounces  {shot.Bounces}     Time  {shot.Duration:F1}s"));
    }

    // ------------------------------------------------------------------ physics

    private void DrawPhysicsTab()
    {
        var s = Config.Physics;
        var changed = false;

        ImGui.TextWrapped("Changes apply immediately, even mid-shot. Units: yalms and seconds.");
        ImGui.Spacing();

        Ui.Section("Flight");
        changed |= Slider("Gravity (y/s²)", ref s.Gravity, 1f, 30f, "%.2f");
        changed |= Slider("Air drag", ref s.AirDrag, 0f, 0.02f, "%.4f", "Real ball ≈ 0.0047");
        changed |= Slider("Max launch speed (y/s)", ref s.MaxLaunchSpeed, 5f, 120f, "%.0f", "At 100% power");

        ImGui.Spacing();
        Ui.Section("Backspin");
        changed |= Slider("Spin per degree (rpm/°)", ref s.SpinPerDegree, 0f, 400f, "%.0f", "Backspin per degree of loft");
        changed |= Slider("Peak spin angle (°)", ref s.SpinPeakAngle, 5f, 80f, "%.0f", "Loft with the most spin");
        changed |= Slider("Max spin (rpm)", ref s.MaxSpinRpm, 0f, 12000f, "%.0f", "Backspin cap");
        changed |= Slider("Max sidespin (rpm)", ref s.MaxSideSpinRpm, 0f, 6000f, "%.0f", "At full spin; 2000 ≈ 65 y curve");
        changed |= Slider("Spin decay (/s)", ref s.SpinDecay, 0f, 0.3f, "%.3f", "Spin lost per second");
        changed |= Slider("Magnus strength", ref s.MagnusStrength, 0f, 3f, "%.2f", "Lift from backspin");
        changed |= Slider("Max lift coefficient", ref s.MaxLiftCoefficient, 0f, 0.5f, "%.2f", "Real ball ≈ 0.2-0.3");

        ImGui.Spacing();
        Ui.Section("Bounce");
        changed |= Slider("Restitution", ref s.Restitution, 0f, 0.95f, "%.2f", "0 dead, 0.95 superball");
        changed |= Slider("Bounce friction", ref s.BounceFriction, 0f, 2f, "%.2f", "Speed lost on impact");
        changed |= Slider("Spin on bounces", ref s.BounceSpin, 0f, 1.5f, "%.2f", "1 = backspin bites");
        changed |= Slider("Landing speed (y/s)", ref s.LandingSpeed, 0.1f, 5f, "%.2f", "Below this it rolls");
        changed |= Slider("Wall angle (°)", ref s.MaxRollSlopeDegrees, 20f, 85f, "%.0f", "Steeper = wall");

        ImGui.Spacing();
        Ui.Section("Rolling");
        changed |= Slider("Rolling resistance", ref s.RollingResistance, 0f, 0.6f, "%.3f", "Green 0.06, fairway 0.15, rough 0.3");
        changed |= Slider("Max resting slope (°)", ref s.MaxRestSlopeDegrees, 0f, 45f, "%.1f", "Ball rests up to this slope");
        changed |= Slider("Stop speed (y/s)", ref s.StopSpeed, 0.01f, 1f, "%.2f", "Below this it can stop");

        var holdAngle = MathF.Max(s.MaxRestSlopeDegrees, MathF.Atan(1.4f * s.RollingResistance) * (180f / MathF.PI));
        ImGui.TextColored(Ui.Dim, Ui.Inv($"A stopped ball stays on slopes up to {holdAngle:F1}°."));

        ImGui.Spacing();
        Ui.Section("Simulation");
        changed |= Slider("Ball radius (y)", ref s.Radius, 0.02f, 0.3f, "%.3f", "Collision size");
        ImGui.SetNextItemWidth(ItemWidth);
        changed |= ImGui.SliderInt("Steps per second", ref s.TickRate, 30, 480);
        Ui.Help("More = precise, more CPU");

        var stream = Config.StreamCollisionAroundBall;
        if (ImGui.Checkbox("Keep collision loaded around a moving ball", ref stream))
        {
            Config.StreamCollisionAroundBall = stream;
            changed = true;
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("For long shots");

        var props = Config.BallHitsProps;
        if (ImGui.Checkbox("Ball hits props", ref props))
        {
            Config.BallHitsProps = props;
            WorldCollision.HitProps = props;
            changed = true;
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Benches, railings, crates");

        if (changed)
            Config.Save();

        ImGui.Spacing();
        if (ImGui.Button("Reset physics to defaults"))
        {
            s.ResetToDefaults();
            Config.Save();
        }
    }

    // ------------------------------------------------------------------ display

    private void DrawDisplayTab()
    {
        ImGui.TextColored(Ui.Dim, "These overlays only show while Debug mode is on.");
        ImGui.Spacing();
        Ui.Section("Ball");
        DrawBool("Info label above the ball", Config.ShowBallLabel, v => Config.ShowBallLabel = v);
        DrawBool("Pole above the ball", Config.ShowBallPole, v => Config.ShowBallPole = v);
        DrawBool("Aim guide (arrow + direction line)", Config.ShowAimGuide, v => Config.ShowAimGuide = v);
        DrawBool("Dim the ball when it's behind geometry", Config.DimOccludedBall, v => Config.DimOccludedBall = v);
        DrawBool("Print shot result in chat", Config.ShowShotResultInChat, v => Config.ShowShotResultInChat = v);

        var vr = Config.BallVisualRadius;
        ImGui.SetNextItemWidth(ItemWidth);
        if (ImGui.SliderFloat("Ball visual size (y)", ref vr, 0.02f, 0.5f, "%.2f"))
        {
            Config.BallVisualRadius = vr;
            Config.Save();
        }

        var minPx = Config.BallMinPixels;
        ImGui.SetNextItemWidth(ItemWidth);
        if (ImGui.SliderFloat("Minimum ball size (px)", ref minPx, 1f, 12f, "%.0f"))
        {
            Config.BallMinPixels = minPx;
            Config.Save();
        }

        var pole = Config.BallPoleHeight;
        ImGui.SetNextItemWidth(ItemWidth);
        if (ImGui.SliderFloat("Pole height (y)", ref pole, 0.2f, 5f, "%.1f"))
        {
            Config.BallPoleHeight = pole;
            Config.Save();
        }

        ImGui.Spacing();
        Ui.Section("Course objects");
        var cs = CourseMgr.Settings;
        DrawBool("Labels with coordinates on tees, cups and checkpoints", cs.ShowCourseLabels, v => cs.ShowCourseLabels = v);
        DrawBool("Checkpoint activation radius", cs.ShowCheckpointRadius, v => cs.ShowCheckpointRadius = v);
        DrawBool("Highlight the ground triangle under me", Config.ShowGroundUnderPlayer, v => Config.ShowGroundUnderPlayer = v);
    }

    // ------------------------------------------------------------------ rules

    /// <summary>A small whole number typed or stepped with -/+ buttons, kept within <paramref name="min"/>..<paramref name="max"/>.</summary>
    private static bool IntInput(string label, ref int value, int min, int max)
    {
        ImGui.SetNextItemWidth(ItemWidth);
        var v = value;
        if (!ImGui.InputInt(label, ref v, 1))
            return false;
        v = Math.Clamp(v, min, max);
        if (v == value)
            return false;
        value = v;
        return true;
    }

    private void DrawRulesTab()
    {
        ImGui.TextWrapped("Game rules and defaults for new course objects. They apply to every course.");
        var s = CourseMgr.Settings;
        var changed = false;
        ImGui.Spacing();
        Ui.Section("Cup");
        ImGui.SetNextItemWidth(ItemWidth);
        changed |= ImGui.SliderFloat("Cup capture speed (y/s)", ref s.CaptureSpeed, 0.3f, 8f, "%.1f");
        Ui.Help("Faster = lip-out");
        ImGui.SetNextItemWidth(ItemWidth);
        changed |= ImGui.SliderFloat("Gimme distance (y)", ref s.GimmeDistance, 0f, 1.5f, "%.2f");
        Ui.Help("Auto-hole within this; 0 = off");

        ImGui.Spacing();
        Ui.Section("Penalties");
        changed |= IntInput("Hazard penalty (strokes)", ref s.HazardPenalty, 0, 3);
        Ui.Help("Water, out of bounds, lost ball");
        changed |= IntInput("Undo penalty (strokes)", ref s.CheckpointPenalty, 0, 3);
        Ui.Help("Per undo");

        ImGui.Spacing();
        Ui.Section("Drop at my feet");
        ImGui.TextDisabled("For a stuck ball: the player drops a new ball where they stand.");
        changed |= IntInput("Drop-at-my-feet penalty", ref s.DropPenalty, 0, 5);
        changed |= IntInput("Drops per game", ref s.MaxDropsPerGame, 0, 10);
        Ui.Help("Per game; 0 = none");
        ImGui.SetNextItemWidth(ItemWidth);
        changed |= ImGui.SliderFloat("Drop: max distance to the ball (y)", ref s.DropMaxDistance, 2f, 30f, "%.0f");
        Ui.Help("From the ball");
        ImGui.SetNextItemWidth(ItemWidth);
        changed |= ImGui.SliderFloat("Drop: no-drop sphere around the cup (y)", ref s.NoDropRadius, 0f, 40f, "%.0f");
        Ui.Help("Around the cup; 0 = off");

        ImGui.Spacing();
        Ui.Section("New course objects");
        ImGui.SetNextItemWidth(ItemWidth);
        changed |= ImGui.SliderFloat("New checkpoint radius (y)", ref s.DefaultCheckpointRadius, 1f, 60f, "%.0f");
        ImGui.SetNextItemWidth(ItemWidth);
        changed |= ImGui.SliderFloat("New cup radius (y)", ref s.DefaultCupRadius, 0.06f, 1f, "%.2f");
        if (changed)
            Config.Save();

        var results = CourseMgr.Results;
        if (results.Count == 0)
            return;

        ImGui.Spacing();
        Ui.Section("Holes finished this session");
        foreach (var r in results)
            ImGui.Text($"{r.At:HH:mm}  {r.Hole}: {r.Total} (par {r.Par}) - {Round.ScoreName(r.Total, r.Par)}");
        ImGui.Text($"Total {results.Sum(r => r.Total)} over par {results.Sum(r => r.Par)}");
    }
}

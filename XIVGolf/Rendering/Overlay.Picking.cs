using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using XIVGolf.Geometry;
using XIVGolf.Windows;
using static XIVGolf.Windows.Palette;

namespace XIVGolf.Rendering;

/// <summary>
/// Placing things with the mouse (the editor's and debug tools' pick buttons): the hovered surface is outlined with
/// its details next to the cursor, and a click on the world places the ball, tee, cup or a checkpoint there.
/// </summary>
public sealed partial class Overlay
{
    /// <summary>
    /// Cursor hint while picking. Pick mode ends after a left click (it places), a short right click, or the editor's
    /// Cancel button; there is no key binding for it.
    /// </summary>
    private const string PickHint = "Right click: cancel";

    /// <summary>Left mouse button state last frame (edge detection for pick clicks; held "down" while not picking).</summary>
    private bool leftWasDown = true;

    /// <summary>Right button state last frame, and when / where it went down (a short, still right click cancels; a drag turns the camera).</summary>
    private bool rightWasDown = true;
    private float rightDownAt;
    private Vector2 rightDownPos;

    /// <summary>A right click shorter than this, moving less than <see cref="RightClickSlopPx"/>, cancels picking.</summary>
    private const float RightClickSeconds = 0.3f;
    private const float RightClickSlopPx = 6f;

    /// <summary>
    /// A short right click on the world (press and release in place) as opposed to holding it to turn the camera.
    /// Read every frame while picking.
    /// </summary>
    private bool ShortRightClick(Vector2 mouse)
    {
        var down = NativeInput.IsDown(NativeInput.VkRightButton);
        var now = (float)ImGui.GetTime();
        var click = false;
        if (down && !rightWasDown)
        {
            rightDownAt = now;
            rightDownPos = mouse;
        }
        else if (!down && rightWasDown)
        {
            click = now - rightDownAt < RightClickSeconds && Vector2.Distance(mouse, rightDownPos) < RightClickSlopPx * ImGuiHelpers.GlobalScale;
        }

        rightWasDown = down;
        return click;
    }

    /// <summary>
    /// What would be placed, drawn where it would go: a faint tee box, the cup with its flagstick, the checkpoint's
    /// ring at its default size, or the ball. A preview, so it's lighter than the real objects.
    /// </summary>
    private void DrawPickGhost(ImDrawListPtr dl, in SurfaceHit hit)
    {
        var gold = Rgba(255, 210, 120, 0.85f);
        var faint = Rgba(255, 210, 120, 0.35f);
        var p = hit.Point;
        switch (plugin.PickTarget)
        {
            case PickTarget.Tee:
            {
                // The box as it would lie, with a line out of its front showing the way it faces.
                var along = Physics.Ball.LaunchDirection(Course.CourseManager.TeeYawForPlacing(plugin.Course.Selected), 0f);
                var across = Vector3.Cross(along, Vector3.UnitY);
                var lift = p + new Vector3(0f, 0.03f, 0f);
                var fl = lift + (along * TeeFront) - (across * TeeHalfAcross);
                var fr = lift + (along * TeeFront) + (across * TeeHalfAcross);
                var bl = lift + (along * TeeBack) - (across * TeeHalfAcross);
                var br = lift + (along * TeeBack) + (across * TeeHalfAcross);
                Line3D(dl, fl, fr, gold, 2f);
                Line3D(dl, fr, br, gold, 2f);
                Line3D(dl, br, bl, gold, 2f);
                Line3D(dl, bl, fl, gold, 2f);
                Line3D(dl, lift, lift + (along * (TeeFront + 0.8f)), gold, 2f);
                Line3D(dl, p, p + new Vector3(0f, 0.25f, 0f), gold, 3f);
                break;
            }

            case PickTarget.Cup:
            {
                var r = MathF.Max(plugin.Course.Selected?.CupRadius ?? plugin.Course.Settings.DefaultCupRadius, 0.05f);
                DrawGroundRing(dl, p, r, 0.02f, gold, 2f);
                var top = p + new Vector3(0f, 2.4f, 0f); // the real flagstick's height, flag 0.9 × 0.5
                Line3D(dl, p, top, gold, 2f);
                Line3D(dl, top, top + new Vector3(FlagLength, -FlagHeight / 2f, 0f), gold, 2f);
                Line3D(dl, top + new Vector3(FlagLength, -FlagHeight / 2f, 0f), top + new Vector3(0f, -FlagHeight, 0f), gold, 2f);
                break;
            }

            case PickTarget.Checkpoint:
                DrawGroundRing(dl, p, plugin.Course.Settings.DefaultCheckpointRadius, 0.1f, gold, 2f);
                DrawGroundRing(dl, p, plugin.Course.Settings.DefaultCheckpointRadius * 0.98f, 0.1f, faint, 6f);
                break;

            default:
                DrawGroundRing(dl, p, 0.05f, 0.05f, gold, 2f);
                break;
        }
    }

    private void DrawPickMode(ImDrawListPtr dl)
    {
        // Clicks on the world never reach ImGui (Dalamud only forwards them over ImGui windows), so read the button
        // from Windows and act on the moment it goes down.
        var leftDown = NativeInput.IsDown(NativeInput.VkLeftButton);
        var clicked = leftDown && !leftWasDown;
        leftWasDown = leftDown;

        var mouse = ImGui.GetMousePos();
        if (ImGui.GetIO().WantCaptureMouse)
        {
            rightWasDown = true; // a right click that starts over a window doesn't count
            return; // cursor is over an ImGui window
        }

        if (ShortRightClick(mouse) && NativeInput.GameHasFocus())
        {
            plugin.PickMode = false;
            return;
        }

        if (!WorldCollision.RaycastFromScreen(mouse, out var hit))
        {
            DrawLabel(dl, mouse + Px(18, 10), "No ground under the cursor\n" + PickHint, Pack(WarningRed, 1f), 1f);
            return;
        }

        PickHover = hit;
        var col = Rgba(255, 160, 40, 1f);

        // The collision triangle, the normal and the numbers are for Debug mode; players see what they'd place.
        var debug = plugin.Configuration.DebugMode;
        if (debug)
        {
            if (hit.HasTriangle)
                DrawTriangle(dl, hit.Triangle, Rgba(255, 160, 40, 0.22f), col);
            Basis(hit.Normal, out var t1, out var t2);
            DrawCircle3D(dl, hit.Point + (hit.Normal * 0.02f), t1, t2, 0.25f, col, 2f);
            Line3D(dl, hit.Point, hit.Point + (hit.Normal * 0.8f), col, 2f);
        }

        DrawPickGhost(dl, hit);

        var text =
            (debug ? Ui.Inv($"X {hit.Point.X:F3}   Y {hit.Point.Y:F3}   Z {hit.Point.Z:F3}\n") + Ui.Inv($"{hit.ColliderType} | slope {hit.SlopeDegrees:F1}°\n") : string.Empty) +
            (plugin.PickTarget switch
            {
                PickTarget.Cup => "Left click: put the cup here",
                PickTarget.Tee => "Left click: put the tee here",
                PickTarget.Checkpoint => "Left click: add a checkpoint here (hold Shift to keep adding)",
                _ => "Left click: put the ball here",
            }) + "\nRight click: cancel";
        DrawLabel(dl, mouse + Px(18, 10), text, col, 1f);

        if (clicked && NativeInput.GameHasFocus())
        {
            plugin.ApplyPick(hit);

            // Shift-click keeps placing (handy for several checkpoints).
            if (!NativeInput.IsDown(NativeInput.VkShift))
                plugin.PickMode = false;
        }
    }
}

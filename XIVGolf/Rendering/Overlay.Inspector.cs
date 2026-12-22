using System.Numerics;
using Dalamud.Bindings.ImGui;
using XIVGolf.Geometry;
using XIVGolf.Windows;
using static XIVGolf.Windows.Palette;

namespace XIVGolf.Rendering;

/// <summary>
/// Debug tools. The surface inspector (Settings → Debug → Tools): while on, one raycast per frame from the camera
/// through the mouse cursor, with a small marker at the hit and an info plate next to the cursor (position, normal and
/// slope, material, surface kind and where it came from, flags, footstep effects, distance from the player). And the
/// ground triangle under the player (Settings → Debug → Display).
/// </summary>
public sealed partial class Overlay
{
    /// <summary>"Inspect surface under mouse" is on (debug mode only; not saved).</summary>
    public bool InspectSurface { get; set; }

    private void DrawSurfaceInspector(ImDrawListPtr dl, Vector3? playerPos)
    {
        if (ImGui.GetIO().WantCaptureMouse)
            return; // cursor is over an ImGui window

        var mouse = ImGui.GetMousePos();
        var accent = Rgba(90, 220, 255, 1f);
        var offset = Px(18f, 10f);

        if (!WorldCollision.RaycastFromScreen(mouse, out var hit))
        {
            using (plugin.Fonts.Caption.Push())
                DrawLabel(dl, mouse + offset, "no world geometry under cursor", Pack(WarningRed, 1f), 1f);
            return;
        }

        // Marker at the hit: the triangle's outline, a small ring on the surface and its normal.
        if (hit.HasTriangle)
            DrawTriangle(dl, hit.Triangle, Rgba(90, 220, 255, 0.12f), Rgba(90, 220, 255, 0.7f));
        Basis(hit.Normal, out var t1, out var t2);
        DrawCircle3D(dl, hit.Point + (hit.Normal * 0.02f), t1, t2, 0.2f, accent, 2f, 16);
        Line3D(dl, hit.Point, hit.Point + (hit.Normal * 0.6f), accent, 2f);

        var c = plugin.Surfaces.Classify(hit.Material);
        var n = hit.Normal;
        var text =
            Ui.Inv($"X {hit.Point.X:F3}   Y {hit.Point.Y:F3}   Z {hit.Point.Z:F3}\n") +
            Ui.Inv($"normal {n.X:F2} {n.Y:F2} {n.Z:F2}   slope {hit.SlopeDegrees:F1}°") + (hit.NormalIsGuess ? " (guessed)" : string.Empty) + "\n" +
            Ui.Inv($"material 0x{hit.Material:X}   id {c.Id}   {hit.ColliderType}   layers 0x{hit.LayerMask:X}\n") +
            (hit.IsProp ? "prop (the ball went through it before 0.10.1)\n" : string.Empty) +
            $"{c.Kind}  ({SettingsWindow.SourceText(c.Source)})";

        var flags = SettingsWindow.MaterialFlags(hit.Material);
        if (flags.Length > 0)
            text += "\nflags: " + flags;

        if (plugin.Surfaces.Catalog.Get(c.Id) is { Effects.Count: > 0 } row)
            text += "\nfootstep: " + SettingsWindow.ShortVfx(row.Effects[0]) + (row.Effects.Count > 1 ? Ui.Inv($" (+{row.Effects.Count - 1})") : string.Empty);

        text += playerPos is { } me
            ? Ui.Inv($"\n{Vector3.Distance(me, hit.Point):F1} y from you   {hit.Distance:F1} y from the camera")
            : Ui.Inv($"\n{hit.Distance:F1} y from the camera");

        using (plugin.Fonts.Caption.Push())
        {
            // Kept on screen: flipped to the left / above the cursor near the right / bottom edge.
            var size = ImGui.CalcTextSize(text) + Px(12f, 8f); // the label's padding on both sides
            var pos = mouse + offset;
            var vmax = projector.ViewportPos + projector.ViewportSize;
            if (pos.X + size.X > vmax.X)
                pos.X = mouse.X - offset.X - size.X;
            if (pos.Y + size.Y > vmax.Y)
                pos.Y = mouse.Y - offset.Y - size.Y;
            DrawLabel(dl, pos, text, accent, 1f);
        }
    }

    /// <summary>The ground found under the player: its triangle, a small ring and its normal (debug display option).</summary>
    private void DrawGroundUnderPlayer(ImDrawListPtr dl, Vector3 playerPos)
    {
        if (!WorldCollision.FindGround(playerPos, out var hit))
            return;
        var col = Rgba(255, 120, 255, 0.9f);
        Basis(hit.Normal, out var t1, out var t2);
        DrawCircle3D(dl, hit.Point + (hit.Normal * 0.02f), t1, t2, 0.5f, col, 2f);
        Line3D(dl, hit.Point, hit.Point + hit.Normal, col, 2f);
        if (hit.HasTriangle)
            DrawTriangle(dl, hit.Triangle, Rgba(255, 120, 255, 0.18f), col);
    }
}

using System;
using System.Numerics;

namespace XIVGolf.Windows;

/// <summary>
/// The plugin's colours in one place. Window colours are ImGui <see cref="Vector4"/>s (0..1); in-world colours (the
/// 3D overlay and the minimap markers) are RGB <see cref="Vector3"/>s (0..255) packed with an alpha by
/// <see cref="Pack"/>. Colour rule for windows: gold = selected / active, amber = costs strokes, red = destructive or
/// warning only.
/// </summary>
internal static class Palette
{
    // ------------------------------------------------------------------ windows (ImGui, 0..1)

    /// <summary>Gold text: headings, titles, "under par".</summary>
    public static readonly Vector4 Accent = new(1f, 0.82f, 0.2f, 1f);

    public static readonly Vector4 Good = new(0.45f, 0.9f, 0.45f, 1f);
    public static readonly Vector4 Bad = new(1f, 0.45f, 0.45f, 1f);
    public static readonly Vector4 Dim = new(0.7f, 0.7f, 0.7f, 1f);

    /// <summary>The plugin's gold for fills (selected buttons, grabs, tints with a lower alpha).</summary>
    public static readonly Vector4 Gold = new(0.78f, 0.62f, 0.16f, 1f);

    public static readonly Vector4 GoldHover = new(0.88f, 0.72f, 0.24f, 1f);
    public static readonly Vector4 GoldActive = new(0.95f, 0.80f, 0.30f, 1f);

    /// <summary>Active slider grab and checkmarks.</summary>
    public static readonly Vector4 GoldBright = new(0.92f, 0.76f, 0.26f, 1f);

    /// <summary>Ribbons and the under-par score pill.</summary>
    public static readonly Vector4 RibbonGold = new(0.95f, 0.76f, 0.2f, 1f);

    /// <summary>Dark text on a gold (or white) fill.</summary>
    public static readonly Vector4 InkOnGold = new(0.10f, 0.08f, 0.02f, 1f);

    /// <summary>Near-white text on the results card and a hovered close cross.</summary>
    public static readonly Vector4 TextWhite = new(0.95f, 0.95f, 0.95f, 1f);

    /// <summary>Caption grey: small labels, an idle close cross. At least 4.5:1 on window and button backgrounds (XAG 102).</summary>
    public static readonly Vector4 Caption = new(0.70f, 0.70f, 0.74f, 1f);

    /// <summary>Greyed-out text and "(?)" help marks: dimmer than captions, still 4.5:1 on the window background.</summary>
    public static readonly Vector4 TextDisabled = new(0.58f, 0.58f, 0.60f, 1f);

    /// <summary>Subtle grey separators (not the theme's separator colour).</summary>
    public static readonly Vector4 Rule = new(0.5f, 0.5f, 0.5f, 0.35f);

    /// <summary>Table header rows.</summary>
    public static readonly Vector4 TableHeader = new(0.19f, 0.18f, 0.16f, 1f);

    // ------------------------------------------------------------------ the two materials (yardage book, scorecard)

    /// <summary>The "book" every play window is made of: a dark olive-black, like a yardage book's cover.</summary>
    public static readonly Vector4 Book = new(0.105f, 0.118f, 0.100f, 1f);

    /// <summary>The book's stitched edge: a faint cream line just inside every play window.</summary>
    public static readonly Vector4 Stitch = new(0.94f, 0.91f, 0.84f, 0.13f);

    /// <summary>Text on the book: a warm cream instead of pure white.</summary>
    public static readonly Vector4 BookText = new(0.94f, 0.92f, 0.86f, 1f);

    /// <summary>The scorecard's paper: results card and the scorecard in the game window.</summary>
    public static readonly Vector4 Paper = new(0.937f, 0.910f, 0.831f, 1f);

    /// <summary>Printed ink on the card: rules, headings, the HOLE row (a course's dark green).</summary>
    public static readonly Vector4 CardGreen = new(0.18f, 0.35f, 0.24f, 1f);

    /// <summary>Numbers and text on the card.</summary>
    public static readonly Vector4 CardInk = new(0.13f, 0.15f, 0.12f, 1f);

    /// <summary>Captions and secondary text on the card (still over 4.5:1 on the paper).</summary>
    public static readonly Vector4 CardInkSoft = new(0.30f, 0.31f, 0.27f, 1f);

    /// <summary>Gold that reads on the paper (under par, best): darker than the book's gold.</summary>
    public static readonly Vector4 CardGold = new(0.45f, 0.30f, 0.03f, 1f);

    /// <summary>The pencil: score marks and the total's underline, the only hand-drawn strokes in the plugin.</summary>
    public static readonly Vector4 Pencil = new(0.24f, 0.24f, 0.25f, 0.88f);

    /// <summary><paramref name="color"/> with alpha <paramref name="alpha"/>.</summary>
    public static Vector4 WithAlpha(Vector4 color, float alpha) => color with { W = alpha };

    // ------------------------------------------------------------------ in-world (overlay and minimap, RGB 0..255)

    /// <summary>Idle aim ring and arrow, notch label, footsteps, minimap path.</summary>
    public static readonly Vector3 Cream = new(255, 246, 222);

    /// <summary>"On line" glow (aim ring, notch, arrow head, minimap landing target).</summary>
    public static readonly Vector3 OnLineGold = new(255, 198, 60);

    /// <summary>Carry label and the arrow to a moving ball.</summary>
    public static readonly Vector3 LabelGold = new(255, 214, 80);

    /// <summary>The power fill flashing as the power locks.</summary>
    public static readonly Vector3 FlashWhite = new(255, 253, 244);

    /// <summary>The cup's flag (3D and minimap).</summary>
    public static readonly Vector3 FlagRed = new(225, 32, 42);

    /// <summary>The aim ring's notch towards the pin.</summary>
    public static readonly Vector3 NotchRed = new(225, 40, 45);

    /// <summary>Accent of the cup's labels and pin distance plate.</summary>
    public static readonly Vector3 PinLabelRed = new(220, 30, 40);

    /// <summary>The screen-edge arrow to the pin.</summary>
    public static readonly Vector3 PinArrowRed = new(235, 70, 60);

    /// <summary>Flagsticks (3D and minimap).</summary>
    public static readonly Vector3 PoleWhite = new(250, 250, 240);

    /// <summary>An open checkpoint flag and its area.</summary>
    public static readonly Vector3 CheckpointOpen = new(70, 140, 255);

    /// <summary>A reached checkpoint flag (it also gets a check mark, so the state never rests on colour alone).</summary>
    public static readonly Vector3 CheckpointReached = new(70, 220, 90);

    /// <summary>The checkpoint you'll go back to after a penalty.</summary>
    public static readonly Vector3 CheckpointReturn = new(255, 170, 40);

    /// <summary>
    /// The power band's colour stops, evenly spaced from 0% to 100%: green → yellow → red, a little desaturated so it
    /// doesn't look neon. The band's lightness also rises with power, so it reads without colour too.
    /// </summary>
    public static readonly Vector3[] PowerStops =
    {
        new(0.22f, 0.70f, 0.42f),
        new(0.55f, 0.78f, 0.32f),
        new(0.95f, 0.80f, 0.34f),
        new(0.94f, 0.55f, 0.24f),
        new(0.86f, 0.28f, 0.25f),
    };

    /// <summary>The flat ball and the tee label.</summary>
    public static readonly Vector3 BallWhite = new(235, 235, 230);

    /// <summary>Dark plates behind in-world labels and arrows.</summary>
    public static readonly Vector3 PlateDark = new(10, 10, 14);

    /// <summary>Text on the dark plates.</summary>
    public static readonly Vector3 PlateText = new(235, 235, 235);

    /// <summary>Dark outlines of the aim arrow and tee peg.</summary>
    public static readonly Vector3 OutlineDark = new(14, 14, 18);

    /// <summary>Dark outlines of the aim ring and pin notch.</summary>
    public static readonly Vector3 RingDark = new(18, 18, 22);

    /// <summary>Dark outlines and bubbles of the minimap markers, the notch's angle pill.</summary>
    public static readonly Vector3 MarkerDark = new(12, 12, 16);

    /// <summary>"No world geometry under cursor".</summary>
    public static readonly Vector3 WarningRed = new(255, 120, 120);

    /// <summary>Packs a colour the way ImGui expects (ABGR), alpha 0..1.</summary>
    public static uint Rgba(byte r, byte g, byte b, float a)
    {
        var alpha = (uint)(Math.Clamp(a, 0f, 1f) * 255f);
        return (alpha << 24) | ((uint)b << 16) | ((uint)g << 8) | r;
    }

    /// <summary>An RGB colour (0..255, clamped) packed with alpha <paramref name="a"/> (0..1).</summary>
    public static uint Pack(Vector3 rgb, float a) =>
        Rgba((byte)Math.Clamp(rgb.X, 0f, 255f), (byte)Math.Clamp(rgb.Y, 0f, 255f), (byte)Math.Clamp(rgb.Z, 0f, 255f), a);
}

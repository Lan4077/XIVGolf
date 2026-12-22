using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;

namespace XIVGolf.Windows;

/// <summary>The plugin's own small icons, drawn with the draw list in one stroke weight (no font icons in player windows).</summary>
internal enum Icon
{
    /// <summary>Two footprints: "at my feet".</summary>
    Footsteps,

    /// <summary>A crosshair: "pick with the mouse".</summary>
    Crosshair,

    /// <summary>A pencil: "type the exact spot".</summary>
    Pencil,

    /// <summary>A golf ball: "where the ball lies".</summary>
    Ball,

    /// <summary>A small camera: "the way the camera looks".</summary>
    Camera,

    /// <summary>A flag on a mound: a course, a hole (the empty course list).</summary>
    Flag,

    /// <summary>A folder: "open the courses folder".</summary>
    Folder,

    /// <summary>A map pin: "show it on the map".</summary>
    MapPin,

    /// <summary>A plus: "add".</summary>
    Plus,

    /// <summary>A bin: "delete".</summary>
    Trash,
}

internal static class Icons
{
    /// <summary>
    /// A square button (frame height) with a drawn icon; gold when <paramref name="active"/> (a state that's on, like
    /// picking with the mouse). Returns true when clicked.
    /// </summary>
    public static bool Button(string id, Icon icon, bool active = false, float width = 0f)
    {
        var side = ImGui.GetFrameHeight();
        var w = width > 0f ? width : side;
        bool clicked;
        using (ImRaii.PushColor(ImGuiCol.Button, Palette.Gold, active)
                   .Push(ImGuiCol.ButtonHovered, Palette.GoldHover, active)
                   .Push(ImGuiCol.ButtonActive, Palette.GoldActive, active))
            clicked = ImGui.Button("##" + id, new Vector2(w, side));
        var min = ImGui.GetItemRectMin();
        var disabled = ImGui.GetStyle().Alpha < 0.99f;
        var ink = active ? Palette.InkOnGold : Palette.BookText;
        Draw(ImGui.GetWindowDrawList(), icon, min + new Vector2(w * 0.5f, side * 0.5f), side * 0.72f, ImGui.GetColorU32(ink with { W = ink.W * (disabled ? 0.5f : 1f) }));
        return clicked;
    }

    /// <summary>Draws <paramref name="icon"/> centred on <paramref name="c"/>, about <paramref name="size"/> across.</summary>
    public static void Draw(ImDrawListPtr dl, Icon icon, Vector2 c, float size, uint col)
    {
        var w = MathF.Max(1.2f, size * 0.11f); // one stroke weight for the whole set
        var r = size * 0.5f;
        switch (icon)
        {
            case Icon.Footsteps:
                for (var foot = 0; foot < 2; foot++)
                {
                    var side = foot == 0 ? -1f : 1f;
                    var f = c + new Vector2(side * r * 0.42f, foot == 0 ? r * 0.25f : -r * 0.25f);
                    FillEllipse(dl, f - new Vector2(0f, r * 0.2f), new Vector2(r * 0.28f, r * 0.4f), col);
                    dl.AddCircleFilled(f + new Vector2(0f, r * 0.42f), r * 0.2f, col, 10);
                }

                break;

            case Icon.Crosshair:
                dl.AddCircle(c, r * 0.62f, col, 16, w);
                dl.AddLine(c - new Vector2(r, 0f), c - new Vector2(r * 0.3f, 0f), col, w);
                dl.AddLine(c + new Vector2(r, 0f), c + new Vector2(r * 0.3f, 0f), col, w);
                dl.AddLine(c - new Vector2(0f, r), c - new Vector2(0f, r * 0.3f), col, w);
                dl.AddLine(c + new Vector2(0f, r), c + new Vector2(0f, r * 0.3f), col, w);
                break;

            case Icon.Pencil:
            {
                // A pencil lying from bottom-left (tip) to top-right, as if writing.
                var dir = Vector2.Normalize(new Vector2(1f, -1f));
                var n = new Vector2(-dir.Y, dir.X) * (r * 0.22f);
                var tip = c - (dir * r * 0.95f);
                var cone = c - (dir * r * 0.45f);
                var end = c + (dir * r * 0.95f);
                dl.AddLine(cone + n, end + n, col, w);
                dl.AddLine(cone - n, end - n, col, w);
                dl.AddLine(end + n, end - n, col, w);
                dl.AddLine(cone + n, tip, col, w);
                dl.AddLine(cone - n, tip, col, w);
                dl.AddLine(cone + n + (dir * r * 1.05f), cone - n + (dir * r * 1.05f), col, w * 0.8f); // ferrule
                break;
            }

            case Icon.Ball:
                dl.AddCircle(c, r * 0.8f, col, 18, w);
                dl.AddCircleFilled(c + new Vector2(-r * 0.25f, -r * 0.2f), r * 0.09f, col, 6);
                dl.AddCircleFilled(c + new Vector2(r * 0.15f, -r * 0.3f), r * 0.09f, col, 6);
                dl.AddCircleFilled(c + new Vector2(r * 0.3f, r * 0.1f), r * 0.09f, col, 6);
                dl.AddCircleFilled(c + new Vector2(-r * 0.05f, r * 0.25f), r * 0.09f, col, 6);
                break;

            case Icon.Flag:
            {
                // Mound (a low arc), the stick rising from it, a pennant blowing right.
                var groundY = c.Y + (r * 0.75f);
                for (var k = 0; k < 10; k++)
                {
                    var a0 = MathF.PI + (k * MathF.PI / 10f);
                    var a1 = MathF.PI + ((k + 1) * MathF.PI / 10f);
                    dl.AddLine(new Vector2(c.X + (MathF.Cos(a0) * r * 0.9f), groundY + (MathF.Sin(a0) * r * 0.22f)),
                        new Vector2(c.X + (MathF.Cos(a1) * r * 0.9f), groundY + (MathF.Sin(a1) * r * 0.22f)), col, w);
                }

                var foot = new Vector2(c.X - (r * 0.15f), groundY - (r * 0.22f));
                var top = new Vector2(foot.X, c.Y - (r * 0.95f));
                dl.AddLine(foot, top, col, w);
                dl.AddTriangleFilled(top, top + new Vector2(r * 0.75f, r * 0.22f), top + new Vector2(0f, r * 0.45f), col);
                dl.AddCircleFilled(new Vector2(c.X + (r * 0.45f), groundY - (r * 0.2f)), r * 0.07f, col, 8);
                break;
            }

            case Icon.Folder:
            {
                // The tab on the top left, then the body; outlined like the rest of the set.
                var b0 = c + new Vector2(-r * 0.9f, -r * 0.45f);
                var b1 = c + new Vector2(r * 0.9f, r * 0.65f);
                dl.AddLine(b0, b0 + new Vector2(0f, -r * 0.25f), col, w);
                dl.AddLine(b0 + new Vector2(0f, -r * 0.25f), b0 + new Vector2(r * 0.65f, -r * 0.25f), col, w);
                dl.AddLine(b0 + new Vector2(r * 0.65f, -r * 0.25f), b0 + new Vector2(r * 0.85f, 0f), col, w);
                dl.AddRect(b0, b1, col, r * 0.1f, ImDrawFlags.None, w);
                break;
            }

            case Icon.MapPin:
            {
                // One outline: the round head's arc over the top, meeting the two straight sides at their tangent
                // points, down to the point; a dot in the head.
                var head = c - new Vector2(0f, r * 0.28f);
                var hr = r * 0.58f;
                var tip = c + new Vector2(0f, r * 0.95f);
                var t = MathF.Acos(hr / (tip.Y - head.Y));
                dl.PathClear();
                dl.PathArcTo(head, hr, (MathF.PI / 2f) + t, (MathF.PI * 2.5f) - t, 20);
                dl.PathLineTo(tip);
                dl.PathStroke(col, ImDrawFlags.Closed, w);
                dl.AddCircleFilled(head, hr * 0.34f, col, 12);
                break;
            }

            case Icon.Plus:
                dl.AddLine(c - new Vector2(r * 0.6f, 0f), c + new Vector2(r * 0.6f, 0f), col, w * 1.2f);
                dl.AddLine(c - new Vector2(0f, r * 0.6f), c + new Vector2(0f, r * 0.6f), col, w * 1.2f);
                break;

            case Icon.Trash:
            {
                // A lid with a handle over a bin that narrows a little to its foot, two lines down its front.
                var lidY = c.Y - (r * 0.5f);
                dl.AddLine(new Vector2(c.X - (r * 0.7f), lidY), new Vector2(c.X + (r * 0.7f), lidY), col, w);
                dl.AddLine(new Vector2(c.X - (r * 0.22f), lidY), new Vector2(c.X - (r * 0.22f), lidY - (r * 0.2f)), col, w);
                dl.AddLine(new Vector2(c.X - (r * 0.22f), lidY - (r * 0.2f)), new Vector2(c.X + (r * 0.22f), lidY - (r * 0.2f)), col, w);
                dl.AddLine(new Vector2(c.X + (r * 0.22f), lidY - (r * 0.2f)), new Vector2(c.X + (r * 0.22f), lidY), col, w);
                var tl = new Vector2(c.X - (r * 0.5f), lidY + (r * 0.12f));
                var tr = new Vector2(c.X + (r * 0.5f), lidY + (r * 0.12f));
                var bl = new Vector2(c.X - (r * 0.38f), c.Y + (r * 0.8f));
                var br = new Vector2(c.X + (r * 0.38f), c.Y + (r * 0.8f));
                dl.AddLine(tl, bl, col, w);
                dl.AddLine(bl, br, col, w);
                dl.AddLine(br, tr, col, w);
                dl.AddLine(new Vector2(c.X - (r * 0.15f), lidY + (r * 0.35f)), new Vector2(c.X - (r * 0.13f), c.Y + (r * 0.58f)), col, w * 0.8f);
                dl.AddLine(new Vector2(c.X + (r * 0.15f), lidY + (r * 0.35f)), new Vector2(c.X + (r * 0.13f), c.Y + (r * 0.58f)), col, w * 0.8f);
                break;
            }

            case Icon.Camera:
                dl.AddRect(c + new Vector2(-r * 0.9f, -r * 0.5f), c + new Vector2(r * 0.9f, r * 0.6f), col, r * 0.12f, ImDrawFlags.None, w);
                dl.AddCircle(c + new Vector2(0f, r * 0.05f), r * 0.32f, col, 14, w);
                dl.AddLine(c + new Vector2(-r * 0.4f, -r * 0.5f), c + new Vector2(-r * 0.25f, -r * 0.75f), col, w);
                dl.AddLine(c + new Vector2(-r * 0.25f, -r * 0.75f), c + new Vector2(r * 0.25f, -r * 0.75f), col, w);
                dl.AddLine(c + new Vector2(r * 0.25f, -r * 0.75f), c + new Vector2(r * 0.4f, -r * 0.5f), col, w);
                break;
        }
    }

    /// <summary>A filled ellipse (imgui 1.88 has none): a convex polygon.</summary>
    private static void FillEllipse(ImDrawListPtr dl, Vector2 c, Vector2 radii, uint col)
    {
        const int n = 14;
        Span<Vector2> pts = stackalloc Vector2[n];
        for (var k = 0; k < n; k++)
        {
            var a = k * MathF.Tau / n;
            pts[k] = c + new Vector2(MathF.Cos(a) * radii.X, MathF.Sin(a) * radii.Y);
        }

        dl.AddConvexPolyFilled(ref pts[0], n, col);
    }
}

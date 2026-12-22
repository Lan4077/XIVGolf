using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace XIVGolf.Windows;

/// <summary>
/// The floating panel's top sections: the club in hand large and the four clubs as tabs (a click picks one), then the
/// ball, always live: click or drag where the club strikes it (left / right = draw / fade, top / bottom = topspin /
/// backspin), its value under it.
/// </summary>
public sealed partial class ShotWindow
{
    /// <summary>The badge's tabs: one letter per club.</summary>
    private static readonly string[] ClubLetters = { "P", "D", "I", "W" };

    /// <summary>The club column's width (unscaled, before the text size).</summary>
    private const float BadgeWidth = 124f;

    private readonly TextCache<int> badgeAngle = new(d => Ui.Inv($"{d}°"));

    /// <summary>The club in hand ("IRON" over "30°", gold), the four clubs as tabs, the spin ball. <paramref name="width"/> in pixels.</summary>
    private void DrawBadgeColumn(float width)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var loft = Config.AimLoft;
        var putter = Input.PutterActive;
        var count = LoftButtons.Length;

        var selected = 0;
        for (var k = 0; k < count; k++)
        {
            if (IsClubSelected(k, loft, putter))
                selected = k;
        }

        var dl = ImGui.GetWindowDrawList();
        var start = ImGui.GetCursorScreenPos();

        // The face: gold, the club's name large and its angle under it.
        var faceH = 56f * scale * Fonts.Scale;
        dl.AddRectFilled(start, start + new Vector2(width, faceH), ImGui.GetColorU32(SpinButton), Ui.Px(PieceRounding - PlatePad)); // concentric with the plate
        var big = putter ? "PUTTER" : LoftButtons[selected].Name;
        var small = badgeAngle.Get((int)MathF.Round(loft));
        var bigSize = TextSize(Fonts.DisplayLarge, big);
        var smallSize = TextSize(Fonts.Caption, small);
        var smallY = start.Y + faceH - smallSize.Y - (6f * scale);
        var bigY = start.Y + ((smallY - start.Y - bigSize.Y) / 2f) + (2f * scale);
        DrawText(dl, Fonts.DisplayLarge, new Vector2(start.X + ((width - bigSize.X) / 2f), bigY), ImGui.GetColorU32(DarkText), big);
        DrawText(dl, Fonts.Caption, new Vector2(start.X + ((width - smallSize.X) / 2f), smallY), ImGui.GetColorU32(DarkText with { W = 0.8f }), small);
        ImGui.Dummy(new Vector2(width, faceH));

        // The four tabs.
        var gap = 3f * scale;
        var tab = MathF.Max(Ui.Px(Ui.MinTargetPx), (width - (gap * (count - 1))) / count);
        using (Fonts.Caption.Push())
        {
            for (var i = 0; i < count; i++)
            {
                if (i > 0)
                    ImGui.SameLine(0, gap);
                var on = i == selected;
                bool pressed;
                using (ImRaii.PushColor(ImGuiCol.Button, SpinButton, on).Push(ImGuiCol.ButtonHovered, SpinButtonHovered, on)
                           .Push(ImGuiCol.ButtonActive, SpinButtonActive, on).Push(ImGuiCol.Text, DarkText, on))
                    pressed = ImGui.Button($"{ClubLetters[i]}##club{i}", new Vector2(tab, MathF.Max(Ui.Px(Ui.MinTargetPx), ImGui.GetFrameHeight())));
                if (pressed && !on)
                    Input.SetLoft(LoftButtons[i].Loft);
            }
        }
    }

    /// <summary>The live spin ball's diameter (unscaled).</summary>
    private const float SpinBallSize = 84f;

    /// <summary>
    /// The spin for the next shot, always live: a ball to click or drag on where the club strikes it (5% steps, each
    /// axis sticky at the centre, so a click in the middle is no spin), the value under it on one line.
    /// </summary>
    private void DrawSpinBall(float width, float scale)
    {
        var input = Input;
        var dl = ImGui.GetWindowDrawList();
        var d = MathF.Round(SpinBallSize * scale * MathF.Sqrt(Fonts.Scale)); // a picture: grows less than the text
        var x0 = ImGui.GetCursorScreenPos().X;
        ImGui.Dummy(new Vector2(0f, 2f * scale));
        var p = new Vector2(x0 + ((width - d) / 2f), ImGui.GetCursorScreenPos().Y);
        ImGui.SetCursorScreenPos(p);
        ImGui.InvisibleButton("##spinBall", new Vector2(d, d));
        var c = p + new Vector2(d / 2f);
        var reach = d / 2f * SpinReach;
        var hovered = ImGui.IsItemHovered();
        var m = (ImGui.GetMousePos() - c) / reach;
        if (m.Length() > 1f)
            m = Vector2.Normalize(m); // the strike point stays on the ball
        if (ImGui.IsItemActive())
        {
            input.PickedSpin = m.X;
            input.PickedBackspin = m.Y; // below centre = backspin
        }

        if (ImGui.IsItemDeactivated())
            plugin.Feedback.OnPowerLock(); // the quiet input tick

        Vector2? ghost = hovered && !ImGui.IsItemActive() ? m : null;
        DrawPickerBall(dl, c, d / 2f, input.PickedSpin, input.PickedBackspin, ghost, scale, small: false);

        // The value on two fixed lines (so nothing below moves): the side spin over the back spin, each only when
        // set; "NO SPIN" in their middle when neither is.
        var side = input.PickedSpin;
        var back = input.PickedBackspin;
        var lineH = TextSize(Fonts.Caption, "0").Y;
        var ty = p.Y + d + (2f * scale);
        var lines = spinLines.Get((side, back));
        if (lines.Side.Length == 0 && lines.Back.Length == 0)
        {
            var ts = TextSize(Fonts.Caption, "NO SPIN");
            DrawText(dl, Fonts.Caption, new Vector2(x0 + ((width - ts.X) / 2f), ty + (lineH / 2f)), ImGui.GetColorU32(CaptionColor), "NO SPIN");
        }
        else
        {
            var y = ty;
            foreach (var line in new[] { lines.Side, lines.Back })
            {
                if (line.Length == 0)
                    continue;
                var ts = TextSize(Fonts.Caption, line);
                DrawText(dl, Fonts.Caption, new Vector2(x0 + ((width - ts.X) / 2f), y), ImGui.GetColorU32(Palette.Accent), line);
                y += lineH;
            }
        }

        ImGui.SetCursorScreenPos(new Vector2(x0, ty));
        ImGui.Dummy(new Vector2(width, (2f * lineH) + (2f * scale)));
    }

    /// <summary>The widest spin line (pixels, in the caption font), so the panel is always wide enough for it.</summary>
    private float SpinTextWidth => MathF.Max(TextSize(Fonts.Caption, "BACKSPIN 100%").X, TextSize(Fonts.Caption, "TOPSPIN 100%").X);

    private readonly SpinLineCache spinLines = new();

    /// <summary>"FADE 30%" and "BACKSPIN 20%" for a picked spin (empty strings for an axis at 0), kept for its last value.</summary>
    private sealed class SpinLineCache
    {
        private (float, float) key = (float.NaN, float.NaN);
        private (string Side, string Back) value = (string.Empty, string.Empty);

        public (string Side, string Back) Get((float Side, float Back) v)
        {
            if (key == v)
                return value;
            key = v;
            var side = v.Side == 0f ? string.Empty : Ui.Inv($"{(v.Side < 0f ? "DRAW" : "FADE")} {MathF.Abs(v.Side) * 100f:F0}%");
            var back = v.Back == 0f ? string.Empty : Ui.Inv($"{(v.Back > 0f ? "BACKSPIN" : "TOPSPIN")} {MathF.Abs(v.Back) * 100f:F0}%");
            value = (side, back);
            return value;
        }
    }

    /// <summary>
    /// A golf ball seen from behind: cream, a few dimples, a faint cross through the centre, and the strike point
    /// (side, back: -1..1 each) as a dark dot; <paramref name="ghost"/> is where a click would strike (a ring).
    /// </summary>
    private static void DrawPickerBall(ImDrawListPtr dl, Vector2 c, float r, float side, float back, Vector2? ghost, float scale, bool small)
    {
        dl.AddCircleFilled(c, r, ImGui.GetColorU32(new Vector4(0.95f, 0.94f, 0.90f, 1f)), small ? 24 : 48);
        if (!small)
        {
            dl.AddCircleFilled(c + new Vector2(r * 0.18f, r * 0.22f), r * 0.78f, ImGui.GetColorU32(new Vector4(0.80f, 0.79f, 0.75f, 0.30f)), 40);
            for (var k = 0; k < 11; k++)
            {
                var ang = (k * 0.57f) + 0.3f;
                var rr = r * (0.3f + (0.55f * ((k * 37 % 10) / 10f)));
                dl.AddCircleFilled(c + new Vector2(MathF.Cos(ang) * rr, MathF.Sin(ang) * rr), r * 0.035f, ImGui.GetColorU32(new Vector4(0.6f, 0.6f, 0.58f, 0.30f)), 8);
            }
        }

        var line = ImGui.GetColorU32(new Vector4(0.35f, 0.33f, 0.28f, small ? 0.35f : 0.25f));
        var l = r * 0.86f;
        dl.AddLine(c - new Vector2(l, 0f), c + new Vector2(l, 0f), line, Ui.Px(1f));
        dl.AddLine(c - new Vector2(0f, l), c + new Vector2(0f, l), line, Ui.Px(1f));
        dl.AddCircle(c, r, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.25f)), small ? 24 : 48, Ui.Px(1f));

        var reach = r * SpinReach;
        if (ghost is { } g)
            dl.AddCircle(c + (g * reach), 6.5f * scale, ImGui.GetColorU32(new Vector4(0.10f, 0.08f, 0.02f, 0.55f)), 16, 1.5f * scale);
        var dot = c + (new Vector2(side, back) * reach);
        var dr = small ? MathF.Max(2.5f * scale, r * 0.28f) : 5f * scale;
        dl.AddCircleFilled(dot, dr, ImGui.GetColorU32(new Vector4(0.10f, 0.08f, 0.02f, 1f)), 16);
    }
}

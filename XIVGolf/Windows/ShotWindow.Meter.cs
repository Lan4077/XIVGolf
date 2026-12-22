using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace XIVGolf.Windows;

/// <summary>
/// The floating look's meter: a slim vertical pill (power fills it from the bottom), the yalm ruler down its left side,
/// the pin's flag on its right, and a round swing button at its foot: hold for power, let go to hit (the spin is set
/// before, on the club badge's ball). With the timed sweep the button becomes the ball for a second hold.
/// </summary>
public sealed partial class ShotWindow
{
    /// <summary>The meter's pill (unscaled, grows with the text size).</summary>
    private const float MeterWidth = 30f;
    private const float MeterHeight = 230f; // the club and spin sections sit above it in the same panel

    /// <summary>The swing button (unscaled diameter).</summary>
    private const float SwingButtonSize = 76f;

    /// <summary>Full spin (±100%) is this share of the ball's radius from its centre (the rest is the ball's rim).</summary>
    internal const float SpinReach = 0.86f;

    /// <summary>The meter window's content width this frame (unscaled), for its size next frame.</summary>
    private float meterContentWidth = 90f;

    private readonly TextCache<int> rulerLabel = new(y => Ui.Inv($"{y}"));
    private readonly TextCache<int> percentLabel = new(p => Ui.Inv($"{p}%"));

    /// <summary>The meter: a picture of the power (the input is the swing button's alone). Returns false.</summary>
    private bool DrawMeter(bool canHit)
    {
        var dl = ImGui.GetWindowDrawList();
        var scale = ImGuiHelpers.GlobalScale;
        var t = Fonts.Scale;
        var now = ImGui.GetTime();
        var input = Input;
        var power = input.Power;
        // Never see-through in flight (the HUD stays solid); dimmed only while you can't hit (away from the ball).
        var fade = ballMoving || canHit ? 1f : IdleGridAlpha;
        uint C(float r, float g, float b, float a = 1f) => Col(r, g, b, a * fade);

        float rulerW, capH;
        using (Fonts.Caption.Push())
        {
            rulerW = ImGui.CalcTextSize("000").X + (10f * scale);
            capH = ImGui.GetTextLineHeight() + (4f * scale);
        }

        var meterW = MathF.Round(MeterWidth * scale * t);
        // The bar grows less than the text (it's a picture, not text), and is shortened when the whole panel (what's
        // above it in the window, the bar, the swing button and the note under it) would be taller than the screen.
        var meterH = MathF.Round(MeterHeight * scale * MathF.Sqrt(t));
        {
            var above = ImGui.GetCursorScreenPos().Y - ImGui.GetWindowPos().Y;
            var below = (2f * ((SwingButtonSize * scale * t / 2f) + (7f * scale))) + (3f * capH) + (2f * ImGui.GetStyle().WindowPadding.Y);
            var room = (ImGuiHelpers.MainViewport.WorkSize.Y * 0.96f) - above - below - capH;
            meterH = MathF.Max(MathF.Round(5f * capH), MathF.Min(meterH, MathF.Round(room)));
        }
        var flagW = 16f * scale;
        var start = ImGui.GetCursorScreenPos();
        // The swing button is centred under the pill, which sits off-centre (the ruler on its left is wider than the
        // flag's column on its right): leave room on both sides for the button's whole ring, whatever the font widths.
        var ringR = (SwingButtonSize * scale * t / 2f) + (7f * scale);
        var leftRoom = MathF.Max(0f, ringR - (rulerW + (meterW / 2f)));
        var rightRoom = MathF.Max(0f, ringR - ((meterW / 2f) + flagW));
        var contentW = leftRoom + rulerW + meterW + flagW + rightRoom;
        var left = start.X + leftRoom;
        var m0 = new Vector2(left + rulerW, start.Y + capH);
        var m1 = m0 + new Vector2(meterW, meterH);
        var cx = (m0.X + m1.X) / 2f;
        var r = meterW / 2f;
        var yBottom = m1.Y - r;
        var yTop = m0.Y + r;
        float Y(float v) => yBottom - ((yBottom - yTop) * Math.Clamp(v, 0f, 1f));
        meterX = cx;

        // Drawing may run outside the window (the spin bar, the verdict, PURE STRIKE): the whole screen is the clip.
        var vp = ImGuiHelpers.MainViewport;
        dl.PushClipRect(vp.Pos, vp.Pos + vp.Size, false);

        // The pill.
        dl.AddRectFilled(m0, m1, C(0.09f, 0.09f, 0.11f, 0.95f), r);

        var hasLast = input.HasLastShot;
        var since = (float)(now - input.LastHitTime);
        var showLast = hasLast && !input.HoldingPower && !input.PowerLocked && (ballMoving || since < LastShotSeconds);

        // Power: the band fills from the bottom while it sweeps, stays (softer) once locked, with a gold line at its top.
        float? level = input.HoldingPower || input.PowerLocked ? power : showLast ? input.LastPower : null;
        if (level is { } lv)
        {
            var alpha = input.HoldingPower ? 0.9f : input.PowerLocked ? 0.55f : 0.4f;
            FillMeter(dl, m0.X + (3f * scale), m1.X - (3f * scale), yBottom, Y(lv), r - (3f * scale), lv, alpha * fade);
            if (input.HoldingPower)
                GlowLine(dl, new Vector2(m0.X - (3f * scale), Y(lv)), new Vector2(m1.X + (3f * scale), Y(lv)), PowerVec(lv, 1f), fade, scale);
            else
                GoldLine(dl, m0.X - (4f * scale), m1.X + (4f * scale), Y(lv), fade, scale);
        }
        else if (hasLast)
        {
            // Before the first hold: where the last shot's power was, a small gold notch on the right edge.
            var gy = Y(input.LastPower);
            dl.AddTriangleFilled(new Vector2(m1.X - (1f * scale), gy), new Vector2(m1.X + (6f * scale), gy - (4f * scale)), new Vector2(m1.X + (6f * scale), gy + (4f * scale)), Col(1f, 0.82f, 0.2f, 0.55f));
        }

        // The ruler: ticks at 25 / 50 / 75 / 100% outside the pill, bare numbers (the unit is on top), full power brighter.
        var marks = CarryMarks();
        var pinPower = PinPadPower();
        using (Fonts.Caption.Push())
        {
            var labelH = ImGui.GetTextLineHeight();
            for (var i = 1; i <= 4; i++)
            {
                var y = Y(i / 4f);
                dl.AddLine(new Vector2(m0.X - (6f * scale), y), new Vector2(m0.X - (2f * scale), y), Col(1f, 1f, 1f, 0.4f * MathF.Max(fade, 0.6f)), Ui.Px(1f));
                if (marks == null || (pinPower is { } pin && MathF.Abs(Y(pin) - y) < labelH * 0.7f && i < 4))
                    continue;
                var text = rulerLabel.Get((int)MathF.Round(marks.DistanceAt(i / 4f)));
                var ts = ImGui.CalcTextSize(text);
                var ink = i == 4 ? Palette.BookText : CaptionColor;
                DrawTextInCurrentFont(dl, new Vector2(m0.X - (8f * scale) - ts.X, y - (ts.Y / 2f)), ImGui.GetColorU32(ink with { W = ink.W * MathF.Max(fade, 0.85f) }), text);
            }

            // Over the pill: the unit while idle, the power while it's chosen.
            string? top = null;
            var topInk = CaptionColor;
            if (level is { } lv2 && !showLast)
            {
                top = percentLabel.Get((int)MathF.Round(lv2 * 100f));
                topInk = Palette.Accent;
            }
            else if (marks != null)
            {
                top = "yalms";
            }

            if (top != null)
            {
                var ts = ImGui.CalcTextSize(top);
                DrawTextInCurrentFont(dl, new Vector2(cx - (ts.X / 2f), start.Y), ImGui.GetColorU32(topInk with { W = topInk.W * MathF.Max(fade, 0.85f) }), top);
            }
        }

        // The pin's flag on the right edge, at the power that reaches it.
        if (pinPower is { } pp)
        {
            var y = Y(pp);
            dl.AddLine(new Vector2(m1.X + (1f * scale), y), new Vector2(m1.X + (6f * scale), y), Col(1f, 0.82f, 0.2f, fade), 2f * scale);
            var foot = new Vector2(m1.X + (6f * scale), y);
            var tip = foot - new Vector2(0f, 13f * scale);
            dl.AddLine(foot, tip, Col(0.95f, 0.93f, 0.88f, fade), 1.2f * scale);
            dl.AddTriangleFilled(tip, tip + new Vector2(9f * scale, 3f * scale), tip + new Vector2(0f, 6f * scale), Col(0.86f, 0.24f, 0.22f, fade));
        }

        var pure = input.Picking ? lastShotPure : MathF.Abs(input.LastSpin) < StraightSpin;
        if (pure && hasLast && since >= 0f && since < 1f)
        {
            var size = TextSize(Fonts.Display, PerfectText);
            var pos = new Vector2(cx - (size.X / 2f), m0.Y - size.Y - (6f * scale) - (12f * scale * since));
            var k = 1f - (since * since);
            using (Fonts.Display.Push())
            {
                DrawTextInCurrentFont(dl, pos + new Vector2(1.5f * scale, 1.5f * scale), Col(0f, 0f, 0f, 0.7f * k), PerfectText);
                DrawTextInCurrentFont(dl, pos, Col(1f, 0.85f, 0.3f, k), PerfectText);
            }
        }

        DrawMeterVerdict(dl, new Vector2(ImGui.GetWindowPos().X, Y(input.LastPower)), scale);
        dl.AddRect(m0, m1, C(1f, 1f, 1f, 0.08f), r, ImDrawFlags.None, Ui.Px(1f));
        dl.PopClipRect();

        // The meter is only a picture: holding is on the swing button. Its area is a Dummy, so dragging it moves the HUD.
        ImGui.SetCursorScreenPos(new Vector2(start.X, start.Y));
        ImGui.Dummy(new Vector2(contentW, capH + meterH));
        meterContentWidth = contentW / scale;
        return false;
    }

    /// <summary>The centre of the meter this frame (screen x): the swing button sits under it.</summary>
    private float meterX;

    /// <summary>
    /// The power band inside the pill from its bottom up to <paramref name="topY"/> (power <paramref name="level"/>):
    /// a round foot in the first colour, then the green → yellow → red gradient in short steps, so a band to 40% ends
    /// in yellow-green and only a full one reaches red.
    /// </summary>
    private static void FillMeter(ImDrawListPtr dl, float x0, float x1, float bottomY, float topY, float footR, float level, float alpha)
    {
        // The round foot: only its lower half (the band covers the upper half, and painting both doubles the colour
        // there, a visible seam across the foot).
        var footC = new Vector2((x0 + x1) / 2f, bottomY);
        dl.PathArcTo(footC, footR, 0f, MathF.PI, 20);
        dl.PathFillConvex(ImGui.GetColorU32(PowerVec(0f, alpha)));
        if (topY >= bottomY - 0.5f)
            return;
        const int steps = 16;
        var total = bottomY - topY;
        for (var i = 0; i < steps; i++)
        {
            var yA = bottomY - (total * i / steps);
            var yB = bottomY - (total * (i + 1) / steps);
            var cA = ImGui.GetColorU32(PowerVec(level * i / steps, alpha));
            var cB = ImGui.GetColorU32(PowerVec(level * (i + 1) / steps, alpha));
            dl.AddRectFilledMultiColor(new Vector2(x0, yB), new Vector2(x1, yA), cB, cB, cA, cA);
        }
    }

    /// <summary>
    /// The round swing button under the meter: two short lines (HOLD / POWER → LET GO / SET POWER → HOLD / SPIN in gold
    /// → LET GO / TO HIT), two step dots above it, and when you can't hit, why (in small text under it).
    /// </summary>
    private bool DrawSwingButton(Plugin.AddressInfo address)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var d = SwingButtonSize * scale * Fonts.Scale;
        var canHit = address.CanHit;
        var (line1, line2, step, detail) = SwingState(address);
        var dl = ImGui.GetWindowDrawList();

        var top = ImGui.GetCursorScreenPos().Y + (10f * scale);
        var centre = new Vector2(meterX, top + (d / 2f));

        bool active;
        bool hovered;
        using (ImRaii.Disabled(!canHit))
        {
            ImGui.SetCursorScreenPos(centre - new Vector2(d / 2f));
            ImGui.InvisibleButton("###shotHold", new Vector2(d, d));
            active = ImGui.IsItemActive();
            hovered = ImGui.IsItemHovered();
        }

        var input = Input;

        // Never cut by the window's edge (the ring and its shadow reach a little past the button).
        var vp = ImGuiHelpers.MainViewport;
        dl.PushClipRect(vp.Pos, vp.Pos + vp.Size, false);

        // The ring of the plate around it, then the face: gold in the spin step, the button grey otherwise.
        dl.AddCircleFilled(centre + new Vector2(0f, 2f * scale), (d / 2f) + (5f * scale), Col(0f, 0f, 0f, 0.3f), 40);
        dl.AddCircleFilled(centre, (d / 2f) + (4f * scale), ImGui.GetColorU32(Palette.WithAlpha(Palette.Book, 0.96f)), 40);
        // The spin step (and a moment after the hit): the button becomes the ball, struck left of centre for a draw,
        // right for a fade, as golf games picture spin on the ball. The marker sweeps across its face.
        var since = (float)(ImGui.GetTime() - input.LastHitTime);
        var afterHit = input.HasLastShot && !input.HoldingPower && !input.PowerLocked && since >= 0f && since < LastShotSeconds;
        // The timed sweep only: the button becomes the ball for the spin's hold.
        var ballFace = !input.Picking && ((canHit && step == 2) || afterHit);
        if (ballFace)
        {
            var shown = input.HoldingSpin ? input.Spin : afterHit ? input.LastSpin : (float?)null;
            DrawBallFace(dl, centre, d / 2f, shown, false, active || hovered, afterHit ? since : -1f, scale);
        }
        else
        {
            Vector4 face = canHit
                ? (active ? new Vector4(0.34f, 0.36f, 0.31f, 1f) : hovered ? new Vector4(0.27f, 0.29f, 0.25f, 1f) : new Vector4(0.20f, 0.22f, 0.19f, 1f))
                : new Vector4(0.16f, 0.17f, 0.15f, 1f);
            dl.AddCircleFilled(centre, d / 2f, ImGui.GetColorU32(face), 40);
            dl.AddCircle(centre, d / 2f, Col(1f, 1f, 1f, 0.10f), 40, Ui.Px(1f));

            // Two lines, each in the largest font that fits the face.
            var ink = canHit ? Palette.BookText : CaptionColor;
            var room = d * 0.82f;
            var f1 = TextSize(Fonts.Body, line1).X <= room ? Fonts.Body : Fonts.Caption;
            var l1 = TextSize(f1, line1);
            var l2 = TextSize(Fonts.Caption, line2);
            var ty = centre.Y - ((l1.Y + l2.Y) / 2f);
            DrawText(dl, f1, new Vector2(centre.X - (l1.X / 2f), ty), ImGui.GetColorU32(ink), line1);
            DrawText(dl, Fonts.Caption, new Vector2(centre.X - (l2.X / 2f), ty + l1.Y), ImGui.GetColorU32(ink with { W = ink.W * 0.85f }), line2);
        }

        // Step dots on the ring's top (the sweep's two holds): filled = now or done.
        if (step > 0 && !input.Picking)
        {
            for (var k = 0; k < 2; k++)
            {
                var ang = (-90f - 14f + (k * 28f)) * MathF.PI / 180f;
                var p = centre + (new Vector2(MathF.Cos(ang), MathF.Sin(ang)) * ((d / 2f) + (11f * scale)));
                var on = k == 0 || step == 2;
                if (on)
                    dl.AddCircleFilled(p, 2.8f * scale, ImGui.GetColorU32(Palette.BookText));
                else
                    dl.AddCircle(p, 2.8f * scale, ImGui.GetColorU32(Palette.BookText), 0, 1.2f * scale);
            }
        }

        dl.PopClipRect();

        ImGui.SetCursorScreenPos(new Vector2(ImGui.GetWindowPos().X + ImGui.GetStyle().WindowPadding.X, centre.Y + (d / 2f) + (8f * scale)));
        if (ballFace && !afterHit)
            detail = input.HoldingSpin ? SpinCaption(input.Spin) : Config.Shot.ClickToToggle ? "Click for spin" : "Hold for spin";
        if (detail != null)
        {
            // On its own small plate: it sits over the game, not on the meter's.
            using (Fonts.Caption.Push())
            {
                var avail = FloatingContentWidth * scale;
                var size = ImGui.CalcTextSize(detail, false, avail);
                var p = ImGui.GetCursorScreenPos() + new Vector2(MathF.Max(0f, (avail - size.X) / 2f), 0f);
                PlateRect(dl, p - new Vector2(9f * scale, 3f * scale), p + size + new Vector2(9f * scale, 3f * scale), false, (size.Y / 2f) + (3f * scale));
                ImGui.SetCursorScreenPos(p);
                ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + size.X + 1f);
                ImGui.TextColored(Palette.BookText, detail);
                ImGui.PopTextWrapPos();
            }

            ImGui.Dummy(new Vector2(0f, 4f * scale)); // room for the note's plate under the text
        }
        else
        {
            // The note's line is kept even when empty, so the HUD doesn't grow (a frame late) when one appears.
            ImGui.Dummy(new Vector2(0f, TextSize(Fonts.Caption, "0").Y));
            ImGui.Dummy(new Vector2(0f, 4f * scale));
        }

        return canHit && active;
    }

    /// <summary>
    /// The swing button as the ball: a cream face with a few dimples, a faint straight zone down its middle, DRAW and
    /// FADE arrows beside it, and the strike point (<paramref name="spin"/> -1..1, or none before the sweep) as a dark dot
    /// across its middle. Just after the hit (<paramref name="sinceHit"/> ≥ 0) a ring bursts from the strike point.
    /// </summary>
    private void DrawBallFace(ImDrawListPtr dl, Vector2 c, float r, float? spin, bool ghost, bool lit, float sinceHit, float scale)
    {
        dl.AddCircleFilled(c, r, ImGui.GetColorU32(lit ? new Vector4(0.98f, 0.97f, 0.93f, 1f) : new Vector4(0.93f, 0.92f, 0.88f, 1f)), 48);
        dl.AddCircleFilled(c + new Vector2(r * 0.18f, r * 0.22f), r * 0.78f, ImGui.GetColorU32(new Vector4(0.80f, 0.79f, 0.75f, 0.35f)), 40);
        for (var k = 0; k < 9; k++)
        {
            var ang = k * 0.7f + 0.4f;
            var rr = r * (0.35f + (0.45f * ((k * 37 % 10) / 10f)));
            dl.AddCircleFilled(c + new Vector2(MathF.Cos(ang) * rr, MathF.Sin(ang) * rr), r * 0.05f, ImGui.GetColorU32(new Vector4(0.6f, 0.6f, 0.58f, 0.35f)), 8);
        }

        // The straight zone: a pale gold band down the middle.
        var band = r * StraightSpin * 2.4f;
        dl.AddRectFilled(new Vector2(c.X - band, c.Y - (r * 0.8f)), new Vector2(c.X + band, c.Y + (r * 0.8f)), ImGui.GetColorU32(new Vector4(0.86f, 0.70f, 0.20f, 0.30f)), band);
        dl.AddLine(new Vector2(c.X, c.Y - (r * 0.8f)), new Vector2(c.X, c.Y + (r * 0.8f)), ImGui.GetColorU32(new Vector4(0.55f, 0.45f, 0.15f, 0.6f)), Ui.Px(1f));
        dl.AddCircle(c, r, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.25f)), 48, Ui.Px(1f));

        // DRAW / FADE: small curve arrows in the ball's lower half, left and right (the strike point runs across the middle).
        var arrowCol = ImGui.GetColorU32(new Vector4(0.25f, 0.22f, 0.15f, 0.75f));
        DrawCurveArrow(dl, new Vector2(c.X - (r * 0.5f), c.Y + (r * 0.62f)), r * 0.3f, true, arrowCol);
        DrawCurveArrow(dl, new Vector2(c.X + (r * 0.5f), c.Y + (r * 0.62f)), r * 0.3f, false, arrowCol);

        if (spin is { } s)
        {
            var p = new Vector2(c.X + (s * r * SpinReach), c.Y);
            // Aiming (not yet pressed): a hollow ring where the club would strike; pressed: the solid strike point.
            if (ghost)
            {
                dl.AddCircle(p, 5.5f * scale, ImGui.GetColorU32(new Vector4(0.10f, 0.08f, 0.02f, 0.85f)), 16, 2f * scale);
            }
            else
            {
                dl.AddCircleFilled(p, 6.5f * scale, ImGui.GetColorU32(new Vector4(0.10f, 0.08f, 0.02f, 0.25f)), 16);
                dl.AddCircleFilled(p, 4.5f * scale, ImGui.GetColorU32(new Vector4(0.10f, 0.08f, 0.02f, 1f)), 16);
            }
            if (sinceHit >= 0f && sinceHit < 0.45f)
            {
                var k = 1f - (sinceHit / 0.45f);
                dl.AddCircle(p, (6f + (50f * sinceHit)) * scale, Col(1f, 0.82f, 0.2f, k), 0, 2.5f * scale);
            }
        }
    }

    /// <summary>The swing button's two lines, its step (1 power, 2 spin, 0 none) and why you can't hit, if so.</summary>
    private (string Line1, string Line2, int Step, string? Detail) SwingState(Plugin.AddressInfo address)
    {
        if (ballMoving)
            return ("...", string.Empty, 0, null);

        if (!address.CanHit)
        {
            if (address.BallReady && address.Distance > Config.Shot.AddressDistance)
                return ("WALK", "UP", 0, null);
            return ("CAN'T", "HIT", 0, address.Reason);
        }

        var click = Config.Shot.ClickToToggle;
        if (Input.Picking)
            return Input.HoldingPower ? (click ? "CLICK" : "LET GO", "TO HIT", 1, null) : (click ? "CLICK" : "HOLD", "POWER", 1, null);
        if (Input.HoldingSpin)
            return (click ? "CLICK" : "LET GO", "TO HIT", 2, null);
        if (Input.PowerLocked)
            return (click ? "CLICK" : "HOLD", "SPIN", 2, null);
        if (Input.HoldingPower)
            return (click ? "CLICK" : "LET GO", "TO SET", 1, null);
        return (click ? "CLICK" : "HOLD", "POWER", 1, null);
    }

    /// <summary>
    /// The floating look's verdict: on its own small plate just left of the meter, level with the shot's power, one
    /// line per part ("CARRY 89 y" / "ROLL 22 y" / "FADE 41%"), gold when it stopped near the pin.
    /// </summary>
    private void DrawMeterVerdict(ImDrawListPtr dl, Vector2 rightMid, float scale)
    {
        if (CurrentVerdict(out var alpha) is not { } v || alpha <= 0.01f)
            return;

        var parts = v.Text.Split(HudText.Separator);
        using (Fonts.Caption.Push())
        {
            var lineH = ImGui.GetTextLineHeight();
            var w = 0f;
            foreach (var part in parts)
                w = MathF.Max(w, ImGui.CalcTextSize(part).X);
            var pad = new Vector2(9f, 6f) * scale;
            var size = new Vector2(w, lineH * parts.Length) + (pad * 2f);
            var max = new Vector2(rightMid.X - (6f * scale), rightMid.Y + (size.Y / 2f));
            var min = max - size;
            dl.AddRectFilled(min + new Vector2(0f, 2f * scale), max + new Vector2(0f, 3f * scale), Col(0f, 0f, 0f, 0.28f * alpha), 8f * scale);
            dl.AddRectFilled(min, max, ImGui.GetColorU32(Palette.WithAlpha(Palette.Book, 0.96f * alpha)), 8f * scale);
            var ink = v.NearPin ? Palette.Accent : Palette.BookText;
            for (var k = 0; k < parts.Length; k++)
            {
                var ts = ImGui.CalcTextSize(parts[k]);
                DrawTextInCurrentFont(dl, new Vector2(max.X - pad.X - ts.X, min.Y + pad.Y + (k * lineH)), ImGui.GetColorU32(ink with { W = alpha }), parts[k]);
            }
        }
    }
}

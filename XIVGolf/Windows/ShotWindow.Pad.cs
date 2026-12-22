using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using XIVGolf.Physics;

namespace XIVGolf.Windows;

/// <summary>The shot pad: power up, spin across, the charging power band, the locked lines and the hit effects.</summary>
public sealed partial class ShotWindow
{
    /// <summary>The power band's colour stops (the Accessibility colour set's).</summary>
    private static Vector3[] PowerStops => Palette.PowerStops;

    /// <summary>How strongly the shot pad is drawn while the ball moves.</summary>
    private const float FlightGridAlpha = 0.35f;

    /// <summary>How strongly the shot pad is drawn while you can't hit (not at the ball).</summary>
    private const float IdleGridAlpha = 0.45f;

    /// <summary>A spin locked this close to 0 counts as straight (and flashes "PERFECT!").</summary>
    private const float StraightSpin = 0.05f;

    /// <summary>How long the last shot (power line, spin point, captions) stays on the pad after the hit, besides the flight.</summary>
    private const double LastShotSeconds = 1.2;

    private const string PerfectText = HudText.PureStrike;

    /// <summary>"18 y": a tick's distance, whole yalms (the marks are estimates; tenths would be false precision).</summary>
    private readonly TextCache<int> tickLabel = new(y => Ui.Inv($"{y} y"));

    /// <summary>The pad's top label: what full power carries with this club ("MAX 118 y").</summary>
    private readonly TextCache<int> maxLabel = new(y => Ui.Inv($"MAX {y} y"));

    private readonly TextCache<(bool Putter, float Power)> powerCaption = new(k => Ui.Inv($"{(k.Putter ? "PUTTER" : "POWER")} {k.Power * 100:F0}%"));
    private readonly TextCache<float> spinCaption = new(SpinCaption);

    /// <summary>The power band's colour at <paramref name="f"/> (0..1) as RGB 0..255, for the in-world aim arrow.</summary>
    public static Vector3 PowerRgb(float f)
    {
        var v = PowerVec(f, 1f);
        return new Vector3(v.X, v.Y, v.Z) * 255f;
    }

    /// <summary>
    /// The shot pad: power bottom (0%) to top (100%), spin left (-100%, draw) to right (+100%, fade). A dark rounded
    /// pad with a few power ticks, a thin centre line, a pale "straight" zone around it, a faint tint at the far edges
    /// and draw / fade arrows in the bottom corners. Before the first hold, a faint gold ghost of the last shot's
    /// power × spin. While power sweeps, a rounded green → yellow → red band (see <see cref="DrawPowerBand"/>) fills
    /// up to the moving line; once locked it's a gold line. Then the spin line sweeps and the crossing point pulses;
    /// the hit flashes. Holding on the pad works like holding the button. Returns whether the pad is being held.
    /// </summary>
    private bool DrawPad(bool canHit)
    {
        var dl = ImGui.GetWindowDrawList();
        var scale = ImGuiHelpers.GlobalScale;
        var now = ImGui.GetTime();
        var time = (float)now;
        var input = Input;
        var power = input.Power;
        var hasLast = input.HasLastShot;
        var hitTime = input.LastHitTime;
        var lastPower = input.LastPower;
        var lastSpin = input.LastSpin;

        // Dimmed while the ball moves (the window stays open, faded) or while you can't hit.
        var fade = ballMoving ? FlightGridAlpha : canHit ? 1f : IdleGridAlpha;
        uint C(float cr, float cg, float cb, float ca = 1f) => Col(cr, cg, cb, ca * fade);

        // Floating: a ruler gutter on the left (yalm ticks and labels outside the gauge, like the yardage numbers
        // down the side of a golf game's meter), a taller gauge with rounder ends. Panel: the pad as it was.
        var start = ImGui.GetCursorScreenPos();
        var gutter = 0f;
        if (floating)
        {
            using (Fonts.Caption.Push())
                gutter = ImGui.CalcTextSize("000 y").X + (12f * scale);
        }

        var w = MathF.Max(120f * scale, ImGui.GetContentRegionAvail().X - gutter);
        var h = floating ? Math.Clamp(w * 0.85f, 150f * scale, 250f * scale) : Math.Clamp(w * 0.62f, 130f * scale, 200f * scale);
        var p = start + new Vector2(gutter, 0f);
        var q = p + new Vector2(w, h);
        gaugeLeft = p.X;
        gaugeWidth = w;
        var rounding = (floating ? 14f : 8f) * scale;
        var inset = 4f * scale;
        var a = p + new Vector2(inset, inset);
        var b = q - new Vector2(inset, inset);
        var iw = b.X - a.X;
        var ih = b.Y - a.Y;
        float YOf(float v) => b.Y - (ih * Math.Clamp(v, 0f, 1f));
        float XOf(float s) => a.X + (iw * ((Math.Clamp(s, -1f, 1f) + 1f) / 2f));
        var midX = XOf(0f);
        var hairline = Ui.Px(1f);

        // The pad.
        dl.AddRectFilled(p, q, C(0.09f, 0.09f, 0.11f, 0.94f), rounding);

        // Spin: a faint tint at the far edges only, a pale "straight" zone around the centre.
        var edgeW = iw * 0.16f;
        var tint = C(0.9f, 0.3f, 0.25f, 0.16f);
        var clear = C(0.9f, 0.3f, 0.25f, 0f);
        dl.AddRectFilledMultiColor(a, new Vector2(a.X + edgeW, b.Y), tint, clear, clear, tint);
        dl.AddRectFilledMultiColor(new Vector2(b.X - edgeW, a.Y), b, clear, tint, tint, clear);

        var pale = C(1f, 1f, 1f, 0.06f);
        var paleClear = C(1f, 1f, 1f, 0f);
        var coreL = XOf(-StraightSpin);
        var coreR = XOf(StraightSpin);
        var softL = XOf(-0.2f);
        var softR = XOf(0.2f);
        dl.AddRectFilledMultiColor(new Vector2(softL, a.Y), new Vector2(coreL, b.Y), paleClear, pale, pale, paleClear);
        dl.AddRectFilled(new Vector2(coreL, a.Y), new Vector2(coreR, b.Y), C(1f, 1f, 1f, 0.08f));
        dl.AddRectFilledMultiColor(new Vector2(coreR, a.Y), new Vector2(softR, b.Y), pale, paleClear, paleClear, pale);
        dl.AddLine(new Vector2(midX, a.Y + (2f * scale)), new Vector2(midX, b.Y - (2f * scale)), C(1f, 1f, 1f, 0.2f), hairline);

        // A few power ticks on both sides (25 / 50 / 75%), labelled with their distance further down (over the band).
        var tickCol = C(1f, 1f, 1f, 0.3f);
        for (var i = 1; i < 4; i++)
        {
            var y = YOf(i / 4f);
            var len = (i == 2 ? 9f : 5f) * scale;
            if (!floating)
                dl.AddLine(new Vector2(a.X, y), new Vector2(a.X + len, y), tickCol, hairline);
            dl.AddLine(new Vector2(b.X - len, y), new Vector2(b.X, y), tickCol, hairline);
        }

        var marks = CarryMarks();
        var pinPower = PinPadPower();

        // Draw (curves left) and fade (curves right) in the bottom corners.
        var glyph = 11f * scale;
        var glyphCol = C(1f, 1f, 1f, 0.35f);
        DrawCurveArrow(dl, new Vector2(a.X + (17f * scale), b.Y - (5f * scale)), glyph, true, glyphCol);
        DrawCurveArrow(dl, new Vector2(b.X - (17f * scale), b.Y - (5f * scale)), glyph, false, glyphCol);

        var showLast = hasLast && !input.HoldingPower && !input.PowerLocked && (ballMoving || now - hitTime < LastShotSeconds);

        if (input.HoldingPower)
        {
            // The charging band and the moving line with a soft glow.
            var y = YOf(power);
            DrawPowerBand(dl, a, b, power, fade, scale, time, !Config.ReducedEffects);
            GlowLine(dl, new Vector2(a.X, y), new Vector2(b.X, y), PowerVec(power, 1f), fade, scale);
        }
        else if (input.PowerLocked)
        {
            GoldLine(dl, a.X, b.X, YOf(power), fade, scale);
        }
        else if (showLast)
        {
            GoldLine(dl, a.X, b.X, YOf(lastPower), fade, scale);
            var point = new Vector2(XOf(lastSpin), YOf(lastPower));
            dl.AddCircleFilled(point, 5f * scale, C(0f, 0f, 0f, 0.6f));
            dl.AddCircleFilled(point, 3.5f * scale, C(1f, 0.95f, 0.8f));
        }
        else if (hasLast)
        {
            // Before the first hold: a faint gold "ghost" of the last shot (power × spin) to calibrate the timing on.
            var point = new Vector2(XOf(lastSpin), YOf(lastPower));
            var ghostLine = C(1f, 0.82f, 0.2f, 0.1f);
            dl.AddLine(new Vector2(a.X, point.Y), new Vector2(b.X, point.Y), ghostLine, hairline);
            dl.AddLine(new Vector2(point.X, a.Y), new Vector2(point.X, b.Y), ghostLine, hairline);
            dl.AddCircle(point, 5.5f * scale, C(1f, 0.82f, 0.2f, 0.3f), 0, 1.2f * scale);
            dl.AddCircleFilled(point, 2.8f * scale, C(1f, 0.82f, 0.2f, 0.4f));

            // The last shot's distance beside the ghost (on its left when it sits near the right edge), to correct by feel.
            if (LastShotDistance is { } last && last >= 0.5f)
            {
                using (Fonts.Caption.Push())
                {
                    var text = tickLabel.Get((int)MathF.Round(last));
                    var ts = ImGui.CalcTextSize(text);
                    var x = point.X + (10f * scale) + ts.X < b.X - (4f * scale) ? point.X + (10f * scale) : point.X - (10f * scale) - ts.X;
                    var y = MathF.Max(a.Y, point.Y - ts.Y - (4f * scale));
                    var ghostAlpha = MathF.Max(fade, 0.85f);
                    DrawTextInCurrentFont(dl, new Vector2(x, y) + new Vector2(1f, 1f), Col(0f, 0f, 0f, 0.7f * ghostAlpha), text);
                    DrawTextInCurrentFont(dl, new Vector2(x, y), Col(1f, 0.82f, 0.2f, 0.9f * ghostAlpha), text);
                }
            }
        }

        // The pin tick: a short gold mark at the power that reaches the pin, with a small pennant on the left edge.
        if (pinPower is { } pp)
            DrawPinTick(dl, a.X, b.X, YOf(pp), fade, scale);

        if (floating)
            DrawRuler(dl, p.X, YOf, marks, pinPower, fade, scale);
        else if (marks != null && CurrentVerdict(out _) == null)
            DrawPadDistances(dl, a, b, YOf, marks, pinPower, input.PowerLocked ? YOf(power) : showLast ? YOf(lastPower) : null, fade, scale);

        if (input.HoldingSpin)
        {
            // The spin line (whiter in the middle, warmer towards the edges) and the pulsing crossing point.
            var spin = input.Spin;
            var x = XOf(spin);
            var warm = Math.Clamp(MathF.Abs(spin), 0f, 1f);
            var lineCol = Vector4.Lerp(new Vector4(1f, 1f, 1f, 1f), new Vector4(1f, 0.6f, 0.45f, 1f), warm);
            GlowLine(dl, new Vector2(x, a.Y), new Vector2(x, b.Y), lineCol, fade, scale);

            var point = new Vector2(x, YOf(power));
            var pulse = Config.ReducedEffects ? 1f : 1f + (0.25f * MathF.Sin(time * 12f));
            dl.AddCircleFilled(point, 9f * scale * pulse, C(1f, 1f, 1f, 0.15f));
            dl.AddCircleFilled(point, 6f * scale, C(0f, 0f, 0f, 0.6f));
            dl.AddCircleFilled(point, 4.5f * scale * pulse, C(1f, 1f, 1f));
        }

        // Captions: the locked power at the top left ("PUTTER 60%" with the putter: its share of the putter's range),
        // the spin of the last shot at the top right. With the putter in hand and nothing locked, a faint "PUTTER".
        var capFade = MathF.Max(fade, 0.6f);
        var capY = a.Y + (3f * scale);
        var capX = a.X + (14f * scale);
        string? powerText = null;
        var powerTextCol = 0u;
        if (input.PowerLocked || showLast)
        {
            var pw = input.PowerLocked ? power : lastPower;
            var putter = input.PowerLocked ? input.PutterActive : input.LastPutter;
            powerText = powerCaption.Get((putter, pw));
            powerTextCol = Col(1f, 0.82f, 0.2f, capFade);
        }
        else if (input.PutterActive)
        {
            powerText = "PUTTER";
            powerTextCol = Col(1f, 0.82f, 0.2f, 0.55f * capFade);
        }

        var spinText = showLast ? spinCaption.Get(lastSpin) : null;
        var spinTextX = spinText != null ? b.X - (14f * scale) - TextSize(Fonts.Caption, spinText).X : 0f;
        if (powerText != null || spinText != null)
        {
            using (Fonts.Caption.Push())
            {
                if (powerText != null)
                    DrawTextInCurrentFont(dl, new Vector2(capX, capY), powerTextCol, powerText);
                if (spinText != null)
                    DrawTextInCurrentFont(dl, new Vector2(spinTextX, capY), Col(0.95f, 0.95f, 0.95f, capFade), spinText);
            }
        }

        // The hit: a ring bursting from the chosen point and a gold flash of the pad's border (not faded).
        var since = (float)(now - hitTime);
        if (hasLast && since >= 0f && since < 0.45f)
        {
            var k = 1f - (since / 0.45f);
            var point = new Vector2(XOf(lastSpin), YOf(lastPower));
            dl.AddCircle(point, (6f + (50f * since)) * scale, Col(1f, 1f, 1f, k), 0, 2.5f * scale);
            dl.AddRect(p, q, Col(1f, 0.82f, 0.2f, k), rounding, ImDrawFlags.None, 2.5f * scale);
        }

        // "PERFECT!" for a straight spin, rising and fading (purely visual).
        if (hasLast && MathF.Abs(lastSpin) < StraightSpin && since >= 0f && since < 1f)
        {
            var size = TextSize(Fonts.Display, PerfectText);
            var pos = new Vector2(((a.X + b.X) / 2f) - (size.X / 2f), a.Y + (ih * 0.3f) - (size.Y / 2f) - (12f * scale * since));
            var k = 1f - (since * since);
            using (Fonts.Display.Push())
            {
                DrawTextInCurrentFont(dl, pos + new Vector2(1.5f * scale, 1.5f * scale), Col(0f, 0f, 0f, 0.7f * k), PerfectText);
                DrawTextInCurrentFont(dl, pos, Col(1f, 0.85f, 0.3f, k), PerfectText);
            }
        }

        DrawPadVerdict(dl, a, b, scale);

        dl.AddRect(p, q, C(1f, 1f, 1f, 0.08f), rounding, ImDrawFlags.None, hairline);

        ImGui.SetCursorScreenPos(p);
        ImGui.InvisibleButton("##shotGrid", new Vector2(w, h));
        if (floating)
            ImGui.SetCursorScreenPos(new Vector2(start.X, ImGui.GetCursorScreenPos().Y)); // the next row starts at the gutter again
        return canHit && ImGui.IsItemActive();
    }

    /// <summary>Left edge and width (screen px) of the gauge drawn this frame: the hold button lines up under it.</summary>
    private float gaugeLeft;
    private float gaugeWidth;

    /// <summary>
    /// Floating look: the ruler down the gauge's left side, outside it. Ticks at 25 / 50 / 75 / 100% with their
    /// distances right-aligned against the gauge; the top one (full power) in full ink, the others in the caption grey.
    /// Without distances (the aid is off) just the ticks. A label the pin tick would cover is left out.
    /// </summary>
    private void DrawRuler(ImDrawListPtr dl, float gaugeX, Func<float, float> yOf, CarryTable? marks, float? pinPower, float fade, float scale)
    {
        var tickCol = Col(1f, 1f, 1f, 0.35f * MathF.Max(fade, 0.6f));
        using (Fonts.Caption.Push())
        {
            var labelH = ImGui.GetTextLineHeight();
            for (var i = 1; i <= 4; i++)
            {
                var y = yOf(i / 4f);
                var len = (i == 2 || i == 4 ? 6f : 4f) * scale;
                dl.AddLine(new Vector2(gaugeX - len - (2f * scale), y), new Vector2(gaugeX - (2f * scale), y), tickCol, Ui.Px(1f));
                if (marks == null)
                    continue;
                if (pinPower is { } pin && MathF.Abs(yOf(pin) - y) < labelH * 0.8f)
                    continue;

                var text = tickLabel.Get((int)MathF.Round(marks.DistanceAt(i / 4f)));
                var ts = ImGui.CalcTextSize(text);
                var pos = new Vector2(gaugeX - len - (5f * scale) - ts.X, y - (labelH / 2f));
                var ink = i == 4 ? Palette.BookText : CaptionColor;
                DrawTextInCurrentFont(dl, pos, ImGui.GetColorU32(ink with { W = ink.W * MathF.Max(fade, 0.85f) }), text);
            }
        }
    }

    /// <summary>
    /// Panel look: the ticks' distances just inside the left edge and full power in the top right corner; a label the
    /// pin tick or the locked power's gold line would cover is left out.
    /// </summary>
    private void DrawPadDistances(ImDrawListPtr dl, Vector2 a, Vector2 b, Func<float, float> yOf, CarryTable marks, float? pinPower, float? lineY, float fade, float scale)
    {
        var input = Input;
        uint C(float cr, float cg, float cb, float ca = 1f) => Col(cr, cg, cb, ca * fade);
        using (Fonts.Caption.Push())
        {
            var labelH = ImGui.GetTextLineHeight();
            for (var i = 1; i < 4; i++)
            {
                var y = yOf(i / 4f);
                if (pinPower is { } pin && MathF.Abs(yOf(pin) - y) < labelH * 0.8f)
                    continue;
                if (lineY is { } ly && MathF.Abs(ly - y) < labelH * 0.7f)
                    continue; // the locked power's gold line runs through it
                var text = tickLabel.Get((int)MathF.Round(marks.DistanceAt(i / 4f)));
                var pos = new Vector2(a.X + (12f * scale), y - (labelH / 2f));
                DrawTextInCurrentFont(dl, pos + new Vector2(1f, 1f), C(0f, 0f, 0f, 0.7f), text);
                DrawTextInCurrentFont(dl, pos, ImGui.GetColorU32(CaptionColor with { W = CaptionColor.W * MathF.Max(fade, 0.85f) }), text);
            }

            var top = a.Y + (4f * scale);
            if (!input.HoldingSpin && (lineY is not { } topLine || topLine - top > labelH * 1.3f))
            {
                var text = maxLabel.Get((int)MathF.Round(marks.DistanceAt(1f)));
                var ts = ImGui.CalcTextSize(text);
                var pos = new Vector2(b.X - (10f * scale) - ts.X, top);
                DrawTextInCurrentFont(dl, pos + new Vector2(1f, 1f), C(0f, 0f, 0f, 0.7f), text);
                DrawTextInCurrentFont(dl, pos, ImGui.GetColorU32(CaptionColor with { W = CaptionColor.W * MathF.Max(fade, 0.85f) }), text);
            }
        }
    }

    /// <summary>A line with a soft glow: two wider, faint strokes under a bright core.</summary>
    private static void GlowLine(ImDrawListPtr dl, Vector2 from, Vector2 to, Vector4 color, float fade, float scale)
    {
        dl.AddLine(from, to, Col(color.X, color.Y, color.Z, 0.10f * fade), 11f * scale);
        dl.AddLine(from, to, Col(color.X, color.Y, color.Z, 0.22f * fade), 6f * scale);
        dl.AddLine(from, to, Col(color.X, color.Y, color.Z, fade), 2.5f * scale);
    }

    /// <summary>The locked power: a solid gold line with small notches pointing in from both edges.</summary>
    private static void GoldLine(ImDrawListPtr dl, float left, float right, float y, float fade, float scale)
    {
        var gold = Col(1f, 0.82f, 0.2f, fade);
        dl.AddLine(new Vector2(left, y), new Vector2(right, y), Col(1f, 0.82f, 0.2f, 0.2f * fade), 8f * scale);
        dl.AddLine(new Vector2(left, y), new Vector2(right, y), gold, 3f * scale);
        var n = 5f * scale;
        dl.AddTriangleFilled(new Vector2(left + n, y), new Vector2(left, y - n), new Vector2(left, y + n), gold);
        dl.AddTriangleFilled(new Vector2(right - n, y), new Vector2(right, y - n), new Vector2(right, y + n), gold);
    }

    /// <summary>
    /// The pin tick: short gold marks pointing in from both edges at <paramref name="y"/> (the power that reaches the
    /// pin), the left one carrying a small pennant, like the flag it stands for.
    /// </summary>
    private static void DrawPinTick(ImDrawListPtr dl, float left, float right, float y, float fade, float scale)
    {
        var gold = Col(1f, 0.82f, 0.2f, fade);
        var dark = Col(0f, 0f, 0f, 0.6f * fade);
        var len = 10f * scale;
        dl.AddLine(new Vector2(left, y), new Vector2(left + len, y), dark, 4f * scale);
        dl.AddLine(new Vector2(right - len, y), new Vector2(right, y), dark, 4f * scale);
        dl.AddLine(new Vector2(left, y), new Vector2(left + len, y), gold, 2f * scale);
        dl.AddLine(new Vector2(right - len, y), new Vector2(right, y), gold, 2f * scale);

        // The pennant: a small triangle flying from the tick's inner end, above the line.
        var pole = new Vector2(left + len, y);
        var flagH = 8f * scale;
        var top = pole - new Vector2(0f, flagH + (3f * scale));
        dl.AddLine(pole, top, dark, 3.5f * scale);
        dl.AddLine(pole, top, gold, 1.5f * scale);
        var f1 = top;
        var f2 = top + new Vector2(9f * scale, flagH * 0.3f);
        var f3 = top + new Vector2(0f, flagH * 0.6f);
        dl.AddTriangleFilled(f1, f2, f3, gold);
    }

    /// <summary>A small arrow going up and bending left (draw) or right (fade), as the ball would curve seen from above.</summary>
    private static void DrawCurveArrow(ImDrawListPtr dl, Vector2 bottom, float size, bool left, uint col)
    {
        var s = left ? -1f : 1f;
        var p1 = bottom;
        var p2 = bottom + new Vector2(0f, -size);
        var p3 = bottom + new Vector2(s * size * 0.8f, -size * 1.15f);
        dl.AddBezierQuadratic(p1, p2, p3, col, Ui.Px(1.5f));
        var dir = Vector2.Normalize(p3 - p2);
        var side = new Vector2(-dir.Y, dir.X) * (size * 0.28f);
        dl.AddTriangleFilled(p3 + (dir * (size * 0.35f)), p3 + side, p3 - side, col);
    }

    /// <summary>
    /// The charging band from the pad's bottom up to <paramref name="power"/>: a rounded capsule whose colour runs
    /// through <see cref="PowerStops"/> by height (one gradient quad per stop interval, flat rounded caps at both
    /// ends), a soft glow around it in the colour of its top, a glossy strip down its left side and a faint shimmer
    /// rising through it. About a dozen draw calls.
    /// </summary>
    private void DrawPowerBand(ImDrawListPtr dl, Vector2 a, Vector2 b, float power, float fade, float scale, float time, bool shimmer)
    {
        var ih = b.Y - a.Y;
        var width = b.X - a.X;
        var top = b.Y - (ih * Math.Clamp(power, 0f, 1f));
        var height = b.Y - top;
        if (height < 1f || ih <= 0f || width <= 0f)
            return;

        const float bandAlpha = 0.62f;
        var headColor = PowerVec(power, 1f);

        // Soft outer glow: three slightly wider, faint rounded rects (they stay inside the pad's inset).
        for (var g = 3; g >= 1; g--)
        {
            var e = 1.3f * g * scale;
            dl.AddRectFilled(new Vector2(a.X - e, top - e), new Vector2(b.X + e, b.Y + e), Col(headColor.X, headColor.Y, headColor.Z, 0.05f * fade), (6f * scale) + e);
        }

        // Rounded caps (flat colour; they're only a few pixels tall) and the gradient body between them.
        var r = MathF.Min(6f * scale, MathF.Min(height / 2f, width / 2f));
        var bodyTop = top + r;
        var bodyBot = b.Y - r;
        if (r >= 0.5f)
        {
            dl.AddRectFilled(new Vector2(a.X, top), new Vector2(b.X, bodyTop), PowerColor(power, bandAlpha * fade), r, ImDrawFlags.RoundCornersTop);
            dl.AddRectFilled(new Vector2(a.X, bodyBot), b, PowerColor(0f, bandAlpha * fade), r, ImDrawFlags.RoundCornersBottom);
        }

        var intervals = PowerStops.Length - 1;
        for (var s = 0; s < intervals; s++)
        {
            // This stop interval's y range (y0 below, y1 above), clipped to the body.
            var y0 = MathF.Min(bodyBot, b.Y - (ih * s / intervals));
            var y1 = MathF.Max(bodyTop, b.Y - (ih * (s + 1) / intervals));
            if (y0 - y1 <= 0f)
                continue;

            var upper = PowerColor((b.Y - y1) / ih, bandAlpha * fade);
            var lower = PowerColor((b.Y - y0) / ih, bandAlpha * fade);
            dl.AddRectFilledMultiColor(new Vector2(a.X, y1), new Vector2(b.X, y0), upper, upper, lower, lower);
        }

        if (bodyBot - bodyTop < 2f * scale)
            return;

        // Gloss: a white strip down the left side of the body, fading to the right.
        var glossX = a.X + (3f * scale);
        var glossW = MathF.Min(24f * scale, width * 0.2f);
        dl.AddRectFilledMultiColor(
            new Vector2(glossX, bodyTop),
            new Vector2(glossX + glossW, bodyBot),
            Col(1f, 1f, 1f, 0.2f * fade),
            Col(1f, 1f, 1f, 0f),
            Col(1f, 1f, 1f, 0f),
            Col(1f, 1f, 1f, 0.2f * fade));

        // Shimmer: a soft light band rising from the bottom to the top of the body, about once a second.
        if (!shimmer)
            return;
        var phase = (time * 0.9f) % 1f;
        var cy = bodyBot - ((bodyBot - bodyTop) * phase);
        var hh = 10f * scale;
        var peak = 0.16f * MathF.Sin(phase * MathF.PI) * fade;
        float ShimmerAlpha(float yy) => peak * MathF.Max(0f, 1f - (MathF.Abs(yy - cy) / hh));

        var shTop = MathF.Max(bodyTop, cy - hh);
        if (cy - shTop > 0f)
            dl.AddRectFilledMultiColor(new Vector2(a.X, shTop), new Vector2(b.X, cy), Col(1f, 1f, 1f, ShimmerAlpha(shTop)), Col(1f, 1f, 1f, ShimmerAlpha(shTop)), Col(1f, 1f, 1f, peak), Col(1f, 1f, 1f, peak));

        var shBot = MathF.Min(bodyBot, cy + hh);
        if (shBot - cy > 0f)
            dl.AddRectFilledMultiColor(new Vector2(a.X, cy), new Vector2(b.X, shBot), Col(1f, 1f, 1f, peak), Col(1f, 1f, 1f, peak), Col(1f, 1f, 1f, ShimmerAlpha(shBot)), Col(1f, 1f, 1f, ShimmerAlpha(shBot)));
    }

    /// <summary>Power colour at <paramref name="f"/> (0..1), interpolated through <see cref="PowerStops"/>.</summary>
    private static Vector4 PowerVec(float f, float alpha)
    {
        var t = Math.Clamp(f, 0f, 1f) * (PowerStops.Length - 1);
        var i = Math.Min((int)t, PowerStops.Length - 2);
        var c = Vector3.Lerp(PowerStops[i], PowerStops[i + 1], t - i);
        return new Vector4(c, alpha);
    }

    private static uint PowerColor(float f, float alpha) => ImGui.ColorConvertFloat4ToU32(PowerVec(f, alpha));

    /// <summary>"STRAIGHT", "DRAW 18%" or "FADE 18%".</summary>
    private static string SpinCaption(float s) =>
        MathF.Abs(s) < StraightSpin ? "STRAIGHT" : s < 0 ? Ui.Inv($"DRAW {-s * 100:F0}%") : Ui.Inv($"FADE {s * 100:F0}%");
}

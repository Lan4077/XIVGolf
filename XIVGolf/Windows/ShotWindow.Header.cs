using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using XIVGolf.Course;
using XIVGolf.Physics;

namespace XIVGolf.Windows;

/// <summary>The top of the shot window: the close "x", the scoreboard, the pin distance and the wind.</summary>
public sealed partial class ShotWindow
{
    // Scoreboard texts, laid out by StatBlock and drawn together by DrawStats (one push per font).
    private readonly StatText[] statCaptions = new StatText[4];
    private readonly StatText[] statValues = new StatText[4];
    private int statCount;

    // Formatted strings, remade only when their value changes.
    private readonly TextCache<(int Index, int Count)> holeText = new(k => k.Count >= 0 ? $"{k.Index + 1}/{k.Count}" : $"{k.Index + 1}");
    private readonly TextCache<(string? Name, int Index)> holeNameText = new(k => MainWindow.CustomHoleName(k.Name, k.Index) ?? string.Empty);
    private readonly TextCache<int> parText = new(par => $"{par}");
    private readonly TextCache<int> strokeCaptionText = new(penalties => penalties > 0 ? $"STROKE +{penalties}" : "STROKE");
    private readonly TextCache<int> strokeText = new(strokes => $"{strokes + 1}");
    private readonly TextCache<float> pinText = new(degrees => degrees <= Ui.OnLineDegrees ? "ON LINE" : Ui.Inv($"PIN {degrees:F0}°"));
    private readonly TextCache<float> distanceText = new(d => Ui.Yalms(d));
    private readonly TextCache<float> heightText = new(dy => HudText.Separator + Ui.HeightDiff(dy));
    private readonly TextCache<float> windText = new(kmh => Ui.Inv($"{kmh:F0} km/h"));

    /// <summary>A text placed on the window's draw list: where, what, which colour.</summary>
    private readonly record struct StatText(Vector2 Pos, string Text, uint Color);

    /// <summary>
    /// A small drawn "x" in the top right corner that hides the window (there's no title bar). Drawn first, then the
    /// cursor goes back so the header starts at the top. Returns the width the header must leave free for it.
    /// </summary>
    private float DrawCloseButton()
    {
        var side = MathF.Round(Ui.Px(Ui.MinTargetPx));
        var start = ImGui.GetCursorPos();
        ImGui.SetCursorPos(new Vector2(start.X + ImGui.GetContentRegionAvail().X - side, start.Y));
        if (ImGui.InvisibleButton("##shotClose", new Vector2(side, side)))
            IsOpen = false;

        Ui.DrawCloseCross(ImGui.GetWindowDrawList(), ImGui.GetItemRectMin(), ImGui.GetItemRectMax(), ImGui.IsItemHovered(), ImGui.IsItemActive(), false, MathF.Round(Ui.Px(8f)));

        ImGui.SetCursorPos(start);
        return side + ImGui.GetStyle().ItemSpacing.X;
    }

    // ------------------------------------------------------------------ scoreboard

    /// <summary>
    /// Scoreboard blocks, each a small AXIS caption over a big TrumpGothic value: HOLE, PAR and STROKE (the score vs
    /// par lives in the game window). The drop button, when relevant, sits at the right end of this row with a clear
    /// gap before the close "x" (or right-aligned on its own line when the row is full).
    /// </summary>
    private void DrawScoreboard(Plugin.AddressInfo address, float reserveRight, bool withDrop = true, bool withDistance = false)
    {
        var course = plugin.Course;
        var round = course.Round;
        var gap = Ui.Px(floating ? 20f : 16f); // the hole card: airier, its row holds only the three numbers

        statCount = 0;
        if (round is { Finished: false } r && course.Hole(r.HoleIndex) is { } h)
        {
            var hole = holeText.Get((r.HoleIndex, course.Game?.Course.Holes.Count ?? -1));

            // The hole's own name, when it has one, is the only thing here not already on screen.
            var name = holeNameText.Get((h.Name, r.HoleIndex));
            StatBlock("HOLE", hole, Gold, name.Length > 0 ? name : null);

            ImGui.SameLine(0, gap);
            StatBlock("PAR", parText.Get(r.Par), White, null);

            ImGui.SameLine(0, gap);
            StatBlock(strokeCaptionText.Get(r.Penalties), strokeText.Get(r.Strokes), White, null);
        }
        else
        {
            StatBlock("MODE", "Practice", Gold, null);
        }

        // The hole card: how far the ball is from the pin, as a fourth number.
        if (withDistance && address.BallReady && course.LiveHole?.Cup is { } cup)
        {
            Vector3 ball;
            lock (plugin.Ball.Sync)
                ball = plugin.Ball.Position;
            ImGui.SameLine(0, gap);
            StatBlock("DISTANCE", distanceText.Get(new Vector2(cup.X - ball.X, cup.Z - ball.Z).Length()), White, null);
        }

        DrawStats();

        // A stuck ball: offer the drop at the right end of this row, away from the hit button, when it's possible
        // (or nearly: you're close but on a bad spot). With no drops left it stays, disabled, saying why.
        var noDropsLeft = course.Game != null && course.DropsLeft == 0 && round is { Finished: false } &&
                          address.BallReady && address.Distance <= course.Settings.DropMaxDistance;
        if (withDrop && (course.CheckDrop().Relevant || noDropsLeft))
            MainWindow.DrawDropButton(plugin, compact: true, reserveRight: reserveRight + Ui.Px(10f));
    }

    /// <summary>Lays out a caption (AXIS 12) centred over a big value (TrumpGothic 23); <see cref="DrawStats"/> draws them.</summary>
    private void StatBlock(string caption, string value, Vector4 color, string? tooltip)
    {
        var capSize = TextSize(Fonts.Caption, caption);
        var valSize = TextSize(Fonts.Display, value);
        var width = MathF.Max(capSize.X, valSize.X);
        var p = ImGui.GetCursorScreenPos();

        if (statCount < statCaptions.Length)
        {
            statCaptions[statCount] = new StatText(p + new Vector2((width - capSize.X) / 2f, 0), caption, ImGui.GetColorU32(CaptionColor));
            statValues[statCount] = new StatText(p + new Vector2((width - valSize.X) / 2f, capSize.Y), value, ImGui.GetColorU32(color));
            statCount++;
        }

        ImGui.Dummy(new Vector2(width, capSize.Y + valSize.Y));
    }

    /// <summary>Draws the texts laid out by <see cref="StatBlock"/>: all captions under one push, then all values.</summary>
    private void DrawStats()
    {
        if (statCount == 0)
            return;

        var dl = ImGui.GetWindowDrawList();
        using (Fonts.Caption.Push())
        {
            for (var i = 0; i < statCount; i++)
                DrawTextInCurrentFont(dl, statCaptions[i].Pos, statCaptions[i].Color, statCaptions[i].Text);
        }

        using (Fonts.Display.Push())
        {
            for (var i = 0; i < statCount; i++)
                DrawTextInCurrentFont(dl, statValues[i].Pos, statValues[i].Color, statValues[i].Text);
        }
    }

    // ------------------------------------------------------------------ pin and wind

    /// <summary>
    /// Left: the pin distance, big ("25.7 y"); no angle or height (the player judges those by eye).
    /// Right, on the number's line: the wind as an arrow relative to the aim (up = tailwind) and its speed.
    /// </summary>
    private void DrawPinAndWind(Plugin.AddressInfo address)
    {
        var dl = ImGui.GetWindowDrawList();
        var scale = ImGuiHelpers.GlobalScale;
        var course = plugin.Course;
        var hole = course.LiveHole;
        var start = ImGui.GetCursorScreenPos();
        var avail = ImGui.GetContentRegionAvail().X;
        var bodyH = ImGui.GetTextLineHeight();

        Vector3 ballPos;
        lock (plugin.Ball.Sync)
            ballPos = plugin.Ball.Position;

        // Measure first so both sides share the number line's height.
        string? distance = null;
        string? pin = null;
        string? caption = null;
        var pinSide = 0;
        var distSize = Vector2.Zero;
        var pinSize = Vector2.Zero;
        var capSize = Vector2.Zero;
        if (hole?.Cup is { } cup && address.BallReady)
        {
            // Compass bearings grow clockwise (0 = north, 90 = east), so a positive difference puts the pin to the
            // right of the aim.
            var toPin = new Vector3(cup.X - ballPos.X, 0, cup.Z - ballPos.Z);
            var off = Ui.Wrap180(Ball.BearingOf(toPin) - address.Bearing);
            var degrees = MathF.Round(MathF.Abs(off));
            pin = pinText.Get(degrees);
            if (degrees > Ui.OnLineDegrees)
                pinSide = off > 0 ? 1 : -1;

            distance = distanceText.Get(toPin.Length());
            caption = heightText.Get(cup.Y - ballPos.Y);
            distSize = TextSize(Fonts.Display, distance);
            pinSize = TextSize(Fonts.Caption, pin);
            capSize = TextSize(Fonts.Caption, caption);
            capSize.Y = MathF.Max(capSize.Y, pinSize.Y);
        }

        // Floating (the hole card): the wind as a round dial, bigger, its speed under it. Panel: arrow and speed in a row.
        var arrowD = floating ? MathF.Max(38f * scale, bodyH * 2.5f) : MathF.Max(22f * scale, bodyH * 1.4f);
        var lineH = floating ? distSize.Y : MathF.Max(distSize.Y, arrowD);
        var midY = start.Y + (lineH / 2f);

        if (distance != null && pin != null && caption != null)
        {
            DrawText(dl, Fonts.Display, new Vector2(start.X, midY - (distSize.Y / 2f)), ImGui.GetColorU32(White), distance);
        }

        var wind = course.Wind;
        if (floating)
        {
            DrawWindDial(dl, start, avail, arrowD, wind, address.Bearing);
            var used = MathF.Max(lineH, arrowD + TextSize(Fonts.Caption, "0").Y);
            ImGui.Dummy(new Vector2(avail, used));
            return;
        }

        // Wind, right-aligned: [arrow] 15 km/h. It changes per shot, so there's no countdown.
        var hasWind = wind.Kmh > 0.05f;
        var gap = 6f * scale;
        var windLabel = hasWind ? windText.Get(wind.Kmh) : "no wind";
        var windFont = hasWind ? Fonts.Body : Fonts.Caption;
        var windSize = TextSize(windFont, windLabel);
        var windW = (hasWind ? arrowD + gap : 0) + windSize.X;
        var x = start.X + avail - windW;

        if (hasWind)
        {
            var rel = Ui.Wrap180(wind.Bearing - address.Bearing);
            DrawWindArrow(dl, new Vector2(x + (arrowD / 2f), midY), arrowD / 2f, rel);
            x += arrowD + gap;
        }

        DrawText(dl, windFont, new Vector2(x, midY - (windSize.Y / 2f)), ImGui.GetColorU32(hasWind ? White : CaptionColor), windLabel);

        var rowH = lineH + (caption != null ? capSize.Y : 0);
        ImGui.Dummy(new Vector2(avail, rowH));
    }

    /// <summary>
    /// The hole card's wind: a round dial at the right (up = the wind blows where you're hitting) with its speed in
    /// small text under it ("calm" without wind, the dial then empty).
    /// </summary>
    private void DrawWindDial(ImDrawListPtr dl, Vector2 rowStart, float avail, float d, WindNow wind, float aimBearing, bool withLabel = true)
    {
        var hasWind = wind.Kmh > 0.05f;
        var c = new Vector2(rowStart.X + avail - (d / 2f), rowStart.Y + (d / 2f));
        // A lighter disc than the card, the arrow in the card's cream (the dial is the card's one picture).
        dl.AddCircleFilled(c, d / 2f, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.16f)), 36);
        dl.AddCircle(c, d / 2f, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.28f)), 36, Ui.Px(1f));
        if (hasWind)
        {
            var a = Ui.Wrap180(wind.Bearing - aimBearing) * (MathF.PI / 180f);
            var dir = new Vector2(MathF.Sin(a), -MathF.Cos(a));
            var r = d / 2f;
            var tip = c + (dir * (r * 0.72f));
            var tail = c - (dir * (r * 0.62f));
            var side = new Vector2(-dir.Y, dir.X) * (r * 0.26f);
            var col = ImGui.GetColorU32(Palette.BookText);
            dl.AddLine(tail, tip - (dir * r * 0.2f), col, Ui.Px(2.5f));
            dl.AddTriangleFilled(tip, tip - (dir * r * 0.38f) + side, tip - (dir * r * 0.38f) - side, col);
        }

        if (!withLabel)
            return;
        var label = hasWind ? windText.Get(wind.Kmh) : "calm";
        var ts = TextSize(Fonts.Caption, label);
        DrawText(dl, Fonts.Caption, new Vector2(c.X - (ts.X / 2f), c.Y + (d / 2f) + Ui.Px(1f)), ImGui.GetColorU32(hasWind ? White : CaptionColor), label);
    }

    /// <summary>A small circle with an arrow: up = the wind blows where you're hitting.</summary>
    private static void DrawWindArrow(ImDrawListPtr dl, Vector2 c, float radius, float relativeDegrees)
    {
        var a = relativeDegrees * (MathF.PI / 180f);
        var dir = new Vector2(MathF.Sin(a), -MathF.Cos(a)); // up = shot direction
        var tip = c + (dir * (radius * 0.8f));
        var tail = c - (dir * (radius * 0.7f));
        var side = new Vector2(-dir.Y, dir.X) * (radius * 0.38f);
        var col = ImGui.GetColorU32(WindColor);
        dl.AddCircleFilled(c, radius, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.06f)));
        dl.AddCircle(c, radius, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.22f)), Ui.Px(1f));
        var head = radius * 0.5f;
        dl.AddLine(tail, tip - (dir * head * 0.6f), col, Ui.Px(2f));
        dl.AddTriangleFilled(tip, tip - (dir * head) + side, tip - (dir * head) - side, col);
    }

    /// <summary>A small caption-sized arrow (short shaft, triangle head) pointing right or left, starting at <paramref name="left"/>'s x.</summary>
    private static void DrawSideArrow(ImDrawListPtr dl, Vector2 left, float width, bool pointRight, uint col, float scale)
    {
        var head = width * 0.45f;
        var halfH = width * 0.32f;
        var y = left.Y;
        if (pointRight)
        {
            var tip = new Vector2(left.X + width, y);
            dl.AddLine(new Vector2(left.X, y), new Vector2(tip.X - head + 0.5f, y), col, 1.5f * scale);
            dl.AddTriangleFilled(tip, new Vector2(tip.X - head, y + halfH), new Vector2(tip.X - head, y - halfH), col);
        }
        else
        {
            var tip = left;
            dl.AddLine(new Vector2(tip.X + head - 0.5f, y), new Vector2(left.X + width, y), col, 1.5f * scale);
            dl.AddTriangleFilled(tip, new Vector2(tip.X + head, y - halfH), new Vector2(tip.X + head, y + halfH), col);
        }
    }
}

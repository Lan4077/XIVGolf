using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using XIVGolf.Course;
using XIVGolf.Physics;

namespace XIVGolf.Windows;

/// <summary>The floating look's hole card, laid out like a golf game's corner info.</summary>
public sealed partial class ShotWindow
{
    /// <summary>
    /// One row: HOLE / PAR / STROKE / DISTANCE / WIND (small captions over big values; the wind's value is a small
    /// dial). Under it a thin footer: Scorecard and "..." (the game menu) during a game, and the close "x" at its end.
    /// </summary>
    /// <returns>The content width the card needs (pixels), so that nothing runs under the dial or past the edge.</returns>
    internal float DrawCardPiece()
    {
        // The card can be drawn before the shot window ever was (away from the ball): its look must not wait for
        // the shot window's PreDraw, or the card changes width when that opens.
        floating = Config.Shot.FloatingHud;
        var address = plugin.Address();
        var dl = ImGui.GetWindowDrawList();
        var scale = ImGuiHelpers.GlobalScale;
        var start = ImGui.GetCursorScreenPos();
        var gap = Ui.Px(20f);

        // One row: HOLE / PAR / STROKE / DISTANCE, then WIND: its speed as the caption, a small dial as the value
        // (up = it blows where you aim).
        DrawScoreboard(address, 0f, withDrop: false, withDistance: true);
        var rowEnd = ImGui.GetItemRectMax();
        var wind = plugin.Course.Wind;
        var windLabel = wind.Kmh > 0.05f ? windText.Get(wind.Kmh) : "calm";
        var capSize = TextSize(Fonts.Caption, windLabel);
        var valueH = TextSize(Fonts.Display, "0").Y;
        var d = MathF.Round(valueH * 0.95f);
        var colW = MathF.Max(capSize.X, d);
        var x = rowEnd.X + gap;
        DrawText(dl, Fonts.Caption, new Vector2(x + ((colW - capSize.X) / 2f), start.Y), ImGui.GetColorU32(CaptionColor), windLabel);
        DrawWindDial(dl, new Vector2(x, start.Y + capSize.Y + ((valueH - d) / 2f)), (colW + d) / 2f, d, wind, address.Bearing, withLabel: false);
        var leftNeed = x + colW - start.X;
        ImGui.SetCursorScreenPos(new Vector2(start.X, MathF.Max(rowEnd.Y, start.Y + capSize.Y + valueH) + (4f * scale)));
        ImGui.Dummy(Vector2.Zero);

        var footerNeed = DrawCardFooter(address);
        return MathF.Max(leftNeed, footerNeed);
    }

    /// <summary>During a game: Scorecard (a popup with the card) and "..." (the game menu), quiet, at the card's foot.</summary>
    /// <returns>The width the footer needs on one line (pixels), 0 when there is none.</returns>
    private float DrawCardFooter(Plugin.AddressInfo address)
    {
        var course = plugin.Course;
        var game = course.Game is { State: not GameState.Finished } g ? g : null;
        var noDropsLeft = game != null && course.DropsLeft == 0 && address.BallReady && address.Distance <= course.Settings.DropMaxDistance;
        // Drop sits here only outside a game (a test from the editor); in a game it's in the "..." menu.
        var drop = game == null && (course.CheckDrop().Relevant || noDropsLeft);
        var style = ImGui.GetStyle();
        var closeSide = MathF.Round(ImGui.GetFrameHeight());
        var need = (drop ? MainWindow.DropButtonWidth(plugin, true) + style.ItemSpacing.X : 0f) + closeSide;

        var main = plugin.MainWindow;
        using (Fonts.Caption.Push())
        using (ImRaii.PushColor(ImGuiCol.Button, new Vector4(1f, 1f, 1f, 0.05f)))
        {
            if (game != null)
            {
                need += ImGui.CalcTextSize("Scorecard").X + ImGui.CalcTextSize("...").X + (style.FramePadding.X * 4f) + (style.ItemSpacing.X * (drop ? 2f : 1f));
                if (ImGui.Button("Scorecard##cardScore"))
                    ImGui.OpenPopup("##cardScorePopup");
                ImGui.SameLine();
                if (ImGui.Button("...##cardMore"))
                    ImGui.OpenPopup("##cardMorePopup");
            }
            else
            {
                ImGui.Dummy(new Vector2(0f, ImGui.GetFrameHeight()));
            }
        }

        // Drop (quiet until reached for), then the close "x" at the footer's right end (in a game it ends the game).
        if (drop)
            MainWindow.DrawDropButton(plugin, compact: true, reserveRight: closeSide + style.ItemSpacing.X);
        ImGui.SameLine();
        Ui.AlignRight(closeSide);
        if (ImGui.InvisibleButton("##cardClose", new Vector2(closeSide, closeSide)))
            DismissCard();
        var dl = ImGui.GetWindowDrawList();
        Ui.DrawCloseCross(dl, ImGui.GetItemRectMin(), ImGui.GetItemRectMax(), ImGui.IsItemHovered(), ImGui.IsItemActive(), false, MathF.Round(Ui.Px(8f)));

        if (game == null)
            return need;

        using (var popup = ImRaii.Popup("##cardScorePopup"))
        {
            if (popup.Success)
            {
                ImGui.Dummy(new Vector2(Scorecard.Width(Scorecard.Measure(Fonts), game.Course.Holes.Count), 0f));
                main.DrawScorecardForCard(game);
            }
        }

        using (var popup = ImRaii.Popup("##cardMorePopup"))
        {
            if (popup.Success)
                main.DrawGameMenuForCard(game.State == GameState.Playing);
        }

        return need;
    }
}

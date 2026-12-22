using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using XIVGolf.Course;

namespace XIVGolf.Windows;

/// <summary>
/// The scorecard, horizontal like a paper card: HOLE, PAR and SCORE rows, scores with their golf marks. Up to 9 holes
/// it ends with TOT; longer courses show the front nine with OUT over the rest with IN and TOT. One component for the
/// results card and the game window (one visual language for scores); during play the current hole's column is gold.
/// </summary>
internal static class Scorecard
{
    /// <summary>
    /// The card's colours. On paper (the results card): green rules and header, ink text, a faint green for the totals,
    /// a soft gold for the hole in play. In a window (the game window): the window's own dark background, cream and
    /// grey text, faint light rules; the green header and gold hole in play stay, so it's the same card without the sheet.
    /// </summary>
    private sealed record Ink(Vector4 SumCellBg, Vector4 CurrentBg, Vector4 Border, Vector4 Strong, Vector4 Soft, Vector4 Under, Vector4 Pencil);

    private static readonly Ink PaperInk = new(
        Palette.WithAlpha(Palette.CardGreen, 0.10f), Palette.WithAlpha(Palette.Gold, 0.28f), Palette.WithAlpha(Palette.CardGreen, 0.55f),
        Palette.CardInk, Palette.CardInkSoft, Palette.CardGold, Palette.Pencil);

    private static readonly Ink WindowInk = new(
        new Vector4(1f, 1f, 1f, 0.05f), Palette.WithAlpha(Palette.Gold, 0.16f), new Vector4(1f, 1f, 1f, 0.16f),
        Palette.BookText, Palette.Caption, Ui.Accent, new Vector4(0.90f, 0.86f, 0.76f, 0.85f));

    /// <summary>The colours of the card being drawn (set at the start of <see cref="Draw"/>; drawing is single-threaded).</summary>
    private static Ink ink = PaperInk;

    /// <summary>Paper around the printed table (unscaled).</summary>
    private const float PaperMargin = 6f;

    /// <summary>Cell padding (unscaled): room above and below for the double marks.</summary>
    private const float CellPadX = 4f;
    private const float CellPadY = 5f;

    /// <summary>Widths (scaled) of the scorecard's columns and its cell padding.</summary>
    public readonly record struct Columns(float Label, float Hole, float Sum, float Pad);

    /// <summary>Column widths, measured in the current (body) font.</summary>
    public static Columns Measure(HudFonts fonts)
    {
        var scale = ImGuiHelpers.GlobalScale;
        float label;
        using (fonts.Caption.Push())
            label = MathF.Max(ImGui.CalcTextSize("SCORE").X, ImGui.CalcTextSize("HOLE").X);

        var hole = (2f * (ScoreMarks.Radius(ImGui.CalcTextSize("10").X) + ScoreMarks.Gap)) + (2f * scale);
        var sum = MathF.Max(ImGui.CalcTextSize("OUT").X, ImGui.CalcTextSize("000").X) + (8f * scale);
        return new Columns(label + (4f * scale), hole, sum, CellPadX * scale);
    }

    /// <summary>Width of one block: the label column, <paramref name="holes"/> hole columns and <paramref name="sums"/> total columns.</summary>
    private static float BlockWidth(Columns c, int holes, int sums) =>
        c.Label + (holes * c.Hole) + (sums * c.Sum) + ((1 + holes + sums) * ((2f * c.Pad) + 1f)) + 1f;

    /// <summary>Width of the whole scorecard.</summary>
    public static float Width(Columns c, int holes) =>
        holes <= 9
            ? BlockWidth(c, holes, holes > 1 ? 1 : 0)
            : MathF.Max(BlockWidth(c, 9, 1), BlockWidth(c, holes - 9, 2));

    /// <summary>
    /// Draws the scorecard centred in <paramref name="width"/>. <paramref name="current"/> is the hole being played
    /// (gold column) or -1; <paramref name="fade"/>, if given, wraps each row (0, 1, 2 for the first block, 3, 4, 5
    /// for the second). Returns the number of blocks drawn (0 without holes).
    /// </summary>
    /// <param name="live">The current hole's count so far (penalties included), shown dim in its SCORE cell; 0 = none.</param>
    /// <param name="flash">A hole whose score was just written: its SCORE cell glows gold (<paramref name="flashAlpha"/> 0..1); -1 = none.</param>
    /// <param name="paper">On a sheet of paper (the results card); false: printed straight on the window (the game window).</param>
    public static int Draw(GameSession game, float width, Columns columns, HudFonts fonts, int current, Func<int, IDisposable>? fade, string id, int live = 0,
        int flash = -1, float flashAlpha = 0f, bool paper = true)
    {
        var n = game.Course.Holes.Count;
        if (n == 0)
            return 0;

        ink = paper ? PaperInk : WindowInk;
        ScoreMarks.Ink = ink.Pencil;
        using var restore = new Restore();

        using var padding = ImRaii.PushStyle(ImGuiStyleVar.CellPadding, new Vector2(columns.Pad, CellPadY * ImGuiHelpers.GlobalScale));
        using var borders = ImRaii.PushColor(ImGuiCol.TableBorderStrong, ink.Border).Push(ImGuiCol.TableBorderLight, ink.Border);
        var indent = MathF.Max(0f, (width - Width(columns, n)) / 2f);

        // The card: a sheet of paper under the printed table (its height is known: three rows per block).
        var scale = ImGuiHelpers.GlobalScale;
        var blocks = n <= 9 ? 1 : 2;
        var rowH = ImGui.GetTextLineHeight() + (2f * CellPadY * scale) + 1f;
        var tableH = (blocks * ((3f * rowH) + 1f)) + ((blocks - 1) * ImGui.GetStyle().ItemSpacing.Y);
        var m = paper ? PaperMargin * scale : 0f;
        var sy = ImGui.GetStyle().ItemSpacing.Y;
        var p = ImGui.GetCursorScreenPos() + new Vector2(indent, 0f);
        var tableTop = p.Y + m + sy;
        if (paper)
            ImGui.GetWindowDrawList().AddRectFilled(new Vector2(p.X - m, p.Y), new Vector2(p.X + Width(columns, n) + m, tableTop + tableH + m), ImGui.GetColorU32(Palette.Paper), 2f * scale);
        ImGui.Dummy(new Vector2(0f, m));

        if (n <= 9)
        {
            DrawBlock(game, columns, fonts, indent, 0, n, n > 1 ? "TOT" : null, false, current, live, flash, flashAlpha, fade, 0, id + "A");
            ImGui.Dummy(new Vector2(0f, m));
            return 1;
        }

        DrawBlock(game, columns, fonts, indent, 0, 9, "OUT", false, current, live, flash, flashAlpha, fade, 0, id + "A");
        DrawBlock(game, columns, fonts, indent, 9, n, "IN", true, current, live, flash, flashAlpha, fade, 3, id + "B");
        ImGui.Dummy(new Vector2(0f, m));
        return 2;
    }

    private static IDisposable? Row(Func<int, IDisposable>? fade, int row) => fade?.Invoke(row);

    private static void DrawBlock(GameSession game, Columns columns, HudFonts fonts, float indent, int from, int to, string? sumLabel, bool withTotal,
        int current, int live, int flash, float flashAlpha, Func<int, IDisposable>? fade, int firstRow, string id)
    {
        var holes = game.Course.Holes;
        var sums = (sumLabel != null ? 1 : 0) + (withTotal ? 1 : 0);

        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + indent);
        using var table = ImRaii.Table(id, 1 + (to - from) + sums, ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.NoHostExtendX | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.BordersOuter);
        if (!table.Success)
            return;

        ImGui.TableSetupColumn("##label", ImGuiTableColumnFlags.WidthFixed, columns.Label);
        for (var i = from; i < to; i++)
            ImGui.TableSetupColumn($"##hole{i}", ImGuiTableColumnFlags.WidthFixed, columns.Hole);
        for (var k = 0; k < sums; k++)
            ImGui.TableSetupColumn($"##sum{k}", ImGuiTableColumnFlags.WidthFixed, columns.Sum);

        // This block's par and score over the holes finished so far.
        var blockPar = 0;
        var blockParDone = 0;
        var blockScore = 0;
        for (var i = from; i < to; i++)
        {
            blockPar += holes[i].Par;
            if (i < game.Scores.Count && game.Scores[i].Done)
            {
                blockScore += game.Scores[i].Total;
                blockParDone += holes[i].Par;
            }
        }

        using (Row(fade, firstRow))
        {
            ImGui.TableNextRow();
            ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, ImGui.GetColorU32(Palette.CardGreen));
            LabelCell(fonts, "HOLE", Palette.Paper);
            for (var i = from; i < to; i++)
            {
                ImGui.TableNextColumn();
                if (i == current)
                    ImGui.TableSetBgColor(ImGuiTableBgTarget.CellBg, ImGui.GetColorU32(Palette.Gold)); // solid on the green header
                CellText($"{i + 1}", i == current ? Palette.InkOnGold : Palette.Paper);
                var name = MainWindow.CustomHoleName(holes[i].Name, i);
            }

            if (sumLabel != null)
                SumCell(sumLabel, Palette.Paper);
            if (withTotal)
                SumCell("TOT", Palette.Paper);
        }

        using (Row(fade, firstRow + 1))
        {
            ImGui.TableNextRow();
            LabelCell(fonts, "PAR", ink.Soft);
            for (var i = from; i < to; i++)
            {
                ImGui.TableNextColumn();
                if (i == current)
                    ImGui.TableSetBgColor(ImGuiTableBgTarget.CellBg, ImGui.GetColorU32(ink.CurrentBg));
                CellText($"{holes[i].Par}", ink.Soft);
            }

            if (sumLabel != null)
                SumCell($"{blockPar}", ink.Soft);
            if (withTotal)
                SumCell($"{game.Course.Par}", ink.Soft);
        }

        using (Row(fade, firstRow + 2))
        {
            ImGui.TableNextRow();
            LabelCell(fonts, "SCORE", ink.Soft);
            for (var i = from; i < to; i++)
            {
                ImGui.TableNextColumn();
                if (i == current)
                    ImGui.TableSetBgColor(ImGuiTableBgTarget.CellBg, ImGui.GetColorU32(ink.CurrentBg));
                if (i == flash && flashAlpha > 0.01f)
                    ImGui.TableSetBgColor(ImGuiTableBgTarget.CellBg, ImGui.GetColorU32(Palette.WithAlpha(Palette.Gold, 0.30f * flashAlpha)));
                if (i < game.Scores.Count && game.Scores[i] is { Done: true } s)
                {
                    // A score just written is pencilled in over 0.6 s (the glow fades over 3 s).
                    var written = i == flash ? Math.Clamp((1f - flashAlpha) * 5f, 0f, 1f) : 1f;
                    MarkedCell(s.Total, s.Total - holes[i].Par, i, written);
                }
                else if (i == current && live > 0)
                {
                    CellText($"{live}", ink.Soft);
                }
                else
                {
                    CellText("-", ink.Soft);
                }
            }

            // Totals are coloured against the par of the holes they count (during play: the finished ones).
            if (sumLabel != null)
                SumCell($"{blockScore}", ScoreColor(blockScore - blockParDone));
            if (withTotal || sumLabel == "TOT")
            {
                if (withTotal)
                    SumCell($"{game.Total}", ScoreColor(game.Total - game.ParSoFar));

                // The total, underlined twice in pencil once the whole card is written.
                if (game.State == GameState.Finished)
                    ScoreMarks.Underline(ImGui.GetWindowDrawList(), ImGui.GetItemRectMin(), ImGui.GetItemRectMax(), game.Total);
            }
        }
    }

    /// <summary>A row's label (caption font, grey), centred on the row's body-text line.</summary>
    private static void LabelCell(HudFonts fonts, string label, Vector4 color)
    {
        ImGui.TableNextColumn();
        var lineHeight = ImGui.GetTextLineHeight();
        using (fonts.Caption.Push())
        {
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + MathF.Max(0f, (lineHeight - ImGui.GetTextLineHeight()) / 2f));
            ImGui.TextColored(color, label);
        }
    }

    /// <summary>Text centred in the current table cell.</summary>
    private static void CellText(string text, Vector4 color)
    {
        var w = ImGui.CalcTextSize(text).X;
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, (ImGui.GetContentRegionAvail().X - w) / 2f));
        ImGui.TextColored(color, text);
    }

    /// <summary>A subtotal / total cell: next column, a faint gold background, centred text.</summary>
    private static void SumCell(string text, Vector4 color)
    {
        ImGui.TableNextColumn();
        ImGui.TableSetBgColor(ImGuiTableBgTarget.CellBg, ImGui.GetColorU32(ink.SumCellBg));
        CellText(text, color);
    }

    /// <summary>A hole's score centred in its cell with its pencil mark around it (<paramref name="written"/> 0..1 of the stroke drawn).</summary>
    private static void MarkedCell(int total, int vsPar, int hole, float written)
    {
        var text = $"{total}";
        CellText(text, ScoreColor(vsPar));
        var center = (ImGui.GetItemRectMin() + ImGui.GetItemRectMax()) * 0.5f;
        ScoreMarks.Draw(ImGui.GetWindowDrawList(), center, ScoreMarks.Radius(ImGui.CalcTextSize(text).X), vsPar, hole, written);
    }

    /// <summary>Score colour on the card: dark gold under par, ink at par, soft ink over.</summary>
    private static Vector4 ScoreColor(int vsPar) => vsPar < 0 ? ink.Under : vsPar == 0 ? ink.Strong : ink.Soft;

    /// <summary>Puts the pencil back to paper after a window card (the results card's marks are drawn outside <see cref="Draw"/> too).</summary>
    private readonly struct Restore : IDisposable
    {
        public void Dispose() => ScoreMarks.Ink = PaperInk.Pencil;
    }
}

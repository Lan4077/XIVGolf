using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using XIVGolf.Swings;
using static XIVGolf.Windows.Palette;

namespace XIVGolf.Rendering;

/// <summary>The club in your character's hands during a golf swing, drawn from its 3D model (<see cref="ClubModel"/>).</summary>
public sealed partial class Overlay
{
    private readonly ClubPainter clubPainter = new();
    private ClubModel? clubModel;
    private (SwingClub Club, float Length, float Lie, float Size, float Hands) clubModelFor;

    private unsafe void DrawClub(ImDrawListPtr dl, Vector3? camera)
    {
        if (!Config.GolfSwings || camera is not { } eye || !plugin.Swings.TryGetClub(out var club))
            return;

        var distance = Vector3.Distance(eye, club.Grip);
        if (club.Length < 0.05f || distance < 0.3f)
            return;

        var wanted = (club.Club, club.Length, club.Lie, club.Size, club.Hands);
        if (clubModel == null || clubModelFor != wanted)
        {
            clubModel = new ClubModel(club.Club, club.Length, club.Lie, club.Size, club.Hands);
            clubModelFor = wanted;
        }

        // Far away the shaft stays about two pixels wide.
        var pixel = distance / projector.ViewportSize.Y;
        var pieces = clubPainter.Paint(clubModel, club.Grip, club.Turn, club.Scale, 0.8f * club.Hands, 0.8f * pixel, eye, plugin.Swings.Body);

        // Whole triangles without soft edges (those would show the seams); the outline smooths the outside.
        var flags = dl.Flags;
        dl.Flags = flags & ~ImDrawListFlags.AntiAliasedFill;
        foreach (var piece in pieces)
        {
            if (!projector.Project(piece.A, out var a) || !projector.Project(piece.B, out var b))
                continue;
            if (piece.IsLine)
            {
                dl.Flags = flags;
                dl.AddLine(a, b, ClubColor(piece.ColorA, 0.5f * club.Alpha), 1f);
                dl.Flags = flags & ~ImDrawListFlags.AntiAliasedFill;
                continue;
            }

            if (!projector.Project(piece.C, out var c))
                continue;
            var before = dl.VtxBuffer.Size;
            dl.AddTriangleFilled(a, b, c, ClubColor(piece.ColorA, club.Alpha));
            if (dl.VtxBuffer.Size != before + 3)
                continue;

            // Each corner its own colour, for round-looking surfaces.
            dl.VtxBuffer.Data[before + 1].Col = ClubColor(piece.ColorB, club.Alpha);
            dl.VtxBuffer.Data[before + 2].Col = ClubColor(piece.ColorC, club.Alpha);
        }

        dl.Flags = flags;
    }

    /// <summary>A colour of 0..1 as ImGui wants it (<see cref="Windows.Palette.Pack"/> takes 0..255).</summary>
    private static uint ClubColor(Vector3 color, float alpha) => Pack(color * 255f, alpha);
}

using System;
using System.Collections.Generic;
using System.Numerics;

namespace XIVGolf.Rendering;

/// <summary>Part of a body that can hide the club: a rounded stick.</summary>
internal readonly record struct BodyPart(Vector3 From, Vector3 To, float Radius);

/// <summary>
/// Turns a <see cref="ClubModel"/> into coloured triangles and outlines, furthest first. The overlay has no depth buffer,
/// so what the golfer's own body hides is worked out here: anything behind a <see cref="BodyPart"/> is left out.
/// </summary>
internal sealed class ClubPainter
{
    /// <summary>A triangle, or a line when <see cref="IsLine"/>. World positions.</summary>
    internal struct Piece
    {
        public Vector3 A, B, C;
        public Vector3 ColorA, ColorB, ColorC;
        public bool IsLine;
        public float Distance;
    }

    /// <summary>Daylight from above, a little from the side.</summary>
    private static readonly Vector3 Sun = Vector3.Normalize(new Vector3(0.45f, 1f, 0.35f));

    private readonly List<Piece> pieces = new();
    private Vector3[] places = Array.Empty<Vector3>();
    private bool[] facing = Array.Empty<bool>();
    private bool[] shown = Array.Empty<bool>();

    /// <param name="hands">The part of the grip inside the closed hands, to either side of its middle (yalms).</param>
    /// <param name="thinnest">The shaft is drawn at least this wide (its radius, in yalms).</param>
    public List<Piece> Paint(ClubModel model, Vector3 grip, Quaternion turn, float scale, float hands, float thinnest, Vector3 eye, ReadOnlySpan<BodyPart> body)
    {
        pieces.Clear();
        var points = model.Points;
        var triangles = model.Triangles;
        if (places.Length < points.Count)
            places = new Vector3[points.Count];
        if (facing.Length < triangles.Count)
        {
            facing = new bool[triangles.Count];
            shown = new bool[triangles.Count];
        }

        var extra = MathF.Max(0f, thinnest - (0.006f * scale));
        for (var i = 0; i < points.Count; i++)
            places[i] = grip + Vector3.Transform((points[i] * scale) + (model.Outwards[i] * extra), turn);

        for (var t = 0; t < triangles.Count; t++)
        {
            var tri = triangles[t];
            Vector3 a = places[tri.A], b = places[tri.B], c = places[tri.C];
            var middle = (a + b + c) / 3f;
            facing[t] = Vector3.Dot(Vector3.Cross(b - a, c - a), eye - middle) > 0;
            shown[t] = facing[t] && !(tri.Stick && MathF.Abs((points[tri.A].Y + points[tri.B].Y + points[tri.C].Y) / 3f) < hands) && !Hidden(middle, eye, body);
            if (!shown[t])
                continue;
            pieces.Add(new Piece
            {
                A = a, B = b, C = c,
                ColorA = Light(tri.Color, tri.Metal, Vector3.Transform(tri.NormalA, turn), Vector3.Normalize(eye - a)),
                ColorB = Light(tri.Color, tri.Metal, Vector3.Transform(tri.NormalB, turn), Vector3.Normalize(eye - b)),
                ColorC = Light(tri.Color, tri.Metal, Vector3.Transform(tri.NormalC, turn), Vector3.Normalize(eye - c)),
                Distance = Vector3.Distance(eye, middle) - (tri.Above * scale),
            });
        }

        // A soft dark line round the outside: it smooths the edge and keeps the club readable over any scenery.
        foreach (var edge in model.Edges)
        {
            if (facing[edge.Left] == facing[edge.Right])
                continue;
            var side = facing[edge.Left] ? edge.Left : edge.Right;
            if (!shown[side])
                continue;
            Vector3 a = places[edge.A], b = places[edge.B];
            var color = triangles[side].Color * 0.5f;
            pieces.Add(new Piece { A = a, B = b, ColorA = color, IsLine = true, Distance = Vector3.Distance(eye, (a + b) / 2f) });
        }

        pieces.Sort((p, q) => q.Distance.CompareTo(p.Distance));
        return pieces;
    }

    private static Vector3 Light(Vector3 color, float metal, Vector3 normal, Vector3 view)
    {
        var sun = 0.5f + (0.5f * Vector3.Dot(normal, Sun));
        var matt = color * (0.42f + (0.72f * sun * sun));

        // Metal shows the bright sky above and the dark ground below, and a glint of the sun.
        var mirrored = (normal * (2f * Vector3.Dot(normal, view))) - view;
        var sky = Math.Clamp((mirrored.Y + 0.35f) / 0.9f, 0f, 1f);
        sky = sky * sky * (3f - (2f * sky));
        var glint = MathF.Pow(MathF.Max(0f, Vector3.Dot(mirrored, Sun)), 22f);
        var shiny = (color * (0.45f + (0.85f * sky))) + new Vector3(0.55f * glint);
        return Vector3.Clamp(Vector3.Lerp(matt, shiny, metal * 0.8f), Vector3.Zero, Vector3.One);
    }

    /// <summary>A body part is between the camera and this point.</summary>
    private static bool Hidden(Vector3 point, Vector3 eye, ReadOnlySpan<BodyPart> body)
    {
        var sight = eye - point;
        var far = sight.Length();
        if (far < 1e-3f)
            return false;
        sight /= far;
        foreach (var part in body)
        {
            // Closest points of the line of sight and the part's middle line.
            var along = part.To - part.From;
            var off = point - part.From;
            float bb = along.LengthSquared(), ab = Vector3.Dot(sight, along), ao = Vector3.Dot(sight, off), bo = Vector3.Dot(along, off);
            var bottom = bb - (ab * ab);
            var s = bottom > 1e-8f ? Math.Clamp((bo - (ab * ao)) / bottom, 0f, 1f) : 0f;
            var t = Vector3.Dot(part.From + (along * s) - point, sight);
            if (t < part.Radius * 0.25f || t > far)
                continue; // beside or behind the club, seen from the camera
            if (Vector3.DistanceSquared(point + (sight * t), part.From + (along * s)) < part.Radius * part.Radius)
                return true;
        }

        return false;
    }
}

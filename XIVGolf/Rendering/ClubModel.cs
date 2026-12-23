using System;
using System.Collections.Generic;
using System.Numerics;
using XIVGolf.Swings;

namespace XIVGolf.Rendering;

/// <summary>
/// The four golf clubs as small 3D models (about 1000 triangles each), built in code. One style for all: steel,
/// a dark leather grip and brass trim. Plain maths, no game access.
/// <para>
/// A model's own space: the origin is the middle of the grip, +Y goes up the shaft, +Z to the toe, +X to the target.
/// </para>
/// </summary>
internal sealed class ClubModel
{
    /// <summary>A colour, and how much it mirrors its surroundings (0 leather .. 1 polished steel).</summary>
    private readonly record struct Paint(float R, float G, float B, float Metal)
    {
        public Vector3 Color => new(R, G, B);
    }

    private static readonly Paint Steel = new(0.64f, 0.67f, 0.71f, 0.9f);
    private static readonly Paint DarkSteel = new(0.34f, 0.37f, 0.42f, 0.7f);
    private static readonly Paint Groove = new(0.27f, 0.29f, 0.33f, 0.2f);
    private static readonly Paint Brass = new(0.80f, 0.61f, 0.30f, 0.75f);
    private static readonly Paint Navy = new(0.10f, 0.15f, 0.27f, 0.45f);
    private static readonly Paint Leather = new(0.17f, 0.13f, 0.12f, 0.05f);
    private static readonly Paint LeatherWrap = new(0.27f, 0.20f, 0.17f, 0.05f);
    private static readonly Paint White = new(0.92f, 0.91f, 0.86f, 0f);

    /// <summary>One triangle: its corners, a normal and colour for each, and how it is sorted.</summary>
    internal struct Triangle
    {
        public int A, B, C;
        public Vector3 NormalA, NormalB, NormalC;
        public Vector3 Color;
        public float Metal;

        /// <summary>Lies on another surface: drawn after what is this much (yalms) further away.</summary>
        public float Above;

        /// <summary>Part of the grip or shaft: how far along it, for the hands.</summary>
        public bool Stick;
    }

    /// <summary>An edge between two triangles; an outline where only one of them faces the camera.</summary>
    internal readonly record struct Edge(int A, int B, int Left, int Right);

    private readonly List<Vector3> points = new();
    private readonly List<Vector3> outwards = new();
    private readonly List<Triangle> triangles = new();
    private readonly List<int> smooth = new(); // per triangle: the part it belongs to
    private readonly List<Edge> edges = new();

    /// <summary>Corners of all triangles.</summary>
    public IReadOnlyList<Vector3> Points => points;

    /// <summary>For the shaft's points the way out from its middle (else zero): a far away club is drawn thicker.</summary>
    public IReadOnlyList<Vector3> Outwards => outwards;

    public IReadOnlyList<Triangle> Triangles => triangles;
    public IReadOnlyList<Edge> Edges => edges;

    /// <param name="length">From the middle of the grip to the ball, along the shaft.</param>
    /// <param name="lie">The shaft's angle to the ground at the ball (radians).</param>
    /// <param name="size">The golfer's arm length compared to a Hyur's.</param>
    /// <param name="hands">From the middle of the grip to the end of the hands.</param>
    public ClubModel(SwingClub club, float length, float lie, float size, float hands)
    {
        // The head stands level on the ground when the shaft leans at its lie angle.
        var (sin, cos) = MathF.SinCos(lie);
        var up = new Vector3(0, sin, cos);
        var toe = new Vector3(0, -cos, sin);
        var ball = new Vector3(0, -length, 0);
        var s = 0.45f + (0.55f * size); // a Lalafell's club head is smaller, but not by as much as the arms
        Vector3 Head(float x, float y, float z) => ball + (((new Vector3(1, 0, 0) * x) + (up * y) + (toe * z)) * s);

        var neck = club switch
        {
            SwingClub.Driver => DriverHead(Head),
            SwingClub.Putter => PutterHead(Head),
            SwingClub.Wedge => Blade(Head, 1.16f, 1.12f, 50f, 0.027f, Brass),
            _ => Blade(Head, 1.05f, 1f, 28f, 0.021f, Navy),
        };
        Stick(neck.From, neck.To, size, s, hands);
        Finish();
    }

    // ------------------------------------------------------------------ heads (x to the target, y up, z to the toe; yalms)

    private (Vector3 From, Vector3 To) DriverHead(Func<float, float, float, Vector3> at)
    {
        // Slices from the sole to the crown: height, size, colour of the wall above it.
        ReadOnlySpan<(float Y, float Size, Paint Paint)> slices = new[]
        {
            (0.002f, 0.60f, DarkSteel), (0.009f, 0.86f, DarkSteel), (0.024f, 0.99f, Brass), (0.030f, 1.00f, Navy),
            (0.044f, 0.965f, Navy), (0.057f, 0.84f, Navy), (0.067f, 0.60f, Navy), (0.0715f, 0.30f, Navy),
        };
        const int sides = 24;
        const float loft = 0.21f;
        var rings = new List<Vector3[]>();
        foreach (var (y, size, _) in slices)
        {
            var ring = new Vector3[sides];
            for (var i = 0; i < sides; i++)
            {
                // A rounded pear seen from above, cut off flat at the face.
                var (sin, cos) = MathF.SinCos(i * MathF.Tau / sides);
                var z = 0.008f + (sin * 0.069f * size * (1f + (0.10f * cos)));
                var x = -0.050f + (cos * 0.066f * size);
                ring[i] = at(MathF.Min(x, -0.002f - (y * loft)), y, z);
            }

            rings.Add(ring);
        }

        var paints = new Paint[slices.Length - 1];
        for (var i = 0; i < paints.Length; i++)
            paints[i] = slices[i].Paint;
        Loft(rings, paints, DarkSteel, Navy);

        // The face: a steel plate with grooves.
        Plate(at, loft, -0.0005f, 0.010f, 0.050f, -0.031f, 0.047f, Steel, 0.03f);
        for (var i = 0; i < 4; i++)
            Plate(at, loft, 0.0008f, 0.0165f + (i * 0.008f), 0.0185f + (i * 0.008f), -0.018f, 0.034f, Groove, 0.05f);

        return Neck(at, new Vector3(-0.028f, 0.0585f, -0.035f), 0.076f);
    }

    private (Vector3 From, Vector3 To) Blade(Func<float, float, float, Vector3> at, float wide, float tall, float loftDegrees, float sole, Paint badge)
    {
        // The outline seen from the target, from the heel along the sole to the toe and back over the top.
        ReadOnlySpan<Vector2> outline = new Vector2[]
        {
            new(-0.043f, 0.008f), new(-0.030f, 0.002f), new(-0.008f, 0f), new(0.016f, 0.001f), new(0.034f, 0.006f), new(0.046f, 0.016f),
            new(0.051f, 0.030f), new(0.050f, 0.046f), new(0.043f, 0.057f), new(0.032f, 0.060f), new(0.010f, 0.050f), new(-0.018f, 0.038f),
            new(-0.036f, 0.032f), new(-0.044f, 0.022f),
        };
        var lean = MathF.Tan(loftDegrees * MathF.PI / 180f) * 0.8f;
        var n = outline.Length;
        Vector3[] Ring(float inset, Func<float, float> depth)
        {
            var ring = new Vector3[n];
            for (var i = 0; i < n; i++)
            {
                var p = new Vector2(0.004f, 0.027f) + ((Outline(i) - new Vector2(0.004f, 0.027f)) * inset);
                var (z, y) = (p.X * wide, p.Y * tall);
                ring[i] = at(-0.002f - (y * lean) - depth(y / (0.06f * tall)), y, z);
            }

            return ring;
        }

        var shape = outline.ToArray();
        Vector2 Outline(int i) => shape[i];
        float Thick(float h) => float.Lerp(sole, 0.007f, MathF.Pow(Math.Clamp(h, 0f, 1f), 0.6f));

        // Front, rounded rim, back rim, and the hollow in the back.
        Loft(new List<Vector3[]>
        {
            Ring(0.97f, _ => 0f), Ring(1f, _ => 0.0015f), Ring(1f, h => Thick(h) - 0.0015f), Ring(0.95f, Thick),
            Ring(0.76f, Thick), Ring(0.70f, h => Thick(h) * 0.55f),
        }, new[] { Steel, Steel, Steel, Steel, DarkSteel }, Steel, DarkSteel, flatStart: true);

        // Grooves on the face, a coloured badge on the back.
        for (var i = 0; i < 5; i++)
        {
            var y = (0.010f + (i * 0.0058f)) * tall;
            Plate(at, lean, 0.0006f, y, y + 0.0019f, -0.021f * wide, 0.031f * wide, Groove, 0.02f);
        }

        var mark = new Vector3[4];
        ReadOnlySpan<Vector2> corners = new Vector2[] { new(-0.018f, 0.017f), new(-0.014f, 0.026f), new(0.030f, 0.037f), new(0.030f, 0.017f) };
        for (var i = 0; i < 4; i++)
        {
            var (z, y) = (corners[i].X * wide, corners[i].Y * tall);
            mark[i] = at(-0.0035f - (y * lean) - (Thick(y / (0.06f * tall)) * 0.55f), y, z);
        }

        Decal(mark, badge, 0.02f, at(-1f, 0.02f, 0f));
        return Neck(at, new Vector3(-0.007f - (0.022f * tall * lean), 0.018f * tall, -0.041f * wide), 0.066f * tall);
    }

    private (Vector3 From, Vector3 To) PutterHead(Func<float, float, float, Vector3> at)
    {
        // The front bar.
        Vector3[] Bar(float inset, float x) => new[]
        {
            at(x, 0.003f + inset, -0.052f + inset), at(x, 0.001f + inset, 0f), at(x, 0.003f + inset, 0.056f - inset),
            at(x, 0.028f - inset, 0.056f - inset), at(x, 0.030f - inset, 0f), at(x, 0.028f - inset, -0.052f + inset),
        };
        Loft(new List<Vector3[]> { Bar(0.0015f, -0.002f), Bar(0f, -0.0035f), Bar(0f, -0.0165f), Bar(0.0015f, -0.018f) },
            new[] { Steel, Steel, Steel }, Steel, Steel, flatStart: true);
        Plate(at, 0f, 0.0005f, 0.008f, 0.024f, -0.026f, 0.030f, DarkSteel, 0.02f);

        // The half-moon behind it, lower, with a brass rim.
        const int arc = 12;
        Vector3[] Moon(float size, float y)
        {
            var ring = new Vector3[arc + 1];
            for (var i = 0; i <= arc; i++)
            {
                var (sin, cos) = MathF.SinCos(MathF.PI * i / arc);
                ring[i] = at(-0.0175f - (sin * 0.052f * size), y, 0.002f + (cos * 0.044f * size));
            }

            return ring;
        }

        Loft(new List<Vector3[]> { Moon(0.94f, 0.002f), Moon(1f, 0.005f), Moon(1f, 0.013f), Moon(0.93f, 0.0165f) },
            new[] { DarkSteel, Brass, Brass }, DarkSteel, Navy);
        Decal(new[] { at(-0.020f, 0.0168f, 0.0002f), at(-0.020f, 0.0168f, 0.0038f), at(-0.060f, 0.0168f, 0.0038f), at(-0.060f, 0.0168f, 0.0002f) }, White, 0.02f, at(-0.03f, 1f, 0f));
        return Neck(at, new Vector3(-0.010f, 0.024f, -0.030f), 0.058f);
    }

    /// <summary>The steel neck (hosel) between head and shaft, with a brass ring where the shaft goes in.</summary>
    private (Vector3 From, Vector3 To) Neck(Func<float, float, float, Vector3> at, Vector3 foot, float height)
    {
        var from = at(foot.X, foot.Y, foot.Z);
        var axis = Vector3.Normalize(-from); // to the middle of the grip
        var unit = (at(0, 1, 0) - at(0, 0, 0)).Length();
        var top = from + (axis * ((height - foot.Y + 0.012f) * unit));
        Tube(from, top, new[] { (0f, 0.0088f, Steel), (0.70f, 0.0082f, Brass), (0.96f, 0.0076f, Brass), (1f, 0.006f, Brass) }, unit, stick: false);
        return (top - (axis * 0.002f), Vector3.Zero);
    }

    private void Stick(Vector3 from, Vector3 to, float size, float headSize, float hands)
    {
        // The shaft gets thicker towards the hands; short pieces, so that a body can cover some of them.
        var axis = Vector3.Normalize(to - from);
        var gripEnd = to - (axis * (hands + (0.07f * size)));
        var butt = to + (axis * (hands + (0.012f * size)));
        const int pieces = 18;
        var shaft = new (float, float, Paint)[pieces + 1];
        for (var i = 0; i <= pieces; i++)
            shaft[i] = (i / (float)pieces, float.Lerp(0.0052f, 0.0074f, i / (float)pieces), Steel);
        Tube(from, gripEnd, shaft, headSize, stick: true);

        // A leather grip wound in bands, a brass cap at the end.
        const int bands = 18;
        var grip = new List<(float, float, Paint)> { (0f, 0.0080f, Brass), (0.02f, 0.0098f, Brass) };
        for (var i = 0; i <= bands; i++)
        {
            var t = 0.03f + (0.93f * i / bands);
            grip.Add((t, 0.0098f + (0.0026f * t), i == bands ? Brass : i % 2 == 0 ? Leather : LeatherWrap));
        }

        grip.Add((0.985f, 0.0128f, Brass));
        grip.Add((1f, 0.0095f, Brass));
        Tube(gripEnd, butt, grip.ToArray(), headSize, stick: true);
    }

    // ------------------------------------------------------------------ building blocks

    /// <summary>A round bar: rings at parts of the way, each with a radius and the colour up to the next one.</summary>
    private void Tube(Vector3 from, Vector3 to, (float At, float Radius, Paint Paint)[] rings, float scale, bool stick)
    {
        const int sides = 8;
        var axis = Vector3.Normalize(to - from);
        var side = Vector3.Normalize(Vector3.Cross(axis, Vector3.UnitX));
        var other = Vector3.Cross(axis, side);
        var list = new List<Vector3[]>();
        var paints = new Paint[rings.Length - 1];
        for (var r = 0; r < rings.Length; r++)
        {
            var ring = new Vector3[sides];
            for (var i = 0; i < sides; i++)
            {
                var (sin, cos) = MathF.SinCos(i * MathF.Tau / sides);
                ring[i] = Vector3.Lerp(from, to, rings[r].At) + (((side * cos) + (other * sin)) * (rings[r].Radius * scale));
            }

            list.Add(ring);
            if (r < paints.Length)
                paints[r] = rings[r].Paint;
        }

        var first = points.Count;
        Loft(list, paints, rings[0].Paint, rings[^1].Paint, stick: stick);
        if (!stick)
            return;
        for (var i = first; i < points.Count; i++)
        {
            var off = points[i] - from;
            off -= axis * Vector3.Dot(off, axis);
            outwards[i] = off.LengthSquared() > 1e-10f ? Vector3.Normalize(off) : Vector3.Zero;
        }
    }

    /// <summary>A closed skin over a stack of outlines with the same number of points; both ends are capped.</summary>
    private void Loft(List<Vector3[]> rings, Paint[] paints, Paint start, Paint end, bool flatStart = false, bool stick = false)
    {
        var part = points.Count;
        var firstTriangle = triangles.Count;
        var n = rings[0].Length;
        foreach (var ring in rings)
        {
            foreach (var p in ring)
                Point(p);
        }

        for (var r = 0; r + 1 < rings.Count; r++)
        {
            for (var i = 0; i < n; i++)
            {
                int a = part + (r * n) + i, b = part + (r * n) + ((i + 1) % n);
                Add(a, b, a + n, paints[r], part, stick);
                Add(b, b + n, a + n, paints[r], part, stick);
            }
        }

        Cap(part, start, reverse: true, flatStart);
        Cap(part + ((rings.Count - 1) * n), end, reverse: false, false);

        // Outwards is where the volume is positive.
        var volume = 0f;
        for (var t = firstTriangle; t < triangles.Count; t++)
            volume += Vector3.Dot(points[triangles[t].A] - points[part], Vector3.Cross(points[triangles[t].B] - points[part], points[triangles[t].C] - points[part]));
        if (volume < 0)
        {
            for (var t = firstTriangle; t < triangles.Count; t++)
            {
                var flipped = triangles[t];
                (flipped.B, flipped.C) = (flipped.C, flipped.B);
                triangles[t] = flipped;
            }
        }

        void Cap(int ring, Paint paint, bool reverse, bool flat)
        {
            var middle = Vector3.Zero;
            for (var i = 0; i < n; i++)
                middle += points[ring + i] / n;
            var centre = Point(middle);
            for (var i = 0; i < n; i++)
            {
                int a = ring + i, b = ring + ((i + 1) % n);
                Add(reverse ? b : a, reverse ? a : b, centre, paint, flat ? -1 : part, stick);
            }
        }
    }

    /// <summary>A rectangle on a face that leans back.</summary>
    private void Plate(Func<float, float, float, Vector3> at, float lean, float lift, float bottom, float top, float heel, float toe, Paint paint, float above)
    {
        Vector3 Corner(float y, float z) => at(-0.002f + lift - (y * lean), y, z);
        Decal(new[] { Corner(bottom, heel), Corner(bottom, toe), Corner(top, toe), Corner(top, heel) }, paint, above, at(1f, 0.02f, 0f));
    }

    /// <summary>A flat patch lying on a surface, facing <paramref name="towards"/>.</summary>
    private void Decal(Vector3[] corners, Paint paint, float above, Vector3 towards)
    {
        var normal = Vector3.Cross(corners[1] - corners[0], corners[2] - corners[0]);
        if (Vector3.Dot(normal, towards - corners[0]) < 0)
            Array.Reverse(corners);
        var first = points.Count;
        foreach (var c in corners)
            Point(c);
        for (var i = 1; i + 1 < corners.Length; i++)
        {
            Add(first, first + i, first + i + 1, paint, -1, false);
            triangles[^1] = triangles[^1] with { Above = above };
        }
    }

    private int Point(Vector3 p)
    {
        points.Add(p);
        outwards.Add(Vector3.Zero);
        return points.Count - 1;
    }

    private void Add(int a, int b, int c, Paint paint, int part, bool stick)
    {
        triangles.Add(new Triangle { A = a, B = b, C = c, Color = paint.Color, Metal = paint.Metal, Stick = stick });
        smooth.Add(part);
    }

    /// <summary>Normals (rounded where the surface bends little, sharp at real edges) and the edges for the outline.</summary>
    private void Finish()
    {
        var flat = new Vector3[triangles.Count];
        var around = new Dictionary<int, List<int>>();
        for (var t = 0; t < flat.Length; t++)
        {
            var tri = triangles[t];
            var cross = Vector3.Cross(points[tri.B] - points[tri.A], points[tri.C] - points[tri.A]);
            flat[t] = cross.LengthSquared() > 1e-16f ? Vector3.Normalize(cross) : Vector3.Zero;
            foreach (var p in new[] { tri.A, tri.B, tri.C })
            {
                if (!around.TryGetValue(p, out var list))
                    around[p] = list = new List<int>();
                list.Add(t);
            }
        }

        Vector3 Round(int t, int point)
        {
            var sum = flat[t];
            foreach (var other in around[point])
            {
                if (other != t && smooth[other] == smooth[t] && smooth[t] >= 0 && Vector3.Dot(flat[other], flat[t]) > 0.64f)
                    sum += flat[other];
            }

            return sum.LengthSquared() > 1e-10f ? Vector3.Normalize(sum) : Vector3.UnitY;
        }

        var open = new Dictionary<(int, int), int>();
        for (var t = 0; t < flat.Length; t++)
        {
            var tri = triangles[t];
            triangles[t] = tri with { NormalA = Round(t, tri.A), NormalB = Round(t, tri.B), NormalC = Round(t, tri.C) };
            foreach (var (a, b) in new[] { (tri.A, tri.B), (tri.B, tri.C), (tri.C, tri.A) })
            {
                if (open.Remove((b, a), out var other))
                    edges.Add(new Edge(a, b, t, other));
                else
                    open[(a, b)] = t;
            }
        }
    }
}

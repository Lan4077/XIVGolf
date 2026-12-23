using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text;
using XIVGolf.Rendering;

namespace XIVGolf.Swings;

/// <summary>
/// Writes a <see cref="ClubModel"/> as the game's own file types, laid out like a small piece of furniture: a model
/// (.mdl), and two textures (.tex) with one plain colour per field. The material (.mtrl) is the furniture's own, read from
/// the game and pointed at our textures. Plain bytes, no game access.
/// </summary>
internal static class ClubFiles
{
    /// <summary>The furniture whose layout the files follow. Its folder also holds our made-up file names.</summary>
    private const string Pattern = "bgcommon/hou/indoor/general/0031/";

    public const string PatternModel = Pattern + "bgparts/fun_b0_m0031.mdl";
    public const string PatternMaterial = Pattern + "material/fun_b0_m0031_1a.mtrl";

    /// <summary>The name inside the furniture's texture paths; ours has the same length, so nothing else in the file moves.</summary>
    private const string PatternName = "fun_b0_m0031_1a";

    private const uint Version = 0x01000006;
    private const int HeaderSize = 68;
    private const int DeclarationSize = 17 * 8;
    private const int PositionSize = 8;
    private const int SurfaceSize = 12;

    /// <summary>Position, normal and one texture coordinate, all in half precision: stream, offset, type, usage.</summary>
    private static readonly byte[][] Elements = { new byte[] { 0, 0, 14, 0 }, new byte[] { 1, 0, 14, 3 }, new byte[] { 1, 8, 13, 4 } };

    // The textures: 8 x 8 fields of one colour each.
    private const int Fields = 8;
    private const int TextureSize = 64;

    /// <summary>What a club needs, by made-up game path.</summary>
    public static string TexturePath(string name, char kind) => $"{Pattern}texture/{TextureName(name)}_{kind}.tex";

    public static string MaterialPath(string name) => $"{Pattern}material/{TextureName(name)}.mtrl";

    public static string ModelPath(string name) => $"{Pattern}bgparts/{TextureName(name)}.mdl";

    private static string TextureName(string name) =>
        name.Length == 7 ? $"xivgolf_{name}" : throw new ArgumentException("needs 7 characters", nameof(name));

    /// <summary>The game still lays out such a model the way it is written here. If not, no club may be loaded.</summary>
    public static bool SameFormat(byte[] model)
    {
        if (model.Length < HeaderSize + DeclarationSize || BitConverter.ToUInt32(model, 0) != Version)
            return false;
        for (var i = 0; i < Elements.Length; i++)
        {
            if (!model.AsSpan(HeaderSize + (i * 8), 4).SequenceEqual(Elements[i]))
                return false;
        }

        if (model[HeaderSize + (Elements.Length * 8)] != 255)
            return false;

        // The parts before the vertices are as long as the sizes used below say.
        int stack = BitConverter.ToInt32(model, 4), runtime = BitConverter.ToInt32(model, 8), declarations = BitConverter.ToUInt16(model, 12);
        if (stack != declarations * DeclarationSize || HeaderSize + stack + 8 > model.Length)
            return false;
        var strings = BitConverter.ToInt32(model, HeaderSize + stack + 4);
        var header = HeaderSize + stack + 8 + strings;
        if (strings < 0 || header + 56 > model.Length)
            return false;
        int meshes = BitConverter.ToUInt16(model, header + 4), materials = BitConverter.ToUInt16(model, header + 10);
        return runtime == Align(8 + strings + 56 + 180 + (meshes * 36) + (materials * 4) + 4 + 1, 16) + 128;
    }

    /// <summary>The furniture's material with our textures; null when it isn't what is expected.</summary>
    public static byte[]? Material(byte[] pattern, string name)
    {
        var data = (byte[])pattern.Clone();
        if (IndexOf(data, Encoding.ASCII.GetBytes("bg.shpk\0"), 0) < 0)
            return null;
        byte[] from = Encoding.ASCII.GetBytes(PatternName + "_"), to = Encoding.ASCII.GetBytes(TextureName(name) + "_");
        var found = 0;
        for (var at = IndexOf(data, from, 0); at >= 0; at = IndexOf(data, from, at + to.Length))
        {
            to.CopyTo(data, at);
            found++;
        }

        return found == 2 ? data : null; // colour and shine
    }

    /// <summary>The colour texture (kind d) or the shine texture (kind s).</summary>
    public static byte[] Texture(IReadOnlyList<(Vector3 Color, float Metal)> palette, char kind)
    {
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        const int mips = 4; // down to one pixel per field
        w.Write(0x00800000u); // a flat texture
        w.Write(0x1450u); // 8 bits each: blue, green, red, alpha
        w.Write((ushort)TextureSize);
        w.Write((ushort)TextureSize);
        w.Write((ushort)1);
        w.Write((ushort)mips);
        for (var i = 0; i < 3; i++)
            w.Write((uint)Math.Min(i, mips - 1));
        var offset = 80u;
        for (var i = 0; i < 13; i++)
        {
            w.Write(i < mips ? offset : 0u);
            if (i < mips)
                offset += (uint)((TextureSize >> i) * (TextureSize >> i) * 4);
        }

        for (var mip = 0; mip < mips; mip++)
        {
            var size = TextureSize >> mip;
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    var field = (y * Fields / size * Fields) + (x * Fields / size);
                    var (color, metal) = field < palette.Count ? palette[field] : (Vector3.One * 0.5f, 0f);
                    var rgb = kind == 's' ? Shine(metal) : Vector3.Clamp(metal >= 0.6f ? Vector3.Lerp(color, Vector3.One, 0.25f) : color, Vector3.Zero, Vector3.One) * 255f; // bare metal needs a lighter colour
                    w.Write((byte)rgb.Z);
                    w.Write((byte)rgb.Y);
                    w.Write((byte)rgb.X);
                    w.Write((byte)255);
                }
            }
        }

        w.Flush();
        return stream.ToArray();
    }

    /// <summary>Red: how strong highlights are. Green: how rough. Blue: bare metal. The numbers are typical of the game's furniture.</summary>
    private static Vector3 Shine(float metal) => metal switch
    {
        >= 0.6f => new Vector3(215, 118, 255), // steel, brass
        >= 0.3f => new Vector3(210, 100, 0), // lacquer
        _ => new Vector3(165, 200, 0), // leather, paint
    };

    /// <summary>All colours of the clubs, one field each.</summary>
    public static List<(Vector3 Color, float Metal)> Palette(IEnumerable<ClubModel> models)
    {
        var palette = new List<(Vector3, float)>();
        foreach (var model in models)
        {
            foreach (var t in model.Triangles)
            {
                if (!palette.Contains((t.Color, t.Metal)))
                    palette.Add((t.Color, t.Metal));
            }
        }

        return palette.Count <= Fields * Fields ? palette : throw new InvalidOperationException("too many colours");
    }

    public static byte[] Model(ClubModel model, List<(Vector3 Color, float Metal)> palette, string material)
    {
        // Corners with the same place, normal and colour are shared.
        var vertices = new List<(Vector3 Place, Vector3 Normal, int Field)>();
        var known = new Dictionary<(Vector3, Vector3, int), ushort>();
        var indices = new List<ushort>();
        foreach (var t in model.Triangles)
        {
            var field = palette.IndexOf((t.Color, t.Metal));
            foreach (var (point, normal) in new[] { (t.A, t.NormalA), (t.B, t.NormalB), (t.C, t.NormalC) })
            {
                // Patches lie a little higher here, so that they don't flicker with the surface below.
                var key = (model.Points[point] + (t.Above > 0 ? normal * 0.0008f : Vector3.Zero), normal, field);
                if (!known.TryGetValue(key, out var index))
                {
                    known[key] = index = checked((ushort)vertices.Count);
                    vertices.Add(key);
                }

                indices.Add(index);
            }
        }

        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        var radius = 0f;
        foreach (var (place, _, _) in vertices)
        {
            min = Vector3.Min(min, place);
            max = Vector3.Max(max, place);
            radius = MathF.Max(radius, place.Length());
        }

        var name = Encoding.ASCII.GetBytes(material + "\0");
        var strings = Align(name.Length, 4);
        var runtime = Align(8 + strings + 56 + 180 + 36 + 4 + 4 + 1, 16) + 128;
        var vertexStart = HeaderSize + DeclarationSize + runtime;
        var vertexBytes = vertices.Count * (PositionSize + SurfaceSize);
        var indexStart = vertexStart + vertexBytes;
        var indexBytes = Align(indices.Count * 2, 16);

        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);

        // File header.
        w.Write(Version);
        w.Write(DeclarationSize);
        w.Write(runtime);
        w.Write((ushort)1); // vertex declarations
        w.Write((ushort)1); // materials
        Three(vertexStart);
        Three(indexStart);
        Three(vertexBytes);
        Three(indexBytes);
        w.Write((byte)1); // one level of detail
        w.Write((byte)1);
        w.Write((ushort)0);

        // Vertex declaration.
        foreach (var e in Elements)
        {
            w.Write(e);
            w.Write(0);
        }

        w.Write((byte)255);
        Zeros(DeclarationSize - (Elements.Length * 8) - 1);

        // Names.
        w.Write((ushort)1);
        w.Write((ushort)0);
        w.Write(strings);
        w.Write(name);
        Zeros(strings - name.Length);

        // Model header.
        w.Write(radius);
        w.Write((ushort)1); // meshes
        w.Write((ushort)0);
        w.Write((ushort)0);
        w.Write((ushort)1); // materials
        Zeros(10);
        w.Write((byte)1); // levels of detail
        w.Write((byte)4);
        Zeros(4);
        w.Write(9216f); // seen up to 96 yalms away (squared)
        Zeros(24);

        // Levels of detail: the one there is, then two empty ones.
        w.Write((ushort)0);
        w.Write((ushort)1);
        w.Write(2304f);
        w.Write(576f);
        foreach (var v in new ushort[] { 1, 0, 1, 0, 0, 0, 1, 0 })
            w.Write(v);
        w.Write(0);
        w.Write(indexStart);
        w.Write(0);
        w.Write(0);
        w.Write(vertexBytes);
        w.Write(indexBytes);
        w.Write(vertexStart);
        w.Write(indexStart);
        w.Write(0);
        w.Write(4096f);
        w.Write(2304f);
        Zeros(108);

        // The mesh.
        w.Write((ushort)vertices.Count);
        w.Write((ushort)0);
        w.Write(indices.Count);
        Zeros(6);
        w.Write((ushort)255); // no bones
        w.Write(0);
        w.Write(0);
        w.Write(vertices.Count * PositionSize);
        w.Write(0);
        w.Write((byte)PositionSize);
        w.Write((byte)SurfaceSize);
        w.Write((byte)0);
        w.Write((byte)2);

        w.Write(0); // the material's name
        w.Write(0); // no bone map
        var used = (int)stream.Position - HeaderSize - DeclarationSize;
        var padding = runtime - 128 - used - 1;
        w.Write((byte)padding);
        Zeros(padding);
        for (var i = 0; i < 2; i++)
        {
            Corner(min);
            Corner(max);
        }

        Zeros(64);

        // Vertices: all positions, then normals and texture coordinates; then the triangles.
        foreach (var (place, _, _) in vertices)
        {
            Halves(place);
            w.Write((Half)1f);
        }

        foreach (var (_, normal, field) in vertices)
        {
            Halves(normal);
            w.Write((Half)0f);
            w.Write((Half)(((field % Fields) + 0.5f) / Fields));
            w.Write((Half)(((field / Fields) + 0.5f) / Fields));
        }

        foreach (var index in indices)
            w.Write(index);
        Zeros(indexBytes - (indices.Count * 2));
        w.Flush();
        return stream.ToArray();

        void Three(int first)
        {
            w.Write(first);
            w.Write(0);
            w.Write(0);
        }

        void Zeros(int count) => w.Write(new byte[count]);

        void Corner(Vector3 v)
        {
            w.Write(v.X);
            w.Write(v.Y);
            w.Write(v.Z);
            w.Write(1f);
        }

        void Halves(Vector3 v)
        {
            w.Write((Half)v.X);
            w.Write((Half)v.Y);
            w.Write((Half)v.Z);
        }
    }

    private static int Align(int value, int to) => (value + to - 1) / to * to;

    private static int IndexOf(byte[] data, byte[] what, int from)
    {
        var at = data.AsSpan(from).IndexOf(what);
        return at < 0 ? -1 : from + at;
    }
}

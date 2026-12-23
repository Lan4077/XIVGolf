using System;
using System.IO;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using System.Text.Json;

namespace XIVGolf.Swings;

/// <summary>
/// One swing, not tied to any skeleton: how each body part turns away from a T-pose, and where the feet, hips and lead
/// arm are, in metres. Axes: X towards the target, Y up, Z towards the ball. The first frame is the address.
/// </summary>
internal sealed class SwingClip
{
    /// <summary>The recorded points, in this order (see <see cref="Points"/>).</summary>
    public const int LeftUpLeg = 0, RightUpLeg = 1, LeftFoot = 2, RightFoot = 3, LeftArm = 4, LeftHand = 5, RightHand = 6, PointCount = 7;

    public required int Frames { get; init; }

    /// <summary>The frame in which the club meets the ball.</summary>
    public required int Impact { get; init; }

    public required bool Putt { get; init; }

    /// <summary>0..1 of the club's full power.</summary>
    public required float Power { get; init; }

    /// <summary>Angle between shaft and ground when addressing the ball (radians).</summary>
    public required float Lie { get; init; }

    /// <summary>The golfer's hip-to-ankle length, to scale steps to another skeleton.</summary>
    public required float LegLength { get; init; }

    /// <summary>[body part][frame]</summary>
    public required Quaternion[][] Rotations { get; init; }

    /// <summary>[point][frame]</summary>
    public required Vector3[][] Points { get; init; }

    /// <summary>How far the lead arm is stretched (1 = straight), per frame.</summary>
    public required float[] ArmStretch { get; init; }

    /// <summary>The club's turn away from its address position, per frame.</summary>
    public required Quaternion[] Club { get; init; }
}

internal enum SwingClub
{
    Putter = 0,
    Driver = 1,
    Iron = 2,
    Wedge = 3,
}

/// <summary>
/// The recorded swings, one full swing per club, from swings.json (zipped, as Base64 text; built by tools/swings, inside
/// the .dll). The motion is from the CMU Graphics Lab Motion Capture Database, subject 64.
/// </summary>
internal sealed class SwingLibrary
{
    public const int Clubs = 4;

    /// <summary>Swings per club: 10%, 20% ... 100% power.</summary>
    public const int Levels = 10;

    public const int FramesPerSecond = 30;

    private readonly SwingTake[] takes;

    private SwingLibrary(string[] bones, SwingTake[] takes)
    {
        Bones = bones;
        this.takes = takes;
    }

    /// <summary>The skeleton bones the body parts of <see cref="SwingClip.Rotations"/> belong to.</summary>
    public string[] Bones { get; }

    public static int LevelFor(float power) => Math.Clamp((int)MathF.Round(power * Levels) - 1, 0, Levels - 1);

    /// <summary>The swing for a power level (0 = 10%). All levels of a club have the same length and impact time.</summary>
    public SwingClip Clip(int club, int level) => takes[club].At((level + 1f) / Levels);

    /// <summary>
    /// Every club gets its own length, a hair apart: that is how the player recognises that the game is playing our file.
    /// </summary>
    public float Duration(int club) => ((takes[club].OutputFrames - 1) / (float)FramesPerSecond) + 0.0013f + (club * 0.0009f);

    public float ImpactTime(int club) => Duration(club) * takes[club].OutputImpact / (takes[club].OutputFrames - 1);

    public static SwingLibrary Load()
    {
        using var resource = typeof(SwingLibrary).Assembly.GetManifestResourceStream("XIVGolf.Swings.swings.json")
            ?? throw new InvalidDataException("swings.json is missing from the plugin");
        using var json = JsonDocument.Parse(resource);
        using var zip = new GZipStream(new MemoryStream(json.RootElement.GetProperty("data").GetBytesFromBase64()), CompressionMode.Decompress);
        using var r = new BinaryReader(zip);

        if (Encoding.ASCII.GetString(r.ReadBytes(4)) != "GSW2")
            throw new InvalidDataException("swings.json has an unknown format");
        var bones = new string[r.ReadByte()];
        if (r.ReadByte() != Clubs)
            throw new InvalidDataException("swings.json holds other clubs than expected");
        for (var i = 0; i < bones.Length; i++)
            bones[i] = Encoding.ASCII.GetString(r.ReadBytes(r.ReadByte()));

        var takes = new SwingTake[Clubs];
        for (var i = 0; i < Clubs; i++)
            takes[i] = new SwingTake(r, bones.Length);
        return new SwingLibrary(bones, takes);
    }
}

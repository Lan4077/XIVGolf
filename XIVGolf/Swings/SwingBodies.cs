using System;
using System.Numerics;

namespace XIVGolf.Swings;

/// <summary>
/// How thick the bodies of the game's races are. A skeleton doesn't tell: a Roegadyn's chest is twice as deep as a Hyur's,
/// a Lalafell's belly is wider than its shoulders. Measured on the bare bodies (in mm), and used to keep arms and club out.
/// </summary>
internal sealed class SwingBody
{
    /// <summary>One level of the trunk: a round bar lying from side to side.</summary>
    /// <param name="Bone">The spine bone it moves with (see <see cref="Spine"/>).</param>
    /// <param name="Middle">From that bone, at rest.</param>
    /// <param name="Side">From the middle to where the round end begins.</param>
    public readonly record struct Level(int Bone, Vector3 Middle, float Side, float Radius);

    public static readonly string[] Spine = { "j_kosi", "j_sebo_a", "j_sebo_b", "j_sebo_c" };

    // Race and sex as in the game's file names; seven levels from the hips up (bone, up, forward, side, radius);
    // the head from its bone (up, forward, radius); radius of forearm and thigh.
    private static readonly SwingBody[] All =
    {
        new(101, new short[] { 0, -88, 18, 44, 110, 0, -13, 18, 50, 109, 0, 62, 30, 39, 92, 2, -9, 37, 17, 112, 2, 65, 28, 34, 121, 3, -3, 93, 0, 42, 3, 72, 73, 0, 29 }, 67, 0, 103, 46, 86),
        new(201, new short[] { 0, -91, -14, 49, 100, 0, -26, -13, 0, 111, 0, 39, 22, 37, 74, 2, -17, 33, 14, 86, 2, 49, 35, 12, 92, 3, -12, 41, 19, 90, 3, 53, 56, 0, 39 }, 65, 0, 101, 38, 74),
        new(301, new short[] { 0, -88, 21, 41, 118, 0, -13, 22, 46, 117, 0, 62, 32, 29, 105, 2, -9, 34, 10, 129, 2, 65, 27, 29, 139, 3, -3, 106, 0, 46, 3, 72, 86, 0, 31 }, 68, 0, 104, 53, 95),
        new(401, new short[] { 0, -91, -15, 50, 102, 0, -26, -13, 0, 113, 0, 39, 22, 38, 75, 2, -17, 34, 14, 87, 2, 49, 39, 10, 97, 3, -12, 45, 16, 95, 3, 53, 61, 0, 39 }, 65, 0, 100, 43, 81),
        new(501, new short[] { 0, -94, 20, 53, 121, 0, -7, 19, 55, 119, 0, 81, 31, 45, 94, 2, 7, 39, 18, 120, 2, 95, 28, 36, 130, 3, 18, 104, 0, 45, 3, 105, 84, 0, 31 }, 91, 0, 140, 50, 91),
        new(601, new short[] { 0, -101, -21, 50, 119, 0, -22, -18, 0, 128, 0, 56, 27, 42, 86, 2, -5, 37, 12, 103, 2, 74, 43, 13, 109, 3, 23, 49, 15, 107, 3, 102, 55, 0, 29 }, 91, 0, 140, 44, 85),
        new(701, new short[] { 0, -88, 19, 42, 107, 0, -13, 17, 49, 105, 0, 62, 29, 37, 88, 2, -9, 36, 19, 110, 2, 65, 28, 38, 119, 3, -3, 91, 0, 43, 3, 72, 73, 0, 29 }, 66, 0, 102, 46, 83),
        new(801, new short[] { 0, -83, -18, 43, 97, 0, -21, -13, 0, 105, 0, 41, 20, 36, 69, 2, -18, 31, 13, 82, 2, 44, 34, 11, 89, 3, -10, 40, 16, 87, 3, 52, 55, 0, 36 }, 62, 0, 95, 37, 71),
        new(901, new short[] { 0, -167, 31, 65, 221, 0, -51, 39, 54, 207, 0, 66, 46, 42, 213, 0, 182, 27, 22, 233, 2, 84, 148, 0, 133, 3, -10, 222, 0, 41, 3, 106, 143, 0, 64 }, 90, 0, 138, 123, 164),
        new(1001, new short[] { 0, -101, -22, 53, 124, 0, -22, -21, 0, 136, 0, 56, 35, 38, 99, 2, -5, 44, 11, 120, 2, 74, 51, 13, 127, 3, 23, 58, 13, 124, 3, 102, 85, 0, 46 }, 71, 0, 110, 52, 96),
        new(1101, new short[] { 0, -33, 8, 14, 94, 0, 11, 9, 24, 90, 0, 55, 11, 26, 78, 2, 9, 21, 20, 75, 2, 53, 17, 18, 70, 3, 7, 34, 0, 35, 3, 51, 27, 0, 34 }, 84, 0, 130, 36, 65),
        new(1201, new short[] { 0, -33, 6, 31, 91, 0, 11, 12, 26, 84, 0, 55, 11, 26, 78, 2, 9, 9, 10, 78, 2, 53, 7, 5, 73, 3, 7, 36, 0, 45, 3, 51, 27, 0, 34 }, 84, 0, 130, 36, 64),
        new(1301, new short[] { 0, -88, 18, 33, 105, 0, -13, 17, 40, 103, 0, 62, 26, 28, 79, 2, -9, 37, 16, 105, 2, 65, 27, 31, 115, 3, -3, 92, 0, 41, 3, 72, 78, 0, 28 }, 68, 0, 105, 50, 89),
        new(1401, new short[] { 0, -83, -17, 41, 95, 0, -21, -10, 0, 100, 0, 41, 18, 35, 65, 2, -18, 29, 14, 76, 2, 44, 32, 13, 83, 3, -10, 38, 19, 82, 3, 52, 51, 0, 36 }, 68, 0, 105, 37, 71),
        new(1501, new short[] { 0, -167, 30, 58, 199, 0, -51, 39, 44, 188, 0, 66, 46, 32, 209, 0, 182, 26, 8, 234, 2, 84, 154, 0, 129, 3, -10, 231, 0, 41, 3, 106, 143, 0, 65 }, 91, 0, 140, 119, 163),
        new(1601, new short[] { 0, -101, -24, 44, 135, 0, -22, -12, 0, 137, 0, 56, 31, 38, 98, 2, -5, 39, 14, 113, 2, 74, 46, 22, 118, 3, 23, 52, 14, 123, 3, 102, 35, 0, 57 }, 71, 0, 110, 60, 100),
        new(1701, new short[] { 0, -88, 19, 47, 110, 0, -13, 17, 54, 108, 0, 62, 28, 35, 87, 2, -9, 34, 17, 102, 2, 65, 26, 34, 111, 3, -3, 85, 0, 40, 3, 72, 71, 0, 28 }, 60, 0, 92, 44, 84),
        new(1801, new short[] { 0, -91, -14, 49, 100, 0, -26, -11, 0, 109, 0, 39, 21, 37, 72, 2, -17, 32, 10, 85, 2, 49, 38, 8, 95, 3, -12, 44, 15, 93, 3, 53, 58, 0, 38 }, 51, 0, 78, 38, 74),
    };

    private readonly int race;

    private SwingBody(int race, short[] levels, int headUp, int headForward, int headRadius, int forearm, int thigh)
    {
        this.race = race;
        Levels = new Level[levels.Length / 5];
        for (var i = 0; i < Levels.Length; i++)
        {
            var at = i * 5;
            Levels[i] = new Level(levels[at], new Vector3(0, levels[at + 1], levels[at + 2]) * 0.001f, levels[at + 3] * 0.001f, levels[at + 4] * 0.001f);
        }

        Head = new Vector3(0, headUp, headForward) * 0.001f;
        HeadRadius = headRadius * 0.001f;
        Forearm = forearm * 0.001f;
        Thigh = thigh * 0.001f;
    }

    public Level[] Levels { get; }
    public Vector3 Head { get; }
    public float HeadRadius { get; }
    public float Forearm { get; }
    public float Thigh { get; }

    /// <summary>The body of a race (such as 801 for a female Miqo'te); the male Hyur's for anything unknown.</summary>
    public static SwingBody Of(int race) => Array.Find(All, b => b.race == race) ?? All[0];
}

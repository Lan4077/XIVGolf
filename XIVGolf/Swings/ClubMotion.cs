using System;
using System.Numerics;

namespace XIVGolf.Swings;

/// <summary>
/// Where the club will be in a moment. The plugin runs before the game moves the character on, so a club put at the hands
/// it sees would always be one frame late, a hand's width in a fast swing. Plain maths, no game access.
/// </summary>
internal static class ClubMotion
{
    /// <summary>The club bone in the character's own space at a (fractional) frame of the swing.</summary>
    /// <param name="chain">The bones from the root down to the club.</param>
    public static (Vector3 Position, Quaternion Rotation) At(FittedSwing swing, int[] chain, int hips, in SwingStance stance, float frame)
    {
        var last = swing.Positions.Length - 1;
        frame = Math.Clamp(frame, 0f, last);
        var i = Math.Min((int)frame, Math.Max(0, last - 1));
        var next = Math.Min(i + 1, last);
        var part = frame - i;
        var position = Vector3.Zero;
        var rotation = Quaternion.Identity;
        foreach (var bone in chain)
        {
            Vector3 p0 = swing.Positions[i][bone], p1 = swing.Positions[next][bone];
            Quaternion q0 = swing.Rotations[i][bone], q1 = swing.Rotations[next][bone];
            if (bone == hips)
                (p0, p1, q0, q1) = (stance.Apply(p0), stance.Apply(p1), stance.Apply(q0), stance.Apply(q1));
            position += Vector3.Transform(Vector3.Lerp(p0, p1, part), rotation);
            rotation = Quaternion.Normalize(rotation * Quaternion.Slerp(q0, q1, part));
        }

        return (position, rotation);
    }

    /// <summary>
    /// The club as seen now, moved on by what the swing does until <paramref name="then"/>. Starting from what is seen
    /// keeps it in the hands even while the game blends the swing in or out.
    /// </summary>
    public static (Vector3 Position, Quaternion Rotation) Ahead((Vector3 Position, Quaternion Rotation) seen,
        (Vector3 Position, Quaternion Rotation) now, (Vector3 Position, Quaternion Rotation) then)
    {
        // The difference between seen and planned, in the club's own directions, stays the same for this moment.
        var back = Quaternion.Conjugate(now.Rotation);
        var offset = Vector3.Transform(seen.Position - now.Position, back);
        var turn = Quaternion.Normalize(back * seen.Rotation);
        return (then.Position + Vector3.Transform(offset, then.Rotation), Quaternion.Normalize(then.Rotation * turn));
    }
}

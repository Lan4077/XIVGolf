using System;
using System.Numerics;

namespace XIVGolf.Swings;

/// <summary>
/// Where the golfer stands, as a turn and a shift of the whole body inside the animation. The character itself keeps its
/// position and facing (the game rewrites how it is drawn from those every frame), so the animation carries the body to
/// its place beside the ball. Plain maths, no game access.
/// </summary>
internal readonly record struct SwingStance(Quaternion Turn, Vector3 Shift)
{
    /// <summary>
    /// What the files are written with: the target straight ahead and the ball one yalm in front. Nearly right for most
    /// shots, in case a frame shows before the real stance is set.
    /// </summary>
    public static SwingStance Default(Vector3 ballOffset)
    {
        var turn = Facing(Vector3.UnitZ);
        return new SwingStance(turn, Vector3.UnitZ - Vector3.Transform(ballOffset, turn));
    }

    /// <summary>A golfer has the target on the left: the body's left (+X) points along the aim.</summary>
    public static Quaternion Facing(Vector3 aim) => Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(-aim.Z, aim.X));

    /// <summary>The place beside the ball from which the swing meets it.</summary>
    public static Vector3 Place(Vector3 ball, Vector3 aim, Vector3 ballOffset, float scale) => ball - Vector3.Transform(ballOffset * scale, Facing(aim));

    /// <summary>The stance that puts the body at <paramref name="place"/>, for a character drawn at this position, facing and size.</summary>
    public static SwingStance For(Vector3 position, Quaternion rotation, float scale, Vector3 place, Vector3 aim)
    {
        var back = Quaternion.Conjugate(Quaternion.Normalize(rotation));
        return new SwingStance(Quaternion.Normalize(back * Facing(aim)), Vector3.Transform(place - position, back) / scale);
    }

    public Vector3 Apply(Vector3 hips) => Vector3.Transform(hips, Turn) + Shift;

    public Quaternion Apply(Quaternion hips) => Quaternion.Normalize(Turn * hips);
}

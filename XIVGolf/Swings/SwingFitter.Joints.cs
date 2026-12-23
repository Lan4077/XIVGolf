using System;
using System.Numerics;

namespace XIVGolf.Swings;

/// <summary>
/// The arm's joints the way doctors and movement scientists describe them, each in the frame of the bone before it:
/// the upper arm in the chest's (which way it is raised, how far, and its turn about its own axis), the elbow, the forearm's
/// turn in the upper arm's, the hand's bend in the forearm's. Angles counted from a bone's rest pose can't tell a natural
/// pose from a broken one.
/// </summary>
internal sealed partial class SwingFitter
{
    /// <summary>All in radians; the same signs for both arms.</summary>
    /// <param name="Plane">Where the raised arm points: 0 to the side, 90° ahead, more: across the chest, less than 0: behind.</param>
    /// <param name="Raised">0 hanging, 90° level.</param>
    /// <param name="Turned">The upper arm about its own axis: inwards (+), outwards (-). 0: hanging with the elbow's crease ahead.</param>
    /// <param name="Fold">The elbow: 0 straight.</param>
    /// <param name="Roll">The forearm: palm up (+), palm down (-). 0: the thumb on the side of the elbow's crease.</param>
    /// <param name="Bend">The wrist: towards the palm (+), towards the back of the hand (-).</param>
    /// <param name="Tilt">The wrist: towards the thumb (+), towards the little finger (-).</param>
    private readonly record struct ArmAngles(float Plane, float Raised, float Turned, float Fold, float Roll, float Bend, float Tilt);

    // Usual ranges of motion (AAOS and similar tables); the first pair is comfortable, the second the end of the range.
    private static readonly Limit PlaneRange = new(-30, 100, -60, 130);
    private static readonly Limit RaisedRange = new(0, 120, 0, 160);
    private static readonly Limit TurnedRange = new(-55, 50, -90, 75);
    private static readonly Limit FoldRange = new(0, 115, 0, 140);
    private static readonly Limit RollRange = new(-50, 50, -80, 80);
    private static readonly Limit BendRange = new(-40, 35, -65, 65);
    private static readonly Limit TiltRange = new(-25, 15, -32, 22);

    private static ArmAngles JointsOf(ArmBones arm, Quaternion chest, Quaternion upper, Quaternion lower, Quaternion hand, float fold)
    {
        // The upper arm, seen from the chest.
        var back = Quaternion.Conjugate(chest);
        var shoulder = back * upper;
        var along = Vector3.Transform(arm.UpperAxis, shoulder);
        var plane = MathF.Atan2(along.Z, along.X * arm.Out);
        var raised = MathF.Acos(Math.Clamp(-along.Y, -1f, 1f));

        // Its own turn: against an arm that went there the shortest way from hanging, with the crease ahead.
        var straight = Vector3.Transform(Vector3.UnitZ, Between(-Vector3.UnitY, along));
        var turned = Angle(straight, Vector3.Transform(arm.UpperCrease, shoulder), along) * arm.Out;

        // The forearm's: the thumb against the crease.
        var fore = Vector3.Transform(arm.ForeAxis, lower);
        var fingers = Vector3.Transform(arm.Fingers, hand);
        var thumb = Vector3.Transform(Vector3.Transform(arm.Across, hand), Between(fingers, fore));
        var roll = -Angle(Vector3.Transform(arm.ForeCrease, lower), thumb, fore) * arm.Out;

        var palm = Vector3.Cross(fore, thumb) * arm.Out;
        var bend = MathF.Atan2(Vector3.Dot(fingers, palm), Vector3.Dot(fingers, fore));
        var tilt = MathF.Asin(Math.Clamp(Vector3.Dot(fingers, thumb), -1f, 1f));
        return new ArmAngles(plane, raised, turned, fold, roll, bend, tilt);
    }

    /// <summary>From one direction to another about an axis square to both.</summary>
    private static float Angle(Vector3 from, Vector3 to, Vector3 axis) =>
        MathF.Atan2(Vector3.Dot(Vector3.Cross(from, to), axis), Vector3.Dot(from, to));

    /// <summary>How uncomfortable these joint angles are.</summary>
    private static float Discomfort(in ArmAngles j)
    {
        // An arm that hangs has no direction it is raised in.
        var level = MathF.Sin(MathF.Min(j.Raised, MathF.PI / 2f));
        level *= level;
        float bend = j.Bend + (12f * Degree), tilt = j.Tilt + (8f * Degree); // a hand at rest is bent back a little
        return (j.Turned * j.Turned * 1.5f) + (j.Roll * j.Roll * 2f) + (((bend * bend) + (tilt * tilt)) * 6f) +
            (PlaneRange.Cost(j.Plane) * level) + RaisedRange.Cost(j.Raised) + TurnedRange.Cost(j.Turned) + FoldRange.Cost(j.Fold) +
            RollRange.Cost(j.Roll) + BendRange.Cost(j.Bend) + TiltRange.Cost(j.Tilt);
    }

    /// <summary>What it costs to turn the arm about its own axis from one frame to the next.</summary>
    private static float Spin(in ArmAngles from, in ArmAngles to)
    {
        const float calm = 10f * Degree; // a frame, 30 a second: faster shows as a flick
        var turned = MathF.Abs(MathF.IEEERemainder(to.Turned - from.Turned, MathF.Tau));
        var roll = MathF.Abs(MathF.IEEERemainder(to.Roll - from.Roll, MathF.Tau));
        float over = MathF.Max(0f, turned - calm), overRoll = MathF.Max(0f, roll - calm);
        return (((turned * turned) + (roll * roll)) * 15f) + (((over * over) + (overRoll * overRoll)) * 2000f);
    }
}

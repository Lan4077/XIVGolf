using System;
using System.Collections.Generic;
using System.Numerics;

namespace XIVGolf.Swings;

/// <summary>A character's skeleton at rest: bone names, parents and local transforms, copied out of the game.</summary>
internal sealed class SwingSkeleton
{
    private readonly Dictionary<string, int> index = new(StringComparer.Ordinal);

    public SwingSkeleton(string name, string[] bones, short[] parents, Vector3[] positions, Quaternion[] rotations)
    {
        Name = name;
        Bones = bones;
        Parents = parents;
        Positions = positions;
        Rotations = rotations;
        for (var i = 0; i < bones.Length; i++)
            index.TryAdd(bones[i], i);

        // At rest, in the character's own space.
        WorldRotations = new Quaternion[bones.Length];
        WorldPositions = new Vector3[bones.Length];
        for (var i = 0; i < bones.Length; i++)
        {
            var p = parents[i];
            WorldRotations[i] = p < 0 ? rotations[i] : Quaternion.Normalize(WorldRotations[p] * rotations[i]);
            WorldPositions[i] = p < 0 ? positions[i] : WorldPositions[p] + Vector3.Transform(positions[i], WorldRotations[p]);
        }
    }

    public string Name { get; }

    /// <summary>Race and sex as in the game's file names, such as 801 for a female Miqo'te.</summary>
    public int Race { get; init; } = 101;

    public TailKind Tail { get; init; }

    /// <summary>The character has cat ears (Miqo'te). On other races the same bones carry ordinary ears or none.</summary>
    public bool Ears { get; init; }

    public string[] Bones { get; }
    public short[] Parents { get; }
    public Vector3[] Positions { get; }
    public Quaternion[] Rotations { get; }
    public Quaternion[] WorldRotations { get; }
    public Vector3[] WorldPositions { get; }

    public bool Has(string bone) => index.ContainsKey(bone);

    /// <summary>Index of a bone; throws when the skeleton doesn't have it (then this character gets no swings).</summary>
    public int this[string bone] => index.TryGetValue(bone, out var i) ? i : throw new InvalidOperationException($"no bone {bone}");
}

/// <summary>A swing fitted to one skeleton: local bone transforms per frame, and where the ball has to be.</summary>
internal sealed class FittedSwing
{
    /// <summary>[frame][bone]</summary>
    public required Vector3[][] Positions { get; init; }

    /// <summary>[frame][bone]</summary>
    public required Quaternion[][] Rotations { get; init; }

    /// <summary>The ball relative to the character (X towards the target, Z in front), at scale 1.</summary>
    public required Vector3 Ball { get; init; }

    /// <summary>From the grip (the weapon bone) to the club head, at scale 1.</summary>
    public required float ClubLength { get; init; }

    /// <summary>The shaft's angle to the ground at the ball (radians).</summary>
    public required float Lie { get; init; }

    /// <summary>Arm length compared to the male Hyur's.</summary>
    public required float Size { get; init; }

    /// <summary>From the middle of the grip to the end of the upper hand, at scale 1.</summary>
    public required float HandsReach { get; init; }
}

/// <summary>
/// Fits a recorded swing to a character's skeleton, so every race swings with its own proportions: the body copies the
/// golfer's turns, the feet are planted, and the club is steered so that its head meets the ball on the impact frame. The
/// arms then hold the club within the limits of real joints (SwingFitter.Arms.cs). Plain maths, no game access.
/// </summary>
internal sealed partial class SwingFitter
{
    private const float MaxNeck = 62f * Degree;
    private const float MaxAnkleTwist = 22f * Degree;
    private const float Degree = MathF.PI / 180f;

    private readonly SwingSkeleton sk;
    private readonly int[] bodyBones;

    /// <summary>World rotations of the skeleton with both arms stretched sideways, the pose the recording starts from.</summary>
    private readonly Quaternion[] tPose;

    // The pose being solved: world rotations set so far, and the local positions of the bones that move.
    private readonly bool[] fixedBone;
    private readonly Quaternion[] fixedRotation;
    private readonly Vector3[] position;
    private readonly Quaternion[] world;
    private readonly Vector3[] place;

    private readonly ArmBones left, right;
    private readonly int hara, kosi, legL, legR, clubBone;
    private readonly float ankle;
    private readonly float armLength;

    /// <summary>Arm length compared to the male Hyur's, for grips and hand sizes.</summary>
    private readonly float handScale;

    private readonly SwingBody shape;

    /// <summary>How much further the golfer bends at the hips than the recorded one, so that the arms hang free.</summary>
    private const float ExtraLean = 22f * Degree;

    public SwingFitter(SwingSkeleton skeleton, string[] body)
    {
        sk = skeleton;
        var n = sk.Bones.Length;
        bodyBones = new int[body.Length];
        for (var i = 0; i < body.Length; i++)
            bodyBones[i] = sk[body[i]];

        hara = sk["n_hara"];
        kosi = sk["j_kosi"];
        legL = sk["j_asi_a_l"];
        legR = sk["j_asi_a_r"];
        clubBone = sk["n_buki_r"];
        ankle = sk.WorldPositions[sk["j_asi_d_l"]].Y;
        armLength = sk.Positions[sk["j_ude_b_l"]].Length() + sk.Positions[sk["j_te_l"]].Length();
        handScale = Math.Clamp(armLength / 0.546f, 0.4f, 1.6f);

        shape = SwingBody.Of(sk.Race);

        fixedBone = new bool[n];
        fixedRotation = new Quaternion[n];
        position = new Vector3[n];
        world = new Quaternion[n];
        place = new Vector3[n];
        tPose = MakeTPose();
        left = new ArmBones(sk, "l", 1f);
        right = new ArmBones(sk, "r", -1f);
    }

    public FittedSwing Fit(SwingClip clip)
    {
        var scale = (sk.WorldPositions[legL].Y - ankle) / clip.LegLength;
        Array.Copy(sk.Positions, position, position.Length);
        gripAngle = clip.Putt ? PutterGripAngle : GripAngle;
        hold = HoldFor(gripAngle);

        // The club at address: from the grip down to the ball at the club's lie angle.
        var down = new Vector3(0, -MathF.Sin(clip.Lie), MathF.Cos(clip.Lie));
        var toeUp = new Vector3(0, MathF.Cos(clip.Lie), MathF.Sin(clip.Lie));
        var grips = new Vector3[clip.Frames];
        for (var f = 0; f < clip.Frames; f++)
        {
            var frame = f;
            Body(i => clip.Rotations[i][frame], Bent(clip, frame));
            grips[f] = Grip(p => clip.Points[p][frame], clip.ArmStretch[f], scale);
        }

        // The body without arms, twice: the shoulders follow the hands, and the hands keep out of the body.
        var bodies = new BodyPose[clip.Frames];
        var recorded = (Vector3[])grips.Clone();
        var give = new Vector3[clip.Frames];
        for (var round = 0; round < 3; round++)
        {
            for (var f = 0; f < clip.Frames; f++)
                Pose(f);

            // The hands stay in front of the chest, outside of the body, and where both arms reach.
            Settle(grips, recorded, bodies, clip.Club, down, toeUp, clip.Impact);
            if (round == 2)
                break;

            // The knees give a little through the ball, so that one club length reaches the ground there and at address.
            var low = (grips[clip.Impact] - grips[0]) with { X = 0 };
            low.Z *= 0.4f; // (the hips go back a little)
            for (var f = 0; f < clip.Frames; f++)
            {
                var t = (f - clip.Impact) / (0.28f * SwingLibrary.FramesPerSecond);
                var less = low * MathF.Exp(-t * t);
                give[f] += less;
                recorded[f] -= less;
                grips[f] -= less;
            }
        }

        void Pose(int f)
        {
            var frame = f;
            Vector3 Point(int p) => Scaled(clip.Points[p][frame], scale);

            Body(i => clip.Rotations[i][frame], Bent(clip, frame));
            Head();
            position[hara] = Hips(Point) - sk.Positions[sk.Parents[hara]] - give[f];
            Leg("l", Point(SwingClip.LeftFoot));
            Leg("r", Point(SwingClip.RightFoot));
            left.Collar(this, HandOn(left, clip.Club[f], grips[f], down, toeUp).Wrist);
            right.Collar(this, HandOn(right, clip.Club[f], grips[f], down, toeUp).Wrist);
            Solve();
            var trunk = Trunk();
            bodies[f] = new BodyPose((bool[])fixedBone.Clone(), (Quaternion[])fixedRotation.Clone(), position[hara],
                left.ShoulderOf(this, trunk), right.ShoulderOf(this, trunk), trunk);
        }

        var length = grips[0].Y / MathF.Sin(clip.Lie);
        var ball = grips[0] + (down * length);

        // The recording has no club, so its path is estimated from the hands: turn it a little around the impact.
        var hit = clip.Impact;
        var steer = Between(Vector3.Transform(down, clip.Club[hit]), ToGround(grips[hit], ball, length));
        var clubs = new Quaternion[clip.Frames];
        for (var f = 0; f < clip.Frames; f++)
            clubs[f] = Quaternion.Normalize(Quaternion.Slerp(Quaternion.Identity, steer, Steering(f - hit, clip.Power)) * clip.Club[f]);

        // The club turned as far as wrists, elbows and shoulders can follow.
        clubs = ComfortableClub(clip, clubs, grips, bodies, down, toeUp);
        AboveGround(clubs, grips, down, length);
        for (var pass = 0; pass < 2; pass++)
        {
            KeepInReach(grips, bodies, clubs, down, toeUp);
            Calm(grips, recorded);
        }

        // The hands may have moved a little: the head still has to touch the ground at the impact.
        var touch = Between(Vector3.Transform(down, clubs[hit]), ToGround(grips[hit], HeadAt(hit), length));
        for (var f = 0; f < clip.Frames; f++)
            clubs[f] = Quaternion.Normalize(Quaternion.Slerp(Quaternion.Identity, touch, NearImpact(f - hit)) * clubs[f]);

        // The ball lies where the club comes through. At address the club points at it.
        ball = HeadAt(hit) with { Y = ball.Y };
        var aim = Between(Vector3.Transform(down, clubs[0]), ToGround(grips[0], ball, length));
        for (var f = 0; f < hit; f++)
        {
            var t = Math.Clamp(f / (hit * 0.6f), 0f, 1f);
            clubs[f] = Quaternion.Normalize(Quaternion.Slerp(Quaternion.Identity, aim, 1f - (t * t * (3f - (2f * t)))) * clubs[f]);
        }

        AboveGround(clubs, grips, down, length);
        var calm = clip.Putt ? 3f : 0.05f + (0.3f * Math.Clamp((0.65f - clip.Power) / 0.4f, 0f, 1f));
        var leftElbow = ElbowPath(left, clubs, grips, bodies, down, toeUp, f => bodies[f].Left, calm);
        var rightElbow = ElbowPath(right, clubs, grips, bodies, down, toeUp, f => bodies[f].Right, calm);

        var positions = new Vector3[clip.Frames][];
        var rotations = new Quaternion[clip.Frames][];
        var tail = new TailFrame[clip.Frames];
        for (var f = 0; f < clip.Frames; f++)
        {
            Array.Copy(bodies[f].Fixed, fixedBone, fixedBone.Length);
            Array.Copy(bodies[f].Turns, fixedRotation, fixedRotation.Length);
            position[hara] = bodies[f].Hara;
            PoseArm(left, bodies[f].Left, HandOn(left, clubs[f], grips[f], down, toeUp), leftElbow[f]);
            PoseArm(right, bodies[f].Right, HandOn(right, clubs[f], grips[f], down, toeUp), rightElbow[f]);

            // The right hand's weapon bone carries the club: origin at the grip, -Y down the shaft, Z to the toe.
            var shaft = Vector3.Transform(down, clubs[f]);
            var toe = Vector3.Transform(toeUp, clubs[f]);
            Set(clubBone, Basis(Vector3.Cross(-shaft, toe), -shaft, toe));
            position[clubBone] = sk.Positions[clubBone];
            Solve();
            var hand = sk.Parents[clubBone];
            position[clubBone] = Vector3.Transform(grips[f] - place[hand], Quaternion.Conjugate(world[hand]));
            Solve();

            positions[f] = (Vector3[])position.Clone();
            rotations[f] = Locals();
            tail[f] = TailAt(grips[f]);
        }

        Tail(clip, tail, rotations);
        Ears(clip, rotations);

        // The golfer cuts across the ball a little. Turn the stance by half of that, so that neither the club's path nor
        // the feet look off the line to the target.
        Vector3 HeadAt(int f) => grips[f] + (Vector3.Transform(down, clubs[f]) * length);
        var through = HeadAt(hit + 1) - HeadAt(hit - 1);
        var line = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(through.Z, through.X) * 0.5f);
        for (var f = 0; f < clip.Frames; f++)
        {
            positions[f][hara] = Vector3.Transform(positions[f][hara], line);
            rotations[f][hara] = Quaternion.Normalize(line * rotations[f][hara]);
        }

        ball = Vector3.Transform(ball, line);
        KeepSigns(rotations);
        return new FittedSwing { Positions = positions, Rotations = rotations, Ball = ball with { Y = 0 }, ClubLength = length, Lie = clip.Lie, Size = handScale, HandsReach = hold.Reach };
    }

    /// <summary>From the grip to where a club of this length touches the ground in the ball's direction.</summary>
    private static Vector3 ToGround(Vector3 grip, Vector3 ball, float length)
    {
        var flat = (ball - grip) with { Y = 0 };
        var height = MathF.Min(grip.Y, length * 0.999f);
        return (Vector3.Normalize(flat) * MathF.Sqrt((length * length) - (height * height))) with { Y = -height };
    }

    // ------------------------------------------------------------------ body

    /// <summary>Starts a pose: every recorded body part turned as the golfer's, everything else at rest.</summary>
    private void Body(Func<int, Quaternion> turn, float bent)
    {
        Array.Clear(fixedBone);
        for (var i = 0; i < bodyBones.Length; i++)
            Set(bodyBones[i], turn(i) * tPose[bodyBones[i]]);
        Lean(bent);
    }

    /// <summary>1 until the club has met the ball, then the golfer straightens up. After a putt or a soft shot he stays down.</summary>
    private static float Bent(SwingClip clip, int frame)
    {
        if (clip.Putt)
            return 1f;
        var t = Math.Clamp((frame - clip.Impact) / 14f, 0f, 1f);
        var hard = Math.Clamp((clip.Power - 0.25f) / 0.45f, 0f, 1f);
        return 1f - (hard * t * t * (3f - (2f * t)));
    }

    /// <summary>
    /// Bends the back forward a little, so that the arms hang clear of the chest: the recorded golfer is slim. The head
    /// keeps looking where it did.
    /// </summary>
    private void Lean(float bent)
    {
        var hinge = Quaternion.CreateFromAxisAngle(Vector3.UnitX, ExtraLean * bent);
        foreach (var bone in new[] { "n_hara", "j_kosi", "j_sebo_a", "j_sebo_b", "j_sebo_c" })
        {
            if (sk.Has(bone) && fixedBone[sk[bone]])
                fixedRotation[sk[bone]] = Quaternion.Normalize(hinge * fixedRotation[sk[bone]]);
        }

        var pelvis = fixedRotation[kosi] * Quaternion.Conjugate(sk.WorldRotations[kosi]);
        var ahead = Vector3.Transform(Vector3.UnitZ, pelvis);

        // The right hand is lower on the club, so the right shoulder is lower too.
        var drop = MathF.Min(0.8f * hold.Gap / Vector3.Distance(sk.WorldPositions[left.Upper], sk.WorldPositions[right.Upper]), 20f * Degree);
        var share = 0f;
        foreach (var bone in new[] { "j_sebo_a", "j_sebo_b", "j_sebo_c" })
        {
            share += 1f / 3f;
            if (sk.Has(bone) && fixedBone[sk[bone]])
                fixedRotation[sk[bone]] = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(ahead, drop * bent * bent * bent * share) * fixedRotation[sk[bone]]);
        }
    }

    /// <summary>A recorded point in this skeleton's size, with the soles on the ground.</summary>
    private Vector3 Scaled(Vector3 p, float scale) => (p * scale) + new Vector3(0, ankle, 0);

    /// <summary>Where the hip bone goes so that the legs hang from the golfer's hip joints.</summary>
    private Vector3 Hips(Func<int, Vector3> point)
    {
        var middle = (point(SwingClip.LeftUpLeg) + point(SwingClip.RightUpLeg)) * 0.5f;
        var joints = (sk.Positions[legL] + sk.Positions[legR]) * 0.5f;
        return middle - Vector3.Transform(joints, fixedRotation[kosi]);
    }

    /// <summary>The middle of the grip: the golfer's lead arm, as straight as his, on this skeleton's arm length.</summary>
    private Vector3 Grip(Func<int, Vector3> recorded, float stretch, float scale)
    {
        Vector3 Point(int p) => Scaled(recorded(p), scale);

        var at = Hips(Point) + sk.Positions[sk["j_sebo_a"]];
        ReadOnlySpan<(string From, string To)> chain = new[]
        {
            ("j_sebo_a", "j_sebo_b"), ("j_sebo_b", "j_sebo_c"), ("j_sebo_c", "j_sako_l"), ("j_sako_l", "j_ude_a_l"),
        };
        foreach (var (from, to) in chain)
            at += Vector3.Transform(sk.Positions[sk[to]], fixedRotation[sk[from]]);

        var arm = Vector3.Normalize(Point(SwingClip.LeftHand) - Point(SwingClip.LeftArm));
        var hands = Point(SwingClip.RightHand) - Point(SwingClip.LeftHand);
        return at + (arm * ((stretch * armLength) + (0.12f * handScale))) + (hands * 0.5f);
    }

    private void Leg(string side, Vector3 foot)
    {
        int thigh = sk["j_asi_a_" + side], knee = sk["j_asi_b_" + side], calf = sk["j_asi_c_" + side], ankleBone = sk["j_asi_d_" + side];
        var footTurn = fixedRotation[ankleBone] * Quaternion.Conjugate(sk.WorldRotations[ankleBone]);
        Solve();

        // The knee is a hinge: it points where the golfer's thigh points, and only bends backwards.
        var forward = Vector3.Transform(Vector3.UnitZ, fixedRotation[thigh] * Quaternion.Conjugate(sk.WorldRotations[thigh]));
        var rest = new Limb(sk.WorldPositions[thigh], sk.WorldPositions[knee], sk.WorldPositions[ankleBone], -Vector3.UnitZ);
        rest.Bend(place[thigh], foot, forward, out var upper, out var lower, out _);
        Set(thigh, upper * sk.WorldRotations[thigh]);
        Set(knee, lower * sk.WorldRotations[knee]);
        Set(calf, lower * sk.WorldRotations[calf]);

        // The foot stays planted, but swivels along before the ankle twists too far.
        var ankleTurn = Quaternion.Conjugate(lower) * footTurn;
        var twist = TwistAbout(ankleTurn, Vector3.UnitY);
        var spare = twist - Math.Clamp(twist, -MaxAnkleTwist, MaxAnkleTwist);
        Set(ankleBone, Quaternion.CreateFromAxisAngle(Vector3.UnitY, -spare) * footTurn * sk.WorldRotations[ankleBone]);
    }

    /// <summary>Shares the turn of the head between neck and head, within what a neck can do.</summary>
    private void Head()
    {
        int chest = sk["j_sebo_c"], neck = sk["j_kubi"], head = sk["j_kao"];
        var chestTurn = fixedRotation[chest] * Quaternion.Conjugate(sk.WorldRotations[chest]);
        var turn = Quaternion.Conjugate(chestTurn) * fixedRotation[head] * Quaternion.Conjugate(sk.WorldRotations[head]);
        if (turn.W < 0)
            turn = -turn;
        var angle = 2f * MathF.Acos(Math.Clamp(turn.W, -1f, 1f));
        if (angle > MaxNeck)
            turn = Quaternion.Slerp(Quaternion.Identity, turn, MaxNeck / angle);
        Set(neck, chestTurn * Quaternion.Slerp(Quaternion.Identity, turn, 0.5f) * sk.WorldRotations[neck]);
        Set(head, chestTurn * turn * sk.WorldRotations[head]);
    }

    // ------------------------------------------------------------------ solving

    private void Set(int bone, Quaternion rotation)
    {
        fixedBone[bone] = true;
        fixedRotation[bone] = Quaternion.Normalize(rotation);
    }

    /// <summary>World transforms of the whole pose: set bones keep their rotation, the others follow their parent.</summary>
    private void Solve()
    {
        for (var i = 0; i < world.Length; i++)
        {
            var p = sk.Parents[i];
            world[i] = fixedBone[i] ? fixedRotation[i] : p < 0 ? sk.Rotations[i] : Quaternion.Normalize(world[p] * sk.Rotations[i]);
            place[i] = p < 0 ? position[i] : place[p] + Vector3.Transform(position[i], world[p]);
        }
    }

    private Quaternion[] Locals()
    {
        var local = new Quaternion[world.Length];
        for (var i = 0; i < local.Length; i++)
        {
            var p = sk.Parents[i];
            local[i] = p < 0 ? world[i] : Quaternion.Normalize(Quaternion.Conjugate(world[p]) * world[i]);
        }

        return local;
    }

    /// <summary>q and -q are the same rotation; keep neighbours on the same side, so blending takes the short way.</summary>
    private static void KeepSigns(Quaternion[][] frames)
    {
        for (var f = 1; f < frames.Length; f++)
        {
            for (var i = 0; i < frames[f].Length; i++)
            {
                if (Quaternion.Dot(frames[f][i], frames[f - 1][i]) < 0)
                    frames[f][i] = -frames[f][i];
            }
        }
    }

    private Quaternion[] MakeTPose()
    {
        var pose = (Quaternion[])sk.WorldRotations.Clone();
        foreach (var (side, x) in new[] { ("l", 1f), ("r", -1f) })
        {
            int upper = sk["j_ude_a_" + side], fore = sk["j_ude_b_" + side], hand = sk["j_te_" + side];
            var sideways = new Vector3(x, 0, 0);
            var turnUpper = Between(sk.WorldPositions[fore] - sk.WorldPositions[upper], sideways);
            var turnFore = Between(sk.WorldPositions[hand] - sk.WorldPositions[fore], sideways);
            for (var i = 0; i < pose.Length; i++)
            {
                if (IsUnder(i, fore))
                    pose[i] = turnFore * sk.WorldRotations[i];
                else if (IsUnder(i, upper))
                    pose[i] = turnUpper * sk.WorldRotations[i];
            }
        }

        return pose;
    }

    private bool IsUnder(int bone, int ancestor)
    {
        for (; bone >= 0; bone = sk.Parents[bone])
        {
            if (bone == ancestor)
                return true;
        }

        return false;
    }

    /// <summary>The shortest turn from one direction to another.</summary>
    internal static Quaternion Between(Vector3 from, Vector3 to)
    {
        from = Vector3.Normalize(from);
        to = Vector3.Normalize(to);
        var axis = Vector3.Cross(from, to);
        var sin = axis.Length();
        if (sin < 1e-7f)
            return Quaternion.Identity;
        return Quaternion.CreateFromAxisAngle(axis / sin, MathF.Atan2(sin, Vector3.Dot(from, to)));
    }

    /// <summary>The rotation whose own X, Y and Z axes point along these (right-handed, unit length) directions.</summary>
    private static Quaternion Basis(Vector3 x, Vector3 y, Vector3 z) =>
        Quaternion.CreateFromRotationMatrix(new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1));
}

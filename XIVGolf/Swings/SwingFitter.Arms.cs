using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading.Tasks;

namespace XIVGolf.Swings;

/// <summary>
/// The arms. Both hands hold the club in a fixed golf grip, so the only freedom left is how the club is rolled round its
/// shaft, how far the wrists let it lag, and where the elbows point. For every frame many of these are tried and rated
/// against the limits of human joints; the smoothest path through the best ones is used.
/// </summary>
internal sealed partial class SwingFitter
{
    /// <summary>The shaft lies diagonally across the palm: this far from the direction of the hand.</summary>
    private const float GripAngle = 52f * Degree;

    /// <summary>A putter lies along the palm instead, in line with the forearms.</summary>
    private const float PutterGripAngle = 40f * Degree;

    private float gripAngle = GripAngle;

    // How far joints go (soft: comfortable, hard: never on purpose). Usual textbook ranges of motion.
    private static readonly Limit ForearmRoll = new(-72, 72, -85, 85);
    private static readonly Limit WristBend = new(-50, 50, -68, 68);
    private static readonly Limit WristTilt = new(-28, 22, -38, 30); // towards the little finger, towards the thumb
    private static readonly Limit ArmTwist = new(-70, 70, -92, 92);
    private static readonly Limit Elbow = new(0, 120, 0, 142);

    /// <summary>How far a shoulder can be brought forward or down to reach.</summary>
    private const float ShoulderReach = 36f * Degree;

    /// <summary>What a twisted arm costs, per radian squared.</summary>
    private const float Relaxed = 0.7f;

    private const int RollSteps = 24; // of 15 degrees, all the way round
    private const int MaxRoll = 6; // steps to either side that are tried
    private const int LagSteps = 17; // of 8 degrees, the middle one = as recorded
    private const float LagStep = 8f * Degree;
    private const int ElbowSteps = 72; // of 5 degrees
    private const int ElbowSpeed = 4; // steps from one frame to the next

    /// <summary>1 at the impact, falling off within a few frames: there the club must do what the ball needs.</summary>
    private static float NearImpact(int frames)
    {
        var t = frames / (float)SwingLibrary.FramesPerSecond;
        var width = t < 0 ? 0.16f : 0.22f;
        return MathF.Exp(-(t / width) * (t / width));
    }

    /// <summary>
    /// How much of the correction at the impact holds in other frames. After a soft shot the club stays near where it
    /// met the ball, so the correction stays too.
    /// </summary>
    private static float Steering(int frames, float power)
    {
        var near = NearImpact(frames);
        return frames <= 0 ? near : float.Lerp(near, 1f, Math.Clamp((0.7f - power) / 0.4f, 0f, 1f));
    }

    /// <summary>A joint angle's range, in degrees.</summary>
    private readonly record struct Limit(float SoftMin, float SoftMax, float HardMin, float HardMax)
    {
        /// <summary>0 while comfortable, growing quickly past the soft limit and steeply past the hard one.</summary>
        public float Cost(float radians)
        {
            var a = radians / Degree;
            var soft = MathF.Max(SoftMin - a, a - SoftMax);
            if (soft <= 0)
                return 0;
            var hard = MathF.Max(0, MathF.Max(HardMin - a, a - HardMax));
            var broken = MathF.Max(0, hard - 18f); // a spin through an impossible angle is worse than touching the body
            return (soft * soft * 0.01f) + (hard * hard * 0.5f) + (broken * broken * 20f);
        }
    }

    /// <summary>A two-bone limb with a hinge in the middle (elbow, knee), measured at rest.</summary>
    private readonly struct Limb
    {
        private readonly float upperLength, lowerLength;
        private readonly Quaternion upperRest, lowerRest;

        /// <param name="folds">The direction the lower part moves in when the joint bends.</param>
        public Limb(Vector3 a, Vector3 b, Vector3 c, Vector3 folds)
        {
            upperLength = (b - a).Length();
            lowerLength = (c - b).Length();
            var hinge = Vector3.Cross(Vector3.Normalize(c - a), folds);
            upperRest = Quaternion.Conjugate(Frame(b - a, hinge));
            lowerRest = Quaternion.Conjugate(Frame(c - b, hinge));
        }

        public float Reach => upperLength + lowerLength;

        /// <summary>
        /// Both parts' turns away from rest so that the end is at <paramref name="goal"/> (or as near as it reaches) and
        /// the joint sticks out towards <paramref name="pole"/>.
        /// </summary>
        /// <returns>How far the end stays short of the goal.</returns>
        public float Bend(Vector3 from, Vector3 goal, Vector3 pole, out Quaternion upper, out Quaternion lower, out float angle)
        {
            var to = goal - from;
            var wanted = to.Length();
            var dist = Math.Clamp(wanted, MathF.Abs(upperLength - lowerLength) + 1e-3f, Reach * 0.9985f);
            to /= MathF.Max(wanted, 1e-5f);
            var bend = pole - (to * Vector3.Dot(pole, to));
            bend = bend.LengthSquared() > 1e-9f ? Vector3.Normalize(bend) : Vector3.UnitZ;
            var cos = Math.Clamp(((upperLength * upperLength) + (dist * dist) - (lowerLength * lowerLength)) / (2f * upperLength * dist), -1f, 1f);
            var joint = (to * (upperLength * cos)) + (bend * (upperLength * MathF.Sqrt(1f - (cos * cos))));
            var rest = (to * dist) - joint;
            var hinge = Vector3.Cross(bend, to);
            upper = Quaternion.Normalize(Frame(joint, hinge) * upperRest);
            lower = Quaternion.Normalize(Frame(rest, hinge) * lowerRest);
            angle = MathF.Acos(Math.Clamp(Vector3.Dot(joint, rest) / (upperLength * lowerLength), -1f, 1f));
            return MathF.Abs(wanted - dist);
        }

        private static Quaternion Frame(Vector3 along, Vector3 hinge)
        {
            var x = Vector3.Normalize(along);
            var y = Vector3.Normalize(hinge - (x * Vector3.Dot(hinge, x)));
            return Basis(x, y, Vector3.Cross(x, y));
        }
    }

    /// <summary>One arm's bones and its measures at rest.</summary>
    private sealed class ArmBones
    {
        public readonly string Side;
        public readonly float Out; // +1 left, -1 right: which way is away from the body
        public readonly int Shoulder, Upper, Fore, Hand;
        public readonly Limb Limb;

        /// <summary>The hand at rest: along the fingers, little finger to index, and out of the palm.</summary>
        public readonly Vector3 Fingers, Across, Palm;

        public readonly Vector3 UpperAxis, ForeAxis, HandNormal;
        public readonly float UpperLength;

        /// <summary>Wrist to knuckles.</summary>
        public readonly float Size;

        /// <summary>From the index finger's knuckle to the little finger's.</summary>
        public readonly float Width;

        /// <summary>Half the thickness of the end of a finger.</summary>
        public readonly float FingerRadius;

        public ArmBones(SwingSkeleton sk, string side, float outwards)
        {
            Side = side;
            Out = outwards;
            Shoulder = sk["j_sako_" + side];
            Upper = sk["j_ude_a_" + side];
            Fore = sk["j_ude_b_" + side];
            Hand = sk["j_te_" + side];
            var knuckle = sk["j_naka_a_" + side];
            Vector3 a = sk.WorldPositions[Upper], b = sk.WorldPositions[Fore], c = sk.WorldPositions[Hand];
            Limb = new Limb(a, b, c, Vector3.UnitZ); // at rest the elbow folds forwards
            UpperAxis = Vector3.Normalize(b - a);
            UpperLength = (b - a).Length();
            ForeAxis = Vector3.Normalize(c - b);
            Size = sk.Positions[knuckle].Length();
            Width = Vector3.Distance(sk.WorldPositions[sk["j_hito_a_" + side]], sk.WorldPositions[sk["j_ko_a_" + side]]);
            FingerRadius = 0.0012f + (0.085f * Width); // measured on the game's bare hands
            Fingers = Vector3.Normalize(sk.WorldPositions[knuckle] - c);
            Across = Vector3.Normalize(Vector3.UnitZ - (Fingers * Vector3.Dot(Fingers, Vector3.UnitZ)));
            HandNormal = Vector3.Cross(Fingers, Across);
            Palm = HandNormal * outwards;
        }

        /// <summary>The collarbone follows the arm a little, and brings the shoulder nearer when the arm would be too short.</summary>
        public void Collar(SwingFitter fit, Vector3 wrist)
        {
            fit.Solve();
            var chest = fit.fixedRotation[fit.sk["j_sebo_c"]] * Quaternion.Conjugate(fit.sk.WorldRotations[fit.sk["j_sebo_c"]]);
            var hanging = Vector3.Transform(Vector3.Normalize(new Vector3(Out * 0.35f, -1f, 0.1f)), chest);
            var turn = Between(hanging, wrist - fit.place[Upper]);
            var angle = 2f * MathF.Acos(Math.Clamp(MathF.Abs(turn.W), 0f, 1f));
            var share = MathF.Min(0.22f, 20f * Degree / MathF.Max(angle, 1e-3f));
            var collar = Quaternion.Slerp(Quaternion.Identity, turn, share);
            fit.Set(Shoulder, collar * chest * fit.sk.WorldRotations[Shoulder]);

            for (var pass = 0; pass < 2; pass++)
            {
                fit.Solve();
                var bone = fit.place[Upper] - fit.place[Shoulder];
                var way = wrist - fit.place[Shoulder];
                var missing = Vector3.Distance(wrist, fit.place[Upper]) - (Limb.Reach * 0.96f);
                var between = MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(bone), Vector3.Normalize(way)), -1f, 1f));
                if (missing <= 0 || between < 0.05f)
                    return;
                var reach = MathF.Min(missing / (bone.Length() * MathF.Sin(between)), ShoulderReach / 2f);
                collar = Quaternion.Slerp(Quaternion.Identity, Between(bone, way), MathF.Min(1f, reach / between)) * collar;
                fit.Set(Shoulder, collar * chest * fit.sk.WorldRotations[Shoulder]);
            }
        }

        public ShoulderPose ShoulderOf(SwingFitter fit, Capsule[] trunk)
        {
            var chest = fit.sk["j_sebo_c"];
            return new ShoulderPose(fit.place[Upper], Quaternion.Normalize(fit.world[chest] * Quaternion.Conjugate(fit.sk.WorldRotations[chest])), trunk, fit.shape.Forearm * 0.85f);
        }
    }

    /// <summary>Where an arm starts, how the chest is turned away from rest, the body the arm has to stay out of, and half the arm's thickness.</summary>
    private readonly record struct ShoulderPose(Vector3 Position, Quaternion Chest, Capsule[] Trunk, float Thick)
    {
        public Vector3 Front => Vector3.Transform(Vector3.UnitZ, Chest);
    }

    /// <summary>One frame of the body, before the arms.</summary>
    private sealed record BodyPose(bool[] Fixed, Quaternion[] Turns, Vector3 Hara, ShoulderPose Left, ShoulderPose Right, Capsule[] Trunk);

    /// <summary>A hand on the club: its turn away from rest, and where the wrist is.</summary>
    private readonly record struct HandPose(Quaternion Turn, Vector3 Wrist);

    /// <summary>The golf grip: lead hand at the butt, trail hand below it, palms facing each other, thumbs down the shaft.</summary>
    private HandPose HandOn(ArmBones arm, Quaternion club, Vector3 grip, Vector3 down, Vector3 toeUp)
    {
        var fist = arm.Out > 0 ? hold.Left : hold.Right;
        var turn = FistTurn(arm, club, down, toeUp, gripAngle);
        var middle = grip - (Vector3.Transform(down, club) * (arm.Out * hold.Gap / 2f));
        return new HandPose(turn, middle - Vector3.Transform(fist.Hold, turn));
    }

    /// <summary>How strained the arm is with the elbow sticking out in this direction.</summary>
    private static float Strain(ArmBones arm, in ShoulderPose from, in HandPose hand, Vector3 pole)
    {
        var missing = arm.Limb.Bend(from.Position, hand.Wrist, pole, out var upper, out var lower, out var bend);

        // The wrist: first the forearm's roll, then what is left as bend (palm / back) and tilt (little finger / thumb).
        var wrist = Quaternion.Conjugate(lower) * hand.Turn;
        var roll = TwistAbout(wrist, arm.ForeAxis);
        var rest = Vector(wrist * Quaternion.CreateFromAxisAngle(arm.ForeAxis, -roll));
        var shoulder = Quaternion.Conjugate(from.Chest) * upper;
        var direction = Vector3.Transform(arm.UpperAxis, shoulder);

        // Within the limits, the less twisted the better: twist can sit in the forearm or in the upper arm, half each is best.
        var turned = TwistAbout(shoulder, arm.UpperAxis);
        var cost = (((roll * roll) + (turned * turned)) * Relaxed) + ForearmRoll.Cost(roll) + WristBend.Cost(Vector3.Dot(rest, arm.Across)) + WristTilt.Cost(Vector3.Dot(rest, arm.HandNormal)) +
                   ArmTwist.Cost(turned) + Elbow.Cost(bend) + (missing * missing * 4000f);

        // The upper arm neither goes through the chest nor far behind the back.
        var across = -(direction.X * arm.Out) - 0.72f;
        var behind = -direction.Z - 0.55f;
        cost += (across > 0 ? across * across * 90f : 0) + (behind > 0 ? behind * behind * 90f : 0);

        // Elbow, forearm and wrist stay out of chest, belly, head and thighs.
        var elbowAt = from.Position + (direction.LengthSquared() > 0 ? Vector3.Transform(direction, from.Chest) * arm.UpperLength : Vector3.Zero);
        foreach (var part in from.Trunk)
        {
            for (var i = -2; i < 4; i++)
            {
                var at = i < 0 ? Vector3.Lerp(elbowAt, from.Position, i * -0.27f) : Vector3.Lerp(elbowAt, hand.Wrist, i / 3f);
                var deep = part.Radius + from.Thick - part.Distance(at);
                if (deep > 0)
                    cost += deep * deep * (i == -2 ? 200000f : i <= 0 ? 400000f : 6000f);
            }
        }

        // With room to choose, elbows hang, a little outwards.
        var hang = Vector3.Transform(Vector3.Normalize(new Vector3(arm.Out * 0.35f, -1f, -0.25f)), from.Chest);
        var to = Vector3.Normalize(hand.Wrist - from.Position);
        hang -= to * Vector3.Dot(hang, to);
        if (hang.LengthSquared() > 0.01f)
            cost += 0.35f * hang.Length() * (1f - Vector3.Dot(Vector3.Normalize(hang), pole));
        return cost;
    }

    /// <summary>Some direction square to the line from shoulder to wrist, to count elbow angles from.</summary>
    private static Vector3 Square(Vector3 axis)
    {
        var any = MathF.Abs(axis.Z) < 0.7f ? -Vector3.UnitZ : Vector3.UnitY;
        return Vector3.Normalize(any - (axis * Vector3.Dot(any, axis)));
    }

    /// <summary>Rolls and lags the club, frame by frame, so that both arms stay within their joints' limits.</summary>
    private Quaternion[] ComfortableClub(SwingClip clip, Quaternion[] clubs, Vector3[] grips, BodyPose[] bodies, Vector3 down, Vector3 toeUp)
    {
        const int states = RollSteps * LagSteps;
        const int middle = LagSteps / 2;
        const float rollStep = MathF.Tau / RollSteps;
        var plane = Vector3.Normalize(Vector3.Cross(Vector3.UnitX, down)); // the swing plane's normal, at address
        var frames = clubs.Length;

        Quaternion Turned(int f, float roll, float lag) => Quaternion.Normalize(
            clubs[f] * Quaternion.CreateFromAxisAngle(plane, lag) * Quaternion.CreateFromAxisAngle(down, roll));

        // The softer the shot, the quieter the wrists.
        var quiet = 0.3f * Math.Clamp((0.65f - clip.Power) / 0.4f, 0f, 1f);
        var costs = new float[frames][];
        Parallel.For(0, frames, f =>
        {
            var c = new float[states];
            var impact = NearImpact(f - clip.Impact);
            var address = MathF.Exp(-f * f / 40f);
            for (var lag = 0; lag < LagSteps; lag++)
            {
                var away = MathF.Abs(lag - middle);
                if (clip.Putt && away > 0) // (its roll: below)
                {
                    // A putt is a pendulum: the wrists stay still, and the club doesn't turn about its shaft.
                    Array.Fill(c, 1e6f, lag * RollSteps, RollSteps);
                    continue;
                }

                for (var roll = 0; roll < RollSteps; roll++)
                {
                    if ((roll > MaxRoll && roll < RollSteps - MaxRoll) || (clip.Putt && roll != 0))
                    {
                        c[(lag * RollSteps) + roll] = 1e6f;
                        continue;
                    }

                    var rolled = (roll <= RollSteps / 2 ? roll : roll - RollSteps) * 15f;
                    var club = Turned(f, roll * rollStep, (lag - middle) * LagStep);
                    c[(lag * RollSteps) + roll] =
                        Best(left, bodies[f].Left, HandOn(left, club, grips[f], down, toeUp)) +
                        Best(right, bodies[f].Right, HandOn(right, club, grips[f], down, toeUp)) +
                        (away * away * (0.02f + quiet + (4f * impact) + (4f * address))) +
                        (rolled * rolled * ((0.006f * impact) + (0.006f * address) + 0.00002f + (quiet * 0.0006f)));
                }
            }

            costs[f] = c;
        });

        var steps = new (int, float)[states][];
        for (var s = 0; s < states; s++)
        {
            int lag = s / RollSteps, roll = s % RollSteps;
            var list = new List<(int, float)>();
            for (var dl = Math.Max(-2, -lag); dl <= Math.Min(2, LagSteps - 1 - lag); dl++)
            {
                for (var dr = -3; dr <= 3; dr++)
                    list.Add((((lag + dl) * RollSteps) + ((roll + dr + RollSteps) % RollSteps), (dl * dl * 0.25f) + (dr * dr * 0.12f)));
            }

            steps[s] = list.ToArray();
        }

        var path = SmoothestPath(costs, steps);

        var rolls = new float[frames];
        var lags = new float[frames];
        for (var f = 0; f < frames; f++)
        {
            rolls[f] = (path[f] % RollSteps) * rollStep;
            lags[f] = ((path[f] / RollSteps) - middle) * LagStep;
        }

        Unwrap(rolls);
        rolls = Blur(rolls);
        lags = Blur(lags);
        var held = lags[clip.Impact];
        var result = new Quaternion[frames];
        for (var f = 0; f < frames; f++)
            result[f] = Turned(f, rolls[f], lags[f] - (held * NearImpact(f - clip.Impact))); // exactly on the ball
        return result;
    }

    private static float Best(ArmBones arm, in ShoulderPose from, in HandPose hand)
    {
        const int coarse = 14;
        var axis = Vector3.Normalize(hand.Wrist - from.Position);
        var zero = Square(axis);
        var best = float.MaxValue;
        for (var i = 0; i < coarse; i++)
            best = MathF.Min(best, Strain(arm, from, hand, Vector3.Transform(zero, Quaternion.CreateFromAxisAngle(axis, i * MathF.Tau / coarse))));
        return best;
    }

    /// <summary>Where the elbow points in each frame: the least strained way that doesn't jump.</summary>
    /// <param name="calm">How much the elbow holds still.</param>
    private Vector3[] ElbowPath(ArmBones arm, Quaternion[] clubs, Vector3[] grips, BodyPose[] bodies, Vector3 down, Vector3 toeUp, Func<int, ShoulderPose> shoulder, float calm)
    {
        const float step = MathF.Tau / ElbowSteps;
        var costs = new float[clubs.Length][];
        var axes = new Vector3[clubs.Length];
        var zeros = new Vector3[clubs.Length];
        for (var f = 0; f < clubs.Length; f++)
        {
            var from = shoulder(f);
            var hand = HandOn(arm, clubs[f], grips[f], down, toeUp);
            axes[f] = Vector3.Normalize(hand.Wrist - from.Position);

            // Angles count from a direction that travels with the arm. A fixed one would lie in line with it at some
            // point of the swing, and the elbow would spin there.
            zeros[f] = f == 0 ? Square(axes[0]) : Vector3.Transform(zeros[f - 1], Between(axes[f - 1], axes[f]));
            costs[f] = new float[ElbowSteps];
            for (var i = 0; i < ElbowSteps; i++)
                costs[f][i] = Strain(arm, from, hand, Vector3.Transform(zeros[f], Quaternion.CreateFromAxisAngle(axes[f], i * step)));
        }

        var steps = new (int, float)[ElbowSteps][];
        for (var s = 0; s < ElbowSteps; s++)
        {
            steps[s] = new (int, float)[(2 * ElbowSpeed) + 1];
            for (var d = -ElbowSpeed; d <= ElbowSpeed; d++)
                steps[s][d + ElbowSpeed] = ((s + d + ElbowSteps) % ElbowSteps, d * d * calm);
        }

        var path = SmoothestPath(costs, steps);
        var angles = Array.ConvertAll(path, i => i * step);
        Unwrap(angles);
        angles = Blur(angles);
        var poles = new Vector3[clubs.Length];
        for (var f = 0; f < poles.Length; f++)
            poles[f] = Vector3.Transform(zeros[f], Quaternion.CreateFromAxisAngle(axes[f], angles[f]));
        return poles;
    }

    /// <summary>
    /// The cheapest way through all frames (dynamic programming): each state's own cost plus the cost of getting there.
    /// <paramref name="steps"/>: for every state, the states it can come from and what that step costs.
    /// </summary>
    private static int[] SmoothestPath(float[][] costs, (int From, float Cost)[][] steps)
    {
        var total = (float[])costs[0].Clone();
        var came = new int[costs.Length][];
        for (var f = 1; f < costs.Length; f++)
        {
            var next = new float[steps.Length];
            came[f] = new int[steps.Length];
            for (var s = 0; s < steps.Length; s++)
            {
                var best = float.MaxValue;
                foreach (var (from, cost) in steps[s])
                {
                    if (total[from] + cost < best)
                    {
                        best = total[from] + cost;
                        came[f][s] = from;
                    }
                }

                next[s] = best + costs[f][s];
            }

            total = next;
        }

        var path = new int[costs.Length];
        for (var s = 1; s < total.Length; s++)
        {
            if (total[s] < total[path[^1]])
                path[^1] = s;
        }

        for (var f = costs.Length - 1; f > 0; f--)
            path[f - 1] = came[f][path[f]];
        return path;
    }

    private static void Unwrap(float[] angles)
    {
        for (var i = 1; i < angles.Length; i++)
            angles[i] = angles[i - 1] + MathF.IEEERemainder(angles[i] - angles[i - 1], MathF.Tau);
    }

    /// <summary>Rounds off the steps between the tried angles.</summary>
    private static float[] Blur(float[] v)
    {
        ReadOnlySpan<float> weights = new[] { 0.11f, 0.22f, 0.34f, 0.22f, 0.11f };
        var result = new float[v.Length];
        for (var i = 0; i < v.Length; i++)
        {
            for (var k = 0; k < weights.Length; k++)
                result[i] += weights[k] * v[Math.Clamp(i + k - 2, 0, v.Length - 1)];
        }

        return result;
    }

    // ------------------------------------------------------------------ keeping clear of the body

    /// <summary>From the middle of the grip to the outside of the hands, compared to a hand's width.</summary>
    private const float HandRoom = 1.15f;

    private const float HeadRoom = 2.4f;

    /// <summary>A rounded stick: a body part to stay out of.</summary>
    private readonly record struct Capsule(Vector3 From, Vector3 To, float Radius, bool Head = false)
    {
        public Vector3 Nearest(Vector3 p)
        {
            var along = To - From;
            var t = Math.Clamp(Vector3.Dot(p - From, along) / MathF.Max(along.LengthSquared(), 1e-6f), 0f, 1f);
            return From + (along * t);
        }

        public float Distance(Vector3 p) => Vector3.Distance(p, Nearest(p));
    }

    /// <summary>The body of the solved pose, with a little room for clothes: trunk from hips to neck, head, thighs.</summary>
    private Capsule[] Trunk()
    {
        var clothes = 0.02f * MathF.Min(1f, handScale);
        var parts = new Capsule[shape.Levels.Length + 3];
        for (var i = 0; i < shape.Levels.Length; i++)
        {
            var level = shape.Levels[i];
            var bone = sk[SwingBody.Spine[level.Bone]];
            var turn = world[bone] * Quaternion.Conjugate(sk.WorldRotations[bone]);
            var middle = place[bone] + Vector3.Transform(level.Middle, turn);
            var side = Vector3.Transform(new Vector3(level.Side, 0, 0), turn);
            parts[i] = new Capsule(middle - side, middle + side, level.Radius + clothes);
        }

        var head = sk["j_kao"];
        var at = place[head] + Vector3.Transform(shape.Head, world[head] * Quaternion.Conjugate(sk.WorldRotations[head]));
        Vector3 Thigh(int hip, string knee) => Vector3.Lerp(place[hip], place[sk[knee]], 0.25f);
        parts[^3] = new Capsule(at, at, shape.HeadRadius, Head: true);
        parts[^2] = new Capsule(Thigh(legL, "j_asi_b_l"), place[sk["j_asi_b_l"]], (shape.Thigh * 0.9f) + clothes);
        parts[^1] = new Capsule(Thigh(legR, "j_asi_b_r"), place[sk["j_asi_b_r"]], (shape.Thigh * 0.9f) + clothes);
        return parts;
    }

    /// <summary>Lifts the club where its head would dip into the ground.</summary>
    private static void AboveGround(Quaternion[] clubs, Vector3[] grips, Vector3 down, float length)
    {
        for (var f = 0; f < clubs.Length; f++)
        {
            var shaft = Vector3.Transform(down, clubs[f]);
            if (grips[f].Y + (shaft.Y * length) >= 0)
                continue;
            var steep = Math.Clamp(-grips[f].Y / length, -1f, 1f);
            var flat = new Vector3(shaft.X, 0, shaft.Z);
            if (flat.LengthSquared() < 1e-6f)
                continue;
            var lifted = (Vector3.Normalize(flat) * MathF.Sqrt(1f - (steep * steep))) + new Vector3(0, steep, 0);
            clubs[f] = Quaternion.Normalize(Between(shaft, lifted) * clubs[f]);
        }
    }

    /// <summary>
    /// Keeps low hands in front of the chest. Further to the side, the other side's arm would have to go through it. Hands
    /// above the shoulders are free: there the arm lies across the chest, not in it.
    /// </summary>
    private void KeepInFront(Vector3[] grips, BodyPose[] bodies)
    {
        var need = new Vector3[grips.Length];
        for (var f = 0; f < grips.Length; f++)
        {
            Vector3 l = bodies[f].Left.Position, r = bodies[f].Right.Position;
            var side = Vector3.Normalize(l - r);
            var from = grips[f] - ((l + r) / 2f);
            var low = Math.Clamp((-from.Y / left.Limb.Reach / 0.5f) - 0.1f, 0f, 1f);
            low = low * low * (3f - (2f * low));
            var off = Vector3.Dot(from, side);
            var most = 0.5f * left.Limb.Reach;
            var over = off - Math.Clamp(off, -most, 0.2f * left.Limb.Reach); // the lead arm may lead
            var level = Vector3.Normalize(side with { Y = 0 });
            need[f] = level * (-over * low);
        }

        Push(grips, need);
    }

    /// <summary>Moves the grip out of the body where hands or straight arms would touch it, smoothly over the neighbouring frames.</summary>
    private void KeepClear(Vector3[] grips, BodyPose[] bodies, Quaternion[] clubs, Vector3 down, Vector3 toeUp)
    {
        var need = new Vector3[grips.Length];
        for (var pass = 0; pass < 2; pass++)
        {
            Array.Clear(need);
            for (var f = 0; f < grips.Length; f++)
            {
                foreach (var part in bodies[f].Trunk)
                {
                    var away = grips[f] - part.Nearest(grips[f]);
                    var room = part.Head ? HeadRoom : HandRoom; // near the face the forearms need it too
                    var deep = part.Radius + (room * left.Width) - away.Length();
                    if (deep > 0 && away.LengthSquared() > 1e-8f)
                        need[f] += Vector3.Normalize(away) * deep;
                }

                var worst = 0f;
                var push = Vector3.Zero;
                Along(left, bodies[f].Left);
                Along(right, bodies[f].Right);
                need[f] += push * 0.5f;

                // The straight line from shoulder to wrist: if that is clear, there is room for the arm.
                void Along(ArmBones arm, in ShoulderPose shoulder)
                {
                    var line = HandOn(arm, clubs[f], grips[f], down, toeUp).Wrist - shoulder.Position;
                    var aside = Vector3.Normalize(shoulder.Front - (line * (Vector3.Dot(shoulder.Front, line) / line.LengthSquared())));
                    foreach (var part in shoulder.Trunk)
                    {
                        if (part.Head)
                            continue;
                        for (var t = 0.35f; t < 0.95f; t += 0.15f)
                        {
                            var at = shoulder.Position + (line * t);
                            var deep = part.Radius + shoulder.Thick - part.Distance(at);
                            if (deep > worst)
                                (worst, push) = (deep, aside * MathF.Min(deep / t, 0.2f * arm.Limb.Reach));
                        }
                    }
                }

                // With the hands up behind the head, the arms pass beside the face: they need room as well.
                var face = Array.Find(bodies[f].Trunk, p => p.Head);
                ArmRoom(bodies[f].Left.Position);
                ArmRoom(bodies[f].Right.Position);

                void ArmRoom(Vector3 shoulder)
                {
                    var line = grips[f] - shoulder;
                    var centre = (face.From + face.To) / 2f;
                    var t = Math.Clamp(Vector3.Dot(centre - shoulder, line) / line.LengthSquared(), 0.35f, 1f);
                    var away = shoulder + (line * t) - centre;
                    var deep = face.Radius + shape.Forearm - away.Length();
                    if (deep > 0 && away.LengthSquared() > 1e-8f)
                        need[f] += Vector3.Normalize(away) * (deep / t * 0.7f);
                }
            }

            Push(grips, need);
        }
    }

    /// <summary>Moves the grip nearer to a shoulder whose hand wouldn't reach the club.</summary>
    private void KeepInReach(Vector3[] grips, BodyPose[] bodies, Quaternion[] clubs, Vector3 down, Vector3 toeUp)
    {
        var need = new Vector3[grips.Length];
        for (var pass = 0; pass < 3; pass++)
        {
            for (var f = 0; f < grips.Length; f++)
                need[f] = Short(left, bodies[f].Left.Position, f) + Short(right, bodies[f].Right.Position, f);
            Push(grips, need);
        }

        Vector3 Short(ArmBones arm, Vector3 shoulder, int f)
        {
            var to = HandOn(arm, clubs[f], grips[f], down, toeUp).Wrist - shoulder;
            var distance = to.Length();
            var over = distance - (arm.Limb.Reach * 0.985f);
            return over > 0 ? to * (-over / distance) : Vector3.Zero;
        }
    }

    /// <summary>Evens out over time how far the grip was moved from where the recorded golfer had it, so that no push shows as a jerk.</summary>
    private static void Calm(Vector3[] grips, Vector3[] recorded)
    {
        var moved = new Vector3[grips.Length];
        for (var f = 0; f < moved.Length; f++)
            moved[f] = grips[f] - recorded[f];
        for (var f = 0; f < moved.Length; f++)
        {
            var sum = Vector3.Zero;
            var weights = 0f;
            for (var d = -8; d <= 8; d++)
            {
                var weight = MathF.Exp(-d * d / (2f * 2f * 2f));
                sum += moved[Math.Clamp(f + d, 0, moved.Length - 1)] * weight;
                weights += weight;
            }

            grips[f] = recorded[f] + (sum / weights);
        }
    }

    /// <summary>Moves each grip as far as it needs, and its neighbours in time along with it.</summary>
    private static void Push(Vector3[] grips, Vector3[] need)
    {
        const int spread = 6;
        for (var f = 0; f < grips.Length; f++)
        {
            var push = Vector3.Zero;
            for (var d = -spread; d <= spread; d++)
            {
                if (f + d < 0 || f + d >= grips.Length)
                    continue;
                var share = 0.5f + (0.5f * MathF.Cos(MathF.PI * d / (spread + 1)));
                var other = need[f + d] * share;
                if (other.LengthSquared() > push.LengthSquared())
                    push = other;
            }

            grips[f] += push;
        }
    }

    // ------------------------------------------------------------------ posing

    private void PoseArm(ArmBones arm, in ShoulderPose from, in HandPose hand, Vector3 elbow)
    {
        arm.Limb.Bend(from.Position, hand.Wrist, elbow, out var upper, out var lower, out _);
        Set(arm.Upper, upper * sk.WorldRotations[arm.Upper]);
        Set(arm.Fore, lower * sk.WorldRotations[arm.Fore]);
        Set(arm.Hand, hand.Turn * sk.WorldRotations[arm.Hand]);

        // Helper bones spread the twist over the skin: half of the forearm's roll at the wrist, half of the arm's at the shoulder.
        Follow("n_hhiji_" + arm.Side, arm.Fore);
        if (sk.Has("n_hte_" + arm.Side))
        {
            var i = sk["n_hte_" + arm.Side];
            var roll = TwistAbout(Quaternion.Conjugate(lower) * hand.Turn, arm.ForeAxis);
            Set(i, lower * Quaternion.CreateFromAxisAngle(arm.ForeAxis, roll * 0.5f) * sk.WorldRotations[i]);
        }

        if (sk.Has("n_hkata_" + arm.Side))
        {
            var i = sk["n_hkata_" + arm.Side];
            var turned = Quaternion.Conjugate(from.Chest) * upper;
            var twist = TwistAbout(turned, arm.UpperAxis);

            // With the arm pointing the opposite way from rest there is no telling which way it is twisted: no share then.
            var about = Vector3.Dot(new Vector3(turned.X, turned.Y, turned.Z), arm.UpperAxis);
            twist *= Math.Clamp((MathF.Sqrt((about * about) + (turned.W * turned.W)) - 0.15f) / 0.35f, 0f, 1f);
            Set(i, upper * Quaternion.CreateFromAxisAngle(arm.UpperAxis, -twist * 0.5f) * sk.WorldRotations[i]);
        }

        foreach (var (bone, turn) in (arm.Out > 0 ? hold.Left : hold.Right).Bones)
            Set(bone, hand.Turn * turn * sk.WorldRotations[bone]);
    }

    private void Follow(string bone, int parent)
    {
        if (sk.Has(bone))
            Set(sk[bone], fixedRotation[parent] * sk.Rotations[sk[bone]]);
    }

    /// <summary>The part of a rotation that turns about an axis (radians, -π..π).</summary>
    private static float TwistAbout(Quaternion q, Vector3 axis) =>
        MathF.IEEERemainder(2f * MathF.Atan2(Vector3.Dot(new Vector3(q.X, q.Y, q.Z), axis), q.W), MathF.Tau);

    /// <summary>A rotation as axis times angle.</summary>
    private static Vector3 Vector(Quaternion q)
    {
        if (q.W < 0)
            q = -q;
        var v = new Vector3(q.X, q.Y, q.Z);
        var sin = v.Length();
        return sin < 1e-6f ? Vector3.Zero : v * (2f * MathF.Atan2(sin, q.W) / sin);
    }
}

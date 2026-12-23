using System;
using System.Collections.Generic;
using System.Numerics;

namespace XIVGolf.Swings;

/// <summary>
/// The hands on the club. Hands differ a lot between races, also compared to the arms, so nothing here is a fixed angle:
/// the fingers close until they touch the grip, the thumb lies round it, and the hands are as far apart as they need to be
/// not to run into each other. Worked out once per skeleton and kind of grip.
/// </summary>
internal sealed partial class SwingFitter
{
    private static readonly string[] Fingers = { "hito", "naka", "kusu", "ko" }; // index to little finger
    private const string Thumb = "oya";

    /// <summary>A stretch of hand: bone to bone, with half its thickness.</summary>
    private readonly record struct Flesh(Vector3 From, Vector3 To, float Radius);

    /// <summary>One hand closed round a club, in the hand's own space at rest, seen from the wrist.</summary>
    private sealed class Fist
    {
        /// <summary>From the wrist to the point where the club's middle line crosses the palm.</summary>
        public Vector3 Hold;

        /// <summary>The way down the club.</summary>
        public Vector3 Shaft;

        /// <summary>Turns away from rest, by finger and joint.</summary>
        public readonly List<(int Bone, Quaternion Turn)> Bones = new();

        public readonly List<Flesh> Flesh = new();

        /// <summary>Where the thumb's two pieces start in <see cref="Flesh"/>.</summary>
        public int Thumb = -1;
    }

    /// <summary>Both fists and the distance between their middles.</summary>
    private sealed record Hold(Fist Left, Fist Right, float Gap, float Reach);

    private const float GapExtra = 0f;

    private readonly Dictionary<float, Hold> holds = new();
    private Hold hold = null!;

    /// <summary>Half the thickness of the club's grip.</summary>
    private float GripRadius => 0.0115f * (0.45f + (0.55f * handScale));

    /// <summary>The grip for this angle between club and fingers.</summary>
    private Hold HoldFor(float angle)
    {
        if (holds.TryGetValue(angle, out var known))
            return known;
        Fist one = Close(left, angle), other = Close(right, angle);

        // Slide the hands apart until they only just touch.
        var turnL = FistTurn(left, Quaternion.Identity, -Vector3.UnitY, Vector3.UnitZ, angle);
        var turnR = FistTurn(right, Quaternion.Identity, -Vector3.UnitY, Vector3.UnitZ, angle);
        List<Flesh> Placed(Fist fist, Quaternion turn)
        {
            var list = new List<Flesh>();
            foreach (var f in fist.Flesh)
                list.Add(new Flesh(Vector3.Transform(f.From - fist.Hold, turn), Vector3.Transform(f.To - fist.Hold, turn), f.Radius));
            return list;
        }

        // The upper hand's thumb lies on the club, in the hollow of the lower hand: it doesn't keep them apart.
        List<Flesh> upper = Placed(one, turnL), lower = Placed(other, turnR);
        if (one.Thumb >= 0)
            upper.RemoveRange(one.Thumb, 2);
        var gap = left.Width * 0.6f;
        for (; gap < left.Width * 4f; gap += 0.002f * handScale)
        {
            if (Overlap(upper, lower, new Vector3(0, gap, 0)) < left.FingerRadius * 0.4f)
                break;
        }

        gap += left.Width * GapExtra; // flesh is a little fuller than these sticks

        // How far the outer hand's flesh reaches along the club.
        var reach = 0f;
        foreach (var f in upper)
            reach = MathF.Max(reach, MathF.Max(MathF.Abs(f.From.X) + MathF.Abs(f.From.Z) < left.Width ? f.From.Y : 0, MathF.Abs(f.To.X) + MathF.Abs(f.To.Z) < left.Width ? f.To.Y : 0) + (f.Radius * 0.5f));
        return holds[angle] = new Hold(one, other, gap, (gap / 2f) + reach);
    }

    /// <summary>How deep the two hands are in each other when the first is moved by <paramref name="away"/>.</summary>
    private static float Overlap(List<Flesh> a, List<Flesh> b, Vector3 away)
    {
        var deepest = 0f;
        foreach (var x in a)
        {
            foreach (var y in b)
                deepest = MathF.Max(deepest, x.Radius + y.Radius - Between(x.From + away, x.To + away, y.From, y.To));
        }

        return deepest;
    }

    /// <summary>The hand's turn away from rest: the club lies diagonally across the palm, the palms face each other.</summary>
    private static Quaternion FistTurn(ArmBones arm, Quaternion club, Vector3 down, Vector3 toeUp, float angle)
    {
        var shaft = Vector3.Transform(down, club);
        var toe = Vector3.Transform(toeUp, club);
        var target = Vector3.Cross(shaft, toe) * -1f;
        if (Vector3.Dot(target, Vector3.Transform(Vector3.UnitX, club)) < 0)
            target = -target;
        var normal = target * -1f; // the palm's side, for both hands: palm * Out
        var fingers = Vector3.Normalize((shaft * MathF.Cos(angle)) - (toe * MathF.Sin(angle)));
        return Quaternion.Normalize(Basis(fingers, Vector3.Cross(normal, fingers), normal) *
            Quaternion.Conjugate(Basis(arm.Fingers, arm.Across, arm.HandNormal)));
    }

    private Fist Close(ArmBones arm, float angle)
    {
        var fist = new Fist();
        var turn = FistTurn(arm, Quaternion.Identity, -Vector3.UnitY, Vector3.UnitZ, angle);
        fist.Shaft = Vector3.Transform(-Vector3.UnitY, Quaternion.Conjugate(turn));

        // The club lies against the palm, close to where the fingers begin.
        var palm = arm.Width * 0.17f;
        fist.Hold = (arm.Fingers * (arm.Size * 0.84f)) + (arm.Palm * (palm + GripRadius));
        var wrist = sk.WorldPositions[arm.Hand];
        var curl = Vector3.Cross(arm.Fingers, arm.Palm);

        foreach (var name in Fingers)
        {
            if (!Joints(name, arm, wrist, out var a, out var b, out var first, out var second, out var second0))
                continue;
            fist.Flesh.Add(new Flesh(arm.Fingers * (arm.Size * 0.12f), first, palm));

            // Both joints close as far as the club lets them.
            float radius = arm.FingerRadius, best = float.MaxValue, bendA = 0, bendB = 0;
            for (var i = 0; i <= 50; i++)
            {
                var one = Quaternion.CreateFromAxisAngle(curl, i * 2f * Degree);
                var middle = first + Vector3.Transform(second - first, one);
                var firstCost = Touch(first, middle, fist, GripRadius + (radius * 1.45f), 0.15f, 0.35f);
                if (firstCost >= best)
                    continue;
                for (var j = 0; j <= 55; j++)
                {
                    var two = Quaternion.CreateFromAxisAngle(curl, (i + j) * 2f * Degree);
                    var tip = middle + Vector3.Transform(second0, two);
                    var cost = firstCost + Touch(middle, tip, fist, GripRadius + radius, 1f) + (MathF.Abs(i - j) * 2e-8f);
                    if (cost < best)
                        (best, bendA, bendB) = (cost, i * 2f * Degree, j * 2f * Degree);
                }
            }

            var turnA = Quaternion.CreateFromAxisAngle(curl, bendA);
            var turnB = Quaternion.CreateFromAxisAngle(curl, bendA + bendB);
            fist.Bones.Add((a, turnA));
            fist.Bones.Add((b, turnB));
            var knuckle = first + Vector3.Transform(second - first, turnA);
            fist.Flesh.Add(new Flesh(first, knuckle, radius * 1.45f));
            fist.Flesh.Add(new Flesh(knuckle, knuckle + Vector3.Transform(second0, turnB), radius));
        }

        CloseThumb(arm, fist, wrist);

        // The heel of the hand and the wrist.
        fist.Flesh.Add(new Flesh(-arm.Fingers * (arm.Size * 0.35f), arm.Fingers * (arm.Size * 0.35f), palm * 1.55f));
        return fist;
    }

    /// <summary>The thumb goes round the other side of the club and rests beside the index finger, pointing a little down the shaft.</summary>
    private void CloseThumb(ArmBones arm, Fist fist, Vector3 wrist)
    {
        if (!Joints(Thumb, arm, wrist, out var a, out var b, out var first, out var second, out var second0))
            return;
        var out1 = second - first;
        second0 = Vector3.Normalize(second0) * (out1.Length() * 0.45f); // the end of a thumb is short
        var radius = arm.FingerRadius * 1.3f;
        var axis = Vector3.Normalize(out1);
        var side = Square(axis);
        var other = Vector3.Cross(axis, side);
        var fingers = fist.Flesh.ToArray();

        var best = float.MaxValue;
        Quaternion turnA = Quaternion.Identity, turnB = Quaternion.Identity;
        for (var way = 0; way < 24; way++)
        {
            var (sin, cos) = MathF.SinCos(way * MathF.Tau / 24f);
            var hinge = (side * cos) + (other * sin);
            for (var bend = way == 0 ? 0 : 6; bend <= 66; bend += 6)
            {
                var one = Quaternion.CreateFromAxisAngle(hinge, bend * Degree);
                var middle = first + Vector3.Transform(out1, one);
                var cost1 = Clear(first, middle, radius, 0.45f) + (bend * bend * 2e-9f);
                if (cost1 >= best)
                    continue;
                for (var way2 = 0; way2 < 16; way2++)
                {
                    var (sin2, cos2) = MathF.SinCos(way2 * MathF.Tau / 16f);
                    var hinge2 = Vector3.Transform((side * cos2) + (other * sin2), one);
                    for (var bend2 = way2 == 0 ? 0 : 10; bend2 <= 60; bend2 += 10)
                    {
                        var two = Quaternion.CreateFromAxisAngle(hinge2, bend2 * Degree) * one;
                        var tip = middle + Vector3.Transform(second0, two);

                        // Seen from the club's middle line, the end of the thumb belongs opposite the palm.
                        var off = tip - fist.Hold;
                        var along = Vector3.Dot(off, fist.Shaft);
                        off -= fist.Shaft * along;
                        var round = Vector3.Dot(Vector3.Normalize(off), arm.Palm);
                        var cost = cost1 + Clear(middle, tip, radius, 0f) + (0.6f * Touch(middle, tip, fist, GripRadius + radius, 1f)) +
                                   (bend2 * bend2 * 2e-9f) + ((1f - round) * 2.5e-5f * arm.Width / 0.069f);
                        if (cost < best)
                            (best, turnA, turnB) = (cost, one, two);
                    }
                }
            }
        }

        fist.Bones.Add((a, turnA));
        fist.Bones.Add((b, turnB));
        var joint = first + Vector3.Transform(out1, turnA);
        fist.Thumb = fist.Flesh.Count;
        fist.Flesh.Add(new Flesh(first, joint, radius * 1.3f));
        fist.Flesh.Add(new Flesh(joint, joint + Vector3.Transform(second0, turnB), radius));

        // Neither in the club nor in the own fingers. The start of the thumb belongs to the palm.
        float Clear(Vector3 from, Vector3 to, float r, float skip)
        {
            from = Vector3.Lerp(from, to, skip);
            var deep = MathF.Max(0f, GripRadius + r - Between(from, to, fist.Hold - (fist.Shaft * 0.5f), fist.Hold + (fist.Shaft * 0.5f)));
            var cost = deep * deep * 12f;
            foreach (var f in fingers)
            {
                deep = MathF.Max(0f, f.Radius + r - Between(from, to, f.From, f.To));
                cost += deep * deep * 6f;
            }

            return cost;
        }
    }

    /// <summary>A finger's two joints at rest, seen from the wrist, and the way from the second to the tip.</summary>
    private bool Joints(string name, ArmBones arm, Vector3 wrist, out int a, out int b, out Vector3 first, out Vector3 second, out Vector3 rest)
    {
        a = b = 0;
        first = second = rest = Vector3.Zero;
        string boneA = $"j_{name}_a_{arm.Side}", boneB = $"j_{name}_b_{arm.Side}";
        if (!sk.Has(boneA) || !sk.Has(boneB))
            return false;
        (a, b) = (sk[boneA], sk[boneB]);
        first = sk.WorldPositions[a] - wrist;
        second = sk.WorldPositions[b] - wrist;
        rest = Vector3.Transform(sk.Positions[b], sk.WorldRotations[b]); // the end goes on like the part before
        return true;
    }

    /// <summary>How far a piece of finger is from just touching the club; being inside it counts much more.</summary>
    private static float Touch(Vector3 from, Vector3 to, Fist fist, float wanted, float pull, float start = 0f)
    {
        var cost = 0f;
        for (var i = 0; i <= 4; i++)
        {
            var off = Vector3.Lerp(from, to, start + ((1f - start) * i / 4f)) - fist.Hold;
            off -= fist.Shaft * Vector3.Dot(off, fist.Shaft);
            var d = off.Length() - wanted;
            cost += d * d * (d < 0 ? 12f : pull);
        }

        return cost;
    }

    /// <summary>Distance between two straight pieces.</summary>
    private static float Between(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
    {
        Vector3 u = b - a, v = d - c, w = a - c;
        float uu = u.LengthSquared(), uv = Vector3.Dot(u, v), vv = v.LengthSquared(), uw = Vector3.Dot(u, w), vw = Vector3.Dot(v, w);
        var bottom = (uu * vv) - (uv * uv);
        var s = bottom > 1e-12f ? Math.Clamp(((uv * vw) - (vv * uw)) / bottom, 0f, 1f) : 0f;
        var t = vv > 1e-12f ? Math.Clamp(((uv * s) + vw) / vv, 0f, 1f) : 0f;
        s = uu > 1e-12f ? Math.Clamp(((uv * t) - uw) / uu, 0f, 1f) : 0f;
        return Vector3.Distance(a + (u * s), c + (v * t));
    }
}

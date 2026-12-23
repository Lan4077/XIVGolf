using System;
using System.Collections.Generic;
using System.Numerics;

namespace XIVGolf.Swings;

/// <summary>What kind of tail a character has.</summary>
internal enum TailKind
{
    /// <summary>Miqo'te, Hrothgar: light and bendy, the tip turned up and never quite still.</summary>
    Cat,

    /// <summary>Au Ra: heavy and stiff, it follows later and stops sooner.</summary>
    Scaled,
}

/// <summary>
/// Tail and ears. The recorded golfer has neither, so they are added to the finished swing; the rest of the body doesn't
/// change. A tail hangs from the pelvis and is simulated: the hips drag it along, it lags, overshoots and settles, and the
/// golfer uses it as a counterweight to arms and club. Ears follow what a cat's would do: pricked at the ball, flat
/// at the hit, then up again after the ball.
/// </summary>
internal sealed partial class SwingFitter
{
    private static readonly string[] TailBones = { "n_sippo_a", "n_sippo_b", "n_sippo_c", "n_sippo_d", "n_sippo_e" };

    /// <summary>How a tail is carried and how it moves.</summary>
    /// <param name="Carried">Each part's angle above the horizontal at ease (degrees), from the hips to the tip.</param>
    /// <param name="Quick">How fast base and tip swing back to where they belong (radians per second).</param>
    /// <param name="Damping">1 = stops without swinging past.</param>
    /// <param name="MaxBend">Between two parts (degrees).</param>
    /// <param name="Twitch">How far the idle tip wanders (degrees).</param>
    private sealed record TailStyle(float[] Carried, (float Base, float Tip) Quick, float Damping, float MaxBend, float Balance, float Lift, float Twitch, float Radius);

    private static readonly TailStyle CatTail = new(new[] { -46f, -60f, -38f, 4f, 30f }, (15f, 8.5f), 0.5f, 58f, 26f, 24f, 15f, 0.03f);
    private static readonly TailStyle ScaledTail = new(new[] { -44f, -56f, -52f, -40f, -26f }, (13f, 7.5f), 0.62f, 28f, 18f, 14f, 4f, 0.05f);

    /// <summary>What the tail has to follow in one frame.</summary>
    /// <param name="Pelvis">The pelvis' turn away from rest.</param>
    /// <param name="Arms">Where the hands are, seen from the hips: -1 far back, +1 far towards the target.</param>
    private readonly record struct TailFrame(Quaternion Pelvis, Vector3 Root, float Arms, Vector3 KneeL, Vector3 KneeR, Vector3 AnkleL, Vector3 AnkleR, Vector3 HipL, Vector3 HipR);

    private TailFrame TailAt(Vector3 grip) => new(
        Quaternion.Normalize(world[kosi] * Quaternion.Conjugate(sk.WorldRotations[kosi])), sk.Has(TailBones[0]) ? place[sk[TailBones[0]]] : place[kosi],
        Math.Clamp((grip.X - place[kosi].X) / (armLength * 1.2f), -1f, 1f),
        place[sk["j_asi_b_l"]], place[sk["j_asi_b_r"]], place[sk["j_asi_d_l"]], place[sk["j_asi_d_r"]], place[legL], place[legR]);

    /// <summary>0..1: how much of an effort the shot is. The longest putt is still a gentle one.</summary>
    private static float Effort(SwingClip clip) => clip.Putt ? clip.Power * 0.2f : clip.Power;

    private void Tail(SwingClip clip, TailFrame[] frames, Quaternion[][] rotations)
    {
        var bones = new List<int>();
        foreach (var name in TailBones)
        {
            if (!sk.Has(name) || (bones.Count == 0 ? sk.Parents[sk[name]] != kosi : sk.Parents[sk[name]] != bones[^1]))
                break;
            bones.Add(sk[name]);
        }

        if (bones.Count < 3)
            return;

        var style = sk.Tail == TailKind.Scaled ? ScaledTail : CatTail;
        var n = bones.Count;
        var rest = new Vector3[n]; // each part's direction at rest
        var lengths = new float[n];
        for (var i = 0; i < n; i++)
        {
            // The last bone has no end: it goes on like the one before.
            var step = sk.Positions[bones[Math.Min(i + 1, n - 1)]];
            lengths[i] = step.Length();
            if (lengths[i] < 1e-3f)
                return;
            rest[i] = Vector3.Normalize(Vector3.Transform(step, sk.WorldRotations[bones[i]]));
        }

        const int substeps = 8;
        const float h = 1f / (SwingLibrary.FramesPerSecond * substeps);
        const int settle = 2 * SwingLibrary.FramesPerSecond; // before the first frame, standing at the ball
        var effort = Effort(clip);
        var ends = new Vector3[n];
        var speed = new Vector3[n];
        var target = new Vector3[n];
        var pelvis = frames[0].Pelvis;
        var path = new Vector3[frames.Length][]; // each part's direction

        for (var i = 0; i < n; i++)
        {
            Wanted(frames[0], 0);
            ends[i] = (i == 0 ? frames[0].Root : ends[i - 1]) + (target[i] * lengths[i]);
        }

        for (var f = -settle; f < frames.Length; f++)
        {
            var from = frames[Math.Max(f - 1, 0)];
            var to = frames[Math.Max(f, 0)];
            for (var s = 1; s <= substeps; s++)
            {
                var part = s / (float)substeps;
                Step(Blend(from, to, part), ((f - 1 + part) - clip.Impact) / SwingLibrary.FramesPerSecond);
            }

            if (f < 0)
                continue;

            path[f] = new Vector3[n];
            for (var i = 0; i < n; i++)
                path[f][i] = Vector3.Normalize(ends[i] - (i == 0 ? to.Root : ends[i - 1]));
        }

        // From directions to bones. Each part turns on from the one before, so the tail bends but doesn't twist.
        for (var f = 0; f < frames.Length; f++)
        {
            var turn = frames[f].Pelvis;
            var parent = Quaternion.Normalize(turn * sk.WorldRotations[kosi]);
            for (var i = 0; i < n; i++)
            {
                // A whip crack is over within a frame; spread it, or it looks like a jump.
                var direction = Vector3.Normalize(path[Math.Max(f - 1, 0)][i] + (2f * path[f][i]) + path[Math.Min(f + 1, frames.Length - 1)][i]);
                turn = Quaternion.Normalize(Between(Vector3.Transform(rest[i], turn), direction) * turn);
                var bone = Quaternion.Normalize(turn * sk.WorldRotations[bones[i]]);
                rotations[f][bones[i]] = Quaternion.Normalize(Quaternion.Conjugate(parent) * bone);
                parent = bone;
            }
        }

        // Where the golfer would hold each part of the tail, if it had no weight.
        void Wanted(in TailFrame at, float t)
        {
            // Mostly level with the ground, whichever way the hips tilt.
            var ahead = Vector3.Transform(Vector3.UnitZ, at.Pelvis);
            var heading = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(ahead.X, ahead.Z));
            pelvis = Quaternion.Slerp(heading, at.Pelvis, 0.4f);

            // Arms and club go one way, the tail the other. In the finish, on one leg, it also comes up.
            var balance = -at.Arms * Vector3.Transform(Vector3.UnitX, heading).X * style.Balance * (0.3f + (0.7f * effort));
            var lift = effort * style.Lift * ((0.35f * MathF.Abs(at.Arms)) + (0.65f * Ramp(t, 0f, 0.5f)));

            // The tip wanders while the golfer thinks, and hardly during the swing.
            var calm = 1f - (0.75f * Ramp(t, -1f, -0.7f) * (1f - Ramp(t, 0.5f, 0.9f)));
            for (var i = 0; i < n; i++)
            {
                var along = i / (n - 1f);
                var side = (balance * (0.5f + along)) + (calm * style.Twitch * along * along * MathF.Sin((t * 5.2f) - (along * 1.6f)));
                var up = style.Carried[i] + (lift * (0.4f + (0.8f * along)));
                var (sinSide, cosSide) = MathF.SinCos(side * Degree);
                var (sinUp, cosUp) = MathF.SinCos(up * Degree);
                target[i] = Vector3.Transform(new Vector3(sinSide * cosUp, sinUp, -cosSide * cosUp), pelvis);
            }
        }

        void Step(in TailFrame at, float t)
        {
            Wanted(at, t);
            var carry = Quaternion.Identity; // how far the parts before are off: the rest of the tail goes with them
            for (var i = 0; i < n; i++)
            {
                var start = i == 0 ? at.Root : ends[i - 1];
                var goal = Vector3.Transform(target[i], carry);
                var quick = float.Lerp(style.Quick.Base, style.Quick.Tip, i / (n - 1f));
                var was = ends[i];
                speed[i] += (((start + (goal * lengths[i]) - was) * (quick * quick)) - (speed[i] * (2f * style.Damping * quick))) * h;

                // Bones neither stretch nor fold.
                var before = i == 0 ? target[0] : Vector3.Normalize(start - (i == 1 ? at.Root : ends[i - 2]));
                var direction = Vector3.Normalize(was + (speed[i] * h) - start);
                var bend = MathF.Acos(Math.Clamp(Vector3.Dot(before, direction), -1f, 1f));
                var most = (i == 0 ? 40f : style.MaxBend) * Degree;
                if (bend > most)
                    direction = Vector3.Transform(before, Quaternion.Slerp(Quaternion.Identity, Between(before, direction), most / bend));

                var end = start + (direction * lengths[i]);
                KeepOut(ref end, at.HipL, at.KneeL, 0.095f);
                KeepOut(ref end, at.HipR, at.KneeR, 0.095f);
                KeepOut(ref end, at.KneeL, at.AnkleL, 0.07f);
                KeepOut(ref end, at.KneeR, at.AnkleR, 0.07f);
                end.Y = MathF.Max(end.Y, 2f * style.Radius * handScale);
                direction = Vector3.Normalize(end - start);
                ends[i] = start + (direction * lengths[i]);
                speed[i] = (ends[i] - was) / h;
                carry = Quaternion.Slerp(Quaternion.Identity, Between(target[i], direction), 0.75f);
            }
        }

        void KeepOut(ref Vector3 point, Vector3 a, Vector3 b, float radius)
        {
            var limb = new Capsule(a, b, (radius + style.Radius) * handScale);
            var away = point - limb.Nearest(point);
            var gap = away.Length();
            if (gap < limb.Radius && gap > 1e-4f)
                point += away * ((limb.Radius - gap) / gap);
        }

        static TailFrame Blend(in TailFrame a, in TailFrame b, float t) => new(
            Quaternion.Slerp(a.Pelvis, b.Pelvis, t), Vector3.Lerp(a.Root, b.Root, t), float.Lerp(a.Arms, b.Arms, t),
            Vector3.Lerp(a.KneeL, b.KneeL, t), Vector3.Lerp(a.KneeR, b.KneeR, t), Vector3.Lerp(a.AnkleL, b.AnkleL, t),
            Vector3.Lerp(a.AnkleR, b.AnkleR, t), Vector3.Lerp(a.HipL, b.HipL, t), Vector3.Lerp(a.HipR, b.HipR, t));
    }

    /// <summary>A Miqo'te's ears.</summary>
    private void Ears(SwingClip clip, Quaternion[][] rotations)
    {
        var head = sk["j_kao"];
        if (!sk.Ears || sk.Parents[sk["j_mimi_l"]] != head || sk.Parents[sk["j_mimi_r"]] != head)
            return;
        var effort = Effort(clip);
        foreach (var (name, outwards, late) in new[] { ("j_mimi_l", 1f, 0f), ("j_mimi_r", -1f, 0.05f) })
        {
            var ear = sk[name];
            for (var f = 0; f < rotations.Length; f++)
            {
                var t = ((f - clip.Impact) / (float)SwingLibrary.FramesPerSecond) - late;

                // Pricked at the ball; laid back through the effort and the crack of the hit; up again to follow the ball.
                var flat = Ramp(t, -0.28f, 0.02f) * (1f - Ramp(t, 0.12f, 0.5f)) * (6f + (30f * effort));
                var pricked = (7f * Ramp(t, -1.1f, -0.7f) * (1f - Ramp(t, -0.3f, -0.1f))) + (9f * Ramp(t, 0.35f, 0.6f));

                // One quick flick at the end, of the ear away from the target.
                var flick = outwards < 0 ? 16f * Bump(t, 0.68f, 0.07f) : 0f;

                // In the head's own directions: tipping back, and out to the side.
                var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -outwards * ((flat * 0.7f) + flick) * Degree) *
                           Quaternion.CreateFromAxisAngle(Vector3.UnitX, (pricked - flat - (flick * 0.4f)) * Degree);
                rotations[f][ear] = Quaternion.Normalize(Quaternion.Conjugate(sk.WorldRotations[head]) * turn * sk.WorldRotations[ear]);
            }
        }
    }

    /// <summary>0 before <paramref name="from"/>, 1 after <paramref name="to"/>, smooth between.</summary>
    private static float Ramp(float t, float from, float to)
    {
        var u = Math.Clamp((t - from) / (to - from), 0f, 1f);
        return u * u * (3f - (2f * u));
    }

    private static float Bump(float t, float at, float width) => MathF.Exp(-(t - at) * (t - at) / (width * width));
}

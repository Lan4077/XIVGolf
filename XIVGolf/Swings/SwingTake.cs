using System;
using System.IO;
using System.Numerics;

namespace XIVGolf.Swings;

/// <summary>
/// A recorded full swing, and the shorter swings made from it.
/// <para>
/// The ball leaves with a speed in proportion to the power, so the club has to come through in proportion as well. Golfers
/// do that with a shorter swing in the same rhythm: the hands follow the same path but turn round earlier, and stop
/// earlier after the hit. That is what <see cref="At"/> does. (Shrinking the full swing instead would pull the hands
/// through the body.) A putt is a pendulum: there the recorded stroke is made wider or narrower.
/// </para>
/// </summary>
internal sealed class SwingTake
{
    private const float FramesPerSecond = 60f;

    // The rhythm, the same for every power (seconds).
    private const float AddressTime = 0.12f;
    private const float BackTime = 0.62f;
    private const float FinishTime = 1f;

    /// <summary>The downswing is played this much faster than recorded.</summary>
    private const float DownSpeed = 1.15f;

    /// <summary>A full putt (a quarter of a full shot's speed) is this many times the recorded one.</summary>
    private const float FullPutt = 5.4f;

    /// <summary>The turn of hips and spine grows less than the stroke: a long putt is mostly arms and shoulders.</summary>
    private const float PuttBody = 0.5f;

    private readonly int frames, top, impact;
    private readonly bool putt;
    private readonly float lie, legLength;
    private readonly Quaternion[][] rotations;
    private readonly Vector3[][] points;
    private readonly float[] stretch;
    private readonly Quaternion[] club;

    /// <summary>How far the hands have come, per frame: 0..1 up to the top, 1..0 down to the ball, 0..1 to the finish.</summary>
    private readonly float[] progress;

    public SwingTake(BinaryReader r, int bones)
    {
        frames = r.ReadUInt16();
        top = r.ReadUInt16();
        impact = r.ReadUInt16();
        putt = r.ReadByte() != 0;
        lie = r.ReadSingle() * MathF.PI / 180f;
        legLength = r.ReadSingle();
        rotations = new Quaternion[bones][];
        for (var b = 0; b < bones; b++)
            rotations[b] = Quaternions(r, frames);
        points = new Vector3[SwingClip.PointCount][];
        for (var p = 0; p < points.Length; p++)
            points[p] = Vectors(r, frames);
        stretch = new float[frames];
        for (var f = 0; f < frames; f++)
            stretch[f] = (float)r.ReadHalf();
        club = Quaternions(r, frames);

        progress = new float[frames];
        Measure(0, top, rising: true);
        Measure(top, impact, rising: false);
        Measure(impact, frames - 1, rising: true);

        var down = (impact - top) / FramesPerSecond / DownSpeed;
        OutputImpact = (int)MathF.Round((AddressTime + BackTime + down) * SwingLibrary.FramesPerSecond);
        OutputFrames = OutputImpact + (int)MathF.Round(FinishTime * SwingLibrary.FramesPerSecond) + 1;
        downTime = down;
    }

    private readonly float downTime;

    /// <summary>Frames of the finished clip, for every power.</summary>
    public int OutputFrames { get; }

    public int OutputImpact { get; }

    /// <summary>The swing for 0..1 of the club's full power.</summary>
    public SwingClip At(float power)
    {
        var poses = new Pose[OutputFrames];
        for (var f = 0; f < poses.Length; f++)
        {
            var t = (f - OutputImpact) / (float)SwingLibrary.FramesPerSecond;
            poses[f] = putt ? Putt(t, power * FullPutt) : Swing(t, power);
        }

        // Take the edge off the moment the swing turns round.
        Soften(poses, OutputImpact - (int)MathF.Round(downTime * SwingLibrary.FramesPerSecond));

        var clip = new SwingClip
        {
            Frames = poses.Length,
            Impact = OutputImpact,
            Putt = putt,
            Power = power,
            Lie = lie,
            LegLength = legLength,
            Rotations = new Quaternion[rotations.Length][],
            Points = new Vector3[points.Length][],
            ArmStretch = Array.ConvertAll(poses, p => p.Stretch),
            Club = Array.ConvertAll(poses, p => p.Club),
        };
        for (var b = 0; b < rotations.Length; b++)
        {
            var bone = b;
            clip.Rotations[b] = Array.ConvertAll(poses, p => p.Rotations[bone]);
        }

        for (var i = 0; i < points.Length; i++)
        {
            var point = i;
            clip.Points[i] = Array.ConvertAll(poses, p => p.Points[point]);
        }

        return clip;
    }

    // ------------------------------------------------------------------ full and part swings

    private Pose Swing(float t, float power)
    {
        // The body of a soft shot hardly opens towards the target at impact; that of a full one does, as recorded.
        var open = MathF.Min(1f, power * 1.25f);
        if (t >= 0)
        {
            var reached = power * ProgressAt(impact + MathF.Min(t * FramesPerSecond, frames - 1 - impact));
            return Less(Recorded(FrameFor(reached, impact, frames - 1)), open);
        }

        if (t < -downTime)
        {
            var u = Math.Clamp((t + downTime + BackTime) / BackTime, 0f, 1f);
            return Recorded(FrameFor(power * ProgressAt(u * top), 0, top));
        }

        // Down again: out of the way up, over to the path the hands took down.
        var far = power * ProgressAt(impact + (t * FramesPerSecond * DownSpeed));
        var onPath = Smooth((1f - (far / power)) / 0.55f);
        return Pose.Between(Recorded(FrameFor(far, 0, top)), Less(Recorded(FrameFor(far, impact, top)), open), onPath);
    }

    /// <summary>A pose on the way down or through, with only part of the turn between address and impact.</summary>
    private Pose Less(Pose pose, float open)
    {
        if (open >= 1f)
            return pose;
        var hit = Recorded(impact);
        var soft = Pose.Between(Recorded(0), hit, open);
        return pose.Shifted(hit, soft);
    }

    // ------------------------------------------------------------------ putts

    private Pose Putt(float t, float width)
    {
        float frame;
        if (t < -downTime)
            frame = Math.Clamp((t + downTime + BackTime) / BackTime, 0f, 1f) * top;
        else if (t < 0)
            frame = impact + (t * FramesPerSecond * DownSpeed);
        else
            frame = impact + (0.45f * (1f - MathF.Exp(-t / 0.45f)) * FramesPerSecond);
        return Recorded(MathF.Min(frame, frames - 1)).Widened(Recorded(0), width, MathF.Min(width, 1f + ((width - 1f) * PuttBody)));
    }

    // ------------------------------------------------------------------ reading the recording

    /// <summary>Progress along a stretch of the recording: how much of the hands' way lies behind (or ahead of) a frame.</summary>
    private void Measure(int from, int to, bool rising)
    {
        var way = new float[to - from + 1];
        for (var i = 1; i < way.Length; i++)
            way[i] = way[i - 1] + Vector3.Distance(Hands(from + i), Hands(from + i - 1));
        for (var i = 0; i < way.Length; i++)
        {
            var done = way[i] / way[^1];
            progress[from + i] = rising ? done : 1f - done;
        }

        if (from == impact)
            progress[from] = 0f;
    }

    private Vector3 Hands(int frame) => (points[SwingClip.LeftHand][frame] + points[SwingClip.RightHand][frame]) * 0.5f;

    private float ProgressAt(float frame)
    {
        var i = Math.Clamp((int)frame, 0, frames - 2);
        return float.Lerp(progress[i], progress[i + 1], Math.Clamp(frame - i, 0f, 1f));
    }

    /// <summary>The (fractional) frame between two frames at which the hands have come this far.</summary>
    private float FrameFor(float wanted, int near, int far)
    {
        // near: progress 0, far: progress 1. In between it only grows.
        var step = Math.Sign(far - near);
        for (var i = near; i != far; i += step)
        {
            float a = progress[i], b = progress[i + step];
            if (wanted <= b)
                return b - a < 1e-6f ? i : i + (step * Math.Clamp((wanted - a) / (b - a), 0f, 1f));
        }

        return far;
    }

    private Pose Recorded(float frame)
    {
        var i = Math.Clamp((int)frame, 0, frames - 2);
        var part = Math.Clamp(frame - i, 0f, 1f);
        var pose = new Pose(rotations.Length, points.Length);
        for (var b = 0; b < rotations.Length; b++)
            pose.Rotations[b] = Quaternion.Slerp(rotations[b][i], rotations[b][i + 1], part);
        for (var p = 0; p < points.Length; p++)
            pose.Points[p] = Vector3.Lerp(points[p][i], points[p][i + 1], part);
        pose.Stretch = float.Lerp(stretch[i], stretch[i + 1], part);
        pose.Club = Quaternion.Slerp(club[i], club[i + 1], part);
        return pose;
    }

    private static void Soften(Pose[] poses, int middle)
    {
        var copy = (Pose[])poses.Clone();
        for (var f = Math.Max(1, middle - 2); f <= Math.Min(poses.Length - 2, middle + 2); f++)
            poses[f] = Pose.Between(copy[f], Pose.Between(copy[f - 1], copy[f + 1], 0.5f), 0.5f);
    }

    private static float Smooth(float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return t * t * (3f - (2f * t));
    }

    /// <summary>One moment of a swing.</summary>
    private sealed class Pose
    {
        public readonly Quaternion[] Rotations;
        public readonly Vector3[] Points;
        public float Stretch;
        public Quaternion Club;

        public Pose(int bones, int points)
        {
            Rotations = new Quaternion[bones];
            Points = new Vector3[points];
        }

        public static Pose Between(Pose a, Pose b, float t)
        {
            var r = new Pose(a.Rotations.Length, a.Points.Length);
            for (var i = 0; i < r.Rotations.Length; i++)
                r.Rotations[i] = Quaternion.Slerp(a.Rotations[i], b.Rotations[i], t);
            for (var i = 0; i < r.Points.Length; i++)
                r.Points[i] = Vector3.Lerp(a.Points[i], b.Points[i], t);
            r.Stretch = float.Lerp(a.Stretch, b.Stretch, t);
            r.Club = Quaternion.Slerp(a.Club, b.Club, t);
            return r;
        }

        /// <summary>This pose, moved by the difference between two others.</summary>
        public Pose Shifted(Pose from, Pose to)
        {
            var r = new Pose(Rotations.Length, Points.Length);
            for (var i = 0; i < r.Rotations.Length; i++)
                r.Rotations[i] = Quaternion.Normalize(to.Rotations[i] * Quaternion.Conjugate(from.Rotations[i]) * Rotations[i]);
            for (var i = 0; i < r.Points.Length; i++)
                r.Points[i] = Points[i] + to.Points[i] - from.Points[i];
            r.Stretch = Math.Clamp(Stretch + to.Stretch - from.Stretch, 0.5f, 0.985f);
            r.Club = Quaternion.Normalize(to.Club * Quaternion.Conjugate(from.Club) * Club);
            return r;
        }

        /// <summary>This pose, further away from the address: the club and arms by one factor, the rest of the body by another.</summary>
        public Pose Widened(Pose address, float arms, float body)
        {
            var r = new Pose(Rotations.Length, Points.Length);
            for (var i = 0; i < r.Rotations.Length; i++)
                r.Rotations[i] = Quaternion.Normalize(Times(Rotations[i] * Quaternion.Conjugate(address.Rotations[i]), body) * address.Rotations[i]);
            for (var i = 0; i < r.Points.Length; i++)
            {
                var factor = i is SwingClip.LeftHand or SwingClip.RightHand ? arms : i is SwingClip.LeftFoot or SwingClip.RightFoot ? 1f : body;
                r.Points[i] = address.Points[i] + ((Points[i] - address.Points[i]) * factor);
            }

            r.Stretch = address.Stretch;
            r.Club = Quaternion.Normalize(Times(Club * Quaternion.Conjugate(address.Club), arms) * address.Club);
            return r;
        }

        /// <summary>A rotation about the same axis by a multiple of its angle.</summary>
        private static Quaternion Times(Quaternion q, float factor)
        {
            if (q.W < 0)
                q = -q;
            var axis = new Vector3(q.X, q.Y, q.Z);
            var sin = axis.Length();
            return sin < 1e-6f ? Quaternion.Identity : Quaternion.CreateFromAxisAngle(axis / sin, 2f * MathF.Atan2(sin, q.W) * factor);
        }
    }

    private static Quaternion[] Quaternions(BinaryReader r, int count)
    {
        var a = new Quaternion[count];
        for (var i = 0; i < count; i++)
            a[i] = Quaternion.Normalize(new Quaternion((float)r.ReadHalf(), (float)r.ReadHalf(), (float)r.ReadHalf(), (float)r.ReadHalf()));
        return a;
    }

    private static Vector3[] Vectors(BinaryReader r, int count)
    {
        var a = new Vector3[count];
        for (var i = 0; i < count; i++)
            a[i] = new Vector3((float)r.ReadHalf(), (float)r.ReadHalf(), (float)r.ReadHalf());
        return a;
    }
}

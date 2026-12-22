using System;
using System.Collections.Generic;
using System.Numerics;

namespace XIVGolf.Course;

/// <summary>Area shape of a checkpoint. Height never counts: the area is a vertical prism.</summary>
public enum CheckpointShape
{
    /// <summary>A circle of <see cref="CheckpointData.Radius"/> around the position (the original shape).</summary>
    Circle,

    /// <summary>A rectangle <see cref="CheckpointData.Width"/> × <see cref="CheckpointData.Length"/>, turned by <see cref="CheckpointData.Yaw"/>.</summary>
    Rectangle,
}

/// <summary>A checkpoint: once a shot takes the ball through its area, the player can return the ball here.</summary>
[Serializable]
public sealed class CheckpointData
{
    public string Name = string.Empty;
    public Vector3 Position;
    public float Radius = 15f;

    public CheckpointShape Shape = CheckpointShape.Circle;

    /// <summary>Rectangle size across its facing direction (yalms).</summary>
    public float Width = 20f;

    /// <summary>Rectangle size along its facing direction (yalms).</summary>
    public float Length = 10f;

    /// <summary>
    /// Direction the rectangle's length runs along, as a compass bearing in degrees (0 = north, 90 = east), the same
    /// convention as the aim bearing.
    /// </summary>
    public float Yaw;

    /// <summary>Unit vectors (XZ plane) along the rectangle's length and width.</summary>
    public (Vector2 Along, Vector2 Across) Axes()
    {
        var b = Yaw * (MathF.PI / 180f);
        var along = new Vector2(MathF.Sin(b), -MathF.Cos(b));
        return (along, new Vector2(-along.Y, along.X));
    }

    /// <summary>Point → local rectangle coordinates (x across the width, y along the length), ignoring height.</summary>
    private Vector2 Local(Vector3 p)
    {
        var (along, across) = Axes();
        var d = new Vector2(p.X - Position.X, p.Z - Position.Z);
        return new Vector2(Vector2.Dot(d, across), Vector2.Dot(d, along));
    }

    /// <summary>A straight move from <paramref name="a"/> to <paramref name="b"/> touches the area (height ignored).</summary>
    public bool SegmentHitsXZ(Vector3 a, Vector3 b)
    {
        if (Shape == CheckpointShape.Circle)
        {
            var p = new Vector2(Position.X, Position.Z);
            var s0 = new Vector2(a.X, a.Z);
            var s1 = new Vector2(b.X, b.Z);
            var d = s1 - s0;
            var len2 = d.LengthSquared();
            var t = len2 > 1e-8f ? Math.Clamp(Vector2.Dot(p - s0, d) / len2, 0f, 1f) : 0f;
            return Vector2.Distance(p, s0 + (d * t)) <= Radius;
        }

        // Liang–Barsky clip of the segment against the rectangle in its own frame.
        var la = Local(a);
        var lb = Local(b);
        var hw = Width * 0.5f;
        var hl = Length * 0.5f;
        var dir = lb - la;
        float t0 = 0f, t1 = 1f;
        return Clip(-dir.X, la.X + hw, ref t0, ref t1) && Clip(dir.X, hw - la.X, ref t0, ref t1) &&
               Clip(-dir.Y, la.Y + hl, ref t0, ref t1) && Clip(dir.Y, hl - la.Y, ref t0, ref t1);
    }

    private static bool Clip(float p, float q, ref float t0, ref float t1)
    {
        if (MathF.Abs(p) < 1e-8f)
            return q >= 0f;
        var r = q / p;
        if (p < 0f)
        {
            if (r > t1)
                return false;
            if (r > t0)
                t0 = r;
        }
        else
        {
            if (r < t0)
                return false;
            if (r < t1)
                t1 = r;
        }

        return true;
    }

    /// <summary>Horizontal distance from a point to the area's edge (0 on the edge; positive inside or outside).</summary>
    public float EdgeDistanceXZ(Vector3 p)
    {
        if (Shape == CheckpointShape.Circle)
            return MathF.Abs(new Vector2(p.X - Position.X, p.Z - Position.Z).Length() - Radius);
        var l = Local(p);
        var dx = MathF.Abs(l.X) - (Width * 0.5f);
        var dy = MathF.Abs(l.Y) - (Length * 0.5f);
        if (dx <= 0f && dy <= 0f)
            return MathF.Min(-dx, -dy);
        return new Vector2(MathF.Max(dx, 0f), MathF.Max(dy, 0f)).Length();
    }

    /// <summary>The rectangle's four corners (at the checkpoint's height), in order around the edge.</summary>
    public void CornersXZ(Span<Vector3> corners)
    {
        var (along, across) = Axes();
        var hw = Width * 0.5f;
        var hl = Length * 0.5f;
        Span<Vector2> local = stackalloc Vector2[4] { new(-hw, -hl), new(hw, -hl), new(hw, hl), new(-hw, hl) };
        for (var i = 0; i < 4; i++)
        {
            var w = (across * local[i].X) + (along * local[i].Y);
            corners[i] = new Vector3(Position.X + w.X, Position.Y, Position.Z + w.Y);
        }
    }

    /// <summary>Largest horizontal distance from the position to the area's edge (for culling / map scaling).</summary>
    public float ExtentXZ => Shape == CheckpointShape.Circle ? Radius : new Vector2(Width, Length).Length() * 0.5f;
}

/// <summary>One hole: tee, cup, par and its checkpoints. All positions are world coordinates in its zone.</summary>
[Serializable]
public sealed class HoleData
{
    /// <summary>
    /// Stable id, saved in the course file: per-hole bests follow the hole when holes are moved, deleted or the file
    /// is edited. A hole from a file without one gets "h" + its number (see <see cref="CourseIo.FromFile"/>).
    /// </summary>
    public string Id = NewId();

    /// <summary>A new random hole id (12 hex digits, so it never looks like a file-order "h3").</summary>
    public static string NewId() => Guid.NewGuid().ToString("N")[..12];

    public string Name = string.Empty;
    public int Par = 3;

    /// <summary>Where the ball starts. Null until set.</summary>
    public Vector3? Tee;

    /// <summary>Compass bearing (degrees) the tee box faces. Set in the editor; it doesn't follow the cup.</summary>
    public float TeeYaw;

    /// <summary>Centre of the cup (on the surface). Null until placed.</summary>
    public Vector3? Cup;
    public Vector3 CupNormal = Vector3.UnitY;

    /// <summary>Cup radius in yalms. A real cup is 0.054 m; bigger is kinder with an overlay ball.</summary>
    public float CupRadius = 0.15f;

    public List<CheckpointData> Checkpoints = new();

    // ---- Wind (see WindController)

    /// <summary>Fixed: <see cref="WindBearing"/>/<see cref="WindKmh"/>. Random: new wind from the ranges below for every shot.</summary>
    public bool WindRandom;

    /// <summary>Fixed wind: compass direction the wind blows TOWARDS (0 = north, 90 = east), degrees.</summary>
    public float WindBearing;

    /// <summary>Fixed wind strength in km/h (0 = calm). 1 yalm ≈ 1 m, so y/s = km/h ÷ 3.6.</summary>
    public float WindKmh;

    /// <summary>Random wind: speed range, km/h.</summary>
    public float WindMinKmh = 0f;
    public float WindMaxKmh = 20f;

    /// <summary>Random wind: any direction, or a clockwise arc of directions (blowing towards) from/to.</summary>
    public bool WindAnyDirection = true;
    public float WindArcFrom = 0f;
    public float WindArcTo = 90f;

    // ---- Legacy fields, kept only so old configs and course files still load and save unchanged

    /// <summary>
    /// Obsolete: random wind once changed on this timer (seconds); it now changes after every shot. Nothing reads it
    /// in play; it is only carried through course files so their value is kept.
    /// </summary>
    public float WindChangeSeconds = 60f;

    /// <summary>Only read when migrating pre-0.7 configs (best scores now live in <see cref="CourseRecord"/>).</summary>
    public int? Best;
}

/// <summary>A course: all holes laid out in one zone (territory). Saved as a .json course file (see CourseIo).</summary>
[Serializable]
public sealed class CourseData
{
    public string Id = string.Empty;
    public uint Territory;
    public string Name = string.Empty;
    public string Author = string.Empty;
    public string Description = string.Empty;

    /// <summary>Players may also put the ball back where it lay 1 or 2 shots ago (penalty per shot stepped back).</summary>
    public bool AllowStepBack;

    public List<HoleData> Holes = new();

    /// <summary>The file this course was loaded from / saved to (not part of the file itself).</summary>
    [NonSerialized]
    public string? SourcePath;

    /// <summary>Par of all holes (asked every frame by the menus, so no LINQ).</summary>
    public int Par
    {
        get
        {
            var par = 0;
            foreach (var h in Holes)
                par += h.Par;
            return par;
        }
    }
}

/// <summary>The player's results on one course (kept in the plugin config, never in the course file).</summary>
[Serializable]
public sealed class CourseRecord
{
    public string Name = string.Empty;
    public int Plays;
    public int Finished;
    public int? BestTotal;

    /// <summary>Best score per hole, by <see cref="HoleData.Id"/>. A deleted hole's entry stays (undo can bring it back).</summary>
    public Dictionary<string, int> BestByHole = new();

    /// <summary>Before 0.10.2: best score per hole by hole index. Moved to <see cref="BestByHole"/> on the next lookup.</summary>
    public Dictionary<int, int> BestHole = new();
}

[Serializable]
public sealed class CourseSettings
{
    /// <summary>
    /// Ball speed across the cup (y/s) above which it lips out / skims over instead of dropping in. 1 y is about a
    /// yard; 5 y/s is a firm, but holeable, putt.
    /// </summary>
    public float CaptureSpeed = 5.0f;

    /// <summary>A ball that stops this close to the cup (yalms) in a round is a gimme: +1 stroke, holed. 0 = off.</summary>
    public float GimmeDistance = 0.4f;

    public int HazardPenalty = 1;
    public int CheckpointPenalty = 1;

    /// <summary>"Drop at my feet" for a stuck ball: penalty, how close you must stand to the ball, and the no-drop sphere around the cup.</summary>
    public int DropPenalty = 2;
    public int MaxDropsPerGame = 2;
    public float DropMaxDistance = 10f;
    public float NoDropRadius = 10f;
    public float DefaultCheckpointRadius = 15f;
    public float DefaultCupRadius = 0.15f;

    public bool ShowCourseLabels = true;
    public bool ShowCheckpointRadius = true;
}

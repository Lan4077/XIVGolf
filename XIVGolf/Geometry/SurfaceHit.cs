using System;
using System.Numerics;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;

namespace XIVGolf.Geometry;

/// <summary>
/// One ray hit against the zone's static collision scene, copied out of game memory
/// so it is safe to keep after the frame ends.
/// </summary>
public readonly struct SurfaceHit
{
    public Vector3 Point { get; init; }
    public Vector3 Normal { get; init; }
    public float Distance { get; init; }

    /// <summary>The collision triangle that was hit (world space). Only meaningful when <see cref="HasTriangle"/> is true.</summary>
    public Triangle Triangle { get; init; }
    public bool HasTriangle { get; init; }

    /// <summary>
    /// True when the game gave neither a normal nor a usable triangle for this hit, so <see cref="Normal"/> is only a
    /// placeholder (facing back along the ray). <see cref="WorldCollision.Raycast"/> replaces it with a measured one.
    /// </summary>
    public bool NormalIsGuess { get; init; }

    public ColliderType ColliderType { get; init; }
    public ulong Material { get; init; }

    /// <summary>The collider's layer mask (0 if unknown).</summary>
    public ulong LayerMask { get; init; }

    /// <summary>A prop the old line-of-sight-only query skipped (no <see cref="WorldCollision.LineOfSightBit"/>).</summary>
    public bool IsProp => (Material & WorldCollision.LineOfSightBit) == 0;

    /// <summary>Angle between the surface normal and straight up, in degrees (0 = flat floor, 90 = wall).</summary>
    public float SlopeDegrees => SlopeOf(Normal);

    /// <summary>Angle between a unit surface normal and straight up, in degrees (0 = flat floor, 90 = wall).</summary>
    public static float SlopeOf(Vector3 normal) =>
        MathF.Acos(Math.Clamp(normal.Y, -1f, 1f)) * (180f / MathF.PI);

    internal static unsafe SurfaceHit From(in RaycastHit raw, Vector3 rayDirection)
    {
        var tri = new Triangle(raw.V1, raw.V2, raw.V3);

        // Area and unit normal from a single cross product.
        var cross = tri.Cross;
        var crossLength = cross.Length();
        var triNormal = crossLength > 1e-8f ? cross / crossLength : Vector3.UnitY;

        // The triangle is only trustworthy if it is non-degenerate and the hit point lies on its plane.
        // (Primitive colliders such as boxes/cylinders don't always fill the vertex fields.)
        var hasTriangle = crossLength * 0.5f > 1e-5f && MathF.Abs(Vector3.Dot(triNormal, raw.Point - tri.A)) < 0.05f;

        var normal = raw.Normal;
        var guess = false;
        if (!(normal.LengthSquared() >= 0.5f)) // missing (or garbage NaN) normal
        {
            guess = !hasTriangle;
            normal = hasTriangle ? triNormal : -rayDirection;
        }

        normal = Vector3.Normalize(normal);

        // Always report the normal facing back towards the ray origin.
        if (Vector3.Dot(normal, rayDirection) > 0)
            normal = -normal;

        ColliderType type = 0;
        ulong layers = 0;
        if (raw.Object != null)
        {
            type = raw.Object->GetColliderType();
            layers = raw.Object->LayerMask;
        }

        return new SurfaceHit
        {
            Point = raw.Point,
            Normal = normal,
            Distance = raw.Distance,
            Triangle = tri,
            HasTriangle = hasTriangle,
            NormalIsGuess = guess,
            ColliderType = type,
            Material = raw.Material,
            LayerMask = layers,
        };
    }
}

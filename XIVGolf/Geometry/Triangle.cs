using System.Numerics;

namespace XIVGolf.Geometry;

/// <summary>A collision triangle in world space (corners as the game reports them).</summary>
public readonly record struct Triangle(Vector3 A, Vector3 B, Vector3 C)
{
    /// <summary>Unnormalised face normal: (B - A) × (C - A). Its length is twice the triangle's area.</summary>
    public Vector3 Cross => Vector3.Cross(B - A, C - A);
}

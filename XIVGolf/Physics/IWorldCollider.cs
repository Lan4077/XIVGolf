using System.Numerics;
using XIVGolf.Geometry;

namespace XIVGolf.Physics;

/// <summary>
/// What the ball collides against. In game this is the zone's static collision (<see cref="GameWorldCollider"/>);
/// keeping it behind an interface lets the physics be tested without the game.
/// </summary>
public interface IWorldCollider
{
    /// <summary>Ray against world geometry. <paramref name="direction"/> must be normalised.</summary>
    bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, out SurfaceHit hit);
}

public sealed class GameWorldCollider : IWorldCollider
{
    public static readonly GameWorldCollider Instance = new();

    public bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, out SurfaceHit hit) =>
        WorldCollision.Raycast(origin, direction, out hit, maxDistance);
}

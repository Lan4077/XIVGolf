using System;
using System.Collections.Generic;

namespace XIVGolf.Surfaces;

/// <summary>What a collision triangle is made of, as far as the ball is concerned.</summary>
public enum SurfaceKind
{
    /// <summary>No specific class: uses the global Physics-tab values.</summary>
    Default,
    Grass,
    Dirt,
    Stone,
    Sand,
    Snow,
    Water,
    Wood,
    Metal,

    /// <summary>Smooth hard floor: marble, tiles, stone plates.</summary>
    HardFloor,
    Carpet,

    /// <summary>
    /// Surfaces flagged "unlandable" (0x200000). The ball bounces and rolls on them normally, but if it comes to
    /// rest on one the shot is out of bounds, whatever the settings.
    /// </summary>
    OutOfBounds,
}

/// <summary>How the ball reacts to one kind of surface.</summary>
[Serializable]
public sealed class SurfaceProfile
{
    public float Restitution;
    public float BounceFriction;
    public float RollingResistance;

    /// <summary>
    /// 0 = firm. Soft ground (sand, snow) deforms and swallows energy: an impact may remove up to
    /// 2/7 + Softness·5/7 of the sliding speed instead of the 2/7 limit for a rigid surface.
    /// </summary>
    public float Softness;

    /// <summary>The ball is lost in it (like a water hazard) and returns to its last lie.</summary>
    public bool Hazard;

    public SurfaceProfile Clone() => (SurfaceProfile)MemberwiseClone();

    /// <summary>
    /// Starting values, loosely based on real golf. Grass ≈ fairway, Dirt = firm ground, Stone = paths/rock
    /// (bouncy, fast), Sand = bunker (plugs, hardly rolls), Snow = soft, Wood/Metal = hard and fast, HardFloor = rough stone / paving (grips like grass, bounces a touch more),
    /// Carpet = soft and slow, Water = hazard. The OutOfBounds entry is not used by the physics: out-of-bounds
    /// surfaces always play with the global Physics-tab values and only end the shot when the ball comes to rest on
    /// them (see <see cref="GameSurfaceResolver.Resolve"/>); it is kept so existing configs stay the same.
    /// </summary>
    public static Dictionary<SurfaceKind, SurfaceProfile> Defaults() => new()
    {
        [SurfaceKind.Grass] = new() { Restitution = 0.30f, BounceFriction = 0.80f, RollingResistance = 0.15f, Softness = 0.10f },
        [SurfaceKind.Dirt] = new() { Restitution = 0.35f, BounceFriction = 0.70f, RollingResistance = 0.12f },
        [SurfaceKind.Stone] = new() { Restitution = 0.55f, BounceFriction = 0.30f, RollingResistance = 0.05f },
        [SurfaceKind.Sand] = new() { Restitution = 0.05f, BounceFriction = 1.50f, RollingResistance = 0.80f, Softness = 0.70f },
        [SurfaceKind.Snow] = new() { Restitution = 0.10f, BounceFriction = 1.20f, RollingResistance = 0.45f, Softness = 0.50f },
        [SurfaceKind.Water] = new() { Restitution = 0.00f, BounceFriction = 2.00f, RollingResistance = 1.00f, Softness = 1.00f, Hazard = true },
        [SurfaceKind.Wood] = new() { Restitution = 0.50f, BounceFriction = 0.35f, RollingResistance = 0.05f },
        [SurfaceKind.Metal] = new() { Restitution = 0.65f, BounceFriction = 0.20f, RollingResistance = 0.03f },
        [SurfaceKind.HardFloor] = new() { Restitution = 0.34f, BounceFriction = 0.85f, RollingResistance = 0.17f, Softness = 0.05f }, // rough stone / paving: close to grass, a touch livelier
        [SurfaceKind.Carpet] = new() { Restitution = 0.15f, BounceFriction = 1.00f, RollingResistance = 0.30f, Softness = 0.30f },
        [SurfaceKind.OutOfBounds] = new() { Restitution = 0.00f, BounceFriction = 2.00f, RollingResistance = 1.00f, Softness = 1.00f, Hazard = true },
    };
}

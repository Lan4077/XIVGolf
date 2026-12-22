using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using XIVGolf.Geometry;
using XIVGolf.Physics;

namespace XIVGolf.Surfaces;

/// <summary>What a surface is and how the ball should react to it.</summary>
public readonly record struct SurfaceResponse(
    SurfaceKind Kind,
    uint SurfaceId,
    float Restitution,
    float BounceFriction,
    float RollingResistance,
    float Softness,
    bool Hazard,
    bool HazardOnRest = false);

public interface ISurfaceResolver
{
    SurfaceResponse Resolve(in SurfaceHit hit, BallPhysicsSettings global);
}

/// <summary>Where a surface's kind came from.</summary>
public enum KindSource
{
    /// <summary>Id not in any table: global physics.</summary>
    None,

    /// <summary>The player set it on the Surfaces tab.</summary>
    User,

    /// <summary>Built-in table of ids checked in game.</summary>
    Known,

    /// <summary>Guessed from the footstep particle in CollisionIdPallet (unverified).</summary>
    FootstepGuess,

    /// <summary>Material has the fishable bit.</summary>
    FishableBit,

    /// <summary>Water surface flags (swimmable water 0x2400 on id 0/13, or surface id 13 = shallow water).</summary>
    WaterFlags,

    /// <summary>Material has the unlandable bit.</summary>
    UnlandableBit,
}

public readonly record struct SurfaceClass(uint Id, SurfaceKind Kind, KindSource Source);

/// <summary>
/// Collision material → surface kind → how the ball reacts.
///
/// Material layout (checked in game): the low 5 bits are the surface id, i.e. the CollisionIdPallet row
/// (e.g. 0x7005 and 0x6005 → id 5 = wood). Higher bits are flags: 0x8000 fishable, 0x200000 unlandable, ...
/// </summary>
public sealed class GameSurfaceResolver : ISurfaceResolver
{
    public const ulong IdMask = 0x1F;
    public const ulong FishableBit = 0x8000;
    public const ulong UnlandableBit = 0x200000;

    /// <summary>
    /// Bits set on swimmable water surfaces: 0x400 ("conditionally active" collider) + 0x2000. Seen as 0x606400,
    /// 0xA06400 (found in game) and 0xB400 / 0xBC00 (fishable / divable water, per vnavmesh). Ground has 0x7000 instead.
    /// </summary>
    public const ulong WaterBits = 0x2400;

    /// <summary>The ground group: a surface with all of these set is ground, even when it also has the water bits (0x7400).</summary>
    public const ulong GroundGroupBits = 0x7000;

    /// <summary>Surface id whose footstep effect in CollisionIdPallet is foot_water_b (shallow water, e.g. 0x20700D).</summary>
    public const uint WaterSurfaceId = 13;

    /// <summary>Zone boundary walls (vnavmesh: every invisible wall around a zone has id 0x11).</summary>
    public const uint ZoneWallId = 0x11;

    /// <summary>Surface ids confirmed in game. Add more as they are identified.</summary>
    public static readonly IReadOnlyDictionary<uint, SurfaceKind> KnownIds = new Dictionary<uint, SurfaceKind>
    {
        [2] = SurfaceKind.Grass,     // 0x7002
        [3] = SurfaceKind.Sand,      // 0x7003 (footstep: foot_sand_b)
        [4] = SurfaceKind.HardFloor, // marble / stone plates (0x7004)
        [5] = SurfaceKind.Wood,      // wooden floors (0x7005, 0x6005)
        [6] = SurfaceKind.Metal,     // 0x7006
        [9] = SurfaceKind.Sand,      // 0x7009
        [10] = SurfaceKind.Carpet,   // 0x700A
        [11] = SurfaceKind.Snow,     // 0x700B
        [13] = SurfaceKind.Water,    // 0x20700D (footstep: foot_water_b)
    };

    private readonly SurfaceCatalog catalog;
    private readonly SurfaceSettings settings;
    private readonly object seenLock = new();
    private readonly Dictionary<ulong, int> seenMaterials = new();

    public GameSurfaceResolver(SurfaceCatalog catalog, SurfaceSettings settings)
    {
        this.catalog = catalog;
        this.settings = settings;
    }

    public SurfaceCatalog Catalog => catalog;
    public SurfaceSettings Settings => settings;

    public static uint DecodeId(ulong material) => (uint)(material & IdMask);

    /// <summary>Kind for a bare surface id: player override, then the known table, then the footstep guess.</summary>
    public (SurfaceKind Kind, KindSource Source) KindOfId(uint id)
    {
        if (settings.IdOverrides.TryGetValue(id, out var user))
            return (user, KindSource.User);
        if (KnownIds.TryGetValue(id, out var known))
            return (known, KindSource.Known);
        var guess = settings.UseFootstepGuesses ? catalog.KindOf(id) : SurfaceKind.Default;
        return guess == SurfaceKind.Default ? (SurfaceKind.Default, KindSource.None) : (guess, KindSource.FootstepGuess);
    }

    /// <summary>Material flags that mean water, whatever the surface id says.</summary>
    public static bool IsWaterMaterial(ulong material)
    {
        var id = DecodeId(material);
        if (id == ZoneWallId)
            return false;
        // 0x7400 (ground group 0x7000 + 0x400) also carries both water bits but is solid ground: water never has the
        // whole 0x7000 group (0x6400 lacks 0x1000, 0xB400 / 0xBC00 lack 0x4000).
        return id == WaterSurfaceId ||
               ((material & WaterBits) == WaterBits && id == 0 && (material & GroundGroupBits) != GroundGroupBits);
    }

    public SurfaceClass Classify(ulong material)
    {
        var id = DecodeId(material);
        var overridden = settings.IdOverrides.ContainsKey(id);

        // Water first: water surfaces often also carry the unlandable bit (0x606400, 0x20700D).
        if (settings.DetectWater && !overridden && IsWaterMaterial(material))
            return new SurfaceClass(id, SurfaceKind.Water, KindSource.WaterFlags);
        if (settings.FishableIsWater && (material & FishableBit) != 0 && !overridden && id != ZoneWallId)
            return new SurfaceClass(id, SurfaceKind.Water, KindSource.FishableBit);

        if ((material & UnlandableBit) != 0)
            return new SurfaceClass(id, SurfaceKind.OutOfBounds, KindSource.UnlandableBit);

        var (kind, source) = KindOfId(id);
        return new SurfaceClass(id, kind, source);
    }

    /// <summary>Raw materials the ball has touched this session, with hit counts (for the Surfaces tab).</summary>
    public KeyValuePair<ulong, int>[] SeenMaterials()
    {
        lock (seenLock)
            return seenMaterials.ToArray();
    }

    public SurfaceResponse Resolve(in SurfaceHit hit, BallPhysicsSettings g)
    {
        lock (seenLock)
            CollectionsMarshal.GetValueRefOrAddDefault(seenMaterials, hit.Material, out _)++;

        var c = Classify(hit.Material);

        // Out of bounds: the ball bounces and rolls on it normally (global values); the shot only counts as out of
        // bounds if the ball comes to REST on it. Applies even with per-surface physics switched off.
        if (c.Kind == SurfaceKind.OutOfBounds)
            return new SurfaceResponse(c.Kind, c.Id, g.Restitution, g.BounceFriction, g.RollingResistance, 0f, false, HazardOnRest: true);

        // Water swallows the ball even with per-surface physics off (like out of bounds). With it on, the Water
        // profile below decides (its Hazard box can make water playable).
        if (c.Kind == SurfaceKind.Water && (!settings.Enabled || !settings.Profiles.ContainsKey(SurfaceKind.Water)))
            return new SurfaceResponse(c.Kind, c.Id, 0f, 2f, 1f, 1f, true);

        if (!settings.Enabled || c.Kind == SurfaceKind.Default || !settings.Profiles.TryGetValue(c.Kind, out var p))
            return new SurfaceResponse(c.Kind, c.Id, g.Restitution, g.BounceFriction, g.RollingResistance, 0f, false);

        return new SurfaceResponse(c.Kind, c.Id, p.Restitution, p.BounceFriction, p.RollingResistance, p.Softness, p.Hazard);
    }
}

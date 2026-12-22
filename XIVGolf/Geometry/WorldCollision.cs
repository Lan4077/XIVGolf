using System;
using System.Numerics;
using Dalamud.Interface.Utility;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision.Math;

namespace XIVGolf.Geometry;

/// <summary>
/// Thin wrapper over the game's background collision module (BGCollisionModule).
///
/// Why this gives us "world geometry only": the BG collision scene is built from the zone's
/// layout (terrain, buildings, props with collision). Characters, NPCs, minions, mounts and
/// other game objects are not part of it, so every query here ignores entities by construction.
/// </summary>
public static unsafe class WorldCollision
{
    public const float DefaultMaxDistance = 1000f;

    /// <summary>
    /// The material bit FFXIVClientStructs' ready-made raycast filters on (mask = value = 0x4000). Terrain and
    /// buildings have it, but many props characters stand on or bump into (benches, railings, crates) don't, so with
    /// that filter alone the ball flies straight through them.
    /// </summary>
    public const ulong LineOfSightBit = 0x4000;

    /// <summary>
    /// Material bits of colliders that only matter for flying (vnavmesh): invisible walls around areas you can fly
    /// out of, the dive-to-fly surface, invisible roofs. Skipped unless they also have <see cref="LineOfSightBit"/>
    /// (the ball always hit those).
    /// </summary>
    public const ulong FlyThroughBits = 0x100000 | 0x800000 | 0x1000000;

    /// <summary>The physical collision layer. Layout colliders carry it (e.g. mask 0x43); trigger volumes don't.</summary>
    private const int PhysicalLayer = 1;

    /// <summary>How many fly-through colliders one ray may pass before it gives up.</summary>
    private const int MaxSkips = 4;

    /// <summary>How far past a skipped collider the ray restarts.</summary>
    private const float SkipEpsilon = 0.002f;

    /// <summary>
    /// True: rays hit every physical collider except fly-through ones (props included). False: the old query,
    /// which only hits colliders with <see cref="LineOfSightBit"/>. Set from <see cref="Configuration.BallHitsProps"/>.
    /// </summary>
    public static bool HitProps { get; set; } = true;

    public static bool IsAvailable => Module() != null;

    /// <summary>The game's collision module, or null while it doesn't exist (e.g. during startup).</summary>
    private static BGCollisionModule* Module()
    {
        var fw = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework.Instance();
        return fw == null ? null : fw->BGCollisionModule;
    }

    /// <summary>The active game camera, or null.</summary>
    private static Camera* CurrentCamera()
    {
        var mgr = CameraManager.Instance();
        return mgr == null ? null : mgr->CurrentCamera;
    }

    private static bool IsFinite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    /// <summary>Casts a ray against static world geometry.</summary>
    public static bool Raycast(Vector3 origin, Vector3 direction, out SurfaceHit hit, float maxDistance = DefaultMaxDistance)
    {
        hit = default;

        // Never hand NaN / infinite values to the game's native raycast.
        var lengthSquared = direction.LengthSquared();
        if (!float.IsFinite(lengthSquared) || lengthSquared < 1e-12f || !IsFinite(origin) || float.IsNaN(maxDistance))
            return false;

        direction = Vector3.Normalize(direction);
        if (!NativeRaycast(origin, direction, maxDistance, out var raw))
            return false;

        hit = SurfaceHit.From(raw, direction);
        if (hit.NormalIsGuess && ShapeNormal(raw.Object, raw.Point, direction) is { } shapeNormal)
            hit = hit with { Normal = shapeNormal, NormalIsGuess = false };
        if (hit.NormalIsGuess)
            hit = MeasureNormal(origin, direction, maxDistance, hit);
        return true;
    }

    /// <summary>
    /// The game's raycast. With <see cref="HitProps"/>: any physical collider with any material bit (mask = all bits,
    /// value = 0), casting on past fly-through ones. <paramref name="direction"/> must be normalised and finite.
    /// </summary>
    private static bool NativeRaycast(Vector3 origin, Vector3 direction, float maxDistance, out RaycastHit hit)
    {
        if (!HitProps)
            return BGCollisionModule.RaycastMaterialFilter(origin, direction, out hit, maxDistance);

        hit = default;
        var module = Module();
        if (module == null)
            return false;

        var filter = new RaycastMaterialFilter { Mask = ulong.MaxValue, Value = 0 };
        var travelled = 0f;
        for (var i = 0; i <= MaxSkips; i++)
        {
            var remaining = maxDistance - travelled;
            if (!(remaining > 0f))
                return false;

            var o = origin;
            var d = direction;
            var h = new RaycastHit();
            if (!module->RaycastMaterialFilter(&h, &o, &d, remaining, PhysicalLayer, (int*)&filter))
                return false;

            if ((h.Material & LineOfSightBit) != 0 || (h.Material & FlyThroughBits) == 0)
            {
                h.Distance += travelled;
                hit = h;
                return true;
            }

            var step = h.Distance + SkipEpsilon;
            origin += direction * step;
            travelled += step;
        }

        return false;
    }

    /// <summary>
    /// The exact normal of a box, cylinder, sphere or plane collider at <paramref name="point"/>, from its shape (they
    /// are unit shapes in local space, see FFXIVClientStructs). Null for other colliders or if the maths fails.
    /// </summary>
    private static Vector3? ShapeNormal(Collider* collider, Vector3 point, Vector3 rayDirection)
    {
        if (collider == null)
            return null;

        Vector3 local;
        Matrix4x3* inv;
        switch (collider->GetColliderType())
        {
            case ColliderType.Box:
            {
                var box = (ColliderBox*)collider;
                inv = &box->InvWorld;
                var p = ToLocal(inv, point);
                var a = Vector3.Abs(p);
                local = a.X >= a.Y && a.X >= a.Z ? new Vector3(MathF.Sign(p.X), 0, 0)
                      : a.Y >= a.Z ? new Vector3(0, MathF.Sign(p.Y), 0)
                      : new Vector3(0, 0, MathF.Sign(p.Z));
                break;
            }

            case ColliderType.Cylinder:
            {
                var cylinder = (ColliderCylinder*)collider;
                inv = &cylinder->InvWorld;
                var p = ToLocal(inv, point);
                var radial = MathF.Sqrt((p.X * p.X) + (p.Z * p.Z));
                local = MathF.Abs(p.Y) >= radial ? new Vector3(0, MathF.Sign(p.Y), 0) : new Vector3(p.X, 0, p.Z);
                break;
            }

            case ColliderType.Sphere:
            {
                var sphere = (ColliderSphere*)collider;
                inv = &sphere->InvWorld;
                local = ToLocal(inv, point);
                break;
            }

            case ColliderType.Plane:
            case ColliderType.PlaneTwoSided:
            {
                var plane = (ColliderPlane*)collider;
                inv = &plane->InvWorld;
                local = Vector3.UnitZ;
                break;
            }

            default:
                return null;
        }

        // Normals go through the inverse-transpose: with the game's row-vector matrices that is one dot product with
        // each row of the inverse matrix.
        var n = new Vector3(Vector3.Dot(inv->Row0, local), Vector3.Dot(inv->Row1, local), Vector3.Dot(inv->Row2, local));
        var lengthSquared = n.LengthSquared();
        if (!float.IsFinite(lengthSquared) || lengthSquared < 1e-12f)
            return null;

        n /= MathF.Sqrt(lengthSquared);
        return Vector3.Dot(n, rayDirection) > 0 ? -n : n;
    }

    /// <summary>A world point in a collider's local space (game matrices are row-vector: p·M).</summary>
    private static Vector3 ToLocal(Matrix4x3* inv, Vector3 p) =>
        (inv->Row0 * p.X) + (inv->Row1 * p.Y) + (inv->Row2 * p.Z) + inv->Row3;

    /// <summary>
    /// For colliders that report no normal and no triangle, a placeholder normal pointing back along the ray would
    /// make a ball bounce straight back. Measure the real surface instead: cast two more parallel rays a few
    /// centimetres to the side and take the plane through the three hit points.
    /// </summary>
    private static SurfaceHit MeasureNormal(Vector3 origin, Vector3 direction, float maxDistance, SurfaceHit hit)
    {
        const float offset = 0.03f;
        var reference = MathF.Abs(direction.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX;
        var side1 = Vector3.Normalize(Vector3.Cross(direction, reference));
        var side2 = Vector3.Cross(direction, side1);

        if (!SidePoint(origin, direction, maxDistance, hit, side1 * offset, out var p1) ||
            !SidePoint(origin, direction, maxDistance, hit, side2 * offset, out var p2))
            return hit;

        var n = Vector3.Cross(p1 - hit.Point, p2 - hit.Point);
        if (n.LengthSquared() < 1e-10f)
            return hit;

        n = Vector3.Normalize(n);
        if (Vector3.Dot(n, direction) > 0)
            n = -n;

        return hit with { Normal = n, NormalIsGuess = false };
    }

    /// <summary>
    /// A point on the same surface next to the hit: a parallel ray moved by <paramref name="offset"/>, or by the opposite
    /// offset when that one misses (near the edge of a small collider the first side can fall off it).
    /// </summary>
    private static bool SidePoint(Vector3 origin, Vector3 direction, float maxDistance, in SurfaceHit hit, Vector3 offset, out Vector3 point)
    {
        // A side ray that lands much further than the hit went past the collider and hit something behind it; a plane
        // through that point would be nearly parallel to the ray and let the ball slip past. (A 0.5 y difference at
        // this offset means a surface within ~3.4° of the ray, so real grazing hits are still measured.)
        const float maxDistanceDifference = 0.5f;
        for (var sign = 1f; sign >= -1f; sign -= 2f)
        {
            if (NativeRaycast(origin + (offset * sign), direction, maxDistance + 1f, out var h) &&
                MathF.Abs(h.Distance - hit.Distance) <= maxDistanceDifference)
            {
                point = h.Point;
                return true;
            }
        }

        point = default;
        return false;
    }

    /// <summary>
    /// Finds the ground below (or slightly above) a position: casts straight down starting
    /// <paramref name="startAbove"/> units above it.
    /// </summary>
    public static bool FindGround(Vector3 position, out SurfaceHit hit, float startAbove = 2f, float searchDepth = 100f)
    {
        var origin = position + new Vector3(0, startAbove, 0);
        return Raycast(origin, -Vector3.UnitY, out hit, startAbove + searchDepth);
    }

    /// <summary>True if nothing in the static world blocks the straight line between two points.</summary>
    public static bool HasLineOfSight(Vector3 from, Vector3 to, float tolerance = 0.05f)
    {
        var delta = to - from;
        var dist = delta.Length();
        if (dist < 1e-4f)
            return true;

        if (!Raycast(from, delta, out var hit, dist))
            return true;

        return hit.Distance >= dist - tolerance;
    }

    public static bool TryGetCameraPosition(out Vector3 position)
    {
        position = default;
        var cam = CurrentCamera();
        if (cam == null)
            return false;
        position = cam->Position;
        return true;
    }

    /// <summary>
    /// The game keeps collision loaded in a sphere: by default 120 y around the camera (<c>w &lt; 0</c>), or a
    /// "forced" sphere (xyz = centre, w = radius) if one is set. This is purely client-side: it only decides which
    /// collision files the local resource manager reads from the game's own data files on disk.
    /// </summary>
    public static Vector4? GetStreamingSphere()
    {
        var module = Module();
        return module == null ? null : module->ForcedStreamingSphere;
    }

    /// <summary>Writes the forced streaming sphere. Refuses non-finite values (they are never written to game memory).</summary>
    public static bool SetStreamingSphere(Vector4 sphere)
    {
        var module = Module();
        if (module == null || !float.IsFinite(sphere.X) || !float.IsFinite(sphere.Y) || !float.IsFinite(sphere.Z) || !float.IsFinite(sphere.W))
            return false;
        module->ForcedStreamingSphere = sphere;
        return true;
    }

    /// <summary>Direction the camera is looking (ray through the centre of the game view).</summary>
    public static bool TryGetCameraForward(out Vector3 forward)
    {
        forward = default;
        var cam = CurrentCamera();
        if (cam == null)
            return false;

        var center = ImGuiHelpers.MainViewport.Size / 2f;
        var ray = cam->ScreenPointToRay(center);
        Vector3 dir = ray.Direction;
        if (!IsFinite(dir) || dir.LengthSquared() < 1e-8f)
            return false;
        forward = Vector3.Normalize(dir);
        return true;
    }

    /// <summary>Casts a ray from the camera through a screen position (e.g. the mouse cursor).</summary>
    public static bool RaycastFromScreen(Vector2 screenPos, out SurfaceHit hit, float maxDistance = DefaultMaxDistance)
    {
        hit = default;

        var vpPos = ImGuiHelpers.MainViewport.Pos;
        var vpSize = ImGuiHelpers.MainViewport.Size;
        if (screenPos.X < vpPos.X || screenPos.Y < vpPos.Y ||
            screenPos.X > vpPos.X + vpSize.X || screenPos.Y > vpPos.Y + vpSize.Y)
            return false;

        var cam = CurrentCamera();
        if (cam == null)
            return false;

        var ray = cam->ScreenPointToRay(screenPos - vpPos);
        return Raycast(ray.Origin, ray.Direction, out hit, maxDistance);
    }
}

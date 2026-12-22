using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using XIVGolf.Geometry;
using static XIVGolf.Windows.Palette;

namespace XIVGolf.Rendering;

/// <summary>
/// Ground helpers shared by the overlay's in-world objects: a per-frame raycast budget (every ground height and
/// line-of-sight test the overlay makes goes through it and is cached by the caller), soft contact shadows, the ground
/// under a flying ball and the fade of the tee round the player's own body.
/// </summary>
public sealed partial class Overlay
{
    /// <summary>
    /// Ground-height raycasts the overlay may make per frame (aim ribbon, walk-up ring, teeing ground, flying ball
    /// shadow). Callers cache the heights and fill them in over a few frames when the budget runs out.
    /// </summary>
    private const int GroundRaysPerFrame = 13;

    /// <summary>
    /// Line-of-sight raycasts per frame for dimming hidden parts of the aim ribbon (round-robin). With the ball's own
    /// occlusion test that makes 16 raycasts per frame at most.
    /// </summary>
    private const int SightRaysPerFrame = 2;

    private int groundRaysLeft;
    private int sightRaysLeft;

    private void ResetRaycastBudget()
    {
        groundRaysLeft = GroundRaysPerFrame;
        sightRaysLeft = SightRaysPerFrame;
    }

    /// <summary>
    /// Height of the ground under (<paramref name="x"/>, <paramref name="z"/>), searched from
    /// <paramref name="above"/> over <paramref name="refY"/> down to <paramref name="below"/> under it;
    /// <paramref name="fallback"/> if nothing is there. Returns false (and the fallback) when this frame's raycast
    /// budget is spent: the caller keeps its sample stale and asks again next frame.
    /// </summary>
    private bool SampleGround(float x, float z, float refY, float fallback, out float y, float above = 1.5f, float below = 2.5f)
    {
        y = fallback;
        if (groundRaysLeft <= 0)
            return false;

        groundRaysLeft--;
        lastSampleMaterial = 0;
        lastSampleHit = false;
        if (WorldCollision.FindGround(new Vector3(x, refY, z), out var hit, above, below) && float.IsFinite(hit.Point.Y))
        {
            y = hit.Point.Y;
            lastSampleMaterial = hit.Material;
            lastSampleHit = true;
        }

        return true;
    }

    /// <summary>Material of the ground found by the last <see cref="SampleGround"/> that made a raycast (if it hit).</summary>
    private ulong lastSampleMaterial;

    private bool lastSampleHit;

    /// <summary>Line-of-sight test from the camera within this frame's budget. False when the budget is spent.</summary>
    private bool TrySight(Vector3 camera, Vector3 point, out bool visible)
    {
        visible = true;
        if (sightRaysLeft <= 0)
            return false;

        sightRaysLeft--;
        visible = WorldCollision.HasLineOfSight(camera, point);
        return true;
    }

    /// <summary>True if <paramref name="a"/> and <paramref name="b"/> are more than <paramref name="tolerance"/> apart (or either is NaN).</summary>
    private static bool Moved(Vector3 a, Vector3 b, float tolerance) => !(Vector3.DistanceSquared(a, b) <= tolerance * tolerance);

    // ------------------------------------------------------------------ contact shadows

    private const int ShadowSegments = 20;

    /// <summary>Reused screen points of one shadow ellipse.</summary>
    private readonly Vector2[] shadowPoints = new Vector2[ShadowSegments];

    /// <summary>
    /// A soft contact shadow: three stacked dark ellipses (wide and faint to small and a little darker) lying on the
    /// plane through <paramref name="ground"/> with <paramref name="normal"/>, so the object reads as standing on it.
    /// </summary>
    private void DrawContactShadow(ImDrawListPtr dl, Vector3 ground, Vector3 normal, float radius, float alpha)
    {
        if (alpha <= 0.01f || radius <= 0f)
            return;

        if (normal.LengthSquared() < 1e-6f)
            normal = Vector3.UnitY;
        Basis(Vector3.Normalize(normal), out var t1, out var t2);
        var at = ground + (normal * 0.012f);

        if (!ShadowEllipse(dl, at, t1, t2, radius * 1.45f, Rgba(0, 0, 0, 0.14f * alpha)))
            return;
        ShadowEllipse(dl, at, t1, t2, radius * 1.1f, Rgba(0, 0, 0, 0.18f * alpha));
        ShadowEllipse(dl, at, t1, t2, radius * 0.7f, Rgba(0, 0, 0, 0.2f * alpha));
    }

    private bool ShadowEllipse(ImDrawListPtr dl, Vector3 center, Vector3 t1, Vector3 t2, float radius, uint col)
    {
        for (var k = 0; k < ShadowSegments; k++)
        {
            var a = k * MathF.Tau / ShadowSegments;
            if (!projector.Project(center + (((t1 * MathF.Cos(a)) + (t2 * MathF.Sin(a))) * radius), out shadowPoints[k]))
                return false;
        }

        dl.AddConvexPolyFilled(ref shadowPoints[0], ShadowSegments, col);
        return true;
    }

    // ------------------------------------------------------------------ flying ball shadow

    /// <summary>Ground under the ball while it has no contact (cached; re-sampled when it moves 5 cm sideways).</summary>
    private Vector3 airShadowKey = new(float.NaN);

    private float airShadowY = float.NaN;

    /// <summary>
    /// Ground height under an airborne ball, or false if unknown (nothing within 40 y below, or no sample yet).
    /// Uses at most one raycast per frame.
    /// </summary>
    private bool GroundUnderAirBall(Vector3 p, out float groundY)
    {
        var flat = new Vector3(p.X, 0, p.Z);
        if (Moved(flat, airShadowKey, 0.05f) || !(p.Y >= airShadowY))
        {
            if (SampleGround(p.X, p.Z, p.Y, float.NaN, out var y, 0.05f, 40f))
            {
                airShadowKey = flat;
                airShadowY = y;
            }
        }

        groundY = airShadowY;
        return float.IsFinite(groundY) && groundY <= p.Y + 0.05f;
    }

    // ------------------------------------------------------------------ own character fade

    // ImGui has no depth test, so the tee (mat, stripes, rim and peg) round the player's feet would be drawn over the
    // character's body. Each frame the body is approximated on screen by a vertical capsule from the projected feet to
    // the head. The tee is drawn as a fine mesh with per-vertex colours, and every vertex that lies inside the capsule
    // AND behind the feet (farther from the camera) gets a lower alpha, with a soft feather at the capsule's edge and
    // at the depth boundary. Ground in front of the feet stays at full alpha. Other ground marks are not faded.

    /// <summary>Character height (yalms) when the game object gives none.</summary>
    private const float BodyDefaultHeight = 2.1f;

    /// <summary>Radius of the body capsule, yalms.</summary>
    private const float BodyRadius = 0.28f;

    /// <summary>Width of the capsule's soft edge, as a fraction of its radius (centred on the radius).</summary>
    private const float BodyFeather = 0.4f;

    /// <summary>Alpha factor of a tee vertex deep inside the body.</summary>
    private const float BodyInsideAlpha = 0.2f;

    /// <summary>A vertex counts as behind the body when it is farther from the camera than the feet minus this, yalms.</summary>
    private const float BodyDepthMargin = 0.1f;

    /// <summary>Half the width of the soft in-front / behind boundary, yalms.</summary>
    private const float BodyDepthSoft = 0.12f;

    private bool bodyValid;
    private Vector3 bodyFeet;
    private Vector3 bodyCamera;
    private float bodyFeetDistance;

    /// <summary>The body capsule on screen: its axis (feet to head) and its radius at either end, pixels.</summary>
    private Vector2 bodyFeetScreen;

    private Vector2 bodyHeadScreen;
    private float bodyFeetRadiusPx;
    private float bodyHeadRadiusPx;

    /// <summary>Works out this frame's screen capsule of the local player's body (once per frame; no fade without a camera).</summary>
    private unsafe void UpdateBodyMask(Vector3? cameraPos)
    {
        bodyValid = false;
        var me = Plugin.ObjectTable.LocalPlayer;
        if (cameraPos is not { } camera || me == null)
            return;

        var feet = me.Position;
        var height = BodyDefaultHeight;
        var address = me.Address;
        if (address != IntPtr.Zero)
        {
            var h = ((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)address)->Height;
            if (float.IsFinite(h) && h > 0.5f)
                height = Math.Clamp(h * 1.1f, 1f, 3.5f); // a little over, for hair and hats
        }

        // The capsule's radius is measured sideways (across the view) at the feet and at the head.
        var view = new Vector3(feet.X - camera.X, 0, feet.Z - camera.Z);
        var len = view.Length();
        var away = len > 1e-3f ? view / len : Vector3.UnitZ;
        var side = new Vector3(-away.Z, 0, away.X) * BodyRadius;
        var head = feet + new Vector3(0, height, 0);
        if (!ProjectFinite(feet, out var feetS) || !ProjectFinite(head, out var headS) ||
            !ProjectFinite(feet + side, out var feetSide) || !ProjectFinite(head + side, out var headSide))
            return; // part of the body behind the camera (first person): no fade

        var feetR = Vector2.Distance(feetS, feetSide);
        var headR = Vector2.Distance(headS, headSide);
        if (!(feetR >= 1f) || !(headR >= 1f) || !float.IsFinite(feetR) || !float.IsFinite(headR))
            return;

        bodyFeet = feet;
        bodyCamera = camera;
        bodyFeetDistance = Vector3.Distance(camera, feet);
        bodyFeetScreen = feetS;
        bodyHeadScreen = headS;
        bodyFeetRadiusPx = feetR;
        bodyHeadRadiusPx = headR;
        bodyValid = true;
    }

    private bool ProjectFinite(Vector3 world, out Vector2 screen) =>
        projector.Project(world, out screen) && float.IsFinite(screen.X) && float.IsFinite(screen.Y);

    /// <summary>
    /// Alpha factor for a tee vertex at <paramref name="screen"/> (world <paramref name="world"/>): from 1 outside the
    /// body capsule or in front of the feet down to <see cref="BodyInsideAlpha"/> deep inside it and behind them.
    /// Only call while <see cref="bodyValid"/>.
    /// </summary>
    private float BodyFade(Vector2 screen, Vector3 world)
    {
        var edge = bodyFeetDistance - BodyDepthMargin;
        var behind = SmoothStep(edge - BodyDepthSoft, edge + BodyDepthSoft, Vector3.Distance(world, bodyCamera));
        if (behind <= 0f)
            return 1f;

        var axis = bodyHeadScreen - bodyFeetScreen;
        var lenSq = axis.LengthSquared();
        var t = lenSq > 1e-6f ? Math.Clamp(Vector2.Dot(screen - bodyFeetScreen, axis) / lenSq, 0f, 1f) : 0f;
        var d = Vector2.Distance(screen, bodyFeetScreen + (axis * t));
        var r = bodyFeetRadiusPx + ((bodyHeadRadiusPx - bodyFeetRadiusPx) * t);
        var inside = 1f - SmoothStep(r * (1f - (BodyFeather * 0.5f)), r * (1f + (BodyFeather * 0.5f)), d);
        return 1f - ((1f - BodyInsideAlpha) * inside * behind);
    }
}

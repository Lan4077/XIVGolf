using System;
using System.Numerics;
using Dalamud.Interface.Utility;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;

namespace XIVGolf.Rendering;

/// <summary>
/// World → screen projection using the game's view-projection matrix, read once per frame.
/// Unlike a plain WorldToScreen it clips 3D line segments against the camera near plane,
/// so lines that pass behind the camera don't smear across the screen.
/// </summary>
public sealed unsafe class Projector
{
    private const float NearW = 0.05f;

    private Matrix4x4 viewProj;
    private Vector2 viewportPos;
    private Vector2 viewportSize;

    public bool Valid { get; private set; }

    /// <summary>Call once at the start of each overlay frame.</summary>
    public bool Update()
    {
        Valid = false;
        var control = Control.Instance();
        var device = Device.Instance();
        if (control == null || device == null)
            return false;

        viewProj = control->ViewProjectionMatrix;
        viewportPos = ImGuiHelpers.MainViewport.Pos;
        viewportSize = new Vector2(device->Width, device->Height);
        Valid = viewportSize.X > 0 && viewportSize.Y > 0;
        return Valid;
    }

    public bool Project(Vector3 world, out Vector2 screen)
    {
        var clip = Vector4.Transform(new Vector4(world, 1f), viewProj);
        if (clip.W < NearW)
        {
            screen = default;
            return false;
        }

        screen = ToScreen(clip);
        return true;
    }

    public Vector2 ViewportPos => viewportPos;
    public Vector2 ViewportSize => viewportSize;

    /// <summary>
    /// Screen-space direction from the screen centre towards a world point (y down), also for points behind the
    /// camera, and whether the point is actually visible on screen.
    /// </summary>
    public void EdgeDirection(Vector3 world, out Vector2 direction, out bool onScreen)
    {
        var clip = Vector4.Transform(new Vector4(world, 1f), viewProj);
        var w = MathF.Max(MathF.Abs(clip.W), 1e-4f);
        direction = new Vector2(clip.X / w, -clip.Y / w);
        onScreen = clip.W >= NearW && MathF.Abs(direction.X) <= 1f && MathF.Abs(direction.Y) <= 1f;

        // Straight behind the camera: point down (turn around).
        if (clip.W < NearW && direction.LengthSquared() < 1e-6f)
            direction = new Vector2(0, 1);
    }

    public bool ProjectSegment(Vector3 a, Vector3 b, out Vector2 sa, out Vector2 sb)
    {
        var ca = Vector4.Transform(new Vector4(a, 1f), viewProj);
        var cb = Vector4.Transform(new Vector4(b, 1f), viewProj);

        var aBehind = ca.W < NearW;
        var bBehind = cb.W < NearW;
        if (aBehind && bBehind)
        {
            sa = sb = default;
            return false;
        }

        if (aBehind || bBehind)
        {
            // Move the hidden endpoint onto the near plane.
            var t = (NearW - ca.W) / (cb.W - ca.W);
            var clipped = Vector4.Lerp(ca, cb, t);
            if (aBehind)
                ca = clipped;
            else
                cb = clipped;
        }

        sa = ToScreen(ca);
        sb = ToScreen(cb);
        return true;
    }

    private Vector2 ToScreen(Vector4 clip)
    {
        var inv = 1f / clip.W;
        return new Vector2(
            viewportPos.X + (0.5f * viewportSize.X * ((clip.X * inv) + 1f)),
            viewportPos.Y + (0.5f * viewportSize.Y * (1f - (clip.Y * inv))));
    }
}

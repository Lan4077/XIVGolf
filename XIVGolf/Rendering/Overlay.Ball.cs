using System;
using System.IO;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using XIVGolf.Geometry;
using XIVGolf.Physics;
using XIVGolf.Surfaces;
using XIVGolf.Windows;
using static XIVGolf.Windows.Palette;

namespace XIVGolf.Rendering;

/// <summary>
/// The ball: its trail, contact shadow, debug pole and label, the flat (or textured) ball itself, the mark where a shot
/// first landed and the arrows at the screen edge pointing to the ball and the pin when they're off-screen.
/// </summary>
public sealed partial class Overlay
{
    /// <summary>Time between two trail points recorded by the ball (Ball.TrailInterval).</summary>
    private const float TrailSampleSeconds = 1f / 30f;

    /// <summary>Reused copy of the ball's trail (filled under the ball lock each frame).</summary>
    private Vector3[] trailBuffer = new Vector3[64];

    /// <summary>Copy of the ball state taken under its lock, so drawing never races the simulation.</summary>
    private readonly struct BallSnapshot
    {
        public BallState State { get; init; }
        public Vector3 Position { get; init; }
        public Vector3 Velocity { get; init; }
        public bool HasContact { get; init; }
        public Vector3 ContactNormal { get; init; }
        public SurfaceKind SurfaceKind { get; init; }
        public uint SurfaceId { get; init; }

        /// <summary>Number of trail points copied into the overlay's trail buffer (0 = no trail).</summary>
        public int TrailCount { get; init; }

        public float RollAngle { get; init; }

        /// <summary>Surface text for the debug label (only formatted when the label is drawn).</summary>
        public string Surface => HasContact
            ? Ui.Inv($"{SurfaceKind} (id {SurfaceId}), slope {Ball.SlopeDegrees(ContactNormal):F1}°")
            : "in the air";

        /// <summary>Copies the ball's state; the trail goes into <paramref name="trailBuffer"/> (grown when needed).</summary>
        public static BallSnapshot From(Ball b, bool withTrail, ref Vector3[] trailBuffer)
        {
            var count = 0;
            var trail = b.Trail;
            if (withTrail && trail.Count > 0)
            {
                count = trail.Count + 1;
                if (trailBuffer.Length < count)
                    trailBuffer = new Vector3[Math.Max(count, trailBuffer.Length * 2)];
                for (var i = 0; i < trail.Count; i++)
                    trailBuffer[i] = trail[i];
                trailBuffer[count - 1] = b.Position;
            }

            return new BallSnapshot
            {
                State = b.State,
                Position = b.Position,
                Velocity = b.Velocity,
                HasContact = b.HasContact,
                ContactNormal = b.ContactNormal,
                SurfaceKind = b.ContactSurface.Kind,
                SurfaceId = b.ContactSurface.SurfaceId,
                TrailCount = count,
                RollAngle = b.RollAngle,
            };
        }
    }

    /// <param name="camera">Null when unknown: no occlusion dimming, and the ball's on-screen size is measured along world X.</param>
    /// <param name="teePeg">The ball rests on the tee before the first stroke (from <see cref="DrawCourse"/>): draw a peg under it.</param>
    private void DrawBall(ImDrawListPtr dl, in BallSnapshot b, Vector3? playerPos, Vector3? camera, bool teePeg)
    {
        var p = b.Position;
        var r = Config.BallVisualRadius;

        var occluded = camera is { } eye && !WorldCollision.HasLineOfSight(eye, p + (b.ContactNormal * r));
        var alpha = occluded && Config.DimOccludedBall ? 0.45f : 1f;

        // Trail of the current / last shot, coloured by speed: points are sampled at a fixed interval, so a longer
        // segment is a faster ball (warm and bright), a short one a slow ball (pale).
        if (b.TrailCount > 1)
        {
            var fullSpeedLength = MathF.Max(Config.Physics.MaxLaunchSpeed * 0.75f * TrailSampleSeconds, 0.05f);
            var heat = 0f;
            for (var i = 1; i < b.TrailCount; i++)
            {
                var a = trailBuffer[i - 1];
                var c = trailBuffer[i];

                // The last segment runs to the live ball and is usually shorter than a full sample: keep the previous colour.
                if (i < b.TrailCount - 1 || i == 1)
                    heat = Math.Clamp(Vector3.Distance(a, c) / fullSpeedLength, 0f, 1f);
                Line3D(dl, a, c, TrailColor(heat, 0.55f), 1.75f + (0.75f * heat));
            }
        }

        // Aim guide while the ball waits to be hit: ring, pin notch and ribbon lying on the ground under the ball.
        if (b.State == BallState.Resting && Config.ShowAimGuide)
            DrawAimGuide(dl, p, b.HasContact ? b.ContactNormal : Vector3.UnitY, camera);

        // Soft contact shadow under the flat ball (on the ground it touches, or straight below it in the air,
        // growing fainter and wider with height). The 3D model ball is shaded by the game.
        var flatBall = !plugin.ModelBall.Showing || (Config.DebugMode && Config.ShowBallUnderModel);
        if (flatBall)
        {
            if (b.HasContact)
            {
                DrawContactShadow(dl, p - (b.ContactNormal * Config.Physics.Radius), b.ContactNormal, r * 1.25f, alpha);
            }
            else if (GroundUnderAirBall(p, out var groundY))
            {
                var height = p.Y - groundY;
                var air = Math.Clamp(1f - (height / 25f), 0f, 1f);
                DrawContactShadow(dl, new Vector3(p.X, groundY, p.Z), Vector3.UnitY, r * (1.25f + (height * 0.04f)), 0.8f * air * alpha);
            }
        }

        // Pole + head so the ball can be found from far away.
        var accent = b.State switch
        {
            BallState.Resting => Rgba(90, 230, 120, alpha),
            BallState.Rolling => Rgba(255, 200, 60, alpha),
            _ => Rgba(255, 120, 60, alpha),
        };

        var top = p + new Vector3(0, Config.BallPoleHeight, 0);
        if (Config.DebugMode && Config.ShowBallPole)
        {
            Line3D(dl, p, top, Rgba(0, 0, 0, 0.5f * alpha), 3.5f);
            Line3D(dl, p, top, accent, 1.5f);
        }

        // The ball itself: a shaded sphere whose on-screen size follows its real size (unless a 3D model stands in),
        // on a tee peg for the first stroke of a hole.
        if (projector.Project(p, out var sp))
        {
            var right = camera is { } cam ? Vector3.Cross(p - cam, Vector3.UnitY) : Vector3.Zero;
            right = right.LengthSquared() > 1e-8f ? Vector3.Normalize(right) : Vector3.UnitX;
            var rawPx = projector.Project(p + (right * r), out var edge) ? Vector2.Distance(sp, edge) : 0f;
            var px = MathF.Max(rawPx, Config.BallMinPixels);

            if (teePeg && b.State == BallState.Resting)
                DrawTeePeg(dl, p, sp, px, rawPx, r, alpha);

            if (flatBall)
            {
                var sprite = BallSkins.IsSprite(Config.BallSkin);
                if (!sprite)
                    dl.AddCircleFilled(sp + new Vector2(1, 1), px + 1.5f, Rgba(0, 0, 0, 0.6f * alpha));
                if (!DrawBallTexture(dl, sp, px, b, alpha, sprite))
                {
                    dl.AddCircleFilled(sp, px, Pack(BallWhite, alpha));
                    dl.AddCircleFilled(sp + new Vector2(px * 0.15f, px * 0.2f), px * 0.7f, Rgba(205, 205, 200, alpha));
                    dl.AddCircleFilled(sp - new Vector2(px * 0.35f, px * 0.35f), MathF.Max(px * 0.28f, 1f), Rgba(255, 255, 255, alpha));
                }
            }
        }

        if (!Config.DebugMode || !Config.ShowBallLabel || !projector.Project(top, out var st))
            return;

        var speed = b.Velocity.Length();
        var dist = playerPos is { } pp ? Ui.Inv($"{Vector3.Distance(pp, p):F1} y from you") : string.Empty;
        var label =
            $"{b.State}{(occluded ? "  (behind geometry)" : string.Empty)}\n" +
            Ui.Inv($"X {p.X:F3}   Y {p.Y:F3}   Z {p.Z:F3}\n") +
            Ui.Inv($"{speed:F2} y/s   {dist}\n") +
            b.Surface;

        DrawLabel(dl, st + Px(10, -8), label, accent, alpha);
    }

    /// <summary>Trail colour for a speed of 0..1: pale blue-white → golden yellow → hot orange.</summary>
    private static uint TrailColor(float heat, float alpha)
    {
        Vector3 rgb;
        if (heat < 0.5f)
            rgb = Vector3.Lerp(new Vector3(215, 225, 240), new Vector3(255, 222, 105), heat * 2f);
        else
            rgb = Vector3.Lerp(new Vector3(255, 222, 105), new Vector3(255, 115, 45), (heat - 0.5f) * 2f);
        return Rgba((byte)rgb.X, (byte)rgb.Y, (byte)rgb.Z, alpha);
    }

    // ------------------------------------------------------------------ custom ball texture

    private string? checkedTexturePath;
    private bool textureFileExists;
    private long textureCheckedAt;

    /// <summary>
    /// Draws the ball with the player's image. Spin mode rotates the image as the ball rolls (the image should be
    /// round with transparent corners); otherwise the image is cropped to a circle. Returns false if no texture.
    /// </summary>
    private bool DrawBallTexture(ImDrawListPtr dl, Vector2 center, float px, in BallSnapshot b, float alpha, bool sprite)
    {
        var path = BallSkins.ImagePath(Config);
        if (string.IsNullOrWhiteSpace(path))
            return false;

        // A missing file is looked for again every few seconds (it may be copied there while the game runs).
        var now = Environment.TickCount64;
        if (path != checkedTexturePath || (!textureFileExists && now - textureCheckedAt > 3000))
        {
            checkedTexturePath = path;
            textureFileExists = File.Exists(path);
            textureCheckedAt = now;
        }

        if (!textureFileExists || !Plugin.TextureProvider.GetFromFile(path).TryGetWrap(out var tex, out _))
            return false;

        var tint = Rgba(255, 255, 255, alpha);

        // The image turns the way the ball moves across the screen.
        var angle = b.RollAngle;
        if (Config.BallTextureSpin && projector.Project(b.Position + (b.Velocity * 0.1f), out var ahead) && ahead.X < center.X)
            angle = -angle;

        // Character sprites: the whole picture (keeping its shape), bigger than the ball and never cropped.
        if (sprite)
        {
            px *= Math.Clamp(Config.BallSpriteScale, 0.5f, 6f);
            px = MathF.Max(px, 10f);
            var size = tex.Size;
            var half = size.X >= size.Y
                ? new Vector2(px, px * size.Y / MathF.Max(size.X, 1f))
                : new Vector2(px * size.X / MathF.Max(size.Y, 1f), px);
            if (!Config.BallTextureSpin)
            {
                dl.AddImage(tex.Handle, center - half, center + half, Vector2.Zero, Vector2.One, tint);
                return true;
            }

            var rx = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
            var ry = new Vector2(-MathF.Sin(angle), MathF.Cos(angle));
            var hx = rx * half.X;
            var hy = ry * half.Y;
            dl.AddImageQuad(tex.Handle, center - hx - hy, center + hx - hy, center + hx + hy, center - hx + hy,
                new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1), tint);
            return true;
        }

        if (!Config.BallTextureSpin)
        {
            dl.AddImageRounded(tex.Handle, center - new Vector2(px, px), center + new Vector2(px, px), Vector2.Zero, Vector2.One, tint, px);
            return true;
        }

        var c = MathF.Cos(angle) * px;
        var s = MathF.Sin(angle) * px;
        var ax = new Vector2(c, s);   // rotated "right"
        var ay = new Vector2(-s, c);  // rotated "down"
        dl.AddImageQuad(tex.Handle,
            center - ax - ay, center + ax - ay, center + ax + ay, center - ax + ay,
            new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1), tint);
        return true;
    }

    // ------------------------------------------------------------------ landing mark

    /// <summary>How long the landing mark stays (it fades out over the last part), ms.</summary>
    private const long LandingMarkMs = 3500;

    /// <summary>Shorter carries (putts, chips that barely leave the ground) get no landing mark.</summary>
    private const float LandingMinCarry = 3f;

    /// <summary>Shot last seen in the air before its first landing (only those get a mark).</summary>
    private ShotStats? landingPendingShot;

    /// <summary>Shot whose first landing has been handled.</summary>
    private ShotStats? landingSeenShot;

    private Vector3 landingPoint;
    private uint landingTerritory;
    private long landingAt;
    private string landingLabel = string.Empty;

    /// <summary>
    /// Notices the frame a shot's carry is first known (its first landing) and remembers where it came down.
    /// Call under <c>ball.Sync</c>.
    /// </summary>
    private void TrackLanding(Ball ball)
    {
        var shot = ball.Shot;
        if (shot == null)
        {
            landingPendingShot = landingSeenShot = null;
            landingAt = 0;
            return;
        }

        if (ReferenceEquals(shot, landingSeenShot))
            return;

        if (shot.Carry is not { } carry)
        {
            // A new shot is in the air: the previous shot's mark goes away.
            landingPendingShot = shot;
            landingAt = 0;
            return;
        }

        landingSeenShot = shot;
        landingAt = 0;
        if (!ReferenceEquals(shot, landingPendingShot) || shot.InHazard || shot.Lost || shot.Holed || carry < LandingMinCarry)
            return;

        landingPoint = FindLandingPoint(ball, shot.Start, carry) - new Vector3(0, Config.Physics.Radius, 0);
        landingTerritory = ball.Territory;
        landingAt = Math.Max(Environment.TickCount64, 1);
        landingLabel = Ui.Inv($"{carry:F0} y");
    }

    /// <summary>
    /// Where the ball first came down: the point on its recent path whose horizontal distance from the start equals
    /// the carry (the ball may already have bounced on a little by the time the overlay sees it).
    /// </summary>
    private static Vector3 FindLandingPoint(Ball ball, Vector3 start, float carry)
    {
        var newer = ball.Position;
        var newerDist = HorizontalDistance(start, newer);
        var trail = ball.Trail;
        var stop = Math.Max(0, trail.Count - 90);
        for (var i = trail.Count - 1; i >= stop; i--)
        {
            var older = trail[i];
            var olderDist = HorizontalDistance(start, older);
            if (olderDist <= carry && carry <= newerDist)
            {
                var span = newerDist - olderDist;
                return span > 1e-4f ? Vector3.Lerp(older, newer, (carry - olderDist) / span) : newer;
            }

            newer = older;
            newerDist = olderDist;
        }

        return ball.Position;
    }

    /// <summary>
    /// The shot's verdict on a plate beside the ball once it rests ("CARRY 41 y · ROLL 6 y"), gold when it stopped near
    /// the pin; the same text as the shot window's, for the same 4 s.
    /// </summary>
    private void DrawVerdictPlate(ImDrawListPtr dl)
    {
        if (plugin.ShotWindow.CurrentVerdict(out var alpha) is not { } v || alpha <= 0.01f)
            return;
        if (!projector.Project(v.Position + new Vector3(0, Config.BallVisualRadius * 2f, 0), out var at))
            return;

        var scale = ImGuiHelpers.GlobalScale;
        var accent = v.NearPin ? Pack(OnLineGold, alpha) : Pack(Cream, alpha);
        DrawPlate(dl, at + new Vector2(14f * scale, -34f * scale), v.Text, accent, alpha, v.Position);
    }

    /// <summary>How long the new-lie ring pulses after a hazard or a lost ball, seconds.</summary>
    private const float NewLieSeconds = 1.4f;

    /// <summary>
    /// After a hazard or a lost ball: one ring opening out from the ball at the lie it was put back to, so the player
    /// sees where it went (the banner says "back to the last lie"). With reduced effects it doesn't grow, only fades.
    /// </summary>
    private void DrawNewLieMark(ImDrawListPtr dl)
    {
        if (plugin.Feedback.NewLieAt is not { } at)
            return;
        var age = (Environment.TickCount64 - at) / 1000f;
        if (age < 0.1f || age > NewLieSeconds)
            return; // the first frames: the ball is still being put back

        Vector3 ball;
        lock (plugin.Ball.Sync)
        {
            if (plugin.Ball.State == BallState.Flying)
                return;
            ball = plugin.Ball.Position;
        }

        var k = age / NewLieSeconds;
        var radius = Config.ReducedEffects ? 0.9f : 0.3f + (1.4f * (1f - ((1f - k) * (1f - k))));
        var alpha = 1f - k;
        var ground = ball - new Vector3(0, Config.Physics.Radius, 0);
        var scale = ImGuiHelpers.GlobalScale;
        DrawGroundRing(dl, ground, radius, 0.04f, Rgba(0, 0, 0, DarkAlpha(0.5f) * alpha), 4f * scale);
        DrawGroundRing(dl, ground, radius, 0.04f, Pack(LabelGold, alpha), 2f * scale);
    }

    /// <summary>A small ring where the shot first landed, with the carry, fading out after a few seconds.</summary>
    private void DrawLandingMark(ImDrawListPtr dl)
    {
        if (landingAt == 0 || landingTerritory != Plugin.ClientState.TerritoryType)
            return;

        var age = Environment.TickCount64 - landingAt;
        if (age >= LandingMarkMs || age < 0)
        {
            landingAt = 0;
            return;
        }

        var t = age / (float)LandingMarkMs;
        var alpha = t < 0.55f ? 1f : 1f - ((t - 0.55f) / 0.45f);
        alpha *= alpha;

        // Pops open quickly on landing, then stays put.
        var open = Math.Clamp(age / 250f, 0f, 1f);
        var radius = 0.25f + (0.3f * (1f - ((1f - open) * (1f - open))));
        var scale = ImGuiHelpers.GlobalScale;

        DrawGroundRing(dl, landingPoint, radius, 0.04f, Rgba(0, 0, 0, DarkAlpha(0.45f) * alpha), 3.5f * scale);
        DrawGroundRing(dl, landingPoint, radius, 0.04f, Rgba(255, 236, 170, 0.9f * alpha), 1.75f * scale);

        if (!projector.Project(landingPoint + new Vector3(0, 0.04f, 0), out var c))
            return;

        dl.AddCircleFilled(c, 2.5f * scale, Rgba(255, 236, 170, 0.9f * alpha), 10);
        DrawPlate(dl, c + new Vector2(10f * scale, -22f * scale), landingLabel, Pack(LabelGold, alpha), alpha);
    }

    // ------------------------------------------------------------------ off-screen arrows

    private readonly EdgeLabel ballArrowLabel = new("Ball");
    private readonly EdgeLabel pinArrowLabel = new("Pin");

    /// <summary>An off-screen arrow's label, "Ball 63 y" (just the name without a player), rebuilt only when the yalms change.</summary>
    private sealed class EdgeLabel
    {
        private readonly string name;
        private int key = int.MinValue;
        private string text = string.Empty;

        public EdgeLabel(string name) => this.name = name;

        public string Get(Vector3 target, Vector3? player)
        {
            if (player is not { } me)
                return name;

            var yalms = (int)MathF.Round(new Vector2(target.X - me.X, target.Z - me.Z).Length(), MidpointRounding.AwayFromZero);
            if (yalms != key || text.Length == 0)
            {
                key = yalms;
                text = name + " " + Ui.Yalms(yalms, 0);
            }

            return text;
        }
    }

    /// <summary>When the ball is off-screen, an arrow at the screen edge points to it, with its distance.</summary>
    private void DrawBallArrow(ImDrawListPtr dl, Vector3 ball, bool moving, Vector3? player) =>
        DrawEdgeArrow(dl, ball, moving ? Pack(LabelGold, 0.95f) : Rgba(250, 250, 250, 0.95f), ballArrowLabel, player);

    /// <summary>An arrow at the screen edge pointing to <paramref name="target"/> when it's off-screen, with its distance.</summary>
    private void DrawEdgeArrow(ImDrawListPtr dl, Vector3 target, uint fill, EdgeLabel label, Vector3? player)
    {
        projector.EdgeDirection(target, out var dir, out var onScreen);
        if (onScreen || dir.LengthSquared() < 1e-8f)
            return;

        LabelLayer(dl, true);
        DrawEdgeArrowShape(dl, dir, fill, label.Get(target, player));
        LabelLayer(dl, false);
    }

    private void DrawEdgeArrowShape(ImDrawListPtr dl, Vector2 dir, uint fill, string label)
    {
        var margin = Ui.Px(48f);
        var size = projector.ViewportSize;
        var center = projector.ViewportPos + (size * 0.5f);
        var half = (size * 0.5f) - new Vector2(margin, margin);
        var n = Vector2.Normalize(dir * size); // normalized screen units -> pixels (keeps the angle right on wide screens)
        var tx = MathF.Abs(n.X) > 1e-4f ? half.X / MathF.Abs(n.X) : float.MaxValue;
        var ty = MathF.Abs(n.Y) > 1e-4f ? half.Y / MathF.Abs(n.Y) : float.MaxValue;
        var p = center + (n * MathF.Min(tx, ty));

        // Plate text in AXIS, like the other in-world plates.
        using var font = plugin.Fonts.Caption.Push();
        var ts = ImGui.CalcTextSize(label);
        var pad = Px(6, 3);

        // Never under a plugin window (shot window, game strip, results) nor over another label: slide in towards the
        // centre until the arrow and its plate are clear of every window and every plate drawn so far.
        var reach = (p - center).Length();
        for (var step = 0; step < 80 && reach > Ui.Px(60f); step++)
        {
            var lp0 = p - (n * Ui.Px(38f)) - (ts * 0.5f);
            var arrowMin = p - new Vector2(Ui.Px(22f), Ui.Px(22f));
            var arrowMax = p + new Vector2(Ui.Px(22f), Ui.Px(22f));
            if (!Ui.OverlapsWindow(arrowMin, arrowMax) && !Ui.OverlapsWindow(lp0 - pad, lp0 + ts + pad) &&
                !OverlapsPlacedLabel(arrowMin, arrowMax) && !OverlapsPlacedLabel(lp0 - pad, lp0 + ts + pad))
                break;
            p -= n * Ui.Px(8f);
            reach -= Ui.Px(8f);
        }

        var pulse = Config.ReducedEffects ? 1f : 1f + (0.12f * MathF.Sin((float)ImGui.GetTime() * 6f));
        var perp = new Vector2(-n.Y, n.X);
        var tip = p + (n * Ui.Px(20f) * pulse);
        var b1 = p - (n * Ui.Px(6f)) + (perp * Ui.Px(13f));
        var b2 = p - (n * Ui.Px(6f)) - (perp * Ui.Px(13f));
        var o = Ui.Px(2f);

        dl.AddCircleFilled(p, Ui.Px(17f), Pack(PlateDark, 0.55f), 24);
        dl.AddTriangleFilled(tip + (n * o), b1 + (perp * o) - (n * o), b2 - (perp * o) - (n * o), Pack(PlateDark, 0.85f));
        dl.AddTriangleFilled(tip, b1, b2, fill);
        dl.AddCircleFilled(p, Ui.Px(4f), Pack(PlateDark, 0.9f), 12);

        var lp = p - (n * Ui.Px(38f)) - (ts * 0.5f);
        placedLabels.Add((lp - pad, lp + ts + pad));
        placedLabels.Add((p - new Vector2(Ui.Px(22f), Ui.Px(22f)), p + new Vector2(Ui.Px(22f), Ui.Px(22f))));
        dl.AddRectFilled(lp - pad, lp + ts + pad, Pack(PlateDark, 0.8f), Ui.Px(4f));
        dl.AddRectFilled(lp - pad, new Vector2(lp.X - pad.X + Ui.Px(3f), lp.Y + ts.Y + pad.Y), fill, Ui.Px(2f));
        dl.AddText(ImGui.GetFont(), ImGui.GetFontSize(), lp + new Vector2(Ui.Px(2f), 0f), Pack(PlateText, 1f), label);
    }
}

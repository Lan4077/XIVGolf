using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using XIVGolf.Physics;

namespace XIVGolf.Windows;

/// <summary>What the last shot did, once the ball rests: carry, roll and curve, shown on the pad and at the ball.</summary>
/// <param name="Text">"CARRY 41 y · ROLL 6 y · FADE 12%" (a putt: "ROLL 6 y").</param>
/// <param name="NearPin">The ball stopped within <see cref="ShotWindow.VerdictNearPin"/> of the pin: drawn in gold.</param>
/// <param name="Time">When the ball came to rest (ImGui time).</param>
public sealed record ShotVerdict(string Text, bool NearPin, Vector3 Position, double Time);

public sealed partial class ShotWindow
{
    /// <summary>How long the verdict stays after the ball stops, seconds (it also goes as soon as the next shot starts).</summary>
    public const double VerdictSeconds = 4.0;

    /// <summary>A shot ending this close to the pin (yalms, horizontally) gets a gold verdict.</summary>
    public const float VerdictNearPin = 3f;

    /// <summary>A curve below this (|spin|) is straight and not mentioned.</summary>
    private const float VerdictSpin = 0.05f;

    private ShotStats? verdictShot;
    private ShotVerdict? verdict;

    /// <summary>
    /// The last shot's distance for the pad's ghost (carry, or the roll of a putt), from the first shot that came to rest;
    /// null before.
    /// </summary>
    public float? LastShotDistance { get; private set; }

    /// <summary>
    /// The verdict of the shot that just ended, while it shows (4 s after the ball rests, until the next shot starts),
    /// with its fade <paramref name="alpha"/>; null otherwise. Holed, hazard and lost-ball shots get none: their banner
    /// says what happened. Safe to call from several places in a frame (the pad and the overlay).
    /// </summary>
    public ShotVerdict? CurrentVerdict(out float alpha)
    {
        alpha = 0f;
        ShotStats? shot;
        BallState state;
        Vector3 position;
        lock (plugin.Ball.Sync)
        {
            shot = plugin.Ball.Shot;
            state = plugin.Ball.State;
            position = plugin.Ball.Position;
        }

        var now = ImGui.GetTime();
        if (shot != null && shot.Finished && !ReferenceEquals(shot, verdictShot) && state is BallState.Resting or BallState.InHole)
        {
            verdictShot = shot;
            var putt = shot.LoftDegrees < 0.5f;
            var carry = putt ? 0f : MathF.Min(shot.Carry ?? shot.Total, shot.Total);
            LastShotDistance = putt ? shot.Total : carry;
            verdict = shot.Holed || shot.InHazard || shot.Lost || state != BallState.Resting
                ? null
                : new ShotVerdict(VerdictText(putt, carry, shot.Total, shot.SideSpin), NearPin(position), position, now);
        }

        if (verdict is not { } v || Input.HoldingPower || Input.PowerLocked)
            return null;

        var age = now - v.Time;
        if (age < 0 || age > VerdictSeconds)
            return null;

        alpha = (float)Math.Clamp(Math.Min(age / 0.2, (VerdictSeconds - age) / 0.6), 0, 1);
        return v;
    }

    private bool NearPin(Vector3 ball) =>
        plugin.Course.LiveHole?.Cup is { } cup && new Vector2(cup.X - ball.X, cup.Z - ball.Z).Length() <= VerdictNearPin;

    /// <summary>"CARRY 41 y · ROLL 6 y · FADE 12%", "ROLL 6 y" for a putt; the curve only when the spin wasn't straight.</summary>
    private static string VerdictText(bool putt, float carry, float total, float spin)
    {
        var roll = MathF.Max(0f, total - carry);
        var text = putt ? $"ROLL {Ui.Yalms(total, 0)}" : $"CARRY {Ui.Yalms(carry, 0)}{HudText.Separator}ROLL {Ui.Yalms(roll, 0)}";
        if (MathF.Abs(spin) >= VerdictSpin)
            text += HudText.Separator + (spin < 0 ? Ui.Inv($"DRAW {-spin * 100f:F0}%") : Ui.Inv($"FADE {spin * 100f:F0}%"));
        return text;
    }

    /// <summary>The verdict centred in the pad's lower part on a dark plate (gold near the pin), fading in and out.</summary>
    private void DrawPadVerdict(ImDrawListPtr dl, Vector2 a, Vector2 b, float scale)
    {
        if (CurrentVerdict(out var alpha) is not { } v || alpha <= 0.01f)
            return;

        using (Fonts.Caption.Push())
        {
            var size = ImGui.CalcTextSize(v.Text);
            var pos = new Vector2(((a.X + b.X) / 2f) - (size.X / 2f), b.Y - ((b.Y - a.Y) * 0.22f) - (size.Y / 2f));
            var pad = new Vector2(8f, 4f) * scale;
            dl.AddRectFilled(pos - pad, pos + size + pad, Col(0.05f, 0.05f, 0.06f, 0.85f * alpha), 4f * scale);
            var ink = v.NearPin ? new Vector4(1f, 0.82f, 0.2f, alpha) : new Vector4(0.95f, 0.95f, 0.95f, alpha);
            DrawTextInCurrentFont(dl, pos, ImGui.GetColorU32(ink), v.Text);
        }
    }
}

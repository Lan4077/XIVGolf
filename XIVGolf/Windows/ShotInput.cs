using System;

namespace XIVGolf.Windows;

/// <summary>
/// The shot's input state machine, without any drawing. With the spin picker (the default, as most golf games do it):
/// the spin is set before the shot (<see cref="PickedSpin"/>, on the club badge's ball), and one hold makes the shot:
/// power sweeps 0%..100%..0% while held, letting go hits (a release below <see cref="MinPower"/> cancels). With the
/// timed sweep: letting go locks the power, a second hold sweeps the spin from 0 through ±100%, and its release hits.
/// The putter is the club in hand whenever the launch angle is 0°; with it the pad's 0..100% only reaches
/// <see cref="ShotSettings.PutterPowerScale"/> of the normal maximum speed.
/// </summary>
public sealed class ShotInput
{
    /// <summary>Releasing below this pad power doesn't hit (an accidental click).</summary>
    public const float MinPower = 0.04f;

    private readonly Plugin plugin;

    private float powerTime;
    private float spinTime;

    public ShotInput(Plugin plugin)
    {
        this.plugin = plugin;
    }

    private Configuration Config => plugin.Configuration;

    /// <summary>The putter is the club in hand: it simply follows the launch angle (0° is the putter).</summary>
    public bool PutterActive => Config.AimLoft < 0.5f;

    /// <summary>
    /// Fraction of the normal maximum launch speed that 100% on the pad gives with the current club: 1, or
    /// <see cref="ShotSettings.PutterPowerScale"/> with the putter. The effective power = pad power × this.
    /// </summary>
    public float PowerScale => PutterActive ? Math.Clamp(Config.Shot.PutterPowerScale, 0.05f, 1f) : 1f;

    /// <summary>The pad's power 0..1 (not scaled by the club): sweeping, locked, or 0.</summary>
    public float Power { get; private set; }

    /// <summary>The spin -1 (draw, curves left) .. +1 (fade, curves right) while it sweeps; 0 otherwise.</summary>
    public float Spin { get; private set; }

    /// <summary>How spin is chosen now (the panel look has no club badge to set it on: it sweeps instead).</summary>
    public SpinControl Mode => Config.Shot.SpinMode == SpinControl.Picker && !Config.Shot.FloatingHud ? SpinControl.Sweep : Config.Shot.SpinMode;

    /// <summary>Spin is set before the shot on the picker; one hold makes the shot.</summary>
    public bool Picking => Mode == SpinControl.Picker;

    /// <summary>Picked spins this close to 0 are straight: the centre is easy to hit.</summary>
    public const float StickyCentre = 0.08f;

    private float pickedSpin;

    /// <summary>
    /// The spin set for the next shot on the picker, -1 (draw) .. +1 (fade): 5% steps, the centre sticky. Back to
    /// straight after each shot.
    /// </summary>
    public float PickedSpin
    {
        get => pickedSpin;
        set
        {
            var s = Math.Clamp(value, -1f, 1f);
            pickedSpin = MathF.Abs(s) < StickyCentre ? 0f : SnapSpin(s);
        }
    }

    private float pickedBackspin;

    /// <summary>
    /// The picker's up/down for the next shot: -1 (struck at the top: topspin, lower and rolls on) .. +1 (struck at
    /// the bottom: backspin, higher and stops sooner). Same steps and sticky centre as <see cref="PickedSpin"/>.
    /// </summary>
    public float PickedBackspin
    {
        get => pickedBackspin;
        set
        {
            var s = Math.Clamp(value, -1f, 1f);
            pickedBackspin = MathF.Abs(s) < StickyCentre ? 0f : SnapSpin(s);
        }
    }

    /// <summary>The last shot's up/down spin (see <see cref="PickedBackspin"/>).</summary>
    public float LastBackspin { get; private set; }

    /// <summary>Snaps a spin to 5% steps; under 5% is straight.</summary>
    public static float SnapSpin(float raw)
    {
        var s = MathF.Round(Math.Clamp(raw, -1f, 1f) * 20f) / 20f;
        return MathF.Abs(s) < 0.025f ? 0f : s;
    }

    /// <summary>The power marker is sweeping (first hold in progress).</summary>
    public bool HoldingPower { get; private set; }

    /// <summary>The spin marker is sweeping (the second hold, before its release hits).</summary>
    public bool HoldingSpin { get; private set; }

    /// <summary>Power has been chosen; the next hold sweeps the spin and its release hits.</summary>
    public bool PowerLocked { get; private set; }

    /// <summary>
    /// The EFFECTIVE sweeping or locked power 0..1 (fraction of the normal maximum launch speed, the value the hit
    /// uses: <see cref="Power"/> × <see cref="PowerScale"/>), 0 when neither.
    /// </summary>
    public float LivePower => HoldingPower || PowerLocked ? Power * PowerScale : 0f;

    /// <summary>Live spin while it sweeps, or the picked spin; 0 otherwise.</summary>
    public float LiveSpin => HoldingSpin ? Spin : Picking ? PickedSpin : 0f;

    // The last shot hit (presentation only: the pad's flash and its captions during the flight).

    /// <summary>When the last shot was hit (ImGui time), <see cref="double.MinValue"/> before the first.</summary>
    public double LastHitTime { get; private set; } = double.MinValue;

    /// <summary>A shot has been hit since the plugin started.</summary>
    public bool HasLastShot => LastHitTime > double.MinValue;

    /// <summary>The last shot's pad power (not scaled by the club).</summary>
    public float LastPower { get; private set; }

    public float LastSpin { get; private set; }

    /// <summary>The last shot was hit with the putter.</summary>
    public bool LastPutter { get; private set; }

    /// <summary>Sets the launch angle (degrees), keeps the saved putter flag in step and saves.</summary>
    public void SetLoft(float degrees)
    {
        Config.AimLoft = ShotWindow.NearestClubLoft(degrees); // only the four clubs' angles
        Config.Shot.Putter = PutterActive;
        Config.Save();
    }

    /// <summary>
    /// Keeps the saved putter flag in step with the launch angle, wherever it was set (buttons, slider, Ctrl+click,
    /// commands, debug): 0° takes the putter out, any angle above 0 puts it away.
    /// </summary>
    public void SyncPutterFlag()
    {
        if (Config.Shot.Putter == PutterActive)
            return;
        Config.Shot.Putter = PutterActive;
        Config.Save();
    }

    /// <summary>
    /// Advances the state machine by one frame. <paramref name="held"/>: the pad or the hold button is held and you
    /// can hit; <paramref name="dt"/>: the frame time (s); <paramref name="now"/>: the ImGui time, kept for the hit.
    /// </summary>
    public void Update(bool held, float dt, double now)
    {
        if (!PowerLocked)
        {
            if (held)
            {
                if (!HoldingPower)
                {
                    HoldingPower = true;
                    powerTime = 0;
                    plugin.Feedback.OnInputStarted();
                }

                powerTime += dt;
                Power = Ease(PowerWave(powerTime / MathF.Max(Config.Shot.PowerSweepSeconds, 0.1f)));
            }
            else if (HoldingPower)
            {
                HoldingPower = false;

                // A quick click releases at ~0% power: treat it as "cancel".
                if (Power >= MinPower)
                {
                    if (Picking)
                    {
                        // The spin was set before the shot: letting go of the power hits.
                        Spin = PickedSpin;
                        Hit(now);
                        return;
                    }

                    PowerLocked = true;
                    plugin.Feedback.OnPowerLock();
                }
                else
                    Power = 0;
            }

            return;
        }

        if (held)
        {
            if (!HoldingSpin)
            {
                HoldingSpin = true;
                spinTime = 0;
                plugin.Feedback.OnInputStarted();
            }

            spinTime += dt;
            Spin = Ease(SpinWave(spinTime / MathF.Max(Config.Shot.SpinSweepSeconds, 0.1f)));
        }
        else if (HoldingSpin)
        {
            HoldingSpin = false;

            // The pad's power is scaled to the club; the sweep itself is the same for every club. Sidespin is kept
            // as swept, putter included.
            var putter = PutterActive;
            var loft = putter ? 0f : Config.AimLoft;
            if (plugin.Shoot(loft, Power * PowerScale, Spin))
            {
                RememberShot(now);
                Reset();
            }
        }
    }

    /// <summary>
    /// Hits with the power and <see cref="Spin"/>; whatever happens, the shot in progress is over. After a hit the
    /// picked spin goes back to straight (each shot sets its own).
    /// </summary>
    private void Hit(double now)
    {
        var loft = PutterActive ? 0f : Config.AimLoft;
        var back = Picking ? PickedBackspin : 0f;
        if (plugin.Shoot(loft, Power * PowerScale, Spin, back))
        {
            RememberShot(now);
            LastBackspin = back;
            PickedSpin = 0f;
            PickedBackspin = 0f;
        }

        Reset();
    }

    /// <summary>Stops a hold in progress (you walked out of range, window closed). A locked power is kept.</summary>
    public void CancelHolds()
    {
        if (HoldingPower)
        {
            HoldingPower = false;
            Power = 0;
        }

        if (HoldingSpin)
        {
            HoldingSpin = false;
            Spin = 0;
        }
    }

    /// <summary>Drops the shot in progress, locked power included.</summary>
    public void Reset()
    {
        HoldingPower = false;
        HoldingSpin = false;
        PowerLocked = false;
        Power = 0;
        Spin = 0;
    }

    private void RememberShot(double now)
    {
        LastPower = Power;
        LastSpin = Spin;
        LastPutter = PutterActive;
        LastHitTime = now;
    }

    /// <summary>
    /// Maps an evenly moving value (-1..1) to the marker position so the marker moves slower near 0 and faster near
    /// ±1: speed = (1 - b) at 0 and (1 + b) at the ends, b = SweepEdgeBoost. Same start, end and total time.
    /// </summary>
    private float Ease(float u)
    {
        var b = Math.Clamp(Config.Shot.SweepEdgeBoost, 0f, 0.9f);
        var a = MathF.Abs(u);
        return MathF.Sign(u) * (((1f - b) * a) + (b * a * a));
    }

    /// <summary>0 → 1 → 0 → ... One unit of t = 0% to 100%.</summary>
    private static float PowerWave(float t)
    {
        var p = (t / 2f) % 1f;
        return 1f - MathF.Abs(1f - (2f * p));
    }

    /// <summary>Starts at 0, sweeps to +1, back through 0 to -1, and so on. One unit of t = one full crossing.</summary>
    private static float SpinWave(float t)
    {
        var p = ((t / 2f) + 0.25f) % 1f;
        return 1f - (4f * MathF.Abs(p - 0.5f));
    }
}

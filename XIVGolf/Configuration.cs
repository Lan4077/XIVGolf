using System;
using System.Collections.Generic;
using Dalamud.Configuration;
using XIVGolf.Course;
using XIVGolf.Physics;
using XIVGolf.Surfaces;

namespace XIVGolf;

[Serializable]
public class Configuration : IPluginConfiguration
{
    /// <summary>
    /// Config format version. 0 when the field is missing from the file, so such a config still goes through every
    /// migration; a brand-new config is created at <see cref="ConfigMigrator.CurrentVersion"/> (see <see cref="ConfigMigrator.Load"/>).
    /// </summary>
    public int Version { get; set; }

    // Physics
    public BallPhysicsSettings Physics { get; set; } = new();

    /// <summary>Per-surface behaviour (grass, sand, stone, water, ...).</summary>
    public SurfaceSettings Surfaces { get; set; } = new();

    /// <summary>While the ball moves, keep world collision loaded around it (not only around the camera).</summary>
    public bool StreamCollisionAroundBall { get; set; } = true;

    /// <summary>The ball collides with props (benches, railings, crates), not only with what blocks the camera.</summary>
    public bool BallHitsProps { get; set; } = true;

    // Shot setup (kept between sessions)
    public float AimBearing { get; set; } = 0f;
    public float AimLoft { get; set; } = 12f;
    public float AimPowerPercent { get; set; } = 30f;

    /// <summary>Emotes on golf events (hit, holed, hazard).</summary>
    public XIVGolf.Emotes.EmoteSettings Emotes { get; set; } = new();

    /// <summary>On-screen announcements, the off-screen ball arrow and sounds.</summary>
    public XIVGolf.Feedback.FeedbackSettings Feedback { get; set; } = new();

    /// <summary>Shot HUD (arcade shot mechanic).</summary>
    public ShotSettings Shot { get; set; } = new();

    // Accessibility

    /// <summary>Size of the plugin's own text (HUD windows, in-world plates), 1 = 100%, up to 2.</summary>
    public float TextScale { get; set; } = 1f;

    /// <summary>
    /// No decorative motion: flags hang still, nothing pulses, shimmers or flows, banners appear without popping. The
    /// same information shows, steady.
    /// </summary>
    public bool ReducedEffects { get; set; } = false;

    // Placement
    public bool SnapBallToGround { get; set; } = true;

    /// <summary>Game rules (penalties, cup capture speed) and editor defaults.</summary>
    public CourseSettings Course { get; set; } = new();

    /// <summary>No longer used (was the old main menu's "Play again"); kept so older config files still load.</summary>
    public string LastCoursePath { get; set; } = string.Empty;

    /// <summary>Size of the main window's pages (editor, play), unscaled; 0 = default. The menu sizes itself.</summary>
    public float MainPageWidth { get; set; }
    public float MainPageHeight { get; set; }

    /// <summary>The player's results per course (by course id). Never written into course files.</summary>
    public Dictionary<string, CourseRecord> Records { get; set; } = new();

    /// <summary>Shows the developer tabs in Settings and the debug overlays (coordinates, ball info label...).</summary>
    public bool DebugMode { get; set; } = false;

    /// <summary>Your character plays a golf swing when you hit (needs Penumbra; only you see it). Off until switched on.</summary>
    public bool GolfSwings { get; set; } = false;

    // Display
    /// <summary>Which ball: "white" (drawn), "sphene", "wuk_lamat", "visna" (sprites next to the .dll) or "custom" (<see cref="BallTexturePath"/>).</summary>
    public string BallSkin { get; set; } = BallSkins.White;

    /// <summary>Image file for the "custom" ball (png/jpg).</summary>
    public string BallTexturePath { get; set; } = string.Empty;

    /// <summary>Size of character sprites relative to the ball (they have empty margins, and a golf-ball-sized face is hard to see).</summary>
    public float BallSpriteScale { get; set; } = 2.5f;

    /// <summary>Per-model tuning (centre offset, lift, hidden parts), keyed by the model skin id.</summary>
    public Dictionary<string, ModelTuning> ModelTunings { get; set; } = new();

    /// <summary>While tuning a model: also draw the flat ball, so the model can be lined up with the real ball.</summary>
    public bool ShowBallUnderModel { get; set; } = false;

    /// <summary>Rotate the texture as the ball rolls. Needs a round image with transparent corners.</summary>
    public bool BallTextureSpin { get; set; } = false;

    public bool ShowBallLabel { get; set; } = true;
    public bool ShowTrail { get; set; } = true;
    public bool ShowAimGuide { get; set; } = true;
    public bool ShowBallPole { get; set; } = true;
    public bool DimOccludedBall { get; set; } = true;
    public bool ShowShotResultInChat { get; set; } = true;

    /// <summary>Drawn size of the ball in yalms (purely visual, the physics radius is separate).</summary>
    public float BallVisualRadius { get; set; } = 0.06f;

    /// <summary>The ball is never drawn smaller than this on screen, so it stays visible far away.</summary>
    public float BallMinPixels { get; set; } = 4f;

    public float BallPoleHeight { get; set; } = 1.2f;

    /// <summary>Stylised wind strands drifting around the player.</summary>
    public bool ShowWindStreaks { get; set; } = true;

    /// <summary>Green-reading grid between a resting ball and the cup (within 20 y).</summary>
    public bool ShowGreenGrid { get; set; } = true;

    /// <summary>How many wind strands, 0..2 (1 = default).</summary>
    public float WindStreakDensity { get; set; } = 1f;

    /// <summary>Strength of the dark outlines and shadows under the tee, aim ring and arc, 0.5..2 (1 = default).</summary>
    public float GroundMarkContrast { get; set; } = 1f;

    /// <summary>Ball, checkpoints, pin and the predicted shot on the game's minimap.</summary>
    public bool ShowMiniMapMarkers { get; set; } = true;

    // Debug
    public bool ShowGroundUnderPlayer { get; set; } = false;

    // Legacy (only read by ConfigMigrator)

    /// <summary>
    /// Pre-0.7 per-zone courses. Moved into .json course files by <see cref="ConfigMigrator"/> and then emptied (courses
    /// that could not be moved stay here and are tried again on the next start).
    /// </summary>
    public List<CourseData> Courses { get; set; } = new();

    public void Save() => Plugin.PluginInterface.SavePluginConfig(this);
}

[Serializable]
public sealed class ShotSettings
{
    /// <summary>You must stand within this distance of the ball (y) to address and hit it.</summary>
    public float AddressDistance = 3f;

    /// <summary>Seconds for the spin marker to cross the bar once (-100% to +100%), with <see cref="SpinControl.Sweep"/>.</summary>
    public float SpinSweepSeconds = 0.8f;

    /// <summary>Seconds for the power marker to go from 0% to 100% (on average; see <see cref="SweepEdgeBoost"/>).</summary>
    public float PowerSweepSeconds = 0.64f;

    /// <summary>
    /// Markers move slower near 0 and faster near the ends (±100% spin, 100% power). 0 = constant speed;
    /// 0.2 = 0.8× speed at 0 and 1.2× at the ends. The average speed (and the sweep time) stays the same.
    /// </summary>
    public float SweepEdgeBoost = 0.2f;

    /// <summary>Open the shot window automatically when you walk up to your resting ball.</summary>
    public bool AutoShowWindow = true;

    /// <summary>
    /// The shot window as separate rounded plates floating over the game (scoreboard, clubs, gauge), as golf games
    /// draw their shot HUD; false: one rectangular panel.
    /// </summary>
    public bool FloatingHud = true;

    /// <summary>
    /// The putter is the club in hand. Kept in step with the launch angle (0° is the putter, any angle above 0 puts
    /// it away); the shot window reads the angle itself.
    /// </summary>
    public bool Putter = false;

    /// <summary>
    /// With the putter, 100% on the shot pad is this fraction of the normal maximum launch speed (0.25 = a quarter),
    /// so the whole pad is usable for putts.
    /// </summary>
    public float PutterPowerScale = 0.25f;

    // Shot aids (set together by the presets in ShotAids; any other mix is "Custom").

    /// <summary>The launch arrow from the ball (the aim ring and pin notch show either way).</summary>
    public bool ShowArrow = true;

    /// <summary>
    /// Yalm marks on the power meter and the aim arrow: the distance at 25 / 50 / 75% with the club in hand (flat, no
    /// wind).
    /// </summary>
    public bool CarryMarks = true;

    /// <summary>A gold tick on the power meter (and a notch on the arrow) at the power that reaches the pin.</summary>
    public bool PinTick = false;

    /// <summary>Once the power is locked, a dashed ring on the ground where the ball would land (flat, no wind).</summary>
    public bool CarryRing = false;

    /// <summary>Click to start a sweep and click again to stop it, instead of holding the mouse button down.</summary>
    public bool ClickToToggle = false;

    /// <summary>How the spin (draw / fade) is chosen; see <see cref="SpinControl"/>.</summary>
    public SpinControl SpinMode = SpinControl.Picker;
}


/// <summary>How the shot's spin (draw / fade) is chosen.</summary>
public enum SpinControl
{
    /// <summary>
    /// Set before the shot on the club badge's ball (as most golf games do), then one hold makes the shot: hold for
    /// power, let go to hit. Floating look only (the panel uses <see cref="Sweep"/>).
    /// </summary>
    Picker,

    /// <summary>Two holds: the power, then a marker sweeping across the ball; letting go of it hits.</summary>
    Sweep,
}

/// <summary>The shot aid presets. Choosing one sets the four aid switches; any other mix shows as Custom.</summary>
public enum ShotAidPreset
{
    Arcade,
    Classic,
    Pure,
    Custom,
}

/// <summary>Swing speed presets: both sweep times at once (×1.3 / ×1 / ×0.8 of the defaults); other times are Custom.</summary>
public enum SwingSpeed
{
    Relaxed,
    Normal,
    Quick,
    Custom,
}

/// <summary>Reads and applies the shot aid and swing speed presets.</summary>
public static class ShotPresets
{
    public const float DefaultPowerSweep = 0.64f;
    public const float DefaultSpinSweep = 0.8f;

    private static (bool Arrow, bool Marks, bool Pin, bool Ring) Aids(ShotAidPreset p) => p switch
    {
        ShotAidPreset.Arcade => (true, true, true, true),
        ShotAidPreset.Classic => (true, true, false, false),
        ShotAidPreset.Pure => (false, false, false, false),
        _ => (true, true, false, false),
    };

    /// <summary>The preset the four aid switches match, or Custom.</summary>
    public static ShotAidPreset AidPreset(ShotSettings s)
    {
        foreach (var p in new[] { ShotAidPreset.Arcade, ShotAidPreset.Classic, ShotAidPreset.Pure })
        {
            if (Aids(p) == (s.ShowArrow, s.CarryMarks, s.PinTick, s.CarryRing))
                return p;
        }

        return ShotAidPreset.Custom;
    }

    public static void ApplyAids(ShotSettings s, ShotAidPreset p)
    {
        if (p == ShotAidPreset.Custom)
            return;
        (s.ShowArrow, s.CarryMarks, s.PinTick, s.CarryRing) = Aids(p);
    }

    public static float SpeedFactor(SwingSpeed speed) => speed switch
    {
        SwingSpeed.Relaxed => 1.3f,
        SwingSpeed.Quick => 0.8f,
        _ => 1f,
    };

    /// <summary>The swing speed both sweep times match (within a hundredth of a second), or Custom.</summary>
    public static SwingSpeed Speed(ShotSettings s)
    {
        foreach (var p in new[] { SwingSpeed.Relaxed, SwingSpeed.Normal, SwingSpeed.Quick })
        {
            var f = SpeedFactor(p);
            if (MathF.Abs(s.PowerSweepSeconds - (DefaultPowerSweep * f)) < 0.006f && MathF.Abs(s.SpinSweepSeconds - (DefaultSpinSweep * f)) < 0.006f)
                return p;
        }

        return SwingSpeed.Custom;
    }

    public static void ApplySpeed(ShotSettings s, SwingSpeed speed)
    {
        if (speed == SwingSpeed.Custom)
            return;
        var f = SpeedFactor(speed);
        s.PowerSweepSeconds = DefaultPowerSweep * f;
        s.SpinSweepSeconds = DefaultSpinSweep * f;
    }
}

/// <summary>The built-in ball looks.</summary>
public static class BallSkins
{
    public const string White = "white";
    public const string Sphene = "sphene";
    public const string WukLamat = "wuk_lamat";
    public const string Visna = "visna";
    public const string Custom = "custom";

    /// <summary>(id, name shown in settings, image file next to the .dll or null for the drawn ball).</summary>
    public static readonly (string Id, string Name, string? File)[] Standard =
    {
        (White, "White ball", null),
        (Sphene, "Sphene", "sphene.png"),
        (WukLamat, "Wuk Lamat", "wuk_lamat.png"),
        (Visna, "Visna", "visna.png"),
    };

    /// <summary>The image for a skin: a file next to the plugin's .dll, the custom path, or null for the drawn ball.</summary>
    public static string? ImagePath(Configuration c)
    {
        if (c.BallSkin == Custom)
            return string.IsNullOrWhiteSpace(c.BallTexturePath) ? null : c.BallTexturePath;
        foreach (var s in Standard)
        {
            if (s.Id == c.BallSkin && s.File != null)
                return System.IO.Path.Combine(Plugin.PluginInterface.AssemblyLocation.DirectoryName ?? string.Empty, s.File);
        }

        return null;
    }

    /// <summary>3D game models (see Rendering.ModelBall).</summary>
    public static bool IsModel(string skin) => XIVGolf.Rendering.ModelBall.Find(skin) != null;

    /// <summary>Character sprites are drawn whole (no circle crop) at <see cref="Configuration.BallSpriteScale"/>.</summary>
    public static bool IsSprite(string skin) => skin is Sphene or WukLamat or Visna;
}

/// <summary>Hand-tuned placement of a 3D ball model. Offsets are in yalms at Model size 1.</summary>
[Serializable]
public sealed class ModelTuning
{
    /// <summary>Find the model's centre from its bounds (the offsets below are then small corrections).</summary>
    public bool AutoCentre = true;

    /// <summary>Correction to the model's centre, relative to its origin (model axes). It rolls about this point.</summary>
    public float OffsetX;
    public float OffsetY;
    public float OffsetZ;

    /// <summary>Correction to how high the centre sits above the ground (also changes the rolling speed).</summary>
    public float Lift;

    /// <summary>Roll with the ball; off = only turn to face the direction of travel.</summary>
    public bool Roll = true;

    /// <summary>Size multiplier on top of the model's own base scale.</summary>
    public float Size = 1f;
}

using System;
using System.Collections.Generic;
using System.Linq;
using XIVGolf.Course;
using XIVGolf.Emotes;
using XIVGolf.Feedback;
using XIVGolf.Physics;
using XIVGolf.Surfaces;

namespace XIVGolf;

/// <summary>
/// Loads the plugin config and brings an older one up to date. Each step moves the config from one
/// <see cref="Configuration.Version"/> to the next; only values still at an old default are changed, the player's own
/// tuning is kept. Steps run in order, and the config is saved after each one.
/// </summary>
internal static class ConfigMigrator
{
    /// <summary>The config version this plugin writes. A fresh config starts here (no migrations to run).</summary>
    public const int CurrentVersion = 16;

    /// <summary>Configs older than this (stage 1: points and grid) hold nothing worth keeping and are replaced.</summary>
    private const int OldestMigratable = 2;

    /// <summary>
    /// The migrations, in order. Step <c>From</c> takes a config at that version to <c>From + 1</c>. The steps must be
    /// contiguous from <see cref="OldestMigratable"/> up to <see cref="CurrentVersion"/> - 1.
    /// </summary>
    private static readonly (int From, Action<Configuration> Apply)[] Steps =
    {
        (2, To3RealEmotes),
        (3, To4HazardEmote),
        (4, To5GentlerPower),
        (5, To6GameSounds),
        (6, MigrateCoursesToFiles),
        (7, To8DropPenalty),
        (8, To9PowerSweep),
        (9, To10FasterMarkers),
        (10, To11GameText),
        (11, To12BallLooks),
        (12, To13ModelTuning),
        (13, To14OzmaTuning),
        (14, To15BombfishSize),
        (15, To16CaptureAndFloor),
    };

    /// <summary>The saved config, migrated to <see cref="CurrentVersion"/>, or a fresh one on first start.</summary>
    public static Configuration Load()
    {
        // No saved config (first start): defaults at the current version, nothing to migrate (and nothing saved yet).
        var config = Plugin.PluginInterface.GetPluginConfig() as Configuration ?? NewConfig();
        if (config.Version < OldestMigratable)
        {
            config = NewConfig();
            config.Save();
        }

        EnsureSections(config);

        // Courses a previous start could not move to files stay in the config: try them again on every start.
        // (Configs before version 7 move them in their migration step below.)
        if (config.Version >= 7 && config.Courses.Count > 0)
            MigrateCoursesToFiles(config);

        foreach (var step in Steps)
        {
            if (config.Version >= CurrentVersion)
                break;
            if (config.Version != step.From)
                continue;

            step.Apply(config);
            config.Version = step.From + 1;
            config.Save();
        }

        return config;
    }

    private static Configuration NewConfig() => new() { Version = CurrentVersion };

    /// <summary>Tolerates a hand-edited or partial config (missing sections).</summary>
    private static void EnsureSections(Configuration c)
    {
        c.Physics ??= new BallPhysicsSettings();
        c.ModelTunings ??= new();
        c.BallSkin ??= BallSkins.White;
        c.Surfaces ??= new SurfaceSettings();
        c.Surfaces.Profiles ??= SurfaceProfile.Defaults();
        c.Surfaces.IdOverrides ??= new();
        c.Emotes ??= new EmoteSettings();
        c.Shot ??= new ShotSettings();
        c.Course ??= new CourseSettings();
        c.Records ??= new();
        c.Courses ??= new();
        c.Feedback ??= new FeedbackSettings();
        c.Feedback.Sounds ??= new SoundSettings();
        c.Feedback.Sounds.Events ??= SoundSettings.Defaults();

        // Events added since the config was saved get their default sound ("Off" is stored as an empty sound, not removed).
        foreach (var (e, sound) in SoundSettings.Defaults())
            c.Feedback.Sounds.Events.TryAdd(e, sound);
    }

    private static bool Near(float value, float old, float tolerance = 0.001f) => MathF.Abs(value - old) < tolerance;

    // ------------------------------------------------------------------ steps

    /// <summary>
    /// v0.5.3 (historical): real emotes became the default. Only configs from v0.5.2 pass through here; new configs
    /// use the current default (<see cref="EmoteMode.LocalOnly"/>).
    /// </summary>
    private static void To3RealEmotes(Configuration c) => c.Emotes.Mode = EmoteMode.RealEmote;

    /// <summary>v0.5.5: Fume is the default emote for water / out of bounds (was none).</summary>
    private static void To4HazardEmote(Configuration c)
    {
        if (c.Emotes.OnHazard == 0)
            c.Emotes.OnHazard = 14;
    }

    /// <summary>v0.5.6: gentler power (max 45 y/s instead of 70) and hard floor behaves like paving, not glass.</summary>
    private static void To5GentlerPower(Configuration c)
    {
        if (Near(c.Physics.MaxLaunchSpeed, 70f, 0.01f))
            c.Physics.MaxLaunchSpeed = 45f;
        if (c.Surfaces.Profiles.TryGetValue(SurfaceKind.HardFloor, out var hf)
            && Near(hf.Restitution, 0.60f) && Near(hf.BounceFriction, 0.25f) && Near(hf.RollingResistance, 0.04f))
            c.Surfaces.Profiles[SurfaceKind.HardFloor] = SurfaceProfile.Defaults()[SurfaceKind.HardFloor];
    }

    /// <summary>v0.6.1: sounds picked in game. Events still on a v0.6.0 default move to the new default.</summary>
    private static void To6GameSounds(Configuration c)
    {
        var events = c.Feedback.Sounds.Events;
        var fresh = SoundSettings.Defaults();
        foreach (var (e, old) in SoundSettings.DefaultsV060())
        {
            if (!events.TryGetValue(e, out var current) || (current.SameAs(old) && current.Layers is not { Count: > 0 }))
                events[e] = fresh[e];
        }

        if (!events.ContainsKey(SoundEvent.StrongHit))
            events[SoundEvent.StrongHit] = fresh[SoundEvent.StrongHit];
    }

    /// <summary>
    /// v0.7: courses used to be stored per zone in the config. Each one becomes a .json course file, and its best
    /// scores move to the config's records. Courses that can't be moved stay in the config and are tried again on the
    /// next start, without holding back the later migrations.
    /// </summary>
    private static void MigrateCoursesToFiles(Configuration c)
    {
        var moved = 0;
        var failed = new List<CourseData>();
        foreach (var old in c.Courses.Where(x => x?.Holes is { Count: > 0 }))
        {
            try
            {
                old.Id = Guid.NewGuid().ToString("N");
                if (string.IsNullOrWhiteSpace(old.Name) || old.Name.StartsWith("Zone ", StringComparison.Ordinal))
                    old.Name = Plugin.ZoneName(old.Territory);
                CourseIo.Save(old, CourseIo.SuggestPath(old));

                var rec = new CourseRecord { Name = old.Name };
                for (var i = 0; i < old.Holes.Count; i++)
                {
                    if (old.Holes[i]?.Best is { } best)
                        rec.BestHole[i] = best;
                }

                c.Records[old.Id] = rec;
                moved++;
            }
            catch (Exception ex)
            {
                Plugin.Log.Warning($"Could not move course '{old.Name}' to a file: {ex.Message}");
                failed.Add(old);
            }
        }

        c.Courses = failed;
        c.Save();
        if (moved > 0)
            Plugin.Log.Information($"Moved {moved} course(s) into course files.");
    }

    /// <summary>v0.7.4: drop at my feet costs +2 (it was +1 in 0.7.3) and is limited per game.</summary>
    private static void To8DropPenalty(Configuration c)
    {
        if (c.Course.DropPenalty == 1)
            c.Course.DropPenalty = 2;
    }

    /// <summary>v0.7.5: the power marker was too slow (1.2 s for 0-100%); now 0.8 s unless you changed it.</summary>
    private static void To9PowerSweep(Configuration c)
    {
        if (Near(c.Shot.PowerSweepSeconds, 1.2f))
            c.Shot.PowerSweepSeconds = 0.8f;
    }

    /// <summary>v0.7.6: both markers 25% faster (spin 1.0 -> 0.8 s, power 0.8 -> 0.64 s), unless you changed them.</summary>
    private static void To10FasterMarkers(Configuration c)
    {
        if (Near(c.Shot.SpinSweepSeconds, 1.0f))
            c.Shot.SpinSweepSeconds = 0.8f;
        if (Near(c.Shot.PowerSweepSeconds, 0.8f) || Near(c.Shot.PowerSweepSeconds, 1.2f))
            c.Shot.PowerSweepSeconds = 0.64f;
    }

    /// <summary>v0.7.7: the game's own centre-screen text (GimmickText) is the default announcement style.</summary>
    private static void To11GameText(Configuration c) => c.Feedback.Style = BannerStyle.GameText;

    /// <summary>v0.7.14: the drawn ball is half the size (0.12 -> 0.06 y), and ball looks are chosen from a list.</summary>
    private static void To12BallLooks(Configuration c)
    {
        if (Near(c.BallVisualRadius, 0.12f))
            c.BallVisualRadius = 0.06f;
        if (!string.IsNullOrWhiteSpace(c.BallTexturePath))
            c.BallSkin = BallSkins.Custom;
    }

    /// <summary>v0.7.17: the Fireball look is gone, and model tuning is now a correction on top of the automatic centre.</summary>
    private static void To13ModelTuning(Configuration c)
    {
        if (c.BallSkin == "fireball")
            c.BallSkin = BallSkins.White;
        c.ModelTunings.Clear();
    }

    /// <summary>v0.7.19: model size is per model (Bombfish starts at 1x). Ozma gets its new tuned defaults.</summary>
    private static void To14OzmaTuning(Configuration c) => c.ModelTunings.Remove("ozma");

    /// <summary>v0.7.26: Bombfish is 1.92x by default (only if its size was never changed from 1x).</summary>
    private static void To15BombfishSize(Configuration c)
    {
        if (c.ModelTunings.TryGetValue("bombfish", out var bombfish) && Near(bombfish.Size, 1f))
            bombfish.Size = 1.92f;
    }

    /// <summary>v0.8.5: cup capture 2 -> 5 y/s (1 y ~ 1 yard), and hard floor grips like rough stone, not polished rock.</summary>
    private static void To16CaptureAndFloor(Configuration c)
    {
        if (Near(c.Course.CaptureSpeed, 2f))
            c.Course.CaptureSpeed = 5f;
        if (c.Surfaces.Profiles.TryGetValue(SurfaceKind.HardFloor, out var floor)
            && Near(floor.Restitution, 0.40f) && Near(floor.BounceFriction, 0.70f) && Near(floor.RollingResistance, 0.12f))
            c.Surfaces.Profiles[SurfaceKind.HardFloor] = SurfaceProfile.Defaults()[SurfaceKind.HardFloor];
    }
}

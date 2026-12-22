using System;
using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.Sound;
using FFXIVClientStructs.FFXIV.Client.UI;
using Lumina.Data.Structs.Excel;
using Lumina.Excel;
using XIVGolf.Windows;

namespace XIVGolf.Feedback;

public enum SoundSource
{
    /// <summary>No sound.</summary>
    None,

    /// <summary>One of the 16 chat sound effects (&lt;se.1&gt; .. &lt;se.16&gt;).</summary>
    ChatSe,

    /// <summary>A sound from a vanilla .scd file in the game data (path + sound number inside the file).</summary>
    GameFile,

    /// <summary>A small sound the plugin makes itself (<see cref="BuiltInSounds"/>; <see cref="SoundRef.Path"/> is its name).</summary>
    BuiltIn,
}

public enum SoundEvent
{
    Hit,
    StrongHit,
    Landing,
    Holed,
    Water,
    OutOfBounds,
    Lost,
    Checkpoint,
    RoundStart,
    PowerLock,
    GoodShot,
    ScoreWritten,
    CourseComplete,
    OnLine,
}

[Serializable]
public sealed class SoundRef
{
    public SoundSource Source = SoundSource.None;

    /// <summary>1..16 for <see cref="SoundSource.ChatSe"/>.</summary>
    public int ChatSe = 1;

    /// <summary>Game path, e.g. "sound/zingle/Zingle_Fate_S_Clear.scd" (for <see cref="SoundSource.BuiltIn"/>: the sound's name).</summary>
    public string Path = string.Empty;

    /// <summary>Sound number inside the .scd file.</summary>
    public int Index;

    /// <summary>0..1 (game files and built-in sounds; chat sounds always play at the game's own volume).</summary>
    public float Volume = 1f;

    /// <summary>More sounds played at the same moment, mixed with this one.</summary>
    public List<SoundRef> Layers = new();

    public SoundRef Clone()
    {
        var copy = (SoundRef)MemberwiseClone();
        copy.Layers = (Layers ?? new()).Where(l => l != null).Select(l => l.Clone()).ToList();
        return copy;
    }

    /// <summary>Same sound as <paramref name="other"/>, ignoring volume and layers.</summary>
    public bool SameAs(SoundRef other) =>
        Source == other.Source &&
        (Source != SoundSource.ChatSe || ChatSe == other.ChatSe) &&
        (Source != SoundSource.GameFile || (string.Equals(Path, other.Path, StringComparison.OrdinalIgnoreCase) && Index == other.Index)) &&
        (Source != SoundSource.BuiltIn || string.Equals(Path, other.Path, StringComparison.OrdinalIgnoreCase));

    public SoundRef With(params SoundRef[] layers)
    {
        Layers.AddRange(layers);
        return this;
    }

    public static SoundRef Chat(int n) => new() { Source = SoundSource.ChatSe, ChatSe = n };

    public static SoundRef File(string path, int index = 0, float volume = 1f) =>
        new() { Source = SoundSource.GameFile, Path = path, Index = index, Volume = volume };

    public static SoundRef BuiltIn(string name, float volume = 1f) =>
        new() { Source = SoundSource.BuiltIn, Path = name, Volume = volume };

    public string Describe()
    {
        var self = Source switch
        {
            SoundSource.ChatSe => $"<se.{ChatSe}>",
            SoundSource.GameFile => $"{System.IO.Path.GetFileName(Path)} #{Index}",
            SoundSource.BuiltIn => $"{Path} (built-in)",
            _ => "(none)",
        };
        return Layers is { Count: > 0 } ? self + " + " + string.Join(" + ", Layers.Select(l => l?.Describe() ?? "(none)")) : self;
    }
}

public enum SoundPack
{
    /// <summary>The game's own sounds (the per-event table on the Sounds debug tab).</summary>
    VanillaXiv,

    /// <summary>Wii Sports golf sounds: .wav files shipped next to the plugin's .dll.</summary>
    WiiGolf,
}

/// <summary>
/// The Wii Golf pack: which of the player's .wav files (names without extension) go with which moment. Moments
/// with no file here keep the vanilla sound.
/// </summary>
public static class WiiGolfPack
{
    public static readonly IReadOnlyDictionary<SoundEvent, string[]> Events = new Dictionary<SoundEvent, string[]>
    {
        [SoundEvent.Hit] = new[] { "hit_iron" },
        [SoundEvent.StrongHit] = new[] { "swing_whoosh" },
        [SoundEvent.Landing] = new[] { "land" },
        [SoundEvent.Holed] = new[] { "cup_in", "InHoleMusic" },
        [SoundEvent.Water] = new[] { "splash" },
    };

    // Announcer / crowd cues, played on top of the events above.
    public const string NiceShot = "NiceShot";
    public const string SoClose = "NiceOn";
    public const string Cheer = "CrowdCheer";
    public const string HoleInOne = "HoleInOne";
    public const string ChipIn = "ChipIn";
    public const string LongPutt = "NiceIn";
    public const string Par = "NicePar";
    public static readonly string[] Birdie = { "Birdie", "NiceBirdie", "GoodBirdie" };
    public static readonly string[] Eagle = { "Eagle", "GreatEagle" };
    public static readonly string[] Albatross = { "DoubleEagle", "GreatDoubleEagle" };

    /// <summary>The announcer's voice lines (quieter by default, see <see cref="SoundSettings.VoiceVolume"/>).</summary>
    public static bool IsVoice(string name) =>
        name is NiceShot or SoClose or HoleInOne or ChipIn or LongPutt or Par ||
        Array.IndexOf(Birdie, name) >= 0 || Array.IndexOf(Eagle, name) >= 0 || Array.IndexOf(Albatross, name) >= 0;

    /// <summary>Every file the pack uses, for the settings check list.</summary>
    public static IEnumerable<string> AllFiles()
    {
        foreach (var files in Events.Values)
            foreach (var f in files)
                yield return f;
        foreach (var f in new[] { NiceShot, SoClose, Cheer, HoleInOne, ChipIn, LongPutt, Par })
            yield return f;
        foreach (var f in Birdie)
            yield return f;
        foreach (var f in Eagle)
            yield return f;
        foreach (var f in Albatross)
            yield return f;
    }
}

[Serializable]
public sealed class SoundSettings
{
    public bool Enabled = true;

    /// <summary>Which sounds to use. Vanilla XIV is the default.</summary>
    public SoundPack Pack = SoundPack.VanillaXiv;

    /// <summary>Volume of the Wii Golf announcer lines relative to the other sounds (they're recorded loud).</summary>
    public float VoiceVolume = 0.45f;

    /// <summary>Multiplies every game-file sound's volume.</summary>
    public float MasterVolume = 1f;

    /// <summary>The hit sound gets louder with power (quiet putts, loud drives).</summary>
    public bool HitVolumeFollowsPower = true;

    /// <summary>The "strong hit" sound plays from this power (0..1) up. It is cut when the ball first touches anything.</summary>
    public float StrongHitPower = 0.7f;

    public Dictionary<SoundEvent, SoundRef> Events = Defaults();

    private static SoundRef Ev(int n) => SoundRef.File(Ui.Inv($"sound/event/SE_Event_{n:D3}.scd"));

    /// <summary>Default sounds (chosen in game, v0.6.1).</summary>
    public static Dictionary<SoundEvent, SoundRef> Defaults() => new()
    {
        [SoundEvent.Hit] = Ev(177).With(Ev(127)),
        [SoundEvent.StrongHit] = Ev(42),
        [SoundEvent.Landing] = Ev(128),
        [SoundEvent.Holed] = Ev(104).With(Ev(154)),
        [SoundEvent.Water] = Ev(11),
        [SoundEvent.OutOfBounds] = Ev(28),
        [SoundEvent.Lost] = Ev(165),
        [SoundEvent.Checkpoint] = Ev(251),
        [SoundEvent.RoundStart] = Ev(192),
        [SoundEvent.PowerLock] = SoundRef.BuiltIn(BuiltInSounds.Tick, 0.55f),
        [SoundEvent.GoodShot] = SoundRef.BuiltIn(BuiltInSounds.Clap, 0.6f),
        [SoundEvent.ScoreWritten] = SoundRef.BuiltIn(BuiltInSounds.Pencil, 0.5f),
        [SoundEvent.CourseComplete] = SoundRef.File("sound/zingle/Zingle_Fate_S_Clear.scd"),
        [SoundEvent.OnLine] = SoundRef.BuiltIn(BuiltInSounds.Tick, 0.25f),
    };

    /// <summary>The v0.6.0 defaults, so configs still on them can be moved to the new ones.</summary>
    public static Dictionary<SoundEvent, SoundRef> DefaultsV060() => new()
    {
        [SoundEvent.Hit] = SoundRef.File("sound/vfx/SE_VFX_common.scd", 0, 0.9f),
        [SoundEvent.Landing] = new SoundRef(),
        [SoundEvent.Holed] = SoundRef.File("sound/zingle/Zingle_Fate_S_Clear.scd"),
        [SoundEvent.Water] = SoundRef.Chat(11),
        [SoundEvent.OutOfBounds] = SoundRef.Chat(10),
        [SoundEvent.Lost] = SoundRef.Chat(10),
        [SoundEvent.Checkpoint] = SoundRef.Chat(2),
        [SoundEvent.RoundStart] = SoundRef.File("sound/zingle/Zingle_Fate_S_Start.scd"),
    };

    public static string Label(SoundEvent e) => e switch
    {
        SoundEvent.Hit => "Hitting the ball",
        SoundEvent.StrongHit => "Strong hit (until it touches)",
        SoundEvent.Landing => "Ball lands (first bounce)",
        SoundEvent.Holed => "Ball drops in the hole",
        SoundEvent.Water => "Water",
        SoundEvent.OutOfBounds => "Out of bounds",
        SoundEvent.Lost => "Ball lost",
        SoundEvent.Checkpoint => "Checkpoint reached",
        SoundEvent.RoundStart => "Hole started",
        SoundEvent.PowerLock => "Power locked",
        SoundEvent.GoodShot => "Good shot or tap-in",
        SoundEvent.ScoreWritten => "Score written on the card",
        SoundEvent.CourseComplete => "Round complete",
        SoundEvent.OnLine => "Aim on line with the pin",
        _ => e.ToString(),
    };
}

/// <summary>
/// Plays vanilla game sounds on this client only (nothing is sent to the server; other players don't hear them).
/// Chat sounds use the game's own &lt;se.N&gt; function; other sounds are played from .scd files in the game data
/// through the game's sound manager.
/// </summary>
public sealed unsafe class SoundPlayer
{
    /// <summary>
    /// How long after it started a game-file sound may still be faded out. Older handles are dropped untouched: by then
    /// the sound has long ended and the game has handed its slot to other sounds.
    /// </summary>
    private const long MaxFadeHandleMs = 20_000;

    private readonly Plugin plugin;

    /// <summary>Number of sounds in each .scd file (read from its header once), -1 = file missing/unreadable.</summary>
    private readonly Dictionary<string, int> soundCounts = new(StringComparer.OrdinalIgnoreCase);

    private List<string>? gameFiles;
    private readonly Random random = new();

    public SoundPlayer(Plugin plugin)
    {
        this.plugin = plugin;
        foreach (var name in BuiltInSounds.All)
        {
            if (BuiltInSounds.Render(name) is { } samples)
                Custom.Register(BuiltInSounds.Key(name), samples);
        }
    }

    /// <summary>Plays loose .wav files for sound packs.</summary>
    public CustomSoundPlayer Custom { get; } = new();

    private bool WiiActive => Settings.Pack == SoundPack.WiiGolf;

    private bool wiiPreloaded;

    /// <summary>Every framework update: once the Wii Golf pack is in use, decode its files in the background.</summary>
    public void Tick()
    {
        if (wiiPreloaded || !Settings.Enabled || !WiiActive)
            return;
        wiiPreloaded = true;
        Custom.Preload(WiiGolfPack.AllFiles().Distinct().Select(WiiPath).ToList());
    }

    /// <summary>The Wii Golf .wav files live in the plugin's own folder, next to XIVGolf.dll.</summary>
    public static string WiiFolder => Plugin.PluginInterface.AssemblyLocation.DirectoryName ?? string.Empty;

    public string WiiPath(string name) => System.IO.Path.Combine(WiiFolder, name + ".wav");

    /// <summary>Plays one Wii Golf file by name (only when that pack is chosen). Returns what started.</summary>
    public List<Playing> PlayWii(string name, float volumeScale = 1f, bool evenIfNotChosen = false)
    {
        var started = new List<Playing>();
        if (!Settings.Enabled || !(WiiActive || evenIfNotChosen))
            return started;
        var voice = WiiGolfPack.IsVoice(name) ? Math.Clamp(Settings.VoiceVolume, 0f, 1f) : 1f;
        if (Custom.Play(WiiPath(name), Settings.MasterVolume * volumeScale * voice) is { } h)
            started.Add(new Playing(0, 0, 0, h));
        return started;
    }

    /// <summary>Plays one of several Wii Golf files at random (e.g. "Birdie" / "Nice birdie" / "Good birdie").</summary>
    public void PlayWiiAny(string[] names)
    {
        if (names.Length > 0)
            PlayWii(names[random.Next(names.Length)]);
    }

    /// <summary>The Wii Golf pack is chosen (announcer cues only play then).</summary>
    public bool WiiSounds => Settings.Enabled && WiiActive;

    private SoundSettings Settings => plugin.Configuration.Feedback.Sounds;

    /// <summary>
    /// A sound that was started, so it can be faded out early: a game-file sound (its SoundData slot, file, sound
    /// number and start time) or a .wav from a sound pack (<see cref="Custom"/>). A game-file handle is only a weak
    /// reference, see <see cref="FadeOut"/>.
    /// </summary>
    public readonly record struct Playing(nint Data, nint Resource, uint Number, CustomSoundPlayer.Handle? Custom = null, long StartedMs = 0);

    /// <summary>Plays the sound for a moment in the chosen pack, or in <paramref name="pack"/> (the settings' Test buttons).</summary>
    public List<Playing> Play(SoundEvent e, float volumeScale = 1f, SoundPack? pack = null)
    {
        if (!Settings.Enabled)
            return new();

        // Wii Golf pack: its files for this moment; moments it has no sound for keep the vanilla one.
        var wii = pack is { } p ? p == SoundPack.WiiGolf : WiiActive;
        if (wii && WiiGolfPack.Events.TryGetValue(e, out var files))
        {
            var started = new List<Playing>();
            foreach (var f in files)
                started.AddRange(PlayWii(f, volumeScale, evenIfNotChosen: pack != null));
            if (started.Count > 0)
                return started;
            // None of the pack's files for this moment could be played: fall back to the vanilla sound.
        }

        // A hand-edited config can hold "null" for an event: treat it as no sound.
        if (!Settings.Events.TryGetValue(e, out var sound) || sound == null)
            return new();
        return Play(sound, volumeScale);
    }

    /// <summary>
    /// Plays a sound (and its mixed-in layers) now. Must be called on the game's main thread (framework update or
    /// UI draw). Returns the game-file sounds that started, for <see cref="FadeOut"/>.
    /// </summary>
    public List<Playing> Play(SoundRef sound, float volumeScale = 1f)
    {
        var started = new List<Playing>();
        PlayOne(sound, volumeScale, started);
        if (sound.Layers != null)
        {
            foreach (var layer in sound.Layers)
            {
                if (layer != null)
                    PlayOne(layer, volumeScale, started);
            }
        }

        return started;
    }

    private void PlayOne(SoundRef sound, float volumeScale, List<Playing> started)
    {
        try
        {
            switch (sound.Source)
            {
                case SoundSource.ChatSe:
                    UIGlobals.PlayChatSoundEffect((uint)Math.Clamp(sound.ChatSe, 1, 16));
                    break;

                case SoundSource.GameFile:
                    if (PlayFile(sound.Path, sound.Index, sound.Volume * Settings.MasterVolume * volumeScale) is { } p)
                        started.Add(p);
                    break;

                case SoundSource.BuiltIn:
                    if (Custom.Play(BuiltInSounds.Key(sound.Path), sound.Volume * Settings.MasterVolume * volumeScale) is { } h)
                        started.Add(new Playing(0, 0, 0, h));
                    break;
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning($"Sound {sound.Describe()} failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Fades out sounds started by <see cref="Play(SoundRef, float)"/>, and forgets them.
    ///
    /// Game-file sounds are played with auto-release: when one ends, the game takes its SoundData slot back and may
    /// give it to any other sound, so after that the handle no longer belongs to us. The slot is part of the sound
    /// manager's fixed pool (it is never freed), so a slot is only touched while the manager exists, the handle is
    /// recent, and the slot is still active with the same file and sound number; otherwise it is left alone.
    /// </summary>
    public void FadeOut(List<Playing> sounds, uint fadeMs = 80)
    {
        var manager = SoundManager.Instance();
        var now = Environment.TickCount64;
        foreach (var p in sounds)
        {
            if (p.Custom != null)
            {
                Custom.Stop(p.Custom);
                continue;
            }

            if (p.Data == 0 || manager == null || now - p.StartedMs > MaxFadeHandleMs)
                continue;

            try
            {
                var data = (SoundData*)p.Data;
                var iface = (ISoundData*)data;
                if (!iface->IsActive || (nint)data->SoundResourceHandle != p.Resource || data->SoundNumber != p.Number)
                    continue; // finished already, or the slot now holds another sound
                iface->SetVolume(0f, fadeMs);
            }
            catch (Exception ex)
            {
                Plugin.Log.Debug($"Fade out failed: {ex.Message}");
            }
        }

        sounds.Clear();
    }

    private Playing? PlayFile(string path, int index, float volume)
    {
        var count = SoundCount(path);
        if (count <= 0 || index < 0 || index >= count || volume <= 0.001f)
            return null; // missing file or a sound number the file doesn't have: never hand the game a bad index

        var manager = SoundManager.Instance();
        if (manager == null)
            return null;

        var data = manager->PlaySound(
            path,
            Math.Clamp(volume, 0f, 1f),
            0,              // fade in
            0f, 0f, 0f,     // position (not positional)
            1f,             // speed
            0,
            (uint)index,
            true,           // release automatically when done
            SoundVolumeCategory.Player,
            false,
            -1,
            false,
            false,
            false,          // not positional
            false);

        return data == null ? null : new Playing((nint)data, (nint)data->SoundResourceHandle, data->SoundNumber, null, Environment.TickCount64);
    }

    /// <summary>How many sounds the .scd file holds (0 or less = not usable).</summary>
    public int SoundCount(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return -1;
        if (soundCounts.TryGetValue(path, out var cached))
            return cached;

        var count = -1;
        try
        {
            if (Plugin.DataManager.FileExists(path))
            {
                var data = Plugin.DataManager.GetFile(path)?.Data;

                // SCD: "SEDBSSCF" magic, 0x30-byte header, then the offsets header starting with the sound count.
                if (data is { Length: > 0x40 } && data[0] == (byte)'S' && data[1] == (byte)'E' && data[2] == (byte)'D' && data[3] == (byte)'B')
                {
                    var headerSize = BitConverter.ToInt16(data, 0x0E); // always 0x30 in practice
                    if (headerSize > 0 && headerSize + 2 <= data.Length)
                        count = BitConverter.ToInt16(data, headerSize);
                }
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Debug($"Could not read {path}: {ex.Message}");
        }

        soundCounts[path] = count;
        return count;
    }

    /// <summary>Vanilla sound files for the sound browser: the game's SE sheet plus a few shared sound banks.</summary>
    public IReadOnlyList<string> GameFiles
    {
        get
        {
            if (gameFiles != null)
                return gameFiles;

            var list = new List<string>
            {
                "sound/system/SE_UI.scd",
                "sound/vfx/SE_VFX_common.scd",
                "sound/zingle/Zingle_Fate_S_Start.scd",
                "sound/zingle/Zingle_Fate_S_Clear.scd",
            };

            try
            {
                var sheet = Plugin.DataManager.GetExcelSheet<RawRow>(name: "SE");
                foreach (var row in sheet)
                {
                    for (var c = 0; c < row.Columns.Count; c++)
                    {
                        if (row.Columns[c].Type != ExcelColumnDataType.String)
                            continue;
                        var p = row.ReadStringColumn(c).ExtractText();
                        if (!string.IsNullOrWhiteSpace(p) && p.EndsWith(".scd", StringComparison.OrdinalIgnoreCase))
                            list.Add("sound/" + p);
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.Warning($"Could not read the SE sheet: {ex.Message}");
            }

            gameFiles = list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return gameFiles;
        }
    }
}

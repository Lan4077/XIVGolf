using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using XIVGolf.Feedback;

namespace XIVGolf.Windows;

public sealed partial class SettingsWindow
{
    /// <summary>What the sound browser has selected (assign it to an event with "Use"); nothing until a sound is picked.</summary>
    private SoundRef browserSound = new();

    private string soundFilter = string.Empty;
    private bool browseFiles = true;

    /// <summary>Game sound files matching <see cref="soundFilter"/>, and the filter / file list they were built from.</summary>
    private readonly List<string> soundMatches = new();

    private string? soundMatchesFilter;
    private IReadOnlyList<string>? soundMatchesSource;

    /// <summary>Files the Wii Golf pack uses (fixed list), and which of them were missing at the last check.</summary>
    private List<string>? wiiFiles;

    private readonly List<string> wiiMissing = new();
    private long wiiCheckedAt;

    /// <summary>The sound pack's Test button plays these in turn, one per press, and names the one it played.</summary>
    private static readonly (SoundEvent Event, string Caption)[] PackTestSounds =
    {
        (SoundEvent.Hit, "Hit"),
        (SoundEvent.StrongHit, "Strong hit"),
        (SoundEvent.Landing, "Landing"),
        (SoundEvent.Holed, "Holed"),
        (SoundEvent.Water, "Water"),
        (SoundEvent.OutOfBounds, "Out of bounds"),
        (SoundEvent.Lost, "Ball lost"),
        (SoundEvent.Checkpoint, "Checkpoint"),
        (SoundEvent.RoundStart, "Hole start"),
        (SoundEvent.PowerLock, "Power lock"),
    };

    /// <summary>The Wii pack's "Test voice" button plays these announcer lines in turn, one per press.</summary>
    private static readonly (string File, string Caption)[] VoiceTestLines =
    {
        (WiiGolfPack.NiceShot, "Nice shot"),
        (WiiGolfPack.SoClose, "Nice on"),
        (WiiGolfPack.LongPutt, "Nice in"),
        (WiiGolfPack.ChipIn, "Chip-in"),
        (WiiGolfPack.Par, "Par"),
        (WiiGolfPack.Birdie[0], "Birdie"),
        (WiiGolfPack.Birdie[1], "Nice birdie"),
        (WiiGolfPack.Birdie[2], "Good birdie"),
        (WiiGolfPack.Eagle[0], "Eagle"),
        (WiiGolfPack.Eagle[1], "Great eagle"),
        (WiiGolfPack.Albatross[0], "Double eagle"),
        (WiiGolfPack.Albatross[1], "Great double eagle"),
        (WiiGolfPack.HoleInOne, "Hole in one"),
    };

    /// <summary>How long the caption naming the test sound stays next to its button.</summary>
    private const double TestCaptionSeconds = 4.0;

    /// <summary>Index of the next test sound / voice line, and the voice line the last press played (shown for a few seconds).</summary>
    private int packTestNext;
    private int voiceTestNext;
    private string? voiceTestCaption;
    private double voiceTestAt = double.MinValue;

    /// <summary>Visuals tab: centre-screen announcements.</summary>
    private void DrawOnScreenTextSettings()
    {
        var f = Config.Feedback;
        var changed = false;

        Ui.Section("On-screen text");
        if (CheckRow("Announcements", "banners", ref f.ShowBanners, string.Empty))
            Config.Save();
        using (ImRaii.PushIndent(ChildIndent))
        using (ImRaii.Disabled(!f.ShowBanners))
        {
            Label("Style");
            if (ImGui.RadioButton("Plugin text##bannerPlugin", f.Style == BannerStyle.Plugin))
            {
                f.Style = BannerStyle.Plugin;
                changed = true;
            }

            ImGui.SameLine();
            if (ImGui.RadioButton("Game text##bannerGame", f.Style == BannerStyle.GameText))
            {
                f.Style = BannerStyle.GameText;
                changed = true;
            }

            Note(f.Style == BannerStyle.Plugin
                ? string.Empty
                : "Uses the game's own screen text.");

            if (CheckRow("Good shots", "goodShots", ref f.AnnounceGoodShots, "Shots that stop near the pin."))

                Config.Save();

            // Size and height only apply to the plugin's own text; the game places its text itself.
            if (f.Style == BannerStyle.Plugin)
            {
                changed |= SliderRow("Size", "bannerScale", ref f.BannerScale, 0.5f, 2f, "%.2fx", string.Empty);
                var height = f.BannerHeight * 100f;
                if (SliderRow("Height on screen", "bannerHeight", ref height, 10f, 80f, "%.0f%%", "0% is the top."))
                {
                    f.BannerHeight = height / 100f;
                    changed = true;
                }
            }

            Label(string.Empty);
            if (ImGui.Button("Show a sample##banner"))
                plugin.Feedback.Banners.Show(HudText.BannerScore(2, 3), "Chip-in!" + HudText.BannerSeparator + "Hole 1" + HudText.BannerSeparator + "2 strokes", Reactions.Gold, Tier.Score);
        }

        if (changed)
            Config.Save();
    }

    /// <summary>Visuals tab: screen-edge arrows to the ball and the pin.</summary>
    private void DrawArrowSettings()
    {
        var f = Config.Feedback;

        Ui.Section("Arrows");
        if (CheckRow("Ball off-screen", "ballArrow", ref f.ShowBallArrow, string.Empty))
            Config.Save();
        using (ImRaii.PushIndent(ChildIndent))
        using (ImRaii.Disabled(!f.ShowBallArrow))
            if (CheckRow("Only in a game", "ballArrowRound", ref f.BallArrowOnlyInRound, string.Empty))
                Config.Save();
        if (CheckRow("Pin off-screen", "pinArrow", ref f.ShowPinArrow, string.Empty))
            Config.Save();
    }

    /// <summary>Audio tab: on/off, volume and the sound pack.</summary>
    private void DrawSoundSettings()
    {
        var s = Config.Feedback.Sounds;
        var changed = false;

        Ui.Section("Sounds");
        if (CheckRow("Sounds (clientside)", "soundOn", ref s.Enabled, string.Empty))
            Config.Save();
        using (ImRaii.PushIndent(ChildIndent))
        using (ImRaii.Disabled(!s.Enabled))
        {
            var volume = s.MasterVolume * 100f;
            if (SliderRow("Volume", "soundMaster", ref volume, 0f, 100f, "%.0f%%", string.Empty))
            {
                s.MasterVolume = volume / 100f;
                changed = true;
            }

            if (CheckRow("Louder big hits", "hitVolume", ref s.HitVolumeFollowsPower, string.Empty))

                Config.Save();
            changed |= DrawSoundPackSettings(s);
        }

        if (changed)
            Config.Save();
    }

    /// <summary>Plays the next of <see cref="PackTestSounds"/> in <paramref name="pack"/>.</summary>
    private void PackTestButton(SoundPack pack, string label)
    {
        if (!ImGui.Button(label))
            return;
        var e = PackTestSounds[packTestNext % PackTestSounds.Length].Event;
        packTestNext = (packTestNext + 1) % PackTestSounds.Length;
        plugin.Feedback.Sounds.Play(e, pack: pack);
    }

    /// <summary>Sound pack: vanilla game sounds (default) or Wii Golf .wav files from a folder.</summary>
    private bool DrawSoundPackSettings(SoundSettings s)
    {
        var changed = false;
        Label("Sound pack");
        if (ImGui.RadioButton("Game sounds##packVanilla", s.Pack == SoundPack.VanillaXiv))
        {
            s.Pack = SoundPack.VanillaXiv;
            changed = true;
        }

        ImGui.SameLine();
        if (ImGui.RadioButton("Wii Golf##packWii", s.Pack == SoundPack.WiiGolf))
        {
            s.Pack = SoundPack.WiiGolf;
            changed = true;
        }

        // One Test, on its own row under the choice: plays the chosen pack.
        ImGui.SetCursorPosX(controlX);
        PackTestButton(s.Pack, "Test sounds##packTest");

        if (s.Pack != SoundPack.WiiGolf)
            return changed;

        using var indent = ImRaii.PushIndent(ChildIndent);
        var voice = s.VoiceVolume * 100f;
        if (SliderRow("Announcer", "wiiVoice", ref voice, 0f, 100f, "%.0f%%", string.Empty))
        {
            s.VoiceVolume = voice / 100f;
            changed = true;
        }

        // Which files the pack uses, and whether each one is there and readable.
        var sounds = plugin.Feedback.Sounds;
        var names = wiiFiles ??= WiiGolfPack.AllFiles().Distinct().ToList();

        // Only check that the files exist (decoding happens when a sound first plays), and only every couple of
        // seconds rather than every frame, so the page stays smooth.
        var now = Environment.TickCount64;
        if (wiiCheckedAt == 0 || now - wiiCheckedAt > 2000)
        {
            wiiCheckedAt = now;
            wiiMissing.Clear();
            foreach (var n in names)
            {
                if (!System.IO.File.Exists(sounds.WiiPath(n)))
                    wiiMissing.Add(n);
            }
        }

        var found = names.Count - wiiMissing.Count;
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(found == names.Count ? Ui.Good : Ui.Bad, $"{found} of {names.Count} files found.");
        ImGui.SameLine();
        if (ImGui.Button("Test voice##wiiTest"))
        {
            var (file, caption) = VoiceTestLines[voiceTestNext % VoiceTestLines.Length];
            voiceTestNext = (voiceTestNext + 1) % VoiceTestLines.Length;
            sounds.PlayWii(file);
            voiceTestCaption = wiiMissing.Contains(file) ? caption + " (missing)" : caption;
            voiceTestAt = ImGui.GetTime();
        }

        TestCaption(voiceTestCaption, voiceTestAt);

        if (found < names.Count && ImGui.TreeNode("Missing##wiiMissing"))
        {
            foreach (var n in wiiMissing)
                ImGui.TextColored(Ui.Bad, n + ".wav");
            ImGui.TreePop();
        }

        return changed;
    }

    /// <summary>A small grey caption after a Test button naming what it just played, for a few seconds after the press.</summary>
    private static void TestCaption(string? caption, double playedAt)
    {
        if (caption == null || ImGui.GetTime() - playedAt > TestCaptionSeconds)
            return;
        ImGui.SameLine();
        ImGui.TextDisabled(caption);
    }

    /// <summary>Debug "Sounds" tab: the sound for each event, and the sound browser.</summary>
    private void DrawSoundsDebugTab()
    {
        var s = Config.Feedback.Sounds;
        var changed = false;
        Ui.Section("Event sounds");
        ImGui.TextColored(Ui.Dim, "Game sounds. Only you hear them.");
        ImGui.SetNextItemWidth(ItemWidth);
        var strong = s.StrongHitPower * 100f;
        if (ImGui.SliderFloat("\"Strong hit\" sound from power##strongHit", ref strong, 0f, 100f, "%.0f%%"))
        {
            s.StrongHitPower = strong / 100f;
            changed = true;
        }

        using (var table = ImRaii.Table("##soundEvents", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
        {
            if (table.Success)
            {
                ImGui.TableSetupColumn("Event", ImGuiTableColumnFlags.WidthFixed, Ui.Px(170f));
                ImGui.TableSetupColumn("Sound");
                ImGui.TableSetupColumn("##actions", ImGuiTableColumnFlags.WidthFixed, Ui.Px(190f));

                var hasBrowserSound = browserSound.Source != SoundSource.None;
                foreach (var e in Enum.GetValues<SoundEvent>())
                {
                    if (e == SoundEvent.OnLine)
                        continue; // the "on line" aid is gone; its sound is never played
                    if (!s.Events.TryGetValue(e, out var sound))
                        s.Events[e] = sound = SoundSettings.Defaults()[e];

                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(SoundSettings.Label(e));
                    ImGui.TableNextColumn();
                    ImGui.TextColored(sound.Source == SoundSource.None ? Ui.Dim : Ui.Good, ShortSoundName(sound));
                    ImGui.TableNextColumn();
                    if (Ui.SmallButton($"Play##p{e}"))
                        plugin.Feedback.Sounds.Play(sound);
                    // "Use" and "+Mix" need a sound picked in the browser below.
                    ImGui.SameLine(); // before the group: a group starts where the cursor is
                    using (ImRaii.Disabled(!hasBrowserSound))
                    {
                        if (Ui.SmallButton($"Use##u{e}"))
                        {
                            s.Events[e] = browserSound.Clone();
                            changed = true;
                        }

                        ImGui.SameLine();
                        if (Ui.SmallButton($"+Mix##m{e}"))
                        {
                            if (sound.Source == SoundSource.None)
                                s.Events[e] = browserSound.Clone();
                            else
                                (sound.Layers ??= new()).Add(browserSound.Clone());
                            changed = true;
                        }

                    }

                    // "Off" is shown selected (gold) while the event has no sound.
                    ImGui.SameLine();
                    var isOff = sound.Source == SoundSource.None && sound.Layers is not { Count: > 0 };
                    if (Ui.SelectableButton($"Off##o{e}", isOff, small: true) && !isOff)
                    {
                        s.Events[e] = new SoundRef();
                        changed = true;
                    }
                }
            }
        }

        if (Ui.SmallButton("Reset all sounds to defaults"))
        {
            s.Events = SoundSettings.Defaults();
            changed = true;
        }

        DrawSoundBrowser();

        if (changed)
            Config.Save();
    }

    private void DrawSoundBrowser()
    {
        ImGui.Spacing();
        Ui.Section("Sound browser");
        ImGui.TextColored(Ui.Dim, "Pick a sound, press Play to listen, then press \"Use\" next to an event above.");

        if (ImGui.RadioButton("Game sound files##sbFiles", browseFiles))
            browseFiles = true;
        ImGui.SameLine();
        if (ImGui.RadioButton("Chat sounds <se.1>-<se.16>##sbChat", !browseFiles))
            browseFiles = false;

        var sounds = plugin.Feedback.Sounds;

        if (!browseFiles)
        {
            for (var i = 1; i <= 16; i++)
            {
                if (i != 1 && i != 9)
                    ImGui.SameLine();
                var selected = browserSound.Source == SoundSource.ChatSe && browserSound.ChatSe == i;
                if (Ui.SelectableButton($"se.{i}##se{i}", selected, new Vector2(Ui.Px(52f), 0)))
                {
                    browserSound = SoundRef.Chat(i);
                    sounds.Play(browserSound);
                }
            }

            ImGui.TextUnformatted($"Selected: {ShortSoundName(browserSound)}");
            return;
        }

        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##soundFilter", "filter (e.g. zingle, event, ui)...", ref soundFilter, 80);

        using (var child = ImRaii.Child("##soundFiles", new Vector2(-1, Ui.Px(150f)), true))
        {
            if (child.Success)
                DrawSoundFileList(SoundMatches(sounds.GameFiles));
        }

        if (browserSound.Source != SoundSource.GameFile)
        {
            ImGui.TextColored(Ui.Dim, "Select a file above.");
            return;
        }

        var count = sounds.SoundCount(browserSound.Path);
        if (count <= 0)
        {
            ImGui.TextColored(Ui.Bad, $"{browserSound.Path}: not found or not a sound file.");
            return;
        }

        ImGui.TextUnformatted($"{browserSound.Path}  ({count} sound{(count == 1 ? string.Empty : "s")})");

        var index = Math.Clamp(browserSound.Index, 0, count - 1);
        if (ImGui.Button("<##sbPrev") && index > 0)
        {
            index--;
            browserSound.Index = index;
            sounds.Play(browserSound);
        }

        ImGui.SameLine();
        ImGui.SetNextItemWidth(Ui.Px(120f));
        if (ImGui.InputInt("##sbIndex", ref index))
            index = Math.Clamp(index, 0, count - 1);
        browserSound.Index = index;

        ImGui.SameLine();
        if (ImGui.Button(">##sbNext") && index < count - 1)
        {
            browserSound.Index = index + 1;
            sounds.Play(browserSound);
        }

        ImGui.SameLine();
        using (ImRaii.PushColor(ImGuiCol.Button, new Vector4(0.2f, 0.5f, 0.25f, 1f)))
        {
            if (ImGui.Button("Play##sbPlay"))
                sounds.Play(browserSound);
        }

        ImGui.SameLine();
        ImGui.SetNextItemWidth(Ui.Px(120f));
        var browserVolume = browserSound.Volume * 100f;
        if (ImGui.SliderFloat("Volume##sbVolume", ref browserVolume, 5f, 100f, "%.0f%%"))
            browserSound.Volume = browserVolume / 100f;
        ImGui.TextColored(Ui.Dim, "\"<\" and \">\" step through the file and play each sound.");
    }

    /// <summary>The sound browser's file list: only the visible rows are drawn (list clipper).</summary>
    private void DrawSoundFileList(List<string> files)
    {
        using var selection = Ui.PushSelectionColors();
        var clipper = ImGui.ImGuiListClipper();
        clipper.Begin(files.Count, ImGui.GetTextLineHeightWithSpacing());
        while (clipper.Step())
        {
            for (var i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
            {
                if (i < 0 || i >= files.Count)
                    continue;

                var path = files[i];
                var selected = browserSound.Source == SoundSource.GameFile &&
                               string.Equals(browserSound.Path, path, StringComparison.OrdinalIgnoreCase);
                if (ImGui.Selectable(path, selected))
                    browserSound = SoundRef.File(path);
            }
        }

        clipper.End();
        clipper.Destroy();
    }

    /// <summary>The game sound files containing <see cref="soundFilter"/>, rebuilt only when the filter or the file list changes.</summary>
    private List<string> SoundMatches(IReadOnlyList<string> files)
    {
        if (ReferenceEquals(soundMatchesSource, files) && string.Equals(soundMatchesFilter, soundFilter, StringComparison.Ordinal))
            return soundMatches;

        soundMatchesSource = files;
        soundMatchesFilter = soundFilter;
        soundMatches.Clear();
        foreach (var path in files)
        {
            if (soundFilter.Length == 0 || path.Contains(soundFilter, StringComparison.OrdinalIgnoreCase))
                soundMatches.Add(path);
        }

        return soundMatches;
    }

    /// <summary>
    /// A short readable name for a sound and the sounds mixed into it: "Event_177 #0 + 127 #0" for
    /// "sound/event/SE_Event_177.scd" #0 mixed with "sound/event/SE_Event_127.scd" #0. The full paths are in
    /// <see cref="FullSoundName"/>.
    /// </summary>
    private static string ShortSoundName(SoundRef sound)
    {
        var first = ShortPart(sound);
        if (sound.Layers is not { Count: > 0 })
            return first;

        var sb = new System.Text.StringBuilder(first);
        var firstStem = sound.Source == SoundSource.GameFile ? FileStem(sound.Path) : null;
        foreach (var layer in sound.Layers)
        {
            if (layer == null)
                continue;
            sb.Append(" + ");

            // A layer from the same family of files ("Event_127" after "Event_177") drops the shared prefix.
            if (firstStem != null && layer.Source == SoundSource.GameFile)
            {
                var stem = FileStem(layer.Path);
                var cut = firstStem.LastIndexOf('_');
                if (cut > 0 && stem.Length > cut + 1 && stem.StartsWith(firstStem[..(cut + 1)], StringComparison.OrdinalIgnoreCase))
                {
                    sb.Append(stem[(cut + 1)..]).Append(" #").Append(layer.Index);
                    continue;
                }
            }

            sb.Append(ShortPart(layer));
        }

        return sb.ToString();
    }

    /// <summary>One sound (layers ignored): "Event_177 #0", "&lt;se.3&gt;" or "(none)".</summary>
    private static string ShortPart(SoundRef s) => s.Source switch
    {
        SoundSource.ChatSe => $"<se.{s.ChatSe}>",
        SoundSource.GameFile => $"{FileStem(s.Path)} #{s.Index}",
        SoundSource.BuiltIn => $"{s.Path} (built-in)",
        _ => "(none)",
    };

    /// <summary>File name without folder, extension or the "SE_" prefix: "sound/event/SE_Event_177.scd" -> "Event_177".</summary>
    private static string FileStem(string path)
    {
        var name = System.IO.Path.GetFileNameWithoutExtension(path ?? string.Empty);
        return name.StartsWith("SE_", StringComparison.OrdinalIgnoreCase) && name.Length > 3 ? name[3..] : name;
    }

    /// <summary>Every sound of a mix on its own line, with its full game path, index and volume (for tooltips).</summary>
    private static string FullSoundName(SoundRef sound)
    {
        var sb = new System.Text.StringBuilder();
        AppendFull(sb, sound);
        if (sound.Layers is { Count: > 0 })
        {
            foreach (var layer in sound.Layers)
            {
                if (layer == null)
                    continue;
                sb.Append('\n').Append("+ ");
                AppendFull(sb, layer);
            }
        }

        return sb.ToString();
    }

    private static void AppendFull(System.Text.StringBuilder sb, SoundRef s)
    {
        switch (s.Source)
        {
            case SoundSource.ChatSe:
                sb.Append("<se.").Append(s.ChatSe).Append("> (chat sound)");
                break;
            case SoundSource.GameFile:
                sb.Append(s.Path).Append("  #").Append(s.Index);
                if (s.Volume < 0.995f)
                    sb.Append(Ui.Inv($"  ({s.Volume * 100f:F0}%)"));
                break;
            case SoundSource.BuiltIn:
                sb.Append(s.Path).Append(" (made by the plugin)");
                if (s.Volume < 0.995f)
                    sb.Append(Ui.Inv($"  ({s.Volume * 100f:F0}%)"));
                break;
            default:
                sb.Append("(none)");
                break;
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Lumina.Excel.Sheets;

namespace XIVGolf.Swings;

/// <summary>An animation of the game that a swing stands in for: its timeline row, key ("event/...") and the name inside its .pap.</summary>
internal sealed record SwingSlot(ushort Timeline, string Key, string Animation)
{
    /// <summary>The animation's file for every race and gender (c0101, c0201 ... c1801); the game picks one of them.</summary>
    public IEnumerable<string> GamePaths()
    {
        for (var race = 1; race <= 18; race++)
            yield return $"chara/human/c{race:D2}01/animation/a0001/bt_common/{Key}.pap";
    }
}

/// <summary>
/// Finds the animations the swings stand in for. They must work like an ordinary one-shot emote, but belong to NPC
/// scenes only, so none of the player's own emotes is ever touched. Each swing gets its own: the game keeps an
/// animation it has loaded, so one slot can't hold two swings.
/// </summary>
internal static partial class SwingSlots
{
    /// <summary>A plain full-body emote (Happy): the slots must have the same timeline settings.</summary>
    private const string Model = "emote/joy_st";

    /// <summary>Timeline entries that make a sound, an effect, or show and hide things.</summary>
    private static readonly HashSet<string> Noisy = new(StringComparer.Ordinal)
    {
        "C012", "C031", "C043", "C053", "C063", "C094", "C173", "C174", "C175", "C197", "C198",
    };

    /// <summary>Reads game data files; call it off the game's main thread.</summary>
    public static SwingSlot[] Find(int count)
    {
        var sheet = Plugin.DataManager.GetExcelSheet<ActionTimeline>();
        var model = sheet.First(r => r.Key.ExtractText() == Model);
        var emotes = new HashSet<uint>(Plugin.DataManager.GetExcelSheet<Emote>().SelectMany(e => e.ActionTimeline).Select(t => t.RowId));

        var found = new List<SwingSlot>();
        foreach (var row in sheet)
        {
            var key = row.Key.ExtractText();
            if (!key.StartsWith("event/", StringComparison.Ordinal) || row.RowId > ushort.MaxValue || emotes.Contains(row.RowId) ||
                !SameKind(row, model) || SpecialName().IsMatch(key))
                continue;

            try
            {
                if (AnimationName(key) is { } animation && IsQuiet(key))
                    found.Add(new SwingSlot((ushort)row.RowId, key, animation));
            }
            catch (Exception ex)
            {
                Plugin.Log.Debug($"Swing slot {key}: {ex.Message}");
            }

            if (found.Count == count)
                break;
        }

        if (found.Count < count)
            throw new InvalidOperationException($"only {found.Count} of {count} animation slots found");
        return found.ToArray();
    }

    /// <summary>Animations for monsters, or that make the character vanish.</summary>
    [GeneratedRegex("_m\\d{4}|chocobo|demihuman|moogle|telepo|disappear|appearance|explosion|fly|snipe|confetti|flower")]
    private static partial Regex SpecialName();

    private static bool SameKind(ActionTimeline a, ActionTimeline b) =>
        a.WeaponTimeline.RowId == b.WeaponTimeline.RowId && a.KillUpper == b.KillUpper && a.Type == b.Type && a.Priority == b.Priority &&
        a.Stance == b.Stance && a.Slot == b.Slot && a.ActionTimelineIDMode == b.ActionTimelineIDMode && a.LoadType == b.LoadType &&
        a.StartAttach == b.StartAttach && a.ResidentPap == b.ResidentPap && a.Pause == b.Pause && a.Resident == b.Resident && a.IsLoop == b.IsLoop;

    /// <summary>Name of the one animation in the slot's own file, or null when it has none or several.</summary>
    private static string? AnimationName(string key)
    {
        var path = $"chara/human/c0101/animation/a0001/bt_common/{key}.pap";
        if (!Plugin.DataManager.FileExists(path) || Plugin.DataManager.GetFile(path)?.Data is not { Length: > 66 } data)
            return null;
        using var r = new BinaryReader(new MemoryStream(data));
        if (Encoding.ASCII.GetString(r.ReadBytes(4)) != "pap ")
            return null;
        r.ReadInt32();
        if (r.ReadInt16() != 1)
            return null;
        r.ReadInt32();
        r.BaseStream.Position = r.ReadInt32();
        var name = Encoding.ASCII.GetString(r.ReadBytes(32)).TrimEnd('\0');
        return name.Length is > 0 and <= 31 ? name : null;
    }

    /// <summary>The timeline that starts the animation brings no sounds or effects of its own.</summary>
    private static bool IsQuiet(string key)
    {
        if (Plugin.DataManager.GetFile($"chara/action/{key}.tmb")?.Data is not { Length: > 12 } data)
            return false;
        var items = BitConverter.ToInt32(data, 8);
        for (int i = 0, at = 12; i < items && at + 8 <= data.Length; i++)
        {
            if (Noisy.Contains(Encoding.ASCII.GetString(data, at, 4)))
                return false;
            var size = BitConverter.ToInt32(data, at + 4);
            if (size < 8)
                return false;
            at += size;
        }

        return true;
    }
}

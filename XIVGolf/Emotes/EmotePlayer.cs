using System;
using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Excel.Sheets;
using GameCharacter = FFXIVClientStructs.FFXIV.Client.Game.Character.Character;
using CharacterModes = FFXIVClientStructs.FFXIV.Client.Game.Character.CharacterModes;

namespace XIVGolf.Emotes;

public enum EmoteMode
{
    /// <summary>No emotes.</summary>
    Off,

    /// <summary>Plays the emote's animation on your character only. Nothing is sent to the server; others don't see it.</summary>
    LocalOnly,

    /// <summary>The real emote, exactly as if you clicked it in the Emotes window: everyone nearby sees it.</summary>
    RealEmote,
}

[Serializable]
public sealed class EmoteSettings
{
    /// <summary>
    /// New configs start with "Only I see it" (nothing is sent to the server). A saved config keeps its own choice:
    /// the saved value overrides this default when the config is loaded.
    /// </summary>
    public EmoteMode Mode = EmoteMode.LocalOnly;

    /// <summary>Emote row ids (Emote sheet). 0 = none. Defaults: Sulk (38) on hit, Happy (48) when holed, Fume (14) in water / OB.</summary>
    public uint OnHit = 38;
    public uint OnHoled = 48;
    public uint OnHazard = 14;
}

/// <summary>Plays emotes on the local character for golf events.</summary>
public sealed unsafe class EmotePlayer
{
    /// <param name="Timeline">Main body animation (ActionTimeline[0]); while it plays, the emote is still going.</param>
    public sealed record EmoteInfo(uint Id, string Name, ushort Timeline);

    private readonly Plugin plugin;
    private List<EmoteInfo>? emotes;
    private Dictionary<uint, EmoteInfo>? emotesById;

    public EmotePlayer(Plugin plugin)
    {
        this.plugin = plugin;
    }

    private EmoteSettings Settings => plugin.Configuration.Emotes;

    /// <summary>All emotes with a name and a standing animation, sorted by name (loaded from game data once).</summary>
    public IReadOnlyList<EmoteInfo> All
    {
        get
        {
            if (emotes != null)
                return emotes;

            var list = new List<EmoteInfo>();
            try
            {
                foreach (var e in Plugin.DataManager.GetExcelSheet<Emote>())
                {
                    var name = e.Name.ExtractText();
                    var timeline = e.ActionTimeline[0].RowId;
                    if (string.IsNullOrWhiteSpace(name) || timeline == 0)
                        continue;
                    list.Add(new EmoteInfo(e.RowId, name, (ushort)timeline));
                }

                list = list.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
            }
            catch (Exception ex)
            {
                Plugin.Log.Warning($"Could not read emotes: {ex.Message}");
            }

            var byId = new Dictionary<uint, EmoteInfo>(list.Count);
            foreach (var e in list)
                byId.TryAdd(e.Id, e);
            emotesById = byId;
            emotes = list;
            return emotes;
        }
    }

    /// <summary>The emote with row id <paramref name="id"/>, or null (the settings combo asks every frame: no list scan).</summary>
    private EmoteInfo? Find(uint id)
    {
        _ = All;
        return emotesById!.TryGetValue(id, out var info) ? info : null;
    }

    public string NameOf(uint id) => id == 0 ? "(none)" : Find(id)?.Name ?? $"#{id}";

    public void OnHit() => Request(Settings.OnHit, Priority.Hit);

    public void OnHoled() => Request(Settings.OnHoled, Priority.Holed);

    public void OnHazard() => Request(Settings.OnHazard, Priority.Hazard);

    /// <summary>Plays an emote now (e.g. the Test button).</summary>
    public void Play(uint emoteId) => Request(emoteId, Priority.Manual);

    // ------------------------------------------------------------------ queue

    /// <summary>
    /// Drops a queued emote that hasn't played yet (e.g. after a zone change, where it would only fail, or when the
    /// emote mode is changed in the settings).
    /// </summary>
    public void Cancel()
    {
        lock (queueLock)
            pending = null;
    }

    private enum Priority
    {
        Hit = 0,
        Hazard = 1,
        Holed = 2,
        Manual = 3,
    }

    /// <summary>Give up on an emote the game hasn't accepted within this time.</summary>
    private const double MaxWaitSeconds = 8;

    private const double RetrySeconds = 0.2;

    /// <summary>
    /// After sending an emote, wait at least this long before the next one: the server needs a moment to confirm
    /// it, and until then the character does not look "emoting" yet, so a second emote could be sent and ignored.
    /// </summary>
    private const double MinGapSeconds = 1.0;

    private readonly object queueLock = new();
    /// <summary>The queued emote, with the mode it was asked for in (it never plays in another mode, see <see cref="Tick"/>).</summary>
    private (uint Id, Priority Priority, double Deadline, EmoteMode Mode)? pending;
    private double nextTry;
    private double lastPlayed = double.MinValue;
    private ushort lastTimeline;

    /// <summary>Stop waiting for our previous emote's animation after this long (safety net).</summary>
    private const double MaxBusySeconds = 6;

    /// <summary>
    /// Queues an emote. The game refuses a new emote while the previous one is still animating (e.g. Sulk right
    /// after the hit when the ball drops in a moment later), so the request waits until the game accepts it.
    /// A higher-priority request (hole-in) replaces a lower one that is still waiting.
    /// </summary>
    private void Request(uint emoteId, Priority priority)
    {
        if (emoteId == 0 || Settings.Mode == EmoteMode.Off)
            return;

        lock (queueLock)
        {
            if (pending is { } p && p.Priority > priority)
                return;
            pending = (emoteId, priority, Now() + MaxWaitSeconds, Settings.Mode);
            nextTry = 0;
        }
    }

    /// <summary>Called every framework update (game thread): tries the queued emote until the game accepts it.</summary>
    public void Tick()
    {
        (uint Id, Priority Priority, double Deadline, EmoteMode Mode) request;
        var now = Now();
        lock (queueLock)
        {
            if (pending is not { } p)
                return;

            // The mode changed while the emote waited (e.g. a real emote the game refused, then "Only I see it"
            // picked in the settings): drop it, or it would suddenly play in the new mode without being asked for.
            if (p.Mode != Settings.Mode)
            {
                pending = null;
                return;
            }

            if (now < nextTry || now < lastPlayed + MinGapSeconds)
                return;
            if (now > p.Deadline)
            {
                Plugin.Log.Warning($"Emote {NameOf(p.Id)} ({p.Id}) skipped: the game didn't allow it within {MaxWaitSeconds} s (not unlocked, mounted, in combat...?).");
                Plugin.ChatGui.PrintError($"[XIV Golf] Emote {NameOf(p.Id)} couldn't be used right now (not unlocked, mounted, in combat...?).");
                pending = null;
                return;
            }

            request = p;
        }

        bool done;
        try
        {
            done = TryPlay(request.Id, request.Mode, now);
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning($"Emote {request.Id} failed: {ex.Message}");
            done = true;
        }

        lock (queueLock)
        {
            if (done)
                lastPlayed = now;

            // Only clear if nothing newer was queued meanwhile.
            if (done && pending is { } p && p.Id == request.Id && p.Priority == request.Priority)
                pending = null;
            else if (!done)
                nextTry = now + RetrySeconds;
        }
    }

    /// <summary>Returns true when the emote was played (or can never be), false to retry shortly.</summary>
    private bool TryPlay(uint emoteId, EmoteMode mode, double now)
    {
        if (mode == EmoteMode.Off)
            return true;

        var player = Plugin.ObjectTable.LocalPlayer;
        if (player == null || player.Address == nint.Zero)
            return false;
        var character = (GameCharacter*)player.Address;

        if (mode == EmoteMode.LocalOnly)
        {
            var info = Find(emoteId);
            if (info != null)
                character->Timeline.TimelineSequencer.PlayTimeline(info.Timeline);
            return true;
        }

        // Real emote. Wait while the animation of the emote WE played last is still running (e.g. Sulk from the
        // hit when the ball drops in a moment later). Note: EmoteController.IsEmoting() can't be used for this, it
        // only checks EmoteId != 0 and that id stays set after a one-shot emote has finished.
        // A looping emote (sitting, a pose loop) is simply replaced, like when you click another emote yourself.
        if (character->Mode != CharacterModes.EmoteLoop && IsStillAnimating(character, now))
            return false;

        // Same path as clicking the emote in the Emotes window (the game checks unlocks, mount, combat...).
        var agent = AgentEmote.Instance();
        if (agent != null)
        {
            if (!agent->CanUseEmote((ushort)emoteId))
                return false;
            agent->ExecuteEmote((ushort)emoteId, null, true, true);
            Remember(emoteId);
            return true;
        }

        var manager = EmoteManager.Instance();
        if (manager == null || !manager->CanExecuteEmote((ushort)emoteId))
            return false;
        manager->ExecuteEmote((ushort)emoteId);
        Remember(emoteId);
        return true;
    }

    private void Remember(uint emoteId) => lastTimeline = Find(emoteId)?.Timeline ?? 0;

    /// <summary>True while any animation slot is still playing the main animation of the emote we sent last.</summary>
    private bool IsStillAnimating(GameCharacter* character, double now)
    {
        if (lastTimeline == 0 || now > lastPlayed + MaxBusySeconds)
            return false;

        ref var seq = ref character->Timeline.TimelineSequencer;
        for (uint slot = 0; slot < 14; slot++)
        {
            var t = seq.GetSlotTimeline(slot);
            if (t == lastTimeline)
                return true;
        }

        return false;
    }

    private static double Now() => Environment.TickCount64 / 1000.0;
}

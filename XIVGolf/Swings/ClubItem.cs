using System;
using System.IO;
using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;

namespace XIVGolf.Swings;

/// <summary>The club files on disk, and the made-up game paths Penumbra offers them under.</summary>
/// <param name="Models">Game path of each club's model.</param>
internal sealed record ClubItemFiles(string[] Models, System.Collections.Generic.Dictionary<string, string> Paths);

/// <summary>
/// The club as a real object of the game's world, like a piece of furniture: the game lights it, and walls, people and your
/// own body hide it. It only exists during a swing and only in this game client.
/// <para>
/// Loading a made-up model is the one thing here that could bring the game down. So a marker file is written before the
/// first try of a session and removed when it went well. If it is still there at the next start, that try ended badly, and
/// the club is drawn by the overlay instead (until the setting is switched off and on).
/// </para>
/// </summary>
internal sealed unsafe class ClubItem
{
    /// <summary>A resource of the game that is completely loaded.</summary>
    private const byte Loaded = 7;

    private const long LoadTimeoutMs = 1500;

    /// <summary>The game is still fine this long after the first club was removed: it works.</summary>
    private const long ProvenAfterMs = 3000;

    /// <summary>Out of sight, for as long as there is nothing to show.</summary>
    private const float HiddenScale = 0.0001f;

    private readonly string marker;
    private BgObject* club;
    private long created;
    private bool proven;
    private long removedAt;

    public ClubItem(string folder)
    {
        marker = Path.Combine(folder, "club-item-first-try.txt");
        try
        {
            if (File.Exists(marker))
                Blocked = "the last try ended with the game closing";
        }
        catch (Exception ex)
        {
            Blocked = ex.Message;
        }
    }

    /// <summary>Why no real club is used, or null.</summary>
    public string? Blocked { get; private set; }

    /// <summary>The club is in the world and in sight.</summary>
    public bool Showing { get; private set; }

    public bool Exists => club != null;

    /// <summary>The setting was switched: try again.</summary>
    public void Reset()
    {
        Blocked = null;
        proven = false;
        RemoveMarker();
    }

    public void Block(string why)
    {
        Blocked = why;
        Plugin.Log.Warning($"Golf club item: {why}. The club is drawn by the overlay instead.");
    }

    /// <summary>Puts a club into the world, hidden for now. On the game's main thread.</summary>
    public void Create(string model, Vector3 near)
    {
        Destroy();
        if (Blocked != null)
            return;
        if (!proven)
            File.WriteAllText(marker, "XIV Golf is trying a 3D club for the first time. This file disappears when it worked.");

        removedAt = 0;
        club = BgObject.Create(model, string.Empty);
        if (club == null)
        {
            Block("the game didn't create it");
            RemoveMarker();
            return;
        }

        created = Environment.TickCount64;
        Move(near, Quaternion.Identity, HiddenScale);
    }

    /// <summary>Moves the club; it shows as soon as it has loaded.</summary>
    public void Place(Vector3 position, Quaternion rotation, float scale)
    {
        if (club == null)
            return;
        if (!IsLoaded())
        {
            if (Environment.TickCount64 - created > LoadTimeoutMs)
            {
                Destroy();
                Block("its model didn't load");
            }

            return;
        }

        Move(position, rotation, scale);
        Showing = true;
    }

    /// <summary>Takes the club out of the world. Safe to call at any time on the game's main thread.</summary>
    public void Destroy()
    {
        Showing = false;
        if (club == null)
            return;
        var old = club;
        club = null; // first, so that it is never touched twice
        old->CleanupRender();
        old->Dtor(1);
        removedAt = Environment.TickCount64;
    }

    /// <summary>Every frame: notes that the first try went well.</summary>
    public void Update()
    {
        if (proven || removedAt == 0 || Environment.TickCount64 - removedAt < ProvenAfterMs)
            return;
        proven = true;
        RemoveMarker();
    }

    /// <summary>The plugin is being unloaded the normal way.</summary>
    public void Dispose()
    {
        if (Blocked == null)
            RemoveMarker();
    }

    private bool IsLoaded() => club->ModelResourceHandle != null && club->ModelResourceHandle->LoadState == Loaded;

    private void Move(Vector3 position, Quaternion rotation, float scale)
    {
        club->Position = position;
        club->Rotation = rotation;
        club->Scale = new Vector3(scale);
        if (!IsLoaded())
            return;
        club->IsTransformChanged = true;
        club->UpdateCulling();
        club->UpdateTransforms(false);
    }

    private void RemoveMarker()
    {
        try
        {
            File.Delete(marker);
        }
        catch (Exception ex)
        {
            Plugin.Log.Debug($"Golf club item: {ex.Message}");
        }
    }
}

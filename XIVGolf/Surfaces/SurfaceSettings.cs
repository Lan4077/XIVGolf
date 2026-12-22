using System;
using System.Collections.Generic;

namespace XIVGolf.Surfaces;

[Serializable]
public sealed class SurfaceSettings
{
    /// <summary>Off = every surface uses the global Physics-tab values (out-of-bounds still ends the shot).</summary>
    public bool Enabled = true;

    /// <summary>
    /// For ids not confirmed in game, guess the kind from the footstep particle in CollisionIdPallet.
    /// Off by default: the particle doesn't reliably match the real surface (id 9 is sand but uses the dust particle).
    /// </summary>
    public bool UseFootstepGuesses = false;

    /// <summary>Triangles with the "fishable" material bit (0x8000) count as water.</summary>
    public bool FishableIsWater = true;

    /// <summary>Triangles with water flags (swimmable water 0x2400, shallow water id 13) count as water.</summary>
    public bool DetectWater = true;

    /// <summary>Per-kind response. Kinds missing here (and Default) use the global Physics-tab values.</summary>
    public Dictionary<SurfaceKind, SurfaceProfile> Profiles = SurfaceProfile.Defaults();

    /// <summary>The player's own kind for specific surface ids; wins over the built-in table.</summary>
    public Dictionary<uint, SurfaceKind> IdOverrides = new();

    public void ResetProfiles() => Profiles = SurfaceProfile.Defaults();
}

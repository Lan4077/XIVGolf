using System;
using System.Collections.Generic;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;

namespace XIVGolf.Swings;

/// <summary>
/// The connection to the Penumbra plugin, over Dalamud's plugin-to-plugin calls. Penumbra can be missing, start later,
/// or be switched off or unloaded at any time (also in the middle of a swing), so every call may fail and none throws.
/// </summary>
internal sealed class PenumbraLink : IDisposable
{
    /// <summary>The major version of Penumbra's interface these calls belong to.</summary>
    private const int ApiVersion = 5;

    private const string Tag = "XIV Golf swing";
    private const string ItemTag = "XIV Golf clubs";
    private const int Priority = 99;
    private const int Success = 0;
    private const int NothingChanged = 1;

    private readonly ICallGateSubscriber<(int Breaking, int Features)> apiVersion;
    private readonly ICallGateSubscriber<bool> enabledState;
    private readonly ICallGateSubscriber<int, (bool ObjectValid, bool IndividualSet, (Guid Id, string Name) EffectiveCollection)> collectionFor;
    private readonly ICallGateSubscriber<string, Guid, Dictionary<string, string>, string, int, int> addTemporaryMod;
    private readonly ICallGateSubscriber<string, Guid, int, int> removeTemporaryMod;
    private readonly ICallGateSubscriber<string, Dictionary<string, string>, string, int, int> addForAll;
    private readonly ICallGateSubscriber<string, int, int> removeForAll;
    private readonly ICallGateSubscriber<string, string> resolveDefault;
    private readonly ICallGateSubscriber<object?> initialized;
    private readonly ICallGateSubscriber<object?> disposed;
    private readonly ICallGateSubscriber<bool, object?> enabledChange;

    /// <summary>The collection our replacement is in right now.</summary>
    private Guid? active;

    /// <summary>The files offered to the whole game right now (<see cref="Offer"/>).</summary>
    private Dictionary<string, string>? offered;

    private long nextCheck;

    public PenumbraLink(IDalamudPluginInterface pi)
    {
        apiVersion = pi.GetIpcSubscriber<(int, int)>("Penumbra.ApiVersion.V5");
        enabledState = pi.GetIpcSubscriber<bool>("Penumbra.GetEnabledState");
        collectionFor = pi.GetIpcSubscriber<int, (bool, bool, (Guid, string))>("Penumbra.GetCollectionForObject.V5");
        addTemporaryMod = pi.GetIpcSubscriber<string, Guid, Dictionary<string, string>, string, int, int>("Penumbra.AddTemporaryMod.V5");
        removeTemporaryMod = pi.GetIpcSubscriber<string, Guid, int, int>("Penumbra.RemoveTemporaryMod.V5");
        addForAll = pi.GetIpcSubscriber<string, Dictionary<string, string>, string, int, int>("Penumbra.AddTemporaryModAll.V5");
        removeForAll = pi.GetIpcSubscriber<string, int, int>("Penumbra.RemoveTemporaryModAll.V5");
        resolveDefault = pi.GetIpcSubscriber<string, string>("Penumbra.ResolveDefaultPath");
        initialized = pi.GetIpcSubscriber<object?>("Penumbra.Initialized");
        disposed = pi.GetIpcSubscriber<object?>("Penumbra.Disposed");
        enabledChange = pi.GetIpcSubscriber<bool, object?>("Penumbra.EnabledChange");
        initialized.Subscribe(CheckSoon);
        disposed.Subscribe(OnGone);
        enabledChange.Subscribe(OnEnabledChange);
    }

    public enum LinkState
    {
        NotRunning,
        TurnedOff,
        WrongVersion,
        Ready,
    }

    public LinkState State { get; private set; }

    public bool Ready => State == LinkState.Ready;

    /// <summary>Looks whether Penumbra is there (at most once a second).</summary>
    public void Refresh()
    {
        var now = Environment.TickCount64;
        if (now < nextCheck)
            return;
        nextCheck = now + 1000;

        try
        {
            if (apiVersion.InvokeFunc().Breaking != ApiVersion)
                State = LinkState.WrongVersion;
            else
                State = enabledState.InvokeFunc() ? LinkState.Ready : LinkState.TurnedOff;
        }
        catch (Exception)
        {
            State = LinkState.NotRunning; // not installed, still loading, or gone
        }
    }

    /// <summary>Lets Penumbra load <paramref name="file"/> for these game paths, for your own character's collection only.</summary>
    public bool Replace(int objectIndex, IEnumerable<string> gamePaths, string file)
    {
        Restore();
        try
        {
            var (valid, _, collection) = collectionFor.InvokeFunc(objectIndex);
            if (!valid || collection.Id == Guid.Empty)
                return false; // Penumbra is told to leave this character alone

            var paths = new Dictionary<string, string>();
            foreach (var path in gamePaths)
                paths[path] = file;
            active = collection.Id;
            if (addTemporaryMod.InvokeFunc(Tag, collection.Id, paths, string.Empty, Priority) == Success)
                return true;
            Restore();
            return false;
        }
        catch (Exception ex)
        {
            Plugin.Log.Debug($"Penumbra didn't take the swing: {ex.Message}");
            Restore();
            return false;
        }
    }

    /// <summary>Takes the replacement out again. Safe to call at any time.</summary>
    public void Restore()
    {
        if (active is not { } collection)
            return;
        active = null;
        try
        {
            var result = removeTemporaryMod.InvokeFunc(Tag, collection, Priority);
            if (result is not (Success or NothingChanged))
                Plugin.Log.Debug($"Penumbra: removing the swing returned {result}");
        }
        catch (Exception ex)
        {
            // Penumbra is gone, and its temporary replacements with it.
            Plugin.Log.Debug($"Penumbra: {ex.Message}");
        }
    }

    /// <summary>
    /// Offers new files under made-up game paths (nothing of the game or of other mods is replaced). True when Penumbra
    /// really answers with our files; it doesn't when it uses no collection for the world.
    /// </summary>
    public bool Offer(Dictionary<string, string> files)
    {
        if (ReferenceEquals(offered, files))
            return true;
        Withdraw();
        try
        {
            offered = files;
            if (addForAll.InvokeFunc(ItemTag, files, string.Empty, Priority) == Success)
            {
                foreach (var (path, file) in files)
                {
                    if (!SameFile(resolveDefault.InvokeFunc(path), file))
                    {
                        Withdraw();
                        return false;
                    }
                }

                return true;
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Debug($"Penumbra didn't take the clubs: {ex.Message}");
        }

        Withdraw();
        return false;
    }

    /// <summary>Takes the offered files back. Safe to call at any time.</summary>
    public void Withdraw()
    {
        if (offered == null)
            return;
        offered = null;
        try
        {
            removeForAll.InvokeFunc(ItemTag, Priority);
        }
        catch (Exception ex)
        {
            Plugin.Log.Debug($"Penumbra: {ex.Message}");
        }
    }

    private static bool SameFile(string? a, string b) =>
        a != null && string.Equals(a.Replace('/', '\\'), b.Replace('/', '\\'), StringComparison.OrdinalIgnoreCase);

    public void Dispose()
    {
        Restore();
        Withdraw();
        initialized.Unsubscribe(CheckSoon);
        disposed.Unsubscribe(OnGone);
        enabledChange.Unsubscribe(OnEnabledChange);
    }

    private void CheckSoon() => nextCheck = 0;

    private void OnGone()
    {
        offered = null;
        State = LinkState.NotRunning;
        active = null;
        nextCheck = Environment.TickCount64 + 1000;
    }

    private void OnEnabledChange(bool enabled)
    {
        if (!enabled && State == LinkState.Ready)
            State = LinkState.TurnedOff;
        nextCheck = 0;
    }
}

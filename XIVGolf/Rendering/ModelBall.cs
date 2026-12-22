using System;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using XIVGolf.Physics;
using GameCharacter = FFXIVClientStructs.FFXIV.Client.Game.Character.Character;
using SceneObject = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.Object;

namespace XIVGolf.Rendering;

/// <summary>
/// Rider animations (ActionTimeline row ids, 0 = none) for a mount ball. They are played on the hidden rider; the game
/// then plays the matching animation on the mount, exactly as when a player rides it.
/// When a shot leaves the ground: <see cref="TakeOff"/>, then <see cref="Air"/> until the first touch-down, then
/// <see cref="Land"/>, then <see cref="GroundBase"/> (only if the air loop is still stuck on).
/// </summary>
public sealed record ModelAnimations(ushort GroundBase, ushort TakeOff, ushort Air, ushort Land, int TakeOffMs, int LandMs);

/// <summary>
/// A 3D ball look. Static looks are a bare render object of a model (ModelChara row), like Brio's props.
/// Mount looks (<see cref="MountId"/> set) are a real mount (Mount row) ridden by a hidden client-side character, so
/// the game animates the mount from the rider's animations.
/// </summary>
public sealed record ModelSkin(string Id, string Name, uint ModelChara, ushort MountId, float Scale, Func<ModelTuning> Defaults,
    ModelAnimations? Animations);

/// <summary>
/// Shows the ball as a real game model, only in this game client: other players never see it and nothing is sent
/// to the server. The model's draw object transform is written directly every frame.
/// </summary>
public sealed unsafe class ModelBall : IDisposable
{
    public static readonly ModelSkin[] Skins =
    {
        new("bombfish", "Bombfish (3D)", 1790, 0, 0.2f, () => new ModelTuning { Roll = true, Size = 1.92f }, null),
        // Demi-Ozma mount (Mount row 186, model 2409), ridden by a hidden copy of you.
        new("ozma", "Ozma (3D)", 2409, 186, 0.003f,
            () => new ModelTuning { Roll = false, OffsetY = 0.06f, OffsetZ = 0.008f, Size = 1.83f },
            new ModelAnimations(GroundBase: 3, TakeOff: 4051, Air: 4049, Land: 4050, TakeOffMs: 700, LandMs: 800)),
    };

    public static ModelSkin? Find(string id) => Array.Find(Skins, s => s.Id == id);

    public static ModelTuning TuningFor(Configuration config, string id)
    {
        if (!config.ModelTunings.TryGetValue(id, out var t))
        {
            t = Find(id)?.Defaults() ?? new ModelTuning();
            config.ModelTunings[id] = t;
        }

        return t;
    }

    private const float HiddenScale = 0.0001f;

    private readonly Plugin plugin;

    // Mount looks: a client-side rider and its mount.
    private ushort index = ushort.MaxValue; // ClientObjectManager slot of the rider
    private GameCharacter* rider;
    private int riderModelChara;
    private bool riderDrawn;
    private bool mountRequested;
    private bool mountDrawn;

    // Static looks: a bare render object.
    private CharacterBase* bare;

    private string? spawned;
    private long waitingSince;
    private long retryAfter; // after an error, wait before creating the same model again
    private string? retrySkin;

    // The last transform written, re-applied late in the frame in case the game's own update overwrote it.
    private bool haveTransform;
    private Vector3 lastOrigin;
    private Quaternion lastRotation;
    private Vector3 lastScale;

    // Model-space bounds of the model (for the automatic centre); read once the model has loaded.
    private bool haveBounds;
    private Vector3 boundsCentre;
    private float boundsHalfHeight;

    // Rolling: the model's own orientation, turned by the distance it travels over its radius.
    private Quaternion orientation = Quaternion.Identity;
    private float yaw;
    private Vector3? lastPos;

    // Animation state machine.
    private enum Phase { NotStarted, Ground, TakeOff, Air, Land }

    private Phase phase;
    private long phaseUntil;
    private long nextCheck;
    private ShotStats? animShot;

    public ModelBall(Plugin plugin)
    {
        this.plugin = plugin;
    }

    /// <summary>What the 3D ball is doing, for the settings window (and the log when it changes).</summary>
    public string Status { get; private set; } = "off";

    /// <summary>A model is on screen (the overlay then doesn't draw the flat ball).</summary>
    public bool Showing => bare != null || (rider != null && mountDrawn);

    private void SetStatus(string status)
    {
        if (status == Status)
            return;
        Status = status;
        Plugin.Log.Debug($"3D ball: {status}");
    }

    private void Backoff(int ms)
    {
        retryAfter = Environment.TickCount64 + ms;
        retrySkin = plugin.Configuration.BallSkin;
    }

    /// <summary>
    /// Every framework update: spawns / moves / animates / removes the model to match the ball and the chosen look.
    /// Must run on the game's main thread.
    /// </summary>
    public void Update()
    {
        try
        {
            var skin = Find(plugin.Configuration.BallSkin);
            var ball = plugin.Ball;
            Vector3 pos;
            bool show;
            BallState state;
            ShotStats? shot;
            lock (ball.Sync)
            {
                show = ball.IsPlaced && ball.Territory == Plugin.ClientState.TerritoryType && Plugin.ClientState.IsLoggedIn;
                pos = ball.Position;
                state = ball.State;
                shot = ball.Shot;
            }

            // Loading screens, cutscenes and group pose use the client-side object slots: step aside.
            var c = Plugin.Condition;
            var busy = c[ConditionFlag.BetweenAreas] || c[ConditionFlag.BetweenAreas51] ||
                       c[ConditionFlag.OccupiedInCutSceneEvent] || c[ConditionFlag.WatchingCutscene] ||
                       c[ConditionFlag.WatchingCutscene78] || Plugin.ClientState.IsGPosing;

            if (skin == null || !show || busy)
            {
                Destroy();
                SetStatus(skin == null ? "off" : !show ? "no ball placed here" : "hidden (loading screen, cutscene or group pose)");
                return;
            }

            if (spawned != skin.Id)
            {
                if (retrySkin == skin.Id && Environment.TickCount64 < retryAfter)
                    return;
                Destroy();
                Spawn(skin, pos);
            }

            CharacterBase* draw;
            if (skin.MountId == 0)
            {
                draw = bare;
                if (draw == null)
                    return;
            }
            else
            {
                draw = MountDraw(skin, pos);
                if (draw == null)
                    return;
            }

            ReadBounds(draw);
            if (skin.Animations is { } anims)
                Animate(anims, draw, state, shot);
            Place(skin, draw, pos);
            SetStatus(haveBounds ? "shown" : "shown (model size not read yet)");
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning($"3D ball: {ex.Message}");
            SetStatus($"error: {ex.Message}");
            Destroy();
            Backoff(5000);
        }
    }

    /// <summary>Draws the rider (hidden) and its mount; returns the mount's draw object once it is drawn.</summary>
    private CharacterBase* MountDraw(ModelSkin skin, Vector3 pos)
    {
        if (rider == null)
            return null;
        if (!StillOurs())
        {
            Forget(); // something else took the slot: leave it alone, spawn again a bit later
            SetStatus("the game took the slot back");
            Backoff(5000);
            return null;
        }

        var go = (GameObject*)rider;
        if (!riderDrawn)
        {
            if (!go->IsReadyToDraw())
            {
                TimedOut("the rider never became ready to draw");
                return null;
            }

            go->EnableDraw();
            riderDrawn = true;
            SetStatus("rider drawn, calling the mount");
        }

        HideRider();

        if (!mountRequested)
        {
            if (go->DrawObject == null)
                return null;
            rider->Mount.CreateAndSetupMount((short)skin.MountId, 0, 0, 0, 0, 0, 0);
            mountRequested = true;
            waitingSince = Environment.TickCount64;
            SetStatus("mount called");
            return null;
        }

        var mount = rider->Mount.MountObject;
        if (mount == null)
        {
            TimedOut("the mount never appeared");
            return null;
        }

        var mgo = (GameObject*)mount;
        if (!mountDrawn)
        {
            if (!mgo->IsReadyToDraw())
            {
                TimedOut("the mount never became ready to draw");
                return null;
            }

            mgo->EnableDraw();
            mountDrawn = true;
            SetStatus("mount drawn");
        }

        return (CharacterBase*)mgo->DrawObject;
    }

    private void TimedOut(string what)
    {
        if (Environment.TickCount64 - waitingSince > 8000)
            SetStatus(what);
    }

    /// <summary>The rider stays in the scene (the mount's animations follow it) but is shrunk to nothing.</summary>
    private void HideRider()
    {
        var draw = ((GameObject*)rider)->DrawObject;
        if (draw != null)
        {
            draw->Scale = new Vector3(HiddenScale);
            draw->NotifyTransformChanged();
        }
    }

    /// <summary>Puts the model's centre on the ball (resting on the ground) and rolls or turns it.</summary>
    private void Place(ModelSkin skin, CharacterBase* draw, Vector3 pos)
    {
        var tuning = TuningFor(plugin.Configuration, skin.Id);
        var size = Math.Clamp(tuning.Size, 0.1f, 10f);
        var scale = skin.Scale * size;

        // Centre of the model in its own axes (world units): the middle of its bounds, plus the hand-tuned offset.
        var centreLocal = (tuning.AutoCentre && haveBounds ? boundsCentre * scale : Vector3.Zero) +
                          new Vector3(tuning.OffsetX, tuning.OffsetY, tuning.OffsetZ) * size;

        // How high that centre sits above the ground: half the model's height, plus the hand-tuned lift.
        var height = (tuning.AutoCentre && haveBounds ? boundsHalfHeight * scale : 0f) + (tuning.Lift * size);
        var radius = MathF.Max(height, 0.02f);

        if (lastPos is { } before)
        {
            var d = pos - before;
            var flat = new Vector3(d.X, 0, d.Z);
            var dist = flat.Length();
            if (dist > 1e-4f && dist < 5f)
            {
                if (tuning.Roll)
                {
                    var axis = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, flat));
                    orientation = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(axis, dist / radius) * orientation);
                }
                else
                {
                    yaw = MathF.Atan2(flat.X, flat.Z);
                }
            }
        }

        lastPos = pos;
        var rotation = tuning.Roll ? orientation : Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw);

        var ground = pos - new Vector3(0, plugin.Configuration.Physics.Radius, 0);
        var centre = ground + new Vector3(0, height, 0);
        var origin = centre - Vector3.Transform(centreLocal, rotation);

        // The rider carries the mount: keep it where the model goes, so the game's own placement agrees with ours.
        if (rider != null)
        {
            var go = (GameObject*)rider;
            go->SetPosition(origin.X, origin.Y, origin.Z);
            go->SetRotation(yaw);
        }

        lastOrigin = origin;
        lastRotation = rotation;
        lastScale = new Vector3(scale);
        haveTransform = true;
        Apply(draw);
    }

    private void Apply(CharacterBase* draw)
    {
        draw->Position = lastOrigin;
        draw->Rotation = lastRotation;
        draw->Scale = lastScale;
        draw->NotifyTransformChanged();
    }

    /// <summary>
    /// Called again while the frame is drawn (after the game's own object update), so the mount keeps the transform
    /// this plugin set and the rider stays hidden even if the game synced them in between.
    /// </summary>
    public void LateUpdate()
    {
        try
        {
            if (!haveTransform || rider == null || !mountDrawn || !StillOurs())
                return;
            HideRider();
            var mount = rider->Mount.MountObject;
            if (mount == null)
                return;
            var draw = (CharacterBase*)((GameObject*)mount)->DrawObject;
            if (draw != null)
                Apply(draw);
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning($"3D ball: {ex.Message}");
        }
    }

    // ------------------------------------------------------------------ animations

    /// <summary>Drives the take-off / air / landing animations from the ball's shot (played on the mount itself).</summary>
    private void Animate(ModelAnimations a, CharacterBase* draw, BallState state, ShotStats? shot)
    {
        var now = Environment.TickCount64;
        if (rider == null || draw->Skeleton == null || draw->Skeleton->PartialSkeletonCount == 0)
            return;

        var mount = rider->Mount.MountObject;
        if (mount == null)
            return;
        var seq = &mount->Timeline.TimelineSequencer;
        if (phase == Phase.NotStarted)
        {
            phase = Phase.Ground; // on the ground the game plays the mounted idle by itself
            animShot = shot;
            return;
        }

        // A new shot that leaves the ground: take off.
        if (!ReferenceEquals(shot, animShot))
        {
            animShot = shot;
            if (shot != null && state == BallState.Flying && !shot.Touched)
            {
                phase = Phase.TakeOff;
                phaseUntil = now + a.TakeOffMs;
                Play(a.TakeOff);
                return;
            }
        }

        var airborne = shot != null && state == BallState.Flying && !shot.Touched && !shot.Finished;
        switch (phase)
        {
            case Phase.TakeOff or Phase.Air when !airborne:
                // First touch-down (or the shot was cut short, e.g. water or a reset): land.
                SetFlying(false);
                phase = Phase.Land;
                phaseUntil = now + a.LandMs;
                Play(a.Land);
                return;

            case Phase.TakeOff when now >= phaseUntil:
                phase = Phase.Air;
                nextCheck = 0;
                // The flying forms (Ozma's cube) only show while the rider is in flying movement, as when a player
                // flies the mount: switch it on, then glide on both the rider and the mount.
                SetFlying(true);
                Play(a.Air);
                PlayOnRider(a.Air);
                return;

            case Phase.Land when now >= phaseUntil:
                phase = Phase.Ground;
                nextCheck = 0;
                // Back to the mounted idle: only step in if the air loop is still playing.
                if (seq->GetSlotTimeline(0) == a.Air)
                    Play(a.GroundBase);
                return;
        }

        if (now < nextCheck)
            return;
        nextCheck = now + 500;
        var slot0 = seq->GetSlotTimeline(0);
        if (phase == Phase.Air && a.Air != 0 && (slot0 == 0 || slot0 == a.GroundBase))
            Play(a.Air); // keep gliding if the game fell back to the idle
        else if (phase == Phase.Ground && a.Air != 0 && slot0 == a.Air)
            Play(a.GroundBase);
    }

    /// <summary>Puts the rider (and the mount) into flying movement, or back to normal.</summary>
    private void SetFlying(bool on)
    {
        var state = on ? MovementStateOptions.Flying : MovementStateOptions.Normal;
        rider->MoveController.MovementState = state;
        var mount = rider->Mount.MountObject;
        if (mount != null)
            mount->MoveController.MovementState = state;
    }

    private void PlayOnRider(ushort id)
    {
        if (id != 0)
            rider->Timeline.TimelineSequencer.PlayTimeline(id);
    }

    /// <summary>Plays a timeline on the mount (that is what works; on the rider they don't reach the mount).</summary>
    private void Play(ushort id)
    {
        var mount = rider->Mount.MountObject;
        if (id != 0 && mount != null)
            mount->Timeline.TimelineSequencer.PlayTimeline(id);
    }

    // ------------------------------------------------------------------ animation test panel (model tuning in Settings)

    private bool TestReady => rider != null && mountDrawn && StillOurs();

    /// <summary>Animation state for the settings window, or null when there is no mount ball.</summary>
    public string? AnimDebug()
    {
        if (!TestReady)
            return null;
        var seq = &rider->Timeline.TimelineSequencer;
        var mount = rider->Mount.MountObject;
        var mountSlot0 = mount != null ? mount->Timeline.TimelineSequencer.GetSlotTimeline(0) : 0;
        return $"phase {phase}, rider mode {rider->Mode}, movement {rider->MoveController.MovementState}, rider slots 0:{seq->GetSlotTimeline(0)} 1:{seq->GetSlotTimeline(1)} " +
               $"2:{seq->GetSlotTimeline(2)}, mount slot 0:{mountSlot0}";
    }

    /// <summary>Test: plays a timeline on the rider now.</summary>
    public void TestPlay(ushort id)
    {
        if (TestReady && id != 0)
            rider->Timeline.TimelineSequencer.PlayTimeline(id);
    }

    /// <summary>Test: plays a timeline on the mount itself.</summary>
    public void TestPlayOnMount(ushort id)
    {
        if (TestReady && rider->Mount.MountObject != null && id != 0)
            rider->Mount.MountObject->Timeline.TimelineSequencer.PlayTimeline(id);
    }

    /// <summary>Test: flying movement on or off (rider and mount).</summary>
    public void TestFlying(bool on)
    {
        if (TestReady)
            SetFlying(on);
    }

    public bool TestIsFlying => TestReady && rider->MoveController.MovementState == MovementStateOptions.Flying;

    /// <summary>Test: clears a rider timeline slot.</summary>
    public void TestStopSlot(uint slot)
    {
        if (TestReady)
            rider->Timeline.TimelineSequencer.SetSlotTimeline(slot, 0);
    }

    // ------------------------------------------------------------------ spawning

    /// <summary>Union of the model's mesh bounds, in the model's own units.</summary>
    private void ReadBounds(CharacterBase* draw)
    {
        if (haveBounds || draw->Models == null)
            return;

        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        var any = false;
        for (var slot = 0; slot < draw->SlotCount; slot++)
        {
            var m = draw->Models[slot];
            if (m == null || m->ModelResourceHandle == null || m->ModelResourceHandle->AxisAlignedBounds == null)
                continue;
            var b = m->ModelResourceHandle->AxisAlignedBounds;
            min = Vector3.Min(min, b->Min);
            max = Vector3.Max(max, b->Max);
            any = true;
        }

        if (!any)
            return;

        haveBounds = true;
        boundsCentre = (min + max) * 0.5f;
        boundsHalfHeight = (max.Y - min.Y) * 0.5f;
        Plugin.Log.Debug($"3D ball bounds: min {min} max {max}");
    }

    private void Spawn(ModelSkin skin, Vector3 pos)
    {
        spawned = skin.Id;
        orientation = Quaternion.Identity;
        yaw = 0;
        lastPos = null;
        haveBounds = false;
        haveTransform = false;
        riderDrawn = false;
        mountRequested = false;
        mountDrawn = false;
        phase = Phase.NotStarted;
        animShot = null;

        if (skin.MountId == 0)
            SpawnBare(skin);
        else
            SpawnRider(pos);
    }

    /// <summary>A static model: a bare render object added to the scene (no game object, no animations).</summary>
    private void SpawnBare(ModelSkin skin)
    {
        // Monster models ignore customize / equipment, but the function reads them: pass zeroed buffers.
        var customize = stackalloc byte[0x40];
        var equip = stackalloc EquipmentModelId[10];
        for (var i = 0; i < 0x40; i++)
            customize[i] = 0;
        for (var i = 0; i < 10; i++)
            equip[i] = default;
        bare = CharacterBase.Create(skin.ModelChara, (CustomizeData*)customize, equip, 0);
        if (bare == null)
        {
            SetStatus($"could not create the {skin.Name} model");
            spawned = null; // try again a bit later
            Backoff(5000);
            return;
        }

        World.Instance()->AddChild((SceneObject*)bare);
        bare->OnAddedToWorld();
        SetStatus("loading the model");
    }

    /// <summary>A mount look: a client-side copy of you (set up like Brio's spawned actors) that will ride the mount.</summary>
    private void SpawnRider(Vector3 pos)
    {
        var player = (GameCharacter*)FFXIVClientStructs.FFXIV.Client.Game.Control.Control.GetLocalPlayer();
        if (player == null)
        {
            SetStatus("waiting for your character");
            spawned = null; // try again next frame
            return;
        }

        // Prefer a slot well above the first few, which group pose and cutscenes take first. Param 1 also reserves
        // the next slot for the mount, as Brio does for actors with a companion.
        var com = ClientObjectManager.Instance();
        var id = 0xFFFFFFFFu;
        for (uint slot = 48; slot >= 40 && id == 0xFFFFFFFF; slot--)
        {
            if (com->GetObjectByIndex((ushort)slot) != null || com->GetObjectByIndex((ushort)(slot + 1)) != null)
                continue;
            id = com->CreateBattleCharacter(slot, 1);
            if (id != 0xFFFFFFFF && id != slot)
            {
                com->DeleteObjectByIndex((ushort)id, 0); // not the slot we asked for: give it back, use the default
                id = 0xFFFFFFFF;
                break;
            }
        }

        if (id == 0xFFFFFFFF)
            id = com->CreateBattleCharacter(param: 1);
        if (id == 0xFFFFFFFF)
        {
            SetStatus("no free client object slot");
            spawned = null;
            Backoff(5000);
            return;
        }

        index = (ushort)id;
        rider = com->GetObjectByIndex(index);
        if (rider == null)
        {
            com->DeleteObjectByIndex(index, 0);
            index = ushort.MaxValue;
            SetStatus($"created slot {id} but could not read it");
            spawned = null;
            Backoff(5000);
            return;
        }

        // Copy you (without weapons), then copy the character onto itself as Brio does, so Penumbra / Glamourer
        // don't treat it as your copy. Clear the name so no nameplate shows.
        rider->CharacterSetup.CopyFromCharacter(player, CharacterSetupContainer.CopyFlags.WeaponHiding);
        rider->CharacterSetup.CopyFromCharacter(rider, CharacterSetupContainer.CopyFlags.None);
        var go = (GameObject*)rider;
        go->SetName(string.Empty);
        go->TargetableStatus = 0; // can't be clicked or tabbed to
        go->Position = pos;
        go->DefaultPosition = pos;
        go->Rotation = 0;
        go->DefaultRotation = 0;
        riderModelChara = rider->ModelContainer.ModelCharaId;
        waitingSince = Environment.TickCount64;
        SetStatus($"slot {id}: loading the rider");
    }

    /// <summary>The slot still holds our rider (nothing else deleted or reused it).</summary>
    private bool StillOurs() =>
        rider != null && index != ushort.MaxValue && ClientObjectManager.Instance()->GetObjectByIndex(index) == rider &&
        rider->ModelContainer.ModelCharaId == riderModelChara;

    /// <summary>Removes the model.</summary>
    public void Destroy()
    {
        try
        {
            if (bare != null)
            {
                bare->CleanupRender();
                bare->Dtor(1);
            }

            if (rider != null && StillOurs())
            {
                // Deleting the rider takes its mount with it (as in Brio; a dismount first could leave the mount running).
                var go = (GameObject*)rider;
                if (riderDrawn)
                    go->DisableDraw();
                ClientObjectManager.Instance()->DeleteObjectByIndex(index, 0);
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning($"3D ball cleanup: {ex.Message}");
        }

        Forget();
    }

    /// <summary>
    /// Zone change: a bare render object is removed as usual; a client-side character is only forgotten, because the
    /// game clears those itself (deleting by slot now could remove something that took its place).
    /// </summary>
    public void OnTerritoryChanged()
    {
        if (bare != null)
        {
            Destroy();
            return;
        }

        Forget();
    }

    /// <summary>Drops the model without deleting anything (the game already cleared it, e.g. on a zone change).</summary>
    public void Forget()
    {
        bare = null;
        rider = null;
        index = ushort.MaxValue;
        spawned = null;
        riderDrawn = false;
        mountRequested = false;
        mountDrawn = false;
        haveTransform = false;
        lastPos = null;
    }

    public void Dispose() => Destroy();
}

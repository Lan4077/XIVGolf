using System;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVClientStructs.Havok.Animation.Animation;
using FFXIVClientStructs.Havok.Animation.Playback;
using FFXIVClientStructs.Havok.Animation.Playback.Control.Default;
using FFXIVClientStructs.Havok.Common.Base.Container.Array;
using FFXIVClientStructs.Havok.Common.Base.Math.QsTransform;
using XIVGolf.Geometry;
using XIVGolf.Rendering;
using GameCharacter = FFXIVClientStructs.FFXIV.Client.Game.Character.Character;

namespace XIVGolf.Swings;

/// <summary>
/// Plays a golf swing on your character when you hit the ball. Only you see it: nothing is sent to the server, and your
/// real position and facing don't change.
/// <para>
/// Penumbra loads our animation file in place of an NPC animation (<see cref="SwingSlots"/>), the plugin plays that
/// animation, and the ball leaves when the club reaches it. The place beside the ball is part of the animation
/// (<see cref="SwingStance"/>).
/// </para>
/// <para>
/// Whatever goes wrong, the shot counts and the game is left as it was: the character is looked up again every frame and
/// never written to once it changed, Penumbra's replacement is only in place during the swing, and a swing that doesn't
/// start in time, or is interrupted, simply lets the ball go. On a zone change or logout the shot is dropped, uncounted.
/// </para>
/// </summary>
public sealed unsafe class SwingPlayer : IDisposable
{
    /// <summary>The game's standing idle, to end an animation early.</summary>
    private const ushort IdleTimeline = 3;

    /// <summary>A swing that isn't playing after this long won't: hit without it.</summary>
    private const long StartTimeoutMs = 700;

    /// <summary>No swing takes longer than this; if one seems to, something is off.</summary>
    private const long SwingTimeoutMs = 5000;

    /// <summary>After this many swings in a row that didn't start, stop trying until the setting is switched off and on.</summary>
    private const int MaxFailures = 3;

    /// <summary>Moving this far (yalms) breaks off the swing.</summary>
    private const float MoveLimit = 0.08f;

    // Race numbers in the character data.
    private const byte Miqote = 4;
    private const byte AuRa = 6;

    /// <summary>The club fades in and out with the animation.</summary>
    private const float FadeInSeconds = 0.18f;
    private const float FadeOutSeconds = 0.3f;

    /// <summary>No swing while any of these is on; one coming on breaks it off.</summary>
    private static readonly ConditionFlag[] Blocking =
    {
        ConditionFlag.Unconscious, ConditionFlag.Emoting, ConditionFlag.Mounted, ConditionFlag.RidingPillion,
        ConditionFlag.Mounting, ConditionFlag.Mounting71, ConditionFlag.MountOrOrnamentTransition, ConditionFlag.InFlight, ConditionFlag.Jumping,
        ConditionFlag.Jumping61, ConditionFlag.Swimming, ConditionFlag.Diving, ConditionFlag.InCombat, ConditionFlag.Casting,
        ConditionFlag.Casting87, ConditionFlag.Crafting, ConditionFlag.Gathering, ConditionFlag.Fishing, ConditionFlag.Performing,
        ConditionFlag.Occupied, ConditionFlag.OccupiedInEvent, ConditionFlag.OccupiedInQuestEvent, ConditionFlag.OccupiedInCutSceneEvent,
        ConditionFlag.OccupiedSummoningBell, ConditionFlag.CarryingObject, ConditionFlag.CarryingItem, ConditionFlag.BeingMoved,
        ConditionFlag.Transformed, ConditionFlag.UsingFashionAccessory, ConditionFlag.WatchingCutscene, ConditionFlag.WatchingCutscene78,
        ConditionFlag.InThatPosition, ConditionFlag.PilotingMech, ConditionFlag.EditingPortrait,
    };

    private readonly Plugin plugin;
    private readonly PenumbraLink penumbra;
    private readonly string folder;

    // The swings for the current character, made in the background.
    private SwingLibrary? library;
    private SwingSlot[]? slots;
    private Prepared? prepared;
    private Task<Prepared>? preparing;
    private long nextSkeletonCheck;
    private nint checkedDraw;
    private string? unavailable;
    private int failures;

    /// <summary>Penumbra wouldn't take the last swing (your character has no collection, for example).</summary>
    private bool refused;

    private Swing? swing;

    /// <summary>The club as an object of the game; without it the overlay draws one.</summary>
    private readonly ClubItem item;

    /// <summary>Penumbra has no base collection, so it can't offer the club to the game.</summary>
    private bool noBase;

    public SwingPlayer(Plugin plugin)
    {
        this.plugin = plugin;
        penumbra = new PenumbraLink(Plugin.PluginInterface);
        folder = Path.Combine(Plugin.PluginInterface.GetPluginConfigDirectory(), "swings");
        item = new ClubItem(folder);
    }

    /// <summary>The swings fitted to one skeleton: one file per club on disk, and every power level in memory.</summary>
    private sealed record Prepared(string Fingerprint, int Hips, string[] Files, FittedSwing[][] Swings, int[] ClubChain, ClubItemFiles? Clubs);

    /// <summary>The swing in progress.</summary>
    private sealed class Swing
    {
        public required SwingClub Club;
        public required SwingSlot Slot;
        public required Vector3 Ball;
        public required FittedSwing Motion;
        public required int Hips;
        public required int[] ClubChain;

        /// <summary>Game path of the club's model, or null: the overlay draws the club.</summary>
        public string? ClubModel;

        public SwingStance Stance;

        /// <summary>The character has been seen in its place beside the ball.</summary>
        public bool InPlace;

        /// <summary>Towards the target, flat.</summary>
        public required Vector3 Aim;

        public required Vector3 StartPosition;
        public required nint Character;
        public required nint Draw;
        public required long Started;

        /// <summary>Hits the ball; null once it has been called.</summary>
        public Action? Hit;

        /// <summary>The game is playing our animation.</summary>
        public bool Playing;

        public float Time;

        /// <summary>0..1, how much of the club shows.</summary>
        public float Fade;

        /// <summary>The place beside the ball.</summary>
        public Vector3 Stand;

        /// <summary>The motion for this shot's power is in the animation (the file holds a medium one).</summary>
        public bool Written;

        // The character's drawn place and facing the stance was made for.
        public Vector3 RootPosition;
        public Quaternion RootRotation;
    }

    /// <summary>A swing is running and the ball hasn't been hit yet.</summary>
    public bool WaitingForImpact => swing?.Hit != null;

    /// <summary>Penumbra is running and usable: the setting can be switched on.</summary>
    public bool PenumbraReady => penumbra.Ready;

    /// <summary>One line for the settings window.</summary>
    public string Status => penumbra.State switch
    {
        PenumbraLink.LinkState.NotRunning => "Needs the Penumbra plugin, which isn't running.",
        PenumbraLink.LinkState.TurnedOff => "Mods are turned off in Penumbra.",
        PenumbraLink.LinkState.WrongVersion => "This Penumbra version isn't supported.",
        _ when !plugin.Configuration.GolfSwings => "Penumbra is running.",
        _ when unavailable != null => unavailable,
        _ when prepared == null => "Getting the swings ready...",
        _ when refused => "Penumbra has no collection for your character.",
        _ when noBase => "Penumbra has no base collection, so the club is only drawn over the picture.",
        _ when item.Blocked != null || prepared.Clubs == null => "Penumbra is running. The club is only drawn over the picture.",
        _ => "Penumbra is running. Only you see the swing.",
    };

    /// <summary>The setting was switched: forget earlier failures.</summary>
    public void OnSettingChanged()
    {
        failures = 0;
        refused = false;
        unavailable = null;
        nextSkeletonCheck = 0;
        checkedDraw = 0;
        item.Reset();
        if (!plugin.Configuration.GolfSwings)
        {
            Interrupt();
            penumbra.Withdraw();
        }
    }

    // ------------------------------------------------------------------ starting

    /// <summary>
    /// Starts a swing that calls <paramref name="hit"/> when the club meets the ball. False when no swing can be played
    /// now: hit the ball right away then.
    /// </summary>
    /// <param name="strength">0..1, the share of the club's full power.</param>
    public bool TryStart(float loft, float strength, Vector3 ball, Action hit)
    {
        if (swing != null || !plugin.Configuration.GolfSwings || !penumbra.Ready || unavailable != null ||
            prepared is not { } set || slots == null || library == null)
            return false;

        try
        {
            var character = LocalCharacter(out var draw);
            if (character == null || IsBlocked(character))
                return false;

            // The skeleton changed (another race, a skeleton mod) and its swings aren't ready yet.
            if ((nint)draw != checkedDraw)
                return false;

            var me = (Vector3)character->GameObject.Position;
            var aim = new Vector3(ball.X - me.X, 0, ball.Z - me.Z);
            if (aim.LengthSquared() < 1e-4f)
                return false;

            var club = ClubFor(loft);
            var slot = slots[(int)club];
            refused = !File.Exists(set.Files[(int)club]) || !penumbra.Replace(character->GameObject.ObjectIndex, slot.GamePaths(), set.Files[(int)club]);
            if (refused)
                return false;

            swing = new Swing
            {
                Club = club,
                Slot = slot,
                Ball = ball,
                Motion = set.Swings[(int)club][SwingLibrary.LevelFor(strength)],
                Hips = set.Hips,
                ClubChain = set.ClubChain,
                ClubModel = OfferClubs(set) ? set.Clubs!.Models[(int)club] : null,
                Aim = Vector3.Normalize(aim),
                StartPosition = me,
                Character = (nint)character,
                Draw = (nint)draw,
                Started = Environment.TickCount64,
                Hit = hit,
            };
            character->Timeline.TimelineSequencer.PlayTimeline(slot.Timeline);
            return true;
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning($"Golf swing: {ex.Message}");
            swing = null;
            penumbra.Restore();
            return false;
        }
    }

    /// <summary>Penumbra offers the club models to the game (it only has to be told once).</summary>
    private bool OfferClubs(Prepared set)
    {
        if (item.Blocked != null || set.Clubs is not { } clubs)
            return false;
        noBase = !penumbra.Offer(clubs.Paths);
        return !noBase;
    }

    private static SwingClub ClubFor(float loft) => loft switch
    {
        < 0.5f => SwingClub.Putter,
        < 22.5f => SwingClub.Driver,
        < 40f => SwingClub.Iron,
        _ => SwingClub.Wedge,
    };

    // ------------------------------------------------------------------ every frame

    /// <summary>Every framework update, on the game's main thread.</summary>
    public void Update()
    {
        try
        {
            penumbra.Refresh();
            item.Update();
            if (swing != null)
                Step(swing);
            else
                Prepare();
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning($"Golf swing: {ex.Message}");
            Interrupt();
        }
    }

    private void Step(Swing s)
    {
        // Loading screen: the character may be gone already, don't touch anything.
        if (BetweenAreas())
        {
            Drop();
            return;
        }

        var character = LocalCharacter(out var draw);
        if (character == null || (nint)character != s.Character || (nint)draw != s.Draw)
        {
            // Redrawn or replaced (a glamour, a job change): the old model is gone, and the swing with it.
            Finish(s, touchGame: false);
            return;
        }

        var now = Environment.TickCount64;
        var moved = Vector3.DistanceSquared(character->GameObject.Position, s.StartPosition) > MoveLimit * MoveLimit;
        if (!penumbra.Ready || !plugin.Configuration.GolfSwings || moved || IsBlocked(character) || now - s.Started > SwingTimeoutMs)
        {
            Finish(s, touchGame: true);
            return;
        }

        // Loading takes a moment, so the club comes into the world before the swing starts to play.
        if (s.ClubModel != null && !item.Exists)
        {
            item.Create(s.ClubModel, s.StartPosition);
            if (!item.Exists)
                s.ClubModel = null;
        }

        var control = FindControl(draw, library!.Duration((int)s.Club));
        if (control == null)
        {
            if (s.Playing)
            {
                Finish(s, touchGame: true); // over, or another animation took its place (an emote)
            }
            else if (now - s.Started > StartTimeoutMs)
            {
                failures++;
                Plugin.Log.Warning($"Golf swing {s.Slot.Key} didn't start ({failures}/{MaxFailures}).");
                if (failures >= MaxFailures)
                    unavailable = "The swings didn't load. Switch this off and on to try again.";
                Finish(s, touchGame: true);
            }

            return;
        }

        if (!s.Playing)
        {
            s.Playing = true;
            failures = 0;
            s.Stand = StandingPlace(s, draw);
            s.RootRotation = default; // no stance yet
        }

        if (!TakeStance(s, control, draw))
        {
            Plugin.Log.Warning($"Golf swing {s.Slot.Key}: unexpected animation data.");
            unavailable = "The swings don't work with this game version.";
            Finish(s, touchGame: true);
            return;
        }

        var time = control->hkaAnimationControl.LocalTime;
        if (time < s.Time - 0.3f)
        {
            Finish(s, touchGame: true); // started over: it was done
            return;
        }

        s.Time = time;
        if (s.Hit != null && s.Time >= library.ImpactTime((int)s.Club))
            HitNow(s);

        var left = library.Duration((int)s.Club) - s.Time;
        s.Fade = Smooth(MathF.Min(s.Time / FadeInSeconds, left / FadeOutSeconds));
        if (left <= 0.02f)
        {
            Finish(s, touchGame: true);
            return;
        }

        PlaceClub(s, control, draw);
    }

    /// <summary>Puts the club item where the hands will be when this frame is drawn.</summary>
    private void PlaceClub(Swing s, hkaDefaultAnimationControl* control, CharacterBase* draw)
    {
        if (s.ClubModel == null || !HeldClub(draw, out var seen))
            return;
        if (!s.InPlace)
        {
            s.InPlace = true; // the stance was only just written: what is seen now is from before
            return;
        }

        var frames = s.Motion.Positions.Length - 1;
        var perSecond = frames / library!.Duration((int)s.Club);
        var ahead = Math.Clamp(FFXIVClientStructs.FFXIV.Client.System.Framework.Framework.Instance()->FrameDeltaTime * control->PlaybackSpeed, 0f, 0.1f);
        var now = ClubMotion.At(s.Motion, s.ClubChain, s.Hips, s.Stance, s.Time * perSecond);
        var then = ClubMotion.At(s.Motion, s.ClubChain, s.Hips, s.Stance, (s.Time + ahead) * perSecond);
        var (position, rotation) = ClubMotion.Ahead(seen, now, then);

        var root = draw->Skeleton->Transform;
        var scale = ScaleOf(draw);
        var turn = (Quaternion)root.Rotation;
        item.Place((Vector3)root.Position + Vector3.Transform(position * scale, turn), Quaternion.Normalize(turn * rotation), scale);
        if (item.Blocked != null)
            s.ClubModel = null;
    }

    /// <summary>The club bone as it is now, in the character's own space.</summary>
    private bool HeldClub(CharacterBase* draw, out (Vector3 Position, Quaternion Rotation) held)
    {
        held = default;
        var pose = draw->Skeleton->PartialSkeletons[0].GetHavokPose(0);
        if (pose == null || pose->Skeleton == null || clubBone < 0 || clubBone >= pose->ModelPose.Length)
            return false;
        var bone = pose->ModelPose[clubBone];
        held = (new Vector3(bone.Translation.X, bone.Translation.Y, bone.Translation.Z),
            new Quaternion(bone.Rotation.X, bone.Rotation.Y, bone.Rotation.Z, bone.Rotation.W));
        return float.IsFinite(held.Position.LengthSquared()) && MathF.Abs(held.Rotation.LengthSquared() - 1f) < 0.1f;
    }

    // ------------------------------------------------------------------ ending

    /// <summary>Breaks off the swing; a ball that is still waiting is hit now.</summary>
    public void Interrupt()
    {
        if (swing is not { } s)
            return;
        try
        {
            var character = BetweenAreas() ? null : LocalCharacter(out _);
            Finish(s, touchGame: character != null);
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning($"Golf swing: {ex.Message}");
            Drop();
        }
    }

    /// <summary>Forgets the swing and the shot (zone change, logout): nothing in the game is touched.</summary>
    public void Drop()
    {
        swing = null;
        item.Destroy();
        penumbra.Restore();
    }

    private void Finish(Swing s, bool touchGame)
    {
        swing = null; // first: whatever fails below, the swing is over
        item.Destroy();
        penumbra.Restore();
        if (touchGame)
        {
            var character = LocalCharacter(out var draw);
            if (character != null && (nint)character == s.Character && (nint)draw == s.Draw)
            {
                if (character->Timeline.TimelineSequencer.GetSlotTimeline(0) == s.Slot.Timeline)
                    character->Timeline.TimelineSequencer.PlayTimeline(IdleTimeline);
            }
        }

        HitNow(s);
    }

    private static void HitNow(Swing s)
    {
        var hit = s.Hit;
        s.Hit = null;
        hit?.Invoke();
    }

    public void Dispose()
    {
        // Unloading must not hit a ball any more; the character goes back to its place.
        if (swing is { } s)
        {
            s.Hit = null;
            if (Plugin.Framework.IsInFrameworkUpdateThread)
                Interrupt();
            else
                Plugin.Framework.RunOnFrameworkThread(Interrupt).Wait(500);
        }

        swing = null;
        item.Dispose();
        penumbra.Dispose();
    }

    // ------------------------------------------------------------------ the character

    private static bool BetweenAreas() =>
        !Plugin.ClientState.IsLoggedIn || Plugin.Condition[ConditionFlag.BetweenAreas] || Plugin.Condition[ConditionFlag.BetweenAreas51] ||
        Plugin.Condition[ConditionFlag.LoggingOut];

    private static GameCharacter* LocalCharacter(out CharacterBase* draw)
    {
        draw = null;
        var player = (GameCharacter*)Control.GetLocalPlayer();
        if (player == null || player->GameObject.DrawObject == null || player->GameObject.DrawObject->Object.GetObjectType() != FFXIVClientStructs.FFXIV.Client.Graphics.Scene.ObjectType.CharacterBase)
            return null;
        draw = (CharacterBase*)player->GameObject.DrawObject;
        return draw->Skeleton != null && draw->Skeleton->PartialSkeletons != null && draw->Skeleton->PartialSkeletonCount > 0 ? player : null;
    }

    private static bool IsBlocked(GameCharacter* character)
    {
        if (Plugin.ClientState.IsGPosing || character->Mode != CharacterModes.Normal || character->Timeline.IsWeaponDrawn)
            return true;
        foreach (var flag in Blocking)
        {
            if (Plugin.Condition[flag])
                return true;
        }

        return false;
    }

    /// <summary>The running animation with exactly this length: only ours has it.</summary>
    private static hkaDefaultAnimationControl* FindControl(CharacterBase* draw, float duration)
    {
        var skeleton = (hkaAnimatedSkeleton*)draw->Skeleton->PartialSkeletons[0].HavokAnimatedSkeletons[0];
        if (skeleton == null)
            return null;
        for (var i = 0; i < skeleton->AnimationControls.Length; i++)
        {
            var control = skeleton->AnimationControls[i].Value;
            if (control == null || control->hkaAnimationControl.Binding.ptr == null || control->hkaAnimationControl.Binding.ptr->Animation.ptr == null)
                continue;
            if (MathF.Abs(control->hkaAnimationControl.Binding.ptr->Animation.ptr->Duration - duration) < 0.0002f)
                return control;
        }

        return null;
    }

    private static float ScaleOf(CharacterBase* draw)
    {
        var scale = draw->Skeleton->Transform.Scale.X;
        return scale is > 0.2f and < 5f ? scale : 1f;
    }

    /// <summary>Side-on to the ball, at the distance the swing was made for, on the ground there.</summary>
    private static Vector3 StandingPlace(Swing s, CharacterBase* draw)
    {
        var place = SwingStance.Place(s.Ball, s.Aim, s.Motion.Ball, ScaleOf(draw));
        place.Y = s.StartPosition.Y;
        if (WorldCollision.FindGround(place, out var ground, 1.2f, 3f))
            place.Y = ground.Point.Y;
        return place;
    }

    /// <summary>
    /// Writes this shot into our own animation (the copy the game has in memory): the motion for its power once, and the
    /// stance in the hip track, again if the character turns. False when the data isn't what our file holds; then nothing
    /// is written.
    /// </summary>
    private static bool TakeStance(Swing s, hkaDefaultAnimationControl* control, CharacterBase* draw)
    {
        var root = draw->Skeleton->Transform;
        var position = (Vector3)root.Position;
        var rotation = (Quaternion)root.Rotation;
        if (s.Written && Vector3.DistanceSquared(position, s.RootPosition) < 1e-6f && MathF.Abs(Quaternion.Dot(rotation, s.RootRotation)) > 0.99999f)
            return true;

        var binding = control->hkaAnimationControl.Binding.ptr;
        var animation = (InterleavedAnimation*)binding->Animation.ptr;
        var tracks = animation->Base.NumberOfTransformTracks;
        var frames = s.Motion.Positions.Length;
        var bones = s.Motion.Positions[0].Length;
        if (animation->Base.Type != hkaAnimation.AnimationType.InterleavedAnimation || tracks <= 0 ||
            binding->TransformTrackToBoneIndices.Length != tracks || animation->Transforms.Length != tracks * frames || animation->Transforms.Data == null)
            return false;

        var hips = -1;
        for (var i = 0; i < tracks; i++)
        {
            var bone = binding->TransformTrackToBoneIndices[i];
            if (bone < 0 || bone >= bones)
                return false;
            if (bone == s.Hips)
                hips = i;
        }

        var stance = SwingStance.For(position, rotation, ScaleOf(draw), s.Stand, s.Aim);
        if (hips < 0 || !float.IsFinite(stance.Shift.LengthSquared()) || stance.Shift.LengthSquared() > 400f)
            return false;

        for (var f = 0; f < frames; f++)
        {
            var row = &animation->Transforms.Data[f * tracks];
            for (var i = s.Written ? hips : 0; i < (s.Written ? hips + 1 : tracks); i++)
            {
                var bone = binding->TransformTrackToBoneIndices[i];
                var p = s.Motion.Positions[f][bone];
                var q = s.Motion.Rotations[f][bone];
                if (i == hips)
                    (p, q) = (stance.Apply(p), stance.Apply(q));
                (row[i].Translation.X, row[i].Translation.Y, row[i].Translation.Z) = (p.X, p.Y, p.Z);
                (row[i].Rotation.X, row[i].Rotation.Y, row[i].Rotation.Z, row[i].Rotation.W) = (q.X, q.Y, q.Z, q.W);
            }
        }

        s.Written = true;
        s.Stance = stance;
        s.RootPosition = position;
        s.RootRotation = rotation;
        return true;
    }

    /// <summary>Havok's uncompressed animation: the common part, then all transforms, frame by frame.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct InterleavedAnimation
    {
        public hkaAnimation Base;
        public hkArray<hkQsTransformf> Transforms;
    }

    private static float Smooth(float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return t * t * (3f - (2f * t));
    }

    // ------------------------------------------------------------------ the club

    /// <summary>The club in the character's hands right now, for the overlay to draw.</summary>
    /// <param name="Grip">The middle of the grip, between the hands.</param>
    /// <param name="Turn">The club's axes in the world: +Y up the shaft, +Z to the toe, +X to the target.</param>
    internal readonly record struct ClubPose(Vector3 Grip, Quaternion Turn, float Length, float Lie, float Size, float Hands, SwingClub Club, float Scale, float Alpha);

    // What of the body can hide the club: bone to bone, with a radius for a Hyur. A little slim, so the club doesn't vanish beside it.
    private static readonly (string From, string To, float Radius)[] BodyShape =
    {
        ("j_kosi", "j_sebo_b", 0.115f), ("j_sebo_b", "j_sebo_c", 0.115f), ("j_sebo_c", "j_kubi", 0.08f),
        ("j_ude_a_l", "j_ude_b_l", 0.04f), ("j_ude_a_r", "j_ude_b_r", 0.04f), ("j_ude_b_l", "j_te_l", 0.032f), ("j_ude_b_r", "j_te_r", 0.032f),
        ("j_te_l", "j_naka_a_l", 0.03f), ("j_te_r", "j_naka_a_r", 0.03f), ("j_naka_a_l", "j_naka_b_l", 0.024f), ("j_naka_a_r", "j_naka_b_r", 0.024f),
        ("j_asi_a_l", "j_asi_b_l", 0.08f), ("j_asi_a_r", "j_asi_b_r", 0.08f), ("j_asi_b_l", "j_asi_d_l", 0.055f), ("j_asi_b_r", "j_asi_d_r", 0.055f),
    };

    private readonly BodyPart[] body = new BodyPart[BodyShape.Length + 1];
    private int bodyParts;

    // Bone numbers for BodyShape (-1: this skeleton doesn't have it), and the head's.
    private readonly (int From, int To)[] bodyBones = new (int, int)[BodyShape.Length];
    private int headBone = -1;

    /// <summary>The character's body as last seen by <see cref="TryGetClub"/>.</summary>
    internal ReadOnlySpan<BodyPart> Body => body.AsSpan(0, bodyParts);

    internal bool TryGetClub(out ClubPose club)
    {
        club = default;
        bodyParts = 0;
        if (swing is not { Playing: true, Fade: > 0.05f } s || item.Showing || BetweenAreas())
            return false;

        var character = LocalCharacter(out var draw);
        if (character == null || (nint)character != s.Character || (nint)draw != s.Draw)
            return false;
        var pose = draw->Skeleton->PartialSkeletons[0].GetHavokPose(0);
        if (pose == null || pose->Skeleton == null || clubBone < 0 || clubBone >= pose->ModelPose.Length)
            return false;

        var root = draw->Skeleton->Transform;
        var scale = ScaleOf(draw);
        var turn = (Quaternion)root.Rotation;
        var origin = (Vector3)root.Position;
        var count = pose->ModelPose.Length;
        Vector3 Place(int bone)
        {
            var at = pose->ModelPose[bone].Translation;
            return origin + Vector3.Transform(new Vector3(at.X, at.Y, at.Z) * scale, turn);
        }

        var held = pose->ModelPose[clubBone].Rotation;
        var grip = Place(clubBone);
        var clubTurn = Quaternion.Normalize(turn * new Quaternion(held.X, held.Y, held.Z, held.W));
        if (!float.IsFinite(grip.X + grip.Y + grip.Z + clubTurn.X + clubTurn.Y + clubTurn.Z + clubTurn.W))
            return false;

        var size = s.Motion.Size * scale;
        for (var i = 0; i < BodyShape.Length; i++)
        {
            var (from, to) = bodyBones[i];
            if (from >= 0 && to >= 0 && from < count && to < count)
                body[bodyParts++] = new BodyPart(Place(from), Place(to), BodyShape[i].Radius * size);
        }

        if (headBone >= 0 && headBone < count)
        {
            // Heads differ much less in size than arms.
            var headSize = (0.45f * scale) + (0.55f * size);
            var middle = Place(headBone) + new Vector3(0, 0.07f * headSize, 0);
            body[bodyParts++] = new BodyPart(middle, middle, 0.1f * headSize);
        }

        club = new ClubPose(grip, clubTurn, s.Motion.ClubLength, s.Motion.Lie, s.Motion.Size, s.Motion.HandsReach, s.Club, scale, s.Fade);
        return true;
    }

    private int clubBone = -1;

    // ------------------------------------------------------------------ preparing the files

    /// <summary>Makes the swing files for your character, in the background, when they're needed or its skeleton changed.</summary>
    private void Prepare()
    {
        if (preparing is { IsCompleted: true } done)
        {
            preparing = null;
            if (done.IsCompletedSuccessfully)
            {
                prepared = done.Result;
                if (penumbra.Ready && plugin.Configuration.GolfSwings)
                    OfferClubs(prepared); // now, not at the first shot: it can take a moment
                nextSkeletonCheck = 0;
            }
            else
            {
                unavailable = "No golf swings for this character.";
                Plugin.Log.Warning($"Golf swings: {done.Exception?.GetBaseException().Message}");
            }
        }

        if (!plugin.Configuration.GolfSwings || !penumbra.Ready || preparing != null || BetweenAreas())
            return;

        var now = Environment.TickCount64;
        if (now < nextSkeletonCheck)
            return;
        nextSkeletonCheck = now + 1000;

        var character = LocalCharacter(out var draw);
        if (character == null || ((nint)draw == checkedDraw && (prepared != null || unavailable != null)))
            return;

        var skeleton = ReadSkeleton(draw);
        if (skeleton == null)
            return; // still loading

        var fingerprint = Fingerprint(skeleton);
        checkedDraw = (nint)draw;
        int Bone(string name) => skeleton.Has(name) ? skeleton[name] : -1;
        clubBone = Bone("n_buki_r");
        headBone = Bone("j_kao");
        for (var i = 0; i < BodyShape.Length; i++)
            bodyBones[i] = (Bone(BodyShape[i].From), Bone(BodyShape[i].To));
        if (prepared?.Fingerprint == fingerprint)
            return;

        prepared = null;
        if (failures < MaxFailures)
            unavailable = null;
        preparing = Task.Run(() => MakeFiles(skeleton, fingerprint));
    }

    /// <summary>Copies the character's skeleton (bone names and rest pose) out of the game.</summary>
    private static SwingSkeleton? ReadSkeleton(CharacterBase* draw)
    {
        var pose = draw->Skeleton->PartialSkeletons[0].GetHavokPose(0);
        if (pose == null || pose->Skeleton == null)
            return null;
        var hk = pose->Skeleton;
        var count = hk->Bones.Length;
        if (count is < 20 or > 2000 || hk->ParentIndices.Length != count || hk->ReferencePose.Length != count)
            return null;

        var names = new string[count];
        var parents = new short[count];
        var positions = new Vector3[count];
        var rotations = new Quaternion[count];
        for (var i = 0; i < count; i++)
        {
            names[i] = hk->Bones[i].Name.String ?? string.Empty;
            parents[i] = hk->ParentIndices[i];
            if (parents[i] >= i)
                return null; // parents always come first
            var rest = hk->ReferencePose[i];
            positions[i] = new Vector3(rest.Translation.X, rest.Translation.Y, rest.Translation.Z);
            rotations[i] = Quaternion.Normalize(new Quaternion(rest.Rotation.X, rest.Rotation.Y, rest.Rotation.Z, rest.Rotation.W));
        }

        // The race that is drawn (a glamour can change it), for ears and tail.
        var race = draw->GetModelType() == CharacterBase.ModelType.Human ? ((Human*)draw)->Customize.Race : (byte)0;
        return new SwingSkeleton(hk->Name.String ?? "skeleton", names, parents, positions, rotations)
        {
            Race = draw->GetModelType() == CharacterBase.ModelType.Human ? ((Human*)draw)->RaceSexId : 101,
            Tail = race == AuRa ? TailKind.Scaled : TailKind.Cat,
            Ears = race == Miqote && Array.IndexOf(names, "j_mimi_l") >= 0 && Array.IndexOf(names, "j_mimi_r") >= 0,
        };
    }

    private static string Fingerprint(SwingSkeleton s)
    {
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        w.Write(s.Name);
        w.Write(s.Race);
        w.Write((byte)s.Tail);
        w.Write(s.Ears);
        for (var i = 0; i < s.Bones.Length; i++)
        {
            w.Write(s.Bones[i]);
            w.Write(s.Parents[i]);
            foreach (var v in new[] { s.Positions[i].X, s.Positions[i].Y, s.Positions[i].Z, s.Rotations[i].X, s.Rotations[i].Y, s.Rotations[i].Z, s.Rotations[i].W })
                w.Write(v);
        }

        w.Flush();
        return Hash(stream.ToArray());
    }

    private static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data))[..12];

    /// <summary>Background thread: no game memory here, only the copied skeleton and the game's data files.</summary>
    private Prepared MakeFiles(SwingSkeleton skeleton, string fingerprint)
    {
        var lib = library ??= SwingLibrary.Load();
        var use = slots ??= SwingSlots.Find(SwingLibrary.Clubs);
        Directory.CreateDirectory(folder);

        // Every power level of every club. A fitter works on one swing at a time, so each thread has its own.
        var swings = new FittedSwing[SwingLibrary.Clubs][];
        for (var club = 0; club < swings.Length; club++)
            swings[club] = new FittedSwing[SwingLibrary.Levels];
        Parallel.For(0, SwingLibrary.Clubs * SwingLibrary.Levels, () => new SwingFitter(skeleton, lib.Bones), (i, _, fitter) =>
        {
            int club = i / SwingLibrary.Levels, level = i % SwingLibrary.Levels;
            swings[club][level] = fitter.Fit(lib.Clip(club, level));
            return fitter;
        }, _ => { });

        // On disk a medium one per club; the shot's own is written over it once the game plays it.
        var hips = skeleton["n_hara"];
        var files = new string[SwingLibrary.Clubs];
        for (var club = 0; club < files.Length; club++)
        {
            var medium = swings[club][SwingLibrary.Levels / 2];
            var stance = SwingStance.Default(medium.Ball);
            var stored = new FittedSwing
            {
                Positions = Array.ConvertAll(medium.Positions, p => (Vector3[])p.Clone()),
                Rotations = Array.ConvertAll(medium.Rotations, q => (Quaternion[])q.Clone()),
                Ball = medium.Ball,
                ClubLength = medium.ClubLength,
                Lie = medium.Lie,
                Size = medium.Size,
                HandsReach = medium.HandsReach,
            };
            for (var f = 0; f < stored.Positions.Length; f++)
            {
                stored.Positions[f][hips] = stance.Apply(stored.Positions[f][hips]);
                stored.Rotations[f][hips] = stance.Apply(stored.Rotations[f][hips]);
            }

            var data = PapWriter.Write(skeleton, stored, lib.Duration(club), 101, use[club].Animation);

            // The name holds the content, so a file never changes while the game or Penumbra may have it open.
            files[club] = Path.Combine(folder, $"{club}-{Hash(data)}.pap");
            if (!File.Exists(files[club]) || new FileInfo(files[club]).Length != data.Length)
            {
                var temporary = files[club] + ".tmp";
                File.WriteAllBytes(temporary, data);
                File.Move(temporary, files[club], overwrite: true);
            }
        }

        RemoveOldFiles(files);
        Plugin.Log.Debug($"Golf swings ready for {skeleton.Name} ({fingerprint}): {string.Join(", ", Array.ConvertAll(use, s => s.Key))}");
        // The club and the bones that carry it.
        var chain = new System.Collections.Generic.List<int>();
        for (int bone = skeleton["n_buki_r"]; bone >= 0; bone = skeleton.Parents[bone])
            chain.Insert(0, bone);
        return new Prepared(fingerprint, hips, files, swings, chain.ToArray(), MakeClubs(swings));
    }

    /// <summary>The clubs as game files. Null when this version of the game lays out such files differently.</summary>
    private ClubItemFiles? MakeClubs(FittedSwing[][] swings)
    {
        try
        {
            if (Plugin.DataManager.GetFile(ClubFiles.PatternModel)?.Data is not { } model || !ClubFiles.SameFormat(model) ||
                Plugin.DataManager.GetFile(ClubFiles.PatternMaterial)?.Data is not { } material || ClubFiles.Material(material, "0000000") == null)
            {
                Plugin.Log.Warning("Golf club item: the game's model files look different than expected.");
                return null;
            }

            var models = new ClubModel[swings.Length];
            for (var i = 0; i < models.Length; i++)
                models[i] = new ClubModel((SwingClub)i, swings[i][0].ClubLength, swings[i][0].Lie, swings[i][0].Size, swings[i][0].HandsReach);
            var palette = ClubFiles.Palette(models);
            var color = ClubFiles.Texture(palette, 'd');
            var shine = ClubFiles.Texture(palette, 's');

            // The names hold the content: the game keeps files it has loaded, so a changed club needs a new name.
            using var all = new MemoryStream();
            foreach (var m in models)
                all.Write(ClubFiles.Model(m, palette, string.Empty));
            all.Write(color);
            all.Write(shine);
            all.Write(material);
            var name = Hash(all.ToArray())[..6].ToLowerInvariant();

            var clubFolder = Directory.CreateDirectory(Path.Combine(folder, "clubs")).FullName;
            var paths = new System.Collections.Generic.Dictionary<string, string>();
            void Store(string gamePath, byte[] data)
            {
                var file = Path.Combine(clubFolder, Path.GetFileName(gamePath));
                if (!File.Exists(file) || !File.ReadAllBytes(file).AsSpan().SequenceEqual(data))
                    File.WriteAllBytes(file, data);
                paths[gamePath] = file;
            }

            Store(ClubFiles.TexturePath(name + "x", 'd'), color);
            Store(ClubFiles.TexturePath(name + "x", 's'), shine);
            Store(ClubFiles.MaterialPath(name + "x"), ClubFiles.Material(material, name + "x")!);
            var games = new string[models.Length];
            for (var i = 0; i < models.Length; i++)
            {
                games[i] = ClubFiles.ModelPath(name + i);
                Store(games[i], ClubFiles.Model(models[i], palette, ClubFiles.MaterialPath(name + "x")));
            }

            foreach (var old in Directory.GetFiles(clubFolder, "xivgolf_*"))
            {
                if (!paths.ContainsValue(old))
                    TryDelete(old);
            }

            return new ClubItemFiles(games, paths);
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning($"Golf club item: {ex.Message}");
            return null;
        }
    }

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex)
        {
            Plugin.Log.Debug($"Old swing file: {ex.Message}"); // in use: next time
        }
    }

    /// <summary>Files from an earlier version or another character's skeleton.</summary>
    private void RemoveOldFiles(string[] current)
    {
        foreach (var file in Directory.GetFiles(folder, "*.pap"))
        {
            if (Array.IndexOf(current, file) >= 0)
                continue;
            TryDelete(file);
        }
    }
}

using System.Collections.Generic;
using System.Numerics;
using XIVGolf.Windows;

namespace XIVGolf.Feedback;

/// <summary>
/// How loud a reaction is. Every event sits on one rung, and an event never uses a picture, sound or duration from a
/// rung above its own, so effects stay in proportion as features are added. Only <see cref="Rare"/> may touch the
/// whole screen. Every rung is skippable by the next input and never blocks it.
/// </summary>
public enum Tier
{
    /// <summary>The player's own input (club change, power lock): a button state and a short tick. No banner.</summary>
    Input = 0,

    /// <summary>Every hit and landing: the trail, the landing ring and the hit / landing sounds. No banner.</summary>
    Shot = 1,

    /// <summary>A good moment: one-line banner and a short chime, 2 s.</summary>
    Good = 2,

    /// <summary>A score or a hazard: banner with the score name (warning style for hazards) and a jingle, 2.5 s.</summary>
    Score = 3,

    /// <summary>Eagle or better, hole in one, course complete: the biggest banner, 3 s.</summary>
    Rare = 4,
}

/// <summary>Every golf event the player gets feedback for. Adding an event = one value here and one row in <see cref="Reactions.Table"/>.</summary>
public enum Reaction
{
    PowerLock,
    OnLine,
    Hit,
    Landing,
    HoleStart,
    Checkpoint,
    NiceShot,
    SoClose,
    LipOut,

    /// <summary>Holed with no round running (practice).</summary>
    Holed,
    OverPar,
    Bogey,
    Par,
    Birdie,
    Water,
    OutOfBounds,
    Hazard,
    Lost,
    EagleOrBetter,
    HoleInOne,
    CourseComplete,
}

/// <summary>One row of the ladder: the rung, the sound, and the banner's fixed title (null: no banner, or a title the event works out) and colour.</summary>
public sealed record ReactionStyle(Tier Tier, SoundEvent? Sound, string? Title, Vector3 Color, bool Warning = false);

/// <summary>The reaction ladder as one table. <see cref="FeedbackController"/> routes every event through it.</summary>
public static class Reactions
{
    public static readonly Vector3 Gold = new(1f, 0.84f, 0.3f);
    public static readonly Vector3 Green = new(0.55f, 0.95f, 0.55f);
    public static readonly Vector3 White = new(0.96f, 0.96f, 0.96f);
    public static readonly Vector3 Blue = new(0.45f, 0.75f, 1f);
    public static readonly Vector3 Red = new(1f, 0.45f, 0.4f);
    public static readonly Vector3 Grey = new(0.8f, 0.8f, 0.8f);

    public static readonly IReadOnlyDictionary<Reaction, ReactionStyle> Table = new Dictionary<Reaction, ReactionStyle>
    {
        // Tier 0: input
        [Reaction.PowerLock] = new(Tier.Input, SoundEvent.PowerLock, null, White),
        [Reaction.OnLine] = new(Tier.Input, SoundEvent.OnLine, null, White),

        // Tier 1: every shot
        [Reaction.Hit] = new(Tier.Shot, SoundEvent.Hit, null, White),
        [Reaction.Landing] = new(Tier.Shot, SoundEvent.Landing, null, White),

        // Tier 2: good moments
        [Reaction.HoleStart] = new(Tier.Good, SoundEvent.RoundStart, null, White),
        [Reaction.Checkpoint] = new(Tier.Good, SoundEvent.Checkpoint, HudText.BannerCheckpoint, Green),
        [Reaction.NiceShot] = new(Tier.Good, SoundEvent.GoodShot, HudText.BannerNiceShot, Green),
        [Reaction.SoClose] = new(Tier.Good, SoundEvent.GoodShot, HudText.BannerSoClose, Gold),
        [Reaction.LipOut] = new(Tier.Good, SoundEvent.Landing, HudText.BannerLipOut, Grey),

        // Tier 3: scores and hazards
        [Reaction.Holed] = new(Tier.Score, SoundEvent.Holed, HudText.BannerHoled, Gold),
        [Reaction.OverPar] = new(Tier.Score, SoundEvent.Holed, null, Grey),
        [Reaction.Bogey] = new(Tier.Score, SoundEvent.Holed, null, White),
        [Reaction.Par] = new(Tier.Score, SoundEvent.Holed, null, Green),
        [Reaction.Birdie] = new(Tier.Score, SoundEvent.Holed, null, Gold),
        [Reaction.Water] = new(Tier.Score, SoundEvent.Water, HudText.BannerSplash, Blue, Warning: true),
        [Reaction.OutOfBounds] = new(Tier.Score, SoundEvent.OutOfBounds, HudText.BannerOutOfBounds, Red, Warning: true),
        [Reaction.Hazard] = new(Tier.Score, SoundEvent.OutOfBounds, HudText.BannerHazard, Red, Warning: true),
        [Reaction.Lost] = new(Tier.Score, SoundEvent.Lost, HudText.BannerLost, Red, Warning: true),

        // Tier 4: rare
        [Reaction.EagleOrBetter] = new(Tier.Rare, SoundEvent.Holed, null, Gold),
        [Reaction.HoleInOne] = new(Tier.Rare, SoundEvent.Holed, null, Gold),
        [Reaction.CourseComplete] = new(Tier.Rare, SoundEvent.CourseComplete, HudText.BannerCourseComplete, Gold),
    };

    /// <summary>How long a banner of this rung stays on screen (s); 0 = the rung has no banner.</summary>
    public static double Seconds(Tier tier) => tier switch
    {
        Tier.Good => 3.5,
        Tier.Score => 4.0,
        Tier.Rare => 4.5,
        _ => 0,
    };

    /// <summary>The reaction for a hole finished in <paramref name="strokes"/> on a hole of <paramref name="par"/>.</summary>
    public static Reaction ForScore(int strokes, int par) => (strokes, strokes - par) switch
    {
        (1, _) => Reaction.HoleInOne,
        (_, <= -2) => Reaction.EagleOrBetter,
        (_, -1) => Reaction.Birdie,
        (_, 0) => Reaction.Par,
        (_, 1) => Reaction.Bogey,
        _ => Reaction.OverPar,
    };
}

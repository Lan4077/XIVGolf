using System;
using System.Collections.Generic;
using System.Numerics;
using XIVGolf.Course;
using XIVGolf.Physics;
using XIVGolf.Surfaces;
using XIVGolf.Windows;

namespace XIVGolf.Feedback;

public enum BannerStyle
{
    /// <summary>The plugin's own animated text (TrumpGothic font, pop-in, fade-out, detail line).</summary>
    Plugin,

    /// <summary>The game's own centre-screen text, the one used for mechanic call-outs (GimmickText).</summary>
    GameText,
}

[Serializable]
public sealed class FeedbackSettings
{
    /// <summary>Big on-screen announcements (score, hazards, checkpoints, good shots).</summary>
    public bool ShowBanners = true;

    /// <summary>How announcements are shown.</summary>
    public BannerStyle Style = BannerStyle.GameText;

    /// <summary>An arrow at the edge of the screen pointing to the pin (cup) when it is off-screen.</summary>
    public bool ShowPinArrow = true;

    /// <summary>Banner size multiplier.</summary>
    public float BannerScale = 1f;

    /// <summary>Vertical banner position, 0 = top of the screen, 1 = bottom.</summary>
    public float BannerHeight = 0.28f;

    /// <summary>Also announce good shots that stop near the pin ("NICE SHOT!", "SO CLOSE!").</summary>
    public bool AnnounceGoodShots = true;

    /// <summary>The first hole of the player's first game has had its word from the caddie (shown once, ever).</summary>
    public bool FirstTeeSeen;

    /// <summary>An arrow at the edge of the screen pointing to the ball when it is off-screen.</summary>
    public bool ShowBallArrow = true;

    /// <summary>Show the arrow only while a round is running.</summary>
    public bool BallArrowOnlyInRound = false;

    public SoundSettings Sounds = new();
}

/// <summary>
/// Turns golf events into on-screen text and sounds. Every event goes through the reaction ladder
/// (<see cref="Reactions.Table"/>): its rung decides the sound, whether there is a banner, and for how long.
/// Everything here is local to this client.
/// </summary>
public sealed class FeedbackController : IDisposable
{
    private readonly Plugin plugin;

    public FeedbackController(Plugin plugin)
    {
        this.plugin = plugin;
        Sounds = new SoundPlayer(plugin);
        Banners = new Banners(plugin);
    }

    public SoundPlayer Sounds { get; }
    public Banners Banners { get; }

    private FeedbackSettings Settings => plugin.Configuration.Feedback;

    public void Dispose()
    {
        Banners.Dispose();
        Sounds.Custom.Dispose();
    }

    public void Draw() => Banners.Draw();

    /// <summary>
    /// Plays an event's row of the ladder: its sound (at <paramref name="volume"/>) and, if its rung has one, its
    /// banner (<paramref name="title"/> and <paramref name="color"/> override the row's own). Returns the sounds that started.
    /// </summary>
    private List<SoundPlayer.Playing> React(Reaction reaction, string? title = null, string detail = "", float volume = 1f, bool after = false, Vector3? color = null)
    {
        var row = Reactions.Table[reaction];
        var started = row.Sound is { } sound ? Sounds.Play(sound, volume) : new List<SoundPlayer.Playing>();
        if ((title ?? row.Title) is { } text)
            Banners.Show(text, detail, color ?? row.Color, row.Tier, after, row.Warning);
        return started;
    }

    // ------------------------------------------------------------------ events

    /// <summary>The "strong hit" sound while it may still be playing (cut when the ball touches anything).</summary>
    private readonly List<SoundPlayer.Playing> strongHit = new();

    private ShotStats? strongHitShot;

    /// <summary>A power or spin hold started: the next input skips whatever banner is up (banners never block play).</summary>
    public void OnInputStarted() => Banners.Skip();

    /// <summary>The power was locked (tier 0: a short tick). Locking the spin is the hit itself.</summary>
    public void OnPowerLock() => React(Reaction.PowerLock);

    /// <summary>The aim just came on line with the pin: a quiet tick (the shot window says ON LINE, the ring glows gold).</summary>
    public void OnAimOnLine() => React(Reaction.OnLine);

    public void OnHit(float power01, ShotStats? shot)
    {
        var scale = Settings.Sounds.HitVolumeFollowsPower ? 0.35f + (0.65f * Math.Clamp(power01, 0f, 1f)) : 1f;
        Banners.Skip();
        React(Reaction.Hit, volume: scale);

        Sounds.FadeOut(strongHit);
        strongHitShot = null;
        if (shot != null && power01 >= Settings.Sounds.StrongHitPower)
        {
            strongHit.AddRange(Sounds.Play(SoundEvent.StrongHit));
            strongHitShot = shot;
        }
    }

    /// <summary>Every framework update: cut the strong-hit sound as soon as the ball touches a surface.</summary>
    public void Tick(Ball ball)
    {
        Sounds.Tick();
        if (pencilAt != 0 && Environment.TickCount64 >= pencilAt)
        {
            pencilAt = 0;
            Sounds.Play(SoundEvent.ScoreWritten);
        }

        if (strongHitShot == null)
            return;

        bool stop;
        lock (ball.Sync)
            stop = !ReferenceEquals(ball.Shot, strongHitShot) || strongHitShot.Touched || strongHitShot.Finished || ball.State != BallState.Flying;

        if (stop)
        {
            Sounds.FadeOut(strongHit);
            strongHitShot = null;
        }
    }

    public void OnFirstLanding() => React(Reaction.Landing);

    /// <summary>When the hole in play last started (Environment.TickCount64): the overlay flies an arc from the tee to the pin.</summary>
    public long? HoleIntroAt { get; private set; }

    /// <summary>The ball caught the rim and spun out.</summary>
    public void OnLipOut() => React(Reaction.LipOut);

    public void OnRoundStart(string holeName, int par, float? length = null)
    {
        HoleIntroAt = Environment.TickCount64;
        React(Reaction.HoleStart, HudText.BannerHoleTitle(holeName), HudText.BannerPar(par));
    }

    /// <summary>
    /// When the ball was last put back after a hazard or a lost ball (Environment.TickCount64): the overlay pulses a
    /// ring once at its new lie, so the player sees where it went.
    /// </summary>
    public long? NewLieAt { get; private set; }

    public void OnCheckpoint(string name) => React(Reaction.Checkpoint, detail: name);

    /// <summary>A shot ended without being holed.</summary>
    public void OnShotFinished(ShotStats shot, Vector3 ballPosition, Vector3? cup, int penalty)
    {
        var penaltyText = HudText.BannerPenalty(penalty);
        if (shot.InHazard || shot.Lost)
            NewLieAt = Environment.TickCount64;

        if (shot.InHazard)
        {
            React(
                shot.HazardKind switch
                {
                    SurfaceKind.Water => Reaction.Water,
                    SurfaceKind.OutOfBounds => Reaction.OutOfBounds,
                    _ => Reaction.Hazard,
                },
                detail: penaltyText);
            return;
        }

        if (shot.Lost)
        {
            React(Reaction.Lost, detail: penaltyText);
            return;
        }

        if (!Settings.AnnounceGoodShots || cup is not { } c)
            return;

        var toPin = Horizontal(ballPosition, c);
        if (shot.Total >= 25f && toPin <= MathF.Max(3f, shot.Total * 0.08f))
        {
            Sounds.PlayWii(WiiGolfPack.NiceShot);
            React(Reaction.NiceShot);
        }
    }

    /// <summary>When the pencil writes the hole's score on the card (ms tick, 0 = nothing pending): after the cup sound.</summary>
    private long pencilAt;

    /// <summary>The pencil follows the cup sound by this long, as the score goes on the card.</summary>
    private const long PencilDelayMs = 1100;

    /// <summary>The ball dropped in. <paramref name="result"/> is null when no round is running (practice).</summary>
    public void OnHoled(CourseManager.HoledInfo? result, ShotStats? shot, bool gimme = false)
    {
        var chipIn = shot != null && shot.LoftDegrees >= 5f && shot.Total >= 5f;
        var longPutt = shot != null && shot.LoftDegrees < 5f && shot.Total >= 10f;
        var howText = gimme ? HudText.BannerGimme : HudText.BannerHowHoled(chipIn, longPutt);
        var how = howText != null ? howText + HudText.BannerSeparator : string.Empty;
        PlayHoledVoice(result, chipIn, longPutt);

        if (result is not { } r)
        {
            React(Reaction.Holed, detail: howText ?? string.Empty);
            return;
        }

        pencilAt = Environment.TickCount64 + PencilDelayMs;
        var best = r.NewBest ? HudText.BannerSeparator + HudText.PersonalBest : string.Empty;
        React(Reactions.ForScore(r.Total, r.Par), HudText.BannerScore(r.Total, r.Par), $"{how}{r.HoleName}{HudText.BannerSeparator}{Ui.Plural(r.Total, "stroke")}{best}");

        if (r.GameOver && plugin.Course.Game is { } game)
        {
            var diff = game.Total - game.Course.Par;
            var sub = $"{Ui.Plural(game.Total, "stroke")}{HudText.BannerSeparator}{GameSession.VsPar(diff)}" + (game.NewBestTotal ? HudText.BannerSeparator + HudText.PersonalBest : string.Empty);
            React(Reaction.CourseComplete, detail: sub, after: true, color: diff <= 0 ? Reactions.Gold : Reactions.White);
        }
    }

    /// <summary>
    /// Wii Golf pack: crowd cheer for par or better, and the announcer: the score name if it's par or better
    /// (hole in one, albatross, eagle, birdie, par), otherwise "Chip in!" / "Nice in!" for a chip-in / long putt.
    /// </summary>
    private void PlayHoledVoice(CourseManager.HoledInfo? result, bool chipIn, bool longPutt)
    {
        if (!Sounds.WiiSounds)
            return;

        if (result is { } r)
        {
            var diff = r.Total - r.Par;
            if (r.Total == 1 || diff <= 0)
                Sounds.PlayWii(WiiGolfPack.Cheer);

            if (r.Total == 1)
            {
                Sounds.PlayWii(WiiGolfPack.HoleInOne);
                return;
            }

            switch (diff)
            {
                case <= -3:
                    Sounds.PlayWiiAny(WiiGolfPack.Albatross);
                    return;
                case -2:
                    Sounds.PlayWiiAny(WiiGolfPack.Eagle);
                    return;
                case -1:
                    Sounds.PlayWiiAny(WiiGolfPack.Birdie);
                    return;
                case 0:
                    Sounds.PlayWii(WiiGolfPack.Par);
                    return;
            }
        }

        if (chipIn)
            Sounds.PlayWii(WiiGolfPack.ChipIn);
        else if (longPutt)
            Sounds.PlayWii(WiiGolfPack.LongPutt);
    }

    private static float Horizontal(Vector3 a, Vector3 b) => new Vector2(a.X - b.X, a.Z - b.Z).Length();
}

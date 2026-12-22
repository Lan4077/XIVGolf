using XIVGolf.Course;

namespace XIVGolf.Windows;

/// <summary>
/// The in-play status, worded the same everywhere (shot window, game window, server info bar):
/// "Hole 1/1, Par 3, E".
/// </summary>
internal static class HudText
{
    // ------------------------------------------------------------------ banners (one wording everywhere)
    //
    // The caddie's voice (the whole guide: claude/voice-guide.md in the project): short, golf words, dry warmth.
    // "!" only for good news; trouble is said flat, with what it costs and what happens next. No jokes where
    // something can't be taken back.

    /// <summary>Between a banner's detail parts (wider than <see cref="Separator"/>: it sits under big text).</summary>
    public const string BannerSeparator = "  ·  ";

    public const string BannerCheckpoint = "CHECKPOINT";
    public const string BannerSplash = "IN THE WATER";
    public const string BannerOutOfBounds = "OUT OF BOUNDS";
    public const string BannerHazard = "HAZARD";
    public const string BannerLost = "BALL LOST";
    public const string BannerNiceShot = "GOOD SHOT!";
    public const string BannerSoClose = "TAP-IN RANGE";
    public const string BannerLipOut = "LIPPED OUT";

    /// <summary>How a hole ended when the last putt was given: the banner detail before the hole name.</summary>
    public const string BannerGimme = "Gimme";
    public const string BannerHoled = "IN THE HOLE!";
    public const string BannerCourseComplete = "ROUND COMPLETE";

    /// <summary>A best beaten (hole or round), as a banner detail and in the scorecard's ribbon.</summary>
    public const string PersonalBest = "Personal best";

    /// <summary>The shot pad's mark for a strike within the sweet spot.</summary>
    public const string PureStrike = "PURE STRIKE";

    /// <summary>The first hole of the player's very first game: a word from the caddie under the par.</summary>

    /// <summary>A hole's start: its name ("HOLE 2"), with the par as the detail ("PAR 4").</summary>
    public static string BannerHoleTitle(string holeName) => holeName.ToUpperInvariant();

    public static string BannerPar(int par) => $"PAR {par}";

    /// <summary>What a hazard or a lost ball costs and where the ball goes: "+1 · dropping at your last lie".</summary>
    public static string BannerPenalty(int penalty) =>
        penalty > 0 ? $"+{penalty}{BannerSeparator}dropping at your last lie" : "Dropping at your last lie";

    /// <summary>The score name as a banner title: "BIRDIE!", "PAR!", "BOGEY", "HOLE IN ONE!".</summary>
    public static string BannerScore(int total, int par)
    {
        var title = Round.ScoreName(total, par).ToUpperInvariant();
        return title.EndsWith('!') || total > par ? title : title + "!";
    }

    /// <summary>"Chip-in!" / "Long putt!" when the holing shot was one, else null.</summary>
    public static string? BannerHowHoled(bool chipIn, bool longPutt) => chipIn ? "Chip-in!" : longPutt ? "Long putt!" : null;

    /// <summary>Between the parts of a status line.</summary>
    public const string Separator = ", ";

    /// <summary>"Hole 2/9" in a game, "Hole 2" when a single hole is played (no hole count).</summary>
    public static string Hole(int index, int? count) => count is { } n ? $"Hole {index + 1}/{n}" : $"Hole {index + 1}";

    /// <summary>"Par 3".</summary>
    public static string Par(int par) => $"Par {par}";

    /// <summary>Score vs par over the holes finished so far (0 = even).</summary>
    public static int ScoreVsPar(GameSession game) => game.Total - game.ParSoFar;

    /// <summary>Par of the game's current hole (0 if the index is out of range).</summary>
    public static int HolePar(GameSession game)
    {
        var holes = game.Course.Holes;
        return game.HoleIndex >= 0 && game.HoleIndex < holes.Count ? holes[game.HoleIndex]?.Par ?? 0 : 0;
    }

    /// <summary>"Hole 1/1 · Par 3 · E" for a game.</summary>
    public static string Status(GameSession game) =>
        Hole(game.HoleIndex, game.Course.Holes.Count) + Separator + Par(HolePar(game)) + Separator + GameSession.VsPar(ScoreVsPar(game));
}

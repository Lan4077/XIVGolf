using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using XIVGolf.Course;

namespace XIVGolf.Windows;

/// <summary>
/// The "Course complete" card, like a mini-game's end screen: shown by itself (no title bar) in the middle of the
/// screen once a game is finished and its "COURSE COMPLETE!" call-out is over (no dim: the game stays visible). The
/// stroke count counts up, then the best-score ribbon, the stat tiles, a horizontal scorecard and the buttons fade in
/// one after another. It stands in for the game window once the round is complete (that window steps aside): RETRY
/// plays again, Courses ends the round and opens the course list, and the X in the corner (or Esc) ends the round and
/// leaves nothing on screen.
/// One font per line: AXIS for text and captions, TrumpGothic (ASCII only) for the big numbers and titles.
/// </summary>
public sealed class ResultsWindow : Window, IDisposable
{
    // The card is the scorecard material: paper with green print and dark ink (Palette.Paper, CardGreen, CardInk,
    // CardInkSoft, CardGold); the hand-drawn marks are pencil (ScoreMarks).
    private static readonly Vector4 CardBg = Palette.Paper;
    private static readonly Vector4 CardBorder = Palette.WithAlpha(Palette.CardGreen, 0.85f);
    private static readonly Vector4 TileBg = Palette.WithAlpha(Palette.CardGreen, 0.07f);

    private static readonly Vector4 RibbonTail = new(0.72f, 0.55f, 0.12f, 1f);
    private static readonly Vector4 MedalRibbonRed = new(0.75f, 0.2f, 0.18f, 1f);
    private static readonly Vector4 MedalRibbonBlue = new(0.2f, 0.36f, 0.7f, 1f);

    /// <summary>Minimum width of the card's content (unscaled); a long scorecard makes it wider.</summary>
    private const float CardWidth = 480f;

    /// <summary>Space between the card's edge and its content (unscaled), on top of the window padding.</summary>
    private const float Margin = 10f;

    /// <summary>
    /// How long after the last hole the card appears: the hole's banner (3.2 s) then "COURSE COMPLETE!" (4 s), see
    /// FeedbackController.OnHoled. Without banners it comes almost at once.
    /// </summary>
    private const double CalloutSeconds = 3.2 + 4.0;
    private const double NoCalloutSeconds = 1.2;

    // Intro timeline, seconds after the card opened.
    private const float CountStart = 0.2f;
    private const float CountSeconds = 0.6f;
    private const float FadeSeconds = 0.18f;
    private const float Stagger = 0.045f;

    /// <summary>When the stroke count has finished counting up; everything after it fades in from here.</summary>
    private const float RevealStart = CountStart + CountSeconds;

    /// <summary>Side of the close button's square hit area and of its X (unscaled).</summary>
    private const float CloseSize = Ui.MinTargetPx;
    private const float CloseCross = 8f;

    private enum Medal
    {
        None,
        Bronze,
        Silver,
        Gold,
    }

    /// <summary>The stat tiles' captions (their values, colours and tooltips are in <see cref="tileValues"/> etc.).</summary>
    /// <summary>The last tile is the shot of the round: HOLES IN ONE when there was one, else the CLOSEST approach.</summary>
    private static readonly string[] TileCaptions = { "BEST", "TIME", "PENALTIES", "LONGEST", "CLOSEST" };

    private readonly string[] tileCaptions = (string[])TileCaptions.Clone();

    private readonly Plugin plugin;
    private readonly MainWindow mainWindow;

    /// <summary>The plugin skin's colours, pushed in <see cref="PreDraw"/> and popped in <see cref="PostDraw"/>.</summary>
    private IDisposable? skin;

    /// <summary>The game and attempt the card was last shown for (it opens by itself only once per finished attempt).</summary>
    private GameSession? shownGame;
    private int shownAttempt;

    /// <summary>ImGui time when the card opened (the intro animation runs from it).</summary>
    private double openedAt;

    /// <summary>Seconds since <see cref="openedAt"/>, and the window's own alpha (Dalamud's fade-in), this frame.</summary>
    private float elapsed;
    private float baseAlpha = 1f;

    private bool showEarlier;

    /// <summary>The mouse button that skipped the intro is still held.</summary>
    private bool skipClickHeld;

    // The card's fixed texts, built once per shown game / attempt (see EnsureTexts): they don't change while it's open.
    private GameSession? textsGame;
    private int textsAttempt;
    private string subtitle = string.Empty;
    private string totalText = string.Empty;
    private string vsParText = string.Empty;
    private readonly string[] tileValues = new string[TileCaptions.Length];
    private readonly Vector4[] tileColors = new Vector4[TileCaptions.Length];

    public ResultsWindow(Plugin plugin, MainWindow mainWindow)
        : base(
            "Course complete##XIVGolfResults",
            ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.AlwaysAutoResize |
            ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings |
            ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoDocking |
            ImGuiWindowFlags.NoBackground,
            forceMainWindow: true)
    {
        this.plugin = plugin;
        this.mainWindow = mainWindow;

        // No title bar (the card draws its own X), and pinning / click-through (title bar menu) could never be undone.
        ShowCloseButton = false;
        AllowPinning = false;
        AllowClickthrough = false;
    }

    /// <summary>Nothing to release any more (the big font is <see cref="HudFonts.DisplayHuge"/>); kept for Plugin's Dispose call.</summary>
    public void Dispose()
    {
    }

    private HudFonts Fonts => plugin.Fonts;

    // ------------------------------------------------------------------ opening and closing

    /// <summary>Shows the card for the finished game again, without the intro.</summary>
    public void Show() => Open(false);

    /// <summary>
    /// The card was closed: if the game window isn't showing the finished game either, the round is over and ends
    /// (nothing is left to continue; its result is already saved).
    /// </summary>
    public override void OnClose()
    {
        if (plugin.Course.Game is { State: GameState.Finished })
            mainWindow.EndGame();
    }

    private void Open(bool animate)
    {
        if (plugin.Course.Game is not { State: GameState.Finished } game)
            return;

        shownGame = game;
        shownAttempt = game.Attempt;
        textsGame = null; // rebuilt on the next draw (the best score may have just changed)
        openedAt = ImGui.GetTime() - (animate ? 0.0 : 60.0);
        showEarlier = false;
        IsOpen = true;
        BringToFront();
    }

    /// <summary>
    /// Every frame, open or not: opens the card once per finished attempt when the call-out is over, and closes it
    /// when there's no finished game any more (retried, quit).
    /// </summary>
    public override void PreOpenCheck()
    {
        var game = plugin.Course.Game;
        if (game is not { State: GameState.Finished } || game.Ended is not { } ended)
        {
            if (IsOpen)
                IsOpen = false;
            return;
        }

        if (IsOpen || (ReferenceEquals(game, shownGame) && game.Attempt == shownAttempt))
            return;

        var delay = plugin.Configuration.Feedback.ShowBanners ? CalloutSeconds : NoCalloutSeconds;
        if ((DateTime.Now - ended).TotalSeconds >= delay)
            Open(true);
    }

    /// <summary>
    /// Pushes the skin colours. The card opens centred on the game's screen the first time (it sizes itself to its
    /// content); after that it stays wherever the player dragged it.
    /// </summary>
    public override void PreDraw()
    {
        // Colours only: style vars can't be pushed here (see Ui.PushSkin).
        skin?.Dispose();
        skin = Ui.PushSkin();

        var viewport = ImGuiHelpers.MainViewport;
        ImGui.SetNextWindowPos(viewport.Pos + (viewport.Size * 0.5f), ImGuiCond.FirstUseEver, new Vector2(0.5f, 0.5f));
    }

    /// <summary>Pops the skin colours pushed in <see cref="PreDraw"/>.</summary>
    public override void PostDraw()
    {
        skin?.Dispose();
        skin = null;
    }

    // ------------------------------------------------------------------ drawing

    public override void Draw()
    {
        if (plugin.Course.Game is not { State: GameState.Finished } game)
        {
            IsOpen = false;
            return;
        }

        using var skinStyle = Ui.PushSkinStyle();
        Ui.TrackWindow();
        EnsureTexts(game);
        baseAlpha = ImGui.GetStyle().Alpha;
        elapsed = (float)(ImGui.GetTime() - openedAt);

        // A click on the card during the intro skips it.
        if (elapsed < RevealStart + 1f && ImGui.IsWindowHovered() && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            openedAt -= 60.0;
            elapsed += 60f;
            skipClickHeld = true; // this click must not also press the button that just appeared under the cursor
        }

        if (skipClickHeld && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
            skipClickHeld = false;

        DrawCardBackground();

        using var bodyFont = Fonts.Body.Push();
        var scale = ImGuiHelpers.GlobalScale;
        var margin = Margin * scale;
        var columns = Scorecard.Measure(Fonts);
        var width = MathF.Max(MathF.Max(CardWidth * scale * Fonts.Scale, Scorecard.Width(columns, game.Course.Holes.Count)), TilesMinWidth());

        // First item of the card, so the cursor move is followed by the card's own items.
        var close = DrawCloseButton(width, margin);
        if (close)
        {
            IsOpen = false;
            return;
        }

        // Everything below is laid out over "width", starting "margin" in; this sets the card's size (both margins).
        ImGui.Indent(margin);
        ImGui.Dummy(new Vector2(width + margin, 4f * scale));

        DrawTitle(game, width);
        ImGui.Dummy(new Vector2(width, 6f * scale));
        DrawHero(game, width);
        DrawBestLine(game, width);
        ImGui.Dummy(new Vector2(width, 8f * scale));

        DrawTiles(width);
        ImGui.Dummy(new Vector2(width, 8f * scale));

        var next = DrawScorecard(game, width, columns);
        DrawEarlierAttempts(game, width, next);
        ImGui.Dummy(new Vector2(width, 6f * scale));

        DrawButtons(width, next + Stagger);
        DrawMoreButtons(game, width, next + (2f * Stagger));
        ImGui.Dummy(new Vector2(width, 4f * scale));
        ImGui.Unindent(margin);
    }

    /// <summary>Opacity (0..1) of a part that fades in from <paramref name="start"/> seconds after the card opened.</summary>
    private float Appear(float start) => Math.Clamp((elapsed - start) / FadeSeconds, 0f, 1f);

    /// <summary>Pushes the alpha of a part fading in from <paramref name="start"/> (on top of the window's own fade).</summary>
    private IDisposable FadeIn(float start) => ImRaii.PushStyle(ImGuiStyleVar.Alpha, baseAlpha * Appear(start));

    private static float EaseOut(float x) => 1f - ((1f - x) * (1f - x) * (1f - x));

    /// <summary>
    /// The X in the card's top-right corner: an invisible button with a cross drawn from two lines (no font glyph),
    /// a soft round highlight when hovered. It sits inside the content's right edge (the card is <paramref name="width"/>
    /// plus two <paramref name="margin"/>s wide), so it never widens the card. Returns true when clicked.
    /// </summary>
    private static bool DrawCloseButton(float width, float margin)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var size = CloseSize * scale;
        var start = ImGui.GetCursorScreenPos();
        var min = new Vector2(start.X + width + (2f * margin) - size, start.Y);

        ImGui.SetCursorScreenPos(min);
        var clicked = ImGui.InvisibleButton("##resClose", new Vector2(size, size));
        var hovered = ImGui.IsItemHovered();
        var held = ImGui.IsItemActive();
        ImGui.SetCursorScreenPos(start);

        var pad = (CloseSize - CloseCross) * scale / 2f;
        Ui.DrawCloseCross(ImGui.GetWindowDrawList(), min, min + new Vector2(size, size), hovered, held, true, pad, hovered ? Palette.CardInk : Palette.CardInkSoft);
        return clicked;
    }

    /// <summary>
    /// The card itself (the window has no background of its own): a dark panel with the window's rounding, a thin
    /// gold line along the top and a gold-tinted border.
    /// </summary>
    private static void DrawCardBackground()
    {
        var scale = ImGuiHelpers.GlobalScale;
        var dl = ImGui.GetWindowDrawList();
        var min = ImGui.GetWindowPos();
        var max = min + ImGui.GetWindowSize();
        var rounding = ImGui.GetStyle().WindowRounding;
        var inset = MathF.Max(rounding, 6f * scale);

        ImGui.PushClipRect(min, max, false);
        dl.AddRectFilled(min, max, ImGui.GetColorU32(CardBg), rounding);
        // Printed like a scorecard: a thin green border and a second, finer rule just inside it.
        dl.AddRect(min, max, ImGui.GetColorU32(CardBorder), rounding, ImDrawFlags.None, 1.5f * scale);
        dl.AddRect(min + new Vector2(inset, inset), max - new Vector2(inset, inset), ImGui.GetColorU32(Palette.WithAlpha(Palette.CardGreen, 0.6f)), 1f, ImDrawFlags.None, 1f * scale);
        ImGui.PopClipRect();
    }

    // ------------------------------------------------------------------ text helpers (one font per call)

    private static Vector2 TextSize(IFontHandle font, string text)
    {
        using (font.Push())
            return ImGui.CalcTextSize(text);
    }

    /// <summary>Draws text in <paramref name="font"/>; the font stays pushed while the text is added (it may live on its own texture).</summary>
    private static void DrawText(ImDrawListPtr dl, IFontHandle font, Vector2 pos, uint col, string text)
    {
        using (font.Push())
            dl.AddText(ImGui.GetFont(), ImGui.GetFontSize(), pos, col, text);
    }

    /// <summary>A line of text centred over <paramref name="width"/>.</summary>
    private static void CenteredText(IFontHandle font, string text, Vector4 color, float width)
    {
        var size = TextSize(font, text);
        var p = ImGui.GetCursorScreenPos();
        DrawText(ImGui.GetWindowDrawList(), font, p + new Vector2(MathF.Max(0f, (width - size.X) / 2f), 0f), ImGui.GetColorU32(color), text);
        ImGui.Dummy(new Vector2(width, size.Y));
    }

    // ------------------------------------------------------------------ hero: title, strokes, score, medal

    /// <summary>"ROUND COMPLETE" (TrumpGothic 34), then "Course name · 9 holes · par 30" (AXIS).</summary>
    private void DrawTitle(GameSession game, float width)
    {
        using (FadeIn(0f))
            CenteredText(Fonts.DisplayLarge, HudText.BannerCourseComplete, Palette.CardGreen, width);

        using (FadeIn(0.05f))
            CenteredText(Fonts.Body, subtitle, Palette.CardInkSoft, width);
    }

    /// <summary>
    /// The medal (if any), the big stroke count counting up with "STROKES" under it, and the score pill with "TO PAR"
    /// under it (gold under par, white at E, grey over par, as in the shot window).
    /// </summary>
    private void DrawHero(GameSession game, float width)
    {
        var dl = ImGui.GetWindowDrawList();
        var scale = ImGuiHelpers.GlobalScale;
        var diff = game.Total - game.Course.Par;
        var medal = MedalFor(game);

        const string strokesCaption = "STROKES";
        const string parCaption = "TO PAR";
        var hugeFont = Fonts.DisplayHuge;
        var numSize = TextSize(hugeFont, totalText);
        var numWidth = MathF.Max(numSize.X, TextSize(hugeFont, "00").X);
        var numHeight = numSize.Y;
        var captionHeight = TextSize(Fonts.Caption, strokesCaption).Y;

        var vsText = vsParText;
        var vsSize = TextSize(Fonts.DisplayLarge, vsText);
        var pillHeight = vsSize.Y + (4f * scale);
        var pillWidth = MathF.Max(pillHeight * 1.5f, vsSize.X + (24f * scale));
        var pillBlock = MathF.Max(pillWidth, TextSize(Fonts.Caption, parCaption).X);

        var medalRadius = MathF.Round(numHeight * 0.26f);
        var medalBlock = medal == Medal.None ? 0f : (medalRadius * 2f) + (20f * scale);
        var gap = 24f * scale;

        var p = ImGui.GetCursorScreenPos();
        var x = p.X + MathF.Max(0f, (width - (medalBlock + numWidth + gap + pillBlock)) / 2f);

        if (medal != Medal.None)
        {
            using (FadeIn(RevealStart))
            {
                // A small pop as it appears.
                var r = medalRadius * (0.75f + (0.25f * EaseOut(Appear(RevealStart))));
                var center = new Vector2(x + medalRadius, p.Y + (numHeight / 2f) + (0.45f * medalRadius));
                DrawMedal(dl, center, r, medal);
            }

            x += medalBlock;
        }

        // The stroke count, counting up from 0.
        var t = Math.Clamp((elapsed - CountStart) / CountSeconds, 0f, 1f);
        var shownText = $"{(int)MathF.Round(game.Total * EaseOut(t))}";
        var shownSize = TextSize(hugeFont, shownText);
        DrawText(dl, hugeFont, new Vector2(x + ((numWidth - shownSize.X) / 2f), p.Y), ImGui.GetColorU32(diff < 0 ? Palette.CardGold : Palette.CardInk), shownText);
        var strokesSize = TextSize(Fonts.Caption, strokesCaption);
        DrawText(dl, Fonts.Caption, new Vector2(x + ((numWidth - strokesSize.X) / 2f), p.Y + numHeight), ImGui.GetColorU32(Palette.CardInkSoft), strokesCaption);
        x += numWidth + gap;

        using (FadeIn(RevealStart))
        {
            var (fill, ink) = PillColors(diff);
            var pillMin = new Vector2(x + ((pillBlock - pillWidth) / 2f), p.Y + ((numHeight - pillHeight) / 2f));
            var pillMax = pillMin + new Vector2(pillWidth, pillHeight);
            dl.AddRectFilled(pillMin, pillMax, ImGui.GetColorU32(fill), pillHeight / 2f);
            DrawText(dl, Fonts.DisplayLarge, pillMin + new Vector2((pillWidth - vsSize.X) / 2f, (pillHeight - vsSize.Y) / 2f), ImGui.GetColorU32(ink), vsText);
            var parSize = TextSize(Fonts.Caption, parCaption);
            DrawText(dl, Fonts.Caption, new Vector2(x + ((pillBlock - parSize.X) / 2f), p.Y + numHeight), ImGui.GetColorU32(Palette.CardInkSoft), parCaption);
        }

        ImGui.Dummy(new Vector2(width, numHeight + captionHeight));
    }

    /// <summary>The score pill's colours, as in the shot window: gold under par, white at E, grey over par.</summary>
    private static (Vector4 Fill, Vector4 Ink) PillColors(int diff) =>
        diff < 0
            ? (Palette.RibbonGold, Palette.InkOnGold)
            : diff == 0
                ? (Palette.CardGreen, Palette.Paper)
                : (Palette.CardInkSoft, Palette.Paper);

    /// <summary>Over par still wins bronze up to this many strokes: about one per three holes (at least one).</summary>
    private static int BronzeLimit(GameSession game) => Math.Max(1, (int)MathF.Round(game.Course.Holes.Count / 3f));

    /// <summary>The medal for a finished game (visual only): gold under par, silver at par, bronze a little over.</summary>
    private static Medal MedalFor(GameSession game)
    {
        var diff = game.Total - game.Course.Par;
        if (diff < 0)
            return Medal.Gold;
        if (diff == 0)
            return Medal.Silver;
        return diff <= BronzeLimit(game) ? Medal.Bronze : Medal.None;
    }

    /// <summary>A medal: a round face with two rims and a glint, hanging from a red and blue ribbon in a V.</summary>
    private static void DrawMedal(ImDrawListPtr dl, Vector2 c, float r, Medal medal)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var (face, rim) = medal switch
        {
            Medal.Gold => (new Vector4(0.96f, 0.78f, 0.22f, 1f), new Vector4(0.62f, 0.45f, 0.08f, 1f)),
            Medal.Silver => (new Vector4(0.82f, 0.84f, 0.88f, 1f), new Vector4(0.48f, 0.5f, 0.55f, 1f)),
            _ => (new Vector4(0.80f, 0.52f, 0.28f, 1f), new Vector4(0.48f, 0.28f, 0.12f, 1f)),
        };

        // Corners top-left, top-right, bottom-right, bottom-left: clockwise on screen (y down), as AA filling wants.
        var top = c.Y - (r * 1.9f);
        var join = c.Y - (r * 0.55f);
        dl.AddQuadFilled(
            new Vector2(c.X + (r * 0.35f), top),
            new Vector2(c.X + (r * 0.95f), top),
            new Vector2(c.X + (r * 0.35f), join),
            new Vector2(c.X - (r * 0.25f), join),
            ImGui.GetColorU32(MedalRibbonBlue));
        dl.AddQuadFilled(
            new Vector2(c.X - (r * 0.95f), top),
            new Vector2(c.X - (r * 0.35f), top),
            new Vector2(c.X + (r * 0.25f), join),
            new Vector2(c.X - (r * 0.35f), join),
            ImGui.GetColorU32(MedalRibbonRed));

        dl.AddCircleFilled(c, r, ImGui.GetColorU32(face));
        dl.AddCircle(c, r, ImGui.GetColorU32(rim), 0, 1.5f * scale);
        dl.AddCircle(c, r * 0.72f, ImGui.GetColorU32(rim), 0, 1.2f * scale);
        dl.AddCircleFilled(c + new Vector2(-r * 0.38f, -r * 0.38f), r * 0.14f, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.45f)));
    }

    // ------------------------------------------------------------------ best score

    /// <summary>A gold "PERSONAL BEST" ribbon when the best was beaten, otherwise a quiet line about the best.</summary>
    private void DrawBestLine(GameSession game, float width)
    {
        using var fade = FadeIn(RevealStart + Stagger);
        var par = game.Course.Par;
        ImGui.Dummy(new Vector2(width, 4f * ImGuiHelpers.GlobalScale));

        if (game.NewBestTotal)
        {
            DrawRibbon(HudText.PersonalBest.ToUpperInvariant(), width);
            if (game.PreviousBestTotal is { } was)
                CenteredText(Fonts.Caption, $"Previous best: {was} ({GameSession.VsPar(was - par)})", Palette.CardInkSoft, width);
            return;
        }

        var line = game.PreviousBestTotal is not { } prev
            ? "First round on this course."
            : game.Total == prev
                ? $"Same as your best ({prev})."
                : $"{game.Total - prev} off your best ({prev}, {GameSession.VsPar(prev - par)})";
        CenteredText(Fonts.Body, line, Palette.CardInkSoft, width);
    }

    /// <summary>A gold ribbon band with dark TrumpGothic text and forked ends, centred over <paramref name="width"/>.</summary>
    private void DrawRibbon(string text, float width)
    {
        var dl = ImGui.GetWindowDrawList();
        var scale = ImGuiHelpers.GlobalScale;
        var size = TextSize(Fonts.Display, text);
        var height = size.Y + (6f * scale);
        var band = size.X + (32f * scale);
        var tail = height * 0.8f;
        var drop = 3f * scale;
        var p = ImGui.GetCursorScreenPos();
        var x0 = p.X + ((width - band) / 2f);
        var x1 = x0 + band;

        // The ends sit a little lower and darker, like a folded ribbon; the band is drawn over them.
        var tailColor = ImGui.GetColorU32(RibbonTail);
        ForkedEnd(dl, x0 + (tail * 0.3f), x0 - tail, p.Y + drop, p.Y + height + drop, tailColor);
        ForkedEnd(dl, x1 - (tail * 0.3f), x1 + tail, p.Y + drop, p.Y + height + drop, tailColor);
        dl.AddRectFilled(new Vector2(x0, p.Y), new Vector2(x1, p.Y + height), ImGui.GetColorU32(Palette.RibbonGold));
        DrawText(dl, Fonts.Display, new Vector2(x0 + ((band - size.X) / 2f), p.Y + ((height - size.Y) / 2f)), ImGui.GetColorU32(Palette.InkOnGold), text);
        ImGui.Dummy(new Vector2(width, height + drop));
    }

    /// <summary>A ribbon end from <paramref name="inner"/> out to <paramref name="outer"/>, with a V cut into its tip.</summary>
    private static void ForkedEnd(ImDrawListPtr dl, float inner, float outer, float top, float bottom, uint color)
    {
        var mid = (top + bottom) / 2f;
        var notch = outer + ((inner - outer) * 0.4f);
        Triangle(dl, new Vector2(outer, top), new Vector2(inner, top), new Vector2(notch, mid), color);
        Triangle(dl, new Vector2(notch, mid), new Vector2(inner, bottom), new Vector2(outer, bottom), color);
        Triangle(dl, new Vector2(notch, mid), new Vector2(inner, top), new Vector2(inner, bottom), color);
    }

    /// <summary>A filled triangle, its corners put in clockwise screen order first (anti-aliased filling expects it).</summary>
    private static void Triangle(ImDrawListPtr dl, Vector2 a, Vector2 b, Vector2 c, uint color)
    {
        var cross = ((b.X - a.X) * (c.Y - a.Y)) - ((b.Y - a.Y) * (c.X - a.X));
        if (cross < 0f)
            dl.AddTriangleFilled(a, c, b, color);
        else
            dl.AddTriangleFilled(a, b, c, color);
    }

    // ------------------------------------------------------------------ stat tiles

    /// <summary>The narrowest the tile row can be with every caption fitting inside its tile (larger text sizes).</summary>
    private float TilesMinWidth()
    {
        var scale = ImGuiHelpers.GlobalScale;
        var widest = 0f;
        foreach (var caption in new[] { "HOLES IN ONE", "PENALTIES", "LONGEST", "CLOSEST" })
            widest = MathF.Max(widest, TextSize(Fonts.Caption, caption).X);
        return (TileCaptions.Length * (widest + (12f * scale))) + (8f * scale * (TileCaptions.Length - 1));
    }

    /// <summary>BEST, TIME, PENALTIES, LONGEST and HOLES IN ONE: small captions over TrumpGothic values, one tile each.</summary>
    private void DrawTiles(float width)
    {
        var dl = ImGui.GetWindowDrawList();
        var scale = ImGuiHelpers.GlobalScale;
        var count = TileCaptions.Length;
        var gap = 8f * scale;
        var tileWidth = (width - (gap * (count - 1))) / count;
        var pad = 6f * scale;
        var captionHeight = TextSize(Fonts.Caption, "A").Y;
        var valueHeight = TextSize(Fonts.Display, "0").Y;
        var tileHeight = pad + captionHeight + (2f * scale) + valueHeight + pad;
        var p = ImGui.GetCursorScreenPos();

        for (var i = 0; i < count; i++)
        {
            using (FadeIn(RevealStart + ((2 + i) * Stagger)))
            {
                var min = p + new Vector2(i * (tileWidth + gap), 0f);
                var max = min + new Vector2(tileWidth, tileHeight);
                dl.AddRectFilled(min, max, ImGui.GetColorU32(TileBg), 6f * scale);

                var capSize = TextSize(Fonts.Caption, tileCaptions[i]);
                DrawText(dl, Fonts.Caption, new Vector2(min.X + ((tileWidth - capSize.X) / 2f), min.Y + pad), ImGui.GetColorU32(Palette.CardInkSoft), tileCaptions[i]);
                var valSize = TextSize(Fonts.Display, tileValues[i]);
                DrawText(dl, Fonts.Display, new Vector2(min.X + ((tileWidth - valSize.X) / 2f), min.Y + pad + captionHeight + (2f * scale)), ImGui.GetColorU32(tileColors[i]), tileValues[i]);
            }
        }

        ImGui.Dummy(new Vector2(width, tileHeight));
    }

    /// <summary>
    /// Builds the card's fixed texts (subtitle, total, score vs par, the stat tiles) for <paramref name="game"/>, once
    /// per game and attempt; <see cref="Open"/> forces a rebuild.
    /// </summary>
    private void EnsureTexts(GameSession game)
    {
        if (ReferenceEquals(textsGame, game) && textsAttempt == game.Attempt)
            return;

        textsGame = game;
        textsAttempt = game.Attempt;

        var course = game.Course;
        var par = course.Par;
        subtitle = course.Name + HudText.Separator + Ui.Plural(course.Holes.Count, "hole") + HudText.Separator + $"par {par}";
        totalText = $"{game.Total}";
        vsParText = GameSession.VsPar(game.Total - par);

        var best = plugin.Course.FindRecord(course)?.BestTotal;
        var penalties = game.PenaltiesTotal;
        var holesInOne = game.HolesInOne;

        // BEST, TIME, PENALTIES, LONGEST, HOLES IN ONE (as TileCaptions).
        tileValues[0] = best is { } b ? $"{b}" : "-";
        tileValues[1] = game.Ended is { } end ? FormatTime(end - game.Started) : "-";
        tileValues[2] = $"{penalties}";
        tileValues[3] = game.LongestShot > 0f ? Ui.Yalms(game.LongestShot, 0) : "-";
        // Shot of the round (peak-end): a hole in one beats everything; else the closest approach.
        tileCaptions[4] = holesInOne > 0 ? "HOLES IN ONE" : "CLOSEST";
        tileValues[4] = holesInOne > 0 ? $"{holesInOne}" : game.ClosestApproach is { } close ? Ui.Yalms(close) : "-";

        tileColors[0] = game.NewBestTotal ? Palette.CardGold : Palette.CardInk;
        tileColors[1] = Palette.CardInk;
        tileColors[2] = penalties > 0 ? Palette.CardInk : Palette.CardInkSoft;
        tileColors[3] = Palette.CardInk;
        tileColors[4] = holesInOne > 0 || game.ClosestApproach is <= 3f ? Palette.CardGold : game.ClosestApproach != null ? Palette.CardInk : Palette.CardInkSoft;

    }

    /// <summary>"3:07", or "1:02:45" past an hour.</summary>
    private static string FormatTime(TimeSpan span)
    {
        var seconds = Math.Max(0L, (long)span.TotalSeconds);
        var hours = seconds / 3600;
        var minutes = seconds / 60 % 60;
        var secs = seconds % 60;
        return hours > 0 ? Ui.Inv($"{hours}:{minutes:00}:{secs:00}") : Ui.Inv($"{seconds / 60}:{secs:00}");
    }

    // ------------------------------------------------------------------ scorecard

    /// <summary>The shared scorecard (<see cref="Scorecard"/>), its rows fading in one after another. Returns when the next part starts.</summary>
    private float DrawScorecard(GameSession game, float width, Scorecard.Columns columns)
    {
        var start = RevealStart + (7 * Stagger);
        var blocks = Scorecard.Draw(game, width, columns, Fonts, -1, row => FadeIn(start + (row * Stagger)), "##resCard");
        return start + (3 * blocks * Stagger);
    }

    // ------------------------------------------------------------------ earlier attempts, buttons

    /// <summary>The attempts before this one (kept by Retry), folded away behind a quiet toggle.</summary>
    private void DrawEarlierAttempts(GameSession game, float width, float start)
    {
        if (game.Previous.Count == 0)
            return;

        using var fade = FadeIn(start);
        ImGui.Dummy(new Vector2(width, 2f * ImGuiHelpers.GlobalScale));
        var label = $"{(showEarlier ? "Hide" : "Show")} earlier attempts ({game.Previous.Count})###resEarlier";
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, (width - Ui.ButtonWidth(label)) / 2f));
        if (QuietButton(label))
            showEarlier = !showEarlier;
        if (!showEarlier)
            return;

        for (var k = game.Previous.Count - 1; k >= 0; k--)
            CenteredText(Fonts.Body, MainWindow.AttemptLine(game.Previous[k]), Palette.CardInkSoft, width);
    }

    /// <summary>RETRY (gold, primary) and "Courses" side by side. Both close the card and do what the game page's buttons do.</summary>
    private void DrawButtons(float width, float start)
    {
        using var fade = FadeIn(start);
        // Not clickable until fully shown (and not by the click that skipped the intro).
        using var notYet = ImRaii.Disabled(Appear(start) < 1f || skipClickHeld);
        var scale = ImGuiHelpers.GlobalScale;
        var spacing = ImGui.GetStyle().ItemSpacing.X;

        using (Fonts.BodyLarge.Push())
        {
            // Grows with the text size: wide enough for either label, tall enough for the line.
            var labelW = MathF.Max(ImGui.CalcTextSize("Courses").X, ImGui.CalcTextSize("RETRY").X);
            var size = new Vector2(MathF.Max(170f * scale, labelW + (40f * scale)), MathF.Max(40f * scale, ImGui.GetTextLineHeight() + (14f * scale)));
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, (width - (size.X * 2f) - spacing) / 2f));
            if (Ui.SelectableButton("RETRY##resRetry", true, size, notchOn: Palette.Paper))
            {
                IsOpen = false;
                plugin.Course.RetryGame();
            }

            ImGui.SameLine();
            bool menu;
            using (ImRaii.PushColor(ImGuiCol.Button, Palette.WithAlpha(Palette.CardGreen, 0.12f))
                       .Push(ImGuiCol.ButtonHovered, Palette.WithAlpha(Palette.CardGreen, 0.22f))
                       .Push(ImGuiCol.ButtonActive, Palette.WithAlpha(Palette.CardGreen, 0.32f))
                       .Push(ImGuiCol.Text, Palette.CardGreen))
                menu = ImGui.Button("Courses##resMenu", size);
            if (menu)
            {
                IsOpen = false;
                mainWindow.QuitToCourses();
            }
        }
    }

    /// <summary>When "Copy result" was last clicked (ImGui time): it says "Copied" for a moment.</summary>
    private double copiedAt = double.MinValue;

    /// <summary>Under RETRY / Courses, quieter: Copy result (one line for chat: "XIV Golf: The Gold Saucer, 2 strokes (-1), par 3").</summary>
    private void DrawMoreButtons(GameSession game, float width, float start)
    {
        using var fade = FadeIn(start);
        using var notYet = ImRaii.Disabled(Appear(start) < 1f || skipClickHeld);
        var copied = ImGui.GetTime() - copiedAt < 1.5;
        var copyLabel = copied ? "Copied" : "Copy result";
        var style = ImGui.GetStyle();
        var w = ImGui.CalcTextSize("Copy result").X + (style.FramePadding.X * 2f);
        ImGui.Dummy(new Vector2(0f, 2f * ImGuiHelpers.GlobalScale));
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, (width - w) / 2f));
        if (QuietButton($"{copyLabel}###resCopy"))
        {
            var diff = game.Total - game.Course.Par;
            ImGui.SetClipboardText($"XIV Golf: {game.Course.Name}, {Ui.Plural(game.Total, "stroke")} ({GameSession.VsPar(diff)}), par {game.Course.Par}");
            copiedAt = ImGui.GetTime();
        }
    }

    /// <summary>A text-style button: no background until hovered, grey text.</summary>
    private static bool QuietButton(string label)
    {
        using var colors = ImRaii.PushColor(ImGuiCol.Button, new Vector4(0f, 0f, 0f, 0f))
            .Push(ImGuiCol.ButtonHovered, Palette.WithAlpha(Palette.CardGreen, 0.10f))
            .Push(ImGuiCol.ButtonActive, Palette.WithAlpha(Palette.CardGreen, 0.18f))
            .Push(ImGuiCol.Text, Palette.CardInkSoft);
        return ImGui.Button(label);
    }
}

/// <summary>
/// The scorecard's marks around a hole's score, in pencil (the only hand-drawn strokes in the plugin): circle =
/// birdie, double circle = eagle or better, square = bogey, double square = double bogey or worse, none for par.
/// Each mark wobbles a little, the same way every frame (seeded by the hole), and a loop overshoots its start as a
/// hand does. A new score is drawn in over a moment (<c>written</c> 0..1).
/// </summary>
internal static class ScoreMarks
{
    /// <summary>The pencil's colour: dark on paper, light on a window (set by <see cref="Scorecard"/>).</summary>
    public static Vector4 Ink { get; set; } = Palette.Pencil;

    /// <summary>Space between the two rings of a double mark.</summary>
    public static float Gap => 2.5f * ImGuiHelpers.GlobalScale;

    /// <summary>Radius (or half side) of a mark around a number <paramref name="textWidth"/> wide, in the current font.</summary>
    public static float Radius(float textWidth) =>
        MathF.Max((ImGui.GetTextLineHeight() * 0.5f) + ImGuiHelpers.GlobalScale, (textWidth * 0.5f) + (3f * ImGuiHelpers.GlobalScale));

    private static float Thickness => 1.35f * ImGuiHelpers.GlobalScale;

    /// <summary>Draws the mark for a score <paramref name="vsPar"/> around <paramref name="center"/>.</summary>
    public static void Draw(ImDrawListPtr dl, Vector2 center, float radius, int vsPar, int seed = 0, float written = 1f)
    {
        if (vsPar == 0 || written <= 0f)
            return;

        var col = ImGui.GetColorU32(Ink);
        var gap = Gap;
        var doubled = vsPar <= -2 || vsPar >= 2;

        // A double mark: the inner one first, then the outer (each takes half the writing time).
        var first = doubled ? Math.Clamp(written * 2f, 0f, 1f) : written;
        var second = doubled ? Math.Clamp((written * 2f) - 1f, 0f, 1f) : 0f;
        if (vsPar < 0)
        {
            Loop(dl, center, radius, seed * 7 + 1, first, col);
            if (doubled)
                Loop(dl, center, radius + gap, seed * 7 + 3, second, col);
        }
        else
        {
            Box(dl, center, radius, seed * 7 + 2, first, col);
            if (doubled)
                Box(dl, center, radius + gap, seed * 7 + 5, second, col);
        }
    }

    /// <summary>Two quick pencil strokes under a total (the card is done).</summary>
    public static void Underline(ImDrawListPtr dl, Vector2 min, Vector2 max, int seed)
    {
        var col = ImGui.GetColorU32(Ink);
        var s = ImGuiHelpers.GlobalScale;
        var w = max.X - min.X;
        var y = max.Y + (1.5f * s);
        Stroke(dl, new Vector2(min.X - (3f * s), y), new Vector2(min.X + w + (4f * s), y - (1.2f * s)), seed + 11, col);
        Stroke(dl, new Vector2(min.X - (1f * s), y + (2.6f * s)), new Vector2(min.X + w + (2f * s), y + (2.2f * s)), seed + 13, col);
    }

    /// <summary>A hand-drawn loop: a slightly uneven circle that starts at about 10 o'clock and overshoots its start.</summary>
    private static void Loop(ImDrawListPtr dl, Vector2 c, float r, int seed, float progress, uint col)
    {
        if (progress <= 0f)
            return;
        const int n = 26;
        var sweep = (MathF.Tau + 0.55f) * progress;
        var start = -2.3f + (Jitter(seed, 0) * 0.3f);
        var prev = Vector2.Zero;
        for (var k = 0; k <= n; k++)
        {
            var a = start + (sweep * k / n);
            var wobble = 1f + (0.05f * MathF.Sin((3f * a) + seed)) + (0.03f * Jitter(seed, k));
            var pt = c + new Vector2(MathF.Cos(a) * r * 1.06f * wobble, MathF.Sin(a) * r * wobble);
            if (k > 0)
                dl.AddLine(prev, pt, col, Thickness);
            prev = pt;
        }
    }

    /// <summary>A hand-drawn square: four strokes, each a little off true, the corners overshooting.</summary>
    private static void Box(ImDrawListPtr dl, Vector2 c, float h, int seed, float progress, uint col)
    {
        if (progress <= 0f)
            return;
        var s = ImGuiHelpers.GlobalScale;
        Span<Vector2> corners = stackalloc Vector2[4];
        corners[0] = c + new Vector2(-h, -h) + (new Vector2(Jitter(seed, 1), Jitter(seed, 2)) * s);
        corners[1] = c + new Vector2(h, -h) + (new Vector2(Jitter(seed, 3), Jitter(seed, 4)) * s);
        corners[2] = c + new Vector2(h, h) + (new Vector2(Jitter(seed, 5), Jitter(seed, 6)) * s);
        corners[3] = c + new Vector2(-h, h) + (new Vector2(Jitter(seed, 7), Jitter(seed, 8)) * s);
        for (var e = 0; e < 4; e++)
        {
            var t = Math.Clamp((progress * 4f) - e, 0f, 1f);
            if (t <= 0f)
                break;
            var a = corners[e];
            var b = corners[(e + 1) % 4];
            var dir = Vector2.Normalize(b - a);
            var from = a - (dir * 1.2f * s);
            var to = b + (dir * 1.2f * s);
            Stroke(dl, from, Vector2.Lerp(from, to, t), seed + e, col);
        }
    }

    /// <summary>One straight pencil stroke with a faint bow.</summary>
    private static void Stroke(ImDrawListPtr dl, Vector2 a, Vector2 b, int seed, uint col)
    {
        var mid = (a + b) * 0.5f;
        var len = Vector2.Distance(a, b);
        if (len < 0.5f)
            return;
        var normal = new Vector2(-(b.Y - a.Y), b.X - a.X) / len;
        var bowed = mid + (normal * (0.6f * Jitter(seed, 9) * ImGuiHelpers.GlobalScale));
        dl.AddBezierQuadratic(a, bowed, b, col, Thickness);
    }

    /// <summary>A fixed pseudo-random value in -1..1 for (seed, index): the same wobble every frame.</summary>
    private static float Jitter(int seed, int index)
    {
        var h = (uint)((seed * 73856093) ^ (index * 19349663));
        h ^= h >> 13;
        h *= 0x5bd1e995;
        h ^= h >> 15;
        return ((h & 0xFFFF) / 32767.5f) - 1f;
    }
}

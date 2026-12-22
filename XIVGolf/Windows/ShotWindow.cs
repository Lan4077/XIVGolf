using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using XIVGolf.Course;
using XIVGolf.Physics;

namespace XIVGolf.Windows;

/// <summary>
/// The arcade shot HUD, laid out like a mini-game. Aim by standing at the ball on the side you want to hit from, then:
///  1. pick a club (PUTTER / DRIVER / IRON / WEDGE),
///  2. on the shot pad: hold, and a line sweeps power 0%..100%..0% up the pad; release to lock it,
///  3. hold again, and a line sweeps spin -100%..+100% across the pad; release to lock it and hit.
/// Straight shots need good timing too: spin is never free. The input itself lives in <see cref="ShotInput"/>.
/// Top: a scoreboard (hole, par, stroke), the pin distance and the wind. One font per line: AXIS for
/// text and captions, TrumpGothic only for the big numbers, each caption stacked above or below its number.
/// No title bar: it's dragged by its background, hidden with the drawn "x" at the top right, kept inside the
/// screen, and its height follows its content. Hidden by the player, it stays hidden until the next lie.
/// </summary>
/// <remarks>
/// Split over partial files: this one (auto open/close, frame), <c>.Header</c> (close button, scoreboard, pin and
/// wind), <c>.Angle</c> (club buttons, slider, arc preview), <c>.Pad</c> (shot pad, power band), <c>.Hold</c> (hold
/// button) and <c>.Text</c> (fonts, text cache, colours).
/// </remarks>
public sealed partial class ShotWindow : Window, IDisposable
{
    /// <summary>Background opacity while the ball flies or rolls (the window stays open, but gets out of the way).</summary>
    private const float FlightBgAlpha = 0.35f;

    // Width limits and default (unscaled: the window system applies the UI scale).
    private const float MinWidth = 280f;
    private const float MaxWidth = 480f;
    private const float DefaultWidth = 300f;

    /// <summary>A resting ball that moved farther than this (y, squared) between two frames was placed anew.</summary>
    private const float NewLieJumpSq = 0.05f * 0.05f;

    private readonly Plugin plugin;

    /// <summary>The plugin skin's colours, pushed in <see cref="PreDraw"/> and popped in <see cref="PostDraw"/>.</summary>
    private IDisposable? skin;

    /// <summary>Height of the content (unscaled) measured last frame; the window's height is locked to it.</summary>
    private float contentHeight = 470f;

    /// <summary>The ball is flying or rolling (read once per frame in <see cref="PreDraw"/>).</summary>
    private bool ballMoving;

    private bool openedAutomatically;

    /// <summary>The player hid the window: auto-show leaves it hidden until the next lie (a hit or a new placement).</summary>
    private bool suppressed;

    /// <summary>Whether the window was open at the end of the last <see cref="AutoShow"/> (to notice it being hidden).</summary>
    private bool lastSeenOpen;

    // The ball as the last AutoShow saw it, to notice a new lie (it starts moving, or appears or jumps somewhere).
    private BallState lastBallState = BallState.None;
    private Vector3 lastBallPos;
    private bool lastBallMoving;

    /// <summary>The game (if any) was finished at the last <see cref="AutoShow"/> (to notice its last hole being holed).</summary>
    private bool lastGameFinished;

    public ShotWindow(Plugin plugin)
        : base("Golf shot##XIVGolfShot", ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoTitleBar)
    {
        this.plugin = plugin;
        Input = new ShotInput(plugin);
        plugin.Configuration.AimLoft = NearestClubLoft(plugin.Configuration.AimLoft); // a custom angle saved earlier: the nearest club
        Size = new Vector2(DefaultWidth, contentHeight);
        SizeCondition = ImGuiCond.FirstUseEver;

        // Pinning and click-through live in the title bar's menu, which this window doesn't have: a window pinned or
        // made click-through earlier could never be released, so both are off.
        AllowPinning = false;
        AllowClickthrough = false;

        SubscribeFontChanges();
    }

    /// <summary>Unhooks the font-rebuild notifications (the fonts belong to <see cref="HudFonts"/>; the skin is popped every frame).</summary>
    public void Dispose()
    {
        UnsubscribeFontChanges();
    }

    /// <summary>The shot's input state (holds, sweeps, locked power, club scale, the last shot).</summary>
    public ShotInput Input { get; }

    private readonly CarryTable carry = new();

    /// <summary>
    /// Distances per pad power for the club in hand and the ball's lie (flat, no wind), brought up to date; null while
    /// the yalm marks are off or there is nothing to measure. Shared by the pad and the aim arrow.
    /// </summary>
    public CarryTable? CarryMarks() => Config.Shot.CarryMarks ? CarryDistances() : null;

    /// <summary>The distance table whatever the aid switches say (null when there's nothing to measure).</summary>
    public CarryTable? CarryDistances()
    {
        carry.RefreshFor(Config, plugin.Ball, Input.PutterActive, Input.PowerScale);
        return carry.Valid ? carry : null;
    }

    /// <summary>
    /// The pad power (0..1) that reaches the live hole's pin from the ball (flat, no wind), while the pin tick aid is on;
    /// null if it's off, 100% falls short or there's no pin.
    /// </summary>
    public float? PinPadPower() => Config.Shot.PinTick ? PinPower() : null;

    /// <summary>The pad power that carries the pin (flat, no wind), shown or not; null when there's no pin to aim at.</summary>
    private float? PinPower()
    {
        if (CarryDistances() is not { } table || plugin.Course.LiveHole?.Cup is not { } cup)
            return null;
        Vector3 ball;
        lock (plugin.Ball.Sync)
            ball = plugin.Ball.Position;
        var d = new Vector2(cup.X - ball.X, cup.Z - ball.Z).Length();
        return d > 0.3f ? table.PadPowerFor(d) : null;
    }

    private Configuration Config => plugin.Configuration;

    private HudFonts Fonts => plugin.Fonts;

    // Forwarders to Input, for code that reads the shot through the window.

    /// <inheritdoc cref="ShotInput.PutterActive"/>
    public bool PutterActive => Input.PutterActive;

    /// <inheritdoc cref="ShotInput.PowerScale"/>
    public float PowerScale => Input.PowerScale;

    /// <inheritdoc cref="ShotInput.HoldingPower"/>
    public bool PowerSweepActive => Input.HoldingPower;

    /// <inheritdoc cref="ShotInput.PowerLocked"/>
    public bool PowerLocked => Input.PowerLocked;

    /// <inheritdoc cref="ShotInput.LivePower"/>
    public float LivePower => Input.LivePower;

    /// <summary>A spin is in play: sweeping, or picked for the next shot (the aim guide curves with it).</summary>
    public bool SpinSweepActive => Input.HoldingSpin || (Input.Picking && Input.PickedSpin != 0f);

    /// <summary>The spin being swept, or the one picked for the next shot.</summary>
    public float LiveSpin => Input.LiveSpin;

    // ------------------------------------------------------------------ auto open/close

    /// <summary>
    /// Called every frame (before the window system draws): opens the window when you walk up to your resting ball,
    /// closes it when you leave. Hidden by the player (the "x", Esc, /golf shot, the game window's button) or by
    /// <see cref="CloseAndSuppress"/>, it stays hidden until the next lie: the ball starts moving (a hit, a drop,
    /// a placement that settles) or appears or jumps somewhere else. Opening it by hand always works.
    /// </summary>
    public void AutoShow()
    {
        Input.SyncPutterFlag();

        // Hidden or shown by someone else since the last frame. Checked here rather than in OnClose: the window
        // system calls OnClose only after this has run in the next frame, which would reopen the window first.
        if (lastSeenOpen && !IsOpen)
        {
            suppressed = true;
            openedAutomatically = false;
            Input.CancelHolds();
        }
        else if (!lastSeenOpen && IsOpen)
        {
            suppressed = false;
            openedAutomatically = false;
        }

        // The game's last hole was just holed: the window belonged to that game, so it closes (however it was opened)
        // and stays hidden while the results are up, until the next lie (a ball placed anew, a retry, a new game).
        var gameFinished = plugin.Course.Game is { State: GameState.Finished };
        var gameJustFinished = gameFinished && !lastGameFinished;
        lastGameFinished = gameFinished;
        if (gameJustFinished)
        {
            CloseAndSuppress();
            return;
        }

        BallState state;
        bool moving;
        Vector3 pos;
        lock (plugin.Ball.Sync)
        {
            state = plugin.Ball.State;
            moving = plugin.Ball.IsMoving;
            pos = plugin.Ball.Position;
        }

        if (IsNewLie(state, moving, pos))
        {
            suppressed = false;
            cardDismissed = false;
        }
        lastBallState = state;
        lastBallMoving = moving;
        lastBallPos = pos;

        if (Config.Shot.AutoShowWindow && !moving)
        {
            // In flight the window stays as it is (faded, see PreDraw) instead of closing and popping up again.
            var a = plugin.Address();
            var near = a.BallReady && a.Distance <= Config.Shot.AddressDistance * 2f && state == BallState.Resting;
            if (near)
            {
                if (!IsOpen && !suppressed)
                {
                    IsOpen = true;
                    openedAutomatically = true;
                }
            }
            else if (IsOpen && openedAutomatically)
            {
                IsOpen = false;
                openedAutomatically = false;
                Input.CancelHolds();
            }
        }

        lastSeenOpen = IsOpen;
        SyncPieces();
    }

    /// <summary>The floating look's other pieces (set by the plugin): shown exactly while this window is.</summary>
    internal Window[] Pieces { get; set; } = Array.Empty<Window>();

    /// <summary>The player closed the hole card with its "x" during this game: it stays away until the next lie.</summary>
    private bool cardDismissed;

    /// <summary>
    /// The hole card is up: with the shot HUD, and during a game in this zone also away from the ball (it is then the
    /// game's status: where your ball is, Scorecard and the menu), unless closed with its "x".
    /// </summary>
    internal bool CardVisible =>
        Config.Shot.FloatingHud && (IsOpen || (!cardDismissed && plugin.Course.Game is { State: GameState.Playing } && plugin.Course.CurrentInThisZone));

    /// <summary>The hole card's "x": in a game it ends the game; outside one (an editor test) it hides the HUD until the next lie.</summary>
    internal void DismissCard()
    {
        IsOpen = false;
        cardDismissed = true;
        if (plugin.Course.Game != null)
            plugin.MainWindow.EndGame(); // in a game, closing the card ends it
    }

    private void SyncPieces()
    {
        if (Pieces.Length > 0)
            Pieces[0].IsOpen = CardVisible;
    }

    /// <summary>
    /// Hides the window and keeps auto-show from reopening it until the next lie (the ball is hit or placed anew).
    /// For code that ends a situation the window belonged to (a course test ending, the editor closing).
    /// </summary>
    public void CloseAndSuppress()
    {
        IsOpen = false;
        openedAutomatically = false;
        suppressed = true;
        lastSeenOpen = false;
        Input.Reset();

        // Whatever the ball is doing right now is not a new lie: only a change from here on is.
        lock (plugin.Ball.Sync)
        {
            lastBallState = plugin.Ball.State;
            lastBallMoving = plugin.Ball.IsMoving;
            lastBallPos = plugin.Ball.Position;
        }
    }

    /// <summary>
    /// A new lie since the last frame: the ball started moving (a hit, or a placement that settles), appeared
    /// (from none or from the hole), or a resting ball jumped somewhere else (placed and settled within a frame).
    /// </summary>
    private bool IsNewLie(BallState state, bool moving, Vector3 pos)
    {
        if (moving && !lastBallMoving)
            return true;
        if (state != BallState.Resting)
            return false;
        if (lastBallState is BallState.None or BallState.InHole)
            return true;
        return lastBallState == BallState.Resting && Vector3.DistanceSquared(pos, lastBallPos) > NewLieJumpSq;
    }

    /// <summary>When this window last appeared (ImGui time), for the floating look's fade in.</summary>
    private double openedAt;

    public override void OnOpen() => openedAt = ImGui.GetTime();

    public override void OnClose()
    {
        // The bookkeeping for a hidden window is in AutoShow (see there); here only a hold in progress stops.
        Input.CancelHolds();
    }

    // ------------------------------------------------------------------ frame

    /// <summary>Pushes the skin colours, fades the window while the ball moves, locks the height to the content, first-use position.</summary>
    public override void PreDraw()
    {
        skin = Ui.PushSkin();

        lock (plugin.Ball.Sync)
            ballMoving = plugin.Ball.IsMoving;

        // Floating: no window box at all (no background, no border); the plates drawn in Draw are the HUD.
        floating = Config.Shot.FloatingHud;
        if (floating)
        {
            Flags |= ImGuiWindowFlags.NoBackground;
            // The resize grip only shows under the mouse (the width is still the player's to change).
            floatingColors = ImRaii.PushColor(ImGuiCol.Border, Vector4.Zero).Push(ImGuiCol.BorderShadow, Vector4.Zero)
                .Push(ImGuiCol.ResizeGrip, Vector4.Zero);
            BgAlpha = null;
        }
        else
        {
            Flags &= ~ImGuiWindowFlags.NoBackground;
            BgAlpha = ballMoving ? FlightBgAlpha : null;
        }

        // Width is the player's choice; the height always fits the content (measured at the end of Draw). A larger
        // text size (Accessibility) widens the window with it, so the layout keeps its proportions.
        var textScale = Fonts.Scale;
        if (floating)
        {
            // The meter and the club column beside it (no width to choose).
            var w = FloatingContentWidth + (2f * ImGui.GetStyle().WindowPadding.X / ImGuiHelpers.GlobalScale);
            SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(w, contentHeight), MaximumSize = new Vector2(w, contentHeight) };
        }
        else
        {
            SizeConstraints = new WindowSizeConstraints
            {
                MinimumSize = new Vector2(textScale > 1.01f ? DefaultWidth * textScale : MinWidth, contentHeight),
                MaximumSize = new Vector2(MaxWidth * textScale, contentHeight),
            };
        }

        // First use: floating, on the right edge under the hole card (the ball, the character and the aim arrow in
        // the middle stay clear, and so do the chat and the hotbars); the panel right of centre. Players drag it
        // wherever they like after that.
        var viewport = ImGuiHelpers.MainViewport;
        var size = new Vector2(floating ? FloatingContentWidth + 16f : DefaultWidth, contentHeight) * ImGuiHelpers.GlobalScale;
        Position = floating
            ? FloatingFirstPosition()
            : new Vector2(
                MathF.Min(viewport.WorkPos.X + viewport.WorkSize.X - size.X, viewport.WorkPos.X + (viewport.WorkSize.X * 0.74f) - (size.X / 2f)),
                MathF.Max(viewport.WorkPos.Y, viewport.WorkPos.Y + (viewport.WorkSize.Y * 0.5f) - (size.Y / 2f)));
        PositionCondition = ImGuiCond.FirstUseEver;
    }

    /// <summary>Pops the skin colours pushed in <see cref="PreDraw"/>.</summary>
    public override void PostDraw()
    {
        floatingColors?.Dispose();
        floatingColors = null;
        skin?.Dispose();
        skin = null;
    }

    /// <summary>This frame draws the floating plates (see <see cref="ShotSettings.FloatingHud"/>).</summary>
    private bool floating;

    /// <summary>The border colours cleared for the floating look, pushed in PreDraw, popped in PostDraw.</summary>
    private IDisposable? floatingColors;

    /// <summary>Where the plate being drawn starts (screen y of its content), see <see cref="BeginPlate"/>.</summary>
    private float plateTop;

    /// <summary>Space between a plate's edge and its content, and between two plates (unscaled).</summary>
    private const float PlatePad = 7f;
    private const float PlateGap = 6f;

    /// <summary>A rounded dark card with a soft shadow and a faint rim (the book's colours); faint while the ball moves.</summary>
    private static void PlateRect(ImDrawListPtr dl, Vector2 min, Vector2 max, bool faded, float? round = null)
    {
        var alpha = faded ? FlightBgAlpha / 0.96f : 1f;
        var rounding = MathF.Min(round ?? Ui.Px(14f), MathF.Min(max.X - min.X, max.Y - min.Y) / 2f);

        // The plate and its shadow may reach past the window's own edges: never cut them there (a cut shadow is the
        // straight, cropped edge under a plate).
        dl.PushClipRectFullScreen();

        // A soft shadow: a few widening, fading rounded rects a little below the plate, not one hard offset band.
        var drop = Ui.Px(3f);
        for (var i = 3; i >= 1; i--)
        {
            var e = Ui.Px(1.6f * i);
            dl.AddRectFilled(min + new Vector2(-e, drop - e), max + new Vector2(e, drop + e), ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.075f * alpha)), rounding + e);
        }

        dl.AddRectFilled(min, max, ImGui.GetColorU32(Palette.WithAlpha(Palette.Book, 0.96f * alpha)), rounding);
        dl.AddRect(min, max, ImGui.GetColorU32(Palette.WithAlpha(Palette.BookText, 0.10f * alpha)), rounding, ImDrawFlags.None, Ui.Px(1f));
        dl.PopClipRect();
    }

    /// <summary>The corner radius of the floating pieces' plates (the card, the club badge), unscaled.</summary>
    internal const float PieceRounding = 18f;

    /// <summary>A piece's plate around the current window's content from <paramref name="top"/> to <paramref name="bottom"/> (screen y).</summary>
    internal static void DrawPlate(ImDrawListPtr dl, float top, float bottom, bool faded)
    {
        var style = ImGui.GetStyle();
        var pad = Ui.Px(PlatePad);
        var winPos = ImGui.GetWindowPos();
        PlateRect(dl, new Vector2(winPos.X + style.WindowPadding.X - pad, top - pad),
            new Vector2(winPos.X + ImGui.GetWindowSize().X - style.WindowPadding.X + pad, bottom + pad), faded, Ui.Px(PieceRounding));
    }

    /// <summary>The pieces fade like the meter while the ball flies or rolls.</summary>
    internal bool Faded => ballMoving;

    /// <summary>
    /// A piece's opacity: it fades in over a fifth of a second when it appears, and while the ball flies or rolls the
    /// card and the badge step back (the meter and the verdict are what matter then). Reduced effects: no fade in.
    /// </summary>
    internal float PieceAlpha(double openedAt)
    {
        var fadeIn = Config.ReducedEffects ? 1f : (float)Math.Clamp((ImGui.GetTime() - openedAt) / 0.2, 0.0, 1.0);
        return fadeIn; // never see-through in flight: the card stays the way to reach the plugin
    }

    /// <summary>
    /// Where the floating panel first appears: its right edge at 98.5% of the screen, from 25% down, raised when it
    /// would run off the bottom (big text). The hole card starts beside it, on its left (<see cref="ShotCardWindow"/>).
    /// </summary>
    internal Vector2 FloatingFirstPosition()
    {
        var vp = ImGuiHelpers.MainViewport;
        var size = new Vector2(FloatingContentWidth + 16f, contentHeight) * ImGuiHelpers.GlobalScale;
        var y = MathF.Max(vp.WorkPos.Y + (vp.WorkSize.Y * 0.02f), MathF.Min(vp.WorkPos.Y + (vp.WorkSize.Y * 0.25f), vp.WorkPos.Y + (vp.WorkSize.Y * 0.97f) - size.Y));
        return new Vector2(vp.WorkPos.X + (vp.WorkSize.X * 0.985f) - size.X, y);
    }

    /// <summary>The floating panel's content width (unscaled): the club section's, or the meter's if wider.</summary>
    private float FloatingContentWidth =>
        MathF.Max(MathF.Max(meterContentWidth, BadgeWidth * Fonts.Scale), (SpinTextWidth / ImGuiHelpers.GlobalScale) + 12f);

    /// <summary>The text size (Accessibility), for the pieces' widths.</summary>
    internal float TextScale => Fonts.Scale;

    /// <summary>The body font, pushed around a piece's content.</summary>
    internal IDisposable BodyFont() => Fonts.Body.Push();

    /// <summary>Starts a section: a floating plate (its content on the draw list's top channel), or nothing in the panel.</summary>
    private void BeginPlate()
    {
        if (!floating)
            return;
        plateTop = ImGui.GetCursorScreenPos().Y;
    }

    /// <summary>
    /// Ends a section. Floating: the plate is drawn under what was just laid out (a rounded dark card with a soft
    /// shadow and a faint rim, the book's colours), then a gap to the next one. Panel: the dashed rule between sections.
    /// </summary>
    private void EndPlate(bool last = false, float? x0 = null, float? x1 = null, float? round = null)
    {
        if (!floating)
        {
            if (!last)
                Rule();
            return;
        }

        var style = ImGui.GetStyle();
        var pad = Ui.Px(PlatePad);
        var winPos = ImGui.GetWindowPos();
        var min = new Vector2((x0 ?? (winPos.X + style.WindowPadding.X)) - pad, plateTop - pad);
        var max = new Vector2((x1 ?? (winPos.X + ImGui.GetWindowSize().X - style.WindowPadding.X)) + pad, ImGui.GetCursorScreenPos().Y - style.ItemSpacing.Y + pad);

        var dl = ImGui.GetWindowDrawList();
        dl.ChannelsSetCurrent(0);
        PlateRect(dl, min, max, false, round ?? Ui.Px(22f)); // the meter's plate: a tall pill, like the meter itself
        dl.ChannelsSetCurrent(1);

        if (!last)
            ImGui.Dummy(new Vector2(0f, (2f * pad) + Ui.Px(PlateGap) - style.ItemSpacing.Y));
    }

    public override void Draw()
    {
        KeepInsideViewport();
        ValidateTextCache();

        using var skinStyle = Ui.PushSkinStyle();
        using var round = ImRaii.PushStyle(ImGuiStyleVar.FrameRounding, Ui.Px(8f), floating).Push(ImGuiStyleVar.PopupRounding, Ui.Px(12f), floating);
        using var fadeIn = ImRaii.PushStyle(ImGuiStyleVar.Alpha, Config.ReducedEffects ? 1f : (float)Math.Clamp((ImGui.GetTime() - openedAt) / 0.2, 0.0, 1.0), floating);
        Ui.TrackWindow();
        using var bodyFont = Fonts.Body.Push();

        var address = plugin.Address();

        // Floating: content on channel 1, each section's plate slipped under it on channel 0 once its size is known.
        var drawList = ImGui.GetWindowDrawList();
        if (floating)
        {
            drawList.ChannelsSplit(2);
            drawList.ChannelsSetCurrent(1);
            ImGui.Dummy(new Vector2(0f, Ui.Px(PlatePad) - ImGui.GetStyle().WindowPadding.Y + Ui.Px(1f)));
        }

        // Floating: the hole card and the club badge are their own windows (ShotPieces); this one is the meter.
        if (!floating)
        {
            BeginPlate();
            var closeWidth = DrawCloseButton();
            DrawScoreboard(address, closeWidth);
            DrawPinAndWind(address);
            EndPlate();

            BeginPlate();
            DrawAngle();
            EndPlate();
        }

        if (!address.CanHit)
            Input.CancelHolds();

        bool padActive;
        bool buttonActive;
        if (floating)
        {
            // One panel, top to bottom: the club in hand and the four clubs, the ball to set the spin on, the power
            // meter; the round swing button stands under it on its own ring.
            var scale = ImGuiHelpers.GlobalScale;
            var colW = FloatingContentWidth * scale;
            var top = ImGui.GetCursorScreenPos();
            BeginPlate();
            DrawBadgeColumn(colW);
            if (Input.Picking)
                DrawSpinBall(colW, scale);
            ImGui.SetCursorScreenPos(new Vector2(top.X + MathF.Max(0f, (colW - (meterContentWidth * scale)) / 2f), ImGui.GetCursorScreenPos().Y));
            padActive = DrawMeter(address.CanHit);
            EndPlate(last: true, x0: top.X, x1: top.X + colW, round: Ui.Px(PieceRounding));
            buttonActive = DrawSwingButton(address);
        }
        else
        {
            BeginPlate();
            padActive = DrawPad(address.CanHit);
            buttonActive = DrawHoldButton(address);
            EndPlate(last: true);
        }
        if (floating)
        {
            drawList.ChannelsMerge();
            ImGui.Dummy(new Vector2(0f, Ui.Px(PlatePad) - ImGui.GetStyle().WindowPadding.Y + Ui.Px(1f)));
        }
        // PURE STRIKE with the spin set before the shot: the power let go within 3% of the power that carries the pin
        // (the timing is the shot's one skill). Measured against the pin power of the lie it was hit from.
        var pinBefore = Input.Picking ? PinPower() : null;
        var hitBefore = Input.LastHitTime;
        Input.Update(ShotHeld(address.CanHit && (padActive || buttonActive), address.CanHit), ImGui.GetIO().DeltaTime, ImGui.GetTime());
        if (Input.LastHitTime != hitBefore)
            lastShotPure = pinBefore is { } pp && pp <= 1f && MathF.Abs(Input.LastPower - pp) <= PureMargin;

        // The window's height follows the content (see PreDraw).
        var style = ImGui.GetStyle();
        var height = ImGui.GetCursorPosY() - style.ItemSpacing.Y + style.WindowPadding.Y;
        contentHeight = MathF.Max(120f, MathF.Ceiling(height / ImGuiHelpers.GlobalScale));
    }

    /// <summary>The last shot was a PURE STRIKE (with the spin picker: power let go within <see cref="PureMargin"/> of the pin's).</summary>
    private bool lastShotPure;

    /// <summary>How close to the pin's power a release must be for PURE STRIKE (pad power, 0..1).</summary>
    internal const float PureMargin = 0.03f;

    private bool toggleHeld;
    private bool lastPressed;

    /// <summary>
    /// The "held" the shot's state machine sees. Normally the mouse button itself; with click-to-toggle each new click
    /// flips it, so click → sweep, click → stop (power), click → sweep, click → hit, with no holding.
    /// </summary>
    private bool ShotHeld(bool pressed, bool canHit)
    {
        if (!Config.Shot.ClickToToggle || !canHit)
        {
            toggleHeld = false;
            lastPressed = pressed;
            return pressed;
        }

        if (pressed && !lastPressed)
            toggleHeld = !toggleHeld;
        lastPressed = pressed;
        return toggleHeld;
    }

    /// <summary>
    /// Between the window's sections: a faint dashed rule, like the ruled lines of a yardage book's page, with air on
    /// both sides (the rhythm: tight inside a group, generous between groups).
    /// </summary>
    private static void Rule()
    {
        ImGui.Dummy(new Vector2(0f, Ui.Px(2f)));
        var dl = ImGui.GetWindowDrawList();
        var p = ImGui.GetCursorScreenPos();
        var w = ImGui.GetContentRegionAvail().X;
        var col = ImGui.GetColorU32(Palette.WithAlpha(Palette.BookText, 0.22f));
        var dash = Ui.Px(6f);
        var gap = Ui.Px(4f);
        for (var x = 0f; x < w; x += dash + gap)
            dl.AddLine(new Vector2(p.X + x, p.Y), new Vector2(p.X + MathF.Min(x + dash, w), p.Y), col, Ui.Px(1f));
        ImGui.Dummy(new Vector2(0f, Ui.Px(4f)));
    }

    /// <summary>Moves the window back inside the game's screen if any part of it is outside.</summary>
    internal static void KeepInsideViewport()
    {
        var viewport = ImGuiHelpers.MainViewport;
        var pos = ImGui.GetWindowPos();
        var size = ImGui.GetWindowSize();
        var min = viewport.WorkPos;
        var max = viewport.WorkPos + viewport.WorkSize - size;

        // Too big for the screen: keep the top-left corner visible.
        var x = MathF.Max(min.X, MathF.Min(pos.X, max.X));
        var y = MathF.Max(min.Y, MathF.Min(pos.Y, max.Y));
        if (MathF.Abs(x - pos.X) > 0.5f || MathF.Abs(y - pos.Y) > 0.5f)
            ImGui.SetWindowPos(new Vector2(x, y));
    }
}

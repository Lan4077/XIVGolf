using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using XIVGolf.Course;
using XIVGolf.Emotes;
using XIVGolf.Feedback;
using XIVGolf.Geometry;
using XIVGolf.Physics;
using XIVGolf.Rendering;
using XIVGolf.Surfaces;
using XIVGolf.Swings;
using XIVGolf.Windows;

namespace XIVGolf;

/// <summary>
/// The plugin entry point: owns the ball, the course logic, feedback and the windows, drives the simulation every
/// framework update and wires the parts together. The chat command lives in Plugin.Commands.cs, config migrations
/// in <see cref="ConfigMigrator"/>.
/// </summary>
public sealed partial class Plugin : IDalamudPlugin
{
    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] internal static IClientState ClientState { get; private set; } = null!;
    [PluginService] internal static IObjectTable ObjectTable { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static IChatGui ChatGui { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;
    [PluginService] internal static IDataManager DataManager { get; private set; } = null!;
    [PluginService] internal static ITextureProvider TextureProvider { get; private set; } = null!;
    [PluginService] internal static ISigScanner SigScanner { get; private set; } = null!;
    [PluginService] internal static ICondition Condition { get; private set; } = null!;
    [PluginService] internal static IGameGui GameGui { get; private set; } = null!;
    [PluginService] internal static IDtrBar DtrBar { get; private set; } = null!;
    [PluginService] internal static INotificationManager NotificationManager { get; private set; } = null!;

    /// <summary>Never simulate more than this many steps in one frame (e.g. after a hitch), to avoid a death spiral.</summary>
    private const int MaxStepsPerFrame = 240;

    /// <summary>You can't hit a ball that is more than this far above or below your feet (e.g. on a roof).</summary>
    private const float MaxAddressHeight = 2.5f;

    private readonly WindowSystem windowSystem = new("XIVGolf");
    private readonly MainWindow mainWindow;
    private readonly SettingsWindow settingsWindow;
    private readonly ShotWindow shotWindow;
    private readonly ResultsWindow resultsWindow;

    /// <summary>The game's status in the server info bar while a game runs.</summary>
    private readonly StatusEntry statusEntry;

    /// <summary>Simulation time not yet stepped (fixed steps, see <see cref="StepPhysics"/>).</summary>
    private float accumulator;

    /// <summary>Value of the game's forced streaming sphere before we took it over (null = we are not overriding).</summary>
    private Vector4? streamingSphereToRestore;

    /// <summary>The exact value we last wrote, to notice if anything else changes it.</summary>
    private Vector4? streamingSphereWritten;

    /// <summary>A minimap drawing error is logged once, not every frame.</summary>
    private bool miniMapErrorLogged;

    /// <summary>Last error logged by <see cref="ReportError"/> (the same error repeating every frame is logged once).</summary>
    private string? lastReportedError;

    public Plugin()
    {
        Configuration = ConfigMigrator.Load();
        WorldCollision.HitProps = Configuration.BallHitsProps;

        var catalog = SurfaceCatalog.Load(DataManager);
        if (catalog.LoadError != null)
            Log.Warning($"Could not read surface table from game data: {catalog.LoadError}");
        else
            Log.Information($"Surface table: {catalog.Rows.Count} surface ids");
        Surfaces = new GameSurfaceResolver(catalog, Configuration.Surfaces);

        Course = new CourseManager(this, () => EditorActive);
        Emotes = new EmotePlayer(this);
        Feedback = new FeedbackController(this);
        Fonts = new HudFonts();
        Overlay = new Overlay(this);
        MiniMap = new MiniMap(this);
        ModelBall = new ModelBall(this);
        Swings = new SwingPlayer(this);
        mainWindow = new MainWindow(this);
        settingsWindow = new SettingsWindow(this);
        shotWindow = new ShotWindow(this);
        resultsWindow = new ResultsWindow(this, mainWindow);
        windowSystem.AddWindow(mainWindow);
        windowSystem.AddWindow(settingsWindow);
        windowSystem.AddWindow(shotWindow);
        var card = new Windows.ShotCardWindow(shotWindow);
        shotWindow.Pieces = new Dalamud.Interface.Windowing.Window[] { card };
        windowSystem.AddWindow(card);
        windowSystem.AddWindow(resultsWindow);
        statusEntry = new StatusEntry(this, mainWindow.ToggleGame);

        CommandManager.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "Open the XIV Golf menu. Subcommands: " + SubcommandHelp,
        });

        Course.RoundEnded += OnRoundEnded;
        Ball.ShotFinished += OnShotFinished;
        Ball.Holed += OnHoled;
        Ball.FirstLanding += OnFirstLanding;
        Ball.LippedOut += OnLippedOut;
        PluginInterface.UiBuilder.Draw += OnDraw;
        PluginInterface.UiBuilder.OpenMainUi += ToggleMainUi;
        PluginInterface.UiBuilder.OpenConfigUi += ToggleSettings;
        ClientState.TerritoryChanged += OnTerritoryChanged;
        ClientState.Logout += OnLogout;
        Framework.Update += OnFrameworkUpdate;
    }

    public void Dispose()
    {
        Framework.Update -= OnFrameworkUpdate;
        ReleaseStreamingSphere();
        ClientState.Logout -= OnLogout;
        ClientState.TerritoryChanged -= OnTerritoryChanged;
        PluginInterface.UiBuilder.Draw -= OnDraw;
        PluginInterface.UiBuilder.OpenMainUi -= ToggleMainUi;
        PluginInterface.UiBuilder.OpenConfigUi -= ToggleSettings;
        Ball.ShotFinished -= OnShotFinished;
        Ball.Holed -= OnHoled;
        Ball.FirstLanding -= OnFirstLanding;
        Ball.LippedOut -= OnLippedOut;
        Course.RoundEnded -= OnRoundEnded;

        // One failing part must not keep the others (e.g. the 3D ball's game object) from being cleaned up.
        TryDispose(Feedback.Dispose, "Disposing feedback");
        TryDispose(ModelBall.Dispose, "Disposing the 3D ball");
        TryDispose(Swings.Dispose, "Disposing the golf swings");
        TryDispose(statusEntry.Dispose, "Removing the server info bar entry");

        windowSystem.RemoveAllWindows();
        shotWindow.Dispose();
        resultsWindow.Dispose();
        Fonts.Dispose();
        CommandManager.RemoveHandler(CommandName);
    }

    private static void TryDispose(Action dispose, string what)
    {
        try
        {
            dispose();
        }
        catch (Exception ex)
        {
            Log.Error(ex, what);
        }
    }

    // ------------------------------------------------------------------ parts

    public Configuration Configuration { get; }
    public Ball Ball { get; } = new();
    public Overlay Overlay { get; }

    /// <summary>Golf markers on the game's minimap.</summary>
    public MiniMap MiniMap { get; }

    /// <summary>The ball as a 3D game model (Bombfish, Ozma), when that look is chosen.</summary>
    public ModelBall ModelBall { get; }

    /// <summary>Surface types from the game's own data (CollisionIdPallet) + the user's settings.</summary>
    public GameSurfaceResolver Surfaces { get; }

    /// <summary>Holes, tees, checkpoints and scoring.</summary>
    public CourseManager Course { get; }

    /// <summary>Emotes for golf events.</summary>
    public EmotePlayer Emotes { get; }

    /// <summary>The golf swing your character plays when you hit (optional, through Penumbra).</summary>
    public SwingPlayer Swings { get; }

    /// <summary>On-screen announcements and sounds (this client only).</summary>
    public FeedbackController Feedback { get; }

    /// <summary>The game's AXIS / TrumpGothic fonts for the HUD windows and overlay.</summary>
    internal HudFonts Fonts { get; }

    /// <summary>Counts framework updates (lets per-frame results be cached, see <see cref="CourseManager.CheckDrop"/>).</summary>
    internal long Frame { get; private set; }

    // ------------------------------------------------------------------ windows

    public void ToggleMainUi() => mainWindow.Toggle();

    public void ToggleSettings() => settingsWindow.Toggle();

    public void OpenSettings() => settingsWindow.IsOpen = true;

    public void ToggleShotWindow() => shotWindow.Toggle();

    /// <summary>The course editor is on screen (the overlay then shows every hole of the course).</summary>
    public bool EditorActive => mainWindow.EditorVisible;

    public ShotWindow ShotWindow => shotWindow;

    /// <summary>The main window (the hole card uses its game menu and scorecard in the floating look).</summary>
    public MainWindow MainWindow => mainWindow;

    /// <summary>The "Course complete" card shown at the end of a game.</summary>
    public ResultsWindow ResultsWindow => resultsWindow;

    private void OnDraw()
    {
        ModelBall.LateUpdate();
        Fonts.SetScale(Configuration.TextScale);
        shotWindow.AutoShow();
        Overlay.Draw();

        // A failing minimap read must never take the rest of the UI down with it.
        try
        {
            MiniMap.Draw();
        }
        catch (Exception ex)
        {
            if (!miniMapErrorLogged)
                Log.Error(ex, "Drawing the minimap markers");
            miniMapErrorLogged = true;
        }

        Feedback.Draw();
        windowSystem.Draw();
    }

    /// <summary>An editor test ended: its shot window goes too.</summary>
    private void OnRoundEnded() => shotWindow.CloseAndSuppress();

    // ------------------------------------------------------------------ picking world positions with the mouse

    /// <summary>While true, left-clicking world geometry places <see cref="PickTarget"/> there.</summary>
    public bool PickMode { get; set; }

    public PickTarget PickTarget { get; private set; } = PickTarget.Ball;

    public void StartPick(PickTarget target)
    {
        PickTarget = target;
        PickMode = true;
    }

    /// <summary>Applies a mouse pick: puts the ball, cup, tee or a new checkpoint on the clicked surface.</summary>
    public void ApplyPick(in SurfaceHit hit)
    {
        if (PickTarget == PickTarget.Ball)
        {
            if (Course.Game != null)
            {
                GolfChat.Error("The ball can't be moved by hand during a game.");
                return;
            }

            // Start slightly above the clicked point and let it settle onto the surface.
            PlaceBall(hit.Point + (hit.Normal * 0.05f), snapToGround: true);
            return;
        }

        if (!CanEditCourseHere())
            return;

        var hole = Course.Selected ?? Course.AddHole();
        switch (PickTarget)
        {
            case PickTarget.Cup:
                Course.SetCup(hole, hit.Point, hit.Normal);
                break;
            case PickTarget.Tee:
                Course.SetTee(hole, hit.Point);
                break;
            case PickTarget.Checkpoint:
                Course.AddCheckpoint(hole, hit.Point);
                break;
        }
    }

    /// <summary>Course objects can be placed now (no game running, course laid out here); otherwise says why in chat.</summary>
    private bool CanEditCourseHere()
    {
        if (Course.Game != null)
        {
            GolfChat.Error("Courses can't be changed during a game.");
            return false;
        }

        if (!Course.CanEditHere)
        {
            GolfChat.Error(NotHereMessage());
            return false;
        }

        return true;
    }

    /// <summary>Why course objects can't be placed here (the course is laid out in another zone).</summary>
    private string NotHereMessage() =>
        $"This course is laid out in {ZoneName(Course.Current.Territory)}. Go there to edit its holes.";

    // ------------------------------------------------------------------ addressing the ball (arcade aiming)

    /// <summary>Whether the player can hit the ball right now, and in which direction.</summary>
    public readonly record struct AddressInfo(bool BallReady, bool CanHit, float Bearing, float Distance, string Reason);

    /// <summary>
    /// Aiming by standing: the shot goes from the character through the ball (like lining up behind it).
    /// The player must be within <see cref="ShotSettings.AddressDistance"/> of a resting ball.
    /// </summary>
    public AddressInfo Address()
    {
        Vector3 ball;
        BallState state;
        uint territory;
        bool inHazard;
        lock (Ball.Sync)
        {
            ball = Ball.Position;
            state = Ball.State;
            territory = Ball.Territory;
            inHazard = Ball.RestingInHazard;
        }

        if (state == BallState.None || territory != ClientState.TerritoryType)
            return new AddressInfo(false, false, 0, 0, "No ball on the course.");
        if (PlayerPosition is not { } me)
            return new AddressInfo(false, false, 0, 0, "No player position.");

        var d = new Vector3(ball.X - me.X, 0, ball.Z - me.Z);
        var dist = d.Length();
        var bearing = dist > 1e-3f ? Ball.BearingOf(d) : Configuration.AimBearing;

        return state switch
        {
            BallState.InHole => new AddressInfo(false, false, bearing, dist, "The ball is in the hole."),
            BallState.Resting when Swings.WaitingForImpact => new AddressInfo(true, false, bearing, dist, "Swinging..."),
            BallState.Rolling or BallState.Flying => new AddressInfo(false, false, bearing, dist, "Wait for the ball to stop."),
            _ when inHazard => new AddressInfo(false, false, bearing, dist, "The ball is lying in a hazard. Place it again or undo to a checkpoint."),
            _ when dist > Configuration.Shot.AddressDistance => new AddressInfo(true, false, bearing, dist, Ui.Inv($"Walk up to the ball ({dist:F1} y away).")),
            _ when MathF.Abs(ball.Y - me.Y) > MaxAddressHeight => new AddressInfo(true, false, bearing, dist, "The ball is too far above or below you."),
            _ when dist < 0.25f => new AddressInfo(true, false, bearing, dist, "Step back a little: stand on the side you want to hit from."),
            _ => new AddressInfo(true, true, bearing, dist, string.Empty),
        };
    }

    /// <summary>
    /// Hits the ball from the address position with the HUD's launch angle, power and sidespin. With the golf swing on,
    /// the shot is taken now and the ball leaves when the club reaches it.
    /// </summary>
    public bool Shoot(float loftDegrees, float power01, float sideSpin, float backSpin = 0f)
    {
        var a = Address();
        if (!a.CanHit)
            return false;

        var ball = Ball.Position;
        var round = Course.Round;
        var fullPower = loftDegrees < 0.5f ? Math.Clamp(Configuration.Shot.PutterPowerScale, 0.05f, 1f) : 1f;
        if (Swings.TryStart(loftDegrees, power01 / fullPower, ball, HitAfterSwing))
            return true;
        return Launch(a.Bearing, loftDegrees, power01, sideSpin, backSpin, swung: false);

        void HitAfterSwing()
        {
            // The ball was picked up, dropped elsewhere or the hole restarted during the swing: an air shot, not counted.
            if (Ball.State == BallState.Resting && Ball.Territory == ClientState.TerritoryType && ReferenceEquals(Course.Round, round) &&
                Vector3.DistanceSquared(Ball.Position, ball) < 1e-4f)
                Launch(a.Bearing, loftDegrees, power01, sideSpin, backSpin, swung: true);
        }
    }

    private bool Launch(float bearing, float loftDegrees, float power01, float sideSpin, float backSpin, bool swung)
    {
        if (!Ball.Hit(bearing, loftDegrees, power01, Configuration.Physics, sideSpin, backSpin))
            return false;

        Configuration.AimBearing = MathF.Round(bearing);
        AfterHit(power01, swung);
        Log.Information($"Shot: bearing {bearing:F0}, loft {loftDegrees:F0}, power {power01 * 100:F1}%, side {sideSpin * 100:F0}%, back {backSpin * 100:F0}%");
        return true;
    }

    // ------------------------------------------------------------------ ball actions (UI + commands)

    public Vector3? PlayerPosition => ObjectTable.LocalPlayer?.Position;

    /// <summary>
    /// Your character's name (a new course's author), or null when not logged in. Main thread only (the object table
    /// throws elsewhere, e.g. in the plugin's constructor): null there too.
    /// </summary>
    public static string? CharacterName
    {
        get
        {
            try
            {
                return ObjectTable.LocalPlayer?.Name.TextValue;
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }
    }

    public void PlaceBall(Vector3 position, bool snapToGround)
    {
        Ball.Place(position, ClientState.TerritoryType, Configuration.Physics, GameWorldCollider.Instance, snapToGround);
        Course.InvalidateDropCheck();
        Log.Information($"Ball placed at {Fmt(Ball.Position)}");
    }

    public bool PlaceBallAtPlayer()
    {
        if (PlayerPosition is not { } pos)
            return false;

        // A little in front of the character, so it isn't hidden inside the model.
        var facing = FacingDirection() ?? Vector3.Zero;
        PlaceBall(pos + (facing * 0.6f), snapToGround: true);
        return true;
    }

    /// <summary>Hits the ball with the saved aim (bearing, loft, power) from the debug tools and /golf hit.</summary>
    public bool HitBall()
    {
        var c = Configuration;
        var ok = Ball.Hit(c.AimBearing, c.AimLoft, c.AimPowerPercent / 100f, c.Physics);
        if (ok)
        {
            AfterHit(c.AimPowerPercent / 100f);
            Log.Information($"Hit: bearing {c.AimBearing:F0}, loft {c.AimLoft:F0}, power {c.AimPowerPercent:F0}%");
        }

        return ok;
    }

    /// <summary>Scoring, emote and sound for a successful hit. A golf swing takes the place of the hit's emote.</summary>
    private void AfterHit(float power01, bool swung = false)
    {
        Course.InvalidateDropCheck();
        Course.OnHit();
        if (!swung)
            Emotes.OnHit();
        Feedback.OnHit(power01, Ball.Shot);
    }

    /// <summary>Horizontal direction the local character is facing.</summary>
    public Vector3? FacingDirection()
    {
        if (ObjectTable.LocalPlayer is not { } p)
            return null;
        return new Vector3(MathF.Sin(p.Rotation), 0, MathF.Cos(p.Rotation));
    }

    public bool AimWithCamera()
    {
        if (!WorldCollision.TryGetCameraForward(out var fwd) || (fwd.X * fwd.X) + (fwd.Z * fwd.Z) < 1e-6f)
            return false;
        Configuration.AimBearing = MathF.Round(Ball.BearingOf(fwd));
        Configuration.Save();
        return true;
    }

    public bool AimWithFacing()
    {
        if (FacingDirection() is not { } f)
            return false;
        Configuration.AimBearing = MathF.Round(Ball.BearingOf(f));
        Configuration.Save();
        return true;
    }

    /// <summary>Ground under the player (for "at my feet" placement of course objects).</summary>
    public SurfaceHit? GroundUnderPlayer() =>
        PlayerPosition is { } me && WorldCollision.FindGround(me, out var g) ? g : null;

    /// <summary>A position as "X; Y; Z" with three decimals (dot as decimal separator).</summary>
    public static string Fmt(Vector3 v) => Ui.Inv($"{v.X:F3}; {v.Y:F3}; {v.Z:F3}");

    // ------------------------------------------------------------------ simulation driver

    private void OnFrameworkUpdate(IFramework framework)
    {
        Frame++;
        var loggedIn = ClientState.IsLoggedIn;
        if (loggedIn)
        {
            // A failure here must not also freeze the ball in mid-air: the physics below still runs.
            try
            {
                Course.Update();
                Emotes.Tick();
                Feedback.Tick(Ball);
                statusEntry.Update();
            }
            catch (Exception ex)
            {
                ReportError("framework update", ex);
            }
        }

        // Before the physics, so a ball hit by the club flies from this frame on.
        Swings.Update();
        StepPhysics(framework);

        // After the physics, so the 3D model shows this frame's ball position.
        if (loggedIn)
            ModelBall.Update();
    }

    /// <summary>Advances the ball by fixed steps for the time since the last frame (while it moves in this zone).</summary>
    private void StepPhysics(IFramework framework)
    {
        if (!Ball.IsMoving || !WorldCollision.IsAvailable || Ball.Territory != ClientState.TerritoryType)
        {
            accumulator = 0;
            ReleaseStreamingSphere();
            return;
        }

        KeepCollisionLoadedAroundBall();

        var s = Configuration.Physics;
        var dt = 1f / Math.Clamp(s.TickRate, 30, 480);
        accumulator += MathF.Min((float)framework.UpdateDelta.TotalSeconds, 0.25f);

        var steps = 0;
        while (accumulator >= dt && steps < MaxStepsPerFrame)
        {
            Ball.Step(dt, s, GameWorldCollider.Instance, Surfaces);
            accumulator -= dt;
            steps++;
            if (!Ball.IsMoving)
            {
                accumulator = 0;
                break;
            }
        }
    }

    /// <summary>
    /// The game streams collision only ~120 y around the camera, so a long shot could land where no collision is
    /// loaded and fall through the world. While the ball moves, we enlarge the (purely client-side) streaming sphere.
    ///
    /// Safety rules:
    ///  • The sphere always contains the game's own default sphere (120 y around the camera) and the player, so we
    ///    only ever ADD loaded collision. Nothing the game would normally have loaded is ever unloaded, and the
    ///    character's own movement/collision is untouched.
    ///  • We only take over when the game isn't using a forced sphere itself (w &lt; 0). If anything else writes the
    ///    field while we hold it, we back off at once and don't restore over it.
    ///  • When the ball stops, the setting is turned off, the zone changes or the plugin unloads, the previous
    ///    value is put back.
    /// </summary>
    private void KeepCollisionLoadedAroundBall()
    {
        if (!Configuration.StreamCollisionAroundBall ||
            !WorldCollision.TryGetCameraPosition(out var cam) ||
            PlayerPosition is not { } player ||
            WorldCollision.GetStreamingSphere() is not { } current)
        {
            ReleaseStreamingSphere();
            return;
        }

        if (streamingSphereWritten is { } written)
        {
            if (current != written)
            {
                // Someone else (the game or another plugin) changed it: hand control back without touching it.
                streamingSphereWritten = null;
                streamingSphereToRestore = null;
                return;
            }
        }
        else
        {
            if (current.W >= 0)
                return; // the game is using its own forced sphere right now: leave it alone
            streamingSphereToRestore = current;
        }

        var ball = Ball.Position;
        var center = (cam + ball) * 0.5f;
        var reach = MathF.Max(MathF.Max(Vector3.Distance(center, cam), Vector3.Distance(center, ball)), Vector3.Distance(center, player));
        var sphere = new Vector4(center, reach + 120f);

        if (WorldCollision.SetStreamingSphere(sphere))
            streamingSphereWritten = sphere;
    }

    private void ReleaseStreamingSphere()
    {
        if (streamingSphereWritten is { } written &&
            streamingSphereToRestore is { } restore &&
            WorldCollision.GetStreamingSphere() is { } current &&
            current == written)
        {
            WorldCollision.SetStreamingSphere(restore);
        }

        streamingSphereWritten = null;
        streamingSphereToRestore = null;
    }

    private void ReportError(string where, Exception ex)
    {
        var key = where + ": " + ex.Message;
        if (key == lastReportedError)
            return;
        lastReportedError = key;
        Log.Error(ex, $"Error in {where}");
    }

    // ------------------------------------------------------------------ ball events
    // Raised by the ball right after the simulation step (or call) they happened in. An exception escaping a handler
    // would abort the frame's remaining physics steps, so each handler catches and logs its own.

    private void OnShotFinished(Ball ball, ShotStats shot)
    {
        try
        {
            HandleShotFinished(ball, shot);
        }
        catch (Exception ex)
        {
            ReportError("shot finished", ex);
        }
    }

    private void HandleShotFinished(Ball ball, ShotStats shot)
    {
        Course.InvalidateDropCheck();
        var penalty = Course.OnShotFinished(shot);
        if (shot.InHazard)
            Emotes.OnHazard();

        // A gimme: close enough that the tap-in is given (+1 stroke) and the hole ends here.
        if (!shot.Holed && !shot.InHazard && !shot.Lost && Course.TryGimme(ball.Position) is { Cup: { } gimmeCup } gimmeHole)
        {
            ball.TapIn(gimmeCup, gimmeHole.CupNormal);
            return;
        }
        if (!shot.Holed)
            Feedback.OnShotFinished(shot, ball.Position, Course.LiveHole?.Cup, penalty);

        if (!Configuration.DebugMode || !Configuration.ShowShotResultInChat || shot.Holed)
            return;

        GolfChat.Print(shot.InHazard
            ? shot.HazardKind switch
            {
                SurfaceKind.Water => "Splash! Water hazard, the ball is back at its last lie.",
                SurfaceKind.OutOfBounds => "Out of bounds, the ball is back at its last lie.",
                _ => $"Hazard ({shot.HazardKind}), the ball is back at its last lie.",
            }
            : shot.Lost
            ? "Ball lost, it's back at its last lie."
            : Ui.Inv($"Carry {shot.Carry:F1} y, total {shot.Total:F1} y, apex {shot.Apex:F1} y, {shot.Bounces} bounce(s), {shot.Duration:F1}s."));
    }

    private void OnFirstLanding(Ball ball, float impactSpeed)
    {
        // Gentle drops (chips rolling out, putts off a lip) don't need a thud.
        if (impactSpeed <= 2f)
            return;

        try
        {
            Feedback.OnFirstLanding();
        }
        catch (Exception ex)
        {
            ReportError("first landing", ex);
        }
    }

    private void OnLippedOut(Ball ball)
    {
        try
        {
            Feedback.OnLipOut();
        }
        catch (Exception ex)
        {
            ReportError("lip-out", ex);
        }
    }

    private void OnHoled(Ball ball)
    {
        try
        {
            Course.InvalidateDropCheck();
            var result = Course.OnHoled();
            Emotes.OnHoled();
            Feedback.OnHoled(result, ball.LastHoleTapIn ? null : ball.Shot, ball.LastHoleTapIn);
        }
        catch (Exception ex)
        {
            ReportError("holed", ex);
        }
    }

    // ------------------------------------------------------------------ game state changes

    private void OnLogout(int type, int code)
    {
        PickMode = false;
        Swings.Drop();
        ModelBall.Destroy();
    }

    private void OnTerritoryChanged(uint territory)
    {
        PickMode = false;
        Swings.Drop(); // the shot isn't taken: the ball is gone too
        Course.OnTerritoryChanged();
        ModelBall.OnTerritoryChanged();
        Emotes.Cancel(); // a queued emote would only fail (and complain in chat) in the new zone
        Ball.Remove();
        ReleaseStreamingSphere(); // put back the game's own value (only if it is still ours)
    }

    // ------------------------------------------------------------------ zone names

    /// <summary>Zone names already looked up (the menus ask for them every frame).</summary>
    private static readonly Dictionary<uint, string> ZoneNames = new();

    /// <summary>Zone name for a TerritoryType id, e.g. "Middle La Noscea".</summary>
    public static string ZoneName(uint territory)
    {
        lock (ZoneNames)
        {
            if (!ZoneNames.TryGetValue(territory, out var name))
                ZoneNames[territory] = name = LookUpZoneName(territory);
            return name;
        }
    }

    private static string LookUpZoneName(uint territory)
    {
        try
        {
            var row = DataManager.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(territory);
            var name = row?.PlaceName.ValueNullable?.Name.ExtractText();
            if (!string.IsNullOrWhiteSpace(name))
                return name;
        }
        catch (Exception ex)
        {
            Log.Debug($"Zone name for {territory}: {ex.Message}");
        }

        return $"Zone {territory}";
    }
}

public enum PickTarget
{
    Ball,
    Cup,
    Tee,
    Checkpoint,
}

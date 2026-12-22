using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using XIVGolf.Physics;
using XIVGolf.Windows;

namespace XIVGolf.Course;

/// <summary>
/// The course being edited or played, the hole in play (<see cref="Round"/>), the game over all holes
/// (<see cref="Game"/>), checkpoints and scoring. Courses live in .json files (see <see cref="CourseIo"/>); the
/// player's results live in the plugin config. All of this is local to the plugin: nothing here touches the game.
/// </summary>
public sealed class CourseManager
{
    private readonly Plugin plugin;
    private readonly List<HoleResult> results = new();
    private readonly WindController windController = new();

    /// <summary>Whether the course editor is on screen (its selected hole is then live outside a game).</summary>
    private readonly Func<bool> editorActive;

    /// <summary>Reused by <see cref="ReturnOptions"/> (the menus ask every frame).</summary>
    private readonly List<ReturnOption> returnOptions = new();

    public CourseManager(Plugin plugin, Func<bool> editorActive)
    {
        this.plugin = plugin;
        this.editorActive = editorActive;
        EditorCourse = NewCourse();
        EditorDocument++;
        ResetHistory();
    }

    /// <summary>An editor test ended (<see cref="EndRound"/>): its ball is gone and the shot window should go too.</summary>
    public event Action? RoundEnded;

    private Configuration Config => plugin.Configuration;
    public CourseSettings Settings => Config.Course;

    // ------------------------------------------------------------------ which course

    /// <summary>The course open in the editor (possibly unsaved).</summary>
    public CourseData EditorCourse { get; private set; }

    /// <summary>The editor course has changes that are not saved to its file yet.</summary>
    public bool EditorDirty { get; private set; }

    /// <summary>The game being played (all holes of a course), or null.</summary>
    public GameSession? Game { get; private set; }

    /// <summary>The course that is live: the one being played, else the one in the editor.</summary>
    public CourseData Current => Game?.Course ?? EditorCourse;

    /// <summary>The live course is laid out in the zone the player is in.</summary>
    public bool CurrentInThisZone => Current.Territory == Plugin.ClientState.TerritoryType;

    /// <summary>
    /// Course objects can be placed here: the live course is laid out in this zone, or it is a blank, never-saved
    /// editor course (which moves to this zone when its first tee, cup or checkpoint is placed).
    /// </summary>
    public bool CanEditHere => CurrentInThisZone || (Game == null && EditorCourseBlank);

    /// <summary>
    /// The editor course is new and untouched: never saved, and nothing placed on its holes yet (a new course starts
    /// with one empty hole). Asked every frame by the editor: no LINQ.
    /// </summary>
    private bool EditorCourseBlank
    {
        get
        {
            if (EditorCourse.SourcePath != null)
                return false;
            foreach (var h in EditorCourse.Holes)
            {
                if (h.Tee != null || h.Cup != null || h.Checkpoints.Count > 0)
                    return false;
            }

            return true;
        }
    }

    /// <summary>The hole selected in the editor (index into the current course).</summary>
    public int SelectedHole { get; set; }

    public Round? Round { get; private set; }

    /// <summary>The wind right now for the live hole (updated every frame).</summary>
    public WindNow Wind { get; private set; } = WindNow.Calm;

    public IReadOnlyList<HoleResult> Results => results;

    public HoleData? Hole(int index)
    {
        var holes = Current.Holes;
        return index >= 0 && index < holes.Count ? holes[index] : null;
    }

    public HoleData? Selected => Hole(SelectedHole);

    /// <summary>
    /// The hole whose cup is live: the one being played, else (outside a game, while the editor is on screen) the one
    /// selected in the editor. Null otherwise: a course left in the editor is not live.
    /// </summary>
    public HoleData? LiveHole
    {
        get
        {
            if (!CurrentInThisZone)
                return null;
            if (Round is { Finished: false } r && r.Territory == Plugin.ClientState.TerritoryType)
                return Hole(r.HoleIndex);
            if (Game != null)
                return Game.State == GameState.Playing ? Hole(Game.HoleIndex) : null;
            return editorActive() ? Selected : null;
        }
    }

    // ------------------------------------------------------------------ editor: files

    /// <summary>A new course starts with one hole (default name and par), ready for its tee and cup.</summary>
    private CourseData NewCourse()
    {
        var course = new CourseData
        {
            Id = Guid.NewGuid().ToString("N"),
            Territory = Plugin.ClientState.TerritoryType,
            Name = "New course",
        };
        course.Holes.Add(NewHole(1));
        return course;
    }

    private HoleData NewHole(int number) => new()
    {
        Name = $"Hole {number}",
        CupRadius = Settings.DefaultCupRadius,
    };

    public void EditorNew()
    {
        if (Round != null)
            EndRound(); // a test of the old course: its ball and shot window go too
        EditorCourse = NewCourse();
        EditorDocument++;
        EditorDirty = false;
        SelectedHole = 0;
        ResetHistory();
    }

    /// <summary>Opens a course file in the editor.</summary>
    public void EditorOpen(CourseData course)
    {
        if (Round != null)
            EndRound();
        EditorCourse = course;
        EditorDocument++;
        EditorDirty = false;
        SelectedHole = 0;
        ResetHistory();
    }

    /// <summary>Saves the editor course to its file (or <paramref name="path"/>). Returns an error message, or null.</summary>
    public string? EditorSave(string? path = null)
    {
        try
        {
            path ??= EditorCourse.SourcePath ?? CourseIo.SuggestPath(EditorCourse);
            CourseIo.Save(EditorCourse, path);
            EditorDirty = false;
            CommitHistory();
            savedState = committed?.Json;
            return null;
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning($"Could not save course: {ex}");
            return ex.Message;
        }
    }

    /// <summary>Call after any change to the editor course.</summary>
    public void MarkEdited()
    {
        if (Game == null)
        {
            EditorDirty = true;
            editVersion++;
        }
    }

    /// <summary>
    /// Fills in the author of an untouched new course. It's part of the starting state, not an edit: undo can't take
    /// it away, and the course isn't marked unsaved for it.
    /// </summary>
    public void FillAuthor(string author)
    {
        if (editVersion != committedVersion || undoStack.Count > 0 || redoStack.Count > 0)
            return;
        EditorCourse.Author = author;
        committed = CaptureState();
        savedState = committed.Json;
    }

    // ------------------------------------------------------------------ editor: undo / redo

    /// <summary>How many steps back the editor keeps (courses are small: a few KB each).</summary>
    private const int HistoryLimit = 50;

    /// <summary>
    /// One state of the editor course: the course as JSON (layout only, as saved), the selected hole, and the course's
    /// per-hole bests (deleting or moving a hole re-numbers them, so undo puts them back too).
    /// </summary>
    private sealed record EditorState(string Json, int Selected);

    private readonly List<EditorState> undoStack = new();
    private readonly List<EditorState> redoStack = new();

    /// <summary>The state after the last committed change (what undo goes back from).</summary>
    private EditorState? committed;

    /// <summary>The course as last saved or opened (undoing back to it clears the unsaved mark).</summary>
    private string? savedState;

    /// <summary>Bumped by <see cref="MarkEdited"/>; a step is committed when it differs from <see cref="committedVersion"/>.</summary>
    private int editVersion;
    private int committedVersion;

    public bool CanUndo => undoStack.Count > 0 || (editVersion != committedVersion && committed != null);

    public bool CanRedo => redoStack.Count > 0 && editVersion == committedVersion;

    private EditorState CaptureState() => new(CourseIo.Serialize(EditorCourse), SelectedHole);

    /// <summary>
    /// Before a change that moves the selection (add, delete, reorder): undo should come back to the hole that was
    /// selected then, not to whichever was selected when the previous step was taken.
    /// </summary>
    private void KeepSelectionForUndo()
    {
        if (Game == null && committed != null && editVersion == committedVersion)
            committed = committed with { Selected = SelectedHole };
    }

    /// <summary>A course was opened or started: the history starts over from it.</summary>
    private void ResetHistory()
    {
        undoStack.Clear();
        redoStack.Clear();
        committed = CaptureState();
        savedState = committed.Json;
        committedVersion = editVersion;
    }

    /// <summary>
    /// Makes the edits since the last step one undo step. The editor calls this every frame while no field is being
    /// typed in or dragged, so a whole drag or a typed name is one step, not one per frame.
    /// </summary>
    public void CommitHistory()
    {
        if (Game != null || editVersion == committedVersion)
            return;
        committedVersion = editVersion;
        var now = CaptureState();
        if (committed != null && committed.Json != now.Json)
        {
            undoStack.Add(committed);
            if (undoStack.Count > HistoryLimit)
                undoStack.RemoveAt(0);
            redoStack.Clear();
        }

        committed = now;
    }

    /// <summary>Goes back one step (place, move, delete, reorder or a field's edit).</summary>
    public void Undo()
    {
        CommitHistory();
        if (undoStack.Count == 0 || committed == null)
            return;
        var back = undoStack[^1];
        undoStack.RemoveAt(undoStack.Count - 1);
        redoStack.Add(committed);
        Restore(back);
    }

    /// <summary>Goes forward again after <see cref="Undo"/>.</summary>
    public void Redo()
    {
        if (redoStack.Count == 0 || committed == null)
            return;
        var forward = redoStack[^1];
        redoStack.RemoveAt(redoStack.Count - 1);
        undoStack.Add(committed);
        Restore(forward);
    }

    /// <summary>
    /// Counts the courses brought into the editor (new or opened). Undo and redo swap in a copy of the same course
    /// and don't count: the editor's UI state (a folded header) survives them.
    /// </summary>
    public int EditorDocument { get; private set; }

    private void Restore(EditorState state)
    {
        if (Round != null)
            EndRound(); // a test of the hole as it was: its ball and shot window go
        var restored = CourseIo.Deserialize(state.Json);
        restored.SourcePath = EditorCourse.SourcePath;
        EditorCourse = restored;
        SelectedHole = Math.Clamp(state.Selected, 0, Math.Max(0, restored.Holes.Count - 1));

        committed = state;
        committedVersion = editVersion;
        EditorDirty = state.Json != savedState;
    }

    /// <summary>
    /// A blank, never-saved editor course follows the player to the zone they are in. With <paramref name="ensureHole"/>
    /// it also gets its default hole back if it has none.
    /// </summary>
    private void RehomeEmptyEditorCourse(bool ensureHole = false)
    {
        if (!EditorCourseBlank)
            return;
        EditorCourse.Territory = Plugin.ClientState.TerritoryType;
        if (ensureHole && EditorCourse.Holes.Count == 0)
            EditorCourse.Holes.Add(NewHole(1));
    }

    // ------------------------------------------------------------------ editor: holes

    public HoleData AddHole()
    {
        KeepSelectionForUndo();
        var course = Current;
        RehomeEmptyEditorCourse();
        var hole = NewHole(course.Holes.Count + 1);
        course.Holes.Add(hole);
        SelectedHole = course.Holes.Count - 1;
        MarkEdited();
        return hole;
    }

    public void RemoveHole(int index)
    {
        if (Hole(index) == null)
            return;
        KeepSelectionForUndo();
        if (Round != null && Round.Territory == Plugin.ClientState.TerritoryType)
        {
            if (Round.HoleIndex == index)
                Round = null;
            else if (Round.HoleIndex > index)
                Round.HoleIndex--; // keep pointing at the same hole
        }

        Current.Holes.RemoveAt(index);
        if (SelectedHole > index)
            SelectedHole--;
        SelectedHole = Math.Clamp(SelectedHole, 0, Math.Max(0, Current.Holes.Count - 1));
        MarkEdited();
    }

    public void MoveHole(int index, int delta)
    {
        var target = index + delta;
        var holes = Current.Holes;
        if (index < 0 || index >= holes.Count || target < 0 || target >= holes.Count || Round != null)
            return;
        KeepSelectionForUndo();
        (holes[index], holes[target]) = (holes[target], holes[index]);
        SelectedHole = target;
        MarkEdited();
    }

    /// <summary>Moves a hole to a new place in the list (the others shift), one undo step.</summary>
    public void MoveHoleTo(int from, int to)
    {
        var holes = Current.Holes;
        if (from < 0 || from >= holes.Count || to < 0 || to >= holes.Count || from == to || Round != null)
            return;
        KeepSelectionForUndo();
        var hole = holes[from];
        holes.RemoveAt(from);
        holes.Insert(to, hole);
        SelectedHole = to;
        MarkEdited();
    }

    public void SetCup(HoleData hole, Vector3 point, Vector3 normal)
    {
        RehomeEmptyEditorCourse(); // the first thing placed on a blank course lays it out in this zone
        hole.Cup = point;
        hole.CupNormal = normal.LengthSquared() > 0.5f ? Vector3.Normalize(normal) : Vector3.UnitY;
        MarkEdited();
    }

    public void SetTee(HoleData hole, Vector3 point)
    {
        RehomeEmptyEditorCourse();
        hole.TeeYaw = TeeYawForPlacing(hole);
        hole.Tee = point;
        MarkEdited();
    }

    /// <summary>
    /// The way a tee box placed now would face: a tee that's only being moved keeps its own direction, a new one
    /// starts facing the way the camera looks. After that it's changed in the editor.
    /// </summary>
    public static float TeeYawForPlacing(HoleData? hole)
    {
        if (hole?.Tee != null)
            return hole.TeeYaw;
        return Geometry.WorldCollision.TryGetCameraForward(out var look) ? Ui.Wrap360(MathF.Round(Ball.BearingOf(look))) : 0f;
    }

    public CheckpointData AddCheckpoint(HoleData hole, Vector3 point)
    {
        RehomeEmptyEditorCourse();
        var cp = new CheckpointData
        {
            Name = $"CheckPoint {hole.Checkpoints.Count + 1}",
            Position = point,
            Radius = Settings.DefaultCheckpointRadius,
        };
        hole.Checkpoints.Add(cp);
        MarkEdited();
        return cp;
    }

    // ------------------------------------------------------------------ game

    /// <summary>Starts a game on <paramref name="course"/> (from hole 1). Returns an error message, or null.</summary>
    public string? StartGame(CourseData course)
    {
        if (Game != null)
            return "A game is already running.";
        if (course.Territory != Plugin.ClientState.TerritoryType)
            return $"This course is in {Plugin.ZoneName(course.Territory)}. Travel there to play it.";
        var problems = CourseIo.Problems(course);
        if (problems.Count > 0)
            return "This course can't be played yet: " + string.Join(" ", problems);

        Game = new GameSession(course);
        Record(course).Plays++;
        Config.Save();
        StartHole(0);
        return null;
    }

    /// <summary>Plays the same course again from hole 1; the finished attempt is kept in the game's history.</summary>
    public void RetryGame()
    {
        if (Game == null)
            return;
        Game.NewAttempt();
        Record(Game.Course).Plays++;
        Config.Save();
        StartHole(0);
    }

    /// <summary>Starts the course over from hole 1: all hole scores are wiped, no penalty.</summary>
    public void RestartCourse()
    {
        if (Game == null)
            return;
        Game.Restart();
        Record(Game.Course).Plays++;
        Config.Save();
        StartHole(0);
        GolfChat.Print($"{Game.Course.Name}: restarted from hole 1.");
    }

    /// <summary>
    /// Picks up the hole that was in play when the player left the zone: same strokes, checkpoints and history,
    /// ball back where it lay. No penalty.
    /// </summary>
    public bool ContinueGameHole()
    {
        if (Game is not { State: GameState.Playing } g || g.Suspended is not { } r || r.HoleIndex != g.HoleIndex ||
            !CurrentInThisZone || Hole(r.HoleIndex) is not { } hole)
            return false;

        var at = r.Lies.Count > 0 ? r.Lies[^1] : hole.Tee;
        if (at is not { } pos)
            return false;

        Round = r;
        g.Suspended = null;
        g.Carry = null;
        plugin.PlaceBall(pos, snapToGround: true);
        GolfChat.Print($"Back to {hole.Name}.");
        return true;
    }

    public void QuitGame()
    {
        Game = null;
        Round = null;
        plugin.Ball.Remove();
        InvalidateDropCheck();

        // The game's course may have had more holes than the editor course: keep the editor selection valid.
        SelectedHole = Math.Clamp(SelectedHole, 0, Math.Max(0, EditorCourse.Holes.Count - 1));
    }

    /// <summary>
    /// Puts the ball back on the current hole's tee. The strokes already played on the hole are kept, plus the
    /// back-to-checkpoint penalty, so a restart can't erase a bad hole. A hole that was never started in this attempt
    /// (e.g. the course was restarted from another zone) simply starts, without a penalty.
    /// </summary>
    public bool RestartGameHole()
    {
        if (Game is not { State: GameState.Playing } g)
            return false;

        var inPlay = Round is { Finished: false } r && r.HoleIndex == g.HoleIndex;
        var carry = inPlay ? (Round!.Strokes, Round.Penalties) : g.Carry;
        if (!StartHole(g.HoleIndex))
            return false;

        if (carry is not { } c)
            return true; // nothing played on this hole yet: StartHole announced it

        Round!.Strokes = c.Strokes;
        Round.Penalties = c.Penalties + Settings.CheckpointPenalty;
        GolfChat.Print("Back to the tee" + (Settings.CheckpointPenalty > 0 ? $" (+{Settings.CheckpointPenalty} penalty)." : "."));
        return true;
    }

    /// <summary>Skips the wait after a hole and goes to the next one.</summary>
    public void NextHoleNow()
    {
        if (Game is { State: GameState.HoleDone } g)
            g.NextHoleAt = 0;
    }

    /// <summary>Records are kept by course id (by name for a course without one).</summary>
    private static string RecordKey(CourseData course) => string.IsNullOrWhiteSpace(course.Id) ? course.Name : course.Id;

    public CourseRecord Record(CourseData course)
    {
        var key = RecordKey(course);
        if (!Config.Records.TryGetValue(key, out var rec))
            Config.Records[key] = rec = new CourseRecord();
        rec.Name = course.Name;
        UpgradeBests(rec, course);
        return rec;
    }

    public CourseRecord? FindRecord(CourseData course)
    {
        if (!Config.Records.TryGetValue(RecordKey(course), out var rec))
            return null;
        UpgradeBests(rec, course);
        return rec;
    }

    /// <summary>
    /// Bests saved before 0.10.2 are by hole index: give each to the hole now at that index (once, then saved).
    /// </summary>
    private void UpgradeBests(CourseRecord rec, CourseData course)
    {
        rec.BestByHole ??= new Dictionary<string, int>();
        if (rec.BestHole is not { Count: > 0 })
            return;

        foreach (var (index, best) in rec.BestHole)
        {
            if (index >= 0 && index < course.Holes.Count)
                rec.BestByHole.TryAdd(course.Holes[index].Id, best);
        }

        rec.BestHole.Clear();
        Config.Save();
    }

    // ------------------------------------------------------------------ holes in play

    /// <summary>Starts playing a hole: the ball goes to the tee (your feet if the hole has no tee yet).</summary>
    public bool StartHole(int index)
    {
        var hole = Hole(index);
        if (hole == null || !CurrentInThisZone)
            return false;

        if (hole.Tee == null)
        {
            if (Game != null || plugin.PlayerPosition is not { } me)
                return false;
            SetTee(hole, me);
        }

        SelectedHole = index;
        windController.NewHole(); // a fresh random wind for every hole started (restarts too)
        Round = new Round(Plugin.ClientState.TerritoryType, index, hole.Par);
        Round.Lies.Add(hole.Tee!.Value);
        Game?.OnHoleStarted(index);
        if (Game != null)
        {
            Game.Suspended = null;
            Game.Carry = null;
        }
        plugin.PlaceBall(hole.Tee!.Value, snapToGround: true);

        mulligan = null;
        plugin.Feedback.OnRoundStart(hole.Name, hole.Par, hole.Cup is { } pin ? new Vector2(pin.X - hole.Tee.Value.X, pin.Z - hole.Tee.Value.Z).Length() : null);
        GolfChat.Print($"{hole.Name}, par {hole.Par}" + (hole.Cup is { } cup ? $", {Vector3.Distance(hole.Tee.Value, cup):F0} y to the pin." : " (no cup placed yet)."));
        return true;
    }

    /// <summary>
    /// Ends an editor test (practice round, or a ball dropped to try a checkpoint): the round stops, the ball is
    /// taken off the course and the shot window is hidden. Does nothing while a game runs (games end with
    /// <see cref="QuitGame"/>).
    /// </summary>
    public void EndRound()
    {
        if (Game != null)
            return;
        Round = null;
        mulligan = null;
        plugin.Ball.Remove();
        InvalidateDropCheck();
        RoundEnded?.Invoke();
    }

    /// <summary>Called after a successful hit.</summary>
    public void OnHit()
    {
        if (Round is { Finished: false } r)
        {
            // Practice: remember what this shot changes, so it can be taken back (once).
            mulligan = Game == null
                ? (r.Strokes, r.Penalties, r.Lies.Count, plugin.Ball.Shot?.Start ?? (r.Lies.Count > 0 ? r.Lies[^1] : plugin.Ball.Position))
                : null;
            r.Strokes++;
        }
    }

    // ------------------------------------------------------------------ gimme and mulligan

    /// <summary>
    /// A gimme: in a round, the ball stopped within <see cref="CourseSettings.GimmeDistance"/> of the cup, so the
    /// tap-in is counted (+1 stroke). Returns the hole whose cup to knock the ball into, or null.
    /// </summary>
    public HoleData? TryGimme(Vector3 ball)
    {
        if (Settings.GimmeDistance <= 0f || Round is not { Finished: false } r || !CurrentInThisZone ||
            Hole(r.HoleIndex) is not { Cup: { } cup } hole)
            return null;
        if (new Vector2(cup.X - ball.X, cup.Z - ball.Z).Length() > Settings.GimmeDistance || MathF.Abs(cup.Y - ball.Y) > 0.5f)
            return null;

        r.Strokes++;
        mulligan = null;
        GolfChat.Print("Gimme: the tap-in counts as one stroke.");
        return hole;
    }

    /// <summary>What the last practice shot changed (strokes, penalties, lies kept, where it was hit from); null = nothing to take back.</summary>
    private (int Strokes, int Penalties, int Lies, Vector3 Lie)? mulligan;

    /// <summary>A free retake of the last shot: practice (editor tests) only, once per shot, after the ball stops.</summary>
    public bool CanMulligan
    {
        get
        {
            if (Game != null || mulligan == null || Round is not { Finished: false } || !CurrentInThisZone)
                return false;
            lock (plugin.Ball.Sync)
                return !plugin.Ball.IsMoving;
        }
    }

    /// <summary>Puts the ball back where the last shot was hit from and takes back its stroke and penalties.</summary>
    public bool TakeMulligan()
    {
        if (!CanMulligan || Round is not { } r || mulligan is not { } m)
            return false;

        plugin.PlaceBall(m.Lie, snapToGround: true);
        r.Strokes = m.Strokes;
        r.Penalties = m.Penalties;
        if (r.Lies.Count > m.Lies)
            r.Lies.RemoveRange(m.Lies, r.Lies.Count - m.Lies);
        mulligan = null;
        GolfChat.Print("Mulligan: that shot never happened.");
        return true;
    }

    /// <summary>Called when a shot ends; hazards and lost balls cost penalty strokes.</summary>
    /// <returns>Penalty strokes added for this shot.</returns>
    public int OnShotFinished(ShotStats shot)
    {
        windController.NextShot(); // random wind: a new one for the next shot

        if (Round is not { Finished: false } r)
            return 0;

        if (!(shot.InHazard || shot.Lost))
        {
            // The game's longest shot, for the results card (holed shots count too: they finish before the hole does).
            if (Game is { State: GameState.Playing } g && r.HoleIndex == g.HoleIndex)
            {
                g.RecordShot(shot.Total, shot.Carry ?? shot.Total);

                // An approach (lofted, not holed, a real shot): how close it stopped to the pin.
                if (!shot.Holed && shot.LoftDegrees >= 5f && shot.Total >= 10f && LiveHole?.Cup is { } cup)
                {
                    var ball = plugin.Ball.Position;
                    g.RecordApproach(new System.Numerics.Vector2(cup.X - ball.X, cup.Z - ball.Z).Length());
                }
            }

            // A normal shot: remember where the ball stopped (for "go back 1 / 2 shots").
            if (!shot.Holed)
            {
                r.Lies.Add(plugin.Ball.Position);
                if (r.Lies.Count > 8)
                    r.Lies.RemoveAt(0);
            }

            return 0;
        }

        r.Penalties += Settings.HazardPenalty;
        if (Settings.HazardPenalty > 0)
            GolfChat.Print($"+{Settings.HazardPenalty} penalty stroke.");
        return Settings.HazardPenalty;
    }

    /// <summary>What the finished hole scored, for the on-screen announcement.</summary>
    public readonly record struct HoledInfo(string HoleName, int Total, int Par, bool NewBest, bool GameOver);

    /// <summary>Scores the hole. Returns null when no round is running (practice).</summary>
    public HoledInfo? OnHoled()
    {
        if (Round is not { Finished: false } r)
        {
            GolfChat.Print("In the hole. Practice: nothing recorded.");
            return null;
        }

        var hole = Hole(r.HoleIndex);
        r.Finished = true;
        var name = hole?.Name ?? $"Hole {r.HoleIndex + 1}";
        results.Add(new HoleResult(name, r.Par, r.Strokes, r.Penalties, DateTime.Now));

        var newBest = false;
        var gameOver = false;
        var best = string.Empty;
        if (Game != null)
        {
            var rec = Record(Game.Course);
            var holeId = r.HoleIndex >= 0 && r.HoleIndex < Game.Course.Holes.Count ? Game.Course.Holes[r.HoleIndex].Id : null;
            if (holeId != null && (!rec.BestByHole.TryGetValue(holeId, out var prev) || r.Total < prev))
            {
                newBest = rec.BestByHole.ContainsKey(holeId);
                if (newBest)
                    best = $" Personal best (was {prev}).";
                rec.BestByHole[holeId] = r.Total;
            }

            Game.OnHoleFinished(r.HoleIndex, r.Strokes, r.Penalties);
            if (Game.State == GameState.Finished)
            {
                gameOver = true;
                rec.Finished++;
                Game.PreviousBestTotal = rec.BestTotal;
                if (rec.BestTotal == null || Game.Total < rec.BestTotal)
                {
                    Game.NewBestTotal = rec.BestTotal != null;
                    rec.BestTotal = Game.Total;
                }
            }

            Config.Save();
        }

        var penalties = r.Penalties > 0 ? $" ({r.Strokes} strokes + {r.Penalties} penalty)" : string.Empty;
        GolfChat.Print($"{name}: holed in {r.Total}{penalties}, par {r.Par}: {Round.ScoreName(r.Total, r.Par)}.{best}");
        if (gameOver && Game != null)
            GolfChat.Print($"{Game.Course.Name} finished: {Game.Total} strokes, par {Game.Course.Par} ({GameSession.VsPar(Game.Total - Game.Course.Par)}).");
        return new HoledInfo(name, r.Total, r.Par, newBest, gameOver);
    }

    /// <summary>Every frame: next hole after a pause, the ball's cup target and wind, and checkpoints the ball's shot passes through or stops in.</summary>
    public void Update()
    {
        if (Game is { State: GameState.HoleDone } g && Environment.TickCount64 / 1000.0 >= g.NextHoleAt && ReadyToPlaceAt(Hole(g.HoleIndex + 1)?.Tee))
            StartHole(g.HoleIndex + 1);

        var ball = plugin.Ball;
        var live = LiveHole;
        var cup = live?.Cup is { } c
            ? new CupTarget(c, live!.CupNormal, live.CupRadius, Settings.CaptureSpeed)
            : (CupTarget?)null;

        Vector3 pos;
        bool track;
        ShotStats? shot;
        lock (ball.Sync)
        {
            Wind = windController.Update(live, ball.IsMoving);
            var sameZone = ball.Territory == Plugin.ClientState.TerritoryType;
            ball.Cup = sameZone ? cup : null;
            ball.Wind = sameZone ? Wind.Velocity : Vector3.Zero;
            pos = ball.Position;
            shot = ball.Shot;

            // Checkpoints count wherever a shot takes the ball: flying over, rolling through or stopping inside.
            // Not when the ball is put somewhere by hand, and not the jump back after water / out of bounds / a lost
            // ball (the ball then re-settles at its last lie, still "moving", with the finished shot attached).
            track = shot != null && sameZone && !shot.Lost && !shot.InHazard && (ball.IsMoving || shot.Finished);
        }

        if (!track || shot == null || Round is not { Finished: false } r || Hole(r.HoleIndex) is not { } hole)
        {
            trackedShot = null;
            return;
        }

        // The path since last frame (from the shot's start on its first frame), so fast balls can't skip a small area.
        // Checkpoint areas are prisms on the map: height doesn't count.
        var from = ReferenceEquals(shot, trackedShot) ? trackedPos : shot.Start;
        trackedShot = shot;
        trackedPos = pos;

        for (var i = 0; i < hole.Checkpoints.Count; i++)
        {
            var cp = hole.Checkpoints[i];
            if (r.Reached.Contains(i) || !cp.SegmentHitsXZ(from, pos))
                continue;

            r.Reached.Add(i);
            r.LastCheckpoint = i;
            GolfChat.Print($"Checkpoint reached: {cp.Name}.");
            plugin.Feedback.OnCheckpoint(cp.Name);
        }
    }

    private ShotStats? trackedShot;
    private Vector3 trackedPos;

    // ------------------------------------------------------------------ going back

    /// <summary>A place the ball can be put back to during a hole, and what it costs.</summary>
    public sealed record ReturnOption(string Label, Vector3 Position, int Penalty, int StepsBack);

    /// <summary>
    /// Where the ball can go back to now: the tee and every checkpoint reached (checkpoint penalty each), and, if
    /// the course allows it, where the ball lay 1 or 2 shots ago (checkpoint penalty per shot stepped back).
    /// The same list is refilled by the next call: use it right away, don't keep or change it.
    /// </summary>
    public List<ReturnOption> ReturnOptions()
    {
        var list = returnOptions;
        list.Clear();
        if (Round is not { Finished: false } r || Hole(r.HoleIndex) is not { } hole || !CurrentInThisZone)
            return list;

        var p = Settings.CheckpointPenalty;
        if (Current.AllowStepBack)
        {
            for (var steps = 1; steps <= 2 && r.Lies.Count > steps; steps++)
                list.Add(new ReturnOption(steps == 1 ? "1 shot back" : "2 shots back", r.Lies[r.Lies.Count - 1 - steps], p * steps, steps));
        }

        // Checkpoints reached, latest in the hole's order first (asked every frame by the menus: no LINQ).
        for (var i = hole.Checkpoints.Count - 1; i >= 0; i--)
        {
            if (r.Reached.Contains(i))
                list.Add(new ReturnOption(hole.Checkpoints[i].Name, hole.Checkpoints[i].Position, p, 0));
        }

        if (hole.Tee is { } tee)
            list.Add(new ReturnOption("Tee", tee, p, 0));
        return list;
    }

    /// <summary>Puts the ball at <paramref name="option"/> and charges its penalty.</summary>
    public bool ReturnTo(ReturnOption option)
    {
        if (Round is not { Finished: false } r)
            return false;

        // The option may come from an earlier frame's menu: stepping back needs that many earlier lies.
        if (option.StepsBack > 0 && option.StepsBack >= r.Lies.Count)
            return false;
        lock (plugin.Ball.Sync)
        {
            if (plugin.Ball.IsMoving)
                return false; // wait for the shot to finish
        }

        plugin.PlaceBall(option.Position, snapToGround: true);
        r.Penalties += option.Penalty;
        mulligan = null;

        if (option.StepsBack > 0)
        {
            // Stepping back drops the positions after the one returned to.
            r.Lies.RemoveRange(r.Lies.Count - option.StepsBack, option.StepsBack);
        }
        else
        {
            r.Lies.Clear();
            r.Lies.Add(option.Position);
        }

        GolfChat.Print($"Back to {option.Label}" + (option.Penalty > 0 ? $" (+{option.Penalty} penalty)." : "."));
        return true;
    }

    // ------------------------------------------------------------------ drop a stuck ball at the player's feet

    /// <summary>Whether the ball can be dropped at the player's feet right now, where, and if not, why.</summary>
    public readonly record struct DropInfo(bool Allowed, string Reason, Vector3 Point, bool Relevant);

    /// <summary>
    /// A stuck ball (e.g. wedged where nobody can stand) may be moved to the ground under the player, for a
    /// penalty: the player must be within <see cref="CourseSettings.DropMaxDistance"/> of the ball, the ground must
    /// be playable, and the spot must be outside a sphere of <see cref="CourseSettings.NoDropRadius"/> around the cup.
    /// </summary>
    public DropInfo CheckDrop()
    {
        // The shot window and the game menu both ask every frame: work it out once per frame.
        if (dropCheckFrame != plugin.Frame)
        {
            dropCheck = ComputeDrop();
            dropCheckFrame = plugin.Frame;
        }

        return dropCheck;
    }

    /// <summary>Forgets the cached <see cref="CheckDrop"/> result (the ball or the round changed during this frame).</summary>
    public void InvalidateDropCheck() => dropCheckFrame = -1;

    private long dropCheckFrame = -1;
    private DropInfo dropCheck;

    private DropInfo ComputeDrop()
    {
        if (Round is not { Finished: false } r || Hole(r.HoleIndex) is not { } hole || !CurrentInThisZone)
            return new DropInfo(false, "No hole in play", default, false);

        Vector3 ball;
        bool resting;
        lock (plugin.Ball.Sync)
        {
            ball = plugin.Ball.Position;
            resting = plugin.Ball.State == BallState.Resting;
        }

        if (!resting)
            return new DropInfo(false, "Ball still moving", default, false);
        if (Game != null && Game.DropsUsed >= Settings.MaxDropsPerGame)
            return new DropInfo(false, "No drops left", default, false);
        if (plugin.PlayerPosition is not { } me)
            return new DropInfo(false, "No position", default, false);

        var dist = Vector3.Distance(me, ball);
        if (dist > Settings.DropMaxDistance)
            return new DropInfo(false, Ui.Inv($"Too far from the ball ({dist:F0}/{Settings.DropMaxDistance:F0} y)"), default, false);

        if (plugin.GroundUnderPlayer() is not { } ground)
            return new DropInfo(false, "No ground", default, true);

        var kind = plugin.Surfaces.Classify(ground.Material).Kind;
        var hazard = kind is Surfaces.SurfaceKind.Water or Surfaces.SurfaceKind.OutOfBounds ||
                     (plugin.Surfaces.Settings.Profiles.TryGetValue(kind, out var profile) && profile.Hazard);
        if (hazard)
            return new DropInfo(false, $"Can't drop on {kind}", default, true);

        if (hole.Cup is { } cup && Vector3.Distance(ground.Point, cup) < Settings.NoDropRadius)
            return new DropInfo(false, "Too close to the hole", default, true);

        return new DropInfo(true, string.Empty, ground.Point, true);
    }

    /// <summary>Drops still allowed in the current game (unlimited outside a game, e.g. testing a hole).</summary>
    public int DropsLeft => Game != null ? Math.Max(0, Settings.MaxDropsPerGame - Game.DropsUsed) : int.MaxValue;

    /// <summary>Moves the stuck ball to the ground under the player, with the drop penalty.</summary>
    public bool DropAtFeet()
    {
        var drop = ComputeDrop();
        if (!drop.Allowed || Round is not { Finished: false } r)
        {
            if (drop.Reason.Length > 0)
                GolfChat.Error(drop.Reason);
            return false;
        }

        plugin.PlaceBall(drop.Point, snapToGround: true);
        r.Penalties += Settings.DropPenalty;
        mulligan = null;
        if (Game != null)
            Game.DropsUsed++;

        // The dropped spot replaces the stuck one in the "go back" history.
        if (r.Lies.Count > 0)
            r.Lies[^1] = drop.Point;
        else
            r.Lies.Add(drop.Point);

        var left = Game != null ? $" {DropsLeft} drop{(DropsLeft == 1 ? string.Empty : "s")} left this game." : string.Empty;
        GolfChat.Print("Ball dropped at your feet" + (Settings.DropPenalty > 0 ? $" (+{Settings.DropPenalty} penalty)." : ".") + left);
        return true;
    }

    /// <summary>Where "back to checkpoint" would put the ball: the last checkpoint reached, else the tee.</summary>
    public (Vector3 Position, string Name)? ReturnTarget()
    {
        if (Round is { Finished: false } r && Hole(r.HoleIndex) is { } hole)
        {
            if (r.LastCheckpoint is { } i && i < hole.Checkpoints.Count)
                return (hole.Checkpoints[i].Position, hole.Checkpoints[i].Name);
            if (hole.Tee is { } tee)
                return (tee, "tee");
        }

        return null;
    }

    /// <summary>
    /// Moves the ball to the last checkpoint reached (or the tee), with the back-to-checkpoint penalty. Like the
    /// "Go back" menu, not while the ball is moving.
    /// </summary>
    public bool ReturnToCheckpoint() =>
        ReturnTarget() is { } target && ReturnTo(new ReturnOption(target.Name, target.Position, Settings.CheckpointPenalty, 0));

    /// <summary>The player is in the course's zone and the ground at <paramref name="point"/> is loaded.</summary>
    private bool ReadyToPlaceAt(Vector3? point) =>
        CurrentInThisZone && point is { } p && plugin.PlayerPosition != null && Geometry.WorldCollision.IsAvailable &&
        Geometry.WorldCollision.FindGround(p + new Vector3(0, 1f, 0), out _);

    public void OnTerritoryChanged()
    {
        // A game stays open: coming back to its zone lets the player restart the hole they were on, with its strokes.
        if (Game != null && Round is { Finished: false } r && r.HoleIndex == Game.HoleIndex)
        {
            Game.Carry = (r.Strokes, r.Penalties);
            Game.Suspended = r;
        }
        Round = null;
        if (Game == null)
        {
            SelectedHole = 0;
            RehomeEmptyEditorCourse(ensureHole: true);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using XIVGolf.Course;
using XIVGolf.Physics;

namespace XIVGolf.Windows;

/// <summary>Course editor page: course file (new / open / save), course details, holes, tee / cup / checkpoints, wind.</summary>
public sealed partial class MainWindow
{
    /// <summary>The editor course (<see cref="CourseManager.EditorDocument"/>) whose "Course details" header got its first open/folded state.</summary>
    private int detailsDecidedFor = -1;

    private readonly FileDialogManager fileDialog = new();

    /// <summary>An action waiting for "discard unsaved changes?" confirmation.</summary>
    private (string What, Action Action)? pendingDiscard;

    /// <summary>The last file error (open / save), kept visible in the window until the next success.</summary>
    private string? editorError;

    /// <summary>A ball was dropped from the editor ("Ball here") to try a checkpoint.</summary>
    private bool testBallPlaced;

    private CourseManager CourseMgr => plugin.Course;

    /// <summary>
    /// Where the ball was when the editor page was entered (null: no ball). A ball placed or moved since then was
    /// placed from the editor (a test, "Ball here", the ball placed with the mouse) and goes when the editor is left.
    /// </summary>
    private Vector3? ballAtEditorEntry;

    /// <summary>A test from the editor is running: a practice round, or a ball dropped at a checkpoint. Never during a game.</summary>
    private bool EditorTestRunning => CourseMgr.Game == null && (CourseMgr.Round != null || (testBallPlaced && Ball.IsPlaced));

    /// <summary>The editor page has just come on screen: remembers the ball's position (see <see cref="ballAtEditorEntry"/>).</summary>
    private void OnEditorEntered()
    {
        ballAtEditorEntry = BallLie()?.Position;
    }

    /// <summary>The ball on the course was placed or moved while the editor was on screen (no game running).</summary>
    private bool BallFromEditor()
    {
        if (CourseMgr.Game != null || BallLie() is not { } lie)
            return false;
        return ballAtEditorEntry is not { } entry || Vector3.DistanceSquared(entry, lie.Position) > 0.25f;
    }

    /// <summary>Ends the editor's test: the round stops, the ball comes off the course and the shot window hides. A game is left alone.</summary>
    private void EndEditorTest()
    {
        if (EditorTestRunning)
            CourseMgr.EndRound();
        testBallPlaced = false;
    }

    /// <summary>
    /// The editor page was closed or left (any route: "&lt; Menu", closing the window, another page): like closing the
    /// editor, a test running from it ends (its round, the ball placed from the editor and the shot window go), and
    /// placing course objects with the mouse stops. The overlay stops drawing the edited course by itself (it is only
    /// drawn while the editor is on screen or a round runs). A game is left alone.
    /// </summary>
    private void OnEditorLeft()
    {
        if (EditorTestRunning || BallFromEditor())
            CourseMgr.EndRound();
        testBallPlaced = false;
        ballAtEditorEntry = null;
        if (plugin.PickMode && plugin.PickTarget != PickTarget.Ball)
            plugin.PickMode = false;
    }

    /// <summary>Width of the editor's left-hand label column (fits the longest label, follows the font size).</summary>
    private static float EditorLabelWidth =>
        MathF.Max(ImGui.CalcTextSize("Description").X, ImGui.CalcTextSize("Checkpoints").X) + (ImGui.GetStyle().ItemSpacing.X * 2);

    /// <summary>The ball's position and ground normal, read under its lock (null when no ball is placed).</summary>
    private (Vector3 Position, Vector3 Normal)? BallLie()
    {
        lock (Ball.Sync)
            return Ball.IsPlaced ? (Ball.Position, Ball.ContactNormal) : null;
    }

    /// <summary>A file action worked: a toast (not a line in the window), and any earlier error is cleared.</summary>
    private void EditorSuccess(string message, NotificationType type = NotificationType.Success)
    {
        editorError = null;
        Plugin.NotificationManager.AddNotification(new Notification { Content = message, Type = type, Title = "XIV Golf" });
    }

    /// <summary>A file action failed: shown in the window (until the next success) and as an error toast.</summary>
    private void EditorError(string message)
    {
        message = Ui.HidePath(message);
        editorError = message;
        Plugin.NotificationManager.AddNotification(new Notification { Content = message, Type = NotificationType.Error, Title = "XIV Golf" });
    }

    /// <summary>Runs <paramref name="action"/>, first asking to discard unsaved editor changes if there are any.</summary>
    private void GuardUnsaved(string what, Action action)
    {
        if (CourseMgr.EditorDirty)
            pendingDiscard = (what, action);
        else
            action();
    }

    /// <summary>A left-hand field label; the field that follows starts at the fixed label column on the same line.</summary>
    private static void FieldLabel(string label)
    {
        ImGui.AlignTextToFramePadding();
        ImGui.Text(label);
        ImGui.SameLine(EditorLabelWidth);
    }

    /// <summary>What was just deleted ("Hole 2 deleted"), shown with an Undo button until <see cref="deletedUntil"/>.</summary>
    private string? deletedNote;
    private DateTime deletedUntil;

    /// <summary>How long the "deleted · Undo" note stays.</summary>
    private static readonly TimeSpan DeletedNoteTime = TimeSpan.FromSeconds(8);

    private void NoteDeleted(string what)
    {
        deletedNote = $"{what} deleted";
        deletedUntil = DateTime.UtcNow + DeletedNoteTime;
    }

    /// <summary>Width of the hole list pane at first (the split can be dragged), unscaled.</summary>
    private const float HoleListWidth = 190f;

    /// <summary>
    /// The editor: a top strip (file, unsaved mark, New / Open / Save, the gold Test this hole and the ... menu),
    /// the course details folded away once filled in, then two panes side by side: the hole list on the left, the
    /// selected hole on the right, each scrolling on its own so the hole being edited is always in view.
    /// </summary>
    private void DrawEditorPage()
    {
        if (CourseMgr.Game != null)
        {
            ImGui.TextWrapped("A game is running. Quit it to edit courses.");
            if (ImGui.Button("Quit game##editorQuit"))
                CourseMgr.QuitGame();
            return;
        }

        // Edits become undo steps once nothing is being typed in or dragged (a whole drag is one step).
        if (!ImGui.IsAnyItemActive())
            CourseMgr.CommitHistory();

        DrawEditorStrip(CourseMgr.EditorCourse);
        DrawDeletedNote();

        // Read the course after the strip: New, Open, Undo and Redo replace the editor's course object mid-frame, and
        // everything below must draw the new one (its selected hole may not exist in the old one).
        var course = CourseMgr.EditorCourse;

        if (pendingDiscard is { } pd)
        {
            ImGui.TextColored(Ui.Bad, $"Unsaved changes will be lost. {pd.What} anyway?");
            ImGui.SameLine();
            if (Ui.DangerButton("Discard##discardYes"))
            {
                pendingDiscard = null;
                pd.Action();
            }

            ImGui.SameLine();
            if (ImGui.Button("Keep editing##discardNo"))
                pendingDiscard = null;
        }

        course = CourseMgr.EditorCourse; // "Discard" above may have opened another course this frame

        if (editorError != null)
        {
            using (ImRaii.PushColor(ImGuiCol.Text, Ui.Bad))
                ImGui.TextWrapped(editorError);
        }

        DrawTestStatus(course);

        // Course details: open for a new course, folded for one that already has a name of its own.
        var fresh = string.IsNullOrWhiteSpace(course.Name) || course.Name == "New course";
        using (ImRaii.PushColor(ImGuiCol.Header, new Vector4(1f, 1f, 1f, 0.06f))
                   .Push(ImGuiCol.HeaderHovered, new Vector4(1f, 1f, 1f, 0.10f))
                   .Push(ImGuiCol.HeaderActive, new Vector4(1f, 1f, 1f, 0.14f)))
        {
            // Open or folded is decided once, when a course comes into the editor; after that it's the player's. (A
            // DefaultOpen flag that follows "fresh" every frame folded the header, and its text boxes, as soon as the
            // first letter of a new name was typed.)
            // A new, unsaved course gets your character as its author (here, on the main thread: the object table
            // can't be read where the course is created, at plugin start).
            if (authorFilledFor != CourseMgr.EditorDocument && course.SourcePath == null && string.IsNullOrEmpty(course.Author) &&
                Plugin.CharacterName is { Length: > 0 } me)
            {
                CourseMgr.FillAuthor(me);
                authorFilledFor = CourseMgr.EditorDocument;
            }

            if (detailsDecidedFor != CourseMgr.EditorDocument)
            {
                ImGui.SetNextItemOpen(fresh, ImGuiCond.Always);
                detailsDecidedFor = CourseMgr.EditorDocument;
            }

            var header = $"Course details: {course.Name}{HudText.Separator}{Plugin.ZoneName(course.Territory)}{HudText.Separator}{Ui.Plural(course.Holes.Count, "hole")}, par {course.Par}###courseDetails";
            if (ImGui.CollapsingHeader(header))
                DrawCourseDetails(course);
        }

        ImGui.Spacing();

        // The two panes: a resizable split, each side its own scrolling child filling the rest of the window.
        using var split = ImRaii.Table("##editorSplit", 2, ImGuiTableFlags.Resizable | ImGuiTableFlags.BordersInnerV);
        if (!split.Success)
            return;
        ImGui.TableSetupColumn("##holesPane", ImGuiTableColumnFlags.WidthFixed, Ui.Px(HoleListWidth));
        ImGui.TableSetupColumn("##holePane", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableNextRow();
        var height = MathF.Max(Ui.Px(160f), ImGui.GetContentRegionAvail().Y - (ImGui.GetStyle().CellPadding.Y * 2f) - 1f);

        ImGui.TableNextColumn();
        using (var left = ImRaii.Child("##holesChild", new Vector2(0f, height)))
        {
            if (left.Success)
                DrawHoleList(course);
        }

        ImGui.TableNextColumn();
        using (var right = ImRaii.Child("##holeChild", new Vector2(0f, height)))
        {
            if (!right.Success)
                return;
            if (CourseMgr.Selected is not { } hole)
            {
                ImGui.TextColored(Palette.Caption, "Add a hole on the left, then place its tee and cup here.");
                return;
            }

            Ui.Section($"Editing {hole.Name}");
            if (!CourseMgr.CanEditHere)
                ImGui.TextColored(Ui.Bad, $"This course is laid out in {Plugin.ZoneName(course.Territory)}. Go there to edit its holes.");
            using (Ui.DisabledWhy(!CourseMgr.CanEditHere, $"Only in {Plugin.ZoneName(course.Territory)}"))
                DrawHoleEditor(hole);
        }
    }

    /// <summary>
    /// The editor's top strip: the file (with a gold * when unsaved), New / Open / Save, Undo / Redo, and on the right
    /// the gold Test this hole (always in view: making and playing one click apart).
    /// </summary>
    private void DrawEditorStrip(CourseData course)
    {
        var file = course.SourcePath != null ? System.IO.Path.GetFileNameWithoutExtension(course.SourcePath) : "New course (not saved)";
        ImGui.AlignTextToFramePadding();
        if (CourseMgr.EditorDirty)
        {
            ImGui.TextColored(Ui.Accent, $"{file} *");
        }
        else
        {
            ImGui.TextColored(Palette.Caption, file);
        }

        ImGui.SameLine();
        if (ImGui.Button("New##edNew"))
            GuardUnsaved("Start a new course", () => { CourseMgr.EditorNew(); EditorSuccess("New course.", NotificationType.Info); });
        ImGui.SameLine();
        if (ImGui.Button("Open...##edOpen"))
        {
            courseList = null; // the list is read fresh each time it opens
            ImGui.OpenPopup("##edOpenPopup");
        }
        DrawOpenPopup();
        ImGui.SameLine();
        if (ImGui.Button("Save##edSave"))
            SaveEditorCourse(course, null);
        // Undo / redo: every editor change (place, move, delete, reorder, a field's edit).
        ImGui.SameLine(0, ImGui.GetStyle().ItemSpacing.X * 3f);
        using (ImRaii.Disabled(!CourseMgr.CanUndo))
        {
            if (ImGui.Button("Undo##edUndo"))
            {
                CourseMgr.Undo();
                deletedNote = null;
            }
        }

        ImGui.SameLine();
        using (ImRaii.Disabled(!CourseMgr.CanRedo))
        {
            if (ImGui.Button("Redo##edRedo"))
                CourseMgr.Redo();
        }

        // Right side: Test (gold).
        var testing = CourseMgr.Round is { Finished: false };
        var testLabel = testing ? "Restart test###edTest" : "Test this hole###edTest";
        ImGui.SameLine();
        var testW = Ui.ButtonWidth(testLabel) + Ui.Px(10f); // room for the pennant notch
        Ui.AlignRight(testW);
        var here = CourseMgr.CurrentInThisZone;
        using (ImRaii.Disabled(!here || CourseMgr.Selected == null))
        {
            if (Ui.SelectableButton(testLabel, true, new Vector2(testW, 0f)))
                CourseMgr.StartHole(CourseMgr.SelectedHole);
        }

    }

    /// <summary>"Hole 2 deleted · Undo" under the strip for a few seconds after a delete (no "are you sure?" first).</summary>
    private void DrawDeletedNote()
    {
        if (deletedNote == null)
            return;
        if (DateTime.UtcNow > deletedUntil || !CourseMgr.CanUndo)
        {
            deletedNote = null;
            return;
        }

        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(Palette.Caption, deletedNote);
        ImGui.SameLine();
        if (ImGui.Button("Undo##deletedUndo"))
        {
            CourseMgr.Undo();
            deletedNote = null;
        }
    }

    private void SaveEditorCourse(CourseData course, string? path)
    {
        var error = CourseMgr.EditorSave(path);
        if (error == null)
            EditorSuccess($"Saved {System.IO.Path.GetFileName(path ?? course.SourcePath)}");
        else
            EditorError($"Could not save: {error}");
    }

    /// <summary>While a test runs: its count and the places the ball can be sent back to, under the strip.</summary>
    private void DrawTestStatus(CourseData course)
    {
        if (EditorTestRunning)
        {
            if (ImGui.Button("End test##edEndTest"))
                EndEditorTest();
            ImGui.SameLine();
        }

        if (CourseMgr.Round is not { } round)
        {
            if (EditorTestRunning)
                ImGui.NewLine();
            return;
        }

        var hole = CourseMgr.Hole(round.HoleIndex);
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(Palette.Caption, $"Testing {hole?.Name ?? "?"}{HudText.Separator}{Ui.Plural(round.Strokes, "stroke")}" +
            (round.Penalties > 0 ? $" + {round.Penalties} penalty" : string.Empty) +
            (round.Finished ? HudText.Separator + Round.ScoreName(round.Total, round.Par) : string.Empty));
        if (round.Finished)
            return;

        using (ImRaii.Disabled(!CourseMgr.CanMulligan))
        {
            if (Ui.SmallButton("Mulligan##testMulligan"))
                CourseMgr.TakeMulligan();
        }

        var options = CourseMgr.ReturnOptions();
        for (var k = 0; k < options.Count; k++)
        {
            var o = options[k];
            ImGui.SameLine();
            if (Ui.SmallButton($"{o.Label} (+{o.Penalty})##testBack{k}"))
                CourseMgr.ReturnTo(o);
        }
    }

    private void DrawOpenPopup()
    {
        using var popup = ImRaii.Popup("##edOpenPopup");
        if (!popup.Success)
            return;

        using var selection = Ui.PushSelectionColors();
        var entries = courseList ??= CourseIo.ListFolder();
        if (entries.Count == 0)
            ImGui.TextDisabled("No courses in your courses folder yet.");
        foreach (var e in entries)
        {
            var label = e.Course != null ? $"{e.Course.Name}  ({Plugin.ZoneName(e.Course.Territory)}, {Ui.Plural(e.Course.Holes.Count, "hole")})" : $"{System.IO.Path.GetFileName(e.Path)}  (unreadable)";
            using (Ui.DisabledWhy(e.Course == null, Ui.HidePath(e.Error ?? "Can't open")))
            {
                if (ImGui.Selectable($"{label}##{e.Path}") && e.Course != null)
                {
                    var loaded = e.Course;
                    GuardUnsaved("Open another course", () => { CourseMgr.EditorOpen(loaded); EditorSuccess($"Opened {loaded.Name}."); });
                    courseList = null;
                }
            }
        }

        ImGui.Separator();
        if (ImGui.Selectable("Browse for a .json file..."))
        {
            fileDialog.OpenFileDialog("Open course", "Course files{.json}", (ok, paths) =>
            {
                if (!ok || paths.Count == 0)
                    return;
                try
                {
                    var loaded = CourseIo.Load(paths[0]);
                    GuardUnsaved("Open another course", () => { CourseMgr.EditorOpen(loaded); EditorSuccess($"Opened {loaded.Name}."); });
                }
                catch (Exception ex)
                {
                    EditorError($"Could not open: {ex.Message}");
                }
            }, 1, CourseIo.CoursesFolder);
        }
    }

    /// <summary>The editor document whose author was filled in from your character (once, so clearing it sticks).</summary>
    private int authorFilledFor = -1;

    private void DrawCourseDetails(CourseData course)
    {
        var changed = false;
        var name = course.Name;
        FieldLabel("Name");
        ImGui.SetNextItemWidth(Ui.Px(220f));
        if (ImGui.InputText("##courseName", ref name, 60))
        {
            course.Name = name;
            changed = true;
        }

        var author = course.Author;
        FieldLabel("Author");
        ImGui.SetNextItemWidth(Ui.Px(220f));
        if (ImGui.InputText("##courseAuthor", ref author, 40))
        {
            course.Author = author;
            changed = true;
        }

        var description = course.Description;
        FieldLabel("Description");
        if (ImGui.InputTextMultiline("##courseDesc", ref description, 400, new Vector2(-1, Ui.Px(44f))))
        {
            course.Description = description;
            changed = true;
        }

        FieldLabel("Undo");
        if (ImGui.Checkbox("Players may undo 1 or 2 shots##stepBack", ref course.AllowStepBack))
            changed = true;

        ImGui.TextColored(Ui.Dim, $"Zone: {Plugin.ZoneName(course.Territory)}, {Ui.Plural(course.Holes.Count, "hole")}, par {course.Par}");
        if (changed)
            CourseMgr.MarkEdited();
    }

    /// <summary>The hole being dragged in the list (-1: none). The list doesn't change until it is let go.</summary>
    private int dragHole = -1;

    /// <summary>
    /// The hole list pane: one row per hole (number, name, par, length), dragged to reorder, and a footer pinned at
    /// the bottom with + (add a hole) and the bin (delete the selected one).
    /// </summary>
    private void DrawHoleList(CourseData course)
    {
        Ui.Section("Holes");
        var footerH = ImGui.GetFrameHeight() + ImGui.GetStyle().ItemSpacing.Y;
        using (var rows = ImRaii.Child("##holeRows", new Vector2(0f, MathF.Max(ImGui.GetFrameHeight(), ImGui.GetContentRegionAvail().Y - footerH))))
        {
            if (rows.Success)
                DrawHoleRows(course);
        }

        DrawHoleListFooter(course);
    }

    private void DrawHoleRows(CourseData course)
    {
        if (course.Holes.Count == 0)
            ImGui.TextColored(Palette.Caption, "No holes yet.");

        var rowH = MathF.Max(Ui.Px(Ui.MinTargetPx), ImGui.GetFrameHeight());
        var listTop = ImGui.GetCursorScreenPos().Y;
        var stride = rowH + ImGui.GetStyle().ItemSpacing.Y;
        var canReorder = CourseMgr.CanEditHere && CourseMgr.Round == null && course.Holes.Count > 1;
        if (!canReorder || dragHole >= course.Holes.Count)
            dragHole = -1;
        using (Ui.PushSelectionColors())
        {
            for (var i = 0; i < course.Holes.Count; i++)
            {
                var h = course.Holes[i];
                var length = h.Tee is { } t && h.Cup is { } c ? Ui.Yalms(Vector3.Distance(t, c), 0) : h.Tee == null ? "no tee" : "no cup";
                var p = ImGui.GetCursorScreenPos();
                if (ImGui.Selectable($"##hole{i}", i == CourseMgr.SelectedHole, ImGuiSelectableFlags.None, new Vector2(0f, rowH)))
                    CourseMgr.SelectedHole = i;

                // Drag to reorder: a held row that the mouse moves away from becomes the dragged one; it moves once,
                // when let go, to where the gold line shows.
                if (canReorder && dragHole < 0 && ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left, rowH * 0.3f))
                    dragHole = i;
                if (i == dragHole)
                    ImGui.GetWindowDrawList().AddRectFilled(p, p + new Vector2(ImGui.GetContentRegionAvail().X, rowH), ImGui.GetColorU32(Palette.WithAlpha(Ui.Accent, 0.18f)), Ui.Px(4f));

                // A faint grip at the row's left edge says rows can be dragged.
                if (canReorder)
                {
                    var grip = ImGui.GetColorU32(Palette.WithAlpha(Palette.Caption, ImGui.IsItemHovered() || ImGui.IsItemActive() ? 0.9f : 0.35f));
                    for (var gy = 0; gy < 3; gy++)
                    {
                        for (var gx = 0; gx < 2; gx++)
                            ImGui.GetWindowDrawList().AddCircleFilled(new Vector2(p.X + Ui.Px(2f + (gx * 3f)), p.Y + (rowH / 2f) + Ui.Px((gy - 1) * 3f)), Ui.Px(0.9f), grip, 4);
                    }
                }

                // The row's text, drawn over the selectable: "1  Hole name" then "par 3 · 64 y" in the caption colour.
                var dl = ImGui.GetWindowDrawList();
                var textY = p.Y + ((rowH - ImGui.GetTextLineHeight()) / 2f);
                dl.AddText(new Vector2(p.X + Ui.Px(10f), textY), ImGui.GetColorU32(Ui.Accent), $"{i + 1}");
                dl.AddText(new Vector2(p.X + Ui.Px(27f), textY), ImGui.GetColorU32(Palette.BookText), h.Name);
                var meta = $"par {h.Par}, {length}";
                var metaW = ImGui.CalcTextSize(meta).X;
                var right = p.X + ImGui.GetContentRegionAvail().X;
                var missing = h.Tee == null || h.Cup == null;
                var metaCol = i == CourseMgr.SelectedHole ? Palette.BookText : missing ? Ui.Bad : Palette.Caption; // the gold tint: plain text
                dl.AddText(new Vector2(right - metaW - Ui.Px(4f), textY), ImGui.GetColorU32(metaCol), meta);
            }
        }

        if (dragHole >= 0)
        {
            // Where it would go: the gap nearest the mouse, shown as a gold line between rows.
            var n = course.Holes.Count;
            var gap = Math.Clamp((int)MathF.Round((ImGui.GetMousePos().Y - listTop) / stride), 0, n);
            var to = gap > dragHole ? gap - 1 : gap;
            if (to != dragHole)
            {
                var y = listTop + (gap * stride) - (ImGui.GetStyle().ItemSpacing.Y / 2f);
                var x0 = ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMin().X;
                var x1 = x0 + ImGui.GetContentRegionAvail().X;
                ImGui.GetWindowDrawList().AddLine(new Vector2(x0, y), new Vector2(x1, y), ImGui.GetColorU32(Ui.Accent), Ui.Px(2f));
            }

            if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                CourseMgr.MoveHoleTo(dragHole, to);
                dragHole = -1;
            }
        }

    }

    /// <summary>The hole list's footer: + adds a hole, the bin deletes the selected one (with an Undo note, no "are you sure").</summary>
    private void DrawHoleListFooter(CourseData course)
    {
        var half = (ImGui.GetContentRegionAvail().X - ImGui.GetStyle().ItemSpacing.X) / 2f;
        using var zone = Ui.DisabledWhy(!CourseMgr.CanEditHere, $"Only in {Plugin.ZoneName(course.Territory)}");
        if (Icons.Button("addHole", Icon.Plus, width: half))
            CourseMgr.AddHole();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Add hole");

        ImGui.SameLine();
        var selected = ReferenceEquals(course, CourseMgr.EditorCourse) ? CourseMgr.Selected : null;
        using (ImRaii.Disabled(selected == null))
        {
            if (Icons.Button("deleteHole", Icon.Trash, width: half) && selected != null)
            {
                var name = selected.Name;
                CourseMgr.RemoveHole(CourseMgr.SelectedHole);
                CourseMgr.CommitHistory();
                NoteDeleted(name);
            }
        }

        if (selected != null && ImGui.IsItemHovered())
            ImGui.SetTooltip($"Delete {selected.Name}");
    }

    private void DrawHoleEditor(HoleData hole)
    {
        var changed = false;

        var name = hole.Name;
        FieldLabel("Name");
        ImGui.SetNextItemWidth(Ui.Px(200f));
        if (ImGui.InputText("##holeName", ref name, 40))
        {
            hole.Name = name;
            changed = true;
        }

        var par = hole.Par;
        FieldLabel("Par");
        ImGui.SetNextItemWidth(Ui.Px(90f));
        if (ImGui.InputInt("##holePar", ref par, 1))
        {
            hole.Par = Math.Clamp(par, 1, 20);
            changed = true;
        }


        ImGui.Spacing();

        // In playing order: tee, checkpoints, cup. A missing tee or cup gets a small red "!".
        FieldLabel("Tee");
        PlacementButtons("tee", PickTarget.Tee,
            atFeet: () => { if (plugin.GroundUnderPlayer() is { } g) CourseMgr.SetTee(hole, g.Point); });
        ImGui.SameLine();
        if (hole.Tee is { } tee)
            ImGui.TextDisabled(Plugin.Fmt(tee));
        else
            ImGui.TextColored(Ui.Bad, "! not set");
        DrawPickHint(PickTarget.Tee, "tee");

        // The way the tee box faces: the camera button, then the number, as for a rectangle checkpoint.
        if (hole.Tee != null)
        {
            FieldLabel("Tee direction");
            using var teeId = ImRaii.PushId("teeYaw");
            changed |= DrawFaceCameraButton(ref hole.TeeYaw);
            ImGui.SameLine(0, 2f * ImGuiHelpers.GlobalScale);
            changed |= DrawFacing(ref hole.TeeYaw);
        }

        // Checkpoints
        FieldLabel("Checkpoints");
        PlacementButtons("checkpoint", PickTarget.Checkpoint,
            atFeet: () => { if (plugin.GroundUnderPlayer() is { } g) CourseMgr.AddCheckpoint(hole, g.Point); });
        ImGui.SameLine();
        ImGui.TextDisabled(hole.Checkpoints.Count == 0 ? "none yet" : Ui.Plural(hole.Checkpoints.Count, "checkpoint"));
        Ui.Help("Restart point once passed");
        DrawPickHint(PickTarget.Checkpoint, "checkpoint");

        if (hole.Checkpoints.Count > 0)
            changed |= DrawCheckpointTable(hole);

        // Cup
        FieldLabel("Cup");
        PlacementButtons("cup", PickTarget.Cup,
            atFeet: () => { if (plugin.GroundUnderPlayer() is { } g) CourseMgr.SetCup(hole, g.Point, g.Normal); });
        ImGui.SameLine();
        if (hole.Cup is { } cup)
            ImGui.TextDisabled(Plugin.Fmt(cup));
        else
            ImGui.TextColored(Ui.Bad, "! not placed");
        DrawPickHint(PickTarget.Cup, "cup");

        var radius = hole.CupRadius;
        FieldLabel("Cup radius");
        ImGui.SetNextItemWidth(Ui.Px(160f));
        if (ImGui.SliderFloat("##cupRadius", ref radius, 0.06f, 1.0f, "%.2f y"))
        {
            hole.CupRadius = radius;
            changed = true;
        }

        // Wind
        ImGui.Spacing();
        changed |= DrawWindEditor(hole);

        if (changed)
            CourseMgr.MarkEdited();
    }

    private static readonly CheckpointShape[] CheckpointShapes = { CheckpointShape.Circle, CheckpointShape.Rectangle };

    /// <summary>
    /// The hole's checkpoints, one row each: name (position under it), shape, size (a rectangle's facing under it),
    /// "Ball here" to try it, delete. Returns true when something changed.
    /// </summary>
    private bool DrawCheckpointTable(HoleData hole)
    {
        using var table = ImRaii.Table("##cps", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit);
        if (!table.Success)
            return false;

        ImGui.TableSetupColumn("Name");
        ImGui.TableSetupColumn("Shape");
        ImGui.TableSetupColumn("Size (y)");
        ImGui.TableSetupColumn(string.Empty, ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableHeadersRow();

        var changed = false;
        int? remove = null;
        for (var i = 0; i < hole.Checkpoints.Count; i++)
        {
            var cp = hole.Checkpoints[i];
            using var id = ImRaii.PushId(i);
            ImGui.TableNextRow();

            // Name, and where it is.
            ImGui.TableNextColumn();
            var cpName = cp.Name;
            ImGui.SetNextItemWidth(Ui.Px(110f));
            if (ImGui.InputText("##name", ref cpName, 30))
            {
                cp.Name = cpName;
                changed = true;
            }

            ImGui.TextDisabled(Ui.Inv($"{cp.Position.X:F1}  {cp.Position.Y:F1}  {cp.Position.Z:F1}"));

            // Shape.
            ImGui.TableNextColumn();
            ImGui.SetNextItemWidth(Ui.Px(95f));
            using (var combo = ImRaii.Combo("##shape", cp.Shape.ToString()))
            {
                if (combo.Success)
                {
                    using var selection = Ui.PushSelectionColors();
                    foreach (var shape in CheckpointShapes)
                    {
                        if (ImGui.Selectable(shape.ToString(), shape == cp.Shape) && shape != cp.Shape)
                        {
                            cp.Shape = shape;
                            changed = true;
                        }
                    }
                }
            }

            // A rectangle's "face the camera" button: under the shape, right next to the facing number.
            if (cp.Shape != CheckpointShape.Circle)
            {
                Ui.AlignRight(ImGui.GetFrameHeight());
                changed |= DrawFaceCameraButton(ref cp.Yaw);
            }

            // Size: radius, or width × length with the direction the length runs along under it.
            ImGui.TableNextColumn();
            if (cp.Shape == CheckpointShape.Circle)
            {
                var r = cp.Radius;
                ImGui.SetNextItemWidth(Ui.Px(70f));
                if (ImGui.DragFloat("##r", ref r, 0.25f, 1f, 200f, "r %.0f"))
                {
                    cp.Radius = Math.Clamp(r, 1f, 200f);
                    changed = true;
                }
            }
            else
            {
                changed |= DrawCheckpointRectangle(cp);
            }

            // Try it / delete.
            ImGui.TableNextColumn();
            if (Ui.SmallButton("Ball here"))
            {
                // A new lie: the shot window opens for it as usual (and can be closed with its X).
                plugin.PlaceBall(cp.Position, snapToGround: true);
                testBallPlaced = true;
            }

            ImGui.SameLine();
            const string deleteLabel = "Delete##cpDelete";
            Ui.AlignRight(Ui.DangerButtonWidth(deleteLabel));
            if (Ui.DangerButton(deleteLabel, small: true))
                remove = i;
        }

        if (remove is { } rm)
        {
            NoteDeleted(hole.Checkpoints[rm].Name);
            hole.Checkpoints.RemoveAt(rm);
            if (CourseMgr.Round is { } round && round.Territory == Plugin.ClientState.TerritoryType && ReferenceEquals(CourseMgr.Hole(round.HoleIndex), hole))
                round.OnCheckpointRemoved(rm);
            changed = true;
        }

        return changed;
    }

    /// <summary>Turns something (the tee box, a rectangle checkpoint) to face the way the camera looks.</summary>
    private static bool DrawFaceCameraButton(ref float yaw)
    {
        var changed = false;
        if (Icons.Button("faceCam", Icon.Camera) && Geometry.WorldCollision.TryGetCameraForward(out var fwd))
        {
            yaw = Ui.Wrap360(MathF.Round(Ball.BearingOf(fwd)));
            changed = true;
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Face camera");
        return changed;
    }

    /// <summary>
    /// A compass bearing to drag (or double click to type), with its name ("NE") after it. The drag has no bounds (min == max: no
    /// clamping), and any value is wrapped into 0..360, so it goes round both ways.
    /// </summary>
    private static bool DrawFacing(ref float bearing)
    {
        var changed = false;
        var yaw = bearing;
        ImGui.SetNextItemWidth(Ui.Px(58f));
        if (ImGui.DragFloat("##yaw", ref yaw, 1f, 0f, 0f, "%.0f°"))
        {
            bearing = Ui.Wrap360(yaw);
            changed = true;
        }

        ImGui.SameLine(0, 2f * ImGuiHelpers.GlobalScale);
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(Ui.Dim, Ui.Compass(bearing));
        return changed;
    }

    /// <summary>A rectangle checkpoint's size: width and length, then its facing (compass bearing).</summary>
    private bool DrawCheckpointRectangle(CheckpointData cp)
    {
        var changed = false;
        var w = cp.Width;
        ImGui.SetNextItemWidth(Ui.Px(58f));
        if (ImGui.DragFloat("##w", ref w, 0.25f, 1f, 400f, "W %.0f"))
        {
            cp.Width = Math.Clamp(w, 1f, 400f);
            changed = true;
        }

        ImGui.SameLine(0, 2f * ImGuiHelpers.GlobalScale);
        var l = cp.Length;
        ImGui.SetNextItemWidth(Ui.Px(58f));
        if (ImGui.DragFloat("##l", ref l, 0.25f, 1f, 400f, "L %.0f"))
        {
            cp.Length = Math.Clamp(l, 1f, 400f);
            changed = true;
        }

        // Facing: the compass bearing the length runs along (same convention as the aim and the wind).
        changed |= DrawFacing(ref cp.Yaw);
        return changed;
    }

    /// <summary>
    /// Wind for a hole: fixed (a compass dial for the direction, the speed beside it) or random (a dial with the arc
    /// of directions it may blow towards, and the speed range); a new random wind every shot.
    /// </summary>
    private bool DrawWindEditor(HoleData hole)
    {
        var changed = false;
        FieldLabel("Wind");
        if (ImGui.RadioButton("Fixed", !hole.WindRandom))
        {
            hole.WindRandom = false;
            changed = true;
        }

        ImGui.SameLine();
        if (ImGui.RadioButton("Random", hole.WindRandom))
        {
            hole.WindRandom = true;
            changed = true;
        }

        if (ReferenceEquals(hole, CourseMgr.LiveHole))
        {
            var now = CourseMgr.Wind;
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(Palette.Caption, now.Kmh > 0.05f ? Ui.Inv($"now {now.Kmh:F0} km/h towards {Ui.Compass(now.Bearing)}") : "now calm");
        }

        // The dial in the field column, the numbers beside it.
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + EditorLabelWidth);
        var calm = hole.WindRandom ? hole.WindMaxKmh <= 0f : hole.WindKmh <= 0f;
        if (hole.WindRandom && !hole.WindAnyDirection)
            changed |= CompassDial("##windArc", ref hole.WindArcFrom, ref hole.WindArcTo, calm);
        else if (hole.WindRandom)
            changed |= CompassDialAny("##windAny", calm);
        else
            changed |= CompassDial("##windDir", ref hole.WindBearing, calm);

        ImGui.SameLine();
        using (ImRaii.Group())
        {
            if (!hole.WindRandom)
            {
                var kmh = hole.WindKmh;
                ImGui.SetNextItemWidth(Ui.Px(150f));
                if (ImGui.SliderFloat("km/h##wkmh", ref kmh, 0f, 60f, "%.0f"))
                {
                    hole.WindKmh = kmh;
                    changed = true;
                }

                ImGui.AlignTextToFramePadding();
                ImGui.TextColored(calm ? Palette.TextDisabled : Palette.BookText, calm ? "calm: no direction" : Ui.Inv($"towards {hole.WindBearing:F0}° {Ui.Compass(hole.WindBearing)}"));
                using (ImRaii.Disabled(calm))
                    changed |= CameraDirectionButton("##wcam", ref hole.WindBearing);
            }
            else
            {
                var lo = hole.WindMinKmh;
                var hi = hole.WindMaxKmh;
                ImGui.SetNextItemWidth(Ui.Px(150f));
                if (ImGui.DragFloatRange2("km/h##wrange", ref lo, ref hi, 0.5f, 0f, 80f, "min %.0f", "max %.0f"))
                {
                    hole.WindMinKmh = lo;
                    hole.WindMaxKmh = MathF.Max(lo, hi);
                    changed = true;
                }

                using (ImRaii.Disabled(calm))
                {
                    changed |= ImGui.Checkbox("Any direction##wany", ref hole.WindAnyDirection);
                    if (!hole.WindAnyDirection)
                    {
                        ImGui.TextColored(Palette.Caption, Ui.Inv($"towards {Ui.Compass(hole.WindArcFrom)} to {Ui.Compass(hole.WindArcTo)}, clockwise"));
                    }
                }
            }
        }

        return changed;
    }

    /// <summary>Radius of the wind dial (unscaled).</summary>
    private const float DialRadius = 32f;

    /// <summary>
    /// A compass dial: north up, east right, as on the game's map. The gold arrow points where the wind blows towards;
    /// click or drag anywhere on the dial to turn it (whole degrees).
    /// </summary>
    private bool CompassDial(string id, ref float bearing, bool disabled)
    {
        var (centre, r) = DialFace(id, disabled, out var active);
        var changed = false;
        if (active && !disabled)
        {
            var b = MathF.Round(DialBearing(centre));
            if (MathF.Abs(b - bearing) > 0.5f)
            {
                bearing = b;
                changed = true;
            }
        }

        var dl = ImGui.GetWindowDrawList();
        if (disabled)
            return changed; // calm: no direction to show
        var col = ImGui.GetColorU32(Palette.Gold);
        var dir = DialDir(bearing);
        var tip = centre + (dir * r * 0.8f);
        var tail = centre - (dir * r * 0.4f);
        var side = new Vector2(-dir.Y, dir.X);
        dl.AddLine(tail, tip - (dir * Ui.Px(6f)), col, Ui.Px(2.5f));
        dl.AddTriangleFilled(tip, tip - (dir * Ui.Px(10f)) + (side * Ui.Px(5f)), tip - (dir * Ui.Px(10f)) - (side * Ui.Px(5f)), col);
        dl.AddCircleFilled(centre, Ui.Px(3f), col);
        return changed;
    }

    /// <summary>The random wind's dial: the arc it may blow towards, clockwise from one gold handle to the other.</summary>
    private bool CompassDial(string id, ref float from, ref float to, bool disabled)
    {
        var (centre, r) = DialFace(id, disabled, out var active);
        var changed = false;
        if (ImGui.IsItemActivated())
        {
            // Grab the handle nearer the mouse for the whole drag.
            var m = DialBearing(centre);
            dialDragTo = MathF.Abs(AngleDiff(m, to)) < MathF.Abs(AngleDiff(m, from));
        }

        if (active && !disabled)
        {
            var b = MathF.Round(DialBearing(centre));
            ref var handle = ref dialDragTo ? ref to : ref from;
            if (MathF.Abs(b - handle) > 0.5f)
            {
                handle = b;
                changed = true;
            }
        }

        var dl = ImGui.GetWindowDrawList();
        var col = ImGui.GetColorU32(disabled ? Palette.TextDisabled : Palette.Gold);
        var span = Ui.Wrap360(to - from);
        var steps = Math.Max(2, (int)(span / 6f));
        for (var k = 0; k < steps; k++)
        {
            var a0 = from + (span * k / steps);
            var a1 = from + (span * (k + 1) / steps);
            dl.AddLine(centre + (DialDir(a0) * r * 0.68f), centre + (DialDir(a1) * r * 0.68f), col, Ui.Px(5f));
        }

        dl.AddCircleFilled(centre + (DialDir(from) * r * 0.68f), Ui.Px(5f), col);
        dl.AddCircleFilled(centre + (DialDir(to) * r * 0.68f), Ui.Px(5f), col);
        return changed;
    }

    /// <summary>The random wind's dial with any direction allowed: a full gold ring, nothing to drag.</summary>
    private bool CompassDialAny(string id, bool disabled)
    {
        var (centre, r) = DialFace(id, disabled, out _);
        ImGui.GetWindowDrawList().AddCircle(centre, r * 0.68f, ImGui.GetColorU32(disabled ? Palette.TextDisabled : Palette.Gold), 40, Ui.Px(3f));
        return false;
    }

    /// <summary>The random dial is dragging its "to" handle (else its "from" handle).</summary>
    private bool dialDragTo;

    /// <summary>
    /// The dial's face: a dark disc with ticks every 45° and the four compass letters just outside it (so the arrow and
    /// the arc inside never run over them). Returns the disc's centre and radius.
    /// </summary>
    private static (Vector2 Centre, float Radius) DialFace(string id, bool disabled, out bool active)
    {
        var r = Ui.Px(DialRadius);
        var letterRoom = ImGui.GetTextLineHeight() + Ui.Px(2f);
        var size = new Vector2((r + letterRoom) * 2f, (r + letterRoom) * 2f);
        var pos = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton(id, size);
        active = ImGui.IsItemActive();
        var centre = pos + (size / 2f);
        var dl = ImGui.GetWindowDrawList();
        dl.AddCircleFilled(centre, r, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.28f)), 40);
        dl.AddCircle(centre, r - 0.5f, ImGui.GetColorU32(Palette.Stitch), 40, 1f);
        var tick = ImGui.GetColorU32(Palette.Caption);
        for (var k = 0; k < 8; k++)
        {
            var d = DialDir(k * 45f);
            var len = k % 2 == 0 ? 0.0f : 0.1f;
            if (len > 0f)
                dl.AddLine(centre + (d * r * 0.86f), centre + (d * r * (0.86f + len)), tick, 1f);
        }

        var letters = new[] { "N", "E", "S", "W" };
        for (var k = 0; k < 4; k++)
        {
            var t = letters[k];
            var ts = ImGui.CalcTextSize(t);
            var at = centre + (DialDir(k * 90f) * (r + Ui.Px(2f) + (k % 2 == 0 ? ts.Y : ts.X) * 0.5f)) - (ts / 2f);
            dl.AddText(at, ImGui.GetColorU32(k == 0 && !disabled ? Ui.Accent : Palette.Caption), t);
        }

        return (centre, r);
    }

    /// <summary>Signed smallest difference between two bearings, -180..180.</summary>
    private static float AngleDiff(float a, float b) => ((a - b + 540f) % 360f) - 180f;

    /// <summary>Screen direction for a compass bearing: 0° up (north), 90° right (east).</summary>
    private static Vector2 DialDir(float bearing)
    {
        var a = bearing * MathF.PI / 180f;
        return new Vector2(MathF.Sin(a), -MathF.Cos(a));
    }

    /// <summary>The bearing from the dial's centre to the mouse.</summary>
    private static float DialBearing(Vector2 centre)
    {
        var d = ImGui.GetMousePos() - centre;
        return Ui.Wrap360(MathF.Atan2(d.X, -d.Y) * 180f / MathF.PI);
    }

    /// <summary>"Use camera direction": turns <paramref name="bearing"/> to where the camera looks.</summary>
    private static bool CameraDirectionButton(string id, ref float bearing)
    {
        if (Ui.SmallButton($"Use camera direction{id}") && Geometry.WorldCollision.TryGetCameraForward(out var fwd))
        {
            bearing = MathF.Round(Ball.BearingOf(fwd));
            return true;
        }

        return false;
    }

    /// <summary>True while mouse pick mode is waiting to place <paramref name="target"/>.</summary>
    private bool IsPicking(PickTarget target) => plugin.PickMode && plugin.PickTarget == target;

    /// <summary>
    /// One compact group of drawn icons for placing a course object: at my feet (footsteps) or with the mouse
    /// (crosshair; gold while picking). Each has a short tooltip, shown also when disabled.
    /// </summary>
    private void PlacementButtons(string what, PickTarget target, Action atFeet)
    {
        using var id = ImRaii.PushId(what);
        var gap = 2f * ImGuiHelpers.GlobalScale;

        // Every tooltip also shows while the buttons are disabled (the whole hole editor is, outside the course's zone).
        if (Icons.Button("feet", Icon.Footsteps))
            atFeet();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("At my feet");

        ImGui.SameLine(0, gap);
        var picking = IsPicking(target);
        if (Icons.Button("mouse", Icon.Crosshair, picking))
        {
            if (picking)
                plugin.PickMode = false;
            else
                plugin.StartPick(target);
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(picking ? "Cancel" : "Pick with mouse");
    }

    /// <summary>While picking <paramref name="target"/> with the mouse: a gold line under its row saying what to do, with a cancel.</summary>
    private void DrawPickHint(PickTarget target, string noun)
    {
        if (!IsPicking(target))
            return;

        // Cancel first (always in reach), then the instruction wrapping in the rest of the pane.
        using var indent = ImRaii.PushIndent(EditorLabelWidth, false);
        if (Ui.SmallButton($"Cancel##pickCancel{noun}"))
            plugin.PickMode = false;
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        using (ImRaii.PushColor(ImGuiCol.Text, Ui.Accent))
            ImGui.TextWrapped(target == PickTarget.Checkpoint
                ? "Click the ground to add a checkpoint (hold Shift to keep adding). Right click cancels."
                : $"Click the ground to place the {noun}. Right click cancels.");
    }
}

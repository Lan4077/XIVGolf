using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using XIVGolf.Course;
using XIVGolf.Physics;

namespace XIVGolf.Windows;

/// <summary>Play page (choose a course) and the game page (progress, scorecard, results).</summary>
public sealed partial class MainWindow
{
    /// <summary>Courses in the courses folder (reloaded whenever the course list opens).</summary>
    private List<CourseIo.Entry>? courseList;

    /// <summary><see cref="courseList"/> with the courses of the current zone first (same order otherwise).</summary>
    private List<CourseIo.Entry>? sortedCourses;
    private List<CourseIo.Entry>? sortedFrom;
    private uint sortedForZone;

    /// <summary>Map ids of zones (TerritoryType.Map), looked up once each; 0 = none.</summary>
    private static readonly Dictionary<uint, uint> MapIds = new();

    private string? playMessage;
    private bool confirmQuit;
    private bool confirmRestart;

    // ------------------------------------------------------------------ choose a course

    /// <summary>Rows shown before a course list scrolls.</summary>
    private const int MaxVisibleRows = 8;

    /// <summary>The "Other zones" group starts collapsed past this many courses.</summary>
    /// <summary>"Other zones" folds itself up the next time it's drawn (set when the window opens).</summary>
    private bool foldOtherZones = true;

    private static readonly Vector4 RowBg = new(1f, 1f, 1f, 0.04f);
    private static readonly Vector4 RowBgHover = new(1f, 1f, 1f, 0.07f);

    // The course list split by zone (rebuilt with the sorted list).
    private readonly List<CourseData> coursesHere = new();
    private readonly List<CourseData> coursesElsewhere = new();
    private readonly List<CourseIo.Entry> coursesBroken = new();
    private List<CourseIo.Entry>? splitFrom;

    /// <summary>
    /// Choose a course: card rows in the results card's language (name, "Zone · 3 holes · par 10", the best score as a
    /// pill, Play). This zone's courses first; the others folded under "Other zones" with Show on map as their action.
    /// No courses at all: a first-run card with the two ways to get one.
    /// </summary>
    private void DrawPlayPage()
    {
        if (plugin.Course.Game != null)
        {
            page = Page.Game;
            return;
        }

        if (playMessage != null)
        {
            ImGui.TextColored(Ui.Bad, playMessage);
            ImGui.Spacing();
        }

        var zone = Plugin.ClientState.TerritoryType;
        var entries = SortedCourses(courseList ??= CourseIo.ListFolder(), zone);
        SplitCourses(entries, zone);

        if (entries.Count == 0)
        {
            DrawFirstRun();
            return;
        }

        Ui.Section($"In {Plugin.ZoneName(zone)}");
        if (coursesHere.Count == 0)
        {
            ImGui.AlignTextToFramePadding(); // on the button's line
            ImGui.TextColored(Palette.Caption, "No courses here yet.");
            ImGui.SameLine();
            if (ImGui.Button("New##playMakeHere"))
                OpenEditorWithNewCourse();
        }
        else
        {
            DrawCourseRows(coursesHere, true, "##hereRows");
        }

        if (coursesElsewhere.Count > 0)
        {
            ImGui.Spacing();
            // Starts folded every time the window opens: the courses you can play here come first.
            if (foldOtherZones)
                ImGui.SetNextItemOpen(false);
            foldOtherZones = false;
            // A quiet fold (not the gold of selection): it groups, it isn't chosen.
            bool open;
            using (ImRaii.PushColor(ImGuiCol.Header, new Vector4(1f, 1f, 1f, 0.06f))
                       .Push(ImGuiCol.HeaderHovered, new Vector4(1f, 1f, 1f, 0.10f))
                       .Push(ImGuiCol.HeaderActive, new Vector4(1f, 1f, 1f, 0.14f)))
                open = ImGui.CollapsingHeader($"Other zones ({coursesElsewhere.Count})##otherZones");
            if (open)
                DrawCourseRows(coursesElsewhere, false, "##otherRows");
        }

        if (coursesBroken.Count > 0)
            DrawBrokenCourses();

        ImGui.Spacing();
        ImGui.Separator();
        if (ImGui.Button("Import##playOpen"))
            ImportCourseFile();
        ImGui.SameLine();
        if (Icons.Button("playFolder", Icon.Folder))
            Dalamud.Utility.Util.OpenLink(CourseIo.CoursesFolder);
    }

    /// <summary>
    /// Course files that won't open: each with its reason written out (not only on hover) and what to do about it.
    /// </summary>
    private void DrawBrokenCourses()
    {
        ImGui.Spacing();
        ImGui.TextColored(Ui.Bad, coursesBroken.Count == 1 ? "1 course file won't open" : $"{coursesBroken.Count} course files won't open");
        using (ImRaii.PushIndent(Ui.Px(12f)))
        {
            foreach (var e in coursesBroken)
            {
                ImGui.TextUnformatted(System.IO.Path.GetFileName(e.Path));
                using (ImRaii.PushColor(ImGuiCol.Text, Palette.Caption))
                {
                    ImGui.PushTextWrapPos(0f);
                    ImGui.TextUnformatted(Ui.HidePath(e.Error ?? "It isn't a course file this plugin can read."));
                    ImGui.PopTextWrapPos();
                }
            }

            ImGui.TextColored(Palette.Caption, "Fix it in a text editor, or move it out of the courses folder.");
        }
    }

    /// <summary>
    /// No courses at all: what a course is, and the two ways to get one (make one here in the editor, or open a course
    /// file someone shared). There's no built-in course.
    /// </summary>
    private void DrawFirstRun()
    {
        var scale = ImGuiHelpers.GlobalScale;
        ImGui.Spacing();

        // A small drawn flag on a mound beside the title: the empty list's own picture.
        var side = Ui.Px(34f);
        var at = ImGui.GetCursorScreenPos();
        Icons.Draw(ImGui.GetWindowDrawList(), Icon.Flag, at + new Vector2(side / 2f), side, ImGui.GetColorU32(Ui.Accent));
        ImGui.Dummy(new Vector2(side, side));
        ImGui.SameLine();
        ImGui.SetCursorPosY(ImGui.GetCursorPosY() + ((side - ImGui.GetTextLineHeight() * 1.3f) / 2f));
        using (plugin.Fonts.BodyLarge.Push())
            ImGui.TextColored(Ui.Accent, "No courses yet");
        using (ImRaii.PushColor(ImGuiCol.Text, Palette.Caption))
        {
            ImGui.PushTextWrapPos(0f);
            ImGui.TextUnformatted("Make one in the editor or import a course file.");
            ImGui.PopTextWrapPos();
        }

        ImGui.Spacing();
        var size = new Vector2(220f * scale, 36f * scale);
        if (Ui.SelectableButton("Make a course here##firstMake", true, size))
            OpenEditorWithNewCourse();
        ImGui.SameLine();
        if (ImGui.Button("Import##firstOpen", size))
            ImportCourseFile();
    }

    /// <summary>The editor with a new course in this zone (asking first if the editor holds unsaved changes).</summary>
    private void OpenEditorWithNewCourse()
    {
        page = Page.Editor;
        GuardUnsaved("Start a new course", () => CourseMgr.EditorNew());
    }

    /// <summary>Import: a course file from anywhere is copied into the courses folder, and shows up in the list.</summary>
    private void ImportCourseFile()
    {
        var downloads = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        fileDialog.OpenFileDialog("Import course", "Course files{.json}", (ok, paths) =>
        {
            if (!ok || paths.Count == 0)
                return;
            try
            {
                var (course, alreadyThere) = CourseIo.Import(paths[0]);
                courseList = null; // read the folder again
                playMessage = null;
                var where = course.Territory == Plugin.ClientState.TerritoryType ? string.Empty : $" ({Plugin.ZoneName(course.Territory)})";
                EditorSuccess(alreadyThere ? $"{course.Name}{where} is already in your list." : $"Imported {course.Name}{where}.");
            }
            catch (Exception ex)
            {
                playMessage = Ui.HidePath($"Could not import that file: {ex.Message}");
            }
        }, 1, System.IO.Directory.Exists(downloads) ? downloads : CourseIo.CoursesFolder);
    }

    /// <summary>Splits the sorted list into this zone's courses, the others and unreadable files (only when the list changed).</summary>
    private void SplitCourses(List<CourseIo.Entry> entries, uint zone)
    {
        if (ReferenceEquals(splitFrom, entries))
            return;
        splitFrom = entries;
        coursesHere.Clear();
        coursesElsewhere.Clear();
        coursesBroken.Clear();
        foreach (var e in entries)
        {
            if (e.Course is not { } c)
                coursesBroken.Add(e);
            else if (c.Territory == zone)
                coursesHere.Add(c);
            else
                coursesElsewhere.Add(c);
        }
    }

    /// <summary>The rows of one group, scrolling inside their own region past <see cref="MaxVisibleRows"/>.</summary>
    private void DrawCourseRows(List<CourseData> courses, bool here, string id)
    {
        var rowH = CourseRowHeight();
        var gap = ImGui.GetStyle().ItemSpacing.Y;
        if (courses.Count <= MaxVisibleRows)
        {
            foreach (var c in courses)
                DrawCourseRow(c, here);
            return;
        }

        using var child = ImRaii.Child(id, new Vector2(0f, (MaxVisibleRows * (rowH + gap)) - gap));
        if (!child.Success)
            return;
        foreach (var c in courses)
            DrawCourseRow(c, here);
    }

    private float CourseRowHeight()
    {
        float big, small;
        using (plugin.Fonts.BodyLarge.Push())
            big = ImGui.GetTextLineHeight();
        using (plugin.Fonts.Caption.Push())
            small = ImGui.GetTextLineHeight();
        return big + small + (12f * ImGuiHelpers.GlobalScale);
    }

    /// <summary>
    /// One course as a card row: the name (AXIS 18) over "Zone · 3 holes · par 10" (caption), the best score as a pill,
    /// and the row's action on the right: Play here, Show on map for another zone.
    /// </summary>
    private void DrawCourseRow(CourseData c, bool here)
    {
        using var id = ImRaii.PushId(c.SourcePath ?? c.Id);
        var scale = ImGuiHelpers.GlobalScale;
        var dl = ImGui.GetWindowDrawList();
        var p = ImGui.GetCursorScreenPos();
        var w = ImGui.GetContentRegionAvail().X;
        var h = CourseRowHeight();
        var pad = 8f * scale;
        var hovered = ImGui.IsMouseHoveringRect(p, p + new Vector2(w, h)) && ImGui.IsWindowHovered(ImGuiHoveredFlags.ChildWindows);
        dl.AddRectFilled(p, p + new Vector2(w, h), ImGui.GetColorU32(hovered ? RowBgHover : RowBg), 4f * scale);

        // Right side first (its width decides where the text must stop): action button, then the best pill left of it.
        var zoneName = Plugin.ZoneName(c.Territory);
        var actionW = here ? MathF.Max(Ui.ButtonWidth("Play##play"), 70f * scale) : ImGui.GetFrameHeight();
        var actionH = ImGui.GetFrameHeight();
        var actionPos = new Vector2(p.X + w - pad - actionW, p.Y + ((h - actionH) / 2f));

        var best = plugin.Course.FindRecord(c)?.BestTotal;
        var pillText = best is { } b ? GameSession.VsPar(b - c.Par) : string.Empty;
        Vector2 pillSize;
        using (plugin.Fonts.Body.Push())
            pillSize = ImGui.CalcTextSize(pillText) + new Vector2(18f * scale, 6f * scale);
        pillSize.X = MathF.Max(pillSize.X, 44f * scale);
        var pillMin = new Vector2(actionPos.X - (10f * scale) - pillSize.X, p.Y + ((h - pillSize.Y) / 2f));
        var textEnd = (best != null ? pillMin.X : actionPos.X) - (8f * scale); // no score: the text may use its room

        // Name and meta line.
        var textX = p.X + pad;
        var textY = p.Y + (6f * scale);
        using (plugin.Fonts.BodyLarge.Push())
        {
            ImGui.SetCursorScreenPos(new Vector2(textX, textY));
            ImGui.TextColored(Palette.TextWhite, Ui.Fit(c.Name, textEnd - textX));
            textY += ImGui.GetTextLineHeight();
        }

        var tooltip = CourseTooltip(c);
        if (tooltip != null && ImGui.IsItemHovered())
            ImGui.SetTooltip(tooltip);
        using (plugin.Fonts.Caption.Push())
        {
            ImGui.SetCursorScreenPos(new Vector2(textX, textY));
            // This zone's rows sit under "In <zone>": the zone isn't repeated on them.
            var holes = Ui.Plural(c.Holes.Count, "hole");
            ImGui.TextColored(Palette.Caption, Ui.Fit(here ? holes : zoneName + HudText.Separator + holes, textEnd - textX));
        }

        // Best: a white pill with dark ink (the results card's "to par" pill); nothing without a score.
        if (best is { } bestTotal)
        {
            dl.AddRectFilled(pillMin, pillMin + pillSize, ImGui.GetColorU32(Palette.TextWhite), pillSize.Y / 2f);
            using (plugin.Fonts.Body.Push())
            {
                var ts = ImGui.CalcTextSize(pillText);
                dl.AddText(pillMin + ((pillSize - ts) / 2f), ImGui.GetColorU32(Palette.InkOnGold), pillText);
            }

        }

        ImGui.SetCursorScreenPos(actionPos);
        if (here)
        {
            if (ImGui.Button("Play##play", new Vector2(actionW, 0f)))
                Start(c);
        }
        else
        {
            DrawShowOnMapButton(c, zoneName, actionW);
        }

        // Next row.
        ImGui.SetCursorScreenPos(p);
        ImGui.Dummy(new Vector2(w, h));
    }

    /// <summary>The course list with the courses of <paramref name="zone"/> first, re-sorted only when the list or the zone changes.</summary>
    private List<CourseIo.Entry> SortedCourses(List<CourseIo.Entry> list, uint zone)
    {
        if (sortedCourses != null && ReferenceEquals(sortedFrom, list) && sortedForZone == zone)
            return sortedCourses;

        var sorted = new List<CourseIo.Entry>(list.Count);
        foreach (var e in list)
        {
            if (e.Course?.Territory == zone)
                sorted.Add(e);
        }

        foreach (var e in list)
        {
            if (e.Course?.Territory != zone)
                sorted.Add(e);
        }

        sortedCourses = sorted;
        sortedFrom = list;
        sortedForZone = zone;
        return sorted;
    }

    /// <summary>
    /// Hover text for a course row: only what the row doesn't show (the author, the description). The name, holes and
    /// par are on the row already. Null when there's nothing more to say.
    /// </summary>
    private static string? CourseTooltip(CourseData c)
    {
        var author = string.IsNullOrWhiteSpace(c.Author) ? null : $"by {c.Author.Trim()}";
        var description = string.IsNullOrWhiteSpace(c.Description) ? null : c.Description.Trim();
        if (author != null && description != null)
            return $"{author}\n\n{description}";
        return author ?? description;
    }

    /// <summary>"Show on map" for a course in another zone: opens the game map with a flag on hole 1's tee (or its cup).</summary>
    private void DrawShowOnMapButton(CourseData c, string zoneName, float width = 0f)
    {
        var first = c.Holes.Count > 0 ? c.Holes[0] : null;
        var target = first?.Tee ?? first?.Cup;
        var map = MapId(c.Territory);
        if (target is not { } pos || map == 0)
        {
            using (ImRaii.Disabled())
                Icons.Button("map", Icon.MapPin);
            return;
        }

        if (Icons.Button("map", Icon.MapPin))
        {
            try
            {
                if (!Plugin.GameGui.OpenMapWithMapLink(c.Territory, map, pos))
                    playMessage = $"Could not open the map of {zoneName}.";
                else if (playMessage?.StartsWith("Could not open the map", StringComparison.Ordinal) == true)
                    playMessage = null; // an earlier map failure is old news
            }
            catch (Exception ex)
            {
                playMessage = $"Could not open the map: {ex.Message}";
            }
        }
    }

    /// <summary>The main map of a zone (TerritoryType.Map), 0 if unknown.</summary>
    private static uint MapId(uint territory)
    {
        lock (MapIds)
        {
            if (MapIds.TryGetValue(territory, out var id))
                return id;

            id = 0;
            try
            {
                id = Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(territory)?.Map.RowId ?? 0;
            }
            catch (Exception ex)
            {
                Plugin.Log.Debug($"Map id for {territory}: {ex.Message}");
            }

            MapIds[territory] = id;
            return id;
        }
    }

    private void Start(CourseData course)
    {
        var error = plugin.Course.StartGame(course);
        playMessage = error;
        if (error == null)
        {
            confirmQuit = false;
            page = Page.Game;
        }
    }

    // ------------------------------------------------------------------ game in progress / results

    /// <summary>The compact game strip shows the scorecard under its line (toggled by its Scorecard button).</summary>
    private bool showScorecard;

    /// <summary>How long a just-written hole score is shown (the strip opens its scorecard) and glows, ms.</summary>
    private const long HoleOutShowMs = 3000;

    // The hole just finished (its score glows on the scorecard), noticed as the game's finished-hole count grows.
    private GameSession? holeOutGame;
    private int holeOutDone;
    private int holeOutIndex = -1;
    private long holeOutAt;

    /// <summary>Notices a hole being finished; returns how strongly its score glows now (0 when none).</summary>
    private float HoleOutGlow(GameSession game)
    {
        var now = Environment.TickCount64;
        if (!ReferenceEquals(game, holeOutGame))
        {
            holeOutGame = game;
            holeOutDone = game.HolesDone;
            holeOutIndex = -1;
        }
        else if (game.HolesDone > holeOutDone)
        {
            holeOutDone = game.HolesDone;
            holeOutIndex = -1;
            for (var i = game.Scores.Count - 1; i >= 0; i--)
            {
                if (game.Scores[i].Done && i == game.HoleIndex)
                    holeOutIndex = i;
            }

            if (holeOutIndex < 0)
            {
                for (var i = game.Scores.Count - 1; i >= 0 && holeOutIndex < 0; i--)
                {
                    if (game.Scores[i].Done)
                        holeOutIndex = i;
                }
            }

            holeOutAt = now;
        }

        var age = now - holeOutAt;
        return holeOutIndex < 0 || age > HoleOutShowMs ? 0f : 1f - (age / (float)HoleOutShowMs);
    }

    private void DrawGamePage()
    {
        var mgr = plugin.Course;
        if (mgr.Game is not { } game)
        {
            page = Page.Play;
            return;
        }

        // While the shot window is open the page is a one-line strip (course name, Scorecard, the ... menu); the
        // shot window's header and the server info bar already show the hole, par and score.
        // A hole just finished: the strip shows its scorecard for a moment with the new score glowing.
        if (compactGame)
        {
            if (showScorecard || HoleOutGlow(game) > 0f)
                DrawScorecard(game);
            return;
        }

        // A complete round never shows here: the results card stands in for this window (see DrawConditions).
        if (game.State != GameState.Finished)
            DrawProgress(game);

        ImGui.Separator();
        DrawScorecard(game);

        if (game.Previous.Count > 0)
        {
            ImGui.Spacing();
            ImGui.TextColored(Ui.Accent, "Earlier attempts");
            for (var k = game.Previous.Count - 1; k >= 0; k--)
                ImGui.TextColored(Ui.Dim, AttemptLine(game.Previous[k]));
        }
    }

    /// <summary>"#2  31 strokes  (+3 over 9 holes)" for an earlier attempt (shared with the results card).</summary>
    internal static string AttemptLine(AttemptResult a)
    {
        var holes = 0;
        foreach (var t in a.HoleTotals)
        {
            if (t > 0)
                holes++;
        }

        var state = a.Complete ? string.Empty : "  (not finished)";
        return $"#{a.Attempt}  {Ui.Plural(a.Total, "stroke")}  ({GameSession.VsPar(a.Total - a.Par)} over {Ui.Plural(holes, "hole")}){state}";
    }

    private void DrawProgress(GameSession game)
    {
        var mgr = plugin.Course;
        var hole = mgr.Hole(game.HoleIndex);
        var round = mgr.Round;

        // "Hole 1/1 · Par 3 · E" is on the title line (see Draw); here only what it doesn't say.
        if (!compactGame)
        {
            ImGui.Spacing();
            var details = ProgressDetails(game, hole);
            if (details.Length > 0)
                ImGui.TextColored(Ui.Dim, details);
        }

        if (game.State == GameState.HoleDone)
        {
            var left = Math.Max(0, game.NextHoleAt - (Environment.TickCount64 / 1000.0));
            ImGui.TextColored(Ui.Good, Ui.Inv($"Holed. Next hole in {left:F0} s"));
            ImGui.SameLine();
            if (Ui.SmallButton("Next hole now"))
                mgr.NextHoleNow();
            if (!mgr.CurrentInThisZone)
                ImGui.TextColored(Ui.Bad, $"Go back to {Plugin.ZoneName(game.Course.Territory)} to continue.");
            return;
        }

        if (round is { Finished: false } r && r.HoleIndex == game.HoleIndex)
        {
            // The shot window already shows the stroke, the pin and the wind: only when it's hidden does this page
            // show them, as a between-shots card.
            if (!plugin.ShotWindow.IsOpen)
                DrawBetweenShots(r, hole);
        }
        else if (!mgr.CurrentInThisZone)
        {
            ImGui.TextColored(Ui.Bad, $"You left {Plugin.ZoneName(game.Course.Territory)}. Go back there to continue this hole.");
        }
        else
        {
            ImGui.TextColored(Ui.Bad, "The ball is not in play.");
            ImGui.SameLine();
            if (Ui.SmallButton("Continue hole"))
            {
                if (!mgr.ContinueGameHole())
                    mgr.RestartGameHole();
            }

        }
    }

    /// <summary>
    /// Between shots, with the shot window hidden: how far your ball is, the pin from it, the wind, and a hint to
    /// walk to it (the arrow at the screen edge points the way when it's off-screen).
    /// </summary>
    private void DrawBetweenShots(Round r, HoleData? hole)
    {
        Vector3? ballPos;
        lock (Ball.Sync)
            ballPos = Ball.IsPlaced ? Ball.Position : null;

        ImGui.Spacing();
        ImGui.TextUnformatted($"This hole: {Ui.Plural(r.Strokes, "stroke")}" + (r.Penalties > 0 ? $" + {r.Penalties} penalty" : string.Empty));
        if (ballPos is not { } pos)
            return;

        var parts = new List<string>();
        var far = false;
        if (plugin.PlayerPosition is { } me)
        {
            var toBall = new Vector2(pos.X - me.X, pos.Z - me.Z).Length();
            far = toBall > Config.Shot.AddressDistance;
            parts.Add($"Your ball {Ui.Yalms(toBall, 0)} away");
        }

        if (hole?.Cup is { } cup)
            parts.Add($"pin {Ui.Yalms(new Vector2(pos.X - cup.X, pos.Z - cup.Z).Length(), 0)} from it");
        var wind = plugin.Course.Wind;
        parts.Add(wind.Kmh > 0.5f ? Ui.Inv($"wind {wind.Kmh:F0} km/h towards {Ui.Compass(wind.Bearing)}") : "no wind");
        ImGui.TextColored(Ui.Dim, string.Join(HudText.Separator, parts));
        if (far)
            ImGui.TextColored(Ui.Accent, "Walk to your ball to take the shot.");
    }

    // DrawProgress's details line and what it was built from (rebuilt only when one of these changes).
    private string progressDetails = string.Empty;
    private string? progressName;
    private (int Hole, int HolesDone, int Total, int Par) progressKey = (-1, -1, -1, -1);

    /// <summary>"Hole name · 12 strokes over 3 holes (par 10)": the hole's own name and the score so far (either may be missing).</summary>
    private string ProgressDetails(GameSession game, HoleData? hole)
    {
        var name = CustomHoleName(hole?.Name, game.HoleIndex);
        var key = (game.HoleIndex, game.HolesDone, game.Total, game.ParSoFar);
        if (key == progressKey && name == progressName)
            return progressDetails;

        progressKey = key;
        progressName = name;
        var score = game.HolesDone > 0 ? $"{Ui.Plural(game.Total, "stroke")} over {Ui.Plural(game.HolesDone, "hole")} (par {game.ParSoFar})" : null;
        progressDetails = name != null && score != null ? name + HudText.Separator + score : name ?? score ?? string.Empty;
        return progressDetails;
    }

    // Button labels: the right-hand group is measured before it's drawn, so these must match the buttons exactly.
    private const string RestartLabel = "Restart course";
    private const string RestartYesLabel = "Really restart the course?##restartYes";
    private const string RestartNoLabel = "No##restartNo";
    private const string QuitLabel = "Quit game";
    private const string QuitYesLabel = "Really quit?";
    private const string QuitNoLabel = "No##quitNo";

    private const string MoreMenuId = "##gameMore";

    /// <summary>
    /// The game page's controls, right-aligned on its title line: one routine button (Scorecard on the compact strip,
    /// Shot window on the full page) and the "..." menu holding Undo, Drop, Restart and Quit with their colours and
    /// confirmations (dangerous actions away from the routine one). Nothing once the game is finished (the results
    /// card has its own buttons).
    /// </summary>
    private void DrawGameControls(GameSession game)
    {
        if (game.State == GameState.Finished)
            return;

        var routine = compactGame
            ? (showScorecard ? "Hide scorecard###gameRoutine" : "Scorecard###gameRoutine")
            : (plugin.ShotWindow.IsOpen ? "Hide shot window###gameRoutine" : "Shot window###gameRoutine");
        var moreLabel = "..." + MoreMenuId;
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        ImGui.SameLine();
        Ui.AlignRight(Ui.ButtonWidth(routine) + spacing + Ui.ButtonWidth(moreLabel));
        if (ImGui.Button(routine))
        {
            if (compactGame)
                showScorecard = !showScorecard;
            else
                plugin.ToggleShotWindow();
        }

        ImGui.SameLine();
        if (ImGui.Button(moreLabel))
            ImGui.OpenPopup(MoreMenuId + "Popup");

        using var popup = ImRaii.Popup(MoreMenuId + "Popup");
        if (!popup.Success)
        {
            confirmRestart = confirmQuit = false; // a closed menu forgets a half-made decision
            return;
        }

        DrawGameMenu(game.State == GameState.Playing);
    }

    /// <summary>The game menu for the floating hole card (the strip hides while the card is up).</summary>
    internal void DrawGameMenuForCard(bool playing) => DrawGameMenu(playing);

    /// <summary>The scorecard for the floating hole card's popup.</summary>
    internal void DrawScorecardForCard(GameSession game) => DrawScorecard(game);

    /// <summary>The "..." menu: shot window toggle (on the strip), Undo and Drop (amber when they cost strokes), Restart and Quit (red, confirmed).</summary>
    private void DrawGameMenu(bool playing)
    {
        var mgr = plugin.Course;

        // One width for the menu's buttons (a column, not a ragged edge); confirmations keep their natural sizes.
        var menuW = MathF.Max(MathF.Max(Ui.ButtonWidth("Hide shot window"), Ui.ButtonWidth("Undo...")),
            MathF.Max(Ui.ButtonWidth(DropLabel(mgr, false)), MathF.Max(Ui.DangerButtonWidth(RestartLabel), Ui.DangerButtonWidth(QuitLabel))));
        var size = new Vector2(menuW, 0f);
        if (compactGame)
        {
            if (ImGui.Button("Hide shot window##menuShot", size))
            {
                plugin.ToggleShotWindow();
                ImGui.CloseCurrentPopup();
            }
        }

        if (playing)
        {
            DrawGoBackButton(menuW);
            DrawDropButton(plugin, width: menuW);
            ImGui.Separator();

            if (!confirmRestart)
            {
                if (Ui.DangerButton(RestartLabel, size))
                    confirmRestart = true;
            }
            else
            {
                if (Ui.DangerButton(RestartYesLabel))
                {
                    confirmRestart = false;
                    mgr.RestartCourse();
                    ImGui.CloseCurrentPopup();
                }

                ImGui.SameLine();
                if (ImGui.Button(RestartNoLabel))
                    confirmRestart = false;
            }
        }

        if (!confirmQuit)
        {
            if (Ui.DangerButton(QuitLabel, size))
                confirmQuit = true;
        }
        else
        {
            if (Ui.DangerButton(QuitYesLabel))
            {
                confirmQuit = false;
                mgr.QuitGame();
                page = Page.Play;
                ImGui.CloseCurrentPopup();
            }

            ImGui.SameLine();
            if (ImGui.Button(QuitNoLabel))
                confirmQuit = false;
        }
    }

    /// <summary>When the drop button was pressed once; a second press within a few seconds confirms it.</summary>
    private static double dropArmedAt = double.MinValue;

    private const double DropConfirmSeconds = 6;

    private const string DropCancelLabel = "Cancel##dropNo";

    /// <summary>The drop was pressed once and waits for its confirmation.</summary>
    private static bool DropArmed(CourseManager.DropInfo drop) =>
        drop.Allowed && (Environment.TickCount64 / 1000.0) - dropArmedAt < DropConfirmSeconds;

    private static string DropLabel(CourseManager mgr, bool compact)
    {
        var penalty = mgr.Settings.DropPenalty;
        var left = mgr.DropsLeft;
        var count = left == int.MaxValue ? string.Empty : $", {left} left";
        return compact ? $"Drop (+{penalty})##drop" : $"Drop at my feet (+{penalty}{count})##drop";
    }

    private static string DropConfirmLabel(CourseManager mgr, bool compact) =>
        compact ? $"Really drop? (+{mgr.Settings.DropPenalty})##dropYes" : $"Really drop here? (+{mgr.Settings.DropPenalty})##dropYes";

    /// <summary>Width <see cref="DrawDropButton"/> takes this frame (both buttons while it asks for confirmation).</summary>
    internal static float DropButtonWidth(Plugin plugin, bool compact)
    {
        var mgr = plugin.Course;
        return DropArmed(mgr.CheckDrop())
            ? Ui.ButtonWidth(DropConfirmLabel(mgr, compact)) + ImGui.GetStyle().ItemSpacing.X + Ui.ButtonWidth(DropCancelLabel)
            : Ui.ButtonWidth(DropLabel(mgr, compact));
    }

    /// <summary>
    /// "Drop at my feet" for a stuck ball (shared with the shot window), amber because it costs strokes.
    /// <paramref name="compact"/>: small buttons placed at the right end of the current line (or right-aligned on the
    /// next one when they don't fit), leaving <paramref name="reserveRight"/> free at the end of the line, with the
    /// rules and the drops left in the tooltip. Disabled, with the reason in the tooltip, when a drop isn't possible.
    /// </summary>
    internal static void DrawDropButton(Plugin plugin, bool compact = false, float reserveRight = 0f, float width = 0f)
    {
        var mgr = plugin.Course;
        var drop = mgr.CheckDrop();
        var penalty = mgr.Settings.DropPenalty;
        var left = mgr.DropsLeft;
        var now = Environment.TickCount64 / 1000.0;
        var armed = DropArmed(drop);

        if (compact)
        {
            var rowWidth = DropButtonWidth(plugin, true) + reserveRight;
            ImGui.SameLine();
            if (ImGui.GetContentRegionAvail().X < rowWidth)
                ImGui.NewLine();
            Ui.AlignRight(rowWidth);
        }

        if (armed)
        {
            if (Ui.CostButton(DropConfirmLabel(mgr, compact), small: compact))
            {
                dropArmedAt = double.MinValue;
                mgr.DropAtFeet();
            }

            ImGui.SameLine();
            if (compact ? Ui.SmallButton(DropCancelLabel) : ImGui.Button(DropCancelLabel))
                dropArmedAt = double.MinValue;
            return;
        }

        using (ImRaii.Disabled(!drop.Allowed))
        {
            // In the shot window it's quiet until reached for (it's there at every shot); in the game menu, amber.
            if (Ui.CostButton(DropLabel(mgr, compact), new Vector2(compact ? 0f : width, 0f), small: compact, quiet: compact))
                dropArmedAt = now;
        }

        // Greyed out: hovering says why (the only way to know what's wrong with the spot).
        if (!drop.Allowed && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(drop.Reason);
    }

    /// <summary>"Undo..." with a menu of the places the ball can be put back to, and their penalties.</summary>
    private void DrawGoBackButton(float width = 0f)
    {
        var mgr = plugin.Course;
        var options = mgr.ReturnOptions();
        bool moving;
        Vector3 ballPos;
        lock (Ball.Sync)
        {
            moving = Ball.IsMoving;
            ballPos = Ball.Position;
        }

        // Amber when an undo costs strokes (any of the places has a penalty).
        var costs = false;
        foreach (var option in options)
            costs |= option.Penalty > 0;

        using (ImRaii.Disabled(options.Count == 0 || moving))
        {
            const string label = "Undo...##goBack";
            if (costs ? Ui.CostButton(label, new Vector2(width, 0f)) : ImGui.Button(label, new Vector2(width, 0f)))
                ImGui.OpenPopup("##goBackMenu");
        }

        using var popup = ImRaii.Popup("##goBackMenu");
        if (!popup.Success)
            return;

        for (var k = 0; k < options.Count; k++)
        {
            var o = options[k];
            var dist = Ui.Yalms(new Vector2(o.Position.X - ballPos.X, o.Position.Z - ballPos.Z).Length(), 0) + " away";
            var cost = o.Penalty > 0 ? $"+{o.Penalty}" : "free";
            if (ImGui.Selectable($"{o.Label}   ({cost}, {dist})##gb{k}"))
                mgr.ReturnTo(o);
        }
    }

    /// <summary>The results card's "Courses": ends the finished game and opens the course list.</summary>
    internal void QuitToCourses()
    {
        plugin.Course.QuitGame();
        confirmQuit = false;
        page = Page.Play;
        IsOpen = true;
    }

    /// <summary>
    /// The scorecard: the results card's horizontal one (HOLE / PAR / SCORE, golf marks, OUT / IN / TOT), the hole in
    /// play in gold with its count so far.
    /// </summary>
    private void DrawScorecard(GameSession game)
    {
        var columns = Scorecard.Measure(plugin.Fonts);
        var playing = game.State != GameState.Finished;
        var live = playing && plugin.Course.Round is { Finished: false } r && r.HoleIndex == game.HoleIndex ? r.Total : 0;
        ImGui.Spacing();
        var glow = HoleOutGlow(game);
        Scorecard.Draw(game, ImGui.GetContentRegionAvail().X, columns, plugin.Fonts, playing && game.State == GameState.Playing ? game.HoleIndex : -1, null, "##gameCard", live,
            glow > 0f ? holeOutIndex : -1, glow, paper: false);
    }

    /// <summary>
    /// A hole's own name, or null when it's empty or just the default "Hole N" (so "Hole 1 of 1: Hole 1" doesn't
    /// say it twice). Shared with the shot window.
    /// </summary>
    internal static string? CustomHoleName(string? name, int index) =>
        string.IsNullOrWhiteSpace(name) || name.Trim() == $"Hole {index + 1}" ? null : name.Trim();
}

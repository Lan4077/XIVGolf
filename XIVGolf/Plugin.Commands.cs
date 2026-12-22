using System;
using System.Globalization;
using System.Numerics;
using XIVGolf.Physics;

namespace XIVGolf;

/// <summary>The /golf chat command.</summary>
public sealed partial class Plugin
{
    private const string CommandName = "/golf";

    /// <summary>The subcommand list, shown in the command's help and for an unknown subcommand.</summary>
    private const string SubcommandHelp = "settings | shot | back | drop | (editor/debug) start [n] | cup | tee | cp | ball [X;Y;Z] | pick | hit [power% [loft [bearing]]] | aim | stop (ends a game) | reset | remove";

    private static readonly char[] CoordSeparators = { ';', ' ', '\t' };
    private static readonly char[] HitArgSeparators = { ' ', ';' };

    private void OnCommand(string command, string args)
    {
        var parts = args.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        var sub = parts.Length > 0 ? parts[0].ToLowerInvariant() : string.Empty;
        var tail = parts.Length > 1 ? parts[1] : string.Empty;

        // A command can move or remove the ball: the drop check must look again.
        Course.InvalidateDropCheck();

        switch (sub)
        {
            case "":
                ToggleMainUi();
                break;

            case "settings":
            case "config":
                ToggleSettings();
                break;

            case "shot":
                ToggleShotWindow();
                break;

            case "checkpoint":
            case "back":
                if (!Course.ReturnToCheckpoint())
                    GolfChat.Error("No checkpoint or tee to undo to (start a hole first).");
                break;

            case "drop":
                CommandDrop(tail);
                break;

            case "start":
                CommandStart(tail);
                break;

            case "cup":
            case "tee":
            case "cp":
                CommandPlaceCourseObject(sub);
                break;

            case "ball":
                if (!BlockedDuringGame())
                    CommandBall(tail);
                break;

            case "pick":
                if (BlockedDuringGame())
                    break;
                PickTarget = PickTarget.Ball;
                PickMode = !PickMode;
                GolfChat.Print(PickMode ? "Click the ground to put the ball there." : "Pick mode off.");
                break;

            case "hit":
                if (!BlockedDuringGame())
                    CommandHit(tail);
                break;

            case "aim":
                GolfChat.Print(AimWithCamera() ? $"Aim bearing {Configuration.AimBearing:F0}°" : "Camera not available.");
                break;

            case "stop":
                // In a game: ends it. Outside one (debug): stops the ball where it is.
                if (Course.Game != null)
                {
                    mainWindow.EndGame();
                    GolfChat.Print("Game ended.");
                }
                else
                {
                    Ball.Stop();
                }

                break;

            case "reset":
                if (!BlockedDuringGame())
                    Ball.ReturnToLastLie();
                break;

            case "remove":
                if (!BlockedDuringGame())
                    Ball.Remove();
                break;

            default:
                GolfChat.Print("/golf | " + SubcommandHelp);
                break;
        }
    }

    /// <summary>Debug commands that move the ball by hand don't work during a game. Says so in chat.</summary>
    private bool BlockedDuringGame()
    {
        if (Course.Game == null)
            return false;
        GolfChat.Error("Not during a game.");
        return true;
    }

    private void CommandBall(string tail)
    {
        if (string.IsNullOrWhiteSpace(tail))
        {
            if (PlaceBallAtPlayer())
                GolfChat.Print($"Ball at {Fmt(Ball.Position)}");
            else
                GolfChat.Print("No player position.");
        }
        else if (TryParseCoords(tail, out var pos))
        {
            PlaceBall(pos, Configuration.SnapBallToGround);
            GolfChat.Print($"Ball at {Fmt(Ball.Position)}");
        }
        else
        {
            GolfChat.Error("Usage: /golf ball  or  /golf ball X;Y;Z");
        }
    }

    /// <summary>"/golf drop" asks first; "/golf drop confirm" drops the ball at your feet.</summary>
    private void CommandDrop(string tail)
    {
        if (string.Equals(tail.Trim(), "confirm", StringComparison.OrdinalIgnoreCase))
        {
            Course.DropAtFeet();
            return;
        }

        var check = Course.CheckDrop();
        if (!check.Allowed)
            GolfChat.Error(check.Reason);
        else
            GolfChat.Print($"Drop the ball at your feet for +{Course.Settings.DropPenalty}? Type /golf drop confirm");
    }

    private void CommandStart(string tail)
    {
        if (Course.Game != null)
        {
            GolfChat.Error("A game is running: use the game menu (/golf).");
            return;
        }

        var index = int.TryParse(tail, out var n) ? n - 1 : Course.SelectedHole;
        if (!Course.StartHole(index))
            GolfChat.Error("No such hole. Add one on the Course tab or with /golf cup.");
    }

    /// <summary>"/golf cup", "/golf tee", "/golf cp": puts the selected hole's cup / tee / a new checkpoint at your feet.</summary>
    private void CommandPlaceCourseObject(string sub)
    {
        if (Course.Game != null)
        {
            GolfChat.Error("Courses can't be changed during a game.");
            return;
        }

        if (GroundUnderPlayer() is not { } g)
        {
            GolfChat.Error("No ground under you.");
            return;
        }

        if (!Course.CanEditHere)
        {
            GolfChat.Error(NotHereMessage());
            return;
        }

        var hole = Course.Selected ?? Course.AddHole();
        if (sub == "cup")
            Course.SetCup(hole, g.Point, g.Normal);
        else if (sub == "tee")
            Course.SetTee(hole, g.Point);
        else
            Course.AddCheckpoint(hole, g.Point);
        GolfChat.Print($"{hole.Name}: {sub} at {Fmt(g.Point)}");
    }

    /// <summary>"/golf hit [power% [loft [bearing]]]": saves the given aim values, then hits with the saved aim.</summary>
    private void CommandHit(string tail)
    {
        var nums = tail.Split(HitArgSeparators, StringSplitOptions.RemoveEmptyEntries);
        var ci = CultureInfo.InvariantCulture;
        if (nums.Length > 0 && float.TryParse(nums[0].TrimEnd('%'), NumberStyles.Float, ci, out var power) && float.IsFinite(power))
            Configuration.AimPowerPercent = Math.Clamp(power, 0f, 100f);
        if (nums.Length > 1 && float.TryParse(nums[1], NumberStyles.Float, ci, out var loft) && float.IsFinite(loft))
            Configuration.AimLoft = Windows.ShotWindow.NearestClubLoft(Math.Clamp(loft, 0f, 80f));
        if (nums.Length > 2 && float.TryParse(nums[2], NumberStyles.Float, ci, out var bearing) && float.IsFinite(bearing))
            Configuration.AimBearing = ((bearing % 360f) + 360f) % 360f;
        Configuration.Save();

        if (HitBall())
            return;

        GolfChat.Error(!Ball.IsPlaced ? "Place a ball first: /golf ball"
            : Ball.State == BallState.InHole ? "The ball is in the hole."
            : Ball.RestingInHazard ? "The ball is lying in a hazard. Place it again."
            : "Wait until the ball stops.");
    }

    /// <summary>Accepts "X;Y;Z", "X Y Z", "X,Y,Z" or "X, Y, Z" (dot as decimal separator).</summary>
    internal static bool TryParseCoords(string text, out Vector3 pos)
    {
        pos = default;
        var tokens = text.Split(CoordSeparators, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 1)
        {
            tokens = tokens[0].Split(',');
        }
        else
        {
            // "X, Y, Z": commas stuck to the numbers. (A comma inside a number, "1,5", still fails to parse.)
            for (var i = 0; i < tokens.Length; i++)
                tokens[i] = tokens[i].Trim(',');
        }

        if (tokens.Length < 3)
            return false;

        var ci = CultureInfo.InvariantCulture;
        if (!float.TryParse(tokens[0], NumberStyles.Float, ci, out var x) ||
            !float.TryParse(tokens[1], NumberStyles.Float, ci, out var y) ||
            !float.TryParse(tokens[2], NumberStyles.Float, ci, out var z) ||
            !float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z))
            return false;

        pos = new Vector3(x, y, z);
        return true;
    }
}

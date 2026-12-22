using System;
using System.Collections.Generic;
using System.Linq;

namespace XIVGolf.Course;

public enum GameState
{
    /// <summary>A hole is being played.</summary>
    Playing,

    /// <summary>A hole was just holed; the next one starts after a short pause.</summary>
    HoleDone,

    /// <summary>All holes done.</summary>
    Finished,
}

/// <summary>Score on one hole of the current attempt.</summary>
public sealed class HoleScore
{
    public int Strokes;
    public int Penalties;
    public bool Done;
    public int Total => Strokes + Penalties;
}

/// <summary>A finished (or abandoned) attempt, kept for the results screen when the player retries.</summary>
public sealed record AttemptResult(int Attempt, int Total, int Par, int[] HoleTotals, bool Complete, DateTime At);

/// <summary>A solo game: one course played hole by hole, with retries. Lives only while the plugin runs.</summary>
public sealed class GameSession
{
    /// <summary>Pause between holing out and the next hole starting (the score banner shows meanwhile).</summary>
    public const double PauseBetweenHoles = 4.0;

    public GameSession(CourseData course)
    {
        Course = course;
        Scores = course.Holes.Select(_ => new HoleScore()).ToList();
    }

    public CourseData Course { get; }
    public int Attempt { get; private set; } = 1;
    public GameState State { get; private set; } = GameState.Playing;
    public int HoleIndex { get; private set; }
    public List<HoleScore> Scores { get; private set; }
    public List<AttemptResult> Previous { get; } = new();
    public DateTime Started { get; private set; } = DateTime.Now;
    public DateTime? Ended { get; private set; }

    /// <summary>When the next hole starts (seconds, Environment.TickCount64 / 1000), in <see cref="GameState.HoleDone"/>.</summary>
    public double NextHoleAt { get; set; }

    /// <summary>Strokes / penalties on the current hole when its round was interrupted (zone change), carried into a restart.</summary>
    public (int Strokes, int Penalties)? Carry { get; set; }

    /// <summary>"Drop at my feet" used in this attempt (limited per game).</summary>
    public int DropsUsed { get; set; }

    /// <summary>The finished attempt beat the player's best total on this course.</summary>
    public bool NewBestTotal { get; set; }

    /// <summary>
    /// The player's best total on this course just before this attempt finished (null = never finished it before).
    /// Set when the last hole is holed; for the results card ("NEW BEST!", "2 off your best").
    /// </summary>
    public int? PreviousBestTotal { get; set; }

    /// <summary>Longest shot of this attempt in yalms (where it was hit to where it stopped), 0 before the first one.</summary>
    public float LongestShot { get; private set; }

    /// <summary>How far <see cref="LongestShot"/> flew before it first touched something (yalms).</summary>
    public float LongestShotCarry { get; private set; }

    /// <summary>
    /// Closest an approach (a lofted shot that stopped on the course, not holed) came to its pin, yalms; null before the
    /// first one. The results card's "shot of the round" next to the longest drive.
    /// </summary>
    public float? ClosestApproach { get; private set; }

    /// <summary>Remembers an approach's distance to the pin if it's the closest of this attempt.</summary>
    public void RecordApproach(float toPin)
    {
        if (ClosestApproach is { } best && toPin >= best)
            return;
        ClosestApproach = toPin;
    }

    /// <summary>Remembers a finished shot (not lost, not in a hazard) if it's the longest of this attempt.</summary>
    public void RecordShot(float total, float carry)
    {
        if (total <= LongestShot)
            return;
        LongestShot = total;
        LongestShotCarry = carry;
    }

    // The menus ask for these every frame: plain loops, no LINQ.

    public int Total
    {
        get
        {
            var total = 0;
            foreach (var s in Scores)
            {
                if (s.Done)
                    total += s.Total;
            }

            return total;
        }
    }

    /// <summary>Par of the holes finished so far.</summary>
    public int ParSoFar
    {
        get
        {
            var par = 0;
            var holes = Course.Holes;
            for (var i = 0; i < holes.Count && i < Scores.Count; i++)
            {
                if (Scores[i].Done)
                    par += holes[i].Par;
            }

            return par;
        }
    }

    public int HolesDone
    {
        get
        {
            var done = 0;
            foreach (var s in Scores)
            {
                if (s.Done)
                    done++;
            }

            return done;
        }
    }

    /// <summary>Penalty strokes over the holes finished so far.</summary>
    public int PenaltiesTotal
    {
        get
        {
            var total = 0;
            foreach (var s in Scores)
            {
                if (s.Done)
                    total += s.Penalties;
            }

            return total;
        }
    }

    /// <summary>Holes finished in a single stroke (no penalty) so far.</summary>
    public int HolesInOne
    {
        get
        {
            var count = 0;
            foreach (var s in Scores)
            {
                if (s.Done && s.Total == 1)
                    count++;
            }

            return count;
        }
    }

    public void OnHoleStarted(int index)
    {
        HoleIndex = index;
        State = GameState.Playing;
        if (index < Scores.Count)
            Scores[index] = new HoleScore();
    }

    public void OnHoleFinished(int index, int strokes, int penalties)
    {
        if (index >= Scores.Count)
            return;
        Scores[index] = new HoleScore { Strokes = strokes, Penalties = penalties, Done = true };

        if (index + 1 >= Course.Holes.Count)
        {
            State = GameState.Finished;
            Ended = DateTime.Now;
        }
        else
        {
            State = GameState.HoleDone;
            NextHoleAt = (Environment.TickCount64 / 1000.0) + PauseBetweenHoles;
        }
    }

    /// <summary>The hole in play when the player left the zone; "Continue hole" picks it up again.</summary>
    public Round? Suspended { get; set; }

    /// <summary>Starts the course over: every hole's score is wiped (nothing is kept in <see cref="Previous"/>).</summary>
    public void Restart() => ResetAttempt();

    /// <summary>Keeps this attempt in <see cref="Previous"/> and starts a fresh one.</summary>
    public void NewAttempt()
    {
        Previous.Add(new AttemptResult(
            Attempt,
            Total,
            ParSoFar,
            Scores.Select(s => s.Done ? s.Total : 0).ToArray(),
            State == GameState.Finished,
            DateTime.Now));

        Attempt++;
        ResetAttempt();
    }

    /// <summary>A fresh attempt from hole 1: empty scores, no drops used, nothing suspended.</summary>
    private void ResetAttempt()
    {
        Scores = Course.Holes.Select(_ => new HoleScore()).ToList();
        State = GameState.Playing;
        HoleIndex = 0;
        NewBestTotal = false;
        PreviousBestTotal = null;
        LongestShot = 0f;
        LongestShotCarry = 0f;
        ClosestApproach = null;
        DropsUsed = 0;
        Carry = null;
        Suspended = null;
        Started = DateTime.Now;
        Ended = null;
    }

    /// <summary>"E", "+3", "-2".</summary>
    public static string VsPar(int diff) => diff == 0 ? "E" : diff > 0 ? $"+{diff}" : $"{diff}";
}

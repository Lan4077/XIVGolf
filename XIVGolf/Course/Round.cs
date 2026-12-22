using System;
using System.Collections.Generic;
using System.Numerics;

namespace XIVGolf.Course;

/// <summary>Score for the hole being played right now (not saved).</summary>
public sealed class Round
{
    public Round(uint territory, int holeIndex, int par)
    {
        Territory = territory;
        HoleIndex = holeIndex;
        Par = par;
    }

    public uint Territory { get; }
    public int HoleIndex { get; set; }
    public int Par { get; }

    public int Strokes { get; set; }
    public int Penalties { get; set; }
    public int Total => Strokes + Penalties;
    public bool Finished { get; set; }

    /// <summary>Checkpoints reached so far (indices into the hole's list), and the most recent one.</summary>
    public HashSet<int> Reached { get; } = new();
    public int? LastCheckpoint { get; set; }

    /// <summary>
    /// Where the ball has come to rest on this hole, oldest first: the tee (or the spot it was put back to), then
    /// each shot's resting spot. The last entry is where the ball is now. Used for "go back 1 / 2 shots".
    /// </summary>
    public List<Vector3> Lies { get; } = new();

    /// <summary>Keeps the checkpoint marks right after checkpoint <paramref name="removed"/> was deleted from the hole.</summary>
    public void OnCheckpointRemoved(int removed)
    {
        var shifted = new List<int>();
        foreach (var i in Reached)
            if (i != removed)
                shifted.Add(i > removed ? i - 1 : i);
        Reached.Clear();
        foreach (var i in shifted)
            Reached.Add(i);

        if (LastCheckpoint is { } last)
            LastCheckpoint = last == removed ? null : last > removed ? last - 1 : last;
    }

    public static string ScoreName(int total, int par)
    {
        if (total == 1)
            return "Hole in one!";
        return (total - par) switch
        {
            <= -4 => $"{par - total} under par",
            -3 => "Albatross",
            -2 => "Eagle",
            -1 => "Birdie",
            0 => "Par",
            1 => "Bogey",
            2 => "Double bogey",
            3 => "Triple bogey",
            var d => $"+{d}",
        };
    }
}

/// <summary>A finished hole, for the session scorecard.</summary>
public sealed record HoleResult(string Hole, int Par, int Strokes, int Penalties, DateTime At)
{
    public int Total => Strokes + Penalties;
}

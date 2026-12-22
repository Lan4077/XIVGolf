using System;
using Dalamud.Game.Gui.Dtr;
using XIVGolf.Course;

namespace XIVGolf.Windows;

/// <summary>
/// A small entry in the game's server info bar while a game is in progress ("Golf H1 · S2 · E": hole, stroke,
/// score vs par). Clicking it opens the game page of the main window. Hidden when no game is running.
/// </summary>
internal sealed class StatusEntry : IDisposable
{
    /// <summary>The name users see when sorting / hiding server info bar entries in Dalamud's settings.</summary>
    private const string Title = "XIV Golf";

    private readonly Plugin plugin;
    private readonly Action openGame;

    /// <summary>Created the first time a game runs (so the bar isn't touched by players who never play).</summary>
    private IDtrBarEntry? entry;

    /// <summary>The text last written to the entry (null = hidden), so it's only updated when it changes.</summary>
    private string? shownText;

    /// <summary>The game and numbers <see cref="shownText"/> was made from (the text is only formatted when they change).</summary>
    private GameSession? shownGame;

    private (GameState State, int Hole, int Stroke, int VsPar) shownKey;

    /// <summary>The entry couldn't be created (e.g. the title is taken): don't try again every frame.</summary>
    private bool unavailable;

    public StatusEntry(Plugin plugin, Action openGame)
    {
        this.plugin = plugin;
        this.openGame = openGame;
    }

    /// <summary>Called every framework update: shows, updates or hides the entry.</summary>
    public void Update()
    {
        if (unavailable)
            return;

        var game = plugin.Course.Game;
        if (game == null)
        {
            if (shownText != null && entry != null)
                entry.Shown = false;
            shownText = null;
            shownGame = null;
            return;
        }

        var key = Key(game);
        if (shownText != null && ReferenceEquals(game, shownGame) && key == shownKey)
            return;

        var text = Text(game);

        if (entry == null)
        {
            try
            {
                entry = Plugin.DtrBar.Get(Title);
            }
            catch (Exception ex)
            {
                unavailable = true;
                Plugin.Log.Warning($"No server info bar entry: {ex.Message}");
                return;
            }

            entry.OnClick = OnClick;
        }

        entry.Text = text;
        entry.Tooltip = $"XIV Golf: {game.Course.Name}";
        entry.Shown = true;
        shownText = text;
        shownGame = game;
        shownKey = key;
    }

    /// <summary>The numbers the entry shows: state, hole, the stroke about to be played (-1 = none) and the score.</summary>
    private (GameState State, int Hole, int Stroke, int VsPar) Key(GameSession game)
    {
        if (game.State == GameState.Finished)
            return (game.State, -1, -1, game.Total - game.Course.Par);

        var stroke = game.State == GameState.Playing && plugin.Course.Round is { Finished: false } r && r.HoleIndex == game.HoleIndex ? r.Strokes + 1 : -1;
        return (game.State, game.HoleIndex, stroke, HudText.ScoreVsPar(game));
    }

    /// <summary>"Golf H1 · S2 · E" while playing (S = the stroke about to be played), "Golf done · +5" at the end.</summary>
    private string Text(GameSession game)
    {
        if (game.State == GameState.Finished)
            return $"Golf done{HudText.Separator}{GameSession.VsPar(game.Total - game.Course.Par)}";

        var text = $"Golf H{game.HoleIndex + 1}";
        if (game.State == GameState.Playing && plugin.Course.Round is { Finished: false } r && r.HoleIndex == game.HoleIndex)
            text += $"{HudText.Separator}S{r.Strokes + 1}";
        return text + HudText.Separator + GameSession.VsPar(HudText.ScoreVsPar(game));
    }

    private void OnClick(DtrInteractionEvent e)
    {
        try
        {
            openGame();
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning($"Server info bar click: {ex.Message}");
        }
    }

    public void Dispose()
    {
        if (entry == null)
            return;
        entry.OnClick = null;
        entry.Remove();
        entry = null;
    }
}

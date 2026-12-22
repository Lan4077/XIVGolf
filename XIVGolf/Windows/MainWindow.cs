using System;
using System.IO;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using XIVGolf.Course;
using XIVGolf.Physics;

namespace XIVGolf.Windows;

/// <summary>
/// The window behind Dalamud's "Open" button and /golf: two tabs, Play (the course list, or the game in progress)
/// and Editor; Settings is the cog in the title bar.
/// </summary>
public sealed partial class MainWindow : Window
{
    private enum Page
    {
        Play,
        Game,
        Editor,
    }

    private static readonly Vector2 DefaultPageSize = new(520, 560);

    /// <summary>The compact game page (shot window open): its height follows the content, only the width is resizable.</summary>
    private static readonly WindowSizeConstraints CompactConstraints = new()
    {
        MinimumSize = new Vector2(420, 60),
        MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
    };

    /// <summary>The course list: its own size (narrow by default), resizable both ways; the list scrolls.</summary>
    private static readonly WindowSizeConstraints PlayConstraints = new()
    {
        MinimumSize = new Vector2(320, 200),
        MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
    };

    /// <summary>The course list's size (unscaled), the player's once resized; not shared with the other pages.</summary>
    private Vector2 playSize = new(420, 340);

    /// <summary>The course list was the page drawn last frame (its size is set once on entering).</summary>
    private bool sizedPlayList;

    /// <summary>The other pages (course list, game, editor) are resizable.</summary>
    private static readonly WindowSizeConstraints PageConstraints = new()
    {
        MinimumSize = new Vector2(420, 300),
        MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
    };

    /// <summary>The editor: two panes side by side need more room than the other pages.</summary>
    private static readonly WindowSizeConstraints EditorConstraints = new()
    {
        MinimumSize = new Vector2(640, 440),
        MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
    };

    /// <summary>The editor opens at least this big (unscaled): the whole selected hole in view, no scrolling.</summary>
    private static readonly Vector2 EditorMinSize = new(760, 640);

    /// <summary>Last frame showed the editor (its size is grown to <see cref="EditorMinSize"/> once on entering).</summary>
    private bool sizedEditor;

    private readonly Plugin plugin;
    private Page page = Page.Play;

    /// <summary>Size of the non-menu pages (unscaled), restored when leaving the auto-sized menu.</summary>
    private Vector2 pageSize = DefaultPageSize;

    /// <summary>
    /// This frame shows the game page compact: a game is being played and the shot window is open (it has the
    /// details), so the window is just the status line, the buttons and the scorecard. Set in <see cref="PreDraw"/>.
    /// </summary>
    private bool compactGame;

    /// <summary>Last frame was compact (its height must not be kept when it's no longer).</summary>
    private bool sizedCompact;

    /// <summary>Last frame was the course list or the game page (auto height): the next page gets its own size back.</summary>
    private bool sizedPlay;

    /// <summary>Height (unscaled) of the compact game page's content, measured at the end of the last frame.</summary>
    private float compactHeight;

    /// <summary>The course list's content height last frame (unscaled): the window's height.</summary>
    private float playHeight;

    /// <summary>The plugin's colours, pushed in <see cref="PreDraw"/> and popped in <see cref="PostDraw"/>.</summary>
    private IDisposable? skin;

    public MainWindow(Plugin plugin)
        : base("XIV Golf##XIVGolfMain")
    {
        this.plugin = plugin;
        Size = DefaultPageSize;
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = PageConstraints;
        BgAlpha = Ui.SolidBgAlpha;
        if (plugin.Configuration.MainPageWidth > 0 && plugin.Configuration.MainPageHeight > 0)
            pageSize = new Vector2(plugin.Configuration.MainPageWidth, plugin.Configuration.MainPageHeight);
        TitleBarButtons.Add(new TitleBarButton
        {
            Icon = Dalamud.Interface.FontAwesomeIcon.Cog,
            IconOffset = new Vector2(2f, 1f),
            Click = _ => plugin.OpenSettings(),
            ShowTooltip = () => ImGui.SetTooltip("Settings"),
        });
    }

    /// <summary>Saves the pages' size (once, when leaving a page or closing), so it survives a restart.</summary>
    private void StorePageSize()
    {
        if (MathF.Abs(Config.MainPageWidth - pageSize.X) < 1f && MathF.Abs(Config.MainPageHeight - pageSize.Y) < 1f)
            return;
        Config.MainPageWidth = pageSize.X;
        Config.MainPageHeight = pageSize.Y;
        Config.Save();
    }

    /// <summary>
    /// The game strip steps aside while the floating shot HUD is up during a game (its hole card shows the same status
    /// and carries the Scorecard and "..." buttons), and once the round is complete (the results card has it all:
    /// the score, the scorecard, Retry and Courses). Not closed, just not drawn.
    /// </summary>
    public override bool DrawConditions() =>
        !(page == Page.Game && plugin.Course.Game is { } game &&
          (game.State == GameState.Finished || plugin.ShotWindow.CardVisible));

    public override void OnClose()
    {
        StorePageSize();

        // Closing the window on the editor page ends a test started there (not a game).
        if (editorPageShown || page == Page.Editor)
            OnEditorLeft();
        editorPageShown = false;

        // Closing it on the game page ends the game (playing or finished), unless the results card is still up (its
        // buttons decide).
        if (page == Page.Game && plugin.Course.Game != null && !plugin.ResultsWindow.IsOpen)
        {
            plugin.Course.QuitGame();
            page = Page.Play;
        }
    }

    /// <summary>
    /// Ends the game and closes the game window: the results card's or the hole card's "x" (or Esc). Nothing comes
    /// back on screen; /golf opens the course list.
    /// </summary>
    internal void EndGame()
    {
        plugin.Course.QuitGame();
        confirmQuit = false;
        page = Page.Play;
        IsOpen = false;
    }

    /// <summary>The editor page was drawn last frame (to notice it being left, whichever button did it).</summary>
    private bool editorPageShown;

    private Configuration Config => plugin.Configuration;
    private Ball Ball => plugin.Ball;

    /// <summary>The course editor page is showing (the overlay then shows every hole and more detail).</summary>
    public bool EditorVisible => IsOpen && page == Page.Editor && plugin.Course.Game == null;

    public override void OnOpen()
    {
        // While a game runs, /golf goes straight to it.
        if (plugin.Course.Game != null)
            page = Page.Game;
        else if (page == Page.Game)
            page = Page.Play;
        foldOtherZones = true;
    }

    /// <summary>
    /// Pushes the plugin's colours (popped in <see cref="PostDraw"/>). The compact game page gets the height of its
    /// content; the other pages get back their own (resizable) size.
    /// </summary>
    public override void PreDraw()
    {
        // Colours only: style vars can't be pushed here (see Ui.PushSkin); Dalamud always pairs PreDraw with PostDraw.
        skin?.Dispose(); // never happens when paired; guards against a push left over from an exception
        skin = Ui.PushSkin();

        compactGame = page == Page.Game && plugin.Course.Game is { State: not GameState.Finished } && plugin.ShotWindow.IsOpen;
        if (compactGame)
        {
            // Width stays the player's; the height is set every frame to what the content took last frame.
            Flags &= ~ImGuiWindowFlags.AlwaysAutoResize;
            Flags |= ImGuiWindowFlags.NoScrollbar;
            SizeConstraints = CompactConstraints;
            Size = new Vector2(pageSize.X, compactHeight > 0 ? compactHeight : pageSize.Y);
            SizeCondition = ImGuiCond.Always;
        }
        else if (page == Page.Play)
        {
            // The course list: its own width (narrow by default, the player's to resize); the height always fits
            // the list (it scrolls itself past 8 rows), measured at the end of the last frame.
            Flags &= ~ImGuiWindowFlags.AlwaysAutoResize;
            Flags |= ImGuiWindowFlags.NoScrollbar;
            // Never taller than the screen (big text): the window scrolls then. Wider with bigger text.
            var maxH = ImGuiHelpers.MainViewport.WorkSize.Y * 0.9f / ImGuiHelpers.GlobalScale;
            var h = MathF.Min(playHeight > 0f ? playHeight : playSize.Y, maxH);
            if (playHeight > maxH)
                Flags &= ~ImGuiWindowFlags.NoScrollbar;
            var minW = PlayConstraints.MinimumSize.X * plugin.Fonts.Scale;
            SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(minW, h), MaximumSize = new Vector2(float.MaxValue, h) };
            Size = sizedPlayList ? null : new Vector2(MathF.Max(playSize.X, minW), h);
            SizeCondition = ImGuiCond.Always;
        }
        else if (page == Page.Game)
        {
            // The course list and the game page (away from the ball, or the round over): the player's width, the
            // height of what's on it (the list scrolls itself past 8 rows), so no empty space under the scorecard.
            Flags |= ImGuiWindowFlags.AlwaysAutoResize;
            SizeConstraints = CompactConstraints;
            Size = new Vector2(pageSize.X, 0);
            SizeCondition = ImGuiCond.Always;
        }
        else
        {
            Flags &= ~(ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoScrollbar);
            var editor = page == Page.Editor;
            SizeConstraints = editor ? EditorConstraints : PageConstraints;
            Size = editor ? Vector2.Max(pageSize, EditorMinSize) : pageSize;
            SizeCondition = sizedCompact || sizedPlay || sizedPlayList || (editor && !sizedEditor) ? ImGuiCond.Always : ImGuiCond.FirstUseEver;
        }

        sizedEditor = page == Page.Editor && !compactGame;

        sizedCompact = compactGame;
        sizedPlay = page == Page.Game;
        sizedPlayList = page == Page.Play;
    }

    /// <summary>Pops the colours pushed in <see cref="PreDraw"/>.</summary>
    public override void PostDraw()
    {
        skin?.Dispose();
        skin = null;
    }

    public void ShowGame()
    {
        page = Page.Game;
        IsOpen = true;
    }

    /// <summary>The server info bar's click: closes the game page when it's showing, opens it otherwise.</summary>
    public void ToggleGame()
    {
        if (IsOpen && page == Page.Game)
            IsOpen = false;
        else
            ShowGame();
    }

    public override void Draw()
    {
        using var skinStyle = Ui.PushSkinStyle();
        Ui.TrackWindow();
        fileDialog.Draw();

        // Leaving the editor page (to the menu, or to a game) ends a test started there (a game is left alone).
        if (editorPageShown && page != Page.Editor)
            OnEditorLeft();
        else if (!editorPageShown && page == Page.Editor)
            OnEditorEntered();
        editorPageShown = page == Page.Editor;

        // Remember the page size (the compact game page only decides the width).
        {
            var size = ImGui.GetWindowSize() / ImGuiHelpers.GlobalScale;
            if (page == Page.Play)
                playSize = size;
            else if (compactGame || page == Page.Game)
                pageSize.X = size.X;
            else
                pageSize = size;
        }

        DrawTabs();
        if (page == Page.Game && plugin.Course.Game is { } running)
        {
            ImGui.TextColored(Ui.Accent, GameTitle());
            DrawGameControls(running);
        }

        switch (page)
        {
            case Page.Play:
                DrawPlayPage();
                break;
            case Page.Game:
                DrawGamePage();
                break;
            case Page.Editor:
                DrawEditorPage();
                break;
        }

        // The course list's window ends under its last button (see PreDraw).
        if (page == Page.Play)
        {
            var style = ImGui.GetStyle();
            playHeight = MathF.Ceiling((ImGui.GetCursorPosY() - style.ItemSpacing.Y + style.WindowPadding.Y) / ImGuiHelpers.GlobalScale);
        }

        // The compact game page's window ends under the scorecard (see PreDraw).
        if (compactGame && page == Page.Game)
        {
            var style = ImGui.GetStyle();
            var height = ImGui.GetCursorPosY() - style.ItemSpacing.Y + style.WindowPadding.Y;
            compactHeight = MathF.Ceiling(height / ImGuiHelpers.GlobalScale);
        }
    }

    /// <summary>
    /// The game page's title: the course name, plus "Hole 1/1 · Par 3 · E" only when the shot window (whose header
    /// shows them) is hidden: one place per fact.
    /// </summary>
    private string GameTitle()
    {
        if (plugin.Course.Game is not { } game)
            return "Game";
        return game.State == GameState.Finished || compactGame ? game.Course.Name : game.Course.Name + HudText.Separator + HudText.Status(game);
    }

    /// <summary>Which tab ImGui showed selected last frame (true = Editor).</summary>
    private bool editorTabShown;

    /// <summary>
    /// Play | Editor. The page decides the tab: when code moved to the other tab's page (Play this course from the
    /// editor, say), the tab follows; a click on a tab moves the page.
    /// </summary>
    private void DrawTabs()
    {
        using var bar = ImRaii.TabBar("##mainTabs");
        if (!bar.Success)
            return;

        var wantEditor = page == Page.Editor;
        var sync = wantEditor != editorTabShown; // the page changed by itself: select its tab, ignore last frame's
        using (var play = ImRaii.TabItem("Play", sync && !wantEditor ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None))
        {
            if (play.Success)
            {
                editorTabShown = false;
                if (!sync && wantEditor)
                    page = plugin.Course.Game != null ? Page.Game : Page.Play;
            }
        }

        using (var editor = ImRaii.TabItem("Editor", sync && wantEditor ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None))
        {
            if (editor.Success)
            {
                editorTabShown = true;
                if (!sync && !wantEditor)
                    page = Page.Editor;
            }
        }
    }
}

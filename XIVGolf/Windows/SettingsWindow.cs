using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using XIVGolf.Course;
using XIVGolf.Physics;

namespace XIVGolf.Windows;

/// <summary>
/// The window behind Dalamud's "Settings" button. Top tabs: Gameplay, Visuals, Audio, Accessibility and Debug. The
/// Debug tab holds only the "Debug mode" checkbox until it's on; then its inner tabs appear (shot, tools, surfaces,
/// physics, display, sounds, rules). The player tabs size the window to their content; Debug with its inner tabs
/// keeps a resizable window with a scrolling body.
/// </summary>
public sealed partial class SettingsWindow : Window
{
    /// <summary>One width for every slider and combo in this window (220 px, scaled), so the controls line up.</summary>
    private static float ItemWidth => Ui.Px(220f);

    private const float MinWidth = 470f;

    /// <summary>Player tabs: the width is kept, the height follows the content.</summary>
    private static readonly WindowSizeConstraints FitConstraints = new()
    {
        MinimumSize = new Vector2(MinWidth, 0),
        MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
    };

    /// <summary>Debug tab: freely resizable, the body scrolls.</summary>
    private static readonly WindowSizeConstraints ScrollConstraints = new()
    {
        MinimumSize = new Vector2(MinWidth, 360),
        MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
    };

    private readonly Plugin plugin;
    private readonly FileDialogManager fileDialog = new();

    /// <summary>The top tabs shown to every player, and the Debug tab's inner tabs (built once, not every frame).</summary>
    private readonly Tab[] playerTabs;

    private readonly Tab[] debugTabs;

    /// <summary>This frame sizes the window to its content (player tabs) instead of scrolling a fixed-height body.</summary>
    private bool fitHeight;

    /// <summary>The Debug tab was the open top tab last frame.</summary>
    private bool debugTabOpen;

    /// <summary>Window width (unscaled) last frame; 0 until the window has been drawn once.</summary>
    private float lastWidth;

    /// <summary>The plugin skin's colours, pushed in <see cref="PreDraw"/> and popped in <see cref="PostDraw"/>.</summary>
    private IDisposable? skin;

    /// <summary>Window height (unscaled) the Debug tab had last, restored when going back to it.</summary>
    private float debugHeight = 640f;

    /// <summary>Set while on player tabs, so the next Debug frame gets its own height back.</summary>
    private bool restoreDebugHeight;

    public SettingsWindow(Plugin plugin)
        : base("XIV Golf settings##XIVGolfSettings")
    {
        this.plugin = plugin;
        Size = new Vector2(560, 640);
        SizeCondition = ImGuiCond.FirstUseEver;
        BgAlpha = Ui.SolidBgAlpha;
        SizeConstraints = ScrollConstraints;

        playerTabs = new[]
        {
            new Tab("Gameplay", DrawGameplayTab, ResetGameplay),
            new Tab("Visuals", DrawVisualsTab, ResetVisuals),
            new Tab("Audio", DrawAudioTab, ResetAudio),
            new Tab("Accessibility", DrawAccessibilityTab, ResetAccessibility),
        };
        debugTabs = new[]
        {
            new Tab("Shot", DrawShotDebugTab),
            new Tab("Tools", DrawDebugToolsTab),
            new Tab("Surfaces", DrawSurfacesTab),
            new Tab("Physics", DrawPhysicsTab),
            new Tab("Display", DrawDisplayTab),
            new Tab("Sounds", DrawSoundsDebugTab),
            new Tab("Rules", DrawRulesTab),
        };
    }

    /// <summary>One tab: its label, the id of its scrolling body and what it draws.</summary>
    private sealed class Tab
    {
        public Tab(string label, Action draw, Action? reset = null)
        {
            Label = label;
            BodyId = "##tabBody" + label;
            Draw = draw;
            Reset = reset;
        }

        /// <summary>Puts the tab's options back to their defaults (player tabs), or null.</summary>
        public Action? Reset { get; }

        public string Label { get; }

        public string BodyId { get; }

        public Action Draw { get; }
    }

    private Configuration Config => plugin.Configuration;
    private Ball Ball => plugin.Ball;
    private CourseManager CourseMgr => plugin.Course;

    /// <summary>A <see cref="Ui.Slider"/> (width <see cref="ItemWidth"/>) with an optional "(?)" help marker after it.</summary>
    private static bool Slider(string label, ref float value, float min, float max, string format, string? help = null)
    {
        var changed = Ui.Slider(label, ref value, min, max, format);
        if (help != null)
            Ui.Help(help);
        return changed;
    }

    private void DrawBool(string label, bool value, Action<bool> set)
    {
        if (ImGui.Checkbox(label, ref value))
        {
            set(value);
            Config.Save();
        }
    }

    /// <summary>
    /// Player tabs: AlwaysAutoResize with the width set by us (so only the height follows the content). Debug tab:
    /// a normal resizable window, getting back the height it had the last time.
    /// </summary>
    public override void PreDraw()
    {
        // The plugin skin (colours only; style vars are pushed in Draw). Popped in PostDraw.
        skin?.Dispose();
        skin = Ui.PushSkin();

        // Until the first Draw we don't know the window's (saved) width, so the first frame is a normal window.
        fitHeight = lastWidth > 0 && !(Config.DebugMode && debugTabOpen);
        if (fitHeight)
        {
            Flags |= ImGuiWindowFlags.AlwaysAutoResize;
            SizeConstraints = FitConstraints;
            Size = new Vector2(lastWidth, 0); // 0 height: auto-fit on that axis only
            SizeCondition = ImGuiCond.Always;
            restoreDebugHeight = true;
            return;
        }

        Flags &= ~ImGuiWindowFlags.AlwaysAutoResize;
        SizeConstraints = ScrollConstraints;
        if (restoreDebugHeight)
        {
            Size = new Vector2(lastWidth, debugHeight);
            SizeCondition = ImGuiCond.Always;
            restoreDebugHeight = false;
        }
        else if (lastWidth > 0)
        {
            Size = null; // let the user resize it
        }
    }

    public override void PostDraw()
    {
        skin?.Dispose();
        skin = null;
    }

    public override void Draw()
    {
        using var skinStyle = Ui.PushSkinStyle();
        Ui.TrackWindow();
        fileDialog.Draw();

        var scale = ImGuiHelpers.GlobalScale;
        var size = ImGui.GetWindowSize() / (scale > 0 ? scale : 1f);
        lastWidth = size.X;
        if (!fitHeight)
            debugHeight = size.Y;

        debugTabOpen = false;
        using (var tabs = ImRaii.TabBar("##settingsTabs"))
        {
            if (tabs.Success)
            {
                foreach (var t in playerTabs)
                    DrawTab(t);

                DrawDebugTab();
            }
        }
    }

    /// <summary>The Debug top tab: the Debug mode checkbox, and with it on, the inner tab bar.</summary>
    private void DrawDebugTab()
    {
        using var tab = ImRaii.TabItem("Debug");
        if (!tab.Success)
            return;

        debugTabOpen = true;
        var debug = Config.DebugMode;
        if (ImGui.Checkbox("Debug mode", ref debug))
        {
            Config.DebugMode = debug;
            Config.Save();
        }

        if (!Config.DebugMode)
            return;

        using var inner = ImRaii.TabBar("##debugTabs");
        if (!inner.Success)
            return;

        foreach (var t in debugTabs)
            DrawTab(t);
    }

    /// <summary>
    /// One tab. Player tabs draw straight into the auto-sized window; debug tabs scroll in their own region.
    /// </summary>
    private void DrawTab(Tab t)
    {
        using var tab = ImRaii.TabItem(t.Label);
        if (!tab.Success)
            return;

        if (fitHeight)
        {
            t.Draw();
            if (t.Reset is { } reset)
                DrawResetRow(t.Label, reset);
            return;
        }

        using var body = ImRaii.Child(t.BodyId, Vector2.Zero);
        if (body.Success)
            t.Draw();
    }
}

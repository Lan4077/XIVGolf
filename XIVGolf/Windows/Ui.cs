using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;

namespace XIVGolf.Windows;

/// <summary>Small helpers and conventions shared by the plugin's windows (colours live in <see cref="Palette"/>).</summary>
internal static class Ui
{
    public static readonly Vector4 Good = Palette.Good;
    public static readonly Vector4 Bad = Palette.Bad;
    public static readonly Vector4 Accent = Palette.Accent;
    public static readonly Vector4 Dim = Palette.Dim;

    /// <summary>
    /// A message as shown on screen: the player's own folder (with their Windows account name) becomes "~", so a
    /// screenshot or a stream doesn't give it away.
    /// </summary>
    public static string HidePath(string message)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return home.Length > 3 ? message.Replace(home, "~", StringComparison.OrdinalIgnoreCase) : message;
    }

    public static string Inv(FormattableString s) => FormattableString.Invariant(s);

    /// <summary>Aim within this many degrees of the pin counts as "on line" (shot window, aim guide, minimap).</summary>
    public const float OnLineDegrees = 2f;

    /// <summary>A size in pixels at 100% UI scale, scaled by Dalamud's global UI scale.</summary>
    public static float Px(float pixels) => pixels * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;

    /// <summary>Angle wrapped to [0, 360) (non-finite values give 0).</summary>
    public static float Wrap360(float degrees)
    {
        if (!float.IsFinite(degrees))
            return 0f;
        var d = degrees % 360f;
        if (d < 0f)
            d += 360f;
        return d >= 360f ? 0f : d; // a tiny negative angle rounds up to exactly 360
    }

    /// <summary>Angle wrapped to (-180, 180].</summary>
    public static float Wrap180(float degrees)
    {
        var d = Wrap360(degrees);
        return d > 180f ? d - 360f : d;
    }

    /// <summary>
    /// Draws the plugin's close cross (two lines, no font glyph) in the box <paramref name="min"/>..<paramref name="max"/>,
    /// with a soft highlight when hovered / held (round or a rounded square).
    /// </summary>
    public static void DrawCloseCross(ImDrawListPtr dl, Vector2 min, Vector2 max, bool hovered, bool held, bool round, float pad, Vector4? ink = null)
    {
        if (hovered || held)
        {
            var hl = ImGui.GetColorU32(new Vector4(1f, 1f, 1f, held ? (round ? 0.16f : 0.2f) : (round ? 0.09f : 0.12f)));
            if (round)
                dl.AddCircleFilled((min + max) * 0.5f, (max.X - min.X) * 0.5f, hl);
            else
                dl.AddRectFilled(min, max, hl, Px(4f));
        }

        var col = ImGui.GetColorU32(ink ?? (hovered ? Palette.TextWhite : Palette.Caption));
        var thick = Px(1.6f);
        dl.AddLine(min + new Vector2(pad, pad), max - new Vector2(pad, pad), col, thick);
        dl.AddLine(new Vector2(max.X - pad, min.Y + pad), new Vector2(min.X + pad, max.Y - pad), col, thick);
    }

    private static readonly string[] CompassNames = { "N", "NE", "E", "SE", "S", "SW", "W", "NW" };

    /// <summary>"N", "NE", ... for a compass bearing in degrees.</summary>
    public static string Compass(float bearing) => CompassNames[(int)MathF.Round(Wrap360(bearing) / 45f) % 8];

    /// <summary>A float slider 220 px wide (scaled) with an optional tooltip.</summary>
    public static bool Slider(string label, ref float value, float min, float max, string format, string? tooltip = null)
    {
        ImGui.SetNextItemWidth(Px(220f));
        var changed = ImGui.SliderFloat(label, ref value, min, max, format);
        if (tooltip != null && ImGui.IsItemHovered())
            ImGui.SetTooltip(tooltip);
        return changed;
    }

    // ------------------------------------------------------------------ shared HUD conventions

    /// <summary>Background opacity for text-heavy windows (settings, editor, scorecard), so the game UI doesn't show through.</summary>
    public const float SolidBgAlpha = 0.94f;

    /// <summary>
    /// A distance in yalms, always written the same way. By default as golf games do: whole yalms ("64 y"), with one
    /// decimal only under 10 y where it matters (putting, "4.2 y"). <paramref name="decimals"/> 0 or more forces it.
    /// </summary>
    public static string Yalms(float value, int decimals = -1)
    {
        if (decimals < 0)
            decimals = MathF.Abs(value) < 9.95f ? 1 : 0;
        return decimals == 0 ? Inv($"{value:F0} y") : Inv($"{value.ToString("F" + decimals, System.Globalization.CultureInfo.InvariantCulture)} y");
    }

    /// <summary>"1 hole", "3 holes".</summary>
    public static string Plural(int count, string singular, string? plural = null) =>
        count == 1 ? $"1 {singular}" : $"{count} {plural ?? singular + "s"}";

    /// <summary>Height differences smaller than this (y) read as "level": a ball resting on the ground sits a little above or below the cup.</summary>
    public const float LevelBand = 0.3f;

    /// <summary>Height difference to a target: "level", "1.2 y above", "3.4 y below" (never "-+0.0y").</summary>
    public static string HeightDiff(float dy) =>
        MathF.Abs(dy) < LevelBand ? "level" : dy > 0 ? $"{Yalms(dy)} above" : $"{Yalms(-dy)} below";

    /// <summary>Smallest height of anything you click, at 100% UI scale (Fitts's law; XAG 114).</summary>
    public const float MinTargetPx = 24f;

    /// <summary>
    /// A compact button for secondary actions. It used to be ImGui's SmallButton (16 px tall, too small to hit
    /// reliably); now it is a normal button, as tall as every other click target (<see cref="MinTargetPx"/>).
    /// </summary>
    public static bool SmallButton(string label) => ImGui.Button(label);

    /// <summary>A small "(?)" after the previous item that shows <paramref name="text"/> on hover.</summary>
    public static void Help(string text)
    {
        ImGui.SameLine();
        ImGui.TextDisabled("(?)");
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(text);
    }

    private static readonly Vector4 DangerColor = new(0.55f, 0.16f, 0.14f, 1f);
    private static readonly Vector4 DangerHover = new(0.72f, 0.22f, 0.18f, 1f);
    private static readonly Vector4 DangerActive = new(0.85f, 0.28f, 0.22f, 1f);

    /// <summary>Room for the small cross at the start of a danger button (unscaled).</summary>
    private const float DangerMarkSlot = 11f;

    /// <summary>
    /// A button for destructive actions (delete, restart, quit, discard): dark red with a small cross before its text,
    /// so it stands apart from the amber "costs strokes" buttons by shape too, not only by colour.
    /// </summary>
    public static bool DangerButton(string label, Vector2 size = default, bool small = false)
    {
        _ = small; // SmallButton is a normal button now (see SmallButton): one size of target
        var text = label.Split("##")[0];
        var slot = Px(DangerMarkSlot);
        if (size.X == 0f)
            size.X = DangerButtonWidth(label);

        bool clicked;
        using (ImRaii.PushColor(ImGuiCol.Button, DangerColor).Push(ImGuiCol.ButtonHovered, DangerHover).Push(ImGuiCol.ButtonActive, DangerActive))
            clicked = ImGui.Button("##danger" + label, size);

        // The text centred in the space after the mark, the mark just before the text.
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        var ts = ImGui.CalcTextSize(text);
        var textX = MathF.Round(min.X + slot + MathF.Max(0f, (max.X - min.X - slot - ts.X) / 2f));
        var textY = min.Y + ((max.Y - min.Y - ts.Y) / 2f);
        var dl = ImGui.GetWindowDrawList();
        var col = ImGui.GetColorU32(ImGuiCol.Text);
        dl.AddText(new Vector2(textX, textY), col, text);
        var c = new Vector2(textX - Px(7f), min.Y + ((max.Y - min.Y) / 2f));
        var r = Px(3f);
        dl.AddLine(c - new Vector2(r, r), c + new Vector2(r, r), col, Px(1.5f));
        dl.AddLine(c + new Vector2(-r, r), c + new Vector2(r, -r), col, Px(1.5f));
        return clicked;
    }

    /// <summary>The width <see cref="DangerButton"/> takes for <paramref name="label"/> at its natural size.</summary>
    public static float DangerButtonWidth(string label) => ButtonWidth(label) + Px(DangerMarkSlot);

    // ------------------------------------------------------------------ colour rule
    // Gold = selected / active, amber = costs strokes, red = destructive or warning only. Pushed explicitly so they
    // don't depend on the user's Dalamud theme (whose accent may itself be red).

    private static readonly Vector4 AmberBg = new(0.54f, 0.35f, 0.07f, 1f); // cream text on it: 4.5:1 or more
    private static readonly Vector4 AmberHover = new(0.62f, 0.41f, 0.09f, 1f);
    private static readonly Vector4 AmberActive = new(0.68f, 0.45f, 0.10f, 1f);

    /// <summary>
    /// A button drawn as "selected" (gold with dark text) when <paramref name="selected"/>, normal otherwise
    /// (<paramref name="small"/>: a SmallButton, <paramref name="size"/> ignored).
    /// </summary>
    /// <param name="notchOn">The colour behind the button, for its pennant notch (default: the window's background).</param>
    public static bool SelectableButton(string label, bool selected, Vector2 size = default, bool small = false, Vector4? notchOn = null)
    {
        if (!selected)
            return small ? SmallButton(label) : ImGui.Button(label, size);
        bool clicked;
        using (ImRaii.PushColor(ImGuiCol.Button, Palette.Gold)
                   .Push(ImGuiCol.ButtonHovered, Palette.GoldHover)
                   .Push(ImGuiCol.ButtonActive, Palette.GoldActive)
                   .Push(ImGuiCol.Text, Palette.InkOnGold))
            clicked = small ? SmallButton(label) : ImGui.Button(label, size);
        Notch(ImGui.GetWindowDrawList(), ImGui.GetItemRectMin(), ImGui.GetItemRectMax(), notchOn);
        return clicked;
    }

    /// <summary>
    /// The plugin's one signature shape: a pennant's swallow-tail notch cut into the right edge of a gold (selected /
    /// primary) button. Drawn by this helper only, so it's identical everywhere.
    /// </summary>
    public static void Notch(ImDrawListPtr dl, Vector2 min, Vector2 max, Vector4? background = null)
    {
        var h = max.Y - min.Y;
        var depth = MathF.Min(Px(7f), h * 0.22f);
        var mid = (min.Y + max.Y) * 0.5f;
        var bg = background ?? Palette.Book;
        dl.AddTriangleFilled(new Vector2(max.X + 1f, mid - (depth * 1.15f)), new Vector2(max.X + 1f, mid + (depth * 1.15f)), new Vector2(max.X - depth, mid), ImGui.GetColorU32(bg));
    }

    /// <summary>A small pennant (a section header's mark) with its hoist's top at <paramref name="topLeft"/>.</summary>
    public static void Pennant(ImDrawListPtr dl, Vector2 topLeft, float height, Vector4 color)
    {
        var col = ImGui.GetColorU32(color);
        var w = height * 0.8f;
        dl.AddTriangleFilled(topLeft, new Vector2(topLeft.X + w, topLeft.Y + (height * 0.5f)), new Vector2(topLeft.X, topLeft.Y + height), col);
    }

    /// <summary>
    /// A button for actions that cost strokes (drop, go back with a penalty): amber, not red. <paramref name="quiet"/>:
    /// a plain button that turns amber only under the mouse, for one that stays in view but is rarely wanted (the shot
    /// window's Drop: on screen at every shot, needed only for a stuck ball); its "(+2)" still says it costs.
    /// </summary>
    public static bool CostButton(string label, Vector2 size = default, bool small = false, bool quiet = false)
    {
        using var c1 = ImRaii.PushColor(ImGuiCol.Button, AmberBg, !quiet);
        using var c2 = ImRaii.PushColor(ImGuiCol.ButtonHovered, AmberHover);
        using var c3 = ImRaii.PushColor(ImGuiCol.ButtonActive, AmberActive);
        return small ? SmallButton(label) : ImGui.Button(label, size);
    }

    /// <summary>
    /// Selection colours for Selectable rows / headers (a subtle gold tint instead of the theme's accent).
    /// Use: <c>using (Ui.PushSelectionColors()) ImGui.Selectable(...);</c>
    /// </summary>
    public static IDisposable PushSelectionColors()
    {
        return ImRaii.PushColor(ImGuiCol.Header, Palette.WithAlpha(Palette.Gold, 0.35f))
            .Push(ImGuiCol.HeaderHovered, Palette.WithAlpha(Palette.Gold, 0.25f))
            .Push(ImGuiCol.HeaderActive, Palette.WithAlpha(Palette.Gold, 0.45f));
    }

    /// <summary>A section heading in the plugin's gold, with a subtle grey rule under it (not the theme's separator colour).</summary>
    public static void Section(string title)
    {
        // Rhythm: a group starts with air above it (no rule line); the pennant marks the header.
        ImGui.Dummy(new Vector2(0f, Px(6f)));
        var p = ImGui.GetCursorScreenPos();
        var h = ImGui.GetTextLineHeight();
        Pennant(ImGui.GetWindowDrawList(), p + new Vector2(0f, h * 0.18f), h * 0.62f, Palette.Gold);
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + (h * 0.75f));
        ImGui.TextColored(Accent, title);
        ImGui.Dummy(new Vector2(0f, Px(2f)));
    }

    // ------------------------------------------------------------------ plugin skin

    /// <summary>
    /// The plugin's own colours, pushed around every plugin window (Window.PreDraw / PostDraw) so it looks the same
    /// whatever the user's Dalamud theme is: neutral dark frames and buttons, gold for grabs, checkmarks, active tabs
    /// and selection, a subtle grey for separators. Colours only: style VARS must not be pushed in PreDraw (Dalamud
    /// pops its own window-alpha var between our PreDraw and PostDraw, which would unbalance the var stack) — push
    /// rounding etc. inside Draw instead, see <see cref="PushSkinStyle"/>.
    /// </summary>
    public static IDisposable PushSkin()
    {
        var gold = Palette.Gold;
        var goldBright = Palette.GoldBright;
        return ImRaii.PushColor(ImGuiCol.WindowBg, Palette.Book)
            .Push(ImGuiCol.ChildBg, new Vector4(0f, 0f, 0f, 0f))
            .Push(ImGuiCol.PopupBg, new Vector4(0.085f, 0.096f, 0.08f, 0.98f))
            .Push(ImGuiCol.Text, Palette.BookText)
            .Push(ImGuiCol.FrameBg, new Vector4(0.165f, 0.185f, 0.155f, 0.95f))
            .Push(ImGuiCol.FrameBgHovered, new Vector4(0.215f, 0.235f, 0.20f, 1f))
            .Push(ImGuiCol.FrameBgActive, new Vector4(0.26f, 0.28f, 0.24f, 1f))
            .Push(ImGuiCol.Button, new Vector4(0.20f, 0.22f, 0.19f, 1f))
            .Push(ImGuiCol.ButtonHovered, new Vector4(0.27f, 0.29f, 0.25f, 1f))
            .Push(ImGuiCol.ButtonActive, new Vector4(0.34f, 0.36f, 0.31f, 1f))
            .Push(ImGuiCol.SliderGrab, gold)
            .Push(ImGuiCol.SliderGrabActive, goldBright)
            .Push(ImGuiCol.CheckMark, goldBright)
            .Push(ImGuiCol.Header, Palette.WithAlpha(gold, 0.30f))
            .Push(ImGuiCol.HeaderHovered, Palette.WithAlpha(gold, 0.22f))
            .Push(ImGuiCol.HeaderActive, Palette.WithAlpha(gold, 0.40f))
            .Push(ImGuiCol.Separator, Palette.Rule)
            .Push(ImGuiCol.SeparatorHovered, Palette.WithAlpha(gold, 0.6f))
            .Push(ImGuiCol.SeparatorActive, gold)
            // Tabs are the book's index tabs: the open one is paper with dark ink... ImGui keeps one text colour for
            // all tabs, so the open tab is a pale gold that the cream text still reads on.
            .Push(ImGuiCol.Tab, new Vector4(0.16f, 0.18f, 0.15f, 1f))
            .Push(ImGuiCol.TabHovered, new Vector4(0.27f, 0.29f, 0.25f, 1f))
            .Push(ImGuiCol.TabActive, new Vector4(0.44f, 0.36f, 0.12f, 1f))
            .Push(ImGuiCol.TabUnfocused, new Vector4(0.14f, 0.16f, 0.13f, 1f))
            .Push(ImGuiCol.TabUnfocusedActive, new Vector4(0.36f, 0.30f, 0.10f, 1f))
            .Push(ImGuiCol.TitleBg, new Vector4(0.075f, 0.085f, 0.07f, 1f))
            .Push(ImGuiCol.TitleBgActive, new Vector4(0.10f, 0.115f, 0.09f, 1f))
            .Push(ImGuiCol.TitleBgCollapsed, new Vector4(0.075f, 0.085f, 0.07f, 0.8f))
            .Push(ImGuiCol.ResizeGrip, Palette.WithAlpha(gold, 0.20f))
            .Push(ImGuiCol.ResizeGripHovered, Palette.WithAlpha(gold, 0.55f))
            .Push(ImGuiCol.ResizeGripActive, gold)
            .Push(ImGuiCol.TextSelectedBg, Palette.WithAlpha(gold, 0.35f))
            .Push(ImGuiCol.ScrollbarGrab, new Vector4(0.32f, 0.32f, 0.35f, 1f))
            .Push(ImGuiCol.ScrollbarGrabHovered, new Vector4(0.42f, 0.42f, 0.45f, 1f))
            .Push(ImGuiCol.ScrollbarGrabActive, gold)
            .Push(ImGuiCol.TableHeaderBg, Palette.TableHeader)
            .Push(ImGuiCol.TextDisabled, Palette.TextDisabled)
            .Push(ImGuiCol.Border, new Vector4(0.42f, 0.42f, 0.33f, 0.45f));
    }

    /// <summary>
    /// Rounded frames / grabs for the plugin's look, and frames (buttons, checkboxes, fields) at least
    /// <see cref="MinTargetPx"/> tall. Push inside <c>Draw()</c> (not PreDraw), dispose at its end.
    /// </summary>
    /// <summary>
    /// Greys out what's inside when <paramref name="disabled"/>, and says why on hover: a disabled control always has
    /// its reason (one tooltip for the whole group). Use: <c>using (Ui.DisabledWhy(!on, "Turn on X first.")) { ... }</c>
    /// </summary>
    public static DisabledReason DisabledWhy(bool disabled, string reason) => new(disabled, reason);

    /// <summary>See <see cref="DisabledWhy"/>: a group that is disabled with a reason.</summary>
    public readonly struct DisabledReason : IDisposable
    {
        private readonly bool disabled;
        private readonly string reason;

        public DisabledReason(bool disabled, string reason)
        {
            this.disabled = disabled;
            this.reason = reason;
            if (disabled)
                ImGui.BeginDisabled();
            ImGui.BeginGroup();
        }

        public void Dispose()
        {
            ImGui.EndGroup();
            if (!disabled)
                return;
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(reason);
        }
    }

    public static IDisposable PushSkinStyle()
    {
        var pad = ImGui.GetStyle().FramePadding;
        pad.Y = MathF.Max(pad.Y, MathF.Ceiling((Px(MinTargetPx) - ImGui.GetFontSize()) / 2f));
        // Small corners: the notch is the shape that stands out, not the rounding.
        return ImRaii.PushStyle(ImGuiStyleVar.FrameRounding, 2f)
            .Push(ImGuiStyleVar.GrabRounding, 2f)
            .Push(ImGuiStyleVar.GrabMinSize, Px(6f)) // a slim gold handle: the value text centred on the slider stays readable
            .Push(ImGuiStyleVar.PopupRounding, 3f)
            .Push(ImGuiStyleVar.TabRounding, 3f)
            .Push(ImGuiStyleVar.FramePadding, pad);
    }

    private static readonly System.Collections.Generic.List<(Vector2 Min, Vector2 Max, int Frame)> windowRects = new();

    /// <summary>
    /// Records the current window's screen rectangle for this frame (call inside a plugin window's Draw). The overlay
    /// keeps its off-screen arrows out from under these.
    /// </summary>
    public static void TrackWindow()
    {
        var frame = ImGui.GetFrameCount();
        windowRects.RemoveAll(r => frame - r.Frame > 1);
        var pos = ImGui.GetWindowPos();
        windowRects.Add((pos, pos + ImGui.GetWindowSize(), frame));
    }

    /// <summary>Whether the screen rectangle <paramref name="min"/>..<paramref name="max"/> overlaps a plugin window drawn this frame or the last.</summary>
    public static bool OverlapsWindow(Vector2 min, Vector2 max)
    {
        var frame = ImGui.GetFrameCount();
        foreach (var r in windowRects)
        {
            if (frame - r.Frame <= 1 && min.X < r.Max.X && max.X > r.Min.X && min.Y < r.Max.Y && max.Y > r.Min.Y)
                return true;
        }

        return false;
    }

    /// <summary>Moves the cursor so the next <paramref name="width"/> pixels end at the right edge of the window.</summary>
    public static void AlignRight(float width)
    {
        var avail = ImGui.GetContentRegionAvail().X;
        if (avail > width)
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + avail - width);
    }

    /// <summary><paramref name="text"/> in the current font, cut to "..." when it is wider than <paramref name="maxWidth"/>.</summary>
    public static string Fit(string text, float maxWidth)
    {
        if (ImGui.CalcTextSize(text).X <= maxWidth)
            return text;
        for (var n = text.Length - 1; n > 0; n--)
        {
            var cut = text[..n].TrimEnd() + "...";
            if (ImGui.CalcTextSize(cut).X <= maxWidth)
                return cut;
        }

        return "...";
    }

    /// <summary>Width of a normal button with this label.</summary>
    public static float ButtonWidth(string label) =>
        ImGui.CalcTextSize(label.Split("##")[0]).X + (ImGui.GetStyle().FramePadding.X * 2);
}

using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace XIVGolf.Windows;

/// <summary>The launch angle row: the four club buttons and the fine-tune slider with its preset ticks.</summary>
public sealed partial class ShotWindow
{
    /// <summary>Quick launch-angle buttons ("clubs"): 0°, 15°, 30°, 50°.</summary>
    private static readonly (string Name, float Loft)[] LoftButtons = { ("PUTTER", 0f), ("DRIVER", 15f), ("IRON", 30f), ("WEDGE", 50f) };

    /// <summary>The club nearest to an angle (degrees): the clubs are the only angles there are.</summary>
    internal static float NearestClubLoft(float degrees)
    {
        var best = LoftButtons[0].Loft;
        foreach (var (_, loft) in LoftButtons)
        {
            if (MathF.Abs(degrees - loft) < MathF.Abs(degrees - best))
                best = loft;
        }

        return best;
    }

    /// <summary>The club buttons' ImGui IDs.</summary>
    private static readonly string[] LoftButtonIds = { "##loft0", "##loft1", "##loft2", "##loft3" };

    /// <summary>The club buttons' angle captions ("15°").</summary>
    private static readonly string[] LoftButtonAngles = Array.ConvertAll(LoftButtons, b => Ui.Inv($"{b.Loft:F0}°"));

    /// <summary>The fine-tune slider's range is 0..this (degrees); the preset ticks under it are placed on the same scale.</summary>
    private const float MaxLoft = 80f;

    /// <summary>A custom angle's number on the fine slider ("37°").</summary>
    private readonly TextCache<int> customLoftText = new(d => Ui.Inv($"{d}°"));

    /// <summary>The club buttons' name lines this frame (names may switch to "PUTTER").</summary>
    private readonly string[] loftButtonNames = new string[LoftButtons.Length];

    /// <summary>
    /// The four "club" buttons across the window (gold = the club in hand; for any other angle the nearest one gets a
    /// faint gold outline), and a thin slider under them with a small tick at each preset. The slider shows its angle
    /// only for a custom one: a club's angle is already on its button. (No separate side view of the arc: the
    /// genre shows the club and the meter, and the world arrow already shows the loft.)
    /// The first button is the putter: putter mode simply follows the angle (0°, however it was set, is the putter,
    /// and the button reads "PUTTER"); any angle above 0 puts it away.
    /// </summary>
    private void DrawAngle()
    {
        var scale = ImGuiHelpers.GlobalScale;
        var loft = Config.AimLoft;
        var putter = Input.PutterActive;
        var avail = ImGui.GetContentRegionAvail().X;
        var small = 4f * scale;
        var boxH = 42f * scale * Fonts.Scale; // the buttons grow with the text size (Accessibility)
        var count = LoftButtons.Length;
        var buttonW = MathF.Max(36f * scale, (avail - (small * (count - 1))) / count);

        var rowMin = ImGui.GetCursorScreenPos();

        // A custom angle selects no button; the nearest one then gets a faint gold outline as a hint.
        var anySelected = false;
        var nearest = 0;
        for (var k = 0; k < count; k++)
        {
            var diff = MathF.Abs(loft - LoftButtons[k].Loft);
            if (IsClubSelected(k, loft, putter))
                anySelected = true;
            if (diff < MathF.Abs(loft - LoftButtons[nearest].Loft))
                nearest = k;
        }

        // The buttons first; their two text lines are laid out here and drawn below, one push per font.
        Span<Vector2> namePos = stackalloc Vector2[count];
        Span<Vector2> anglePos = stackalloc Vector2[count];
        Span<uint> nameInk = stackalloc uint[count];
        Span<uint> angleInk = stackalloc uint[count];
        Span<bool> nameInCaption = stackalloc bool[count];

        var dl = ImGui.GetWindowDrawList();
        for (var i = 0; i < count; i++)
        {
            var (name, value) = LoftButtons[i];
            if (i > 0)
                ImGui.SameLine(0, small);

            var selected = IsClubSelected(i, loft, putter);
            if (Ui.SelectableButton(LoftButtonIds[i], selected, new Vector2(buttonW, boxH)))
                Input.SetLoft(value);

            if (i == 0 && putter)
                name = "PUTTER";

            // Two lines on the button: the name (AXIS 14, or 12 when it doesn't fit, e.g. "PUTTER" on a narrow
            // window) over the angle (AXIS 12).
            var min = ImGui.GetItemRectMin();
            var max = ImGui.GetItemRectMax();
            var angle = LoftButtonAngles[i];
            var captionName = TextSize(Fonts.Body, name).X > max.X - min.X - (6f * scale);
            var nameSize = TextSize(captionName ? Fonts.Caption : Fonts.Body, name);
            var angleSize = TextSize(Fonts.Caption, angle);
            var top = min.Y + ((max.Y - min.Y - nameSize.Y - angleSize.Y) / 2f);
            var cx = (min.X + max.X) / 2f;

            loftButtonNames[i] = name;
            nameInCaption[i] = captionName;
            nameInk[i] = selected ? ImGui.GetColorU32(DarkText) : ImGui.GetColorU32(ImGuiCol.Text);
            angleInk[i] = selected ? ImGui.GetColorU32(DarkText with { W = 0.85f }) : ImGui.GetColorU32(CaptionColor);
            namePos[i] = new Vector2(cx - (nameSize.X / 2f), top);
            anglePos[i] = new Vector2(cx - (angleSize.X / 2f), top + nameSize.Y);

            if (!anySelected && i == nearest)
                dl.AddRect(min, max, Col(1f, 0.82f, 0.2f, 0.4f), ImGui.GetStyle().FrameRounding, ImDrawFlags.None, 1.5f * scale);
        }

        using (Fonts.Body.Push())
        {
            for (var i = 0; i < count; i++)
            {
                if (!nameInCaption[i])
                    DrawTextInCurrentFont(dl, namePos[i], nameInk[i], loftButtonNames[i]);
            }
        }

        // The small button texts, in AXIS 12.
        using (Fonts.Caption.Push())
        {
            for (var i = 0; i < count; i++)
            {
                if (nameInCaption[i])
                    DrawTextInCurrentFont(dl, namePos[i], nameInk[i], loftButtonNames[i]);
                DrawTextInCurrentFont(dl, anglePos[i], angleInk[i], LoftButtonAngles[i]);
            }
        }
    }

    /// <summary>
    /// Whether club button <paramref name="index"/> is the one in hand: the putter (index 0) only in putter mode;
    /// the others when the angle matches theirs.
    /// </summary>
    private static bool IsClubSelected(int index, float loft, bool putter) =>
        index == 0 ? putter : !putter && MathF.Abs(loft - LoftButtons[index].Loft) < 0.5f;

    /// <summary>
    /// Small ticks just under the angle slider at the presets' angles (gold for the one in use), placed where the
    /// slider's grab centre sits for that value: ImGui keeps a fixed 2 px grab padding (not scaled) and a grab of GrabMinSize.
    /// </summary>
    private static void DrawPresetTicks(ImDrawListPtr dl, Vector2 min, Vector2 max, float loft, float scale)
    {
        const float grabPadding = 2f;
        var sliderSize = max.X - min.X - (grabPadding * 2f);
        if (sliderSize <= 0f)
            return;

        var grab = MathF.Min(ImGui.GetStyle().GrabMinSize, sliderSize);
        var usable = sliderSize - grab;
        var x0 = min.X + grabPadding + (grab / 2f);
        var faint = Col(1f, 1f, 1f, 0.3f);
        var gold = Col(1f, 0.82f, 0.2f, 0.95f);
        foreach (var (_, preset) in LoftButtons)
        {
            var x = MathF.Round(x0 + (usable * (preset / MaxLoft))) + 0.5f;
            var on = MathF.Abs(loft - preset) < 0.5f;
            dl.AddLine(new Vector2(x, max.Y + (1f * scale)), new Vector2(x, max.Y + ((on ? 5f : 4f) * scale)), on ? gold : faint, (on ? 1.5f : 1f) * scale);
        }
    }
}

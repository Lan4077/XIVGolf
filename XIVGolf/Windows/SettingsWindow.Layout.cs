using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;

namespace XIVGolf.Windows;

/// <summary>
/// The player tabs' layout: the option's name on the left, its control in a second column, and a quiet one-line note
/// under the control saying what it does. "(?)" is kept only for extra detail, never for the meaning.
/// </summary>
public sealed partial class SettingsWindow
{
    /// <summary>Width of the label column (unscaled).</summary>
    private const float LabelColumn = 170f;

    /// <summary>How far a row's label sits in from the window's edge (unscaled).</summary>
    private const float RowIndent = 16f;

    /// <summary>Where the current row's control column starts (window coordinates), set by <see cref="Label"/>.</summary>
    private float controlX;

    /// <summary>Starts a row: the label on the left (indented with its section), then the cursor at the control column on the same line.</summary>
    private void Label(string label)
    {
        // The control column doesn't move with indentation: only the label is indented. Rows sit a step in from the
        // window edge, under their section's title rather than its pennant.
        controlX = ImGui.GetStyle().WindowPadding.X + Ui.Px(RowIndent + LabelColumn);
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + Ui.Px(RowIndent));
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(label);

        // Not SameLine(controlX): inside a group (a greyed-out block, Ui.DisabledWhy) that would add the group's
        // indent and push the control right of the column.
        ImGui.SameLine();
        ImGui.SetCursorPosX(controlX);
    }

    /// <summary>The row's note, under its control (wrapped to the window, in the caption grey).</summary>
    private void Note(string text)
    {
        if (string.IsNullOrEmpty(text))
            return; // a setting its name already explains has no note
        ImGui.SetCursorPosX(controlX);
        using (ImRaii.PushColor(ImGuiCol.Text, Palette.Caption))
        {
            ImGui.PushTextWrapPos(0f);
            ImGui.TextUnformatted(text);
            ImGui.PopTextWrapPos();
        }

        ImGui.Dummy(new Vector2(0, Ui.Px(2f)));
    }

    /// <summary>A note on the same line as a checkbox (short notes only; it wraps under itself if the window is narrow).</summary>
    private static void InlineNote(string text)
    {
        if (string.IsNullOrEmpty(text))
            return;
        ImGui.SameLine();
        using (ImRaii.PushColor(ImGuiCol.Text, Palette.Caption))
        {
            ImGui.PushTextWrapPos(0f);
            ImGui.TextUnformatted(text);
            ImGui.PopTextWrapPos();
        }
    }

    /// <summary>A labelled checkbox row with its note on the same line. Returns true when changed (the caller saves).</summary>
    private bool CheckRow(string label, string id, ref bool value, string note)
    {
        Label(label);
        var changed = ImGui.Checkbox("##" + id, ref value);
        InlineNote(note);
        return changed;
    }

    /// <summary>A labelled slider row with its note under it. The caller saves.</summary>
    private bool SliderRow(string label, string id, ref float value, float min, float max, string format, string note)
    {
        Label(label);
        ImGui.SetNextItemWidth(ItemWidth);
        var changed = ImGui.SliderFloat("##" + id, ref value, min, max, format);
        Note(note);
        return changed;
    }

    /// <summary>
    /// A row of choice buttons (the chosen one gold), as wide as the slider column together. Returns the index clicked
    /// this frame, or -1. <paramref name="selected"/> may be past the end (nothing gold).
    /// </summary>
    private static int Choice(string id, string[] options, int selected, int clickable = int.MaxValue)
    {
        var clicked = -1;
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var width = MathF.Max(Ui.Px(64f), (ItemWidth + Ui.Px(110f) - (spacing * (options.Length - 1))) / options.Length);
        for (var i = 0; i < options.Length; i++)
        {
            if (i > 0)
                ImGui.SameLine();
            using (ImRaii.Disabled(i >= clickable && i != selected))
            {
                if (Ui.SelectableButton($"{options[i]}##{id}{i}", i == selected, new Vector2(width, 0)) && i != selected)
                    clicked = i;
            }
        }

        return clicked;
    }
}

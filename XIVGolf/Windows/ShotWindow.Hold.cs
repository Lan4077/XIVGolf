using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace XIVGolf.Windows;

/// <summary>The big hold button under the pad: one instruction per step, step pips, or why you can't hit.</summary>
public sealed partial class ShotWindow
{
    /// <summary>The hold button in the spin phase: gold with dark text (the same gold as selected buttons).</summary>
    private static readonly Vector4 SpinButton = new(0.78f, 0.62f, 0.16f, 1f);
    private static readonly Vector4 SpinButtonHovered = new(0.88f, 0.72f, 0.24f, 1f);
    private static readonly Vector4 SpinButtonActive = new(0.95f, 0.80f, 0.30f, 1f);

    private static readonly char[] ReasonSeparators = { '.', ':' };

    private readonly TextCache<float> walkUpText = new(d => "WALK UP TO THE BALL" + HudText.Separator + Ui.Yalms(d));

    // The last "can't hit" reason, split (it rarely changes).
    private string? splitReason;
    private string splitReasonHead = string.Empty;
    private string? splitReasonDetail;

    /// <summary>
    /// The big hold button with one instruction for the current step: HOLD FOR POWER → RELEASE TO SET POWER →
    /// HOLD FOR SPIN → RELEASE TO HIT (gold in the spin step), with two step pips. Disabled with the reason
    /// ("WALK UP TO THE BALL · 4.2 y") when you can't hit, and just "..." while the ball moves.
    /// Returns whether it's being held.
    /// </summary>
    private bool DrawHoldButton(Plugin.AddressInfo address)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var canHit = address.CanHit;
        var (label, step, detail) = HoldState(address);
        var gold = canHit && step == 2;

        bool active;
        using (ImRaii.Disabled(!canHit))
        {
            // The label is drawn over the button, so the button itself has only its ID: "###shotHold" stays the same
            // whatever the text, and a hold in progress isn't lost when the text changes.
            // Floating: a pill under the gauge, the same width, tucked close to its foot. Panel: full width.
            var size = new Vector2(ImGui.GetContentRegionAvail().X, 44f * scale);
            if (floating && gaugeWidth > 0f)
            {
                ImGui.SetCursorScreenPos(new Vector2(gaugeLeft, ImGui.GetCursorScreenPos().Y - (ImGui.GetStyle().ItemSpacing.Y * 0.5f)));
                size = new Vector2(gaugeWidth, 40f * scale);
            }

            using (ImRaii.PushColor(ImGuiCol.Button, SpinButton, gold)
                       .Push(ImGuiCol.ButtonHovered, SpinButtonHovered, gold)
                       .Push(ImGuiCol.ButtonActive, SpinButtonActive, gold))
            using (ImRaii.PushStyle(ImGuiStyleVar.FrameRounding, size.Y / 2f, floating))
            {
                ImGui.Button("###shotHold", size);
            }

            active = ImGui.IsItemActive();

            // GetColorU32 applies the style alpha, so the label fades with the disabled button.
            var min = ImGui.GetItemRectMin();
            var max = ImGui.GetItemRectMax();
            var ink = gold ? ImGui.GetColorU32(DarkText) : ballMoving ? ImGui.GetColorU32(ImGuiCol.TextDisabled) : ImGui.GetColorU32(ImGuiCol.Text);
            var inkSoft = gold ? ImGui.GetColorU32(DarkText with { W = 0.45f }) : ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.35f));
            var dl = ImGui.GetWindowDrawList();
            var midY = (min.Y + max.Y) / 2f;

            // Step pips on the left: filled = current, faded = done, ring = still to come.
            var pipsW = 0f;
            if (step > 0)
            {
                var r = 3.5f * scale;
                var x0 = min.X + (14f * scale);
                var x1 = x0 + (11f * scale);
                if (step == 1)
                {
                    dl.AddCircleFilled(new Vector2(x0, midY), r, ink);
                    dl.AddCircle(new Vector2(x1, midY), r, inkSoft, 0, 1.2f * scale);
                }
                else
                {
                    dl.AddCircleFilled(new Vector2(x0, midY), r, inkSoft);
                    dl.AddCircleFilled(new Vector2(x1, midY), r, ink);
                }

                pipsW = 30f * scale;
            }

            // The label, centred, in the largest AXIS size that fits.
            var room = max.X - min.X - (2f * MathF.Max(pipsW, ImGui.GetStyle().FramePadding.X));
            var font = Fonts.BodyLarge;
            var textSize = TextSize(font, label);
            if (textSize.X > room)
            {
                font = Fonts.Body;
                textSize = TextSize(font, label);
                if (textSize.X > room)
                {
                    font = Fonts.Caption;
                    textSize = TextSize(font, label);
                }
            }

            DrawText(dl, font, new Vector2(((min.X + max.X) / 2f) - (textSize.X / 2f), midY - (textSize.Y / 2f)), ink, label);
        }

        if (detail != null)
        {
            using (Fonts.Caption.Push())
                ImGui.TextColoredWrapped(CaptionColor, detail);
        }

        return active;
    }

    /// <summary>
    /// The hold button's one instruction for the current state, its step (1 = power, 2 = spin, 0 = no pips) and, when
    /// you can't hit, any rest of the reason (shown small under the button).
    /// </summary>
    private (string Label, int Step, string? Detail) HoldState(Plugin.AddressInfo address)
    {
        if (ballMoving)
            return ("...", 0, null);

        if (!address.CanHit)
        {
            if (address.BallReady && address.Distance > Config.Shot.AddressDistance)
                return (walkUpText.Get(address.Distance), 0, null);

            SplitReason(address.Reason);
            return (splitReasonHead, 0, splitReasonDetail);
        }

        var click = Config.Shot.ClickToToggle;
        if (Input.HoldingSpin)
            return (click ? "CLICK TO HIT" : "RELEASE TO HIT", 2, null);
        if (Input.PowerLocked)
            return (click ? "CLICK FOR SPIN" : "HOLD FOR SPIN", 2, null);
        if (Input.HoldingPower)
            return (click ? "CLICK TO SET POWER" : "RELEASE TO SET POWER", 1, null);
        return (click ? "CLICK FOR POWER" : "HOLD FOR POWER", 1, null);
    }

    /// <summary>
    /// "The ball is lying in a hazard. Place it again..." → head "THE BALL IS LYING IN A HAZARD" (upper case),
    /// detail "Place it again...". Kept until the reason changes.
    /// </summary>
    private void SplitReason(string reason)
    {
        if (splitReason != null && splitReason == reason)
            return;

        splitReason = reason;
        splitReasonDetail = null;
        if (string.IsNullOrWhiteSpace(reason))
        {
            splitReasonHead = "CAN'T HIT NOW";
            return;
        }

        var i = reason.IndexOfAny(ReasonSeparators);
        if (i < 0)
        {
            splitReasonHead = reason.Trim().ToUpperInvariant();
            return;
        }

        splitReasonHead = reason[..i].Trim().ToUpperInvariant();
        var rest = reason[(i + 1)..].Trim();
        if (rest.Length > 0)
            splitReasonDetail = char.ToUpperInvariant(rest[0]) + rest[1..];
    }
}

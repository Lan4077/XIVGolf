using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using XIVGolf.Feedback;

namespace XIVGolf.Windows;

/// <summary>The Accessibility tab, and "Reset this tab" at the end of every player tab.</summary>
public sealed partial class SettingsWindow
{

    /// <summary>The text size slider's value while it is dragged (the fonts are rebuilt only on release).</summary>
    private float? textScaleDrag;

    /// <summary>The tab whose reset waits for confirmation, if any.</summary>
    private string? confirmReset;

    private void DrawAccessibilityTab()
    {
        Ui.Section("Reading");
        var scale = (textScaleDrag ?? Config.TextScale) * 100f;
        Label("Text size");
        ImGui.SetNextItemWidth(ItemWidth);
        if (ImGui.SliderFloat("##textScale", ref scale, 100f, 200f, "%.0f%%"))
            textScaleDrag = MathF.Round(scale / 10f) / 10f;
        if (ImGui.IsItemDeactivatedAfterEdit() && textScaleDrag is { } done)
        {
            Config.TextScale = done;
            Config.Save();
        }

        if (!ImGui.IsItemActive())
            textScaleDrag = null;

        Ui.Section("Motion");
        var calm = Config.ReducedEffects;
        if (CheckRow("Reduced effects", "reducedEffects", ref calm, "Turns off pulsing and moving effects."))
        {
            Config.ReducedEffects = calm;
            Config.Save();
        }

        Ui.Section("Shot input");
        var s = Config.Shot;
        Label("Swing with");
        if (ImGui.RadioButton("Hold and release##inputHold", !s.ClickToToggle) && s.ClickToToggle)
        {
            s.ClickToToggle = false;
            Config.Save();
        }

        ImGui.SameLine();
        if (ImGui.RadioButton("Clicks##inputClick", s.ClickToToggle) && !s.ClickToToggle)
        {
            s.ClickToToggle = true;
            Config.Save();
        }

        Note(s.ClickToToggle ? "Click to start and stop instead of holding." : string.Empty);
    }

    /// <summary>
    /// "Reset this tab" at the end of a player tab. The first click asks, naming the outcome: "Reset Visuals" puts the
    /// tab's options back to their defaults, "Keep" leaves them.
    /// </summary>
    private void DrawResetRow(string tab, Action reset)
    {
        ImGui.Spacing();
        if (confirmReset != tab)
        {
            Label(string.Empty);
            if (ImGui.Button($"Reset this tab##reset{tab}"))
                confirmReset = tab;
            return;
        }

        Label("Back to defaults?");
        if (Ui.DangerButton($"Reset {tab}##resetYes{tab}"))
        {
            reset();
            Config.Save();
            confirmReset = null;
        }

        ImGui.SameLine();
        if (ImGui.Button($"Keep##resetNo{tab}"))
            confirmReset = null;
    }

    private void ResetGameplay() => Config.Emotes = new XIVGolf.Emotes.EmoteSettings();

    /// <summary>Debug → Shot's reset: shot aids, swing speed and the shot window's options.</summary>
    private void ResetShotSettings()
    {
        var d = new ShotSettings();
        var s = Config.Shot;
        (s.ShowArrow, s.CarryMarks, s.PinTick, s.CarryRing) = (d.ShowArrow, d.CarryMarks, d.PinTick, d.CarryRing);
        (s.PowerSweepSeconds, s.SpinSweepSeconds, s.SweepEdgeBoost) = (d.PowerSweepSeconds, d.SpinSweepSeconds, d.SweepEdgeBoost);
        (s.AutoShowWindow, s.AddressDistance) = (d.AutoShowWindow, d.AddressDistance);
        (s.SpinMode, s.FloatingHud) = (d.SpinMode, d.FloatingHud);
        aidsCustomOpen = swingCustomOpen = false;
    }

    private void ResetVisuals()
    {
        var d = new Configuration();
        Config.ShowTrail = d.ShowTrail;
        Config.ShowAimGuide = d.ShowAimGuide;
        Config.ShowMiniMapMarkers = d.ShowMiniMapMarkers;
        Config.GroundMarkContrast = d.GroundMarkContrast;
        Config.BallSkin = d.BallSkin;
        Config.ShowWindStreaks = d.ShowWindStreaks;
        Config.WindStreakDensity = d.WindStreakDensity;
        Config.ShowGreenGrid = d.ShowGreenGrid;
        if (Config.GolfSwings != d.GolfSwings)
        {
            Config.GolfSwings = d.GolfSwings;
            plugin.Swings.OnSettingChanged();
        }

        var f = Config.Feedback;
        var df = new FeedbackSettings();
        (f.ShowBanners, f.Style, f.AnnounceGoodShots, f.BannerScale, f.BannerHeight) = (df.ShowBanners, df.Style, df.AnnounceGoodShots, df.BannerScale, df.BannerHeight);
        (f.ShowBallArrow, f.BallArrowOnlyInRound, f.ShowPinArrow) = (df.ShowBallArrow, df.BallArrowOnlyInRound, df.ShowPinArrow);
    }

    /// <summary>Volume, pack and switches; the per-event sounds (Debug → Sounds) are kept.</summary>
    private void ResetAudio()
    {
        var s = Config.Feedback.Sounds;
        var d = new SoundSettings();
        (s.Enabled, s.MasterVolume, s.HitVolumeFollowsPower, s.Pack, s.VoiceVolume) = (d.Enabled, d.MasterVolume, d.HitVolumeFollowsPower, d.Pack, d.VoiceVolume);
    }

    private void ResetAccessibility()
    {
        Config.TextScale = 1f;
        Config.ReducedEffects = false;
        Config.Shot.ClickToToggle = false;
    }
}

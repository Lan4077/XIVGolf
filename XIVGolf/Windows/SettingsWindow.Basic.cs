using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Utility.Raii;

namespace XIVGolf.Windows;

/// <summary>Player settings: the Gameplay (shot window, emotes), Visuals (ball, wind, arrows, on-screen text) and Audio tabs.</summary>
public sealed partial class SettingsWindow
{
    /// <summary>Indent for options that only apply while the option above them is on (ImRaii.PushIndent scales it).</summary>
    private const float ChildIndent = 20f;

    private string emoteFilter = string.Empty;

    /// <summary>Emote row id -> icon id (Emote sheet), filled once on first use; 0 = no icon.</summary>
    private Dictionary<uint, uint>? emoteIcons;

    /// <summary>Emotes matching <see cref="emoteFilter"/>, and the filter text they were built for.</summary>
    private readonly List<XIVGolf.Emotes.EmotePlayer.EmoteInfo> emoteMatches = new();

    private string? emoteMatchesFilter;

    /// <summary>The individual aid switches / sweep sliders are shown (Custom picked, or the settings are already custom).</summary>
    private bool aidsCustomOpen;

    private bool swingCustomOpen;

    private static readonly string[] AidPresetNames = { "Arcade", "Classic", "Pure", "Custom" };
    private static readonly string[] SwingSpeedNames = { "Relaxed", "Normal", "Quick", "Custom" };

    private void DrawGameplayTab() => DrawEmoteSettings();

    /// <summary>Debug → Shot: the shot aids, swing speed and shot window options (sensible defaults for players).</summary>
    private void DrawShotDebugTab()
    {
        DrawShotAidSettings();
        ImGui.Spacing();
        DrawSwingSpeedSettings();
        ImGui.Spacing();
        DrawShotHudSettings();
        ImGui.Spacing();
        Label(string.Empty);
        if (ImGui.Button("Reset shot settings"))
        {
            ResetShotSettings();
            Config.Save();
        }
    }

    private void DrawVisualsTab()
    {
        DrawBallSettings();
        ImGui.Spacing();
        DrawSwingSettings();
        ImGui.Spacing();
        DrawWindDisplaySettings();
        ImGui.Spacing();
        DrawArrowSettings();
        ImGui.Spacing();
        DrawOnScreenTextSettings();
    }

    private void DrawAudioTab() => DrawSoundSettings();

    /// <summary>Shot aids: Arcade / Classic / Pure (or Custom with the four switches), described in one line.</summary>
    private void DrawShotAidSettings()
    {
        Ui.Section("Shot aids");
        var s = Config.Shot;
        var preset = ShotPresets.AidPreset(s);
        var shown = aidsCustomOpen ? ShotAidPreset.Custom : preset;

        Label("Preset");
        var clicked = Choice("aids", AidPresetNames, (int)shown);
        if (clicked >= 0)
        {
            var pick = (ShotAidPreset)clicked;
            aidsCustomOpen = pick == ShotAidPreset.Custom;
            ShotPresets.ApplyAids(s, pick);
            Config.Save();
            shown = pick;
        }

        Note(shown switch
        {
            ShotAidPreset.Arcade => "Arrow, distances, pin tick and landing ring.",
            ShotAidPreset.Classic => "Arrow and distances.",
            ShotAidPreset.Pure => "No aids: judge the distance yourself.",
            _ => string.Empty,
        });

        if (shown != ShotAidPreset.Custom)
            return;

        using var indent = ImRaii.PushIndent(ChildIndent);
        if (CheckRow("Aim arrow", "aidArrow", ref s.ShowArrow, string.Empty))
            Config.Save();
        if (CheckRow("Distances", "aidMarks", ref s.CarryMarks, "25, 50 and 75% marks (flat ground, no wind)."))
            Config.Save();
        if (CheckRow("Pin tick", "aidPin", ref s.PinTick, "Marks the power that reaches the pin."))
            Config.Save();
        if (CheckRow("Landing ring", "aidRing", ref s.CarryRing, "Where the locked power lands."))
            Config.Save();
    }

    private static readonly string[] SpinModeNames = { "Set before the shot", "Timed sweep" };

    /// <summary>Swing speed: how fast the power and spin markers move (Custom shows the raw sweep times).</summary>
    private void DrawSwingSpeedSettings()
    {
        Ui.Section("Swing speed");
        var s = Config.Shot;
        var speed = ShotPresets.Speed(s);
        var shown = swingCustomOpen ? SwingSpeed.Custom : speed;

        Label("Speed");
        var clicked = Choice("swing", SwingSpeedNames, (int)shown);
        if (clicked >= 0)
        {
            var pick = (SwingSpeed)clicked;
            swingCustomOpen = pick == SwingSpeed.Custom;
            ShotPresets.ApplySpeed(s, pick);
            Config.Save();
            shown = pick;
        }


        Label("Spin");
        var spinPick = Choice("spinMode", SpinModeNames, (int)s.SpinMode);
        if (spinPick >= 0)
        {
            s.SpinMode = (SpinControl)spinPick;
            Config.Save();
        }

        Note(s.SpinMode == SpinControl.Picker
            ? "Set spin on the ball, then hold for power."
            : "A second hold after power sets the spin.");

        if (shown != SwingSpeed.Custom)
            return;

        using var indent = ImRaii.PushIndent(ChildIndent);
        var changed = false;
        changed |= SliderRow("Power sweep", "powerSweep", ref s.PowerSweepSeconds, 0.3f, 3f, "%.2f s", string.Empty);
        if (s.SpinMode == SpinControl.Sweep)
            changed |= SliderRow("Spin sweep", "spinSweep", ref s.SpinSweepSeconds, 0.3f, 3f, "%.2f s", string.Empty);
        var boost = s.SweepEdgeBoost * 100f;
        if (SliderRow("Faster at the ends", "edgeBoost", ref boost, 0f, 60f, "%.0f%%", "0% = constant speed."))
        {
            s.SweepEdgeBoost = boost / 100f;
            changed = true;
        }

        if (changed)
            Config.Save();
    }

    private void DrawBallSettings()
    {
        Ui.Section("Ball");
        var trail = Config.ShowTrail;
        if (CheckRow("Flight trail", "trail", ref trail, string.Empty))
        {
            Config.ShowTrail = trail;
            Config.Save();
        }
        var guide = Config.ShowAimGuide;
        if (CheckRow("Aim guide", "aimGuide", ref guide, "Arrow and ring around the ball."))
        {
            Config.ShowAimGuide = guide;
            Config.Save();
        }
        var mini = Config.ShowMiniMapMarkers;
        if (CheckRow("Minimap markers", "miniMap", ref mini, string.Empty))
        {
            Config.ShowMiniMapMarkers = mini;
            Config.Save();
        }

        var contrast = Config.GroundMarkContrast;
        if (SliderRow("Ground marks", "groundContrast", ref contrast, 0.5f, 2f, "%.1fx contrast", "Raise it in bright places."))
        {
            Config.GroundMarkContrast = contrast;
            Config.Save();
        }

        DrawBallTextureSettings();
    }

    /// <summary>The golf swing: only switchable while Penumbra is running; the note says how things stand.</summary>
    private void DrawSwingSettings()
    {
        Ui.Section("Character");
        var on = Config.GolfSwings;
        Label("Golf swing");
        using (ImRaii.Disabled(!plugin.Swings.PenumbraReady))
        {
            if (ImGui.Checkbox("##golfSwings", ref on))
            {
                Config.GolfSwings = on;
                Config.Save();
                plugin.Swings.OnSettingChanged();
            }
        }

        InlineNote(plugin.Swings.Status);
    }

    private void DrawWindDisplaySettings()
    {
        Ui.Section("Wind");
        var wind = Config.ShowWindStreaks;
        if (CheckRow("Wind strands", "windStrands", ref wind, string.Empty))
        {
            Config.ShowWindStreaks = wind;
            Config.Save();
        }
        using (ImRaii.PushIndent(ChildIndent))
        using (ImRaii.Disabled(!Config.ShowWindStreaks))
        {
            var density = Config.WindStreakDensity;
            if (SliderRow("Amount", "windDensity", ref density, 0.2f, 2f, "%.1fx", string.Empty))
            {
                Config.WindStreakDensity = density;
                Config.Save();
            }
        }

        Ui.Section("Green");
        var grid = Config.ShowGreenGrid;
        if (CheckRow("Slope grid", "greenGrid", ref grid, "Shows the slope near the cup."))
        {
            Config.ShowGreenGrid = grid;
            Config.Save();
        }
    }

    /// <summary>
    /// The chosen ball look beside its list: the white ball drawn as in the world, or a picture ball from its image
    /// (none for a 3D model).
    /// </summary>
    private void DrawBallThumbnail()
    {
        ImGui.SameLine();
        var side = ImGui.GetFrameHeight();
        var p = ImGui.GetCursorScreenPos();
        var c = p + new Vector2(side / 2f);
        var r = side * 0.42f;
        var dl = ImGui.GetWindowDrawList();
        if (BallSkins.IsModel(Config.BallSkin))
        {
            ImGui.NewLine(); // a 3D model only shows in the world: no thumbnail
            return;
        }

        var image = BallSkins.ImagePath(Config);
        if (image != null && System.IO.File.Exists(image) && Plugin.TextureProvider.GetFromFile(image).TryGetWrap(out var tex, out _))
        {
            dl.AddImageRounded(tex.Handle, c - new Vector2(r), c + new Vector2(r), Vector2.Zero, Vector2.One, 0xFFFFFFFF, r);
        }
        else
        {
            // The white ball: a soft shade toward the bottom right and a small highlight, as the overlay draws it.
            dl.AddCircleFilled(c + new Vector2(Ui.Px(1f), Ui.Px(1.5f)), r, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.35f)), 20);
            dl.AddCircleFilled(c, r, ImGui.GetColorU32(new Vector4(0.92f, 0.92f, 0.90f, 1f)), 20);
            dl.AddCircleFilled(c + new Vector2(r * 0.2f, r * 0.25f), r * 0.7f, ImGui.GetColorU32(new Vector4(0.80f, 0.80f, 0.78f, 0.6f)), 20);
            dl.AddCircleFilled(c - new Vector2(r * 0.35f, r * 0.35f), r * 0.22f, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.9f)), 12);
        }

        ImGui.Dummy(new Vector2(side, side));
    }

    private static readonly string[] ShotLookNames = { "Floating", "Panel" };

    private void DrawShotHudSettings()
    {
        Ui.Section("Shot window");
        var s = Config.Shot;
        Label("Look");
        var look = Choice("shotLook", ShotLookNames, s.FloatingHud ? 0 : 1);
        if (look >= 0)
        {
            s.FloatingHud = look == 0;
            Config.Save();
        }

        if (CheckRow("Open by itself", "autoShow", ref s.AutoShowWindow, "When you walk up to your ball."))
            Config.Save();
        if (SliderRow("Address distance", "addressDistance", ref s.AddressDistance, 1f, 8f, "%.1f y", "How close you stand to hit."))
            Config.Save();
    }

    private void DrawEmoteSettings()
    {
        Ui.Section("Emotes");
        var s = Config.Emotes;
        var changed = false;

        // Changing the mode only changes the setting: nothing plays until an event or Test asks for an emote.
        Label("Who sees them");
        changed |= EmoteModeRadio("Off##emoff", s, XIVGolf.Emotes.EmoteMode.Off);
        ImGui.SameLine();
        changed |= EmoteModeRadio("Only me##emlocal", s, XIVGolf.Emotes.EmoteMode.LocalOnly);
        ImGui.SameLine();
        changed |= EmoteModeRadio("Everyone##emreal", s, XIVGolf.Emotes.EmoteMode.RealEmote);
        Note(s.Mode switch
        {
            XIVGolf.Emotes.EmoteMode.RealEmote => "The emote must be unlocked.",
            _ => string.Empty,
        });

        // Event name on the left, then the emote, then Test. Nothing plays while emotes are off.
        // The table's first column is the label column, so the emote pickers line up with the controls above.
        using (ImRaii.Disabled(s.Mode == XIVGolf.Emotes.EmoteMode.Off))
        using (ImRaii.PushStyle(ImGuiStyleVar.CellPadding, new Vector2(0f, ImGui.GetStyle().CellPadding.Y)))
        using (var table = ImRaii.Table("##emoteRows", 3, ImGuiTableFlags.SizingFixedFit))
        {
            if (table.Success)
            {
                ImGui.TableSetupColumn("##emEvent", ImGuiTableColumnFlags.WidthFixed, Ui.Px(RowIndent + LabelColumn));
                ImGui.TableSetupColumn("##emEmote", ImGuiTableColumnFlags.WidthFixed, ItemWidth);
                ImGui.TableSetupColumn("##emTest", ImGuiTableColumnFlags.WidthFixed);

                changed |= EmoteRow("When I hit the ball", "hit", ref s.OnHit);
                changed |= EmoteRow("When the ball drops in", "holed", ref s.OnHoled);
                changed |= EmoteRow("Water / out of bounds", "hazard", ref s.OnHazard);
            }
        }

        if (changed)
            Config.Save();
    }

    /// <summary>
    /// One emote-mode radio button. Picking a new mode drops any emote still queued (e.g. a real emote the game
    /// refused a moment ago), so it can't start playing on its own in the new mode.
    /// </summary>
    private bool EmoteModeRadio(string label, XIVGolf.Emotes.EmoteSettings s, XIVGolf.Emotes.EmoteMode mode)
    {
        if (!ImGui.RadioButton(label, s.Mode == mode) || s.Mode == mode)
            return false;

        s.Mode = mode;
        plugin.Emotes.Cancel();
        return true;
    }

    /// <summary>One emote table row: "event  [icon][emote v]  [Test]". <paramref name="key"/> keeps the row's ids unique.</summary>
    private bool EmoteRow(string label, string key, ref uint emoteId)
    {
        var changed = false;
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + Ui.Px(RowIndent)); // in line with the other rows' labels
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(label);

        // The selected emote's icon (frame height) sits in front of the combo; together they take ItemWidth.
        ImGui.TableNextColumn();
        var iconSize = ImGui.GetFrameHeight();
        var gap = ImGui.GetStyle().ItemInnerSpacing.X;
        DrawEmoteIcon(emoteId, iconSize);
        ImGui.SameLine(0, gap);
        ImGui.SetNextItemWidth(ItemWidth - iconSize - gap);
        using (var combo = ImRaii.Combo($"##emCombo{key}", plugin.Emotes.NameOf(emoteId), ImGuiComboFlags.HeightLarge))
        {
            if (combo.Success)
                changed |= DrawEmoteList(ref emoteId);
        }

        ImGui.TableNextColumn();
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + ImGui.GetStyle().ItemSpacing.X);
        using (ImRaii.Disabled(emoteId == 0))
        {
            if (ImGui.Button($"Test##emTest{key}"))
                plugin.Emotes.Play(emoteId);
        }

        return changed;
    }

    /// <summary>
    /// The open emote combo: search box, "(none)", then the matching emotes with their icons. Only the visible rows
    /// are drawn (list clipper), and the filtered list is only rebuilt when the search text changes.
    /// </summary>
    private bool DrawEmoteList(ref uint emoteId)
    {
        var changed = false;
        var appearing = ImGui.IsWindowAppearing();
        ImGui.SetNextItemWidth(-1);
        if (appearing)
            ImGui.SetKeyboardFocusHere();
        ImGui.InputTextWithHint("##emfilter", "search...", ref emoteFilter, 40);

        using var selection = Ui.PushSelectionColors();
        if (ImGui.Selectable("(none)", emoteId == 0))
        {
            emoteId = 0;
            changed = true;
        }

        var matches = EmoteMatches();
        var line = ImGui.GetTextLineHeight();
        var rowHeight = ImGui.GetTextLineHeightWithSpacing();

        // On opening, scroll so the current emote is in view.
        if (appearing && emoteId != 0)
        {
            var current = emoteId;
            var index = matches.FindIndex(e => e.Id == current);
            if (index > 0)
                ImGui.SetScrollY(ImGui.GetCursorPosY() + ((index - 3) * rowHeight));
        }

        var clipper = ImGui.ImGuiListClipper();
        clipper.Begin(matches.Count, rowHeight);
        while (clipper.Step())
        {
            for (var i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
            {
                if (i < 0 || i >= matches.Count)
                    continue;

                var e = matches[i];
                using var id = ImRaii.PushId((int)e.Id);
                var x = ImGui.GetCursorPosX();
                if (ImGui.Selectable("##em", e.Id == emoteId, ImGuiSelectableFlags.None, new Vector2(0, line)))
                {
                    emoteId = e.Id;
                    changed = true;
                }

                // Icon and name drawn over the (full-width) selectable row.
                ImGui.SameLine(x);
                DrawEmoteIcon(e.Id, line);
                ImGui.SameLine();
                ImGui.TextUnformatted(e.Name);
            }
        }

        clipper.End();
        clipper.Destroy();
        return changed;
    }

    /// <summary>Emotes whose name contains <see cref="emoteFilter"/>, rebuilt only when the filter text changes.</summary>
    private List<XIVGolf.Emotes.EmotePlayer.EmoteInfo> EmoteMatches()
    {
        if (emoteMatchesFilter != null && string.Equals(emoteMatchesFilter, emoteFilter, StringComparison.Ordinal))
            return emoteMatches;

        emoteMatchesFilter = emoteFilter;
        emoteMatches.Clear();
        foreach (var e in plugin.Emotes.All)
        {
            if (emoteFilter.Length == 0 || e.Name.Contains(emoteFilter, StringComparison.OrdinalIgnoreCase))
                emoteMatches.Add(e);
        }

        return emoteMatches;
    }

    /// <summary>The emote's game icon at <paramref name="size"/> pixels, or an empty space of that size.</summary>
    private void DrawEmoteIcon(uint emoteId, float size)
    {
        var icon = EmoteIconId(emoteId);
        if (icon == 0)
        {
            ImGui.Dummy(new Vector2(size, size));
            return;
        }

        if (!Plugin.TextureProvider.TryGetFromGameIcon(new GameIconLookup(icon), out var shared))
        {
            // An icon the game doesn't have is remembered as "none", so it isn't looked up again every frame.
            emoteIcons![emoteId] = 0;
            ImGui.Dummy(new Vector2(size, size));
            return;
        }

        if (shared.TryGetWrap(out var tex, out _))
            ImGui.Image(tex.Handle, new Vector2(size, size));
        else
            ImGui.Dummy(new Vector2(size, size)); // still loading
    }

    /// <summary>Icon id of an emote (Emote sheet), 0 if none. The sheet is read once, on first use.</summary>
    private uint EmoteIconId(uint emoteId)
    {
        if (emoteId == 0)
            return 0;

        if (emoteIcons == null)
        {
            emoteIcons = new Dictionary<uint, uint>();
            try
            {
                foreach (var row in Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Emote>())
                {
                    var icon = (uint)row.Icon;
                    if (icon != 0)
                        emoteIcons[row.RowId] = icon;
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.Warning($"Could not read emote icons: {ex.Message}");
            }
        }

        return emoteIcons.TryGetValue(emoteId, out var id) ? id : 0;
    }

    private void DrawBallTextureSettings()
    {
        Label("Ball look");
        ImGui.SetNextItemWidth(ItemWidth);
        using (var combo = ImRaii.Combo("##ballLook", BallLookName(Config.BallSkin)))
        {
            if (combo.Success)
            {
                using var selection = Ui.PushSelectionColors();
                foreach (var skin in BallSkins.Standard)
                    BallLookItem(skin.Id, skin.Name);
                BallLookItem(BallSkins.Custom, "Custom image");
                ImGui.Separator();
                foreach (var model in XIVGolf.Rendering.ModelBall.Skins)
                    BallLookItem(model.Id, model.Name);
            }
        }

        DrawBallThumbnail();

        // Players only pick a look (and a file for the custom one); size, spin, tuning and previews are debug tools.
        if (BallSkins.IsModel(Config.BallSkin))
        {
            if (!Config.DebugMode)
                return;

            var tuning = XIVGolf.Rendering.ModelBall.TuningFor(Config, Config.BallSkin);
            ImGui.SetNextItemWidth(ItemWidth);
            if (ImGui.SliderFloat("Model size##modelScale", ref tuning.Size, 0.1f, 5f, "%.2fx"))
                Config.Save();

            ImGui.SameLine();
            if (Ui.SmallButton("Reset##modelScaleReset"))
            {
                tuning.Size = XIVGolf.Rendering.ModelBall.Find(Config.BallSkin)?.Defaults().Size ?? 1f;
                Config.Save();
            }

            ImGui.TextDisabled("Experimental: a real game model that only you can see.");
            ImGui.TextDisabled($"Status: {plugin.ModelBall.Status}");
            DrawModelTuning();
            return;
        }

        if (Config.BallSkin == BallSkins.Custom)
        {
            using var indent = ImRaii.PushIndent(ChildIndent);
            var path = Config.BallTexturePath;
            ImGui.SetNextItemWidth(Ui.Px(300f));
            if (ImGui.InputTextWithHint("##texpath", "a .png file", ref path, 512))
            {
                Config.BallTexturePath = path.Trim().Trim('"');
                Config.Save();
            }

            ImGui.SameLine();
            if (Ui.SmallButton("Browse..."))
            {
                fileDialog.OpenFileDialog("Choose a ball image", "Images{.png,.jpg,.jpeg,.bmp,.dds,.tex}", (ok, file) =>
                {
                    if (!ok)
                        return;
                    Config.BallTexturePath = file;
                    Config.Save();
                });
            }
        }

        var sprite = BallSkins.IsSprite(Config.BallSkin);
        if (!Config.DebugMode)
        {
            var file = BallSkins.ImagePath(Config);
            if (file != null && !System.IO.File.Exists(file))
                ImGui.TextColored(Ui.Bad, $"File not found: {System.IO.Path.GetFileName(file)}" + (sprite ? " (it should be next to XIVGolf.dll)." : "."));
            return;
        }

        if (Config.BallSkin != BallSkins.White)
        {
            var spin = Config.BallTextureSpin;
            if (ImGui.Checkbox("Spin the image as the ball rolls", ref spin))
            {
                Config.BallTextureSpin = spin;
                Config.Save();
            }

        }

        if (sprite)
        {
            var scale = Config.BallSpriteScale;
            ImGui.SetNextItemWidth(ItemWidth);
            if (ImGui.SliderFloat("Picture size##spriteScale", ref scale, 1f, 6f, "%.1fx ball"))
            {
                Config.BallSpriteScale = scale;
                Config.Save();
            }
        }

        var image = BallSkins.ImagePath(Config);
        if (image == null)
        {
            if (Config.BallSkin == BallSkins.Custom)
                ImGui.TextDisabled("Pick a PNG/JPG for your ball.");
            return;
        }

        if (!System.IO.File.Exists(image))
        {
            ImGui.TextColored(Ui.Bad, $"File not found: {System.IO.Path.GetFileName(image)}" + (sprite ? " (it should be next to XIVGolf.dll)." : "."));
            return;
        }

        if (Plugin.TextureProvider.GetFromFile(image).TryGetWrap(out var tex, out var error))
            ImGui.Image(tex.Handle, new Vector2(Ui.Px(64f), Ui.Px(64f)));
        else if (error != null)
            ImGui.TextColored(Ui.Bad, Ui.HidePath($"Can't load image: {error.Message}"));
        else
            ImGui.TextDisabled("Loading...");
    }

    /// <summary>Temporary controls for lining a 3D model up with the ball.</summary>
    private void DrawModelTuning()
    {
        using var node = ImRaii.TreeNode("Tune this model##modelTune");
        if (!node.Success)
            return;

        var t = XIVGolf.Rendering.ModelBall.TuningFor(Config, Config.BallSkin);
        var changed = false;

        var under = Config.ShowBallUnderModel;
        if (ImGui.Checkbox("Show the real ball too##ballUnder", ref under))
        {
            Config.ShowBallUnderModel = under;
            changed = true;
        }

        changed |= ImGui.Checkbox("Roll with the ball##modelRoll", ref t.Roll);

        changed |= ImGui.Checkbox("Find the centre automatically##modelAuto", ref t.AutoCentre);

        ImGui.TextDisabled("Corrections (yalms at size 1). The model rolls and scales about its centre.");
        var off = new Vector3(t.OffsetX, t.OffsetY, t.OffsetZ);
        ImGui.SetNextItemWidth(Ui.Px(300f));
        if (ImGui.DragFloat3("Centre offset X/Y/Z##modelOff", ref off, 0.002f, -20f, 20f, "%.3f"))
        {
            (t.OffsetX, t.OffsetY, t.OffsetZ) = (off.X, off.Y, off.Z);
            changed = true;
        }

        ImGui.SetNextItemWidth(Ui.Px(300f));
        if (ImGui.DragFloat("Height above ground##modelLift", ref t.Lift, 0.002f, -20f, 20f, "%.3f"))
            changed = true;

        if (Ui.SmallButton("Reset##modelTuneReset"))
        {
            var d = XIVGolf.Rendering.ModelBall.Find(Config.BallSkin)?.Defaults() ?? new ModelTuning();
            (t.OffsetX, t.OffsetY, t.OffsetZ, t.Lift, t.AutoCentre, t.Roll) = (d.OffsetX, d.OffsetY, d.OffsetZ, d.Lift, d.AutoCentre, d.Roll);
            changed = true;
        }

        ImGui.SameLine();
        if (Ui.SmallButton("Copy values##modelTuneCopy"))
        {
            ImGui.SetClipboardText(FormattableString.Invariant(
                $"{Config.BallSkin}: auto={t.AutoCentre} roll={t.Roll} offset=({t.OffsetX:0.###}, {t.OffsetY:0.###}, {t.OffsetZ:0.###}) lift={t.Lift:0.###} size={t.Size:0.##}"));
        }

        DrawAnimationTest();

        if (changed)
            Config.Save();
    }

    private int testTimeline = 4049;
    private int testSlot = 2;

    /// <summary>Temporary: shows what the animated model is playing and lets you try timelines by id.</summary>
    private void DrawAnimationTest()
    {
        var skin = XIVGolf.Rendering.ModelBall.Find(Config.BallSkin);
        if (skin?.Animations == null)
            return;

        ImGui.Spacing();
        Ui.Section("Animation test");
        ImGui.TextDisabled(plugin.ModelBall.AnimDebug() ?? "(model not drawn)");

        ImGui.SetNextItemWidth(Ui.Px(100f));
        ImGui.InputInt("Timeline id##testTl", ref testTimeline);
        testTimeline = Math.Clamp(testTimeline, 0, ushort.MaxValue);
        ImGui.SameLine();
        if (Ui.SmallButton("Play##testPlay"))
            plugin.ModelBall.TestPlay((ushort)testTimeline);
        ImGui.SameLine();
        if (Ui.SmallButton("Play on the mount##testMount"))
            plugin.ModelBall.TestPlayOnMount((ushort)testTimeline);

        var flying = plugin.ModelBall.TestIsFlying;
        if (ImGui.Checkbox("Flying movement##testFlying", ref flying))
            plugin.ModelBall.TestFlying(flying);

        ImGui.SetNextItemWidth(Ui.Px(100f));
        ImGui.InputInt("Slot##testSlot", ref testSlot);
        testSlot = Math.Clamp(testSlot, 0, 13);
        ImGui.SameLine();
        if (Ui.SmallButton("Stop rider slot##testStop"))
            plugin.ModelBall.TestStopSlot((uint)testSlot);
        ImGui.TextDisabled("Play = on the hidden rider (the mount follows, as in Brio). 4051 takeoff, 4049 glide, 4050 landing.");
    }

    private static string BallLookName(string id)
    {
        foreach (var s in BallSkins.Standard)
        {
            if (s.Id == id)
                return s.Name;
        }

        if (id == BallSkins.Custom)
            return "Custom image";
        return XIVGolf.Rendering.ModelBall.Find(id)?.Name ?? "White ball";
    }

    private void BallLookItem(string id, string name)
    {
        if (ImGui.Selectable($"{name}##look{id}", Config.BallSkin == id))
        {
            Config.BallSkin = id;
            Config.Save();
        }
    }
}

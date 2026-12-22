using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using XIVGolf.Geometry;
using XIVGolf.Surfaces;

namespace XIVGolf.Windows;

/// <summary>Surfaces tab: what the ball is on, per-surface physics, and the surface id table.</summary>
public sealed partial class SettingsWindow
{
    private static readonly SurfaceKind[] AllKinds = Enum.GetValues<SurfaceKind>();

    /// <summary>Kinds with editable physics (OutOfBounds is always a hazard and not editable).</summary>
    private static readonly SurfaceKind[] ProfileKinds =
        AllKinds.Where(k => k is not SurfaceKind.Default and not SurfaceKind.OutOfBounds).ToArray();

    /// <summary>Kinds a player may assign to an id.</summary>
    private static readonly SurfaceKind[] AssignableKinds = AllKinds.Where(k => k != SurfaceKind.OutOfBounds).ToArray();

    /// <summary>Column titles of the surface physics table, with what each one means.</summary>
    private static readonly (string Name, string? Help)[] ProfileColumns =
    {
        ("Surface", null),
        ("Bounce", "0 dead, 0.95 superball"),
        ("Bounce friction", "Speed lost on impact"),
        ("Rolling resist.", "Green 0.06, fairway 0.15, rough 0.3"),
        ("Softness", "0 = firm"),
        ("Hazard", "Ball is lost"),
    };

    private SurfaceKind labelKind = SurfaceKind.Grass;

    /// <summary>Reused rows of the "Right now" table (what's under you, the ball, the cursor).</summary>
    private readonly List<(string Where, ulong Material)> inspectorRows = new();

    private SurfaceSettings SurfaceCfg => Config.Surfaces;
    private GameSurfaceResolver Resolver => plugin.Surfaces;

    private void DrawSurfacesTab()
    {
        var catalog = Resolver.Catalog;
        var enabled = SurfaceCfg.Enabled;
        if (ImGui.Checkbox("Different physics per surface", ref enabled))
        {
            SurfaceCfg.Enabled = enabled;
            Config.Save();
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Off: Physics tab values");

        ImGui.SameLine();
        if (catalog.LoadError != null)
            ImGui.TextColored(Ui.Bad, $"Game surface table unavailable: {catalog.LoadError}");
        else
            ImGui.TextColored(Ui.Dim, $"{catalog.Rows.Count} surface ids in game data");

        ImGui.Spacing();
        DrawSurfaceInspector();

        ImGui.Spacing();
        if (ImGui.CollapsingHeader("Surface physics", ImGuiTreeNodeFlags.DefaultOpen))
            DrawSurfaceProfiles();

        if (ImGui.CollapsingHeader("Surface ids"))
            DrawSurfaceIdTable();
    }

    // ------------------------------------------------------------------ live inspector

    private void DrawSurfaceInspector()
    {
        Ui.Section("Right now");
        ImGui.TextDisabled("Surface id = low 5 bits of the material.");

        var rows = inspectorRows;
        rows.Clear();
        if (plugin.PlayerPosition is { } me && WorldCollision.FindGround(me, out var ground))
            rows.Add(("Under you", ground.Material));

        lock (Ball.Sync)
        {
            if (Ball.IsPlaced && Ball.HasContact)
                rows.Add(("Ball", Ball.ContactMaterial));
        }

        if (plugin.PickMode && plugin.Overlay.PickHover is { } h)
            rows.Add(("Cursor", h.Material));

        using (var table = ImRaii.Table("##surfNow", 6, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit))
        {
            if (table.Success)
            {
                ImGui.TableSetupColumn("Where");
                ImGui.TableSetupColumn("Material");
                ImGui.TableSetupColumn("Id");
                ImGui.TableSetupColumn("Surface");
                ImGui.TableSetupColumn("From");
                ImGui.TableSetupColumn("Flags", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableHeadersRow();

                foreach (var (where, material) in rows)
                    InspectorRow(where, material);
            }
        }

        // Quick labelling: teach the plugin what the surface under you is.
        if (rows.Count > 0)
        {
            var id = GameSurfaceResolver.DecodeId(rows[0].Material);
            ImGui.SetNextItemWidth(Ui.Px(110f));
            using (var combo = ImRaii.Combo("##labelKind", labelKind.ToString()))
            {
                if (combo.Success)
                {
                    using var selection = Ui.PushSelectionColors();
                    foreach (var k in AssignableKinds)
                    {
                        if (ImGui.Selectable(k.ToString(), k == labelKind))
                            labelKind = k;
                    }
                }
            }

            ImGui.SameLine();
            if (ImGui.Button($"Set id {id} ({rows[0].Where.ToLowerInvariant()}) = {labelKind}"))
            {
                SurfaceCfg.IdOverrides[id] = labelKind;
                Config.Save();
            }
        }
    }

    private void InspectorRow(string where, ulong material)
    {
        var c = Resolver.Classify(material);
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.Text(where);
        ImGui.TableNextColumn();
        ImGui.Text($"0x{material:X}");
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(BitString(material));
        ImGui.TableNextColumn();
        ImGui.Text($"{c.Id}");
        ImGui.TableNextColumn();
        ImGui.TextColored(KindColor(c.Kind), c.Kind.ToString());
        ImGui.TableNextColumn();
        ImGui.TextDisabled(SourceText(c.Source));
        ImGui.TableNextColumn();
        ImGui.TextDisabled(MaterialFlags(material));
    }

    // ------------------------------------------------------------------ profiles

    private void DrawSurfaceProfiles()
    {
        ImGui.TextDisabled("Default (unknown surfaces) uses the Physics tab. OutOfBounds (unlandable): the ball may bounce and roll on it, but stopping there ends the shot.");
        using (var table = ImRaii.Table("##profiles", 6, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit))
        {
            if (table.Success)
            {
                for (var i = 0; i < ProfileColumns.Length; i++)
                    ImGui.TableSetupColumn(ProfileColumns[i].Name);

                // Headers drawn by hand so each one can explain itself on hover.
                ImGui.TableNextRow(ImGuiTableRowFlags.Headers);
                for (var i = 0; i < ProfileColumns.Length; i++)
                {
                    ImGui.TableSetColumnIndex(i);
                    ImGui.TableHeader(ProfileColumns[i].Name);
                    if (ProfileColumns[i].Help is { } help && ImGui.IsItemHovered())
                        ImGui.SetTooltip(help);
                }

                var changed = false;
                foreach (var kind in ProfileKinds)
                {
                    if (!SurfaceCfg.Profiles.TryGetValue(kind, out var p))
                    {
                        p = SurfaceProfile.Defaults()[kind];
                        SurfaceCfg.Profiles[kind] = p;
                    }

                    using var id = ImRaii.PushId((int)kind);
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.TextColored(KindColor(kind), kind.ToString());
                    ImGui.TableNextColumn();
                    ImGui.SetNextItemWidth(Ui.Px(70f));
                    changed |= ImGui.DragFloat("##rest", ref p.Restitution, 0.005f, 0f, 0.95f, "%.2f");
                    ImGui.TableNextColumn();
                    ImGui.SetNextItemWidth(Ui.Px(70f));
                    changed |= ImGui.DragFloat("##bf", ref p.BounceFriction, 0.01f, 0f, 3f, "%.2f");
                    ImGui.TableNextColumn();
                    ImGui.SetNextItemWidth(Ui.Px(70f));
                    changed |= ImGui.DragFloat("##rr", ref p.RollingResistance, 0.005f, 0f, 2f, "%.3f");
                    ImGui.TableNextColumn();
                    ImGui.SetNextItemWidth(Ui.Px(70f));
                    changed |= ImGui.DragFloat("##soft", ref p.Softness, 0.01f, 0f, 1f, "%.2f");
                    ImGui.TableNextColumn();
                    changed |= ImGui.Checkbox("##haz", ref p.Hazard);
                }

                if (changed)
                    Config.Save();
            }
        }

        var water = SurfaceCfg.FishableIsWater;
        if (ImGui.Checkbox("Fishable surfaces (0x8000) are water", ref water))
        {
            SurfaceCfg.FishableIsWater = water;
            Config.Save();
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Most open water");

        var detect = SurfaceCfg.DetectWater;
        if (ImGui.Checkbox("Water flags are water (0x2400 on id 0, id 13)", ref detect))
        {
            SurfaceCfg.DetectWater = detect;
            Config.Save();
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("0x400 + 0x2000, id 13");

        ImGui.Spacing();
        if (Ui.SmallButton("Reset surface physics"))
        {
            SurfaceCfg.ResetProfiles();
            Config.Save();
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Keeps water options");
    }

    // ------------------------------------------------------------------ id table

    private void DrawSurfaceIdTable()
    {
        var seenById = Resolver.SeenMaterials()
            .GroupBy(kv => GameSurfaceResolver.DecodeId(kv.Key))
            .ToDictionary(g => g.Key, g => g.Sum(kv => kv.Value));

        var guesses = SurfaceCfg.UseFootstepGuesses;
        if (ImGui.Checkbox("Guess unconfirmed ids from their footstep effect", ref guesses))
        {
            SurfaceCfg.UseFootstepGuesses = guesses;
            Config.Save();
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Unreliable");

        ImGui.TextDisabled("known = checked in game, you = set by you. Unconfirmed ids use the Physics tab values.");
        using var table = ImRaii.Table("##ids", 6, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.ScrollY, new Vector2(0, Ui.Px(280f)));
        if (!table.Success)
            return;

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("Id");
        ImGui.TableSetupColumn("Surface");
        ImGui.TableSetupColumn("From");
        ImGui.TableSetupColumn("Set to");
        ImGui.TableSetupColumn("Ball hits");
        ImGui.TableSetupColumn("Footstep effects (game data)", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableHeadersRow();

        var ids = Resolver.Catalog.Rows.Select(r => r.Id)
            .Concat(GameSurfaceResolver.KnownIds.Keys)
            .Concat(SurfaceCfg.IdOverrides.Keys)
            .Concat(seenById.Keys)
            .Distinct()
            .OrderBy(i => i);

        var changed = false;
        foreach (var surfaceId in ids)
        {
            using var pushId = ImRaii.PushId((int)surfaceId);
            var (kind, source) = Resolver.KindOfId(surfaceId);

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.Text($"{surfaceId}");
            ImGui.TableNextColumn();
            ImGui.TextColored(KindColor(kind), kind.ToString());
            ImGui.TableNextColumn();
            ImGui.TextDisabled(SourceText(source));
            ImGui.TableNextColumn();

            var hasOverride = SurfaceCfg.IdOverrides.ContainsKey(surfaceId);
            ImGui.SetNextItemWidth(Ui.Px(100f));
            using (var combo = ImRaii.Combo("##use", hasOverride ? kind.ToString() : "(auto)"))
            {
                if (combo.Success)
                {
                    using var selection = Ui.PushSelectionColors();
                    if (ImGui.Selectable("(auto)", !hasOverride))
                    {
                        SurfaceCfg.IdOverrides.Remove(surfaceId);
                        changed = true;
                    }

                    foreach (var k in AssignableKinds)
                    {
                        if (ImGui.Selectable(k.ToString(), hasOverride && kind == k))
                        {
                            SurfaceCfg.IdOverrides[surfaceId] = k;
                            changed = true;
                        }
                    }
                }
            }

            ImGui.TableNextColumn();
            ImGui.Text(seenById.TryGetValue(surfaceId, out var n) ? $"{n}" : string.Empty);
            ImGui.TableNextColumn();
            var row = Resolver.Catalog.Get(surfaceId);
            ImGui.TextDisabled(row is { Effects.Count: > 0 } ? string.Join(", ", row.Effects.Select(ShortVfx)) : "-");
        }

        if (changed)
            Config.Save();
    }

    // ------------------------------------------------------------------ helpers

    internal static string SourceText(KindSource s) => s switch
    {
        KindSource.User => "you",
        KindSource.Known => "known",
        KindSource.FootstepGuess => "footstep guess",
        KindSource.FishableBit => "fishable flag",
        KindSource.WaterFlags => "water flags",
        KindSource.UnlandableBit => "unlandable flag",
        _ => "-",
    };

    internal static string ShortVfx(string path)
    {
        var slash = path.LastIndexOf('/');
        return slash >= 0 ? path[(slash + 1)..] : path;
    }

    internal static string MaterialFlags(ulong m)
    {
        var parts = new List<string>();
        if ((m & 0x1F) == 0x11) parts.Add("zone wall");
        if ((m & GameSurfaceResolver.FishableBit) != 0) parts.Add("fishable");
        if ((m & GameSurfaceResolver.UnlandableBit) != 0) parts.Add("unlandable");
        if ((m & 0x100000) != 0) parts.Add("fly-through");
        if ((m & 0x2000000) != 0) parts.Add("unwalkable");
        return parts.Count == 0 ? string.Empty : string.Join(", ", parts);
    }

    private static string BitString(ulong m)
    {
        var s = Convert.ToString((long)(m & 0xFFFFFFFF), 2).PadLeft(32, '0');
        return "bits 31..0: " + string.Join(" ", Enumerable.Range(0, 8).Select(i => s.Substring(i * 4, 4)));
    }

    private static Vector4 KindColor(SurfaceKind k) => k switch
    {
        SurfaceKind.Grass => new Vector4(0.45f, 0.85f, 0.35f, 1f),
        SurfaceKind.Dirt => new Vector4(0.75f, 0.6f, 0.4f, 1f),
        SurfaceKind.Stone => new Vector4(0.7f, 0.7f, 0.75f, 1f),
        SurfaceKind.Sand => new Vector4(0.95f, 0.85f, 0.5f, 1f),
        SurfaceKind.Snow => new Vector4(0.9f, 0.95f, 1f, 1f),
        SurfaceKind.Water => new Vector4(0.35f, 0.65f, 1f, 1f),
        SurfaceKind.Wood => new Vector4(0.8f, 0.55f, 0.3f, 1f),
        SurfaceKind.Metal => new Vector4(0.6f, 0.75f, 0.85f, 1f),
        SurfaceKind.HardFloor => new Vector4(0.8f, 0.7f, 1f, 1f),
        SurfaceKind.Carpet => new Vector4(0.8f, 0.4f, 0.55f, 1f),
        SurfaceKind.OutOfBounds => new Vector4(1f, 0.35f, 0.35f, 1f),
        _ => new Vector4(0.7f, 0.7f, 0.7f, 1f),
    };
}

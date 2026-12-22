using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin.Services;
using Lumina.Data.Structs.Excel;
using Lumina.Excel;

namespace XIVGolf.Surfaces;

/// <summary>
/// The game's own list of collision surface types, read from the installed game data at startup:
/// <c>CollisionIdPallet</c> (one row per surface id) → <c>VFX</c> paths of the footstep effects for that surface
/// (e.g. <c>foot_sand_b</c>). The particle name tells us what the surface is. Nothing is downloaded; if a patch
/// changes the table, the plugin simply reads the new one.
/// </summary>
public sealed class SurfaceCatalog
{
    public sealed record PalletRow(uint Id, IReadOnlyList<string> Effects, SurfaceKind Kind);

    private readonly Dictionary<uint, PalletRow> rows = new();

    public IReadOnlyCollection<PalletRow> Rows => rows.Values;
    public string? LoadError { get; private set; }

    public PalletRow? Get(uint id) => rows.GetValueOrDefault(id);

    public SurfaceKind KindOf(uint id) => rows.TryGetValue(id, out var r) ? r.Kind : SurfaceKind.Default;

    public static SurfaceCatalog Load(IDataManager data)
    {
        var catalog = new SurfaceCatalog();
        try
        {
            var pallet = data.GetExcelSheet<RawRow>(name: "CollisionIdPallet");
            var vfx = data.GetExcelSheet<RawRow>(name: "VFX");

            foreach (var row in pallet)
            {
                var effects = new List<string>();
                for (var c = 0; c < row.Columns.Count; c++)
                {
                    if (!TryReadId(row, c, out var vfxId) || vfxId == 0)
                        continue;
                    if (vfx.GetRowOrDefault(vfxId) is { } v && FirstString(v) is { Length: > 0 } path)
                        effects.Add(path);
                }

                catalog.rows[row.RowId] = new PalletRow(row.RowId, effects, Classify(effects));
            }
        }
        catch (Exception e)
        {
            catalog.LoadError = e.Message;
        }

        return catalog;
    }

    /// <summary>Surface kind from the footstep particle names (foot_stone_b, foot_leaf_b, ...).</summary>
    public static SurfaceKind Classify(IEnumerable<string> effects)
    {
        foreach (var e in effects.Select(x => x.ToLowerInvariant()))
        {
            if (e.Contains("water")) return SurfaceKind.Water;
            if (e.Contains("sand")) return SurfaceKind.Sand;
            if (e.Contains("snow")) return SurfaceKind.Snow;
            if (e.Contains("stone")) return SurfaceKind.Stone;
            if (e.Contains("leaf")) return SurfaceKind.Grass;
            if (e.Contains("dust")) return SurfaceKind.Dirt;
        }

        return SurfaceKind.Default;
    }

    private static bool TryReadId(RawRow row, int column, out uint id)
    {
        id = 0;
        switch (row.Columns[column].Type)
        {
            case ExcelColumnDataType.UInt8:
            case ExcelColumnDataType.UInt16:
            case ExcelColumnDataType.UInt32:
            case ExcelColumnDataType.Int8:
            case ExcelColumnDataType.Int16:
            case ExcelColumnDataType.Int32:
                var value = Convert.ToInt64(row.ReadColumn(column));
                if (value <= 0 || value > uint.MaxValue)
                    return false;
                id = (uint)value;
                return true;
            default:
                return false;
        }
    }

    private static string? FirstString(RawRow row)
    {
        for (var c = 0; c < row.Columns.Count; c++)
        {
            if (row.Columns[c].Type == ExcelColumnDataType.String)
                return row.ReadStringColumn(c).ExtractText();
        }

        return null;
    }
}

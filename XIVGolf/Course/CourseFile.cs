using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using XIVGolf.Physics;
using XIVGolf.Windows;

namespace XIVGolf.Course;

/// <summary>
/// A course as saved in a .json file: layout only (zone, holes, tee / cup / checkpoint positions, wind and names).
/// Nothing about plays (best scores, the ball, the current score) is stored here; those live in the plugin config.
/// </summary>
public sealed class CourseFile
{
    public const string FormatName = "xivgolf-course";
    public const int CurrentVersion = 1;

    public string Format { get; set; } = FormatName;
    public int Version { get; set; } = CurrentVersion;

    /// <summary>Stable id of the course, so best scores follow it when the file is renamed or moved.</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Name { get; set; } = string.Empty;
    public string Author { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;

    /// <summary>TerritoryType row id of the zone the course is laid out in.</summary>
    public uint Territory { get; set; }

    /// <summary>Zone name, for people reading the file (not used when loading).</summary>
    public string Zone { get; set; } = string.Empty;

    /// <summary>Players may also put the ball back where it lay 1 or 2 shots ago (penalty per shot).</summary>
    public bool AllowStepBack { get; set; }

    public List<HoleFile> Holes { get; set; } = new();
}

public sealed class HoleFile
{
    /// <summary>Stable hole id (per-hole bests are kept by it). Missing in files from before 0.10.2.</summary>
    public string? Id { get; set; }

    public string Name { get; set; } = string.Empty;
    public int Par { get; set; } = 3;
    public Vec3? Tee { get; set; }

    /// <summary>Compass bearing (degrees) the tee box faces. Missing in files from before 0.13.1.</summary>
    public float? TeeYaw { get; set; }

    public Vec3? Cup { get; set; }
    public Vec3 CupNormal { get; set; } = new(0, 1, 0);
    public float CupRadius { get; set; } = 0.15f;
    public List<CheckpointFile> Checkpoints { get; set; } = new();
    public WindFile Wind { get; set; } = new();
}

public sealed class CheckpointFile
{
    public string Name { get; set; } = string.Empty;
    public Vec3 Position { get; set; } = new(0, 0, 0);
    public float Radius { get; set; } = 15f;

    /// <summary>"Circle" (default) or "Rectangle".</summary>
    public string Shape { get; set; } = "Circle";
    public float Width { get; set; } = 20f;
    public float Length { get; set; } = 10f;

    /// <summary>Compass bearing (degrees) the rectangle's length runs along.</summary>
    public float Yaw { get; set; }
}

public sealed class WindFile
{
    /// <summary>"Fixed" or "Random".</summary>
    public string Mode { get; set; } = "Fixed";

    /// <summary>Fixed wind: strength (km/h) and the compass direction it blows towards (0 = north, 90 = east).</summary>
    public float Kmh { get; set; }
    public float Bearing { get; set; }

    /// <summary>
    /// Random wind: speed range and directions (any, or a clockwise arc of "towards" bearings). A new wind is picked
    /// for every shot; <see cref="ChangeSeconds"/> is no longer used but kept for older files and plugin versions.
    /// </summary>
    public float MinKmh { get; set; }
    public float MaxKmh { get; set; } = 20f;
    public bool AnyDirection { get; set; } = true;
    public float ArcFrom { get; set; }
    public float ArcTo { get; set; } = 90f;
    public float ChangeSeconds { get; set; } = 60f;
}

public sealed record Vec3(float X, float Y, float Z)
{
    public static Vec3 From(Vector3 v) => new(MathF.Round(v.X, 4), MathF.Round(v.Y, 4), MathF.Round(v.Z, 4));

    public Vector3 ToVector3() => new(X, Y, Z);
}

/// <summary>Converts between the file format and the in-memory course, and reads/writes course files.</summary>
public static class CourseIo
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,

        // Keep names readable in the file (e.g. accents, Japanese) instead of \uXXXX escapes.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Folder for the player's own courses (inside the plugin's config folder).</summary>
    public static string CoursesFolder
    {
        get
        {
            var dir = Path.Combine(Plugin.PluginInterface.GetPluginConfigDirectory(), "Courses");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static CourseFile ToFile(CourseData c) => new()
    {
        Id = string.IsNullOrWhiteSpace(c.Id) ? Guid.NewGuid().ToString("N") : c.Id,
        Name = c.Name,
        Author = c.Author,
        Description = c.Description,
        Territory = c.Territory,
        Zone = Plugin.ZoneName(c.Territory),
        AllowStepBack = c.AllowStepBack,
        Holes = c.Holes.Select(h => new HoleFile
        {
            Id = h.Id,
            Name = h.Name,
            Par = h.Par,
            Tee = h.Tee is { } t ? Vec3.From(t) : null,
            TeeYaw = h.Tee != null ? h.TeeYaw : null,
            Cup = h.Cup is { } cup ? Vec3.From(cup) : null,
            CupNormal = Vec3.From(h.CupNormal),
            CupRadius = h.CupRadius,
            Checkpoints = h.Checkpoints.Select(cp => new CheckpointFile
            {
                Name = cp.Name,
                Position = Vec3.From(cp.Position),
                Radius = cp.Radius,
                Shape = cp.Shape.ToString(),
                Width = cp.Width,
                Length = cp.Length,
                Yaw = cp.Yaw,
            }).ToList(),
            Wind = new WindFile
            {
                Mode = h.WindRandom ? "Random" : "Fixed",
                Kmh = h.WindKmh,
                Bearing = h.WindBearing,
                MinKmh = h.WindMinKmh,
                MaxKmh = h.WindMaxKmh,
                AnyDirection = h.WindAnyDirection,
                ArcFrom = h.WindArcFrom,
                ArcTo = h.WindArcTo,
                ChangeSeconds = h.WindChangeSeconds,
            },
        }).ToList(),
    };

    /// <summary>Wind limits of the course editor (fixed km/h, random km/h range, the unused old change interval).</summary>
    private const float MaxFixedWindKmh = 60f;
    private const float MaxRandomWindKmh = 80f;
    private const float MinWindChangeSeconds = 10f;
    private const float MaxWindChangeSeconds = 300f;

    public static CourseData FromFile(CourseFile f) => new()
    {
        Id = string.IsNullOrWhiteSpace(f.Id) ? Guid.NewGuid().ToString("N") : f.Id,
        Name = f.Name ?? string.Empty,
        Author = f.Author ?? string.Empty,
        Description = f.Description ?? string.Empty,
        Territory = f.Territory,
        AllowStepBack = f.AllowStepBack,
        Holes = UniqueIds((f.Holes ?? new()).Where(h => h != null).Select((h, i) => new HoleData
        {
            // Files from before hole ids: the hole's number, so its bests (kept by number until then) still match.
            Id = IsUsableId(h.Id) ? h.Id!.Trim() : $"h{i + 1}",
            Name = h.Name ?? string.Empty,
            Par = Math.Clamp(h.Par, 1, 20),
            Tee = Finite(h.Tee),
            TeeYaw = LoadTeeYaw(h),
            Cup = Finite(h.Cup),
            CupNormal = Finite(h.CupNormal) is { } n && n.LengthSquared() > 0.5f ? Vector3.Normalize(n) : Vector3.UnitY,
            CupRadius = Math.Clamp(h.CupRadius, 0.03f, 2f),
            Checkpoints = (h.Checkpoints ?? new()).Where(cp => cp != null).Select(cp => new CheckpointData
            {
                Name = cp.Name ?? string.Empty,
                Position = Finite(cp.Position) ?? Vector3.Zero,
                Radius = Math.Clamp(cp.Radius, 0.5f, 200f),
                Shape = string.Equals(cp.Shape, "Rectangle", StringComparison.OrdinalIgnoreCase) ? CheckpointShape.Rectangle : CheckpointShape.Circle,
                Width = Math.Clamp(Finite(cp.Width, 20f), 0.5f, 400f),
                Length = Math.Clamp(Finite(cp.Length, 10f), 0.5f, 400f),
                Yaw = Finite(cp.Yaw, 0f),
            }).ToList(),
            WindRandom = string.Equals(h.Wind?.Mode, "Random", StringComparison.OrdinalIgnoreCase),
            // Wind within the editor's ranges (a hand-made file can't blow the ball to infinity).
            WindKmh = Math.Clamp(h.Wind?.Kmh ?? 0, 0f, MaxFixedWindKmh),
            WindBearing = Finite(h.Wind?.Bearing ?? 0, 0),
            WindMinKmh = Math.Clamp(h.Wind?.MinKmh ?? 0, 0f, MaxRandomWindKmh),
            WindMaxKmh = Math.Clamp(h.Wind?.MaxKmh ?? 20, 0f, MaxRandomWindKmh),
            WindAnyDirection = h.Wind?.AnyDirection ?? true,
            WindArcFrom = Finite(h.Wind?.ArcFrom ?? 0, 0),
            WindArcTo = Finite(h.Wind?.ArcTo ?? 90, 90),
            WindChangeSeconds = Math.Clamp(h.Wind?.ChangeSeconds ?? 60, MinWindChangeSeconds, MaxWindChangeSeconds),
        }).ToList()),
    };

    /// <summary>
    /// The tee box's facing. Files from before it was an option had boxes that always faced the cup: those get that
    /// direction once, as a normal value, so old courses look the same.
    /// </summary>
    private static float LoadTeeYaw(HoleFile h)
    {
        if (h.TeeYaw is { } yaw && float.IsFinite(yaw))
            return Ui.Wrap360(yaw);
        if (Finite(h.Tee) is not { } tee || Finite(h.Cup) is not { } cup)
            return 0f;
        var toCup = new Vector3(cup.X - tee.X, 0f, cup.Z - tee.Z);
        return toCup.LengthSquared() > 0.25f ? Ui.Wrap360(MathF.Round(Ball.BearingOf(toCup))) : 0f;
    }

    private static bool IsUsableId(string? id) => !string.IsNullOrWhiteSpace(id) && id.Trim().Length <= 64;

    /// <summary>A hand-edited file (a copied hole) can repeat an id: later copies get new ones.</summary>
    private static List<HoleData> UniqueIds(List<HoleData> holes)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var hole in holes)
        {
            while (!seen.Add(hole.Id))
                hole.Id = HoleData.NewId();
        }

        return holes;
    }

    /// <summary>A position from the file, or null if it is missing or not a finite number (e.g. 1e999 in a hand-edited file).</summary>
    private static Vector3? Finite(Vec3? v) =>
        v is { } p && float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z) ? p.ToVector3() : null;

    private static float Finite(float v, float fallback) => float.IsFinite(v) ? v : fallback;

    public static string Serialize(CourseData course) => JsonSerializer.Serialize(ToFile(course), Options);

    /// <summary>A course back from <see cref="Serialize"/> (the editor's undo history). Throws if the text isn't one.</summary>
    public static CourseData Deserialize(string json) =>
        FromFile(JsonSerializer.Deserialize<CourseFile>(json, Options) ?? throw new InvalidDataException("Empty course."));

    /// <summary>Reads a course file. Throws with a readable message if it isn't one.</summary>
    public static CourseData Load(string path)
    {
        var file = JsonSerializer.Deserialize<CourseFile>(File.ReadAllText(path), Options)
                   ?? throw new InvalidDataException("The file is empty.");
        if (!string.Equals(file.Format, CourseFile.FormatName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Not an XIV Golf course file.");
        if (file.Version > CourseFile.CurrentVersion)
            throw new InvalidDataException($"Made with a newer plugin version (course format {file.Version}).");

        var course = FromFile(file);
        course.SourcePath = path;
        return course;
    }

    /// <summary>Writes the course (layout only) to <paramref name="path"/>, via a temp file so a crash can't leave half a file.</summary>
    public static void Save(CourseData course, string path)
    {
        if (string.IsNullOrWhiteSpace(course.Id))
            course.Id = Guid.NewGuid().ToString("N");
        var tmp = path + ".tmp";
        try
        {
            File.WriteAllText(tmp, Serialize(course));
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            // Don't leave the half-written temp file behind.
            try
            {
                File.Delete(tmp);
            }
            catch
            {
                // best effort
            }

            throw;
        }

        course.SourcePath = path;
    }

    /// <summary>Longest file name taken from a course name (very long names would exceed the OS path limit).</summary>
    private const int MaxFileNameLength = 80;

    /// <summary>A file name from the course name, unique in the courses folder.</summary>
    public static string SuggestPath(CourseData course)
    {
        var name = string.IsNullOrWhiteSpace(course.Name) ? "Course" : course.Name.Trim();
        foreach (var ch in Path.GetInvalidFileNameChars())
            name = name.Replace(ch, '_');
        if (name.Length > MaxFileNameLength)
            name = name[..MaxFileNameLength].TrimEnd();
        var folder = CoursesFolder;
        var path = Path.Combine(folder, name + ".json");
        for (var i = 2; File.Exists(path); i++)
            path = Path.Combine(folder, $"{name} ({i}).json");
        return path;
    }

    /// <summary>
    /// Copies a course file from anywhere into the courses folder, so it's in the list from then on. Returns the
    /// course, and whether it was already there (the same file, or one with the same content: nothing is copied).
    /// Throws when it isn't a course file. Never overwrites a course.
    /// </summary>
    public static (CourseData Course, bool AlreadyThere) Import(string path)
    {
        var course = Load(path);
        var content = File.ReadAllText(path);
        foreach (var existing in Directory.EnumerateFiles(CoursesFolder, "*.json"))
        {
            if (string.Equals(Path.GetFullPath(existing), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase) ||
                File.ReadAllText(existing) == content)
                return (course, true);
        }

        File.Copy(path, SuggestPath(course));
        return (course, false);
    }

    /// <summary>A course found in the courses folder (layout loaded, or the error that stopped it).</summary>
    public sealed record Entry(string Path, CourseData? Course, string? Error);

    public static List<Entry> ListFolder()
    {
        var list = new List<Entry>();
        try
        {
            foreach (var path in Directory.EnumerateFiles(CoursesFolder, "*.json").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    list.Add(new Entry(path, Load(path), null));
                }
                catch (Exception ex)
                {
                    list.Add(new Entry(path, null, ex.Message));
                }
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning($"Could not list courses: {ex.Message}");
        }

        return list;
    }

    /// <summary>Problems that stop the course from being played (empty list = playable).</summary>
    public static List<string> Problems(CourseData course)
    {
        var problems = new List<string>();
        if (course.Holes.Count == 0)
            problems.Add("The course has no holes.");
        for (var i = 0; i < course.Holes.Count; i++)
        {
            var h = course.Holes[i];
            var name = string.IsNullOrWhiteSpace(h.Name) ? $"Hole {i + 1}" : h.Name;
            if (h.Tee == null)
                problems.Add($"{name} has no tee.");
            if (h.Cup == null)
                problems.Add($"{name} has no cup.");
        }

        return problems;
    }
}

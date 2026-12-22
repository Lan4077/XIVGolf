# Course files

A course is one `.json` file with the layout only: zone, names, par, positions, cup size and wind. Scores are never in it. To share a course, send the file. To add one you received, use **Import** on the Play tab.

The code is in `Course/CourseFile.cs`. Positions are the game's world coordinates in yalms, with Y up.

```json
{
  "Format": "xivgolf-course",
  "Version": 1,
  "Id": "3f0c9a1e5b8d4c7fa2e61b0d9c4a7e55",
  "Name": "Lighthouse Links",
  "Author": "Lan4077",
  "Description": "Three holes around the lighthouse.",
  "Territory": 135,
  "AllowStepBack": false,
  "Zone": "Lower La Noscea",
  "Holes": [
    {
      "Name": "Hole 1",
      "Par": 3,
      "Tee": { "X": 12.5, "Y": 40.1, "Z": -210.3 },
      "TeeYaw": 122,
      "Cup": { "X": 60.2, "Y": 38.7, "Z": -180.9 },
      "CupNormal": { "X": 0, "Y": 1, "Z": 0 },
      "CupRadius": 0.15,
      "Checkpoints": [
        { "Name": "CheckPoint 1", "Position": { "X": 40, "Y": 39, "Z": -195 }, "Radius": 15 }
      ],
      "Wind": { "Mode": "Random", "Kmh": 0, "Bearing": 0, "MinKmh": 5, "MaxKmh": 20,
                "AnyDirection": false, "ArcFrom": 300, "ArcTo": 60, "ChangeSeconds": 60 }
    }
  ]
}
```

- **`Territory`** is the zone (TerritoryType id). **`Zone`** is only there for people reading the file.
- **`Id`** stays the same when the file is renamed or moved, so your best scores follow the course.
- **`TeeYaw`** is the compass direction the tee box faces, in degrees (0 = north, 90 = east). Without it, the box faces the cup.
- **`Wind.Mode`** is `Fixed` (uses `Kmh`, and `Bearing`, the direction the wind blows towards) or `Random` (a new wind for every shot, from the ranges). `ChangeSeconds` is no longer used.
- Files are written through a temp file, so a crash can't leave half a file.
- Unknown fields are ignored. A file from a newer format version is refused with a message.
- **Old configs:** 0.7 moves the per-zone courses from older configs into course files once, named after their zone. Their per-hole bests move to the records.
- **`CupNormal`** is the direction the ground faces under the cup, so the cup lies flat on a slope.
- **`Checkpoints`** can also be rectangles: `"Shape": "Rectangle"` with `Width`, `Length` and `Yaw` (the compass direction the length runs along). Height never counts for a checkpoint.
- **`AllowStepBack`** lets players take back 1 or 2 shots, for a penalty.
- **`Version`** only goes up when older plugin versions could not read the file any more. New optional fields don't need it.

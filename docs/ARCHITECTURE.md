# Architecture

How XIV Golf is put together, for anyone who wants to read or change the source. About 23,000 lines of C#, one project, one assembly.

- [The idea in one minute](#the-idea-in-one-minute)
- [Folders](#folders)
- [What happens each frame](#what-happens-each-frame)
- [The life of a shot](#the-life-of-a-shot)
- [Ball, hole, game, course](#ball-hole-game-course)
- [The windows](#the-windows)
- [What is saved, and where](#what-is-saved-and-where)
- [What touches the game](#what-touches-the-game)
- [Rules the code follows](#rules-the-code-follows)
- [Where do I change...?](#where-do-i-change)
- [Assets](#assets)
- [File map](#file-map)

## The idea in one minute

The game keeps the collision mesh of the current zone in memory. The plugin casts rays against that mesh and simulates a ball on it, 120 steps per second. The ball is not a game object: it is a position in the plugin's own memory, drawn over the picture with ImGui.

Everything hangs off one class, `Plugin` (`Plugin.cs`). It creates the parts, runs them every frame and passes events between them.

```mermaid
flowchart TD
    Plugin([Plugin])
    Plugin --> Ball["Ball<br/>physics"]
    Plugin --> Course["CourseManager<br/>holes, rules, score"]
    Plugin --> Windows["Windows<br/>HUD, editor, settings"]
    Plugin --> Overlay["Overlay<br/>ball, tee, flag in the world"]
    Plugin --> Feedback["Feedback<br/>texts, sounds"]
    Plugin --> Emotes["EmotePlayer"]
    Ball --> Collision["WorldCollision<br/>raycasts"]
    Ball --> Surfaces["SurfaceResolver<br/>grass, sand, water"]
    Collision --> Game[(Game memory)]
```

## Folders

| Folder | Job | Needs the game? |
|---|---|---|
| `Physics/` | The ball: flight, bounces, rolling, the cup | No, only through `IWorldCollider` and `ISurfaceResolver` |
| `Geometry/` | Raycasts against the zone's collision, camera rays | Yes, reads game memory |
| `Surfaces/` | Turns a collision material into "grass", "sand", "water" | Reads the game's data files |
| `Course/` | Courses, files, the editor's undo, rounds, scores, wind | Only zone ids and your position |
| `Windows/` | Every ImGui window and the shot HUD | Through Dalamud |
| `Rendering/` | Everything drawn in the 3D world and on the minimap | Reads the camera |
| `Feedback/` | On-screen texts and sounds | Calls the game's sound functions |
| `Emotes/` | Emotes when you hit, hole out or land in water | Calls the game's emote functions |
| `tools/` | A Python copy of the physics for trying numbers offline | No |

## What happens each frame

Dalamud calls the plugin twice per frame.

**`Framework.Update` → `Plugin.OnFrameworkUpdate`: thinking.**

1. `Course.Update()`: wind, checkpoints, starting the next hole.
2. `Emotes.Tick()`, `Feedback.Tick()`, the server info bar entry.
3. `StepPhysics()`: runs `Ball.Step()` as many times as needed. The step is always 1/120 s, whatever the frame rate, so a shot goes the same way at 30 and at 144 fps.
4. `ModelBall.Update()`: moves the 3D ball model, if one is chosen.

**`UiBuilder.Draw` → `Plugin.OnDraw`: drawing.**

1. `Overlay.Draw()`: the course, the ball and the aim guide in the world.
2. `MiniMap.Draw()`: markers on the minimap.
3. `Feedback.Draw()`: the big on-screen texts.
4. `windowSystem.Draw()`: the windows.

## The life of a shot

```mermaid
sequenceDiagram
    participant You
    participant ShotInput
    participant Plugin
    participant Ball
    participant Course as CourseManager
    participant Feedback
    You->>ShotInput: hold, then let go
    ShotInput->>Plugin: Shoot(loft, power, spin)
    Plugin->>Ball: Hit(...)
    Plugin->>Course: OnHit(): +1 stroke
    Plugin->>Feedback: OnHit(): sound
    loop 120 times a second
        Plugin->>Ball: Step(): fly, bounce, roll
    end
    Ball-->>Plugin: FirstLanding, then ShotFinished or Holed
    Plugin->>Course: OnShotFinished() or OnHoled(): penalties, score
    Plugin->>Feedback: text and sound
```

- The **direction** comes from where you stand: `Plugin.Address()` takes the line from your character through the ball. The same method decides whether you may hit, and if not, why.
- `ShotInput` is only the input logic (what is held, how far the power has swept). It draws nothing. `ShotWindow` draws it.
- `Ball` raises its events after the step has finished, so a handler never sees a half-changed ball.

## Ball, hole, game, course

These four are easy to mix up:

| Class | What it is | Lives |
|---|---|---|
| `CourseData` / `HoleData` | The **layout**: tee, cup, checkpoints, wind | In a `.json` file |
| `Round` | **One hole being played**: strokes, penalties, checkpoints reached | In memory, until the hole ends |
| `GameSession` | **A game over all holes**: the scorecard, the state (`Playing`, `HoleDone`, `Finished`) | In memory, until the game ends |
| `CourseRecord` | Your **best scores** on a course | In the plugin config |

`CourseManager` owns all of them. It also holds the **editor's course**, which is separate from the course being played. Testing a hole in the editor creates a `Round` without a `GameSession`.

The ball's states (`BallState`):

```mermaid
stateDiagram-v2
    [*] --> None
    None --> Resting: placed
    Resting --> Flying: hit
    Flying --> Rolling: soft landing
    Rolling --> Flying: over an edge
    Rolling --> Resting: slow enough
    Rolling --> InHole: over the cup, slowly
    Resting --> InHole: gimme
    Flying --> Resting: lost or hazard, back to the last lie
```

**Undo in the editor** is simple on purpose: after each change the whole course is stored as JSON text (`EditorState`), 50 steps back. Undo loads the previous text. Code that changes the editor's course only has to call `MarkEdited()`.

## The windows

All windows use Dalamud's `WindowSystem`. Big ones are one class split over several files (`partial`), named after the part they draw.

| Window | Files | Shows |
|---|---|---|
| `MainWindow` | `MainWindow*.cs` | Play tab, Editor tab, the game in progress |
| `ShotWindow` | `ShotWindow*.cs` | The shot HUD: club, spin ball, power meter |
| `ShotCardWindow` | `ShotPieces.cs`, `ShotWindow.Card.cs` | The hole card next to it |
| `ResultsWindow` | `ResultsWindow.cs` | The card at the end of a game |
| `SettingsWindow` | `SettingsWindow*.cs` | Settings, and the Debug tabs |

`ShotWindow` has two looks. **Floating** is the default: `.Badge` (club and spin ball), `.Meter` (power) and `.Card`. **Panel** is the older one-window look, still available under Debug → Shot: `.Header`, `.Angle`, `.Pad` and `.Hold`.

Shared by all windows:

- `Ui.cs`: helpers (scaling, buttons, sliders, section titles) and the plugin's window style.
- `Palette.cs`: every colour. Gold means selected, amber costs strokes, red deletes or warns.
- `HudFonts.cs`: the game's two fonts, rebuilt when the text size changes.
- `HudText.cs`: texts used in more than one place.
- `Icons.cs`: the small icons, drawn with lines.

The 3D world is drawn by `Overlay`, also one class over several files. `Overlay.cs` holds the draw order. ImGui knows nothing about depth, so whatever is drawn later lies on top. `Projector` turns world positions into screen positions.

## What is saved, and where

| What | Where |
|---|---|
| Courses | `Courses/*.json` in the plugin's config folder. Format: [COURSE_FORMAT.md](COURSE_FORMAT.md) |
| Settings and best scores | The Dalamud plugin config, class `Configuration` |

Course files never contain scores, so they are safe to share. Best scores belong to a course's `Id`, so renaming or moving the file keeps them.

**Changing the config format:** raise `ConfigMigrator.CurrentVersion` and add a step there. New fields with a sensible default need no step.

## What touches the game

The plugin reads the game's memory a lot and changes very little. This is the complete list of what it does beyond reading and drawing its own overlay:

| What | Where | Seen by others? |
|---|---|---|
| Plays emotes, mode **Only me** (default) | `EmotePlayer` | No, an animation on your screen |
| Plays emotes, mode **Everyone** | `EmotePlayer` | **Yes.** It uses the game's own emote function, as if you clicked the emote |
| Plays the game's sounds | `SoundPlayer` | No |
| Shows the game's own centre-screen text | `Banners` | No |
| Opens the map with a flag | `MainWindow.Play` | No |
| Creates the 3D ball model (experimental looks) | `ModelBall` | No, a client-side object, removed on logout and zone change |
| Keeps collision loaded around a moving ball | `Plugin.KeepCollisionLoadedAroundBall` | No, one client-side field, put back afterwards |

It never moves your character, sends packets itself or hooks game functions.

The last row exists because the game loads collision only about 120 yalms around the camera, and a long shot would fall through the world. The plugin only ever enlarges that area. If anything else changes the value, it lets go at once. The comment above the method has the exact rules.

## Rules the code follows

- **Units** are yalms and seconds. One yalm is treated as one metre.
- **Directions** are compass degrees: 0 = north (−Z), 90 = east (+X). `Ball.LaunchDirection` and `Ball.BearingOf` convert.
- **Main thread only:** `ObjectTable.LocalPlayer` throws on any other thread, and **the plugin's constructor does not run on the main thread**. Don't read the character there.
- **Lock `Ball.Sync`** when reading several values of the ball outside the simulation.
- **Raycasts cost time.** The overlay has a budget per frame (`Overlay.Ground.cs`) and caches results.
- **One failing part must not take the rest down.** Event handlers catch and log their own errors, and the same error is logged once.
- **No fixed pixel sizes.** Windows go through `Ui.Px(...)`, and the HUD also follows the player's text size (`Fonts.Scale`).
- **Every window can be moved** by the player.
- **Comments say why,** not what.

## Where do I change...?

| I want to... | Go to |
|---|---|
| Change how the ball flies or rolls | `BallPhysicsSettings.cs` for numbers, `Ball.cs` and `FlightModel.cs` for the model |
| Change how a surface plays | `SurfaceKind.cs` (`SurfaceProfile.Defaults`) |
| Add a surface id | `SurfaceResolver.cs` (`KnownIds`) |
| Change a club | `ShotWindow.Angle.cs` (`LoftButtons`), letters in `ShotWindow.Badge.cs` |
| Change a penalty or a rule | `CourseSettings` in `CourseData.cs`, applied in `CourseManager.cs` |
| Add something to a hole | `HoleData` in `CourseData.cs`, `HoleFile` + `ToFile` + `FromFile` in `CourseFile.cs`, a control in `MainWindow.Editor.cs`, drawing in `Overlay.Course.cs` |
| Add a ball picture | `BallSkins` in `Configuration.cs`, and the file in `Assets/` |
| Add a setting | `Configuration.cs`, and a row in `SettingsWindow.Basic.cs` |
| Change which sound plays when | `SoundPlayer.cs` |
| Change an on-screen text | `HudText.cs`, shown by `FeedbackController.cs` |
| Add a `/golf` command | `Plugin.Commands.cs` |

**Debug mode** (Settings → Debug) helps a lot here. It shows what the surface under the mouse is, lets you change the physics while playing, and prints the numbers of each shot.

`tools/physics_sim.py` is a Python copy of the ball physics on made-up terrain, for trying numbers without the game. It has to be kept in step with `Ball.cs` by hand.

## Assets

The build copies everything in `XIVGolf/Assets/` next to the `.dll`. That folder is not in the repository, because the sounds and pictures belong to other people. The plugin runs without it.

To use your own, create the folder with files named like this:

- Ball pictures: `sphene.png`, `wuk_lamat.png`, `visna.png`. Transparent PNG, roughly round.
- Sound pack: `.wav` files. The names, and what each one plays on, are in `WiiGolfPack` in `Feedback/SoundPlayer.cs`.

## File map

**`XIVGolf/`**

| File | Does |
|---|---|
| `Plugin.cs` | Entry point: creates the parts, frame loop, hitting, ball events |
| `Plugin.Commands.cs` | The `/golf` command |
| `Configuration.cs` | Everything saved in the config, shot presets, the list of ball looks |
| `ConfigMigrator.cs` | Brings older configs up to date |
| `GolfChat.cs` | `[Golf]` lines in your own chat |

**`Physics/`**

| File | Does |
|---|---|
| `Ball.cs` | The ball: states, one simulation step, the cup, shot statistics |
| `FlightModel.cs` | Launch, drag, lift. Shared by the ball and the predictions |
| `BallPhysicsSettings.cs` | Every physics number, with its default |
| `TrajectoryPredictor.cs` | Where a shot would land, without collisions |
| `CarryTable.cs` | Distances for the marks on the power meter |
| `IWorldCollider.cs` | The interface the ball collides through |

**`Geometry/`**

| File | Does |
|---|---|
| `WorldCollision.cs` | Raycasts, camera rays, the loaded collision area |
| `SurfaceHit.cs` | What a ray hit: point, slope, material |
| `Triangle.cs` | A collision triangle |

**`Surfaces/`**

| File | Does |
|---|---|
| `SurfaceKind.cs` | The kinds of surface and how each one plays |
| `SurfaceResolver.cs` | Collision material → kind of surface |
| `SurfaceCatalog.cs` | Reads the game's own surface table |
| `SurfaceSettings.cs` | Your changes to surfaces, saved in the config |

**`Course/`**

| File | Does |
|---|---|
| `CourseData.cs` | Course, hole, checkpoint, best scores, rules |
| `CourseFile.cs` | The `.json` format: load, save, import, list |
| `CourseManager.cs` | The editor with undo, running a game, penalties, drops, checkpoints |
| `GameSession.cs` | A game over all holes and its scorecard |
| `Round.cs` | The hole being played, score names |
| `WindController.cs` | Fixed and random wind |

**`Windows/`**

| File | Does |
|---|---|
| `MainWindow.cs` | The main window: tabs, sizes |
| `MainWindow.Play.cs` | Course list, import, the game in progress |
| `MainWindow.Editor.cs` | The course editor |
| `ShotInput.cs` | Shot input logic, no drawing |
| `ShotWindow.cs` | The shot HUD: when it opens, layout |
| `ShotWindow.Badge.cs` | Club and spin ball |
| `ShotWindow.Meter.cs` | Power meter and swing button |
| `ShotWindow.Card.cs` | The hole card |
| `ShotWindow.Header.cs` | Scoreboard, pin distance, wind |
| `ShotWindow.Angle.cs` | The clubs. Panel look: club buttons |
| `ShotWindow.Pad.cs`, `ShotWindow.Hold.cs` | Panel look: shot pad and hold button |
| `ShotWindow.Verdict.cs` | What the last shot did |
| `ShotWindow.Text.cs` | Text measuring, colours |
| `ShotPieces.cs` | The hole card as its own movable window |
| `ResultsWindow.cs` | The card at the end of a game |
| `Scorecard.cs` | The scorecard table |
| `SettingsWindow.cs` | Settings: tabs, sizes |
| `SettingsWindow.Basic.cs` | Gameplay and Visuals tabs, Debug → Shot |
| `SettingsWindow.Feedback.cs` | Audio tab, on-screen text, sound browser |
| `SettingsWindow.Access.cs` | Accessibility tab, resetting a tab |
| `SettingsWindow.Debug.cs`, `SettingsWindow.Surfaces.cs` | Debug tabs |
| `SettingsWindow.Layout.cs` | Rows with a label and a control |
| `StatusEntry.cs` | The entry in the server info bar |
| `Ui.cs`, `Palette.cs`, `Icons.cs`, `HudFonts.cs`, `HudText.cs` | Shared style and helpers |

**`Rendering/`**

| File | Does |
|---|---|
| `Overlay.cs` | The frame and the draw order |
| `Overlay.Course.cs` | Cups, flags, checkpoints |
| `Overlay.Tee.cs` | The tee box |
| `Overlay.Ball.cs` | The ball, its trail, arrows at the screen edge |
| `Overlay.AimGuide.cs` | The ring and arrow around the ball |
| `Overlay.Arcade.cs` | Slope grid on the green, the intro of a hole |
| `Overlay.Picking.cs` | Placing things with the mouse |
| `Overlay.Inspector.cs` | Debug: the surface under the mouse |
| `Overlay.Ground.cs` | Raycast budget, shadows |
| `Overlay.Primitives.cs` | 3D lines, rings, labels |
| `Projector.cs` | World position → screen position |
| `MiniMap.cs` | Markers on the minimap |
| `ModelBall.cs` | The 3D ball models (experimental) |
| `WindStreaks.cs` | The white wind strands |
| `NativeInput.cs` | Mouse clicks on the world, which ImGui does not see |

**`Feedback/`**

| File | Does |
|---|---|
| `FeedbackController.cs` | Golf event → text and sound |
| `Reactions.cs` | How big each reaction is |
| `Banners.cs` | The big on-screen texts |
| `SoundPlayer.cs` | The game's sounds, and the sound pack |
| `CustomSoundPlayer.cs` | Plays `.wav` files |
| `BuiltInSounds.cs` | Small sounds made in code |

**`Emotes/`**

| File | Does |
|---|---|
| `EmotePlayer.cs` | Plays emotes, one at a time |

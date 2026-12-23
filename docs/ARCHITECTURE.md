# Architecture

How XIV Golf is put together, for anyone who wants to read or change the source. About 23,000 lines of C#, one project, one assembly.

- [The idea in one minute](#the-idea-in-one-minute)
- [Folders](#folders)
- [What happens each frame](#what-happens-each-frame)
- [The life of a shot](#the-life-of-a-shot)
- [The golf swing](#the-golf-swing)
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
| `Swings/` | The optional golf swing on your character, through Penumbra | Yes, plays an animation and moves the drawn character |
| `tools/` | A Python copy of the physics for trying numbers offline, and the script that builds the golf swings | No |

## What happens each frame

Dalamud calls the plugin twice per frame.

**`Framework.Update` → `Plugin.OnFrameworkUpdate`: thinking.**

1. `Course.Update()`: wind, checkpoints, starting the next hole.
2. `Emotes.Tick()`, `Feedback.Tick()`, the server info bar entry.
3. `Swings.Update()`: a golf swing in progress. It hits the ball when the club reaches it.
4. `StepPhysics()`: runs `Ball.Step()` as many times as needed. The step is always 1/120 s, whatever the frame rate, so a shot goes the same way at 30 and at 144 fps.
5. `ModelBall.Update()`: moves the 3D ball model, if one is chosen.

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

With the **golf swing** on, `Plugin.Shoot()` starts the swing instead and `Ball.Hit()` follows when the club reaches the ball, about 1.2 seconds later. Until then `Address()` says "Swinging...", so no second shot can start. If the ball was moved or the hole restarted meanwhile, nothing is hit and nothing is counted.

## The golf swing

```mermaid
flowchart LR
    Bin["swings.json<br/>recorded motion"] --> Take["SwingTake<br/>10 power levels"]
    Take --> Fitter["SwingFitter<br/>your skeleton"]
    Fitter --> Pap["PapWriter<br/>4 .pap files, one per club"]
    Pap --> Penumbra
    Slots["SwingSlots<br/>4 NPC animations"] --> Penumbra
    Penumbra --> Player["SwingPlayer<br/>plays, hits, cleans up"]
    Fitter -->|this shot's power| Player
```

- The game only plays animations it knows. So each swing stands in for an animation that only NPCs use, and Penumbra is asked to load our file in its place **during the swing only**, for your character's collection.
- `SwingFitter` runs once per skeleton, in the background. The files go to the plugin's config folder (`swings`).
- `SwingPlayer` recognises the running animation by its exact length, so it knows whether our file was really loaded. If not, the ball is hit without a swing after 0.7 seconds; after three failures in a row it stops trying.
- **Power** (`SwingTake.cs`): the ball's speed is power × a fixed maximum (`FlightModel.Launch`), so the club head's speed is in proportion too. A softer shot is a shorter swing in the same rhythm: the hands follow the recorded path but turn round earlier. Every level of a club has the same length and impact time. The file holds a medium swing; once the game plays it, `SwingPlayer` writes the motion for this shot's level over it in memory.
- **Tail and ears** (`SwingFitter.Tail.cs`): added to the finished swing, the rest of the body doesn't change. The tail is a chain simulated from the pelvis' motion, kept out of the legs and off the ground; `TailStyle` holds its looks (one for Au Ra, one for the others). Ears follow a fixed plan around the impact, for Miqo'te only: on other races the same bones carry ordinary ears.
- The place beside the ball is part of the animation (`SwingStance`): once our animation runs, its hip track is rewritten for this shot. The character's real position and facing stay as they are. Changing how the character is *drawn* doesn't work, the game sets that again every frame.
- **Joints** (`SwingFitter.Joints.cs`): shoulder, elbow, forearm and wrist angles as in medical tables, each in the frame of the bone before it: where the upper arm points, how high, its turn about its own axis; the elbow; the forearm's roll; the wrist's bend and tilt. Every angle has a comfortable and an outer range, and `Discomfort` rates a pose. `Spin` rates how fast upper arm and forearm turn about their own axes: past 10° a frame it gets expensive.
- **Club and elbows** (`SwingFitter.Arms.cs`): the recording has no club, so the hands are put on one. For every frame many ways to roll and lag the club and to point the elbows are rated by those joints, and the smoothest path through the best ones is used. A club that wavers spins the forearms, so its changes are expensive too. A putt keeps its forearms still.
- **The body's width** (`SwingBodies.cs`): a skeleton doesn't tell how thick its body is, so the chest, belly, head, forearms and thighs of each race are in a table of measured sizes. Upper arm, elbow, forearm and hands stay out of it; right at the armpit the arm may press against the chest, as a real one does.
- **Posture:** the golfer bends at the hips (`Lean`), not in the back, so that the arms hang free. The collarbones follow the arms by a rule measured in the game's own animations (`Collar`). `Settle` then looks for the place of the hands where both arms are most at ease: little twist in forearm and upper arm, little bend in the wrists, out of the body, near where the recorded golfer had his hands. That freedom is for low hands only: the higher they are, the closer they follow the recording, because at the top and in the finish his pose is the right one. After a change, look at pictures of the whole swing from the front and from the target, not only at the pose at the ball. The game's animations rarely bend a wrist more than 50°; if a change makes the wrists go far beyond that, the arms are reaching instead of hanging. Around the hit the knees and hips give a little, so that one club length reaches the ground there and at address. The ball lies where the club really comes through.
- **Hands** (`SwingFitter.Hands.cs`): fingers close until they touch the grip, and the hands slide apart until they no longer overlap. The upper thumb lies on the grip, under the lower palm.
- **Safety:** the character is looked up again every frame, and nothing is written to it once its model changed or a loading screen started. Every call to Penumbra may fail.
- **The club** (`ClubItem.cs`) is a scenery object (`BgObject`), as the Brio plugin spawns them. `ClubModel` builds the four models in code, `ClubFiles` writes them as .mdl and .tex files, laid out like a small piece of furniture whose material they borrow. Penumbra offers them to the game under made-up paths, through its base collection.
  - The plugin runs before the game moves the character on, so `ClubMotion` works out where the hands will be this frame.
  - Before loading anything, `ClubFiles.SameFormat` checks that the game still lays out such files the same way. A marker file (`club-item-first-try.txt`) tells whether an earlier try ended with the game closing.
  - Without the real object the overlay draws the club (`Overlay.Club.cs`, `ClubPainter`), hidden only by your own body.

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
| Plays the golf swing and writes the stance into that animation (off by default) | `SwingPlayer` | No |
| Asks Penumbra to replace one NPC animation during a swing | `PenumbraLink` | No |
| Keeps collision loaded around a moving ball | `Plugin.KeepCollisionLoadedAroundBall` | No, one client-side field, put back afterwards |

It never changes your real position, sends packets itself or hooks game functions.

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
| Change a swing or its timing | `tools/swings/make_swings.py` (`CLIPS`), then rebuild `swings.json` |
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
| `Overlay.Club.cs` | The club during a golf swing |
| `Overlay.Ground.cs` | Raycast budget, shadows |
| `Overlay.Primitives.cs` | 3D lines, rings, labels |
| `Projector.cs` | World position → screen position |
| `MiniMap.cs` | Markers on the minimap |
| `ModelBall.cs` | The 3D ball models (experimental) |
| `ClubModel.cs`, `ClubPainter.cs` | The golf clubs: 3D models, and their light and draw order |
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

**`Swings/`**

| File | Does |
|---|---|
| `SwingPlayer.cs` | Starts, follows and ends a swing; makes the files for your character |
| `PenumbraLink.cs` | Every call to Penumbra |
| `SwingSlots.cs` | Picks the NPC animations the swings stand in for |
| `SwingTake.cs` | Makes the swing for each power from the recorded full one |
| `SwingFitter.cs` | Fits a recorded swing to a skeleton: body, legs, head |
| `SwingFitter.Arms.cs` | Arms and club, within joint limits |
| `SwingFitter.Joints.cs` | Arm joints: angles, ranges, turning speed |
| `SwingFitter.Hands.cs` | Hands closing around the club |
| `SwingFitter.Tail.cs` | Tail and Miqo'te ears |
| `SwingBodies.cs` | How thick the body of each race is |
| `SwingStance.cs` | Where the golfer stands for a shot |
| `ClubItem.cs`, `ClubMotion.cs` | The club in the game's world, and where it has to be |
| `ClubFiles.cs` | Writes the club models in the game's file formats |
| `PapWriter.cs` | Writes the game's animation file format |
| `SwingClips.cs`, `swings.json` | The recorded swings |

**`Emotes/`**

| File | Does |
|---|---|
| `EmotePlayer.cs` | Plays emotes, one at a time |

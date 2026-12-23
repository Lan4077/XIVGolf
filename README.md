# XIV Golf

Turn any zone in Final Fantasy XIV into a golf course.

XIV Golf is a [Dalamud](https://github.com/goatcorp/Dalamud) plugin. The ball flies, bounces and rolls on the zone's real collision geometry: hills, stairs, roofs and water all count. Lay out your own courses, share them as small `.json` files and play them for a score. Singleplayer only.

## Install

1. In game, type `/xlsettings` and open the **Experimental** tab.
2. Add this address under **Custom Plugin Repositories** (no slash at the end) and save:
   ```
   https://raw.githubusercontent.com/Lan4077/XIVGolf/main/repo.json
   ```
3. Type `/xlplugins`, find **XIV Golf** and install it.
4. Type `/golf`.

## Play

1. Pick a course on the **Play** tab, or make one on the **Editor** tab: a tee, a cup and optional checkpoints and wind.
2. Walk up to your ball. Stand on the side you want to hit from: the shot goes from you through the ball.
3. Choose a club (Putter, Driver, Iron, Wedge) and set the spin on the ball if you want some.
4. Hold the button for power and let go to hit.

Want your character to swing a club? Install [Penumbra](https://github.com/xivdev/Penumbra) and switch on **Golf swing** in Settings → **Visuals**.

| Command | What it does |
|---|---|
| `/golf` | Opens the main window |
| `/golf settings` | Opens the settings |
| `/golf shot` | Opens or closes the shot window |
| `/golf back` | Puts the ball back at the last checkpoint or the tee (penalty) |
| `/golf drop` | Drops a stuck ball at your feet (penalty) |
| `/golf stop` | Ends the game |

## Build from source

You need the .NET 10 SDK, and XIVLauncher with Dalamud installed and started at least once.

```
dotnet build -c Release
```

The plugin ends up in `XIVGolf/bin/x64/Release/XIVGolf.dll`. To load it, add that path in `/xlsettings` → **Experimental** → **Dev Plugin Locations**.

The optional sound pack and the character ball pictures are not in this repository. Without them the plugin works, with the game's own sounds and the white ball. See [Assets](docs/ARCHITECTURE.md#assets).

## Understand the code

| Document | About |
|---|---|
| [Architecture](docs/ARCHITECTURE.md) | **Start here.** How the parts fit together, what each file does, where to change things |
| [Physics and surfaces](docs/PHYSICS.md) | The ball model, and how the plugin knows grass from sand |
| [Course files](docs/COURSE_FORMAT.md) | The `.json` format |
| [Changelog](docs/CHANGELOG.md) | What changed in each version |

## Is it visible to others?

No, with one exception you have to turn on. The ball, the course, the sounds and the texts exist only on your screen. If you set emotes to **Everyone**, your character performs real emotes that nearby players see. The details are in [What touches the game](docs/ARCHITECTURE.md#what-touches-the-game).

## License

[MIT](LICENSE). Use, change and share the code however you like, just keep the license text with it.

## Credits

- The minimap markers are ported from [MiniMappingway](https://github.com/jaycewhite/MiniMappingway) by jaycewhite (MIT). See [THIRD_PARTY_NOTICES](THIRD_PARTY_NOTICES.md).
- [Brio](https://github.com/Etheirys/Brio) was the reference for how client-side objects are set up (the 3D ball models).
- The golf swings come from the [CMU Graphics Lab Motion Capture Database](http://mocap.cs.cmu.edu), created with funding from NSF EIA-0196217. [XAT](https://github.com/Etheirys/XAT), [VFXEditor](https://github.com/0ceal0t/Dalamud-VFXEditor) and [Physis](https://github.com/redstrate/Physis) were the references for the animation file format.
- Sound playback uses [NAudio](https://github.com/naudio/NAudio) (MIT).

FINAL FANTASY XIV © SQUARE ENIX CO., LTD. This is an unofficial fan project, not affiliated with Square Enix.

# Physics and surfaces

How the ball moves (`Physics/`), and how the plugin knows what it is rolling on (`Surfaces/`). Every number here is a default from `BallPhysicsSettings.cs` or `SurfaceKind.cs` and can be changed while playing in Settings → Debug.

## The ball

It runs at a fixed 120 steps/s on the game thread. The ball collides with the zone only, so players and NPCs never block it.

| State | What happens each step |
|---|---|
| **Flying** | Gravity, air drag (`-k·|v|·v`, real golf-ball value) and Magnus lift from backspin. A ray cast along the motion catches hits, so the ball can't tunnel through geometry. |
| **Impact** | The velocity splits into a normal and a sliding part. The normal part bounces back × restitution. The sliding part loses Coulomb friction ∝ impact speed, capped at 2/7 of the sliding speed (after that, a real sphere just rolls), so even steep impacts keep moving forward. On walkable ground (slope ≤ 60°), soft impacts (< 1 y/s) stop bouncing and start rolling. Steeper surfaces are walls: bounce only. |
| **Rolling** | The ball is snapped onto the surface under it and moves in the surface plane. It accelerates downhill at 5/7·g·sin(slope), like a solid sphere rolling. Rolling resistance of μr·g·cos(slope) slows it but never pushes it backwards. Small creases in the tessellated terrain are followed without hopping. |
| **Rest** | A slow ball (< 0.15 y/s) stops and stays on slopes up to 8° (static friction). It also stays on steeper slopes if rolling resistance alone can hold it: with defaults, up to about 11.9°. Steeper than that, it rolls down. |

**Backspin / lift.** Each hit gives the ball backspin around a fixed horizontal axis across the shot. The amount is set by launch angle × power: 200 rpm per degree, most at 35°, fading to none at 90°, at most 8000 rpm. So a full drive at 12° gets about 2400 rpm. Spin makes lift at right angles to the flight path, `a = 0.5ρA/m · CL · |v|²` with `CL = 1.5 · (r·ω/|v|)`, capped at 0.2. Spin fades by 4 %/s in the air. It also acts on landings and bounces: backspin bites and can pull the ball back, topspin sends it on. A ball that starts rolling loses its spin.

**The spin you choose** is added on top. Left and right are draw and fade, up to 2000 rpm of sidespin at full power. Up and down change the backspin.

**Wind** is constant with height. Drag and lift use the speed relative to the air.

A ball that falls 300 y below its last resting spot counts as lost and goes back there. A shot longer than 90 s is stopped.

**The cup.** The ball drops in when its centre crosses the cup slower than the capture speed (5 y/s). A bit too fast and it lips out, faster still and it skims over. A ball that stops within 0.4 y of the cup is a gimme: one more stroke, and the hole is done.

## Surfaces

Each collision triangle carries a 64-bit *material*. **The low 5 bits are the surface id**, confirmed in game (`0x7005` and `0x6005` are both id 5, wood). The higher bits are flags. The plugin maps the id to a surface kind and uses that kind's ball physics.

**Surface ids confirmed in game** (`GameSurfaceResolver.KnownIds`):

| Id | Example material | Surface | Bounce | Bounce friction | Rolling resistance | Softness |
|---|---|---|---|---|---|---|
| 2 | 0x7002 | Grass | 0.30 | 0.80 | 0.15 | 0.10 |
| 3 | 0x7003 | Sand (footstep effect `foot_sand_b`) | 0.05 | 1.50 | 0.80 | 0.70 |
| 4 | 0x7004 | HardFloor (paving, stone plates, gravel) | 0.34 | 0.85 | 0.17 | 0.05 |
| 5 | 0x7005, 0x6005 | Wood | 0.50 | 0.35 | 0.05 | 0 |
| 6 | 0x7006 | Metal | 0.65 | 0.20 | 0.03 | 0 |
| 9 | 0x7009 | Sand | 0.05 | 1.50 | 0.80 | 0.70 |
| 10 | 0x700A | Carpet | 0.15 | 1.00 | 0.30 | 0.30 |
| 11 | 0x700B | Snow | 0.10 | 1.20 | 0.45 | 0.50 |
| 13 | 0x20700D | Water, shallow (footstep effect `foot_water_b`) | hazard | | | |

Dirt and Stone also have physics settings, but their ids aren't confirmed yet. Other grass ids may exist too. Label them in game as you find them.

**Flags:**
- **Water** is checked first, because water surfaces often also carry the unlandable bit. It counts as water if any of these holds:
  - The surface id is 13 (shallow water, e.g. `0x20700D`).
  - The id is 0 and the material has both `0x400` and `0x2000`. This is swimmable water: `0x606400`, `0xA06400` (found in game), and `0xB400` / `0xBC00` (fishable / divable water, per vnavmesh's notes). Ground has `0x7000` there instead, so it never matches.
  - The fishable bit is set (below).
  Zone walls (id `0x11`) are never water. Water always takes the ball on contact (+1, back to the last lie), even with per-surface physics off. Surfaces tab: *Water flags are water*.
- `0x200000` *unlandable* → **OutOfBounds**. The ball bounces and rolls on it normally, using the default physics. The shot only counts as out of bounds if the ball **comes to rest** on it; then it goes back to its last lie. A ball that bounces or rolls off onto playable ground is fine. This applies even with per-surface physics turned off.
- `0x8000` *fishable* → Water (hazard), on by default. Water has no single id, and this flag catches most open water. An id you've labelled yourself wins over it.

**How an id gets its kind:** your own label first, then the confirmed table above. Anything else uses the default physics. You can optionally guess unconfirmed ids from the game's `CollisionIdPallet` table, which gives each id a footstep particle (stone, leaf, sand, water, snow or dust). That's off by default because the particle doesn't reliably match the surface: id 9 is sand but uses the dust particle.

**The Surfaces tab** (Settings → Debug):
- *Right now:* the material, id, kind, where the kind came from, and the flags under you, under the ball and under the cursor.
- *Set id N = kind:* labels the surface you're standing on in one click.
- *Surface physics:* edits every kind's values, including whether it's a hazard.
- *Surface ids:* every id seen, with its source, a dropdown to override it, how often the ball has hit it, and its footstep effects from game data.

## Known limits

- The ball is drawn over the picture, so scenery in front of it does not cover it. It is dimmed instead.
- Fairway, rough and green look the same in the game's data, so they play the same.
- Not every surface id is known yet. Unknown ones use the default physics.
- A very long, very fast shot can arrive before the game has loaded the ground there. The ball then falls and comes back to its last spot.

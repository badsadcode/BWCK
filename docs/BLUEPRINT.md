# Blueprint format (`*.blueprint.json`)

A blueprint is a high-level, hand- or AI-written description of a level: rooms with doors, corridors, stairs,
entities, lights, notes. BWCK turns it into ordinary brushes and nodes that you can then tweak in the editor.

* **Editor:** `File ▸ Build from blueprint…` builds it and *links* it to the map. While
  `File ▸ Watch linked blueprints` is on, saving the JSON rebuilds the level live. `Ctrl+B` rebuilds by hand.
  Each rebuild is one undo step.
* **Command line:** `bwck-cli build level.blueprint.json level.bwmap` creates the map (or rebuilds into an
  existing one) and writes `level.brief.md` next to it.
* Everything a blueprint builds goes into **one group** tagged with the blueprint `id`
  (node property `bwck.blueprint`). A rebuild replaces **only that group**, so objects you add next to it
  survive. Edits made *inside* the group are lost on the next rebuild: move an object out of the group to keep it,
  or put the change in the blueprint.

See [`examples/outpost.blueprint.json`](../examples/outpost.blueprint.json) for a complete example.

## Conventions

* Units are meters. Y is up. North = −Z, south = +Z, east = +X, west = −X.
* `yaw` is in degrees: 0 faces −Z (north), 90 faces −X (west).
* Vectors are `[x, y, z]`. Some fields take `[x, z]` (marked 2D).
* Comments (`// …`, `/* … */`) and trailing commas are allowed.
* Errors name the item, e.g. `items[3] (room 'Lobby'): door/window side must be north…`.
  Unknown materials produce a warning, not an error.

## Top level

```jsonc
{
  "name": "Outpost",            // name of the built group
  "id": "outpost",              // rebuild key (defaults to name); keep it stable
  "mapName": "Outpost",         // optional: sets the map name
  "description": "…",           // optional: map description (only if the map has none yet)
  "defaults": { "material": "concrete", "floorMaterial": "metal_floor", "ceilingMaterial": "concrete",
                "wall": 0.25, "height": 3, "step": 0.25 },
  "materials": [ { "name": "hazard", "color": "#d8a020", "texture": "textures/hazard.png", "roughness": 0.8 } ],
  "environment": { "sunAzimuth": 220, "fogEnabled": true },   // any Environment property (by name)
  "items": [ … ]
}
```

`materials` and `environment` set properties by name, ignoring case: numbers, bools, strings, enums, hex colors
and `[x,y,z]` all work. A material that already exists is updated.

## Common item fields

Every item may have `type` (required), `name`, `tags` (a string or array), `props` (key/value object, stored
as node properties and exported to the engine), and `note` (free text, stored as the `note` property).

Shapes take `material` (defaults to `defaults.material`) and `role`
(`solid`, `visualOnly`, `collisionOnly`, `trigger`, `liquid`).

A **box spec** is either `"min": [..], "max": [..]` or `"pos": [..]` (the **bottom center**) plus `"size": [..]`.

## Item types

| type (aliases) | fields | builds |
|---|---|---|
| `box` (`block`, `platform`) | box spec, `yaw` | one brush |
| `ramp` (`wedge`) | `from` (bottom start, center), `to` (top end, center), `width` = 2 | a wedge rising from `from` to `to` |
| `stairs` | `from`, `to`, `width` = 2, `step` = defaults.step | a group of steps |
| `pillar` (`cylinder`) | `pos` (bottom center), `radius` = 0.5, `height`, `sides` = 12 | a cylinder brush |
| `room` | box spec (the **interior**), `wall`, `floorMaterial`, `ceilingMaterial`, `floor`/`ceiling` (bool), `doors`, `windows` | floor, ceiling and 4 walls (named by side) outside the interior box, with openings cut in |
| `corridor` | `points` (2D `[x,z]` at `y`, or 3D), `width` = 3, `height`, `wall`, `openStart`/`openEnd` = true, materials as for room | a hollow tube. Segments must run along X or Z and be level; use stairs between levels |
| `carve` | box spec | subtracts the box from every brush built **so far** in this blueprint |
| `entity` | `class` (required), `pos`, `yaw`, `props`, `brushes` (items, for brush entities like triggers/doors; see below) | an entity |
| `light` | `kind` (`point`/`spot`/`sun`), `pos`, `color`, `intensity`, `range`, `angle`, `pitch`, `yaw`, `shadows` | a light |
| `model` (`prop`) | `asset` (path from the project root), `pos`, `yaw`, `scale` (number or vector), `collision` (`none`/`convex`/`trimesh`), `tint` | a GLB/OBJ prop |
| `note` / `placeholder` | `pos`, `yaw`, `text`, `kind` (`note`, `todo`, `question`, `idea`, `issue`), `wants`, `author` = "Sage", `size` (0 = point, else area box centered on pos), `done` | an editor-only marker (not exported) |
| `path` / `road` | `points` (3D), `closed`, `purpose`, `width` (road = 7), `material` (road) | waypoints or a road mesh |
| `terrain` | `size` = 256, `resolution` = 129, `material`, `pos`, `height`, `hills` `[{at (2D), radius, height}]`, `noise {amplitude, scale, seed}`, `flatten` `[{min (2D), max (2D), height}]`, `collision` | a heightmap |
| `group` | `pos`, `yaw`, `items` | a group; its items are local to it |
| `repeat` | `count`, `step` (vector), `yawStep`, `item` or `items` | copies offset by `step·i` |
| `generated` | `preset` (compact, classic, bunker, fortress, industrial, compound, techbase, runekeep, outpost, grand, facility, complex, dungeon, wizard, market, arena, ctf, duel, explore, station), `seed`, `pos`, `yaw`, `mapSize`, `storeys`, `keys`, the dials (`scale`, `openness`, `verticality`, `claustrophobia`, `combat`, `exploration`, `loopiness`, `regularity`, `spaciousness`, `variety`: 0–1), `wallThickness` = 0.5, `lights` = true, `planNotes` = true, `settings` (any generator setting by name, see `src/BWCK.Generator/PARAMETERS.md`) | a whole generated level: one group with a sub-group per room and corridor (see below) |

### Brush entities (triggers, doors…)

`brushes` are built **in the entity's local space** when the entity has a `pos`, just like a group's items.
Leave `pos` out and write the brushes in normal coordinates instead. The entity is then placed at the bottom
center of its brushes. That is usually what you want for triggers:

```jsonc
{ "type": "entity", "class": "trigger_volume", "props": { "target": "lava_damage" },
  "brushes": [ { "type": "box", "role": "trigger", "material": "trigger", "min": [-14, 0, 2.5], "max": [-4.5, 1.5, 9] } ] }
```

### Doors and windows

```jsonc
"doors":   [ { "side": "east", "offset": 0, "width": 1.2, "height": 2.2 } ],
"windows": [ { "side": "west", "offset": -2, "width": 1.5, "height": 1.2, "sill": 1 } ]
```

`side` is `north`, `south`, `east` or `west`. `offset` moves the opening along the wall from its center (along
+X for north/south walls, +Z for east/west walls). A door that leads into a corridor should be as wide as the
corridor's inside.

### Connecting rooms with corridors

A room's walls sit **outside** its interior box. So a room whose interior ends at `x = 0` (wall 0.25), with an
east door, is reached by a corridor that starts at the wall's outer face, `x = 0.25`. Open corridor ends
(`openStart`/`openEnd`) cut a little past the wall thickness, so the two always join. The example's lobby,
corridor and hall work this way.

### Generated levels

`{"type": "generated", "preset": "dungeon", "seed": 7, "pos": [0, 0, 0]}` runs the built-in level generator
(File ▸ Generate level… in the editor, `bwck-cli generate` on the command line) and puts the level here.
Same preset + seed + settings = the same level. Use it for the bones of a level and build the special parts
by hand next to it:

```json
{ "name": "Crypt", "items": [
  { "type": "generated", "name": "Crypt", "preset": "dungeon", "seed": 7, "storeys": 2,
    "settings": { "arch_style": "gothic", "pillars": false } },
  { "type": "room", "name": "Boss hall", "min": [60, 0, -10], "max": [80, 12, 10] }
] }
```

Inside the group: `Room 3 (combat)`, `Corridor 2`… each with its floors, walls, ceilings, lights and entities
(doors are `func_door`, lifts `func_platform`, the exit a `trigger_volume` with `event=exit`, keys `pickup`
with `item=key`; other markers keep the generator's kind as their class). A `Plan` group holds notes with the
critical path. Units are already meters, Y up.


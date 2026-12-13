# BWCK.Generator — the built-in level generator

BWCK's own procedural level generator. It started as a **fork of NoorLevel**, the C# port of Tom's
[BadLevel](https://github.com/badsadcode/BadLevel) (forked at BadLevel `d9abb35`, 2026-11-22).

**BadLevel / NoorLevel is used by several games and must not change.** This copy is ours: change it freely to
suit BWCK. Nothing needs to stay compatible with NoorLevel (seeds may give different levels after our
changes; that's fine, as long as one version of BWCK always gives the same level for the same settings).

## Layout

```
BWCK.Generator/
  Bwck/                 the BWCK glue (start here)
    LevelGenerator.cs   GeneratorSettings → Level → BWCK GroupNode (+ materials, lights, plan notes)
    BlueprintGenerator  the "generated" blueprint item (registered at startup by the CLI and the editor)
  Export/Brushes.cs     the generator's spans → convex brushes (changed for BWCK, see below)
  *.cs, Spaces/         the generator itself, as forked (namespace renamed NoorLevel → BWCK.Generator)
  PARAMETERS.md         every generator setting by name (for "settings": {...} and key=value on the CLI)
```

Dropped from the fork: NoorLevel's exporters (.map/WAD, glTF, OBJ, STL, JSON, SVG, NoorEngine) and the
previewer API. BWCK has its own export.

## How a level becomes BWCK nodes

1. `LevelGenerator.Generate(settings)`: a preset (`Recipes.Presets`) with its dials, compiled to a `GenConfig`
   (~85 settings), then generated and validated (finishable, keys before doors, player fits everywhere).
2. `Export.Brushes.Build(level, shell)`: the level is open **spans** per grid column; everything else is solid.
   This turns the solid into convex brushes: boxes, 45° prisms, sloped vaults (sloped bottom) and ramps
   (sloped top).
3. `LevelGenerator.ToGroup`: brushes → `BrushNode`s (convex hull of their corners, origin at the bottom centre,
   faces get `gen_floor` / `gen_wall` / `gen_ceiling` / `gen_sky` by role), grouped per owner; liquids;
   entities → `EntityNode`s / brush entities; lights → `LightNode`s; a `Plan` group of notes.

Units: the generator works in Quake units, **Z up, 32 units = 1 m**. BWCK: meters, Y up.
`(x, y, z) → (x / 32, z / 32, -y / 32)`. Quake `angle` a (0 = east, counter-clockwise) → BWCK yaw `a - 90`.

## What we changed in the fork

- **Brushes have an owner** (`Brush.Owner`: `room:5`, `corridor:3`, `vista:1`…) and never merge across owners,
  so every room's floors and walls are their own group in the editor.
- **Hollow shell** (`Brushes.Build(level, shell)`): with `shell > 0` only solid within that many units of open
  space is kept (walls, floors and ceilings of that thickness) instead of one block from the lowest to the
  highest point. `GeneratorTests.ShellIsSealed` checks it stays sealed.
- **Material themes** (`GeneratorSettings.Themes`, e.g. `"concrete,lab,lab,office"`): each room picks one by
  seed and room id; its floor, walls and ceiling become `gen_<theme>_floor` / `_wall` / `_ceiling` so a game can
  texture rooms differently. Corridors, stairwells, ladder shafts and the shell use the first theme; repeat a
  name to make it more common. Empty (the default) keeps the plain `gen_*` names. `GeneratorTests.MaterialThemesPerRoom`.

Keep this list up to date when you change generator behaviour.

## Ideas (see docs/ROADMAP.md)

Per-game entity classes, themes chosen by room kind (not just by seed), regenerate one room, generate into a
hand-drawn outline, outdoor presets on terrain.

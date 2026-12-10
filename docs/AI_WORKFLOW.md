# Working on levels together (Tom ↔ Sage)

BWCK is built so a human and an AI can work on the same level. The human sees and tweaks it in the editor. The
AI reads and writes plain text files. There are three channels, plus `diff` for the way back.

```
            notes & placeholders (in the map)
   Tom  ─────────────────────────────────────────▶  level.brief.md  ──▶  Sage reads it
 (editor)                                                                  │
    ▲                                                                      │ writes
    │        live rebuild when the JSON changes                            ▼
    └──────────────────────────────────────────  level.blueprint.json  ◀───┘
                    renders (RenderSmokeTest) let Sage "see" the result
```

## 1. Tom → Sage: notes and placeholders

In the editor, press **O** (Note tool) or use the **Notes** tab:

* **Click** to drop a point note, **drag** to mark an area (e.g. "this whole yard needs cover").
* A **Placeholder** is a note that says what belongs there: set *Wants here* to `enemy: sniper`, `ladder`,
  `door: locked (red key)`, `pickup: ammo`… Its rotation is the facing direction, shown by an arrow.
* Other kinds: *Todo*, *Question*, *Idea*, *Issue*. Mark one done with **✓ Done** in the Notes tab.
* The text field is multi-line (**Ctrl+Enter** commits). Extra key/values go in *Properties*.

Notes are editor-only: they are saved in the `.bwmap` but never exported to the game.

## 2. The brief: `level.brief.md`

Every **save** writes `<map>.brief.md` next to the map (turn it off in World ▸ Export ▸ *Write AI brief*).
`File ▸ Copy AI brief to clipboard` copies it for a chat. You can also run `bwck-cli describe level.bwmap`.

The brief is written for an AI reader. It lists:

1. Notes & placeholders first, each with position, facing yaw, area, text and the room/group it is in.
2. The layout outline: groups, brushes and their bounds and materials. Blueprint groups are marked.
3. Entities, triggers, lights, props, paths, terrain, materials (with use counts) and environment.

All in world coordinates, with the axis conventions spelled out at the top.

## 3. Sage → Tom: blueprints

Sage writes a `*.blueprint.json` (see [BLUEPRINT.md](BLUEPRINT.md)): rooms with doors, corridors, stairs,
entities, lights, and notes back to Tom (`"type": "placeholder"`, `"author": "Sage"`).

* Tom: `File ▸ Build from blueprint…` once. The blueprint stays linked. With *Watch linked blueprints* on,
  every save of the JSON rebuilds the level in the open editor (one undo step each).
* Rebuilding replaces only the blueprint's own group. Anything Tom adds outside it is kept.
  To keep a tweak to a blueprint object, drag it out of the blueprint group in the outliner, or tell Sage.

## 4. The round trip: Sage blocks out, Tom tweaks

The other direction works too. Sage makes the first blockout, Tom shapes it, and they go back and forth:

1. Sage writes a blueprint and builds it: `bwck-cli build blockout.blueprint.json level.bwmap`.
2. Tom opens `level.bwmap`, uses **File ▸ Unlink blueprints** (from now on the map is the source, not the
   JSON, so a rebuild can never undo his work), tweaks it and leaves notes. Then he saves and sends it back.
3. Sage reads what changed, not the whole level again:

   ```
   $ bwck-cli diff level_v1.bwmap level_v2.bwmap
   Added     note (Tom) at (15, 1, 5): "too long, cut in half?"
   Moved     group "Hall" 2 m east (with its 2 children)
   Resized   brush "Corridor" 14 → 10 m east-west (east side 4 m west)
   Changed   light "Lamp" Intensity: 1.5 → 3
   Added     brush "Ramp" at (8, 0.5, -3), size (2, 1, 2)
   Deleted   brush "Pillar 3"
   ```

4. Sage adds new parts as new blueprint groups (a separate `.blueprint.json`, e.g. "west wing") and never
   regenerates Tom's part. Small fixes to Tom's part are listed in the reply so Tom can make them, or done
   straight in the `.bwmap` when Tom doesn't have it open.

The game always loads the exported `.glb`, never geometry typed into code, so the map stays the one
source of truth. Keep the versions (`_v1`, `_v2`… or git history) so there's always something to diff against.

How `diff` pairs things up: by id, then by type + name + parent for what's left (blueprint rebuilds give
fresh ids), nearest first when a name repeats. A group that moved is one line, not one per brush inside it.

## 5. Generated levels

The built-in generator (`src/BWCK.Generator`, forked from Tom's BadLevel/NoorLevel) makes whole blockouts:
File ▸ Generate level… (preset, seed, dials; Generate again replaces the last one), a `"generated"` blueprint
item, or `bwck-cli generate dungeon 7 level.bwmap Storeys=2`. The result is plain brushes grouped per room,
so the round trip above works on it unchanged: generate, unlink/tweak, `diff`.

Several levels in one map: untick "Replace the last generated level" and each new one lands 16 m east of
what's there, as its own group. Join them with the Connect tool (J): a corridor between two walls (doorways
cut, stairs or ramp for height changes) or a `teleporter` → `teleport_destination` pair (`target`/`targetname`).
In the brief, big groups show up as one summary line per room ("14 brushes (Floor ×4, Wall ×8…)").

## 6. Code-driven levels

When a game's level is generated in code, export it from the game as a blueprint, or have Sage write one
that mirrors the code. Then open it in BWCK to look at it and leave notes, and Sage folds the notes back into
the code.

## For Sage: the loop

```bash
# build (or rebuild) a map from a blueprint; writes level.brief.md too
dotnet run --project tools/BWCK.Cli -- build level.blueprint.json level.bwmap
```

```bash
# read Tom's notes and the layout
dotnet run --project tools/BWCK.Cli -- describe level.bwmap
```

```bash
# a generated blockout to start from (any GeneratorSettings property or generator setting as key=value)
dotnet run --project tools/BWCK.Cli -- generate classic 7 level.bwmap MapSize=80 Combat=0.8
```

```bash
# what did Tom change since the version I sent?
dotnet run --project tools/BWCK.Cli -- diff level_v1.bwmap level_v2.bwmap
```

```bash
# look at it: overview, top-down, and a view from each player_start (PNGs)
xvfb-run -a -s "-screen 0 1280x1024x24" dotnet run --project tools/RenderSmokeTest -- out level.bwmap
```

```bash
# export for the game
dotnet run --project tools/BWCK.Cli -- export level.bwmap level.glb
```

Tips:

* Handle every open placeholder. Put the real thing in its place (an entity, a ladder brush entity, an
  enemy spawn…), then mark the note done (`"done": true`) or remove it. Answer questions with a note of your own.
* Don't edit the `.bwmap` by hand while Tom has it open. Change the blueprint and let the watcher rebuild.
* Check the renders before handing over: an unconnected corridor or a floating ramp is obvious from above.

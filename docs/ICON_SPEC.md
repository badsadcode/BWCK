# BWCK icon set: brief for Sparky

> **Delivered** (v1, 125 designs) and in use: see `art/icons/`. Keep this file as the list of ids; new icons get a new row.

Hi Sparky! 👋 This is a list of button icons for **BWCK (Bad Worlds Creation Kit)**, the level editor from
Bad Ideas Works. Tom builds game levels in it, and Sage (the AI who writes its code) wires the icons into the UI.
Some of these features exist today, and some are planned, so the set can grow with the app.

Think *TrenchBroom / Blender / Hammer toolbar*, but friendlier: clean, readable at small sizes, a little bit of
personality. No photorealism.

---

## 1. Style

| | |
|---|---|
| **Look** | Flat line icons with a **single accent fill** where it helps (the "thing" the tool makes or touches). Rounded line caps and joins. |
| **Background** | The UI is **dark** (see palette). Icons sit on `#2B2D31` (panels) and `#383A40` (buttons). They must also stay readable on hover `#45474E`. |
| **Line colour** | `#E3E5E8` (main text colour). Secondary details: `#9DA1A8`. |
| **Accent** | One accent per icon, from its **category colour** (table below). The studio accent `#E8782A` (orange) is for "the main action" icons: Save, Export, Play. |
| **Perspective** | 3D objects (brushes, stairs, cylinders) in a **simple isometric-ish 3/4 view**, the same angle in every icon. 2D concepts (grid, snap, align) straight on. |
| **Detail** | It must read at **16 px**. If a detail disappears at 16 px, drop it. At most 3–4 shapes per icon. |
| **Consistency** | The same "cube" shape everywhere a brush appears; the same "cursor arrow" everywhere selection appears; the same small **"+" badge** (bottom right) for "create / add". |
| **Text** | No letters in icons, except where a letter *is* the symbol (none needed so far). |

### Category colours (accent fill)

| Category | Colour | Used for |
|---|---|---|
| Select & transform | `#4FA3FF` blue | select, move, rotate, scale, gizmo modes |
| Geometry / brushes | `#E8782A` orange | brush shapes, CSG, clip, vertex edit |
| Surfaces & materials | `#C77DFF` violet | surface tool, UV, materials, textures |
| World | `#5CC26E` green | terrain, paths, roads, scatter, water |
| Gameplay & entities | `#FF5C7A` pink-red | entities, triggers, spawns, pickups, enemies |
| Lighting & environment | `#FFD24A` yellow | lights, sun, sky, fog |
| Notes & collaboration | `#40E0A0` mint | notes, placeholders, blueprints, AI brief |
| Play / preview | `#E8782A` orange | walk, fly, drive |
| View & file | none (line only) | file, edit, view and layout icons |

---

## 2. Technical requirements

* **Master format: SVG**, 24 × 24 viewBox, 2 px padding (artwork inside 20 × 20), 1.5 px strokes, no embedded
  bitmaps, no text elements, no filters/blur.
* **Also export PNG** (transparent) at **16, 24, 32 and 48 px**. 48 px is the 2× of 24 px.
* **File names:** `category-name.svg` and `category-name@24.png`, lower-case with dashes. Use the ids from the
  tables below, e.g. `tool-brush.svg`, `brush-cylinder@48.png`.
* **States:** one design per icon. The app draws hover/active/disabled itself (tint/opacity), so no separate
  state files. Keep the accent fill a solid colour so it can be re-tinted.
* **Deliver:** a zip with `svg/` and `png/16 … png/48` folders, plus one **contact sheet** (all icons on the dark
  background at 24 px and 48 px, with their ids) so Tom can review the set at a glance.

---

## 3. The icons

Status: ✅ exists in the app today · 🔜 planned soon · 💡 future idea.
**Do ✅ first**, then 🔜, then 💡 if you're having fun.

### A. Main tools (left toolbar, the most important set)

| id | Name (shortcut) | What it does | Visual idea | Status |
|---|---|---|---|---|
| `tool-select` | Select (Q) | Click objects to select them | Cursor arrow | ✅ |
| `tool-move` | Move (W) | Drag objects along axes | Four-way arrow cross | ✅ |
| `tool-rotate` | Rotate (E) | Rotate objects | Circular arrow around a dot | ✅ |
| `tool-scale` | Scale (R) | Resize objects | Small box → bigger box with diagonal arrow | ✅ |
| `tool-brush` | Brush (B) | Draw a new solid block | Cube with a "+" badge | ✅ |
| `tool-surface` | Surface (U) | Pick and edit single faces (materials, UVs) | Cube with one face highlighted violet | ✅ |
| `tool-clip` | Clip (C) | Slice a brush with a plane | Cube cut by a diagonal dashed line, knife or scissors hint | ✅ |
| `tool-entity` | Entity (N) | Place gameplay objects | Small figure/pawn on a base with "+" | ✅ |
| `tool-light` | Light (L) | Place lights | Light bulb with rays | ✅ |
| `tool-terrain` | Terrain (T) | Sculpt the ground | Rolling hill silhouette with a brush circle | ✅ |
| `tool-path` | Path / road (P) | Draw roads and waypoint paths | Curvy line with dots (nodes) | ✅ |
| `tool-note` | Note (O) | Drop a note or placeholder for Sage | Map pin with a speech bubble or folded corner | ✅ |
| `tool-vertex` | Vertex edit (V) | Drag corners and edges of brushes | Cube wireframe with fat corner dots | ✅ |
| `tool-connect` | Connect (J) | Join two rooms or two generated levels with a corridor or a teleporter | Two small room squares linked by a bent corridor, a door gap at each end | 🆕 needed |
| `connect-corridor` | Connect ▸ Corridor | Connect tool mode: build a corridor | Bent tube / corridor with stairs in the middle | 💡 |
| `connect-teleporter` | Connect ▸ Teleporter | Connect tool mode: teleporter pair | Two rings (pads) with a dotted arc between them | 💡 |
| `tool-measure` | Measure | Measure distances and heights | Ruler / tape with arrows | 🔜 |
| `tool-prefab` | Prefab | Place reusable groups | Stacked boxes with a link chain | 🔜 |
| `tool-scatter` | Scatter | Paint trees and rocks onto terrain | Spray can or brush dropping small tree/rock dots | 🔜 |
| `tool-paint` | Terrain paint | Paint grass/dirt/rock layers on terrain | Paint roller over a hill | 🔜 |
| `tool-water` | Water | Place lakes, rivers, sea level | Waves inside a box | 💡 |
| `tool-spline-mesh` | Spline mesh | Bend fences, pipes, walls along a curve | Curve with repeated segments | 💡 |
| `tool-decal` | Decal | Stick a picture (graffiti, cracks) onto a surface | Sticker with a peeling corner | 💡 |

### B. Brush shapes (Brush tool options)

| id | Shape | Visual idea | Status |
|---|---|---|---|
| `brush-box` | Box | Cube | ✅ |
| `brush-cylinder` | Cylinder | Cylinder | ✅ |
| `brush-cone` | Cone | Cone | ✅ |
| `brush-wedge` | Wedge / ramp | Triangular prism (ramp) | ✅ |
| `brush-sphere` | Sphere | Faceted ball (low-poly look, it's made of flat faces) | ✅ |
| `brush-stairs` | Stairs | Staircase block | ✅ |
| `brush-arch` | Arch | Doorway arch | ✅ |
| `brush-pyramid` | Pyramid | Pyramid | 💡 |
| `brush-spiral-stairs` | Spiral stairs | Spiral staircase | 💡 |

### C. Geometry operations (CSG and transform)

| id | Name (shortcut) | What it does | Visual idea | Status |
|---|---|---|---|---|
| `csg-carve` | Carve (Ctrl+K) | Subtract the selection from brushes it touches | Box with a bite taken out by a smaller box | ✅ |
| `csg-hollow` | Hollow (Ctrl+Shift+H) | Turn a solid block into a room | Cube shown as a thick-walled shell, open on top | ✅ |
| `csg-merge` | Merge | Join brushes into one convex shape | Two boxes → one outline | ✅ |
| `csg-intersect` | Intersect | Keep only the overlap | Two overlapping squares, overlap filled | ✅ |
| `xf-rotate-90` | Rotate 90° | Quarter turn | Cube with 90° arc arrow | ✅ |
| `xf-flip` | Flip / mirror | Mirror the selection | Shape with a dashed mirror line and its reflection | ✅ |
| `xf-snap` | Snap to grid | Align to the grid | Magnet over grid dots | ✅ |
| `xf-drop` | Drop to floor | Let objects fall onto what's below | Box with down arrow onto a line | ✅ |
| `xf-align` | Align | Line objects up | Three bars aligned to a line | 🔜 |
| `xf-distribute` | Distribute / array | Make copies in a row or circle | Three evenly spaced boxes | 🔜 |
| `xf-pivot` | Pivot mode | Choose the rotation point | Crosshair dot with small orbit | 🔜 |

### D. Edit and organise

| id | Name | Visual idea | Status |
|---|---|---|---|
| `edit-undo` | Undo | Curved arrow left | ✅ |
| `edit-redo` | Redo | Curved arrow right | ✅ |
| `edit-duplicate` | Duplicate | Two overlapping rectangles | ✅ |
| `edit-delete` | Delete | Bin | ✅ |
| `edit-group` | Group | Dashed box around two shapes | ✅ |
| `edit-ungroup` | Ungroup | Dashed box breaking apart | ✅ |
| `edit-tie-entity` | Tie to entity | Cube + pawn linked | ✅ |
| `edit-hide` | Hide / show | Eye / crossed eye (two files: `edit-hide`, `edit-show`) | ✅ |
| `edit-lock` | Lock / unlock | Padlock closed / open (two files: `edit-lock`, `edit-unlock`) | ✅ |
| `edit-select-same-material` | Select same material | Cursor + paint swatch | ✅ |
| `edit-layers` | Layers | Stacked sheets | 🔜 |

### E. Play / preview

| id | Name (shortcut) | Visual idea | Status |
|---|---|---|---|
| `play-walk` | Walk (F5) | Walking figure / footprints | ✅ |
| `play-fly` | Fly (F6) | Paper plane or a camera with wings | ✅ |
| `play-drive` | Drive (F7) | Small car | ✅ |
| `play-stop` | Stop preview (Esc) | Square stop symbol | ✅ |
| `play-in-godot` | Run in Godot | Play triangle + small game controller | 💡 |

### F. File and export

| id | Name | Visual idea | Status |
|---|---|---|---|
| `file-new` | New map | Page with folded corner + "+" | ✅ |
| `file-open` | Open | Open folder | ✅ |
| `file-save` | Save | Floppy disk (yes, still) | ✅ |
| `file-export` | Export glTF | Box with arrow leaving it (orange accent) | ✅ |
| `file-import-model` | Import model | Box with arrow entering it | ✅ |
| `file-reload` | Reload project | Circular arrows | ✅ |
| `gen-level` | Generate level | The built-in level generator (File ▸ Generate level…) | A die (dice) with a tiny floor plan on its face, orange accent | 🆕 needed |
| `gen-seed` | New seed | Roll another random seed | A single die mid-roll, motion lines | 🆕 needed |
| `file-godot` | Godot addon / project | Neutral game-engine "robot head" or gear, **not** the actual Godot logo | 💡 |

### G. View

| id | Name | Visual idea | Status |
|---|---|---|---|
| `view-frame` | Frame selection | Corner brackets around a dot | ✅ |
| `view-maximize` | Maximize viewport | 2×2 grid → one big square | ✅ |
| `view-reset-camera` | Reset cameras | Camera with circular arrow | ✅ |
| `view-grid-smaller` | Grid smaller (`[`) | Dense grid with minus | ✅ |
| `view-grid-bigger` | Grid bigger (`]`) | Sparse grid with plus | ✅ |
| `view-lit` | Lit mode | Shaded sphere | ✅ |
| `view-unlit` | Unlit mode | Flat-coloured sphere | ✅ |
| `view-wireframe` | Wireframe mode | Wireframe sphere | ✅ |
| `view-3d` | 3D view | Perspective cube | ✅ |
| `view-top` | Top view | Square with arrow pointing down at it | ✅ |
| `view-front` | Front view | Square seen from the front with arrow | ✅ |
| `view-side` | Side view | Square seen from the side with arrow | ✅ |
| `view-helpers` | Show helpers | Eye + small pawn | ✅ |

### H. Panels (tab icons)

| id | Panel | Visual idea | Status |
|---|---|---|---|
| `panel-outliner` | Outliner | Tree list (indented lines) | ✅ |
| `panel-assets` | Asset browser | Folder with a little cube | ✅ |
| `panel-entities` | Entity palette | Grid of tiny pawns | ✅ |
| `panel-notes` | Notes | Stack of sticky notes | ✅ |
| `panel-inspector` | Inspector | Sliders / property list | ✅ |
| `panel-tool` | Tool options | Wrench + sliders | ✅ |
| `panel-materials` | Materials | Paint swatches / palette | ✅ |
| `panel-world` | World / environment | Globe with sun | ✅ |

### I. World and environment

| id | Name | Visual idea | Status |
|---|---|---|---|
| `env-sun` | Sun | Sun | ✅ |
| `env-sky` | Sky | Cloud on a gradient | ✅ |
| `env-fog` | Fog | Horizontal wavy lines | ✅ |
| `env-ambient` | Ambient light | Soft glow circle | ✅ |
| `light-point` | Point light | Bulb | ✅ |
| `light-spot` | Spot light | Stage spotlight cone | ✅ |
| `light-directional` | Directional light | Parallel arrows | ✅ |
| `terrain-raise` | Raise | Hill + up arrow | ✅ |
| `terrain-lower` | Lower | Dip + down arrow | ✅ |
| `terrain-smooth` | Smooth | Bumpy line → smooth line | ✅ |
| `terrain-flatten` | Flatten | Hill with flat top + level line | ✅ |
| `terrain-noise` | Noise | Jagged line | ✅ |
| `env-time-of-day` | Time of day | Half sun / half moon | 💡 |
| `env-weather` | Weather | Cloud with rain | 💡 |

### J. Notes and collaboration (the Tom ↔ Sage workflow)

These matter to us more than they'd matter in most editors: they're how Tom and Sage talk inside a level.

| id | Name | What it is | Visual idea | Status |
|---|---|---|---|---|
| `note-note` | Note | Plain note | Map pin with a lined sticky note | ✅ |
| `note-todo` | Todo | Something to do | Pin + checkbox (orange `#FFB020`) | ✅ |
| `note-question` | Question | Asking the other one something | Pin + "?" bubble (blue `#40B0FF`) | ✅ |
| `note-idea` | Idea | Suggestion | Pin + light bulb (purple `#B070FF`) | ✅ |
| `note-issue` | Issue | Something is broken here | Pin + warning triangle (red `#FF4040`) | ✅ |
| `note-placeholder` | Placeholder | "Put an enemy / ladder / door here" | Dashed outline of a figure on a spot, with an arrow showing which way it faces (mint `#40E0A0`) | ✅ |
| `note-done` | Mark done | Tick a note off | Pin + big check mark | ✅ |
| `bp-build` | Build from blueprint | Turn Sage's JSON plan into geometry | Blueprint sheet → cube | ✅ |
| `bp-rebuild` | Rebuild blueprints | Rebuild after the plan changed | Blueprint sheet with circular arrow | ✅ |
| `bp-watch` | Watch blueprints | Rebuild automatically when the file changes | Blueprint sheet with an eye | ✅ |
| `ai-brief` | Copy AI brief | Copy the level description for Sage | Document with a little sparkle | ✅ |
| `ai-ask-sage` | Ask Sage | Send a selection/question to Sage from the editor | Speech bubble with a leaf (Sage) | 💡 |

### K. Entity markers (optional bonus set, 64 × 64)

These are drawn **in the 3D view** as floating badges over invisible gameplay objects, so they need to read on top
of any scene. Style: a round badge with a dark fill `#1E1F22` at 85% opacity, a 2 px coloured ring in the
entity's colour, and a white glyph inside.

| id | Entity | Glyph | Status |
|---|---|---|---|
| `ent-player-start` | Player start | Figure + small flag | ✅ |
| `ent-vehicle-spawn` | Vehicle spawn | Car | ✅ |
| `ent-pickup` | Pickup | Gem / plus cross | ✅ |
| `ent-trigger` | Trigger volume | Dashed box with a lightning bolt | ✅ |
| `ent-enemy` | Enemy spawn | Horned head / skull (cartoonish, not gory) | 🔜 |
| `ent-ladder` | Ladder | Ladder | 🔜 |
| `ent-door` | Door | Door | 🔜 |
| `ent-checkpoint` | Checkpoint | Flag | 🔜 |
| `ent-sound` | Sound emitter | Speaker with waves | 🔜 |
| `ent-teleporter` | Teleporter | Glowing ring / portal swirl, cyan | 💡 |
| `ent-teleport-dest` | Teleport destination | Figure with a down arrow, cyan | 💡 |
| `ent-camera` | Cutscene camera | Film camera | 💡 |
| `ent-npc` | NPC | Figure with speech bubble | 💡 |
| `ent-boss` | Boss | Crown on a skull 👑 (Tom's mega boss needs one) | 💡 |

### L. App icon (bonus)

| id | What | Notes |
|---|---|---|
| `app-icon` | BWCK application icon | A chunky low-poly cube or block world with a little crown or spark: playful, "bad ideas, seriously built". Deliver as 256 × 256 PNG + SVG; Sage will turn it into an `.ico`. Studio orange `#E8782A` on dark. |

---

## 4. Checklist for delivery

- [ ] Every ✅ icon in A–J: 91 rows, 93 files (hide/show and lock/unlock are two files each)
- [ ] SVG 24 × 24 masters + PNG 16/24/32/48
- [ ] File names exactly as the ids above
- [ ] Contact sheet on `#2B2D31`
- [ ] Optional: 🔜 / 💡 icons, entity markers (K), app icon (L)

Questions → ask Tom, who will relay them to Sage. Thank you, Sparky! 🧡

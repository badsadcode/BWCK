# Bad Worlds Creation Kit (BWCK)

A universal level editor from **Bad Ideas Works**. Think TrenchBroom-style brush editing, but not tied to
Quake: the same map can hold CSG rooms, imported GLB/OBJ props, terrain, roads and entities, so it works for a
corridor shooter *and* an open-world sandbox. Maps export to **glTF 2.0 (.glb)** with a small, documented
extras schema, so any engine can read them. A **Godot 4 addon** turns those extras into real Godot nodes.

![Demo map rendered by the BWCK renderer](docs/images/demo-render.png)

*The demo map, rendered headless by the editor's own renderer (sun shadows, fog-ready sky, terrain, road path, entity helpers).*

## What's in the box

| Area | Features |
|---|---|
| **Geometry** | Convex brushes (box, cylinder, cone, wedge, sphere, stairs, arch), draw in 2D or on surfaces in 3D; **vertex editing** (V: drag corners, edges, faces; box-select; delete corners); CSG carve / hollow / merge (hull) / intersect; clip tool; face push/pull; per-face materials & UV (world-aligned, scale/offset/rotate); brush roles (solid, visual-only, collision-only, trigger, liquid) |
| **Props** | Drag & drop `.glb/.gltf/.obj` from Explorer or the asset browser (offers to copy files into the project); hot reload when the file changes on disk; tint, collision mode (none / convex / trimesh) |
| **World** | Heightmap terrain with sculpt brushes (raise, lower, smooth, flatten, noise); paths/roads that generate road meshes or act as waypoints |
| **Entities** | Point and brush entities from a project `bwck.entities.json` (typed properties: string, float, int, bool, color, choice, vector); free-form key/value properties on every object |
| **Lighting & environment** | Point / spot / directional lights; sky (gradient, solid, panorama), sun with shadows, ambient, fog, exposure — previewed live and exported |
| **Big levels** | Static brushes are drawn in merged batches (thousands of brushes → ~100 draw calls), viewports only redraw when something changes, big generated groups start collapsed in the outliner, and the AI brief summarizes them |
| **Editing QoL** | 4 viewports (3D + top/front/side) with maximize; gizmos (move/rotate/scale); grid snapping (Ctrl inverts); full undo/redo; outliner with drag re-parenting, hide/lock; inspector that edits multiple objects; drag-to-scrub numbers and math in number fields (`2*1.5`); copy/paste between maps; drop to floor; recent files |
| **Preview** | **Walk** (FPS controller with stairs), **Fly** and **Drive** (simple car) right in the viewport — F5 / F6 / F7 |
| **AI collaboration** | Notes & placeholders you drop in the level ("wants: enemy", "ladder", questions, todos); a Markdown **brief** written on every save for an AI to read; **blueprints** (`*.blueprint.json`: rooms, doors, corridors, stairs, entities…) that build and live-rebuild the level — see [docs/AI_WORKFLOW.md](docs/AI_WORKFLOW.md) |
| **Generator** | Built-in procedural level generator (File ▸ Generate level…): 20 presets (dungeon, fortress, station, arena, CTF…), seeds and ten design dials; levels arrive as editable brushes grouped per room, with doors, lifts, ladders, lights and a plan. Untick "Replace" to drop another level next to the first, then join them with the **Connect** tool (J): click a wall in each room for a corridor (stairs or a ramp if the floors differ, doorways cut for you), or two floor spots for a teleporter pair. Also a blueprint item and `bwck-cli generate` |
| **Export** | `.glb` with Godot collision suffixes (`-col`, `-colonly`, `-convcol`), merged world brushes, node extras, scene environment, optional `.entities.json` sidecar for engines that ignore extras; also a CLI (`bwck-cli export`) for build scripts, and `bwck-cli diff` to list what changed between two versions of a map |

Icons by **Sparky** (`art/icons`).

## Requirements

* **Windows 10/11** with **.NET 8** (SDK to build, Desktop Runtime to run).
* A GPU/driver with **OpenGL 3.3** and the `WGL_NV_DX_interop` extension (any recent NVIDIA, AMD or Intel driver).
  The viewports are OpenGL rendered into WPF through [GLWpfControl](https://github.com/opentk/GLWpfControl).
* For the Godot addon: **Godot 4.2+** (tested with 4.3).

## Build & run

```bash
dotnet build BWCK.sln -c Release
```

```bash
dotnet run --project src/BWCK.Editor -c Release
```

The editor opens with the demo map. Pass a `.bwmap` path as the first argument to open it directly.

Command line export (works on Linux/macOS too):

```bash
dotnet run --project tools/BWCK.Cli -- export path/to/level.bwmap
```

## Quick start

1. **Make a project folder** — or just use your Godot project. BWCK treats the nearest folder containing
   `project.godot` (or `bwck.project.json`) as the project root, and stores asset paths relative to it.
2. **Save your map inside it** (`File ▸ Save`, e.g. `maps/level01.bwmap`).
3. **Block out** with the Brush tool (**B**): drag a rectangle in a 2D view or on a surface in 3D. Change the
   shape in the *Tool* tab. Select brushes and **Ctrl+Shift+H** to hollow a box into a room, put a box through
   a wall and **Ctrl+K** to carve a doorway.
4. **Dress it**: drag GLB/OBJ files into a viewport, double-click a material to apply it, drop a texture on a
   face to make and apply a material.
5. **Add gameplay**: Entities tab → click a class → click in the world. Brush entities (triggers, doors)
   wrap selected brushes: select and **Ctrl+T**.
6. **Light it**: World tab → Environment for sky/sun/fog; **L** to place lights.
7. **Try it**: **F5** walk, **F6** fly, **F7** drive. **Esc** to stop.
8. **Export**: **Ctrl+E** writes a `.glb` (path remembered in the map's Export settings).

Press **F1** in the editor for the full list of shortcuts.

Working with an AI on the level? Drop notes with **O**, build from a blueprint with `File ▸ Build from blueprint…`
(try `examples/outpost.blueprint.json`), and read [docs/AI_WORKFLOW.md](docs/AI_WORKFLOW.md).

### Navigation

| Input | Action |
|---|---|
| RMB drag + WASD / QE | Fly the 3D camera (wheel while flying changes speed, Shift = fast) |
| MMB drag | Pan |
| Alt + LMB drag | Orbit around the selection |
| Wheel | Dolly in 3D, zoom to cursor in 2D |
| F | Frame selection |
| Space | Maximize / restore the viewport |
| [ / ] | Grid smaller / bigger |

## Using maps in Godot

1. Copy `godot/addons/bwck` into your project's `addons/` folder and enable **BWCK Map Importer** in
   *Project Settings ▸ Plugins*.
2. Export from BWCK into the project (e.g. `res://maps/level01.glb`). Godot imports it automatically.
3. Instance the imported scene. You get:
   * world brushes as one mesh with a `StaticBody3D`, collision-only brushes as invisible bodies;
   * triggers as `Area3D` (group `bwck_trigger`), liquids as `Area3D` (group `bwck_liquid`);
   * entities as `Marker3D` in groups `bwck_entity` and `bwck_<classname>`, properties as metadata;
   * props as linked instances of your `.glb` files (edit the model, the level updates);
   * a `WorldEnvironment` and a `Sun` matching the editor.

```gdscript
var start := BWCKMap.find_entity(level, "player_start")
player.global_transform = start.global_transform
for p in BWCKMap.entities(level, "pickup"):
    spawn_pickup(BWCKMap.prop(p, "item", "health"), p.global_position)
```

Optionally map entity classes to scenes in *Project Settings ▸ bwck/import/entity_scenes*
(`{"npc_spawn": "res://npc/npc.tscn"}`) and they are instanced under each marker on import.

More: [docs/EXPORT.md](docs/EXPORT.md) (export format, other engines), [docs/FORMAT.md](docs/FORMAT.md)
(`.bwmap` and entity definitions), [docs/ROADMAP.md](docs/ROADMAP.md).

## Repository layout

```
src/BWCK.Core        map model, brushes & CSG, undo, serialization, meshing, preview physics (no UI, no GPU)
src/BWCK.IO          glTF/OBJ import, glTF export
src/BWCK.Rendering   OpenGL 3.3 renderer (shared by the editor and the headless smoke test)
src/BWCK.Editor      WPF editor (Windows)
tools/BWCK.Cli       command-line export
tools/RenderSmokeTest  renders the demo map to PNGs offscreen (works on Linux with Xvfb + Mesa)
tools/test-godot-import.sh  exports the demo and imports it in a headless Godot with the addon
tests/BWCK.Core.Tests  unit tests (geometry, CSG, undo, export/import round trip, controllers)
godot/addons/bwck    Godot 4 importer addon
```

## Testing

```bash
dotnet test tests/BWCK.Core.Tests
```

On Linux the renderer can be checked without a GPU:

```bash
xvfb-run -a -s "-screen 0 1280x1024x24" dotnet run --project tools/RenderSmokeTest -- out
```

## Status

Version 0.1 — the core, exporter, renderer and Godot addon are tested (unit tests, headless renders and a
headless Godot import). The WPF shell was developed and compiled on Linux, so its first real run on
Windows is the moment of truth: please report anything odd with the `%LOCALAPPDATA%\BWCK\error.log` file.

*Where bad ideas receive suspiciously serious engineering.*

# Export format

`File ▸ Export` writes a **glTF 2.0 binary** (`.glb`) plus, optionally, `<name>.entities.json`.
glTF was chosen because every engine and DCC tool reads it; everything BWCK-specific rides along in
`extras`, which readers that don't care simply ignore.

## Geometry

| Source | Exported as |
|---|---|
| Solid world brushes | merged into one mesh node `worldspawn-col` (`worldspawn` without Godot suffixes) |
| Visual-only brushes | merged `world_visual` (no collision) |
| Collision-only brushes | merged `clip-colonly` (collision, no visuals) |
| Liquid brushes | merged `liquid` |
| Trigger brushes | one mesh node each (the Godot addon turns them into `Area3D`) |
| Brushes inside an entity | one mesh node each under the entity node (so a door moves as one) |
| Terrain | mesh node, `-col` when it has collision |
| Paths with a road width | road mesh, `-col` |
| Models | with *Embed models* on: their meshes, suffixed by collision mode (`-col` trimesh, `-convcol` convex); off: an empty node that references the file |

A brush with **custom properties** is never merged: it is exported as its own node so its properties reach the
engine (Godot: `node.get_meta("bwck").properties`). Use this for per-brush game logic, e.g. `glow = 2.0`.

Turn *Merge brushes* off to get one node per brush (handy for destructible bits). Turn *Godot collision
suffixes* off for engines that don't use the naming convention (Unity, Unreal, custom).

Materials become glTF PBR materials (base color/texture, roughness, metallic, emission, alpha blend when
opacity < 1). Textures are embedded.

## Extras

Every exported node has `extras.bwck`:

```json
{ "type": "entity", "id": "6401af28-...", "name": "Player start",
  "tags": ["spawn"], "properties": { "team": "red" }, "classname": "player_start" }
```

| `type` | Extra fields |
|---|---|
| `brushes` | `role` (`solid`, `visual`, `clip`, `liquid`) — merged meshes |
| `brush`, `trigger` | `role` |
| `entity` | `classname` |
| `model` | `asset` (path relative to project), `res_path` (Godot projects), `collision`, `embedded`, `tint` |
| `light` | `intensity` (editor value), `cast_shadows` — the light itself uses `KHR_lights_punctual` |
| `terrain`, `group` | — |
| `path` | `purpose`, `closed`, `road_width`, `points` (local) |

The glTF **scene** has `extras.bwck` with `format: "bwck-map"`, `version`, `name`, `properties` and
`environment` (sky colors/mode/texture, sun color/intensity/azimuth/elevation/`sun_direction` (direction the
light travels)/shadows, ambient, fog mode/color/start/end/density, exposure).

Light intensities: glTF wants candela/lux; BWCK writes `intensity × 100` for point/spot lights so engines
land in a sane range, and keeps the editor value in extras (the Godot addon uses that).

## JSON sidecar (`.entities.json`)

For engines/tools that don't expose glTF extras. Contains `environment` and a flat `objects` list of every
non-geometry node (entities, lights, models, paths, triggers) with **world** transforms:

```json
{ "type": "entity", "id": "...", "name": "Car", "classname": "vehicle_spawn",
  "position": [12, 0, 4], "rotation_quat": [0, 0.38, 0, 0.92], "scale": [1, 1, 1],
  "properties": {}, "parent": "<id or absent>" }
```

## Other engines

* **Unity**: import the `.glb` with glTFast or UnityGLTF; read the sidecar JSON in an `AssetPostprocessor`
  to spawn prefabs per `classname`. Turn Godot suffixes off.
* **Unreal**: glTF importer brings the meshes in; use the sidecar to place actors (Editor Utility script).
* **Custom engines**: any glTF loader (cgltf, tinygltf, SharpGLTF) + a JSON parser is all you need.

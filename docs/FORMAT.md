# BWCK file formats

All files are UTF-8 JSON. Coordinates: **Y up, right-handed, meters**. Rotations are Euler angles in degrees,
applied in **Y (yaw), X (pitch), Z (roll)** order. Colors are sRGB hex strings (`#RRGGBB`).

## `.bwmap` — the editable map

```jsonc
{
  "formatVersion": 1,
  "name": "Demo",
  "description": "free text",
  "environment": { "skyMode": "gradient", "skyTopColor": "#3D6FB8", "sunAzimuth": 135, "sunElevation": 50, ... },
  "export":      { "outputPath": "maps/demo.glb", "mergeBrushes": true, "embedModels": false,
                   "godotCollisionSuffixes": true, "writeJsonSidecar": true },
  "materials":   [ { "name": "concrete", "color": "#8C8C88", "texturePath": "textures/concrete.png",
                     "devGrid": false, "roughness": 0.9, "metallic": 0, "emission": 0, "opacity": 1 } ],
  "properties":  { "gamemode": "deathmatch" },   // map-level key/values, exported
  "root": { "$type": "group", "name": "World", "children": [ ... ] }
}
```

### Nodes

Every node has:

| Field | Meaning |
|---|---|
| `$type` | `group`, `brush`, `model`, `light`, `entity`, `terrain`, `path`, `note` (must be the first property) |
| `id` | GUID, stable across saves (used by undo and exported for game-side references) |
| `name`, `tags` | display name; comma-separated tags (exported, become Godot groups) |
| `visible`, `locked` | editor state; hidden nodes are **not** exported |
| `position`, `rotation`, `scale` | local transform relative to the parent `[x, y, z]` |
| `properties` | string → string dictionary, exported as-is |
| `children` | child nodes |

Type-specific fields:

* **brush** — `role` (`solid`, `visualOnly`, `collisionOnly`, `trigger`, `liquid`) and `brush.faces[]`:
  `plane: [nx, ny, nz, d]` with the outward normal and `dot(n, p) = d` on the plane (node-local space),
  `material`, `uv { mapping, scaleU, scaleV, offsetU, offsetV, rotation }`.
  A brush is the intersection of the half-spaces behind its planes, so it is always convex.
  Polygons are recomputed on load; there are no stored vertices to get out of sync.
* **model** — `assetPath` (relative to the project root, forward slashes), `collision` (`none`, `convex`,
  `trimesh`), `castShadows`, `tint`.
* **light** — `type` (`point`, `spot`, `directional`), `color`, `intensity`, `range`, `spotAngle`,
  `spotSoftness`, `castShadows`. Lights shine along their local −Z.
* **entity** — `className` (see entity definitions). Brush entities keep their brushes as children.
* **terrain** — `resolution` (vertices per side), `size` (meters), `material`, `uvTiling`, `hasCollision`,
  `heights` (base64 little-endian float32, row-major, `resolution²` values). The node position is the
  terrain's center.
* **path** — `points` (local positions), `closed`, `purpose` (`road`, `waypoints`, free text), `roadWidth`
  (0 = no mesh), `roadMaterial`.
* **note** — editor-only, never exported. `text`, `kind` (`Note`, `Todo`, `Question`, `Idea`, `Issue`,
  `Placeholder`), `wants` (what belongs here, e.g. `enemy: sniper`), `author`, `done`, `size` (zero = point note,
  otherwise an area box centered on the node). The node's yaw is the facing direction. See docs/AI_WORKFLOW.md.

Loading tolerates unknown fields, so newer files open in older editors with the unknown bits dropped.

## `bwck.entities.json` — entity definitions

Put it in the project root (*File ▸ Create project entity definitions file* writes the defaults to start from).
Classes with the same name as a built-in replace it.

```json
{
  "classes": [
    {
      "className": "npc_spawn",
      "category": "AI",
      "description": "Spawns an NPC.",
      "color": "#ff6060",
      "size": [0.8, 1.8, 0.8],
      "originAtFeet": true,
      "isBrushEntity": false,
      "showDirection": true,
      "properties": [
        { "name": "npc", "type": "Choice", "default": "guard", "choices": ["guard", "civilian"], "description": "" },
        { "name": "health", "type": "Int", "default": "100" },
        { "name": "patrol", "type": "String", "default": "", "description": "Name of a waypoint path" }
      ]
    }
  ]
}
```

Property types: `String`, `Float`, `Int`, `Bool`, `Color`, `Choice`, `Vector3`. Values are always stored as
strings in the map (`"true"`, `"1.5"`, `"#ff0000"`, `"1 2 3"`), which keeps every engine's parser simple.

## `bwck.project.json`

Optional marker file for projects that aren't Godot projects. Its presence makes the folder the project root;
the content is currently unused (`{}` is fine).

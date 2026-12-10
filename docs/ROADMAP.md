# Roadmap / ideas

Rough priority order. Bad ideas welcome.

## Next
- [ ] First Windows test pass of the editor shell; fix whatever falls out
- [x] Vertex & edge editing for brushes (with convexity check)
- [ ] Texture lock when moving/rotating brushes; face UV gizmo (fit, align to edge, justify)
- [ ] Material thumbnails in the materials panel and asset browser previews for models
- [ ] Terrain painting (splat layers exported as vertex colors / splat textures)
- [ ] Prefabs: save a selection as a reusable `.bwprefab`, instance it, propagate edits
- [ ] Multiple selection gizmo pivot options (center / primary / world origin)

- [ ] Blueprints: diagonal corridors, `door`/`ladder` item types mapped to entity classes, export a selection back to blueprint JSON
- [ ] Notes: jump-to-note list in the brief with screenshots per note
- [x] `bwck-cli diff`: what changed between two versions of a map, in plain words (the Sage blocks out → Tom tweaks loop)
- [x] Built-in level generator (fork of NoorLevel): File ▸ Generate level…, `"generated"` blueprint item, `bwck-cli generate`
- [ ] Generator: make it ours: BWCK entity classes per game, material sets per arch style, per-room regenerate,
      modular generation (generate *into* a hand-drawn outline), outdoor presets with terrain
- [x] Big levels: batched static brushes, on-demand viewport redraw, outliner auto-collapse, summarized brief
- [x] Connect tool (J): corridor (with stairs/ramp, doorways cut) or teleporter pair between two parts of a level
- [x] Big levels: pick index (cached world boxes, ~27x faster hover picking), single-walk visibility, stack-based traversal
- [ ] Big levels, next: frustum culling per batch and per helper (271 light icons ≈ 1 ms/frame on `grand`),
      a `connect` blueprint item (corridor between two named rooms)

## Later
- [ ] Layers (visibility/lock sets) and a "current layer" for new objects
- [ ] Measure tool and level metrics overlay (jump height, player capsule, door width)
- [ ] Scatter tool (paint trees/rocks on terrain with random rotation/scale)
- [ ] Road splines with intersections and sidewalks; spline-driven mesh deformation
- [ ] Lightmap UV2 generation on export
- [ ] Occluder / portal volumes, navmesh preview
- [ ] Map streaming: split big worlds into exported chunks
- [ ] Live link: push changes into a running Godot instance
- [ ] Plugin API for custom tools and entity editors

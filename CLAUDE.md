# BWCK — notes for whoever (human or AI) works on this next

Studio motto #001: *"Code shall remain understandable to whichever AI inherits this mess."*

## Build / test
- .NET 8. `dotnet build BWCK.sln`, `dotnet test tests/BWCK.Core.Tests`.
- The editor (`src/BWCK.Editor`) is WPF: it builds anywhere (`EnableWindowsTargeting`) but only runs on Windows.
- Renderer check without a GPU: `xvfb-run -a -s "-screen 0 1280x1024x24" dotnet run --project tools/RenderSmokeTest -- out`
- Godot addon check: `tools/test-godot-import.sh /path/to/godot` (prints `RESULT: OK`).

## Architecture in one breath
- `BWCK.Core` has no UI/GPU deps: `Scene` → tree of `SceneNode` (polymorphic JSON via `$type`).
  Brushes are convex plane sets in node-local space (double precision); polygons are derived and cached.
- Every edit goes through `EditorDocument.Execute(name, tx => …)`: call `tx.Modify(node)` BEFORE mutating,
  `tx.Add/Remove` for structure, `tx.ModifySceneSettings()` before touching environment/materials/export.
  Undo stores JSON snapshots. Long drags use `BeginInteractive` → `Update` → `Commit/Cancel`.
- `EditorDocument.Changed(ChangeKind)` is the one event views listen to.
- Renderer caches GPU meshes by node `Revision`; `ChangeTransaction.Commit` bumps revisions.
- Export is glTF + `extras.bwck` (documented in docs/EXPORT.md) — keep the Godot addon in sync when it changes.

## Conventions
- Y-up, right-handed, meters, Euler degrees YXZ, colors sRGB hex.
- System.Numerics row-vector matrices; uploaded to GL with transpose=false.
- Tool settings are plain classes shown by the reflection `PropertyGrid` — use `[Category]`, `[DisplayName]`,
  `[Description]`, `[Range]`, `[MaterialName]`, `[EntityClass]`, `[AssetPath]`.

- Icons: Sparky's set lives in `art/icons` (ids per `docs/ICON_SPEC.md`); the editor embeds `art/icons/png` and
  loads them with `Controls.Icons.Image(id, size)` (null if missing, so fall back to text). Tools pick theirs via
  `Tool.IconId`, menus via `MainWindow.MenuIcons`. New icon? Add it to ICON_SPEC.md and ask Tom to ask Sparky.

## Working on a level with Tom
- Read `docs/AI_WORKFLOW.md`. Short version: Tom's notes/placeholders come to you in `<map>.brief.md`
  (or `bwck-cli describe map.bwmap`); you answer with a `*.blueprint.json` (format: `docs/BLUEPRINT.md`) and
  `bwck-cli build bp.json map.bwmap`; look at the result with `RenderSmokeTest -- out map.bwmap`.
- Tom sends a tweaked map back? `bwck-cli diff old.bwmap new.bwmap` lists his changes (`Blueprints/MapDiff.cs`,
  tests in `MapDiffTests`). Don't regenerate a part he has tweaked: add new blueprint groups instead.
- Blueprint code: `BWCK.Core/Blueprints` (`BlueprintBuilder`, `MapDescriber`, `MapDiff`). New item types go in
  `BuildItem`'s switch, the table in docs/BLUEPRINT.md and a test in `BlueprintTests`.
- Level generator: `src/BWCK.Generator` is OUR fork of NoorLevel (Tom's BadLevel in C#). BadLevel itself is
  used by games: never change it, change the fork. Read `src/BWCK.Generator/README.md` first. BWCK glue lives
  in `Bwck/` (`LevelGenerator`, `GeneratorSettings`, `BlueprintGenerator`); tests in `GeneratorTests` (incl. a
  seal check of the hollow shell).
- Joining levels: `Blueprints/Connect.cs` (corridor route/shell/stairs, door carve, teleporter pair; tests in
  `ConnectTests`) is used by the editor's `ConnectTool` (J). Second generated levels go beside the first via
  `LevelGenerator.PlaceBeside`.
- Performance: `SceneRenderer.Batches.cs` merges static brushes per parent into one mesh (keyed by member
  revisions/transforms; selected brushes stay out of batches); `ViewportHost.NeedsFrame` skips redraws when nothing
  changed: if you add view state that affects drawing, put it in `StateKey()` or call `ViewportHost.RequestRedrawAll()`.
  Picking goes through `doc.Picks` (`PickIndex` in Picking.cs: flat list of world boxes/matrices, rebuilt on
  `Doc.Changed`), so any edit must go through `Execute`/`BeginInteractive` or picks go stale. Don't call
  `IsEffectivelyVisible`/`WorldMatrix` per node in per-frame or per-mouse-move loops: walk the tree once instead.
  Measure with Release builds (`dotnet run -c Release`); Debug is ~1.5-2x slower on these loops.
- `NoteNode` is editor-only: the exporter skips it, and `MapDescriber` lists notes first.

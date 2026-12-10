#!/usr/bin/env bash
# Exports the demo map, imports it with a headless Godot + the BWCK addon and prints the resulting tree.
# Usage: tools/test-godot-import.sh /path/to/Godot_v4.x_linux.x86_64
set -euo pipefail
GODOT="${1:?path to a Godot 4.2+ binary}"
REPO="$(cd "$(dirname "$0")/.." && pwd)"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

mkdir -p "$WORK/addons" "$WORK/maps"
cp -r "$REPO/godot/addons/bwck" "$WORK/addons/"
cat > "$WORK/project.godot" <<'PROJ'
config_version=5
[application]
config/name="bwck_import_test"
[editor_plugins]
enabled=PackedStringArray("res://addons/bwck/plugin.cfg")
PROJ
dotnet run --project "$REPO/tools/BWCK.Cli" -- demo "$WORK/maps/demo.bwmap"
dotnet run --project "$REPO/tools/BWCK.Cli" -- export "$WORK/maps/demo.bwmap" "$WORK/maps/demo.glb"

# Editor pass so the plugin's glTF extension is registered while importing.
(cd "$WORK" && timeout 300 "$GODOT" --headless --editor --quit-after 1500 >/dev/null 2>&1 || true)

cat > "$WORK/inspect.gd" <<'GD'
extends SceneTree
func _init():
	var root: Node = (load("res://maps/demo.glb") as PackedScene).instantiate()
	_dump(root, 0)
	var ok := BWCKMap.find_entity(root, "player_start") != null and root.find_child("WorldEnvironment") != null
	print("RESULT: ", "OK" if ok else "FAILED")
	root.free()
	quit(0 if ok else 1)
func _dump(n: Node, d: int):
	print("  ".repeat(d), n.name, " <", n.get_class(), "> ", n.get_groups() if n.get_groups().size() > 0 else "")
	for c in n.get_children(): _dump(c, d + 1)
GD
cd "$WORK" && "$GODOT" --headless --script res://inspect.gd 2>/dev/null | grep -v '^$'

class_name BWCKMap
extends RefCounted
## Runtime helpers for maps imported with the BWCK addon.
##
##   var start := BWCKMap.find_entity(level, "player_start")
##   for pickup in BWCKMap.entities(level, "pickup"):
##       print(BWCKMap.prop(pickup, "item", "health"))


## All entity nodes of a class under `root` (or every entity when classname is empty).
static func entities(root: Node, classname: String = "") -> Array[Node]:
	var out: Array[Node] = []
	var group := "bwck_entity" if classname == "" else "bwck_" + classname
	_collect_group(root, group, out)
	return out


## First entity of a class, or null.
static func find_entity(root: Node, classname: String) -> Node3D:
	var list := entities(root, classname)
	return list[0] as Node3D if not list.is_empty() else null


## Property value as a String (as typed in the editor), or `fallback`.
static func prop(node: Node, key: String, fallback: String = "") -> String:
	if not node.has_meta("bwck"):
		return fallback
	var props = node.get_meta("bwck").get("properties", {})
	return str(props.get(key, fallback))


static func prop_float(node: Node, key: String, fallback: float = 0.0) -> float:
	var s := prop(node, key, "")
	return float(s) if s.is_valid_float() else fallback


static func prop_bool(node: Node, key: String, fallback: bool = false) -> bool:
	var s := prop(node, key, "").to_lower()
	if s == "":
		return fallback
	return s == "true" or s == "1" or s == "yes"


## Map-level data (name, properties, environment) stored on the imported scene root.
static func map_info(root: Node) -> Dictionary:
	return root.get_meta("bwck_map", {}) if root.has_meta("bwck_map") else {}


static func _collect_group(n: Node, group: String, out: Array[Node]) -> void:
	if n.is_in_group(group):
		out.append(n)
	for c in n.get_children():
		_collect_group(c, group, out)

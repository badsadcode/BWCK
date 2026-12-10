@tool
class_name BWCKGltfExtension
extends GLTFDocumentExtension
## Turns BWCK node extras into Godot nodes.
##
## Every exported node carries extras.bwck = { type, id, name, tags?, properties?, ... }.
##   type "entity"  -> Marker3D (point entities) / Node3D (brush entities), groups "bwck_entity" + "bwck_<classname>",
##                     optional scene instance from Project Settings > bwck/import/entity_scenes
##   type "trigger" -> Area3D with a convex CollisionShape3D, mesh hidden
##   type "model"   -> instance of the referenced res:// scene (when the map was exported with "embed models" off)
##   type "light"   -> energy / shadows taken from the editor values
##   type "brushes" role "liquid" -> Area3D added next to the mesh (group "bwck_liquid")
## Scene extras -> WorldEnvironment + DirectionalLight3D ("Sun").
## All BWCK data is also kept as metadata "bwck" on the node, so game code can read properties at runtime.

const SETTING_ENTITY_SCENES := "bwck/import/entity_scenes"
const SETTING_ENVIRONMENT := "bwck/import/create_environment"
const SETTING_HIDE_TRIGGERS := "bwck/import/hide_trigger_meshes"

## Maps that referenced models Godot had not imported yet (import order is not dependency-aware).
var _needs_reimport: PackedStringArray = []
var _state_path := ""


func _import_node(_state: GLTFState, _gltf_node: GLTFNode, json: Dictionary, node: Node) -> Error:
	var extras = json.get("extras", null)
	if typeof(extras) == TYPE_DICTIONARY and extras.has("bwck"):
		node.set_meta("bwck", extras["bwck"])
	return OK


func _import_post(state: GLTFState, root: Node) -> Error:
	_state_path = _source_path(state)
	var scene_info := _scene_extras(state)
	var nodes: Array[Node] = []
	_collect(root, nodes)
	if nodes.is_empty() and scene_info.is_empty():
		return OK  # not a BWCK map
	for n in nodes:
		if not is_instance_valid(n):
			continue
		var info: Dictionary = n.get_meta("bwck")
		match str(info.get("type", "")):
			"entity":
				_import_entity(n, info, root)
			"trigger":
				_import_trigger(n, info, root)
			"model":
				_import_model(n, info, root)
			"light":
				_import_light(n, info)
			"brushes":
				if str(info.get("role", "")) == "liquid":
					_import_liquid(n, root)
			_:
				_apply_tags(n, info)
	if not scene_info.is_empty():
		root.set_meta("bwck_map", scene_info)
		if ProjectSettings.get_setting(SETTING_ENVIRONMENT, true) and scene_info.has("environment"):
			_import_environment(scene_info["environment"], root)
	return OK


# ------------------------------------------------------------------------------------------------ helpers

func _source_path(state: GLTFState) -> String:
	var p := state.base_path.path_join(state.filename)
	for candidate in [p, p + ".glb", p + ".gltf"]:
		if FileAccess.file_exists(candidate):
			return candidate
	return ""


func _queue_reimport() -> void:
	if _state_path == "" or not Engine.is_editor_hint() or _state_path in _needs_reimport:
		return
	_needs_reimport.append(_state_path)
	var efs := EditorInterface.get_resource_filesystem()
	if not efs.filesystem_changed.is_connected(_on_resources_reimported):
		efs.filesystem_changed.connect(_on_resources_reimported, CONNECT_ONE_SHOT)


func _on_resources_reimported() -> void:
	var tree := Engine.get_main_loop() as SceneTree
	var efs := EditorInterface.get_resource_filesystem()
	# Wait until the editor has finished its own scan/import pass (reimport_files can't nest).
	while efs.is_scanning():
		await tree.create_timer(0.25).timeout
	await tree.create_timer(1.0).timeout
	var files := _needs_reimport.duplicate()
	_needs_reimport.clear()
	if files.is_empty():
		return
	print("BWCK: re-importing %s now that its models are imported" % ", ".join(files))
	efs.reimport_files(files)


func _scene_extras(state: GLTFState) -> Dictionary:
	var doc: Dictionary = state.json
	var scenes = doc.get("scenes", [])
	if typeof(scenes) != TYPE_ARRAY or scenes.is_empty():
		return {}
	var idx := int(doc.get("scene", 0))
	var scene = scenes[clampi(idx, 0, scenes.size() - 1)]
	var extras = scene.get("extras", {})
	if typeof(extras) == TYPE_DICTIONARY and extras.has("bwck"):
		return extras["bwck"]
	return {}


func _collect(n: Node, out: Array[Node]) -> void:
	if n.has_meta("bwck"):
		out.append(n)
	for c in n.get_children():
		_collect(c, out)


func _set_owner_recursive(n: Node, owner: Node) -> void:
	if n != owner:
		n.owner = owner
	for c in n.get_children():
		_set_owner_recursive(c, owner)


## Replaces `old` with `fresh` keeping name, transform, metadata and children.
func _swap(old: Node, fresh: Node, root: Node) -> Node:
	if old == root:
		return old
	fresh.name = old.name
	if old is Node3D and fresh is Node3D:
		fresh.transform = old.transform
	for m in old.get_meta_list():
		fresh.set_meta(m, old.get_meta(m))
	old.replace_by(fresh, true)
	old.free()
	_set_owner_recursive(fresh, root)
	return fresh


func _apply_tags(n: Node, info: Dictionary) -> void:
	for t in info.get("tags", []):
		n.add_to_group(str(t), true)


func _res_path(stored: String) -> String:
	if stored.begins_with("res://") or stored.is_absolute_path():
		return stored
	return "res://" + stored


func _mesh_of(n: Node) -> Mesh:
	if n is ImporterMeshInstance3D and n.mesh:
		return n.mesh.get_mesh()
	if n is MeshInstance3D:
		return n.mesh
	return null


# ------------------------------------------------------------------------------------------------ node types

func _import_entity(n: Node, info: Dictionary, root: Node) -> void:
	var classname := str(info.get("classname", "info_null"))
	var has_geometry := false
	for c in n.get_children():
		if c.has_meta("bwck"):
			has_geometry = true
			break
	var fresh: Node3D = Node3D.new() if has_geometry else Marker3D.new()
	var e := _swap(n, fresh, root)
	e.add_to_group("bwck_entity", true)
	e.add_to_group("bwck_" + classname, true)
	_apply_tags(e, info)
	# Convenience: properties as individual metadata too (get_meta("speed")).
	var props = info.get("properties", {})
	if typeof(props) == TYPE_DICTIONARY:
		for k in props:
			e.set_meta(StringName(str(k).validate_node_name()), props[k])
	e.set_meta("classname", classname)
	var map: Dictionary = ProjectSettings.get_setting(SETTING_ENTITY_SCENES, {})
	if map.has(classname):
		var packed = load(str(map[classname]))
		if packed is PackedScene:
			var inst: Node = packed.instantiate()
			e.add_child(inst, true)
			_set_owner_recursive(inst, root)


func _import_trigger(n: Node, info: Dictionary, root: Node) -> void:
	var mesh := _mesh_of(n)
	var area := Area3D.new()
	var parent := n.get_parent()
	area.name = str(n.name) + "_area"
	if n is Node3D:
		area.transform = n.transform
	area.set_meta("bwck", info)
	area.add_to_group("bwck_trigger", true)
	_apply_tags(area, info)
	parent.add_child(area, true)
	area.owner = root
	if mesh:
		var shape := CollisionShape3D.new()
		shape.name = "Shape"
		shape.shape = mesh.create_convex_shape(true, false)
		area.add_child(shape, true)
		shape.owner = root
	if ProjectSettings.get_setting(SETTING_HIDE_TRIGGERS, true) and n is Node3D:
		n.visible = false


func _import_liquid(n: Node, root: Node) -> void:
	var mesh := _mesh_of(n)
	if mesh == null:
		return
	var area := Area3D.new()
	area.name = "liquid_area"
	area.add_to_group("bwck_liquid", true)
	n.get_parent().add_child(area, true)
	if n is Node3D:
		area.transform = n.transform
	area.owner = root
	var shape := CollisionShape3D.new()
	shape.name = "Shape"
	shape.shape = mesh.create_trimesh_shape()
	area.add_child(shape, true)
	shape.owner = root


func _import_model(n: Node, info: Dictionary, root: Node) -> void:
	_apply_tags(n, info)
	if bool(info.get("embedded", false)):
		return
	var path := str(info.get("res_path", ""))
	if path == "":
		path = _res_path(str(info.get("asset", "")))
	# The model may exist but not be imported yet (Godot's import order ignores dependencies);
	# then the load fails and we re-import this map once the current import batch is done.
	var packed = load(path) if ResourceLoader.exists(path) else null
	if packed == null:
		if FileAccess.file_exists(path):
			_queue_reimport()
		else:
			push_warning("BWCK: model not found in project: %s" % path)
		return
	if packed is PackedScene:
		var inst: Node = packed.instantiate()
		inst.name = "Model"
		n.add_child(inst, true)
		# Only the instance root gets the map as owner, so it stays a linked scene instance
		# (edit the model file and the map picks it up) instead of baked copies of its nodes.
		inst.owner = root


func _import_light(n: Node, info: Dictionary) -> void:
	var light: Light3D = null
	if n is Light3D:
		light = n
	else:
		for c in n.get_children():
			if c is Light3D:
				light = c
				break
	if light == null:
		return
	light.light_energy = float(info.get("intensity", light.light_energy))
	light.shadow_enabled = bool(info.get("cast_shadows", true))
	_apply_tags(n, info)


func _import_environment(env_info: Dictionary, root: Node) -> void:
	var env := Environment.new()
	var mode := str(env_info.get("sky_mode", "gradient"))
	if mode == "solidcolor":
		env.background_mode = Environment.BG_COLOR
		env.background_color = Color.html(str(env_info.get("sky_top", "#3d6fb8")))
	else:
		var sky := Sky.new()
		var tex_path := str(env_info.get("sky_texture", ""))
		if mode == "panorama" and tex_path != "" and ResourceLoader.exists(_res_path(tex_path)):
			var pano := PanoramaSkyMaterial.new()
			pano.panorama = load(_res_path(tex_path))
			sky.sky_material = pano
		else:
			var proc := ProceduralSkyMaterial.new()
			proc.sky_top_color = Color.html(str(env_info.get("sky_top", "#3d6fb8")))
			proc.sky_horizon_color = Color.html(str(env_info.get("sky_horizon", "#b9d3ea")))
			proc.ground_horizon_color = proc.sky_horizon_color
			proc.ground_bottom_color = Color.html(str(env_info.get("ground", "#5b5348")))
			sky.sky_material = proc
		env.background_mode = Environment.BG_SKY
		env.sky = sky
	env.ambient_light_source = Environment.AMBIENT_SOURCE_COLOR
	env.ambient_light_color = Color.html(str(env_info.get("ambient_color", "#9fb4cc")))
	env.ambient_light_energy = float(env_info.get("ambient_intensity", 0.45))
	env.tonemap_mode = Environment.TONE_MAPPER_FILMIC
	env.tonemap_exposure = float(env_info.get("exposure", 1.0))
	var fog_mode := str(env_info.get("fog_mode", "off"))
	if fog_mode != "off":
		env.fog_enabled = true
		env.fog_light_color = Color.html(str(env_info.get("fog_color", "#b9c7d6")))
		if fog_mode == "linear" and "fog_mode" in env:
			env.set("fog_mode", 1)  # Environment.FOG_MODE_DEPTH (Godot 4.3+)
			env.set("fog_depth_begin", float(env_info.get("fog_start", 30.0)))
			env.set("fog_depth_end", float(env_info.get("fog_end", 400.0)))
		else:
			var density := float(env_info.get("fog_density", 0.01))
			if fog_mode == "linear":
				density = 3.0 / max(1.0, float(env_info.get("fog_end", 400.0)))  # rough equivalent
			env.fog_density = density

	var we := WorldEnvironment.new()
	we.name = "WorldEnvironment"
	we.environment = env
	root.add_child(we, true)
	we.owner = root

	if bool(env_info.get("sun_enabled", true)):
		var sun := DirectionalLight3D.new()
		sun.name = "Sun"
		sun.light_color = Color.html(str(env_info.get("sun_color", "#fff4e0")))
		sun.light_energy = float(env_info.get("sun_intensity", 1.2))
		sun.shadow_enabled = bool(env_info.get("sun_shadows", true))
		var d = env_info.get("sun_direction", [0.0, -1.0, 0.0])
		var dir := Vector3(float(d[0]), float(d[1]), float(d[2])).normalized()
		var up := Vector3.UP if absf(dir.y) < 0.99 else Vector3.FORWARD
		sun.basis = Basis.looking_at(dir, up)  # DirectionalLight3D shines along -Z
		root.add_child(sun, true)
		sun.owner = root

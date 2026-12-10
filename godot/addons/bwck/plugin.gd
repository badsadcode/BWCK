@tool
extends EditorPlugin
## Registers the BWCK glTF extension so every .glb exported by BWCK is post-processed on import.
## Maps without BWCK extras are left untouched, so it is safe to keep enabled.

var _extension: GLTFDocumentExtension


func _enter_tree() -> void:
	_extension = preload("res://addons/bwck/bwck_gltf_extension.gd").new()
	GLTFDocument.register_gltf_document_extension(_extension)
	if not ProjectSettings.has_setting(BWCKGltfExtension.SETTING_ENTITY_SCENES):
		ProjectSettings.set_setting(BWCKGltfExtension.SETTING_ENTITY_SCENES, {})
	ProjectSettings.add_property_info({
		"name": BWCKGltfExtension.SETTING_ENTITY_SCENES,
		"type": TYPE_DICTIONARY,
		"hint_string": "classname -> res:// scene to instance under each entity marker",
	})
	ProjectSettings.set_initial_value(BWCKGltfExtension.SETTING_ENTITY_SCENES, {})
	for setting in [BWCKGltfExtension.SETTING_ENVIRONMENT, BWCKGltfExtension.SETTING_HIDE_TRIGGERS]:
		if not ProjectSettings.has_setting(setting):
			ProjectSettings.set_setting(setting, true)
		ProjectSettings.set_initial_value(setting, true)


func _exit_tree() -> void:
	if _extension:
		GLTFDocument.unregister_gltf_document_extension(_extension)
		_extension = null

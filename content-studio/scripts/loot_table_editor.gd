extends HBoxContainer

const STUDIO_THEME := preload("res://scripts/studio_theme.gd")

const SUPPORT_SCRIPT := preload("res://scripts/authoring_workspace_support.gd")

var _support: AuthoringWorkspaceSupport = SUPPORT_SCRIPT.new()
var _review := preload("res://scripts/authoring_preview.gd").new()
var _preview_error := Label.new()
var _client: AuthoringHostClient
var _current_definition: Dictionary = {}
var _catalog_rows: Dictionary = {}

var _search_edit: LineEdit
var _catalog_list: ItemList
var _id_edit: LineEdit
var _display_name_edit: LineEdit
var _description_edit: TextEdit
var _groups_edit: TextEdit
var _state_label: Label
var _updated_label: Label
var _ev_label: Label
var _operation: OptionButton
var _preview_button: Button
var _apply_button: Button
var _changes_container: VBoxContainer
var _validation_container: VBoxContainer


func _ready() -> void:
	_client = get_node("%AuthoringHostClient") as AuthoringHostClient
	_build_ui()
	_connect_client()


func open_resource(resource_id: String) -> void:
	_clear_review()
	_id_edit.text = resource_id
	if not resource_id.strip_edges().is_empty():
		_client.load_loot_table(resource_id)


func _build_ui() -> void:
	size_flags_horizontal = Control.SIZE_EXPAND_FILL
	size_flags_vertical = Control.SIZE_EXPAND_FILL
	add_theme_constant_override("separation", 14)

	var left := STUDIO_THEME.panel_content(self, 240)

	var catalog_heading := Label.new()
	catalog_heading.text = "Loot Tables"
	catalog_heading.add_theme_font_size_override("font_size", 20)
	left.add_child(catalog_heading)

	_search_edit = LineEdit.new()
	_search_edit.placeholder_text = "Search loot tables"
	left.add_child(_search_edit)

	var search_button := Button.new()
	search_button.text = "Search"
	left.add_child(search_button)

	_catalog_list = ItemList.new()
	_catalog_list.size_flags_vertical = Control.SIZE_EXPAND_FILL
	left.add_child(_catalog_list)

	var new_button := Button.new()
	new_button.text = "New Loot Table"
	left.add_child(new_button)

	var right := STUDIO_THEME.panel_content(self)
	var heading := Label.new()
	heading.text = "Loot table details"
	heading.add_theme_font_size_override("font_size", 22)
	right.add_child(heading)
	var pages := STUDIO_THEME.pages(right)
	right = STUDIO_THEME.page(pages, "Basics")

	_id_edit = LineEdit.new()
	_id_edit.placeholder_text = "loot_table_id"
	right.add_child(_labeled_control("Stable ID", _id_edit))

	_display_name_edit = LineEdit.new()
	_display_name_edit.placeholder_text = "Display name"
	right.add_child(_labeled_control("Display Name", _display_name_edit))

	_description_edit = TextEdit.new()
	_description_edit.custom_minimum_size = Vector2(0, 64)
	_description_edit.wrap_mode = TextEdit.LINE_WRAPPING_BOUNDARY
	right.add_child(_labeled_control("Description", _description_edit))

	var basics := right
	right = STUDIO_THEME.page(pages, "Groups")
	_groups_edit = TextEdit.new()
	_groups_edit.custom_minimum_size = Vector2(0, 280)
	_groups_edit.size_flags_vertical = Control.SIZE_EXPAND_FILL
	_groups_edit.wrap_mode = TextEdit.LINE_WRAPPING_NONE
	right.add_child(_labeled_control("Groups JSON", _groups_edit))

	right = basics
	var meta_row := VBoxContainer.new()
	_state_label = Label.new()
	_state_label.size_flags_horizontal = Control.SIZE_EXPAND_FILL
	_updated_label = Label.new()
	_updated_label.size_flags_horizontal = Control.SIZE_EXPAND_FILL
	meta_row.add_child(_state_label)
	meta_row.add_child(_updated_label)
	right.add_child(meta_row)

	_ev_label = Label.new()
	_ev_label.autowrap_mode = TextServer.AUTOWRAP_WORD_SMART
	right.add_child(_ev_label)

	right = STUDIO_THEME.panel_content(self, 264)
	var review_heading := Label.new()
	review_heading.text = "Review & apply"
	review_heading.add_theme_font_size_override("font_size", 20)
	right.add_child(review_heading)
	var buttons := VBoxContainer.new()
	_preview_button = Button.new()
	_preview_button.theme_type_variation = "PrimaryButton"
	_preview_button.text = "1. Preview changes"
	_apply_button = Button.new()
	_apply_button.text = "2. Apply changes"
	_apply_button.disabled = true
	_operation = OptionButton.new()
	for operation in [["Save as Draft", "save_draft"], ["Publish", "publish"], ["Disable", "disable"], ["Delete", "delete"]]:
		_operation.add_item(operation[0])
		_operation.set_item_metadata(_operation.item_count - 1, operation[1])
	_review.setup(_apply_button, _operation, [_id_edit, _display_name_edit, _description_edit, _groups_edit])
	_preview_error.autowrap_mode = TextServer.AUTOWRAP_WORD_SMART
	_preview_error.hide()
	buttons.add_child(_operation)
	buttons.add_child(_preview_button)
	buttons.add_child(_apply_button)
	buttons.add_child(_review.status)
	buttons.add_child(_preview_error)
	right.add_child(buttons)

	var lower := VBoxContainer.new()
	lower.size_flags_vertical = Control.SIZE_EXPAND_FILL
	_changes_container = VBoxContainer.new()
	_validation_container = VBoxContainer.new()
	lower.add_child(_scroll_box("Changes", _changes_container))
	lower.add_child(_scroll_box("Validation", _validation_container))
	right.add_child(lower)

	search_button.pressed.connect(func() -> void: _client.load_loot_tables(_search_edit.text))
	new_button.pressed.connect(_stage_new)
	_catalog_list.item_selected.connect(_on_catalog_selected)
	_preview_button.pressed.connect(func() -> void: _preview(str(_operation.get_selected_metadata())))
	_apply_button.pressed.connect(_apply_preview)


func _connect_client() -> void:
	_client.loot_table_catalog_received.connect(_on_catalog_received)
	_client.loot_table_definition_received.connect(_on_definition_received)
	_client.loot_table_preview_received.connect(_on_preview_received)
	_client.loot_table_mutation_completed.connect(_on_mutation_completed)
	_client.loot_table_delete_completed.connect(_on_deleted)
	_client.request_failed.connect(_on_request_failed)


func _on_catalog_received(payload: Dictionary) -> void:
	_catalog_rows.clear()
	_catalog_list.clear()
	var items: Variant = payload.get("items", [])
	if items is not Array:
		return
	for item_variant in items:
		if item_variant is not Dictionary:
			continue
		var item := item_variant as Dictionary
		var id := str(item.get("loot_table_id", ""))
		_catalog_rows[id] = item
		_catalog_list.add_item("%s  [%s]" % [
			str(item.get("display_name", id)),
			str(item.get("publication_state", "Draft")),
		])
		_catalog_list.set_item_metadata(_catalog_list.item_count - 1, id)


func _on_definition_received(payload: Dictionary) -> void:
	if payload.get("loot_table_id") != _current_definition.get("loot_table_id"):
		_clear_review()
	else:
		_review.invalidate()
	_preview_error.hide()
	_current_definition = payload
	_id_edit.text = str(payload.get("loot_table_id", ""))
	_display_name_edit.text = str(payload.get("display_name", ""))
	_description_edit.text = str(payload.get("description", ""))
	_groups_edit.text = JSON.stringify(payload.get("groups", []), "\t")
	_state_label.text = "State: %s" % str(payload.get("publication_state", "Draft"))
	_updated_label.text = "Updated: %s" % str(payload.get("updated_at_utc", "not saved"))
	_render_ev(payload.get("expected_value", {}))


func _on_preview_received(payload: Dictionary) -> void:
	var operation := str(_operation.get_selected_metadata())
	var applicable := bool(payload.get("valid_for_draft", false))
	if operation != "save_draft":
		applicable = not _has_error(payload.get("messages", []))
	if not _review.accept(payload, _snapshot(), applicable):
		return
	_apply_button.text = "Apply %s" % _support.operation_name(operation)
	_support.render_changes(_changes_container, payload.get("changes", []))
	_support.render_validation(_validation_container, payload.get("messages", []))
	_render_ev(payload.get("expected_value", {}))


func _on_mutation_completed(payload: Dictionary) -> void:
	var table: Dictionary = payload.get("loot_table", {}) as Dictionary
	_on_definition_received(table)
	_client.load_loot_tables(_search_edit.text)


func _on_deleted(payload: Dictionary) -> void:
	_stage_new()
	_client.load_loot_tables(_search_edit.text)


func _on_request_failed(operation: String, message: String, errors: Array) -> void:
	if not operation.begins_with("loot_table"):
		return
	if operation == AuthoringHostClient.OP_LOOT_TABLE_PREVIEW and not _review.fail():
		return
	_preview_error.text = message
	for error in errors:
		_preview_error.text += "\n" + str(error.get("message", ""))
	_preview_error.show()


func _on_catalog_selected(index: int) -> void:
	var id := str(_catalog_list.get_item_metadata(index))
	if not id.is_empty():
		_review.invalidate()
		_client.load_loot_table(id)


func _stage_new() -> void:
	_current_definition = {}
	_id_edit.text = ""
	_display_name_edit.text = ""
	_description_edit.text = ""
	_groups_edit.text = JSON.stringify([], "\t")
	_state_label.text = "State: Draft"
	_updated_label.text = "Updated: not saved"
	_clear_review()


func _clear_review() -> void:
	_review.clear_document()
	_preview_error.hide()
	_support.clear_container(_changes_container)
	_support.clear_container(_validation_container)
	_ev_label.text = "Expected value: not previewed"


func _snapshot() -> Dictionary:
	return {
		"id": _id_edit.text,
		"version": _current_definition.get("updated_at_utc"),
		"operation": _operation.get_selected_metadata(),
		"display_name": _display_name_edit.text,
		"description": _description_edit.text,
		"groups": _groups_edit.text,
	}


func _preview(operation: String) -> void:
	_preview_error.hide()
	var id := _id_edit.text.strip_edges()
	if id.is_empty():
		_review.invalidate()
		_preview_error.text = "Loot table id is required."
		_preview_error.show()
		return
	var json := JSON.new()
	if json.parse(_groups_edit.text) != OK or json.data is not Array:
		_review.invalidate()
		_preview_error.text = "Groups JSON must be a valid array."
		_preview_error.show()
		return
	var parsed: Array = json.data
	_review.begin(_snapshot())
	_client.preview_loot_table(id, {
		"display_name": _display_name_edit.text,
		"description": _description_edit.text,
		"groups": parsed,
		"expected_updated_at_utc": _current_definition.get("updated_at_utc", null),
		"target_operation": operation,
	})


func _apply_preview() -> void:
	var id := _id_edit.text.strip_edges()
	var operation := str(_operation.get_selected_metadata())
	var signature := _review.take_signature(_snapshot())
	if signature.is_empty():
		return
	match operation:
		"save_draft":
			var parsed: Variant = JSON.parse_string(_groups_edit.text)
			_client.save_loot_table_draft(id, {
				"display_name": _display_name_edit.text,
				"description": _description_edit.text,
				"groups": parsed,
				"expected_updated_at_utc": _current_definition.get("updated_at_utc", null),
				"preview_signature": signature,
			})
		"publish":
			_client.publish_loot_table(id, _current_definition.get("updated_at_utc", null), signature)
		"disable":
			_client.disable_loot_table(id, _current_definition.get("updated_at_utc", null), signature)
		"delete":
			_client.delete_loot_table(id, _current_definition.get("updated_at_utc", null), signature)


func _render_ev(value: Variant) -> void:
	if value is not Dictionary:
		_ev_label.text = "Expected value: unavailable"
		return
	var ev := value as Dictionary
	var lines := PackedStringArray()
	for message in ev.get("diagnostics", []):
		lines.append(str(message.message))
	if not ev.get("valid", false):
		lines.append("Loot report unavailable")
		_ev_label.text = "\n".join(lines)
		return
	lines.append("Expected reference value: %s" % ev.total_reference_value.display)
	var no_drop := str(ev.no_drop_probability.display)
	var blocked: Variant = ev.get("no_drop_probability_if_key_blocked")
	if blocked is Dictionary:
		no_drop = "Conditional · %s if key eligible, %s if blocked" % [no_drop, blocked.display]
	lines.append("Chance of no items: %s" % no_drop)
	for row in ev.item_totals:
		var chance: Variant = row.get("effective_probability")
		var quantity := str(int(row.min_quantity))
		if row.min_quantity != row.max_quantity:
			quantity += "–" + str(int(row.max_quantity))
		lines.append("%s · Drop chance per kill %s · Quantity %s" % [
			row.display_name, chance.display if chance is Dictionary else "Conditional — unavailable", quantity])
	_ev_label.text = "\n".join(lines)


func _has_error(messages: Variant) -> bool:
	if messages is not Array:
		return false
	for message_variant in messages:
		if message_variant is Dictionary and str((message_variant as Dictionary).get("severity", "")) == "Error":
			return true
	return false


func _labeled_control(label_text: String, control: Control) -> Control:
	var box := VBoxContainer.new()
	var label := Label.new()
	label.text = label_text
	box.add_child(label)
	box.add_child(control)
	return box


func _scroll_box(title: String, content: VBoxContainer) -> Control:
	var box := VBoxContainer.new()
	box.size_flags_horizontal = Control.SIZE_EXPAND_FILL
	box.size_flags_vertical = Control.SIZE_EXPAND_FILL
	var label := Label.new()
	label.text = title
	box.add_child(label)
	var scroll := ScrollContainer.new()
	scroll.size_flags_vertical = Control.SIZE_EXPAND_FILL
	scroll.add_child(content)
	box.add_child(scroll)
	return box

extends RefCounted

# One per editor. Keep the displayed report separate from permission to write.
var status := Label.new()
var _apply_button: Button
var _snapshot: Dictionary = {}
var _pending := false
var _has_report := false
var _signature := ""


func setup(apply_button: Button, operation: OptionButton, fields: Array) -> void:
	_apply_button = apply_button
	status.autowrap_mode = TextServer.AUTOWRAP_WORD_SMART
	status.hide()
	operation.item_selected.connect(invalidate)
	for field in fields:
		field.text_changed.connect(invalidate)
		if field is TextEdit:
			field.text_set.connect(invalidate)


func invalidate(_change: Variant = null) -> void:
	_pending = false
	_snapshot = {}
	_signature = ""
	_apply_button.disabled = true
	_apply_button.text = "2. Apply changes"
	if _has_report:
		status.text = "Out of date · Preview again before applying."
		status.show()
	else:
		status.hide()


func clear_document() -> void:
	_has_report = false
	invalidate()


func begin(snapshot: Dictionary) -> void:
	invalidate()
	_snapshot = snapshot
	_pending = true
	status.text = "Out of date · Validating changes…" if _has_report else "Validating changes…"
	status.show()


func fail() -> bool:
	if not _pending:
		return false
	invalidate()
	return true


func accept(payload: Dictionary, current: Dictionary, applicable: bool) -> bool:
	if not _pending:
		return false
	if current != _snapshot:
		invalidate()
		return false
	if payload.get("target_operation") != current.operation or payload.get("messages") is not Array:
		invalidate()
		status.text = "Out of date · Unexpected preview response. Preview again."
		status.show()
		return false
	_pending = false
	_has_report = true
	status.text = "Current preview · " + current.operation.capitalize()
	status.show()
	var signature: Variant = payload.get("preview_signature")
	if signature is not String or signature.strip_edges().is_empty():
		status.text = "Missing preview signature. Preview again."
	elif applicable:
		_signature = signature
		_apply_button.disabled = false
	return true


# Recheck even for direct actions and programmatic changes that emit no UI signal.
func take_signature(current: Dictionary) -> String:
	if current != _snapshot:
		invalidate()
		return ""
	var signature := _signature
	if not signature.is_empty():
		invalidate()
	return signature

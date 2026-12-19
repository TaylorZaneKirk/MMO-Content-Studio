extends SceneTree

var editor: DialogueEditor
var graph: GraphEdit
var failed := false


func _initialize() -> void:
	call_deferred("_run_fixture")


func _run_fixture() -> void:
	# Use the shipped Dialogue panel and client signals without Main's host handshake.
	var main := (load("res://scenes/Main.tscn") as PackedScene).instantiate()
	main.set_script(null)
	editor = main.get_node("%Dialogue")
	var client: AuthoringHostClient = main.get_node("%AuthoringHostClient")
	root.add_child(main)
	var tabs: TabContainer = main.get_node("%Tabs")
	graph = editor._graph
	client.dialogue_options_received.emit({})
	client.dialogue_definition_received.emit({
		"dialogue_definition_id": "fixture",
		"entry_points": [{"entry_id": "start", "node_id": "reply"}],
		"nodes": [
			{"node_id": "ask", "node_type": "player_choice", "choices": [
				{"choice_id": "one", "text": "First", "target_node_id": "reply", "choice_order": 0},
				{"choice_id": "two", "text": "Second", "target_node_id": "reply", "choice_order": 1,
					"conditions": [{"condition_type": "has_item", "item_id": "coin", "item_quantity": 1}],
					"effects": [{"effect_id": "give", "effect_type": "grant_item", "item_id": "coin", "quantity": 2}]},
			]},
			{"node_id": "reply", "node_type": "end", "choices": []},
			{"node_id": "other", "node_type": "end", "choices": []},
			{"node_id": "intro", "node_type": "speaker_text", "next_node_id": "reply", "choices": []},
		],
	})
	tabs.current_tab = editor.get_index()
	await process_frame
	var ask := editor._find_node("ask")
	var first: Dictionary = ask.choices[0].duplicate(true)
	var second: Dictionary = ask.choices[1]
	var original := second.duplicate(true)
	var source := _view("ask")
	var reply := _view("reply")
	_expect(source.get_output_port_count() == 2 and source.get_output_port_slot(0) == 1, "Input summary consumes no output")
	_expect(source.get_child(source.get_output_port_slot(1)).text.contains("two"), "Choice port is labeled")
	_expect(graph.is_node_connected(source.name, 0, reply.name, 0) and graph.is_node_connected(source.name, 1, reply.name, 0), "Both choices reach reply")
	editor._text.text = "Unsaved question"
	editor._node_id.text = "question"
	graph.disconnection_request.emit(source.name, 1, reply.name, 0)
	_expect(second.target_node_id == "" and ask.choices[0] == first, "Disconnect only the second choice during source rename")
	_expect(ask.text == "Unsaved question" and ask.node_id == "question", "Pending edits survived")
	_link("question", 1, "other")
	_expect(second.target_node_id == "other" and ask.choices[0] == first, "Reconnect only the second choice")
	_link("question", 1, "reply")
	var retired := _view("question")
	var old_reply := _view("reply")
	ask.choices.reverse()
	# The displayed row still represents "two" until the graph is rebuilt.
	_link("question", 1, "other")
	_expect(second.target_node_id == "other" and ask.choices[1] == first, "Reorder before event keeps the displayed identity")
	_link("question", 0, "reply")
	editor._rebuild_graph()
	graph.disconnection_request.emit(retired.name, 1, old_reply.name, 0)
	_expect(ask.choices[1] == first and second == original, "Retired port cannot edit the new occupant")
	graph.node_selected.emit(_view("reply"))
	editor._node_id.text = "answer"
	graph.disconnection_request.emit(_view("question").name, 0, _view("reply").name, 0)
	var intro := editor._find_node("intro")
	_expect(second.target_node_id == "" and ask.choices[1].target_node_id == "answer", "Reordered disconnect follows target rename")
	_expect(intro.next_node_id == "answer" and editor._current_dialogue.entry_points[0].node_id == "answer", "Rename preserves Next and entry")
	_link("question", 0, "other")
	original.target_node_id = "other"
	_expect(second == original and ask.text == "Unsaved question", "Retarget preserves text, conditions and effects")
	graph.disconnection_request.emit(_view("question").name, 0, _view("answer").name, 0)
	_link("question", 2, "answer")
	_expect(second == original, "Unrelated edge and missing port ignored")
	_link("intro", 0, "other")
	_expect(intro.next_node_id == "other" and second == original, "Next is independent")
	second.target_node_id = "answer"
	_link("question", 0, "other")
	_expect(second.target_node_id == "answer", "Stale port cannot overwrite a newer draft target")
	editor._rebuild_graph()
	graph.node_selected.emit(_view("intro"))
	editor._select_option(editor._next_node, "answer")
	editor._next_node.item_selected.emit(editor._next_node.selected)
	graph.connect_node(_view("intro").name, 0, _view("other").name, 0)
	_expect(editor._payload().nodes[3].next_node_id == "answer", "Stale visual connection cannot overwrite inspector")
	graph.node_selected.emit(_view("question"))
	var row := editor._choices.get_child(0)
	row.get_child(0).text_changed.emit("renamed")
	var picker := row.get_child(2) as OptionButton
	editor._select_option(picker, "answer")
	picker.item_selected.emit(picker.selected)
	_expect(second.choice_id == "renamed" and second.target_node_id == "answer", "Inspector follows renamed choice")
	editor._add_choice_button.pressed.emit()
	var menu := editor.get_child(-1) as PopupMenu
	_expect(ask.choices.size() == 2, "Opening target picker creates no implicit choice")
	menu.index_pressed.emit(2)
	menu.hide()
	_expect(ask.choices.size() == 3 and ask.choices[2].target_node_id == "answer", "Explicit target creates one choice")
	client.dialogue_definition_received.emit({"dialogue_definition_id": "empty", "nodes": []})
	editor._add_node("player_choice")
	_expect(editor._current_dialogue.nodes.is_empty() and editor._status.text.contains("valid ID"), "No implicit target when the graph is empty")
	main.queue_free()
	await process_frame
	if not failed:
		print("PASS native dialogue graph choice fixture")
	quit(1 if failed else 0)


func _view(node_id: String) -> GraphNode:
	for child in graph.get_children():
		if child is GraphNode and child.title.begins_with(node_id + " "):
			return child
	return null


func _link(source: String, port: int, target: String) -> void:
	graph.connection_request.emit(_view(source).name, port, _view(target).name, 0)


func _expect(ok: bool, message: String) -> void:
	if not ok:
		failed = true
		push_error(message)

using MMO.ContentStudio.AuthoringHost.Contracts;
using MMO.ContentStudio.AuthoringHost.Persistence;

namespace MMO.ContentStudio.AuthoringHost.Services;

public sealed class DialogueDefinitionValidator
{
    private static readonly HashSet<string> DraftBlockingValidationCodes = new(StringComparer.Ordinal)
    {
        "dialogue_invalid_definition",
        "dialogue_invalid_graph",
        "dialogue_unsupported_node_type",
        "dialogue_invalid_condition",
        "dialogue_invalid_effect",
        "dialogue_unsupported_condition",
        "dialogue_unsupported_effect"
    };

    private readonly DialogueGraphAnalyzer _analyzer;

    public DialogueDefinitionValidator(DialogueGraphAnalyzer analyzer)
    {
        _analyzer = analyzer;
    }

    public DialogueValidationOutcome Validate(
        string dialogueDefinitionId,
        DialogueDraft draft,
        DialogueDefinitionRecord? existing,
        bool forPublication)
    {
        var messages = new List<ApiError>();
        ValidateIdentity(dialogueDefinitionId, draft, existing, messages);
        ValidateShape(draft, messages);
        var analysis = _analyzer.Analyze(draft);
        AddGraphDiagnostics(draft, analysis, messages, forPublication);
        ValidateNodeSemantics(draft, messages, forPublication);

        if (forPublication && messages.Any(message => message.Severity == ValidationSeverity.Error))
        {
            messages.Add(new ApiError(
                "dialogue_publish_blocked",
                "Dialogue publication is blocked until graph validation errors are resolved.",
                ValidationSeverity.Error,
                "publication_state"));
        }

        if (existing is not null && existing.PublicationState == "Published" && !forPublication)
        {
            messages.Add(new ApiError(
                "save_will_unpublish_dialogue",
                "Saving this published dialogue changes its Content Studio lifecycle state to Draft; publish again before exporting it to the runtime catalog.",
                ValidationSeverity.Warning,
                "publication_state"));
        }

        var hasErrors = messages.Any(message => message.Severity == ValidationSeverity.Error);
        var hasDraftBlockingErrors = messages.Any(IsDraftBlocking);
        return new DialogueValidationOutcome(!hasDraftBlockingErrors, !hasErrors, messages, analysis);
    }

    public static bool IsDraftBlocking(ApiError message) =>
        message.Severity == ValidationSeverity.Error
        && DraftBlockingValidationCodes.Contains(message.Code);

    public static void ValidateIdentity(
        string dialogueDefinitionId,
        DialogueDraft draft,
        DialogueDefinitionRecord? existing,
        ICollection<ApiError> messages)
    {
        if (!DialogueDomainRules.IsStableId(dialogueDefinitionId))
        {
            messages.Add(new ApiError(
                "dialogue_invalid_definition",
                "Dialogue definition IDs must be lowercase snake-case stable identifiers starting with a letter.",
                ValidationSeverity.Error,
                "dialogue_definition_id"));
        }
        if (existing is not null
            && !string.Equals(existing.DialogueDefinitionId, dialogueDefinitionId, StringComparison.Ordinal))
        {
            messages.Add(new ApiError(
                "dialogue_invalid_definition",
                "Dialogue definition identity is immutable after creation.",
                ValidationSeverity.Error,
                "dialogue_definition_id"));
        }
        if (draft.DisplayName.Length is < 1 or > DialogueAuthoringRegistry.MaxDisplayNameLength
            || draft.DisplayName.Any(char.IsControl))
        {
            messages.Add(new ApiError(
                "dialogue_invalid_definition",
                "Display name must contain 1-100 printable characters.",
                ValidationSeverity.Error,
                "display_name"));
        }
        if (draft.SchemaVersion != DialogueAuthoringRegistry.CurrentSchemaVersion)
        {
            messages.Add(new ApiError(
                "dialogue_invalid_definition",
                $"Dialogue schema version must be {DialogueAuthoringRegistry.CurrentSchemaVersion}.",
                ValidationSeverity.Error,
                "schema_version"));
        }
    }

    public static void ValidateShape(DialogueDraft draft, ICollection<ApiError> messages)
    {
        AddDuplicateMessages(
            draft.EntryPoints.Select(entry => entry.EntryId),
            "dialogue_invalid_graph",
            "Entry point IDs must be unique within a dialogue definition.",
            "entry_points",
            messages);
        AddDuplicateMessages(
            draft.Nodes.Select(node => node.NodeId),
            "dialogue_invalid_graph",
            "Node IDs must be unique within a dialogue definition.",
            "nodes",
            messages);

        if (draft.Nodes.Count > DialogueAuthoringRegistry.MaxNodes)
        {
            messages.Add(new ApiError(
                "dialogue_invalid_graph",
                $"A dialogue definition can contain at most {DialogueAuthoringRegistry.MaxNodes} nodes.",
                ValidationSeverity.Error,
                "nodes"));
        }

        foreach (var entry in draft.EntryPoints)
        {
            if (!DialogueDomainRules.IsStableId(entry.EntryId))
            {
                messages.Add(InvalidId("entry_id", entry.EntryId));
            }
            if (!DialogueDomainRules.IsStableId(entry.NodeId))
            {
                messages.Add(InvalidId("entry_points.node_id", entry.NodeId));
            }
            if (!DialogueDomainRules.IsOrderValueSupported(entry.EntryOrder))
            {
                messages.Add(InvalidOrder("entry_order"));
            }
            ValidateConditions(entry.Conditions, $"entry point '{entry.EntryId}'", "entry_points.conditions", messages);
        }

        foreach (var node in draft.Nodes)
        {
            if (!DialogueDomainRules.IsStableId(node.NodeId))
            {
                messages.Add(InvalidId("node_id", node.NodeId));
            }
            if (!DialogueDomainRules.IsSupportedNodeType(node.NodeType))
            {
                messages.Add(new ApiError(
                    "dialogue_unsupported_node_type",
                    $"Node '{node.NodeId}' uses unsupported type '{node.NodeType}'.",
                    ValidationSeverity.Error,
                    "node_type"));
            }
            if (!DialogueDomainRules.IsFinite(node.CanvasX) || !DialogueDomainRules.IsFinite(node.CanvasY))
            {
                messages.Add(new ApiError(
                    "dialogue_invalid_graph",
                    $"Node '{node.NodeId}' canvas coordinates must be finite.",
                    ValidationSeverity.Error,
                    "canvas_x"));
            }
            if (node.Text is { Length: > DialogueAuthoringRegistry.MaxTextLength })
            {
                messages.Add(new ApiError(
                    "dialogue_invalid_definition",
                    $"Node '{node.NodeId}' text exceeds the supported length.",
                    ValidationSeverity.Error,
                    "text"));
            }
            if (node.EditorNotes is { Length: > DialogueAuthoringRegistry.MaxNotesLength }
                || node.EditorNotes?.Any(character => char.IsControl(character) && character is not '\r' and not '\n' and not '\t') == true)
            {
                messages.Add(new ApiError(
                    "dialogue_invalid_definition",
                    $"Node '{node.NodeId}' editor notes must be printable authoring metadata.",
                    ValidationSeverity.Error,
                    "editor_notes"));
            }
            if (node.Choices.Count > DialogueAuthoringRegistry.MaxChoicesPerNode)
            {
                messages.Add(new ApiError(
                    "dialogue_invalid_graph",
                    $"Node '{node.NodeId}' has too many choices.",
                    ValidationSeverity.Error,
                    "choices"));
            }

            AddDuplicateMessages(
                node.Choices.Select(choice => choice.ChoiceId),
                "dialogue_invalid_graph",
                $"Choice IDs must be unique within node '{node.NodeId}'.",
                "choices",
                messages);
            foreach (var choice in node.Choices)
            {
                if (!DialogueDomainRules.IsStableId(choice.ChoiceId))
                {
                    messages.Add(InvalidId("choice_id", choice.ChoiceId));
                }
                if (!DialogueDomainRules.IsStableId(choice.TargetNodeId))
                {
                    messages.Add(InvalidId("target_node_id", choice.TargetNodeId));
                }
                if (!DialogueDomainRules.IsOrderValueSupported(choice.ChoiceOrder))
                {
                    messages.Add(InvalidOrder("choice_order"));
                }
                if (string.IsNullOrWhiteSpace(choice.Text))
                {
                    messages.Add(new ApiError(
                        "dialogue_invalid_graph",
                        $"Choice '{choice.ChoiceId}' text is required.",
                        ValidationSeverity.Error,
                        "choices.text"));
                }
                ValidateConditions(choice.Conditions, $"choice '{choice.ChoiceId}'", "choices.conditions", messages);
                ValidateEffects(choice.Effects ?? [], $"choice '{choice.ChoiceId}'", "choices.effects", messages);
            }
        }

        if (draft.MetadataDescription is { Length: > DialogueAuthoringRegistry.MaxNotesLength }
            || draft.Notes is { Length: > DialogueAuthoringRegistry.MaxNotesLength })
        {
            messages.Add(new ApiError(
                "dialogue_invalid_definition",
                "Dialogue authoring metadata fields are too long.",
                ValidationSeverity.Error,
                "notes"));
        }
    }

    public static void AddGraphDiagnostics(
        DialogueDraft draft,
        DialogueGraphAnalysis analysis,
        ICollection<ApiError> messages,
        bool forPublication)
    {
        if (draft.EntryPoints.Count == 0)
        {
            messages.Add(new ApiError(
                forPublication ? "dialogue_entry_target_missing" : "dialogue_invalid_graph",
                "Dialogue definitions need at least one entry point before publication.",
                forPublication ? ValidationSeverity.Error : ValidationSeverity.Warning,
                "entry_points"));
        }
        foreach (var target in analysis.DanglingTargetNodeIds)
        {
            messages.Add(new ApiError(
                "dialogue_transition_target_missing",
                $"Transition target node '{target}' does not exist.",
                forPublication ? ValidationSeverity.Error : ValidationSeverity.Warning,
                "node_id"));
        }
        foreach (var nodeId in analysis.UnreachableNodeIds)
        {
            messages.Add(new ApiError(
                "dialogue_invalid_graph",
                $"Node '{nodeId}' is not reachable from an entry point.",
                forPublication ? ValidationSeverity.Error : ValidationSeverity.Warning,
                "nodes"));
        }
        if (analysis.TerminalNodeIds.Count == 0)
        {
            messages.Add(new ApiError(
                "dialogue_invalid_graph",
                "At least one reachable end node is required before publication.",
                forPublication ? ValidationSeverity.Error : ValidationSeverity.Warning,
                "nodes"));
        }
        foreach (var nodeId in analysis.NodesWithoutTerminalPath)
        {
            messages.Add(new ApiError(
                "dialogue_invalid_graph",
                $"Node '{nodeId}' does not have a path to an end node.",
                forPublication ? ValidationSeverity.Error : ValidationSeverity.Warning,
                "nodes"));
        }
        if (draft.EntryPoints.Count > 1)
        {
            messages.Add(new ApiError(
                "dialogue_invalid_graph",
                "Multiple entry points are allowed; runtime selects the highest-priority eligible entry point.",
                ValidationSeverity.Warning,
                "entry_points"));
        }
        foreach (var duplicateOrder in analysis.DuplicateOrderFields)
        {
            var isAuthoringLayout = duplicateOrder.StartsWith("nodes.canvas_position:", StringComparison.Ordinal);
            messages.Add(new ApiError(
                "dialogue_invalid_graph",
                isAuthoringLayout
                    ? $"Authoring canvas position is shared by multiple nodes: {duplicateOrder}."
                    : $"Runtime ordering value is duplicated: {duplicateOrder}.",
                isAuthoringLayout ? ValidationSeverity.Warning : ValidationSeverity.Error,
                duplicateOrder));
        }
    }

    // Check submitted links before NormalizeNode removes fields incompatible with the type.
    public static ApiError? ValidateNodeLinks(DialogueNode node)
    {
        var hasNext = !string.IsNullOrWhiteSpace(node.NextNodeId);
        switch (DialogueDomainRules.NormalizeNodeType(node.NodeType))
        {
            case DialogueAuthoringRegistry.SpeakerTextNodeType when node.Choices.Count > 0:
                return new ApiError(
                    "dialogue_invalid_graph",
                    $"Speaker text node '{node.NodeId}' cannot own choices.",
                    ValidationSeverity.Error,
                    "choices");
            case DialogueAuthoringRegistry.PlayerChoiceNodeType when hasNext:
                return new ApiError(
                    "dialogue_invalid_graph",
                    $"Player choice node '{node.NodeId}' must transition through choices, not next_node_id.",
                    ValidationSeverity.Error,
                    "next_node_id");
            case DialogueAuthoringRegistry.EndNodeType when hasNext || node.Choices.Count > 0:
                return new ApiError(
                    "dialogue_invalid_graph",
                    $"End node '{node.NodeId}' cannot have outgoing transitions. Clear next_node_id and choices.",
                    ValidationSeverity.Error,
                    hasNext ? "next_node_id" : "choices");
            default:
                return null;
        }
    }

    public static void ValidateNodeSemantics(
        DialogueDraft draft,
        ICollection<ApiError> messages,
        bool forPublication)
    {
        foreach (var node in draft.Nodes)
        {
            if (ValidateNodeLinks(node) is { } error)
            {
                messages.Add(error);
            }

            switch (node.NodeType)
            {
                case DialogueAuthoringRegistry.SpeakerTextNodeType:
                    if (forPublication && string.IsNullOrWhiteSpace(node.Text))
                    {
                        messages.Add(new ApiError(
                            "dialogue_invalid_graph",
                            $"Speaker text node '{node.NodeId}' needs text before publication.",
                            ValidationSeverity.Error,
                            "text"));
                    }
                    if (forPublication && string.IsNullOrWhiteSpace(node.Speaker))
                    {
                        messages.Add(new ApiError(
                            "dialogue_invalid_graph",
                            $"Speaker text node '{node.NodeId}' needs a speaker before publication.",
                            ValidationSeverity.Error,
                            "speaker"));
                    }
                    break;
                case DialogueAuthoringRegistry.PlayerChoiceNodeType:
                    if (forPublication && node.Choices.Count == 0)
                    {
                        messages.Add(new ApiError(
                            "dialogue_invalid_graph",
                            $"Player choice node '{node.NodeId}' needs at least one choice before publication.",
                            ValidationSeverity.Error,
                            "choices"));
                    }
                    break;
            }
        }
    }

    private static void AddDuplicateMessages(
        IEnumerable<string> ids,
        string code,
        string message,
        string field,
        ICollection<ApiError> messages)
    {
        if (ids.GroupBy(id => id, StringComparer.Ordinal).Any(group => group.Count() > 1))
        {
            messages.Add(new ApiError(code, message, ValidationSeverity.Error, field));
        }
    }

    private static ApiError InvalidId(string field, string value) => new(
        "dialogue_invalid_graph",
        $"Dialogue stable identifier '{value}' in {field} is malformed.",
        ValidationSeverity.Error,
        field);

    private static ApiError InvalidOrder(string field) => new(
        "dialogue_invalid_graph",
        $"{field} must be between 0 and {DialogueAuthoringRegistry.MaxOrderValue}.",
        ValidationSeverity.Error,
        field);

    private static ApiError UnsupportedCondition(string field) => new(
        "dialogue_unsupported_condition",
        "Only quest_status, quest_step, and has_item dialogue conditions are authorable in QV3.",
        ValidationSeverity.Error,
        field);

    private static ApiError UnsupportedEffect(string field) => new(
        "dialogue_unsupported_effect",
        "Only start_quest, advance_quest, complete_quest, grant_item, remove_item, and grant_experience effects are authorable in QV4.",
        ValidationSeverity.Error,
        field);

    private static void ValidateConditions(
        IReadOnlyList<DialogueCondition> conditions,
        string owner,
        string field,
        ICollection<ApiError> messages)
    {
        foreach (var condition in conditions)
        {
            switch (condition.ConditionType)
            {
                case DialogueAuthoringRegistry.QuestStatusConditionType:
                    RequireStableId(condition.QuestId, $"{field}.quest_id", messages);
                    RequireQuestStatus(condition.Status, $"{field}.status", messages);
                    RequireAbsent(condition.StepId, $"{field}.step_id", owner, messages);
                    RequireAbsent(condition.ItemId, $"{field}.item_id", owner, messages);
                    RequireAbsent(condition.Quantity, $"{field}.quantity", owner, messages);
                    break;
                case DialogueAuthoringRegistry.QuestStepConditionType:
                    RequireStableId(condition.QuestId, $"{field}.quest_id", messages);
                    RequireStableId(condition.StepId, $"{field}.step_id", messages);
                    RequireAbsent(condition.Status, $"{field}.status", owner, messages);
                    RequireAbsent(condition.ItemId, $"{field}.item_id", owner, messages);
                    RequireAbsent(condition.Quantity, $"{field}.quantity", owner, messages);
                    break;
                case DialogueAuthoringRegistry.HasItemConditionType:
                    RequireStableId(condition.ItemId, $"{field}.item_id", messages);
                    if (condition.Quantity is null or < 1)
                    {
                        messages.Add(new ApiError(
                            "dialogue_invalid_condition",
                            $"Condition on {owner} must define quantity >= 1.",
                            ValidationSeverity.Error,
                            $"{field}.quantity"));
                    }
                    RequireAbsent(condition.QuestId, $"{field}.quest_id", owner, messages);
                    RequireAbsent(condition.Status, $"{field}.status", owner, messages);
                    RequireAbsent(condition.StepId, $"{field}.step_id", owner, messages);
                    break;
                default:
                    messages.Add(UnsupportedCondition(field));
                    break;
            }
        }
    }

    private static void RequireStableId(
        string? value,
        string field,
        ICollection<ApiError> messages)
    {
        if (string.IsNullOrWhiteSpace(value) || !DialogueDomainRules.IsStableId(value))
        {
            var isEffect = field.Contains("effects", StringComparison.Ordinal);
            messages.Add(new ApiError(
                isEffect ? "dialogue_invalid_effect" : "dialogue_invalid_condition",
                $"{field} must be a lowercase snake-case stable identifier.",
                ValidationSeverity.Error,
                field));
        }
    }

    private static void ValidateEffects(
        IReadOnlyList<DialogueEffect> effects,
        string owner,
        string field,
        ICollection<ApiError> messages)
    {
        AddDuplicateMessages(
            effects.Select(effect => effect.EffectId),
            "dialogue_invalid_effect",
            $"Effect IDs must be unique within {owner}.",
            field,
            messages);
        if (effects.GroupBy(effect => effect.EffectOrder).Any(group => group.Count() > 1))
        {
            messages.Add(new ApiError(
                "dialogue_invalid_effect",
                $"Effect orders must be unique within {owner}.",
                ValidationSeverity.Error,
                $"{field}.effect_order"));
        }

        foreach (var effect in effects)
        {
            RequireStableId(effect.EffectId, $"{field}.effect_id", messages);
            if (!DialogueDomainRules.IsOrderValueSupported(effect.EffectOrder))
            {
                messages.Add(InvalidOrder($"{field}.effect_order"));
            }

            switch (effect.EffectType)
            {
                case DialogueAuthoringRegistry.StartQuestEffectType:
                case DialogueAuthoringRegistry.AdvanceQuestEffectType:
                case DialogueAuthoringRegistry.CompleteQuestEffectType:
                    RequireStableId(effect.QuestId, $"{field}.quest_id", messages);
                    RequireStableId(effect.TransitionId, $"{field}.transition_id", messages);
                    RequireAbsent(effect.ItemId, $"{field}.item_id", owner, messages);
                    RequireAbsent(effect.Quantity, $"{field}.quantity", owner, messages);
                    RequireAbsent(effect.SkillId, $"{field}.skill_id", owner, messages);
                    RequireAbsent(effect.XpAmount, $"{field}.xp_amount", owner, messages);
                    break;
                case DialogueAuthoringRegistry.GrantItemEffectType:
                case DialogueAuthoringRegistry.RemoveItemEffectType:
                    RequireStableId(effect.ItemId, $"{field}.item_id", messages);
                    if (effect.Quantity is null or < 1)
                    {
                        messages.Add(new ApiError(
                            "dialogue_invalid_effect",
                            $"Effect on {owner} must define quantity >= 1.",
                            ValidationSeverity.Error,
                            $"{field}.quantity"));
                    }
                    RequireAbsent(effect.QuestId, $"{field}.quest_id", owner, messages);
                    RequireAbsent(effect.TransitionId, $"{field}.transition_id", owner, messages);
                    RequireAbsent(effect.SkillId, $"{field}.skill_id", owner, messages);
                    RequireAbsent(effect.XpAmount, $"{field}.xp_amount", owner, messages);
                    break;
                case DialogueAuthoringRegistry.GrantExperienceEffectType:
                    RequireStableId(effect.SkillId, $"{field}.skill_id", messages);
                    if (effect.XpAmount is null or <= 0)
                    {
                        messages.Add(new ApiError(
                            "dialogue_invalid_effect",
                            $"Effect on {owner} must define xp_amount > 0.",
                            ValidationSeverity.Error,
                            $"{field}.xp_amount"));
                    }
                    RequireAbsent(effect.QuestId, $"{field}.quest_id", owner, messages);
                    RequireAbsent(effect.TransitionId, $"{field}.transition_id", owner, messages);
                    RequireAbsent(effect.ItemId, $"{field}.item_id", owner, messages);
                    RequireAbsent(effect.Quantity, $"{field}.quantity", owner, messages);
                    break;
                default:
                    messages.Add(UnsupportedEffect(field));
                    break;
            }
        }
    }

    private static void RequireQuestStatus(
        string? value,
        string field,
        ICollection<ApiError> messages)
    {
        if (value is not "not_started" and not "active" and not "completed")
        {
            messages.Add(new ApiError(
                "dialogue_invalid_condition",
                "Quest status conditions must use not_started, active, or completed.",
                ValidationSeverity.Error,
                field));
        }
    }

    private static void RequireAbsent(
        string? value,
        string field,
        string owner,
        ICollection<ApiError> messages)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            var isEffect = field.Contains("effects", StringComparison.Ordinal);
            messages.Add(new ApiError(
                isEffect ? "dialogue_invalid_effect" : "dialogue_invalid_condition",
                $"{(isEffect ? "Effect" : "Condition")} on {owner} must not define {field}.",
                ValidationSeverity.Error,
                field));
        }
    }

    private static void RequireAbsent(
        int? value,
        string field,
        string owner,
        ICollection<ApiError> messages)
    {
        if (value is not null)
        {
            var isEffect = field.Contains("effects", StringComparison.Ordinal);
            messages.Add(new ApiError(
                field.Contains("effects", StringComparison.Ordinal) ? "dialogue_invalid_effect" : "dialogue_invalid_condition",
                $"{(isEffect ? "Effect" : "Condition")} on {owner} must not define {field}.",
                ValidationSeverity.Error,
                field));
        }
    }

    private static void RequireAbsent(
        long? value,
        string field,
        string owner,
        ICollection<ApiError> messages)
    {
        if (value is not null)
        {
            messages.Add(new ApiError(
                "dialogue_invalid_effect",
                $"Effect on {owner} must not define {field}.",
                ValidationSeverity.Error,
                field));
        }
    }
}

public sealed record DialogueValidationOutcome(
    bool ValidForDraft,
    bool ValidForPublication,
    IReadOnlyList<ApiError> Messages,
    DialogueGraphAnalysis Analysis);

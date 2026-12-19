using MMO.ContentStudio.AuthoringHost.Contracts;
using MMO.ContentStudio.AuthoringHost.Persistence;
using static MMO.ContentStudio.AuthoringHost.Services.LootTableDomainRules;
using static MMO.ContentStudio.AuthoringHost.Services.ExactRational;

namespace MMO.ContentStudio.AuthoringHost.Services;

// One calculation per root invocation. Keep mutually exclusive branches separate
// until their pre-roll decisions are resolved, including inside child tables.
public sealed class LootTableExpectedValueCalculator
{
    // GameRuntime.ResolveMobDefeat filters this item after the table has run.
    private const string CellarKey = "cellar_gate_key";

    public LootExpectedValueReport Calculate(
        string rootLootTableId,
        IReadOnlyList<LootTableRecord> tables,
        IReadOnlyList<LootItemRecord> items,
        IReadOnlyList<ApiError>? validationMessages = null)
    {
        var diagnostics = validationMessages?.ToList() ?? [];
        var tableLookup = new Dictionary<string, LootTableRecord>(StringComparer.Ordinal);
        var itemLookup = new Dictionary<string, LootItemRecord>(StringComparer.Ordinal);
        var work = 0L;
        try
        {
            if (!diagnostics.Any(message => message.Severity == ValidationSeverity.Error))
            {
                foreach (var table in tables)
                    if (!tableLookup.TryAdd(table.LootTableId, table))
                        throw new InvalidDataException($"Ambiguous loot table ID '{table.LootTableId}'.");
                foreach (var item in items)
                    if (!itemLookup.TryAdd(item.ItemId, item))
                        throw new InvalidDataException($"Ambiguous item ID '{item.ItemId}'.");

                var result = EvaluateTable(rootLootTableId, rootLootTableId, 1, 1);
                return ToReport(result, itemLookup, diagnostics);
            }
        }
        catch (InvalidDataException error)
        {
            diagnostics.Add(new ApiError("loot_report_unavailable", error.Message, ValidationSeverity.Error));
        }
        catch (OverflowException)
        {
            diagnostics.Add(new ApiError("loot_report_overflow", "Loot totals exceed the supported numeric range.", ValidationSeverity.Error));
        }

        return new LootExpectedValueReport(false, ToContract(Zero), [], [], [], ToContract(Zero), false, diagnostics);

        void CountWork(long amount, string path)
        {
            work = checked(work + amount);
            if (work > MaxBoundedExpansion)
                throw new InvalidDataException($"Loot expansion exceeds {MaxBoundedExpansion} at {path}.");
        }

        Branch EvaluateTable(string lootTableId, string path, int depth, long invocations)
        {
            if (depth > MaxNestingDepth || !tableLookup.TryGetValue(lootTableId, out var table))
                throw new InvalidDataException($"Missing table or excessive nesting at {path}.");

            var draft = LootTableAuthoringService.FromRecord(table);
            var errors = new List<ApiError>();
            LootTableDefinitionValidator.ValidateShape(draft, errors);
            foreach (var error in errors)
            {
                // Outcome order does not change a group's distribution. Retain
                // the authoring diagnostic. Tied pre-roll groups are ambiguous.
                if (error.Code != "duplicate_loot_outcome_order")
                    throw new InvalidDataException($"{path}: {error.Message}");

                diagnostics.Add(error with { Severity = ValidationSeverity.Warning, Message = $"{path}: {error.Message}" });
            }

            // Charge all possible child visits, including mutually exclusive ones,
            // as in AuthoredLootTableValidator's bounded expansion check.
            CountWork(invocations, path);
            var always = Branch.Empty;
            var main = Branch.Empty;
            var specials = new List<(NormalizedLootRollGroup Group, Roll Result)>();
            foreach (var group in draft.Groups)
            {
                var rolls = checked(invocations * group.RollCount);
                CountWork(invocations * (1L + group.Outcomes.Count), path);
                CountWork(checked(rolls * (1L + 2L * group.Outcomes.Count)), path);

                var result = EvaluateGroup(group, $"{path}/{group.RollGroupId}", depth, rolls);
                if (group.SectionKind == SectionPreRoll)
                    specials.Add((group, result));
                else if (group.SectionKind == SectionMain)
                    main = main.Then(result.All);
                else
                    always = always.Then(result.All);
            }

            // Work backwards: each remaining sequence has two possible entry
            // states. A stop skips later specials but never clears suppression.
            var keep = main;
            var suppressed = Branch.Empty;
            foreach (var (group, result) in specials.AsEnumerable().Reverse())
            {
                var continueSuccess = group.PreRollSuccessSequenceBehavior == SuccessSequenceContinue;
                var continueFailure = group.PreRollFailureBehavior == FailureContinue;
                var afterSuppression = continueSuccess ? suppressed : Branch.Empty;
                var afterSuccess = continueSuccess ? keep : main;
                if (group.PreRollSuccessMainBehavior == SuccessMainSuppress)
                    afterSuccess = afterSuppression;

                keep = result.Success.Then(afterSuccess).Or(result.Failure.Then(continueFailure ? keep : main));
                suppressed = result.Success.Then(afterSuppression)
                    .Or(result.Failure.Then(continueFailure ? suppressed : Branch.Empty));
            }
            return always.Then(keep);
        }

        Roll EvaluateGroup(NormalizedLootRollGroup group, string path, int depth, long rolls)
        {
            var weighted = group.RollKind == RollWeightedOne;
            var totalWeight = weighted ? group.Outcomes.Sum(outcome => (long)outcome.Weight!.Value) : 0;
            var roll = weighted ? Roll.Impossible : Roll.Miss;
            foreach (var outcome in group.Outcomes)
            {
                var chance = group.RollKind switch
                {
                    RollWeightedOne => new ExactRational(outcome.Weight!.Value, totalWeight),
                    RollIndependent => new ExactRational(outcome.ProbabilityNumerator!.Value, outcome.ProbabilityDenominator!.Value),
                    RollGuaranteedAll => One,
                    _ => throw new InvalidDataException($"Unsupported roll at {path}.")
                };
                var outcomePath = $"{path}/{outcome.OutcomeId}";
                var selected = outcome.OutcomeKind == OutcomeLootTable
                    ? EvaluateTable(outcome.NestedLootTableId!, outcomePath, depth + 1, rolls)
                    : Branch.Leaf(outcome, outcomePath, group.SectionKind, itemLookup);

                // A selected child succeeds even when its own result is empty.
                var branch = Branch.WithChance(chance).Then(selected);
                var choice = outcome.OutcomeKind == OutcomeNoDrop
                    ? new Roll(Branch.Impossible, branch)
                    : new Roll(branch, Branch.Impossible);
                if (weighted)
                    roll = roll.Or(choice);
                else
                    roll = roll.Then(choice.Or(new Roll(Branch.Impossible, Branch.WithChance(One - chance))));
            }

            var repeated = Roll.Miss;
            // Double identical independent batches so large exact fractions
            // do not need to be recomputed once for every individual roll.
            for (var remaining = group.RollCount; remaining > 0; remaining /= 2)
            {
                if (remaining % 2 == 1)
                    repeated = repeated.Then(roll);
                if (remaining > 1)
                    roll = roll.Then(roll);
            }
            return repeated;
        }
    }

    // A group succeeds if any selection succeeds. Failure is distinct from
    // emitting no items, and an explicit no_drop can coexist with another hit.
    private sealed record Roll(Branch Success, Branch Failure)
    {
        public static readonly Roll Impossible = new(Branch.Impossible, Branch.Impossible);
        public static readonly Roll Miss = new(Branch.Impossible, Branch.Empty);
        public Branch All => Success.Or(Failure);

        public Roll Or(Roll other) => new(Success.Or(other.Success), Failure.Or(other.Failure));

        public Roll Then(Roll other) => new(
            Success.Then(other.All).Or(Failure.Then(other.Success)),
            Failure.Then(other.Failure));
    }

    // Each leaf contributes to both a path and a per-item total. Only the path
    // carries a section, so totals never double-count the value of an award.
    private sealed record Target(string? ItemId, string? Path = null, string? Section = null);
    private sealed record Award(ExactRational Hit, ExactRational ExpectedQuantity, int Min, int Max);

    // Probabilities and expected quantities include this branch's mass.
    // Bounds cover positive hits only. Missing targets have zero hit mass.
    private sealed record Branch(ExactRational Mass, ExactRational NoItems, ExactRational NoItemsExceptKey,
        Dictionary<Target, Award> Awards)
    {
        public static readonly Branch Impossible = WithChance(Zero);
        public static readonly Branch Empty = WithChance(One);
        public static Branch WithChance(ExactRational chance) => new(chance, chance, chance, []);

        public static Branch Leaf(NormalizedLootOutcome outcome, string path, string section,
            IReadOnlyDictionary<string, LootItemRecord> items)
        {
            var target = new Target(outcome.ItemId, path, section);
            if (outcome.OutcomeKind == OutcomeNoDrop)
                return new Branch(One, One, One, new() { [target] = new Award(One, Zero, 0, 0) });

            if (outcome.ItemId is null || !items.ContainsKey(outcome.ItemId))
                throw new InvalidDataException($"Missing item at {path}.");

            var min = outcome.MinQuantity!.Value;
            var max = outcome.MaxQuantity!.Value;
            var award = new Award(One, new ExactRational((long)min + max, 2), min, max);
            return new Branch(One, Zero, outcome.ItemId == CellarKey ? One : Zero,
                new() { [target] = award, [new Target(outcome.ItemId)] = award });
        }

        // Mutually exclusive choices cannot add their quantities together.
        public Branch Or(Branch other)
        {
            if (Mass == Zero) return other;
            if (other.Mass == Zero) return this;
            var awards = new Dictionary<Target, Award>(Awards);
            foreach (var (target, right) in other.Awards)
            {
                awards[target] = awards.TryGetValue(target, out var left)
                    ? new Award(left.Hit + right.Hit, left.ExpectedQuantity + right.ExpectedQuantity,
                        Math.Min(left.Min, right.Min), Math.Max(left.Max, right.Max))
                    : right;
            }
            return new Branch(Mass + other.Mass, NoItems + other.NoItems, NoItemsExceptKey + other.NoItemsExceptKey, awards);
        }

        // Independent executions can both contribute. A mandatory award must
        // be in the minimum. If both can miss, take the smaller positive hit.
        public Branch Then(Branch other)
        {
            if (Mass == Zero || other.Mass == Zero) return Impossible;
            if (this == Empty) return other;
            if (other == Empty) return this;
            var awards = new Dictionary<Target, Award>();
            foreach (var target in Awards.Keys.Union(other.Awards.Keys))
            {
                var left = Awards.GetValueOrDefault(target);
                var right = other.Awards.GetValueOrDefault(target);
                var mandatory = checked((left?.Hit == Mass ? left.Min : 0) +
                                        (right?.Hit == other.Mass ? right.Min : 0));
                var min = mandatory > 0 ? mandatory : Math.Min(left?.Min ?? int.MaxValue, right?.Min ?? int.MaxValue);
                var miss = (Mass - (left?.Hit ?? Zero)) * (other.Mass - (right?.Hit ?? Zero));
                awards[target] = new Award(Mass * other.Mass - miss,
                    (left?.ExpectedQuantity ?? Zero) * other.Mass + (right?.ExpectedQuantity ?? Zero) * Mass,
                    min, checked((left?.Max ?? 0) + (right?.Max ?? 0)));
            }
            return new Branch(Mass * other.Mass, NoItems * other.NoItems, NoItemsExceptKey * other.NoItemsExceptKey, awards);
        }
    }

    private static LootExactValue DropChance(ExactRational chance)
    {
        var value = ToContract(chance);
        // With two digits before the point below 100%, decimal can always
        // hold 26 fractional digits. Keep other chances as exact fractions.
        var percent = chance * FromInteger(100);
        var scale = System.Numerics.BigInteger.Pow(10, 26);
        if (scale % percent.Denominator != 0)
            return value;

        return value with { Display = $"{percent.ToDecimal():0.##########################}%" };
    }

    private static LootExpectedValueReport ToReport(Branch result,
        IReadOnlyDictionary<string, LootItemRecord> items, List<ApiError> diagnostics)
    {
        var totals = new List<LootExpectedItemTotal>();
        var paths = new List<LootExpectedPathContribution>();
        var sections = new Dictionary<string, ExactRational>();
        var totalValue = Zero;
        foreach (var (target, award) in result.Awards)
        {
            var item = target.ItemId is null ? null : items[target.ItemId];
            var value = award.ExpectedQuantity * FromInteger(item?.ReferenceValue ?? 0);
            var chance = target.ItemId == CellarKey ? null : DropChance(award.Hit);
            if (target.Path is null)
            {
                totalValue += value;
                totals.Add(new LootExpectedItemTotal(item!.ItemId, item.DisplayName, ToContract(award.ExpectedQuantity),
                    ToContract(value), chance, item.ReferenceValue, item.ReferenceValue == 0, award.Min, award.Max));
                continue;
            }

            if (item is not null)
                sections[target.Section!] = sections.GetValueOrDefault(target.Section!, Zero) + value;
            paths.Add(new LootExpectedPathContribution(target.Path, target.Section!, target.ItemId, item?.DisplayName,
                ToContract(award.ExpectedQuantity), ToContract(value), chance,
                item is null ? null : award.Min, item is null ? null : award.Max));
        }

        if (result.Awards.ContainsKey(new Target(CellarKey)))
            diagnostics.Add(new ApiError("conditional_cellar_key",
                "Cellar gate key eligibility depends on the owner's world, quest, inventory, bank and ground items. " +
                "Its chance is unknown. Quantities and reference values are before this filter.", ValidationSeverity.Warning));

        return new LootExpectedValueReport(true, ToContract(totalValue),
            totals.OrderBy(item => item.ItemId, StringComparer.Ordinal).ToArray(),
            sections.OrderBy(pair => SectionSort(pair.Key))
                .Select(pair => new LootExpectedSectionTotal(pair.Key, ToContract(pair.Value))).ToArray(),
            paths.OrderBy(path => path.Path, StringComparer.Ordinal).ToArray(),
            ToContract(result.NoItems), false, diagnostics,
            result.NoItems == result.NoItemsExceptKey ? null : ToContract(result.NoItemsExceptKey));
    }
}

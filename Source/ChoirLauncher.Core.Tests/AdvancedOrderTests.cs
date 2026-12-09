using ChoirLauncher.Core;
using Xunit;

namespace ChoirLauncher.Core.Tests;

public sealed class AdvancedOrderTests
{
    [Fact]
    public void HardDependencyBeatsOptionalAndDataPreferences()
    {
        var consumer = Mod("consumer", 0, required: [new("framework", ">=1.0.0", false)]);
        var provider = Mod("framework", 1, optional: [new("consumer", "*", true)]);
        var proposal = AdvancedOrderOptimizer.Suggest([consumer, provider],
            [new("consumer", "framework", "Conflicting data ownership preference.", 100)], CancellationToken.None);

        Assert.True(proposal.CanApply);
        Assert.Equal(new[] { "framework", "consumer" }, proposal.ProposedLowToHigh);
        Assert.Contains(proposal.Warnings, x => x.Contains("Conflicting data", StringComparison.Ordinal));
        Assert.Contains(proposal.Warnings, x => x.Contains("optional dependency", StringComparison.Ordinal));
        Assert.Equal(2, proposal.Moves.Count);
    }

    [Fact]
    public void CyclesExplainTheirOriginAndBlockApply()
    {
        var first = Mod("first", 0, required: [new("second", "*", false)]);
        var second = Mod("second", 1, loadAfter: ["first"]);
        var proposal = AdvancedOrderOptimizer.Suggest([first, second], [], CancellationToken.None);

        Assert.False(proposal.CanApply);
        Assert.Equal(proposal.CurrentLowToHigh, proposal.ProposedLowToHigh);
        Assert.Contains(proposal.Warnings, x => x.Contains("required dependency second", StringComparison.Ordinal));
        Assert.Contains(proposal.Warnings, x => x.Contains("declares that it loads after first", StringComparison.Ordinal));
    }

    [Fact]
    public void CompatibilityPatchConstraintsAndSoftRulesUseStableOrdering()
    {
        var patch = Mod("patch", 0, loadAfter: ["base", "extension"]);
        var neutral = Mod("neutral", 1);
        var extension = Mod("extension", 2);
        var baseMod = Mod("base", 3);
        var rules = new ProfileOrderRule[] { new("base", "extension") };

        var first = AdvancedOrderOptimizer.Suggest([patch, neutral, extension, baseMod], [], CancellationToken.None, rules);
        var second = AdvancedOrderOptimizer.Suggest([extension, baseMod, patch, neutral], [], CancellationToken.None, rules);
        Assert.Equal(new[] { "neutral", "base", "extension", "patch" }, first.ProposedLowToHigh);
        Assert.Equal(first.ProposedLowToHigh, second.ProposedLowToHigh);
        Assert.Equal(first.Moves, second.Moves);
    }

    [Fact]
    public void ImpossibleOrAmbiguousRequirementsDoNotOfferAnOrder()
    {
        var consumer = Mod("consumer", 0, required: [new("framework", ">=3.0", false)]);
        var framework = Mod("framework", 1);
        var unsupported = AdvancedOrderOptimizer.Suggest([consumer, framework], [], CancellationToken.None);
        Assert.False(unsupported.CanApply);
        Assert.Contains(unsupported.Warnings, x => x.Contains(">=3.0", StringComparison.Ordinal));

        var ambiguous = AdvancedOrderOptimizer.Suggest([framework, framework with { InstallationId = "duplicate" }], [], CancellationToken.None);
        Assert.False(ambiguous.CanApply);
        Assert.Contains(ambiguous.Warnings, x => x.Contains("duplicate", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ProfileRulesRoundTripUndoAndValidateAgainstHardRequirements()
    {
        var original = ProfileFactory.Empty("profile", "Test profile", "0.71.44");
        var editor = new ProfileEditorSession(original);
        var rule = new ProfileOrderRule("framework", "consumer");
        Assert.True(editor.SetOrderRules([rule]));
        Assert.Equal(rule, Assert.Single(ManagerProfileRepository.Deserialize(ManagerProfileRepository.Serialize(editor.Current)).OrderRules));
        Assert.True(editor.Undo());
        Assert.Empty(editor.Current.OrderRules);
        Assert.True(editor.Redo());
        Assert.Equal(rule, Assert.Single(editor.Current.OrderRules));
        Assert.Equal(rule, Assert.Single(ProfileFactory.Duplicate(editor.Current, "copy", "Copy").OrderRules));

        Assert.Throws<FormatException>(() => editor.SetOrderRules([rule, new("consumer", "framework")]));
        Assert.Throws<FormatException>(() => CompatibilityScanService.ValidateOrderRules(
            [Mod("consumer", 0, required: [new("framework", "*", false)]), Mod("framework", 1)],
            [new("consumer", "framework")]));
    }

    [Fact]
    public void LargeChainsAreDeterministicAndKeepAnAlreadyValidOrder()
    {
        var mods = Enumerable.Range(0, 500).Select(i => Mod($"mod-{i:000}", 499 - i,
            required: i == 0 ? [] : [new($"mod-{i - 1:000}", "*", false)])).ToArray();
        var plan = AdvancedOrderOptimizer.Suggest(mods, [], CancellationToken.None);
        Assert.True(plan.CanApply);
        Assert.Equal(Enumerable.Range(0, 500).Select(i => $"mod-{i:000}"), plan.ProposedLowToHigh);
        Assert.Equal(plan.ProposedLowToHigh, AdvancedOrderOptimizer.Suggest(mods.Reverse().ToArray(), [], CancellationToken.None).ProposedLowToHigh);
        var valid = mods.Select((mod, i) => mod with { Priority = i }).ToArray();
        Assert.False(AdvancedOrderOptimizer.Suggest(valid, [], CancellationToken.None).CanApply);
    }

    [Fact]
    public void SelfReferenceInLoadAfterIsNotACycle()
    {
        var graph = DependencyGraphResolver.Resolve([Mod("solo", 0, loadAfter: ["solo"]), Mod("other", 1)]);

        Assert.Empty(graph.Cycles);
        Assert.Equal(2, graph.DeterministicOrder.Count);
    }

    private static ModInstallation Mod(string id, int priority, IReadOnlyList<DependencySpec>? required = null,
        IReadOnlyList<DependencySpec>? optional = null, IReadOnlyList<string>? loadAfter = null) =>
        new(id, id, id, ModSourceType.Local, id, "", "", new(id, "", "1.0.0", 71, 44, "", "", true, []),
            71, true, priority, new ChoirManifest(1, id, id, "1.0.0", required ?? [], optional ?? [],
                [], [], null, null, "test", true, []) { LoadAfter = loadAfter ?? [] }, null, [], [], [], []);
}

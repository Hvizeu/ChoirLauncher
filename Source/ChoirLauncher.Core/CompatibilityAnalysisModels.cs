using System.Text;
using System.Text.Json.Serialization;

namespace ChoirLauncher.Core;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CompatibilityScanMode { Standard, Deep }

public sealed record CompatibilityScanProgress(double Fraction, string Stage, int? FindingsSoFar = null);

public sealed record ConfigurationValueEvidence(string Owner, string RelativePath, string? Value);
public sealed record ConfigurationEvidence(
    string VirtualPath,
    string KeyPath,
    IReadOnlyList<ConfigurationValueEvidence> Sources,
    string? EffectiveValue,
    string? EffectiveOwner,
    Confidence ResolutionConfidence);

public sealed record CompatibilityAnalysisDetails(
    CompatibilityScanMode Mode,
    string ScannerVersion,
    IReadOnlyList<string> Assumptions,
    IReadOnlyList<string> Limitations,
    IReadOnlyList<ProductionRecipeEvidence> ProductionRecipes,
    AdvancedOrderProposal? ProposedOrder);

public sealed record ProductionRecipeEvidence(
    string VirtualPath,
    string KeyPath,
    string Owner,
    IReadOnlyList<string> Inputs,
    IReadOnlyList<string> Outputs,
    IReadOnlyList<string> OutputsWithExplicitAiRates)
{
    public IReadOnlyList<string> OutputsWithZeroAiRates { get; init; } = [];
}

internal static class DetailedFinding
{
    public static Conflict Create(string category, Severity severity, Confidence confidence, string target,
        IEnumerable<string> owners, string explanation, string action, IEnumerable<string>? evidence = null,
        IReadOnlyList<ConfigurationEvidence>? configurations = null, bool orderResolvable = false)
    {
        var mods = owners.Where(x => x != "vanilla").Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var key = Hashing.Sha256(Encoding.UTF8.GetBytes(string.Join('|', mods.Prepend(target))))[..16];
        return new($"{category}:{key}", category, severity, confidence, mods, target, null, orderResolvable, false,
            explanation, action, evidence?.ToArray() ?? [])
        {
            Configuration = configurations ?? []
        };
    }
}

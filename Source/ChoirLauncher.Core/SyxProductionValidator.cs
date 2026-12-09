using System.Globalization;

namespace ChoirLauncher.Core;

internal sealed record SyxProductionResult(
    IReadOnlyList<ProductionRecipeEvidence> Recipes,
    IReadOnlyList<Conflict> Findings);

internal static class SyxProductionValidator
{
    public static SyxProductionResult Analyze(
        IReadOnlyList<SyxFile> files, IReadOnlyDictionary<string, SyxEffectiveValue> effective,
        bool hasVanilla, bool projectionComplete, CancellationToken token)
    {
        var findings = new List<Conflict>();
        var recipes = new List<ProductionRecipeEvidence>();
        var byPath = files.ToDictionary(x => x.Path, StringComparer.Ordinal);
        var registered = files.Where(x => SyxDataScope.Parent(x.Path) == SyxDataScope.ResourceDirectory &&
                                         !x.Hidden && SyxDataScope.IsEnumerated(x.Path))
            .ToDictionary(x => SyxDataScope.Id(x.Path), x => x, StringComparer.Ordinal);
        var vanilla = files.Where(x => SyxDataScope.Parent(x.Path) == SyxDataScope.ResourceDirectory &&
                                      x.Layers.Any(l => l.Mod is null))
            .Select(x => SyxDataScope.Id(x.Path)).ToHashSet(StringComparer.Ordinal);
        var absent = files.Where(x => x.Hidden && SyxDataScope.Parent(x.Path) == SyxDataScope.ResourceDirectory)
            .Select(x => SyxDataScope.Id(x.Path)).ToHashSet(StringComparer.Ordinal);
        var staticSeeds = new HashSet<string>(StringComparer.Ordinal);
        var minables = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var (path, value) in effective)
        {
            token.ThrowIfCancellationRequested();
            if (path.StartsWith(SyxDataScope.ResourceDirectory + "/minable/", StringComparison.Ordinal) &&
                value.Fields?.GetValueOrDefault("RESOURCE")?.Value is SyxValue.Atom resource)
                minables[SyxDataScope.Id(path)] = resource.Value;
            if (path.StartsWith(SyxDataScope.ResourceDirectory + "/growable/", StringComparison.Ordinal) &&
                value.Fields?.GetValueOrDefault("RESOURCE")?.Value is SyxValue.Atom growable)
                staticSeeds.Add(growable.Value);
        }
        foreach (var resource in minables.Values) staticSeeds.Add(resource);

        foreach (var file in files.Where(x => SyxDataScope.Parent(x.Path) == SyxDataScope.RoomDirectory))
        {
            token.ThrowIfCancellationRequested();
            var available = effective.TryGetValue(file.Path, out var document)
                ? Recipes(file.Path, (SyxValue.Object)document.ToValue(), document).ToArray()
                : [];
            recipes.AddRange(available);
            if (document?.Fields?.GetValueOrDefault("MINABLE")?.Value is SyxValue.Atom mine &&
                minables.TryGetValue(mine.Value, out var output))
                staticSeeds.Add(output);

            if (!file.Layered || (!file.Hidden && document is null)) continue;
            var availableSignatures = available.Select(Signature).ToHashSet(StringComparer.Ordinal);
            var lost = file.Layers.Where(x => x.Document is not null)
                .SelectMany(x => Recipes(file.Path, x.Document!, SyxEffectiveValue.From(x.Document!, x.Owner)))
                .Where(x => !availableSignatures.Contains(Signature(x))).DistinctBy(x => (x.Owner, Signature(x))).Take(40).ToArray();
            if (lost.Length == 0) continue;
            findings.Add(DetailedFinding.Create("lost-production-recipe", Severity.High, Confidence.Likely, file.Path,
                file.Layers.Select(x => x.Owner).Concat(file.HiddenBy),
                "The projected room definition is missing production recipes provided by another layer.",
                "Review the listed inputs and outputs. Preview an alternative priority or combine the recipes in a compatibility patch.",
                lost.Select(x => $"{x.Owner} {x.KeyPath} | {string.Join(", ", x.Inputs)} -> {string.Join(", ", x.Outputs)}"),
                orderResolvable: !file.Hidden && file.Layers.Count(x => x.Mod is not null) > 1));
        }

        foreach (var recipe in recipes)
        {
            token.ThrowIfCancellationRequested();
            if (!hasVanilla) continue;
            var file = byPath[recipe.VirtualPath];
            if (recipe.Owner == "vanilla" && absent.Count == 0) continue;
            foreach (var resource in recipe.Inputs.Concat(recipe.Outputs).Distinct(StringComparer.Ordinal))
            {
                if (registered.ContainsKey(resource) || !IsLiteralId(resource) ||
                    resource is "STONE" or "WOOD" or "LIVESTOCK" && registered.ContainsKey("_" + resource))
                    continue;
                var confidence = absent.Contains(resource) ? Confidence.Likely : Confidence.Possible;
                findings.Add(DetailedFinding.Create("missing-recipe-resource", Severity.High, confidence,
                    recipe.VirtualPath + recipe.KeyPath + " " + resource,
                    file.Layers.Select(x => x.Owner).Concat(absent.Contains(resource)
                        ? files.Where(x => x.Hidden && SyxDataScope.Id(x.Path) == resource).SelectMany(x => x.HiddenBy) : []),
                    $"The projected recipe references {resource}, which is absent from the enumerated resource registry.",
                    "Check the resource spelling and dependency, or restore the hidden resource definition.",
                    [recipe.KeyPath, $"Resource registry: {SyxDataScope.ResourceDirectory}/{resource}.txt"]));
            }
        }

        if (hasVanilla && projectionComplete)
        {
            var producersByResource = recipes.SelectMany(x => x.Outputs.Select(id => (id, Recipe: x)))
                .ToLookup(x => x.id, x => x.Recipe, StringComparer.Ordinal);
            var producers = producersByResource.Select(x => x.Key).ToHashSet(StringComparer.Ordinal);
            foreach (var (id, file) in registered.Where(x => !vanilla.Contains(x.Key) && x.Value.Layered))
            {
                token.ThrowIfCancellationRequested();
                if (staticSeeds.Contains(id)) continue;
                if (producers.Contains(id))
                {
                    if (producersByResource[id].All(x => x.OutputsWithZeroAiRates.Contains(id, StringComparer.Ordinal)))
                        findings.Add(DetailedFinding.Create("resource-ai-rate-zero", Severity.High, Confidence.Possible, file.Path,
                            file.Layers.Select(x => x.Owner),
                            $"Every observed room recipe producing {id} declares an AI_RATE of zero.",
                            "Check alternate NPC production sources or give an intended recipe a positive AI rate.",
                            producersByResource[id].Select(x => $"{x.VirtualPath} {x.KeyPath}")));
                    continue;
                }
                findings.Add(DetailedFinding.Create("resource-producer-unobserved", Severity.High, Confidence.Possible, file.Path,
                    file.Layers.Select(x => x.Owner),
                    $"No producer for {id} appears in the supported static data. A tradable with no eligible NPC recipe can prevent NPC stockpile initialization.",
                    "Check special producers and runtime registrations. Verify NPC recipe eligibility in a test world."));
            }

            var reachable = new HashSet<string>(staticSeeds, StringComparer.Ordinal);
            reachable.UnionWith(vanilla);
            var changed = true;
            while (changed)
            {
                token.ThrowIfCancellationRequested();
                changed = false;
                foreach (var recipe in recipes.Where(x => x.Inputs.All(reachable.Contains)))
                    foreach (var output in recipe.Outputs)
                        changed |= reachable.Add(output);
            }

            foreach (var (id, file) in registered.Where(x => !vanilla.Contains(x.Key) && producers.Contains(x.Key) && !reachable.Contains(x.Key)))
                findings.Add(DetailedFinding.Create("production-chain-without-source", Severity.Medium, Confidence.Possible, file.Path,
                    file.Layers.Select(x => x.Owner),
                    $"No supported chain reaches {id} from a vanilla or statically observed starting resource.",
                    "Check for circular requirements, missing inputs, or a special or script-registered source.",
                    recipes.Where(x => x.Outputs.Contains(id, StringComparer.Ordinal))
                        .Select(x => $"{x.VirtualPath} {x.KeyPath} | Inputs: {string.Join(", ", x.Inputs)}")));
        }

        AddTechReferences(files, effective, findings, token);
        return new(recipes, findings);
    }

    internal static IEnumerable<ProductionRecipeEvidence> Recipes(string path, SyxValue.Object document, SyxEffectiveValue effective)
    {
        if (document.Get("INDUSTRIES") is SyxValue.Array array)
        {
            for (var index = 0; index < array.Items.Count; index++)
                if (array.Items[index] is SyxValue.Object entry && entry.Get("INDUSTRY") is SyxValue.Object industry &&
                    Read(path, $"/INDUSTRIES/{index}/INDUSTRY", effective.Fields?.GetValueOrDefault("INDUSTRIES")?.Owner, industry) is { } recipe)
                    yield return recipe;
        }
        if (document.Get("INDUSTRY") is SyxValue.Object single &&
            Read(path, "/INDUSTRY", effective.Fields?.GetValueOrDefault("INDUSTRY")?.Owner, single) is { } additional)
            yield return additional;
    }

    internal static string Signature(ProductionRecipeEvidence recipe) =>
        string.Join(",", recipe.Inputs.Order(StringComparer.Ordinal)) + ">" +
        string.Join(",", recipe.Outputs.Order(StringComparer.Ordinal));

    private static ProductionRecipeEvidence? Read(string path, string key, string? owner, SyxValue.Object industry)
    {
        if (industry.Get("OUT") is not SyxValue.Object output || output.Fields.Count == 0) return null;
        var inputs = industry.Get("IN") is SyxValue.Object input ? input.Fields.Keys.ToArray() : [];
        var rates = output.Fields.Select(x => (x.Key, Rate: AiRate(x.Value))).Where(x => x.Rate.HasValue).ToArray();
        return new(path, key, owner ?? "multiple layers", inputs, output.Fields.Keys.ToArray(),
            rates.Where(x => x.Rate > 0).Select(x => x.Key).ToArray())
        {
            OutputsWithZeroAiRates = rates.Where(x => x.Rate == 0).Select(x => x.Key).ToArray()
        };

        static double? AiRate(SyxValue value) => value is SyxValue.Object obj &&
            obj.Get("AI_RATE") is SyxValue.Atom rate &&
            double.TryParse(rate.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var amount) ? amount : null;
    }

    private static bool IsLiteralId(string id) =>
        id.Length > 0 && id.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c == '_');

    private static void AddTechReferences(IReadOnlyList<SyxFile> files, IReadOnlyDictionary<string, SyxEffectiveValue> effective,
        List<Conflict> findings, CancellationToken token)
    {
        foreach (var file in files.Where(x => SyxDataScope.Parent(x.Path) == SyxDataScope.TechDirectory &&
                     x.Layers.Any(y => y.Mod is not null) && effective.ContainsKey(x.Path)))
        {
            token.ThrowIfCancellationRequested();
            var document = (SyxValue.Object)effective[file.Path].ToValue();
            if (document.Get("TREE") is not SyxValue.Object grid || document.Get("TECHS") is not SyxValue.Object definitions) continue;
            foreach (var (row, value) in grid.Fields)
            {
                if (value is not SyxValue.Array entries) continue;
                foreach (var id in entries.Items.OfType<SyxValue.Atom>().Select(x => x.Value).Distinct(StringComparer.Ordinal))
                {
                    if (!IsLiteralId(id) || id.All(x => x == '_') || definitions.Fields.ContainsKey(id)) continue;
                    findings.Add(DetailedFinding.Create("missing-technology-reference", Severity.High, Confidence.Likely,
                        file.Path + " /TREE/" + row + " " + id, file.Layers.Select(x => x.Owner),
                        $"The projected technology grid references {id}, which is absent from this tree's TECHS definitions.",
                        "Restore the missing technology or update the grid and its definitions together.",
                        [$"/TREE/{row}", $"/TECHS/{id}"]));
                }
            }
        }
    }
}

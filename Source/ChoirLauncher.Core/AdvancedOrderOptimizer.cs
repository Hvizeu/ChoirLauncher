namespace ChoirLauncher.Core;

public sealed record AdvancedOrderMove(string InstallationId, string ModName, int CurrentPriority, int ProposedPriority, string Reason);

public sealed record AdvancedOrderProposal(
    IReadOnlyList<string> CurrentLowToHigh,
    IReadOnlyList<string> ProposedLowToHigh,
    IReadOnlyList<AdvancedOrderMove> Moves,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> Improvements,
    IReadOnlyList<string> Regressions,
    IReadOnlyList<string> Unresolved,
    Confidence Confidence,
    bool CanApply);

internal sealed record DataOrderPreference(string Before, string After, string Evidence, int Weight);

internal static class AdvancedOrderOptimizer
{
    private sealed record Constraint(string Before, string After, string Reason, int Weight);

    public static AdvancedOrderProposal Suggest(IReadOnlyList<ModInstallation> mods,
        IReadOnlyList<DataOrderPreference> dataPreferences, CancellationToken token,
        IReadOnlyList<ProfileOrderRule>? profileRules = null, bool validateProfileRules = false)
    {
        var enabled = mods.Where(x => x.Enabled).OrderBy(x => x.Priority ?? int.MaxValue)
            .ThenBy(x => x.InstallationId, StringComparer.Ordinal).ToArray();
        var current = enabled.Select(x => x.InstallationId).ToArray();
        var warnings = new List<string>();
        var byId = enabled.ToLookup(x => x.LogicalModId, StringComparer.Ordinal);
        var unique = current.Distinct(StringComparer.Ordinal).Count() == current.Length;
        if (!unique || byId.Any(x => x.Count() != 1))
        {
            warnings.Add("There are duplicate enabled identities. Resolve which copy belongs in the profile before optimizing.");
            return Unchanged();
        }

        var edges = current.ToDictionary(x => x, _ => new HashSet<string>(StringComparer.Ordinal), StringComparer.Ordinal);
        var rank = current.Select((id, index) => (id, index)).ToDictionary(x => x.id, x => x.index, StringComparer.Ordinal);
        var reasons = current.ToDictionary(x => x, _ => new List<string>(), StringComparer.Ordinal);
        var hard = new List<Constraint>();
        var soft = new List<Constraint>();
        var capabilities = enabled.SelectMany(m => (m.Manifest?.Capabilities ?? []).Select(c => (c, m)))
            .ToLookup(x => x.c, x => x.m, StringComparer.Ordinal);

        foreach (var mod in enabled)
        {
            token.ThrowIfCancellationRequested();
            var manifest = mod.Manifest;
            if (manifest is null) continue;
            if (!manifest.IsValid) warnings.Add($"{mod.LogicalModId} has an invalid dependency manifest.");
            foreach (var dep in manifest.Required.Concat(manifest.Optional))
            {
                var target = byId[dep.ModId].SingleOrDefault();
                if (target is null || !VersionConstraint.Satisfies(target.Manifest?.Version ?? target.Metadata.Version, dep.Constraint))
                {
                    if (!dep.Optional) warnings.Add($"{mod.LogicalModId} requires {dep.ModId} {dep.Constraint}.");
                    continue;
                }
                var kind = dep.Optional ? "optional dependency" : "required dependency";
                Add(target, mod, $"{mod.LogicalModId} loads after {kind} {dep.ModId}.", !dep.Optional);
            }
            foreach (var capability in manifest.RequiredCapabilities.Concat(manifest.OptionalCapabilities).Distinct(StringComparer.Ordinal))
            {
                var required = manifest.RequiredCapabilities.Contains(capability, StringComparer.Ordinal);
                var providers = capabilities[capability].DistinctBy(x => x.InstallationId).ToArray();
                if (providers.Any(x => x.InstallationId == mod.InstallationId)) continue;
                if (providers.Length == 1)
                    Add(providers[0], mod, $"{mod.LogicalModId} loads after the provider of {capability}.", required);
                else if (required)
                    warnings.Add(providers.Length == 0
                        ? $"{mod.LogicalModId} requires capability {capability}."
                        : $"{mod.LogicalModId} requires capability {capability}. Multiple providers make the order ambiguous.");
            }
            foreach (var id in manifest.LoadAfter)
                if (byId[id].SingleOrDefault() is { } before)
                    Add(before, mod, $"{mod.LogicalModId} declares that it loads after {id}.", true);
            foreach (var id in manifest.LoadBefore)
                if (byId[id].SingleOrDefault() is { } after)
                    Add(mod, after, $"{mod.LogicalModId} declares that it loads before {id}.", true);
        }

        var hardRequirementsMissing = warnings.Count > 0;
        foreach (var rule in profileRules ?? [])
        {
            var before = byId[rule.Before].SingleOrDefault();
            var after = byId[rule.After].SingleOrDefault();
            if (before is null || after is null)
            {
                warnings.Add($"Inactive profile rule: {rule.Before} before {rule.After}. Both mods must be enabled.");
                continue;
            }
            var constraint = new Constraint(before.InstallationId, after.InstallationId,
                $"Profile rule places {rule.Before} before {rule.After}.", 30);
            (validateProfileRules ? hard : soft).Add(constraint);
        }

        foreach (var constraint in hard) edges[constraint.Before].Add(constraint.After);
        var hardOrder = Sort();
        if (hardOrder.Count != current.Length)
        {
            foreach (var constraint in hard.Where(x => HasPath(x.After, x.Before)).Distinct().Take(40))
                warnings.Add("Hard constraint cycle: " + constraint.Reason);
            return Unchanged();
        }
        // A missing or ambiguous hard dependency must be addressed before applying a proposal.
        if (hardRequirementsMissing) return Unchanged();

        soft.AddRange(dataPreferences.Where(x => edges.ContainsKey(x.Before) && edges.ContainsKey(x.After))
            .Select(x => new Constraint(x.Before, x.After, x.Evidence, x.Weight)));
        // Sum independent evidence for the same preference, then retain the current order on a tie.
        foreach (var group in soft.GroupBy(x => (x.Before, x.After))
                     .OrderByDescending(x => x.Max(c => c.Weight)).ThenByDescending(x => x.Count())
                     .ThenBy(x => rank[x.Key.Before] > rank[x.Key.After])
                     .ThenBy(x => rank[x.Key.Before]).ThenBy(x => rank[x.Key.After]))
        {
            token.ThrowIfCancellationRequested();
            if (HasPath(group.Key.After, group.Key.Before))
            {
                warnings.AddRange(group.OrderByDescending(x => x.Weight).Select(x => "Skipped preference: " + x.Reason)
                    .Distinct(StringComparer.Ordinal).Take(5));
                continue;
            }
            edges[group.Key.Before].Add(group.Key.After);
            foreach (var constraint in group) AddReason(constraint);
        }
        foreach (var constraint in hard) AddReason(constraint);

        var proposed = Sort();
        var lookup = enabled.ToDictionary(x => x.InstallationId, StringComparer.Ordinal);
        var moves = proposed.Select((id, index) => (id, index))
            .Where(x => rank[x.id] != x.index)
            .Select(x => new AdvancedOrderMove(x.id, lookup[x.id].Metadata.Name, rank[x.id] + 1, x.index + 1,
                reasons[x.id].Count == 0 ? "Shifted to accommodate another mod's ordering constraints."
                    : string.Join(" ", reasons[x.id].Distinct(StringComparer.Ordinal).Take(3))))
            .ToArray();
        return new(current, proposed, moves, warnings.Take(50).ToArray(), [], [], [], Confidence.Likely, moves.Length > 0);

        void Add(ModInstallation before, ModInstallation after, string reason, bool required)
        {
            var constraint = new Constraint(before.InstallationId, after.InstallationId, reason, required ? 0 : 10);
            (required ? hard : soft).Add(constraint);
        }

        void AddReason(Constraint constraint)
        {
            reasons[constraint.Before].Add(constraint.Reason);
            if (constraint.Before != constraint.After) reasons[constraint.After].Add(constraint.Reason);
        }

        AdvancedOrderProposal Unchanged() =>
            new(current, current, [], warnings.Distinct(StringComparer.Ordinal).Take(50).ToArray(), [], [], [], Confidence.Unknown, false);

        bool HasPath(string from, string to)
        {
            var pending = new Stack<string>();
            var visited = new HashSet<string>(StringComparer.Ordinal);
            pending.Push(from);
            while (pending.TryPop(out var next))
            {
                if (next == to) return true;
                if (!visited.Add(next)) continue;
                foreach (var child in edges[next]) pending.Push(child);
            }
            return false;
        }

        List<string> Sort()
        {
            var indegree = new int[current.Length];
            foreach (var children in edges.Values)
                foreach (var child in children)
                    indegree[rank[child]]++;

            var ready = new SortedSet<int>(Enumerable.Range(0, indegree.Length).Where(i => indegree[i] == 0));
            var order = new List<string>(current.Length);
            while (ready.Count > 0)
            {
                token.ThrowIfCancellationRequested();
                var index = ready.Min;
                ready.Remove(index);
                var next = current[index];
                order.Add(next);
                foreach (var child in edges[next])
                    if (--indegree[rank[child]] == 0) ready.Add(rank[child]);
            }
            return order;
        }
    }
}

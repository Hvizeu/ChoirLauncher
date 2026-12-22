using System.IO.Compression;
using System.Text;

namespace ChoirLauncher.Core;

public sealed class CompatibilityScanService
{
    public const string ScannerVersion = "2";
    private const int MaxConfigBytes = 256 * 1024;
    private const int MaxScanBytes = 32 * 1024 * 1024;
    private const int MaxConfigFiles = 12_000;
    private const int MaxCacheBytes = 6 * 1024 * 1024;
    private readonly Dictionary<string, (ParsedConfig Parsed, int Size)> cache = new(StringComparer.Ordinal);
    private readonly Queue<string> cacheOrder = new();
    private readonly object cacheLock = new();
    private int cacheBytes;
    private readonly Func<string?, CancellationToken, string?> fingerprintGame;

    public CompatibilityScanService() : this(ReadGameFingerprint) { }

    internal CompatibilityScanService(Func<string?, CancellationToken, string?> fingerprintGame) => this.fingerprintGame = fingerprintGame;

    private static string? ReadGameFingerprint(string? path, CancellationToken token) =>
        !string.IsNullOrWhiteSpace(path) && File.Exists(path) ? Hashing.Sha256File(path, token) : null;

    private sealed record ParsedConfig(SyxValue.Object? Document, string? Error);

    public ScanReport Scan(ScanReport inventory, string? gameJarPath, CompatibilityScanMode mode,
        bool forceRescan = false, IProgress<CompatibilityScanProgress>? progress = null,
        CancellationToken token = default, IReadOnlyList<ProfileOrderRule>? profileRules = null)
    {
        token.ThrowIfCancellationRequested();
        progress?.Report(new(0.02, "Checking metadata, dependencies, and file inventory"));
        var majorParts = inventory.TargetGameVersion.Split('.');
        var major = majorParts.Length > 1 && int.TryParse(majorParts[1], out var detected) ? detected : BuildInfo.TargetGameMajor;
        var mods = forceRescan ? ModScanner.ReinspectEnabled(inventory.Mods, major, inventory.TargetGameVersion, token) : inventory.Mods;
        var enabled = mods.Where(x => x.Enabled).ToArray();
        var graph = DependencyGraphResolver.Resolve(enabled);
        var vanilla = forceRescan ? VanillaContentIndex.Build(gameJarPath) : inventory.VanillaContent;
        var standard = ConflictAnalyzer.Analyze(mods, inventory.EnabledOrder, major, vanilla);
        token.ThrowIfCancellationRequested();
        progress?.Report(new(0.12, "Standard checks complete", standard.Count));
        var report = inventory with
        {
            Mods = mods, DependencyGraph = graph, Conflicts = standard,
            SuggestedOrder = OrderSuggester.Suggest(mods, inventory.EnabledOrder, standard).FolderOrder,
            Analysis = new(mode, ScannerVersion,
                ["Priority increases from the first to the last enabled profile entry."],
                ["Standard findings use metadata and file inventory. Deep Scan evaluates supported data values."], [], null),
            ScannedAtUtc = DateTimeOffset.UtcNow,
            VanillaContent = vanilla, VanillaComparison = vanilla.Summary
        };

        if (mode == CompatibilityScanMode.Deep)
            report = ScanDeep(report, gameJarPath, enabled, major, forceRescan, progress, token, profileRules);
        token.ThrowIfCancellationRequested();
        progress?.Report(new(1, "Scan complete"));
        return report with { ScannedAtUtc = DateTimeOffset.UtcNow };
    }

    public static void ValidateOrderRules(IReadOnlyList<ModInstallation> mods, IReadOnlyList<ProfileOrderRule> rules)
    {
        ManagerProfileValidator.ValidateOrderRules(rules);
        if (rules.Count == 0) return;
        var preview = AdvancedOrderOptimizer.Suggest(mods, [], CancellationToken.None, rules, true);
        var contradiction = preview.Warnings.Where(x => x.StartsWith("Hard constraint cycle:", StringComparison.Ordinal)).ToArray();
        if (contradiction.Length > 0)
            throw new FormatException("These ordering rules conflict with declared requirements. " + string.Join(" ", contradiction));
    }

    private ScanReport ScanDeep(ScanReport report, string? gameJarPath, ModInstallation[] enabled,
        int major, bool forceRescan, IProgress<CompatibilityScanProgress>? progress, CancellationToken token,
        IReadOnlyList<ProfileOrderRule>? profileRules)
    {
        var assumptions = new List<string>
        {
            "Matching configuration copies are compared by case-sensitive key path.",
            "Verified 0.71.44 and 0.71.96 readers combine top-level entries from low to high priority. _JSON_ADD enables recursion and _ARRAY_ADD allows array append.",
            "_IgnoreVanilla.txt can hide vanilla names from folder enumeration. Exact lookups may still layer existing vanilla data.",
            "Production paths describe static recipes. NPC eligibility also depends on runtime recipe selection and regional production."
        };
        var limitations = new List<string>
        {
            "Effective data is modelled for supported room, resource, race, and technology files. Other TXT consumers may use different readers.",
            "Java archive findings describe class or declaration evidence. Runtime hooks, reflection, transformation order, and dynamic registrations need game testing.",
            "Configuration evidence values are shortened for sharing. Compare source files for complete values."
        };

        var changingLoaders = enabled.Where(MayChangeDataLoading).ToArray();
        if (changingLoaders.Length > 0)
            limitations.Add("Possible runtime data hooks are present: " +
                string.Join(", ", changingLoaders.Select(m => m.LogicalModId).Distinct(StringComparer.Ordinal).Take(20)) +
                ". Effective values represent the unmodified game reader. Runtime behavior is uncertain and the optimizer skips data preferences.");

        var gameHash = report.GameJarSha256;
        try
        {
            gameHash = fingerprintGame(gameJarPath, token);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            gameHash = null;
        }
        if (gameHash != report.GameJarSha256)
            limitations.Add("The game JAR changed since inventory discovery. Refresh installations to update the standard Java index and detected version.");
        var knownBuild = KnownGameBuildCatalog.HasVerifiedDataReaders(gameHash);
        var canProject = knownBuild;
        if (!knownBuild) limitations.Add("The current JAR does not match a verified build (0.71.44 or 0.71.96). Semantic comparisons are available with unknown runtime ownership.");

        progress?.Report(new(0.14, "Reading selected mod configurations"));
        var findings = new List<Conflict>();
        var modLayers = new Dictionary<string, List<SyxLayer>>(StringComparer.Ordinal);
        var controls = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var bytesRead = 0L;
        var filesRead = 0;
        var coverageIncomplete = false;

        if (enabled.Any(x => x.SelectedMajorVersion != major || !Directory.Exists(x.RootPath)))
        {
            canProject = false;
            limitations.Add("At least one enabled mod uses a missing or fallback version directory. Its in-game selection needs verification.");
        }

        for (var i = 0; i < enabled.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var mod = enabled[i];
            foreach (var file in ModScanner.EnumerateActiveConfigurations(mod, token))
            {
                token.ThrowIfCancellationRequested();
                if (++filesRead > MaxConfigFiles) { coverageIncomplete = true; break; }
                var path = ConflictAnalyzer.CanonicalRuntimePath(file.RelativePath);
                if (SyxDataScope.IsControl(path))
                {
                    if (!controls.TryGetValue(SyxDataScope.Parent(path), out var owners))
                        controls.Add(SyxDataScope.Parent(path), owners = new(StringComparer.Ordinal));
                    owners.Add(mod.InstallationId);
                    continue;
                }
                // Configuration evidence is useful even where the exact runtime reader is unknown.
                var layer = ReadLayer(mod, file.RelativePath, file.Size, () =>
                    File.GetAttributes(file.PhysicalPath).HasFlag(FileAttributes.ReparsePoint)
                        ? throw new IOException() : File.OpenRead(file.PhysicalPath));
                if (!modLayers.TryGetValue(path, out var layers))
                    modLayers.Add(path, layers = []);
                layers.Add(layer);
            }
            if (filesRead > MaxConfigFiles) break;
            if (i % 10 == 0) progress?.Report(new(0.14 + 0.24 * (i + 1) / enabled.Length, "Reading selected mod configurations"));
        }

        var vanillaLayers = new Dictionary<string, SyxLayer>(StringComparer.Ordinal);
        var archiveOk = false;
        progress?.Report(new(0.39, "Reading vanilla data"));
        var dataZip = string.IsNullOrWhiteSpace(gameJarPath) ? null : Path.Combine(Path.GetDirectoryName(Path.GetFullPath(gameJarPath))!, "base", "data.zip");
        if (dataZip is not null && File.Exists(dataZip))
        {
            try
            {
                using var archive = ZipFile.OpenRead(dataZip);
                if (archive.Entries.Count > 500_000) throw new InvalidDataException();
                foreach (var entry in archive.Entries)
                {
                    token.ThrowIfCancellationRequested();
                    var path = VanillaContentIndex.NormalizeRuntimePath(entry.FullName);
                    if (!SyxDataScope.IsConfig(path) || SyxDataScope.IsControl(path) ||
                        (!modLayers.ContainsKey(path) && !(canProject && SyxDataScope.IsModelled(path)))) continue;
                    if (++filesRead > MaxConfigFiles) { coverageIncomplete = true; break; }
                    if (!vanillaLayers.TryAdd(path, ReadLayer(null, path, entry.Length, entry.Open)))
                        coverageIncomplete = true;
                }
                archiveOk = vanillaLayers.Keys.Any(x => SyxDataScope.Parent(x) == SyxDataScope.ResourceDirectory);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                limitations.Add("The vanilla data archive could not be read completely.");
                coverageIncomplete = true;
            }
        }
        if (!archiveOk) limitations.Add("A complete vanilla resource baseline was unavailable. Missing-resource and producer checks are limited.");
        if (coverageIncomplete)
            limitations.Add("Some configuration inputs exceeded a scan limit or could not be read. Registry-wide conclusions are limited.");

        var ambiguousPaths = modLayers.Keys.Concat(vanillaLayers.Keys).Distinct(StringComparer.Ordinal)
            .GroupBy(x => x, StringComparer.OrdinalIgnoreCase).Where(x => x.Count() > 1)
            .SelectMany(x => x).ToHashSet(StringComparer.Ordinal);
        var paths = modLayers.Keys.Concat(vanillaLayers.Keys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        var files = new List<SyxFile>();
        var effective = new Dictionary<string, SyxEffectiveValue>(StringComparer.Ordinal);
        var suggestedPreferences = new List<DataOrderPreference>();
        progress?.Report(new(0.59, "Comparing values and projecting effective data"));
        foreach (var path in paths)
        {
            token.ThrowIfCancellationRequested();
            var mods = modLayers.GetValueOrDefault(path) ?? [];
            var baseline = vanillaLayers.GetValueOrDefault(path);
            var hidden = baseline is not null && mods.Count == 0 && !SyxDataScope.Id(path).StartsWith('_')
                ? controls.GetValueOrDefault(SyxDataScope.Parent(path))
                : null;
            var layers = baseline is null ? mods.ToArray() : mods.Prepend(baseline).ToArray();
            var layered = canProject && (archiveOk || baseline is not null) &&
                SyxDataScope.IsModelled(path) && !ambiguousPaths.Contains(path) && !coverageIncomplete;
            var file = new SyxFile(path, layers, layered, hidden is not null && layered, hidden?.Order(StringComparer.Ordinal).ToArray() ?? []);
            files.Add(file);

            SyxEffectiveValue? result = null;
            try
            {
                result = file.Resolve();
                if (result is not null) effective.Add(path, result);
            }
            catch (SyxMergeException ex)
            {
                findings.Add(DetailedFinding.Create("configuration-merge-type-mismatch", Severity.High, Confidence.Likely, path,
                    layers.Select(x => x.Owner), $"The verified layered reader encounters incompatible value types at {ex.KeyPath}.",
                    "Use compatible value types or adjust the directive in a compatibility patch.", [ex.KeyPath]));
            }
            AnalyzeConfiguration(file, result, findings);
            if (changingLoaders.Length == 0 && result is not null && mods.Count == 2 && SyxDataScope.Parent(path) == SyxDataScope.RoomDirectory)
                AssessRecipePreference(file, mods.ToArray(), result, suggestedPreferences);
        }

        var incompleteBaseline = files.Where(f => f.Layered && !f.Hidden && f.Layers.Any(l => l.Mod is null) &&
            !effective.ContainsKey(f.Path)).ToArray();
        if (incompleteBaseline.Length > 0)
            limitations.Add($"{incompleteBaseline.Length} vanilla-backed definitions could not be projected. Examples: " +
                string.Join(", ", incompleteBaseline.Take(5).Select(x => x.Path)) + ".");

        progress?.Report(new(0.77, "Validating production and technology references"));
        var production = SyxProductionValidator.Analyze(files, effective, canProject && archiveOk && !coverageIncomplete,
            canProject && archiveOk && files.Where(f => f.Layered && !f.Hidden).All(f => effective.ContainsKey(f.Path)), token);
        findings.AddRange(production.Findings);

        progress?.Report(new(0.84, "Inspecting Java class signatures and runtime hooks", findings.Count));
        findings.AddRange(JavaCompatibility.Analyze(enabled, gameJarPath, limitations, token));

        progress?.Report(new(0.92, "Evaluating advanced load order", findings.Count));
        var proposal = AdvancedOrderOptimizer.Suggest(enabled, suggestedPreferences, token, profileRules);
        proposal = EvaluateProposal(proposal, files, effective, production,
            canProject && archiveOk && !coverageIncomplete && changingLoaders.Length == 0, token);
        if (changingLoaders.Length > 0)
            findings = findings.Select(x => x with
            {
                Confidence = x.Confidence == Confidence.Likely ? Confidence.Possible : x.Confidence,
                OrderResolvable = false,
                Configuration = x.Configuration.Select(e => e with
                {
                    ResolutionConfidence = e.ResolutionConfidence == Confidence.Likely ? Confidence.Possible : e.ResolutionConfidence
                }).ToArray()
            }).ToList();
        var analysedPaths = modLayers.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var all = report.Conflicts.Where(x => x.Category is not ("identical-data-path" or "data-path-collision") ||
                                       !analysedPaths.Contains(x.Target))
            .Concat(findings).OrderBy(x => x.Severity).ThenBy(x => x.ConflictId, StringComparer.Ordinal).ToArray();
        proposal = proposal with
        {
            Unresolved = all.Where(x => x.Severity is Severity.Blocking or Severity.High)
                .Select(x => $"{x.Category}: {x.Target}").Except(proposal.Improvements, StringComparer.Ordinal).Take(100).ToArray()
        };

        return report with
        {
            Conflicts = all.DistinctBy(x => x.ConflictId).ToArray(),
            GameJarSha256 = gameHash,
            Analysis = new(CompatibilityScanMode.Deep, ScannerVersion, assumptions, limitations, production.Recipes, proposal)
        };

        SyxLayer ReadLayer(ModInstallation? mod, string relative, long length, Func<Stream> open)
        {
            if (length > MaxConfigBytes || bytesRead + length > MaxScanBytes)
            {
                coverageIncomplete = true;
                return new(mod, relative, "", null, "Configuration exceeds the read limit.");
            }
            try
            {
                using var input = open();
                // Bound the actual stream as well as the advertised length.
                var buffer = new byte[(int)length];
                input.ReadExactly(buffer);
                if (input.ReadByte() != -1) throw new InvalidDataException();
                bytesRead += buffer.Length;
                var hash = Hashing.Sha256(buffer);
                var parsed = Parse(hash, buffer, forceRescan);
                return new(mod, relative, hash, parsed.Document, parsed.Error);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                coverageIncomplete = true;
                return new(mod, relative, "", null, "Configuration changed during reading or could not be opened.");
            }
        }
    }

    private ParsedConfig Parse(string hash, byte[] bytes, bool force)
    {
        if (!force)
        {
            lock (cacheLock)
                if (cache.TryGetValue(hash, out var hit))
                    return hit.Parsed;
        }

        ParsedConfig parsed;
        try { parsed = new(new SyxConfigParser(new UTF8Encoding(false, true).GetString(bytes)).Parse(), null); }
        catch (FormatException ex) { parsed = new(null, ex.Message); }
        catch (DecoderFallbackException) { parsed = new(null, "The file is not valid UTF-8."); }

        lock (cacheLock)
        {
            if (!cache.ContainsKey(hash))
            {
                while (cache.Count >= 1500 || cacheBytes + bytes.Length > MaxCacheBytes)
                    if (cacheOrder.TryDequeue(out var oldest) && cache.Remove(oldest, out var removed)) cacheBytes -= removed.Size;
                cache.Add(hash, (parsed, bytes.Length));
                cacheOrder.Enqueue(hash);
                cacheBytes += bytes.Length;
            }
        }
        return parsed;
    }

    private static bool MayChangeDataLoading(ModInstallation mod)
    {
        if (mod.JavaAgentRequirements.Count > 0 || mod.Jars.Any(j => j.JavaAgentManifest is not null)) return true;
        if (mod.Jars.SelectMany(j => j.Classes).Any(c =>
            c.ClassName.StartsWith("init.paths.", StringComparison.Ordinal) ||
            c.ClassName.StartsWith("snake2d.util.file.Json", StringComparison.Ordinal) ||
            c.ClassName.StartsWith("settlement.recipe.", StringComparison.Ordinal) ||
            c.ClassName.StartsWith("game.faction.npc.stockpile.", StringComparison.Ordinal) ||
            c.ClassName.StartsWith("init.resources.", StringComparison.Ordinal))) return true;
        var identity = new string((mod.LogicalModId + " " + mod.Metadata.Name).Where(char.IsAsciiLetterOrDigit).ToArray());
        return mod.Jars.Count > 0 && new[] { "SyxSpeed", "SyxForge", "SyxEssentials", "SyxEnginePatch", "Polyphon", "ExtendedBoostables" }
            .Any(x => identity.Contains(x, StringComparison.OrdinalIgnoreCase));
    }

    private static void AnalyzeConfiguration(SyxFile file, SyxEffectiveValue? effective, List<Conflict> findings)
    {
        var mods = file.Layers.Where(x => x.Mod is not null).ToArray();
        if (file.Hidden)
        {
            findings.Add(DetailedFinding.Create("vanilla-definition-hidden", Severity.Medium, Confidence.Likely, file.Path,
                file.HiddenBy, "An enumeration directive can hide this vanilla definition.",
                "Confirm the folder replacement is intentional and restore any definitions that other mods still require."));
            return;
        }
        if (mods.Length == 0) return;
        var unreadable = file.Layers.Where(x => x.Document is null).ToArray();
        if (unreadable.Length > 0)
        {
            findings.Add(DetailedFinding.Create("configuration-syntax-unverified", Severity.Medium, Confidence.Unknown, file.Path,
                mods.Select(x => x.Owner), "At least one configuration could not be parsed by the supported grammar.",
                "Inspect the file with the game's parser and check the log for syntax errors.",
                unreadable.Select(x => $"{x.Owner} {x.RelativePath} | {x.Error}")));
            return;
        }

        if (file.Path.StartsWith("assets/init/event/", StringComparison.Ordinal) &&
            mods.Any(x => x.Document!.Fields.ContainsKey("_JSON_ADD") || x.Document.Fields.ContainsKey("_ARRAY_ADD")))
            findings.Add(DetailedFinding.Create("unsupported-directive-context", Severity.High, Confidence.Possible, file.Path,
                mods.Select(x => x.Owner),
                "An event reader may interpret a merge directive as an event definition.",
                "Check the event file against the game version's event format and remove unsupported directives."));

        if (file.Layers.Count < 2) return;
        var sourceValues = file.Layers.Select(layer => (Layer: layer,
            Values: SyxEffectiveValue.From(layer.Document!, layer.Owner).Leaves()
                .ToDictionary(x => x.Path, x => x.Node.ToValue(), StringComparer.Ordinal))).ToArray();
        var byPath = sourceValues.SelectMany(x => x.Values.Keys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        var projected = effective?.Leaves().ToDictionary(x => x.Path, x => x.Node, StringComparer.Ordinal);
        var conflicts = new List<ConfigurationEvidence>();
        var lost = new List<ConfigurationEvidence>();
        var normal = new List<ConfigurationEvidence>();
        foreach (var path in byPath)
        {
            var contributors = sourceValues.Where(x => x.Values.ContainsKey(path))
                .Select(x => (x.Layer, Value: x.Values[path])).ToArray();
            var expected = projected?.GetValueOrDefault(path);
            var valuesWithCanonical = contributors.Select(x => (x.Layer, x.Value, Canonical: x.Value.Display())).ToArray();
            var candidates = valuesWithCanonical.Where(x => x.Layer.Mod is not null).Select(x => x.Canonical).Distinct(StringComparer.Ordinal).Count();
            var agreement = valuesWithCanonical.Select(x => x.Canonical).Distinct(StringComparer.Ordinal).Count() == 1;
            var bucket = expected is null && projected is not null ? lost : candidates > 1 ? conflicts : !agreement ? normal : null;
            if (bucket is null || bucket.Count >= 40) continue;
            bucket.Add(new(file.Path, path, contributors.Select(x =>
                    new ConfigurationValueEvidence(x.Layer.Owner, x.Layer.RelativePath, SyxDataScope.Preview(x.Value))).ToArray(),
                expected is null ? null : SyxDataScope.Preview(expected.ToValue()), expected?.Owner,
                projected is null ? Confidence.Unknown : Confidence.Likely));
        }

        var hasAppend = file.Layers.Any(x => x.Document!.Fields.ContainsKey("_ARRAY_ADD") && x.Document.Fields.ContainsKey("_JSON_ADD"));
        if (conflicts.Count > 0)
            Add("conflicting-config-values", Severity.Medium, projected is null ? Confidence.Possible : Confidence.Likely,
                "Enabled mods assign different values to the same configuration keys or ordered lists.",
                "Compare the affected values and use a compatibility patch when both variants are needed.", conflicts);
        if (lost.Count > 0)
            Add("lost-config-definitions", Severity.Medium, Confidence.Likely,
                "The projected definition drops values contributed by another configuration layer.",
                "Review each missing key and retain required entries in a compatible override.", lost);
        if (conflicts.Count > 0 || lost.Count > 0) return;
        if (hasAppend)
            Add("configuration-array-append", Severity.Low, projected is null ? Confidence.Possible : Confidence.Likely,
                "An append directive can retain or duplicate ordered entries.",
                "Compare the appended list where order or multiplicity affects gameplay.", normal);
        else if (file.Layers.Select(x => x.Hash).Distinct(StringComparer.Ordinal).Count() == 1)
            Add("identical-config-content", Severity.Informational, Confidence.Proven,
                "The supplied configuration copies have identical bytes.", "No action is needed for these copies.", []);
        else if (file.Layers.Select(x => x.Document!.Display()).Distinct(StringComparer.Ordinal).Count() == 1)
            Add("formatting-only-configuration", Severity.Informational, Confidence.Proven,
                "The parsed copies have the same keys, values, and list order.", "No action is needed for these differences.", []);
        else
            Add(mods.Length == 1 ? "vanilla-config-changes" : "independent-config-changes",
                Severity.Informational, projected is null ? Confidence.Possible : Confidence.Likely,
                mods.Length == 1 ? "A mod adds or changes values in a vanilla configuration."
                    : "The observed values do not disagree across mod layers at the same key paths.",
                "Review the evidence if your modpack relies on a particular value.", normal);

        void Add(string category, Severity severity, Confidence confidence, string description, string action,
            IReadOnlyList<ConfigurationEvidence> evidence) =>
            findings.Add(DetailedFinding.Create(category, severity, confidence, file.Path,
                mods.Select(x => x.Owner), description, action, configurations: evidence));
    }

    private static void AssessRecipePreference(SyxFile file, SyxLayer[] mods, SyxEffectiveValue current,
        List<DataOrderPreference> preferences)
    {
        var currentRanks = mods.OrderBy(x => x.Mod!.Priority).ToArray();
        try
        {
            var reversed = file.Resolve(new Dictionary<string, int>(StringComparer.Ordinal)
            {
                [currentRanks[1].Owner] = 0, [currentRanks[0].Owner] = 1
            });
            if (reversed is null) return;
            var now = Recipes(current);
            var alternative = Recipes(reversed);
            if (alternative.IsProperSupersetOf(now))
                preferences.Add(new(currentRanks[1].Owner, currentRanks[0].Owner,
                    $"The alternative layer order retains more production recipes in {file.Path}.", 100));
        }
        catch (SyxMergeException) { /* The reversed order is not a supported alternative. */ }

        HashSet<string> Recipes(SyxEffectiveValue value) => SyxProductionValidator.Recipes(file.Path,
                (SyxValue.Object)value.ToValue(), value).Select(SyxProductionValidator.Signature).ToHashSet(StringComparer.Ordinal);
    }

    private static AdvancedOrderProposal EvaluateProposal(AdvancedOrderProposal proposal, IReadOnlyList<SyxFile> files,
        IReadOnlyDictionary<string, SyxEffectiveValue> current, SyxProductionResult production, bool hasVanilla, CancellationToken token)
    {
        if (!proposal.CanApply) return proposal;
        if (!hasVanilla) return proposal with { Confidence = Confidence.Possible };
        var ranks = proposal.ProposedLowToHigh.Select((id, index) => (id, index))
            .ToDictionary(x => x.id, x => x.index, StringComparer.Ordinal);
        var next = new Dictionary<string, SyxEffectiveValue>(current, StringComparer.Ordinal);
        var prevented = new List<string>();
        var newProblems = new List<string>();
        foreach (var file in files.Where(f => f.Layered && f.Layers.Count(x => x.Mod is not null) > 1))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (file.Resolve(ranks) is not { } value) continue;
                next[file.Path] = value;
                if (!current.TryGetValue(file.Path, out var previous))
                    prevented.Add("configuration-merge-type-mismatch: " + file.Path);
                else
                {
                    var priorKeys = previous.Leaves().Select(x => x.Path);
                    var nextKeys = value.Leaves().Select(x => x.Path).ToHashSet(StringComparer.Ordinal);
                    foreach (var lost in priorKeys.Where(key => !nextKeys.Contains(key)).Take(10))
                        newProblems.Add($"The new order loses {lost} in {file.Path}.");
                }
            }
            catch (SyxMergeException)
            {
                next.Remove(file.Path);
                if (current.ContainsKey(file.Path))
                    newProblems.Add("The new order introduces incompatible merge types in " + file.Path);
            }
        }
        var projected = SyxProductionValidator.Analyze(files, next, hasVanilla, hasVanilla &&
            files.Where(f => f.Layered && !f.Hidden).All(f => next.ContainsKey(f.Path)), token);
        var before = production.Findings.DistinctBy(x => x.ConflictId).ToDictionary(x => x.ConflictId, StringComparer.Ordinal);
        var after = projected.Findings.DistinctBy(x => x.ConflictId).ToDictionary(x => x.ConflictId, StringComparer.Ordinal);
        var beforeRecipes = production.Recipes.Select(RecipeKey).ToHashSet(StringComparer.Ordinal);
        var afterRecipes = projected.Recipes.Select(RecipeKey).ToHashSet(StringComparer.Ordinal);
        prevented.AddRange(before.Values.Where(x => !after.ContainsKey(x.ConflictId)).Select(x => $"{x.Category}: {x.Target}"));
        prevented.AddRange(afterRecipes.Except(beforeRecipes, StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(x => "Restored recipe in " + x));
        newProblems.AddRange(after.Values.Where(x => !before.ContainsKey(x.ConflictId)).Select(x => $"{x.Category}: {x.Target}"));
        newProblems.AddRange(beforeRecipes.Except(afterRecipes, StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(x => "Lost recipe in " + x));

        return proposal with
        {
            Improvements = prevented.Take(100).ToArray(),
            Regressions = newProblems.Take(100).ToArray(),
            Confidence = hasVanilla ? proposal.Confidence : Confidence.Possible,
            CanApply = newProblems.Count == 0
        };

        static string RecipeKey(ProductionRecipeEvidence recipe) =>
            recipe.VirtualPath + " | " + SyxProductionValidator.Signature(recipe);
    }
}

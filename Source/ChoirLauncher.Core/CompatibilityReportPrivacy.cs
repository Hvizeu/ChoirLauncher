using System.Text.RegularExpressions;

namespace ChoirLauncher.Core;

internal static partial class CompatibilityReportPrivacy
{
    [GeneratedRegex("""(?i)(?<![\p{L}\p{N}])(?:[A-Z]:[\\/]|\\\\[^\\\s]+\\|/(?:home|Users|private|mnt|media|tmp|var)/)[^\r\n"'<>|]*""")]
    private static partial Regex AbsolutePaths();

    public static ScanReport Redact(ScanReport report)
    {
        var roots = report.Mods.Select(m => m.RootPath)
            .Append(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))
            .Where(x => !string.IsNullOrWhiteSpace(x) && Path.IsPathFullyQualified(x))
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(x => x.Length).ToArray();

        return report with
        {
            Mods = report.Mods.Select(m => m with
            {
                Metadata = m.Metadata with
                {
                    Name = Clean(m.Metadata.Name),
                    Description = Clean(m.Metadata.Description),
                    Author = Clean(m.Metadata.Author),
                    Information = Clean(m.Metadata.Information),
                    Diagnostics = CleanAll(m.Metadata.Diagnostics)
                },
                Diagnostics = CleanAll(m.Diagnostics),
                Manifest = m.Manifest is { } manifest ? manifest with
                {
                    DisplayName = Clean(manifest.DisplayName),
                    Version = Clean(manifest.Version),
                    GameVersionRange = Optional(manifest.GameVersionRange),
                    ChoirApiRange = Optional(manifest.ChoirApiRange),
                    Required = manifest.Required.Select(d => d with { Constraint = Clean(d.Constraint) }).ToArray(),
                    Optional = manifest.Optional.Select(d => d with { Constraint = Clean(d.Constraint) }).ToArray(),
                    Diagnostics = CleanAll(manifest.Diagnostics)
                } : null,
                Jars = m.Jars.Select(j => j with { Diagnostics = CleanAll(j.Diagnostics) }).ToArray()
            }).ToArray(),
            DependencyGraph = report.DependencyGraph with
            {
                Blockers = report.DependencyGraph.Blockers.ToDictionary(x => x.Key, x => (IReadOnlyList<string>)CleanAll(x.Value), StringComparer.Ordinal)
            },
            Conflicts = report.Conflicts.Select(x => x with
            {
                Target = Clean(x.Target),
                Explanation = Clean(x.Explanation),
                RecommendedAction = Clean(x.RecommendedAction),
                Evidence = CleanAll(x.Evidence),
                Configuration = x.Configuration.Select(e => e with
                {
                    Sources = e.Sources.Select(source => source with { Value = Optional(source.Value), RelativePath = Clean(source.RelativePath) }).ToArray(),
                    EffectiveValue = Optional(e.EffectiveValue)
                }).ToArray()
            }).ToArray(),
            VanillaComparison = report.VanillaComparison with { Diagnostics = CleanAll(report.VanillaComparison.Diagnostics) },
            Analysis = report.Analysis is { } details ? details with
            {
                Assumptions = CleanAll(details.Assumptions),
                Limitations = CleanAll(details.Limitations),
                ProposedOrder = details.ProposedOrder is { } order ? order with
                {
                    Moves = order.Moves.Select(x => x with { ModName = Clean(x.ModName), Reason = Clean(x.Reason) }).ToArray(),
                    Warnings = CleanAll(order.Warnings),
                    Improvements = CleanAll(order.Improvements),
                    Regressions = CleanAll(order.Regressions),
                    Unresolved = CleanAll(order.Unresolved)
                } : null
            } : null
        };

        string Clean(string text)
        {
            if (text.Length == 0) return text;
            foreach (var root in roots)
            {
                text = text.Replace(root, "[local path]", StringComparison.OrdinalIgnoreCase);
                var slashed = root.Replace('\\', '/');
                if (slashed != root) text = text.Replace(slashed, "[local path]", StringComparison.OrdinalIgnoreCase);
            }
            return AbsolutePaths().Replace(text, "[local path]");
        }

        string? Optional(string? value) => value is null ? null : Clean(value);
        string[] CleanAll(IEnumerable<string> entries) => entries.Select(Clean).ToArray();
    }
}

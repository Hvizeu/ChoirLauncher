using ChoirLauncher.Core;
using Xunit;

namespace ChoirLauncher.Core.Tests;

public sealed class ReportPrivacyTests
{
    [Theory]
    [InlineData(@"C:\Users\alice\mods\x.txt")]
    [InlineData("/home/alice/mods/x.txt")]
    [InlineData("/root/mods/x.txt")]
    [InlineData("/opt/games/syx/x.txt")]
    [InlineData("/Volumes/Games/syx/x.txt")]
    [InlineData("/run/media/alice/disk/x.txt")]
    public void RedactsPathsInModSuppliedFields(string leaked)
    {
        var redacted = CompatibilityReportPrivacy.Redact(Report(leaked));
        var mod = Assert.Single(redacted.Mods);
        var jar = Assert.Single(mod.Jars);
        var evidence = Assert.Single(Assert.Single(redacted.Conflicts).Configuration);
        var recipe = Assert.Single(redacted.Analysis!.ProductionRecipes);

        string[] fields =
        [
            mod.FolderName, mod.Metadata.Version, Assert.Single(mod.DataFiles).RelativePath,
            Assert.Single(mod.StableIds).EvidencePath, jar.FileName, jar.RelativePath!,
            Assert.Single(jar.Classes).ClassName, Assert.Single(jar.Classes).EntryPath,
            Assert.Single(jar.DescriptorEntries), evidence.VirtualPath, evidence.KeyPath,
            recipe.VirtualPath, recipe.KeyPath, Assert.Single(recipe.Inputs), Assert.Single(recipe.Outputs),
            Assert.Single(recipe.OutputsWithExplicitAiRates)
        ];
        Assert.All(fields, field =>
        {
            Assert.DoesNotContain(leaked, field);
            Assert.Contains("[local path]", field);
        });
    }

    [Fact]
    public void KeepsOrdinaryIdentifiers()
    {
        var redacted = CompatibilityReportPrivacy.Redact(Report("plain"));
        var jar = Assert.Single(Assert.Single(redacted.Mods).Jars);

        Assert.Equal("value plain", Assert.Single(jar.Classes).ClassName);
        Assert.Equal("value plain", Assert.Single(redacted.Mods).FolderName);
    }

    private static ScanReport Report(string leaked)
    {
        var text = "value " + leaked;
        var jar = new JarInventory(text, 1, "", true, [new ArchiveClass(text, text, "")], [text], [])
        {
            RelativePath = text
        };
        var mod = new ModInstallation("id", "logical", "source", ModSourceType.Local, text, "", "",
            new ModMetadata("Name", "", text, 71, 44, "", "", true, []), 71, true, 0, null, null,
            [jar], [new FileInventory(text, "", 1, "data", "")],
            [new StableIdObservation("kind", "id", text, Confidence.Proven)], []);
        var evidence = new ConfigurationEvidence(text, text, [], null, null, Confidence.Proven);
        var conflict = new Conflict("c", "category", Severity.Low, Confidence.Proven, ["id"], "target", null, true, false,
            "", "", []) { Configuration = [evidence] };
        return new ScanReport("schema", "71", "", null, [], [mod], new([], new Dictionary<string, IReadOnlyList<string>>(), []),
            [conflict], [], "rule", DateTimeOffset.UnixEpoch)
        {
            Analysis = new CompatibilityAnalysisDetails(default, "test", [], [],
                [new ProductionRecipeEvidence(text, text, "owner", [text], [text], [text])], null)
        };
    }
}

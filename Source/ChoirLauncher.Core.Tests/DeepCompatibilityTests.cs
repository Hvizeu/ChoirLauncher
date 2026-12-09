using System.IO.Compression;
using System.Text.Json;
using ChoirLauncher.Core;
using Xunit;

namespace ChoirLauncher.Core.Tests;

public sealed class DeepCompatibilityTests
{
    [Fact]
    public void StandardKeepsBasicFindingsAndDetectsVersionMismatchAndMissingDependency()
    {
        using var fixture = new Fixture();
        fixture.Mod("a", ("assets/init/resource/TOOL.txt", "COLOR: 1,"));
        fixture.Mod("b", ("assets/init/resource/work/TOOL.txt", "COLOR: 2,"));
        fixture.Put("a/V71/choir/core-platform.properties", "formatVersion=1\nmodId=a\nversion=1.0.0\nrequires=platform@2");
        fixture.Put("b/_Info.txt", "NAME: \"B\",\nVERSION: \"1.0.0\",\nGAME_VERSION_MAJOR: 70,\n");
        var report = fixture.Scan(CompatibilityScanMode.Standard);
        Assert.Contains(report.Conflicts, x => x.Category == "missing-dependency");
        Assert.Contains(report.Conflicts, x => x.Category == "game-version-mismatch");
        Assert.DoesNotContain(report.Conflicts, x => x.Category is "stable-id-collision" or "data-path-collision");
        Assert.Equal(CompatibilityScanMode.Standard, report.Analysis!.Mode);
    }

    [Fact]
    public void DeepDistinguishesIdenticalBytesFromFormattingAndPreservesCase()
    {
        using var fixture = new Fixture();
        fixture.Mod("a", ("assets/init/race/CREATURE.txt", "TRAITS: {Loud: 1, loud: 2,},"),
            ("assets/init/race/OTHER.txt", "VALUE: 1,"));
        fixture.Mod("b", ("assets/init/race/CREATURE.txt", "** a comment\nTRAITS: {\n Loud: 1, loud: 2,\n},"),
            ("assets/init/race/OTHER.txt", "VALUE: 1,"));
        var report = fixture.Scan();
        Assert.Contains(report.Conflicts, x => x.Category == "formatting-only-configuration");
        Assert.Contains(report.Conflicts, x => x.Category == "identical-config-content");
        Assert.DoesNotContain(report.Conflicts, x => x.Category == "conflicting-config-values");
    }

    [Fact]
    public void NestedMergesUseDirectivePresenceAndRetainProvenance()
    {
        using var fixture = new Fixture();
        const string path = "assets/init/room/FACTORY.txt";
        fixture.Vanilla((path, "BUILD: {KEEP: 1, COST: 7,},"));
        fixture.Mod("a", (path, "_JSON_ADD: true,\nBUILD: {LEFT: 1, COST: 4,},"));
        fixture.Mod("b", (path, "_JSON_ADD: false,\nBUILD: {RIGHT: 2, COST: 5,},"));

        var report = fixture.Scan();
        var conflict = Assert.Single(report.Conflicts, x => x.Category == "conflicting-config-values");
        var comparison = Assert.Single(conflict.Configuration, x => x.KeyPath == "/BUILD/COST");
        Assert.Equal(new[] { "7", "4", "5" }, comparison.Sources.Select(x => x.Value));
        Assert.Equal("5", comparison.EffectiveValue);
        Assert.Equal(report.Mods.Single(x => x.LogicalModId == "b").InstallationId, comparison.EffectiveOwner);
        Assert.DoesNotContain(report.Conflicts, x => x.Category == "lost-config-definitions");

        fixture.Put("b/V71/" + path, "_JSON_ADD: true,\nBUILD: {RIGHT: 2,},");
        Assert.Contains(fixture.Scan().Conflicts, x => x.Category == "independent-config-changes");
    }

    [Fact]
    public void GameRuleKeepsUnrelatedTopLevelKeysAndReportsLostNestedKeys()
    {
        using var fixture = new Fixture();
        const string path = "assets/init/race/CREATURE.txt";
        fixture.Mod("a", (path, "TRAITS: {LEFT: 1,},\nPREFERENCE: 1,"));
        fixture.Mod("b", (path, "TRAITS: {RIGHT: 2,},"));
        var finding = Assert.Single(fixture.Scan().Conflicts, x => x.Category == "lost-config-definitions");
        var lost = Assert.Single(finding.Configuration);
        Assert.Equal("/TRAITS/LEFT", lost.KeyPath);
        Assert.Null(lost.EffectiveValue);
    }

    [Fact]
    public void RulesContinueToCompareUnknownRuntimeWithoutProjectingOwnership()
    {
        using var fixture = new Fixture();
        const string path = "assets/init/room/FACTORY.txt";
        fixture.Mod("a", (path, "BUILD: {COST: 4,},"));
        fixture.Mod("b", (path, "BUILD: {COST: 5,},"));
        var report = new CompatibilityScanService().Scan(fixture.Inventory(), fixture.Jar, CompatibilityScanMode.Deep);
        var conflict = Assert.Single(report.Conflicts, x => x.Category == "conflicting-config-values");
        var value = Assert.Single(conflict.Configuration);
        Assert.Null(value.EffectiveOwner);
        Assert.Equal(Confidence.Unknown, value.ResolutionConfidence);
    }

    [Theory]
    [InlineData("MISSING: {X: 1,\n")]
    [InlineData("MISSING: 1,\nMISSING: 2,")]
    [InlineData("{\"MISSING\": 1}")]
    [InlineData("MISSING: [1,2]")]
    public void MalformedOrUnsupportedSyntaxIsReportedWithoutAnEffectiveOwner(string text)
    {
        using var fixture = new Fixture();
        fixture.Mod("a", ("assets/init/room/FACTORY.txt", text));
        var finding = Assert.Single(fixture.Scan().Conflicts, x => x.Category == "configuration-syntax-unverified");
        Assert.Equal(Confidence.Unknown, finding.Confidence);
        Assert.Null(finding.CurrentWinner);
    }

    [Fact]
    public void OrderedFrameReferencesCanContainRepeatedNamedEntries()
    {
        var values = new SyxConfigParser("FRAMES: [SHEET: 4, SHEET: 6,],").Parse();
        var frames = Assert.IsType<SyxValue.Array>(values.Get("FRAMES"));
        Assert.Equal(new[] { "SHEET: 4", "SHEET: 6" }, frames.Items.Cast<SyxValue.Atom>().Select(x => x.Value));
    }

    [Fact]
    public void ProductionValidityUsesDirectResourceNamespaceAndConservativeVanillaSeeds()
    {
        using var fixture = new Fixture();
        fixture.Vanilla(("assets/init/resource/GEM.txt", "VALUE: 1,"),
            ("assets/init/resource/ORE.txt", "VALUE: 1,"),
            ("assets/init/resource/SITHILON.txt", "VALUE: 1,"),
            ("assets/init/resource/_STONE.txt", "VALUE: 1,"),
            ("assets/init/resource/minable/GEM.txt", "RESOURCE: GEM,"));
        fixture.Mod("a", ("assets/init/resource/NEW.txt", "VALUE: 1,"),
            ("assets/init/resource/work/ABSENT.txt", "VALUE: 1,"),
            ("assets/init/room/FACTORY.txt", "INDUSTRIES: [{INDUSTRY: {IN: {ABSENT: 1,}, OUT: {NEW: {PLAYER: 2, AI_RATE: 1,},},},},],"));
        var report = fixture.Scan();
        var problem = Assert.Single(report.Conflicts, x => x.Category == "missing-recipe-resource");
        Assert.EndsWith(" ABSENT", problem.Target, StringComparison.Ordinal);
        Assert.DoesNotContain(report.Conflicts, x => x.Category == "resource-producer-unobserved");
        Assert.Equal("NEW", Assert.Single(Assert.Single(report.Analysis!.ProductionRecipes).OutputsWithExplicitAiRates));
        Assert.Contains(report.Conflicts, x => x.Category == "production-chain-without-source");
    }

    [Fact]
    public void HiddenResourceAndMissingTechnologyAreReported()
    {
        using var fixture = new Fixture();
        fixture.Vanilla(("assets/init/resource/ORE.txt", "VALUE: 1,"),
            ("assets/init/resource/_STONE.txt", "VALUE: 1,"),
            ("assets/init/tech/TREE.txt", "TREE: {0: [FIRST,SECOND,],}, TECHS: {FIRST: {},SECOND: {},},"));
        fixture.Mod("a", ("assets/init/resource/_IgnoreVanilla.txt", ""),
            ("assets/init/tech/TREE.txt", "TECHS: {FIRST: {},},"),
            ("assets/init/room/FACTORY.txt", "INDUSTRY: {IN: {ORE: 1,}, OUT: {_STONE: 1,},},"));
        var report = fixture.Scan();
        Assert.Contains(report.Conflicts, x => x.Category == "vanilla-definition-hidden" && x.Target.EndsWith("/ORE.txt"));
        Assert.DoesNotContain(report.Conflicts, x => x.Category == "vanilla-definition-hidden" && x.Target.EndsWith("/_STONE.txt"));
        Assert.Contains(report.Conflicts, x => x.Category == "missing-recipe-resource" && x.Confidence == Confidence.Likely);
        Assert.Contains(report.Conflicts, x => x.Category == "missing-technology-reference" && x.Target.EndsWith(" SECOND"));
    }

    [Fact]
    public void RecipePreservingOrderIsPreviewedAndBothExclusiveVariantsRemainUnresolved()
    {
        using var fixture = new Fixture();
        const string room = "assets/init/room/FACTORY.txt";
        fixture.Vanilla(("assets/init/resource/WOOD.txt", "VALUE: 1,"),
            ("assets/init/resource/ORE.txt", "VALUE: 1,"));
        fixture.Mod("a", (room, "_JSON_ADD: true, _ARRAY_ADD: true, INDUSTRIES: [{INDUSTRY: {OUT: {WOOD: 1,},},},],"));
        fixture.Mod("b", (room, "INDUSTRIES: [{INDUSTRY: {OUT: {ORE: 1,},},},],"));

        var report = fixture.Scan();
        Assert.Contains(report.Conflicts, x => x.Category == "lost-production-recipe");
        var proposal = report.Analysis!.ProposedOrder!;
        Assert.True(proposal.CanApply);
        Assert.NotEmpty(proposal.Improvements);
        Assert.Empty(proposal.Regressions);
        Assert.Equal(report.Mods.Select(x => x.InstallationId).Reverse(), proposal.ProposedLowToHigh);

        fixture.Put("a/V71/" + room, "INDUSTRIES: [{INDUSTRY: {OUT: {WOOD: 1,},},},],");
        proposal = fixture.Scan().Analysis!.ProposedOrder!;
        Assert.False(proposal.CanApply);
        Assert.Contains(proposal.Unresolved, x => x.Contains("lost-production-recipe", StringComparison.Ordinal));
    }

    [Fact]
    public void RereadsChangedContentAndCancellationLeavesPreviousResultIntact()
    {
        using var fixture = new Fixture();
        const string path = "assets/init/room/FACTORY.txt";
        fixture.Mod("a", (path, "BUILD: {COST: 4,},"));
        fixture.Mod("b", (path, "BUILD: {COST: 5,},"));
        var currentInventory = fixture.Inventory();
        var previous = fixture.Service.Scan(currentInventory, fixture.Jar, CompatibilityScanMode.Deep);
        fixture.Put("b/V71/" + path, "BUILD: {COST: 4,},");
        var fresh = fixture.Service.Scan(currentInventory, fixture.Jar, CompatibilityScanMode.Deep);
        Assert.Contains(previous.Conflicts, x => x.Category == "conflicting-config-values");
        Assert.Contains(fresh.Conflicts, x => x.Category == "identical-config-content");
        Assert.Throws<OperationCanceledException>(() => fixture.Service.Scan(currentInventory, fixture.Jar,
            CompatibilityScanMode.Deep, true, token: new CancellationToken(true)));
    }

    [Fact]
    public void HtmlAndJsonExposeStructuredEvidenceAndRedactPhysicalPaths()
    {
        using var fixture = new Fixture();
        const string path = "assets/init/room/FACTORY.txt";
        fixture.Mod("a", (path, "NAME: \"D:\\Users\\Personal\\file.txt\","));
        fixture.Mod("b", (path, "NAME: \"<script>unsafe</script>\","));
        var report = fixture.Scan();
        var html = CompatibilityReportWriter.RenderHtml(report);
        Assert.Contains("Configuration evidence", html);
        Assert.Contains("Analysis limitations", html);
        Assert.DoesNotContain("<script>unsafe", html);
        Assert.DoesNotContain("Personal", html);
        var output = Path.Combine(fixture.Root, "report.json");
        CompatibilityReportWriter.Write(output, report);
        var json = File.ReadAllText(output);
        Assert.DoesNotContain("Personal", json);
        Assert.DoesNotContain(fixture.Root, json);
        var roundTrip = JsonSerializer.Deserialize<ScanReport>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.Contains(roundTrip!.Conflicts, x => x.Configuration.Any(y => y.VirtualPath == path));
    }

    private sealed class Fixture : IDisposable
    {
        private readonly List<string> mods = [];
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "choir-compat-" + Guid.NewGuid().ToString("N"));
        public string Jar => Path.Combine(Root, "game", "SongsOfSyx.jar");
        public CompatibilityScanService Service { get; } = new((_, _) => KnownGameBuildCatalog.V7144JarSha256);

        public Fixture() => Vanilla();

        public void Mod(string name, params (string Path, string Data)[] files)
        {
            mods.Add(name);
            Put(name + "/_Info.txt", $"NAME: \"{name}\",\nVERSION: \"1.0.0\",\nGAME_VERSION_MAJOR: 71,\n");
            foreach (var file in files) Put(name + "/V71/" + file.Path, file.Data);
        }

        public void Put(string relative, string text)
        {
            var path = Path.Combine(Root, "mods", relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }

        public void Vanilla(params (string Path, string Data)[] entries)
        {
            var archivePath = Path.Combine(Root, "game", "base", "data.zip");
            Directory.CreateDirectory(Path.GetDirectoryName(archivePath)!);
            using var output = File.Create(archivePath);
            using var archive = new ZipArchive(output, ZipArchiveMode.Create);
            var files = entries.Append(("assets/init/resource/FURNITURE.txt", "VALUE: 1,")).DistinctBy(x => x.Item1);
            foreach (var (path, data) in files)
            {
                using var writer = new StreamWriter(archive.CreateEntry("data/" + path).Open());
                writer.Write(data);
            }
        }

        public ScanReport Inventory()
        {
            var settings = Path.Combine(Root, "settings.txt");
            File.WriteAllText(settings, "MODS: [\n" + string.Join('\n', mods.AsEnumerable().Reverse().Select(x => $"\"{x}\",")) + "\n],");
            return new ModScanner().Scan(new(Path.Combine(Root, "mods"), Path.Combine(Root, "workshop"), settings,
                null, 71, "0.71.44"));
        }

        public ScanReport Scan(CompatibilityScanMode mode = CompatibilityScanMode.Deep) => Service.Scan(Inventory(), Jar, mode);
        public void Dispose() => Directory.Delete(Root, true);
    }
}

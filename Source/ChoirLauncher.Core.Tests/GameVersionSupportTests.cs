using ChoirLauncher.Core;
using Xunit;

namespace ChoirLauncher.Core.Tests;

public sealed class GameVersionSupportTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("choir-version-").FullName;

    [Theory]
    [InlineData("0.71.44", "V71", "V71", "V71_94")]
    [InlineData("0.71.80", "V71", "V71", "V71_94")]
    [InlineData("0.71.81", "V71_94", "V71", "V71_94")]
    [InlineData("0.71.96", "V71_94", "V71", "V71_70", "V71_94")]
    [InlineData("0.71.96", "V71_96", "V71", "V71_96", "V71_97")]
    [InlineData("0.71.96", "V71_94", "V71_70", "V71_94")]
    [InlineData("0.71.96", "V71", "V70", "V71", "V71_beta")]
    public void ScanSelectsTheFolderTheInstalledGameLoads(string gameVersion, string expected, params string[] folders)
    {
        foreach (var folder in folders)
        {
            var data = Path.Combine(root, "mods", "example", folder, "assets", "init", "resource");
            Directory.CreateDirectory(data);
            File.WriteAllText(Path.Combine(data, "WOOD.txt"), "VALUE: 1,");
        }

        var mod = Assert.Single(Scan(gameVersion).Mods);

        Assert.Equal(expected, mod.SelectedVersionFolder);
        Assert.Equal(71, mod.SelectedMajorVersion);
        Assert.Equal(expected + "/assets/init/resource/WOOD.txt",
            Assert.Single(mod.DataFiles, x => x.Category == "runtime-selected").RelativePath);
        Assert.Equal(expected + "/assets/init/resource/WOOD.txt",
            Assert.Single(ModScanner.EnumerateActiveConfigurations(mod, CancellationToken.None)).RelativePath);
    }

    [Fact]
    public void ModWithoutVersionFolderHasNoSelection()
    {
        Directory.CreateDirectory(Path.Combine(root, "mods", "example", "Views"));

        var mod = Assert.Single(Scan("0.71.96").Mods);

        Assert.Null(mod.SelectedVersionFolder);
        Assert.Null(mod.SelectedMajorVersion);
    }

    [Theory]
    [InlineData("0.71.44", "JVM_ARGS2", "JVM_ARGS2")]
    [InlineData("0.71.96", "JVM_ARGS2", "JVM_ARGS3")]
    [InlineData("0.71.96", "JVM_ARGS3", "JVM_ARGS3")]
    [InlineData("71", "JVM_ARGS2", "JVM_ARGS2")]
    [InlineData("71", "JVM_ARGS3", "JVM_ARGS3")]
    public void JvmArgumentsComeFromTheArrayTheGameReads(string gameVersion, string storedKey, string expected)
    {
        var settings = LauncherSettingsDocument.Parse($"MODS: [\n],\n{storedKey}: [\n\"-Xms512m\",\n],\n");
        Assert.Equal(expected, GameVersionRules.JvmArgumentsKey(settings, gameVersion));
    }

    [Fact]
    public void FpsCapAcceptsTheHighestValueOfTheCurrentGameLauncher()
    {
        (LauncherGameOptions.VerifiedDefaults() with { FpsCap = 120 }).Validate();
        Assert.Throws<ArgumentOutOfRangeException>(() => (LauncherGameOptions.VerifiedDefaults() with { FpsCap = 140 }).Validate());
    }

    [Fact]
    public void DeepScanModelCoversBothVerifiedBuilds()
    {
        Assert.True(KnownGameBuildCatalog.HasVerifiedDataReaders(KnownGameBuildCatalog.V7144JarSha256));
        Assert.True(KnownGameBuildCatalog.HasVerifiedDataReaders(KnownGameBuildCatalog.V7196JarSha256));
        Assert.False(KnownGameBuildCatalog.HasVerifiedDataReaders(null));
        Assert.False(KnownGameBuildCatalog.HasVerifiedDataReaders(new string('0', 64)));
    }

    private ScanReport Scan(string gameVersion)
    {
        var settings = Path.Combine(root, "settings.txt");
        File.WriteAllText(settings, "MODS: [\n\"example\",\n],");
        return new ModScanner().Scan(new(Path.Combine(root, "mods"), Path.Combine(root, "workshop"), settings, null, 71, gameVersion));
    }

    public void Dispose() => Directory.Delete(root, true);
}

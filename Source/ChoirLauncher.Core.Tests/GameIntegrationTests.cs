using System.IO.Compression;
using System.Text.Json;
using ChoirLauncher.Core;
using Xunit;

namespace ChoirLauncher.Core.Tests;

public sealed class GameIntegrationTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "choir-integration-" + Guid.NewGuid().ToString("N"));

    public GameIntegrationTests() => Directory.CreateDirectory(root);

    [Theory]
    [InlineData("before-replace", false)]
    [InlineData("after-replace", true)]
    public async Task CanceledApplyKeepsOriginalBytes(string phase, bool rollback)
    {
        var path = Path.Combine(root, "LauncherSettings.txt");
        const string original = "MODS: [\r\n],\r\n";
        File.WriteAllText(path, original);
        var storage = ManagerStoragePaths.Resolve(root);
        var backups = new ConfigurationBackupStore(storage.Backups);
        var entry = new ManagerProfileEntry("entry", "logical-id", ModSourceType.Local, "source-id", null, true, null, null, null);
        var installation = new ModInstallation("fixture", "logical-id", "source-id", ModSourceType.Local, "fixture-mod", root, "",
            new("Fixture", "", "1.0.0", 71, 44, "", "", true, []), 71, true, 0, null, null, [], [], [], []);
        var profile = new ManagerProfile(ManagerProfileValidator.CurrentSchemaVersion, "copy", "Copy", "71",
            [entry], [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null, null);
        var resolved = new ResolvedProfile(profile, [new(entry, ProfileResolutionStatus.Resolved, installation, [], [])]);
        var preview = ApplyPreviewService.Create(path, resolved, [], storage.Backups);
        Assert.NotEqual(preview.CurrentSha256, preview.ProposedSha256);
        using var cts = new CancellationTokenSource();
        var writer = new OfficialConfigurationWriter(new SandboxConfigurationWriteGuard(root), new ProcessChecks(),
            new NamedMutexApplyLockFactory(), backups, new CancellationFault(phase, cts));

        var result = await writer.ApplyAsync(preview, null, cts.Token);

        Assert.False(result.Success);
        Assert.Equal(rollback, result.RollbackAttempted);
        Assert.Equal(rollback, result.RollbackSucceeded);
        Assert.Equal(original, File.ReadAllText(path));
        Assert.Equal(original, File.ReadAllText(Assert.Single(backups.List()).DataPath));
    }

    [Theory]
    [InlineData(GameLaunchRoute.DirectGame)]
    [InlineData(GameLaunchRoute.OfficialLauncher)]
    public void LaunchCannotStartWhileOneProcessAppearsUnderLockOrLockIsHeld(GameLaunchRoute route)
    {
        var settings = Path.Combine(root, "LauncherSettings.txt");
        File.WriteAllText(settings, "MODS: [\n],\n");
        var environment = new SongsOfSyxEnvironment(settings, root, null, null, null, root, null, []);
        var target = new TargetResolver(root);
        var starter = new RecordingStarter();
        var locks = new NamedMutexApplyLockFactory();
        using (var held = locks.TryAcquire(settings, TimeSpan.Zero))
        {
            Assert.True(held.Acquired);
            var locked = new GameLaunchService(target, new ProcessChecks(), locks, starter).Launch(environment, route);
            Assert.False(locked.Success);
            Assert.Contains(locked.Diagnostics, x => x.Contains("configuration lock", StringComparison.Ordinal));
        }

        var racing = new GameLaunchService(target, new ProcessChecks(blockOnSecondCheck: true), locks, starter)
            .Launch(environment, route);
        Assert.False(racing.Success);
        Assert.Contains(racing.Diagnostics, x => x.Contains("fixture-game", StringComparison.Ordinal));
        Assert.Null(starter.Route);

        var allowed = new GameLaunchService(target, new ProcessChecks(), locks, starter).Launch(environment, route);
        Assert.True(allowed.Success);
        Assert.Equal(route, starter.Route);
        Assert.Equal(Hashing.Sha256File(settings), allowed.ConfigurationSha256);
    }

    [Fact]
    public void AgentApprovalIsForExactVerifiedJarAndPersistentStaleOrDisabledPathsBlock()
    {
        const string relative = "agents/fixture-agent.jar";
        var jarPath = Path.Combine(root, "V71", relative);
        Directory.CreateDirectory(Path.GetDirectoryName(jarPath)!);
        using (var jar = ZipFile.Open(jarPath, ZipArchiveMode.Create))
        {
            using (var writer = new StreamWriter(jar.CreateEntry("META-INF/MANIFEST.MF").Open()))
                writer.Write("Manifest-Version: 1.0\r\nPremain-Class: fixture.Agent\r\n\r\n");
            using var classEntry = jar.CreateEntry("fixture/Agent.class").Open();
            classEntry.WriteByte(0);
        }
        var mod = new ModInstallation("fixture", "fixture", "fixture", ModSourceType.Local, "fixture", root, "",
            new("Fixture", "", "1.0.0", 71, 44, "", "", true, []), 71, true, 0, null, null, [], [], [], [])
        {
            JavaAgentRequirements = [new("fixture-agent", "fixture", "fixture", JavaAgentRequirementSourceKind.Declared,
                relative, "fixture.Agent", true, 0, null, null, "test")]
        };
        var store = new JavaAgentTrustStore(ManagerStoragePaths.Resolve(root));
        var resolver = new JavaAgentRequirementResolver();
        var empty = Settings();
        var required = resolver.Resolve([mod], "71", empty, store);
        Assert.Empty(required.HardBlockers);
        Assert.False(required.CanLaunch);
        store.Record(Assert.Single(required.TrustDecisionsNeeded).TrustKey, JavaAgentTrustDecision.Approved, "fixture approval");
        var exact = resolver.Resolve([mod], "71", Settings(jarPath), store);
        Assert.True(exact.CanLaunch);
        Assert.True(Assert.Single(exact.Entries).ProvidedPersistently);
        using (var jar = ZipFile.Open(jarPath, ZipArchiveMode.Update))
            jar.CreateEntry("updated.txt");

        var changed = resolver.Resolve([mod], "71", empty, store);
        Assert.NotEqual(Assert.Single(required.Entries).JarSha256, Assert.Single(changed.TrustDecisionsNeeded).JarSha256);
        var stalePath = Path.Combine(root, "old-V71", relative);
        var stale = resolver.Resolve([mod], "71", Settings(stalePath), store);
        Assert.Equal(PersistentJavaAgentObservationKind.StaleRecognized, Assert.Single(stale.PersistentAgentObservations).Kind);
        Assert.NotEmpty(stale.HardBlockers);
        var disabled = resolver.Resolve([mod with { Enabled = false }], "71", Settings(jarPath), store);
        Assert.Equal(PersistentJavaAgentObservationKind.DisabledMod, Assert.Single(disabled.PersistentAgentObservations).Kind);
        Assert.NotEmpty(disabled.HardBlockers);
        File.Delete(jarPath);
        Assert.Contains(resolver.Resolve([mod], "71", empty, store).HardBlockers, x => x.Contains("invalid", StringComparison.Ordinal));

        static LauncherSettingsDocument Settings(string? agentPath = null) =>
            LauncherSettingsDocument.Parse("MODS: [\n],\nJVM_ARGS2: [\n" +
                (agentPath is null ? "" : JsonSerializer.Serialize("-javaagent:" + agentPath.Replace('\\', '/')) + ",\n") + "],\n");
    }

    public void Dispose() => Directory.Delete(root, true);

    private sealed class CancellationFault(string phase, CancellationTokenSource cts) : IApplyFaultInjector
    {
        public void At(string current)
        {
            if (current == phase) cts.Cancel();
        }
    }

    private sealed class ProcessChecks(bool blockOnSecondCheck = false) : IProcessInspector
    {
        private int checks;
        public IReadOnlyList<BlockingProcess> FindBlockingProcesses() =>
            ++checks == 2 && blockOnSecondCheck ? [new(123, "fixture-game", "started while locking")] : [];
    }

    private sealed class TargetResolver(string root) : IGameLaunchTargetResolver
    {
        public GameLaunchTarget Resolve(SongsOfSyxEnvironment environment, GameLaunchRoute route) =>
            new(route, "Fixture", Path.Combine(root, "fixture"), root, "exe", "jar", "71", true, true, []);
    }

    private sealed class RecordingStarter : IGameProcessStarter
    {
        public GameLaunchRoute? Route { get; private set; }

        public int Start(GameLaunchTarget target, IReadOnlyDictionary<string, string> environmentOverrides)
        {
            Route = target.Route;
            return 123;
        }
    }
}

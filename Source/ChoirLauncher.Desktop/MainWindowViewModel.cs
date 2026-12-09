using System.Collections.ObjectModel;
using ChoirLauncher.Core;

namespace ChoirLauncher.Desktop;

public sealed record DependencyChangePlan(IReadOnlyList<string> RequiredEntryIds, IReadOnlyList<string> DependentEntryIds);
public sealed record SuggestedOrderChange(
    string EntryId,
    string DisplayName,
    string LogicalModId,
    int OldPosition,
    int NewPosition,
    string Reason);

public sealed class MainWindowViewModel : ObservableObject
{
    private readonly ManagerStoragePaths storage;
    private readonly ManagerProfileRepository repository;
    private readonly LauncherUpdatePreferencesStore updatePreferences;
    private readonly LauncherUpdateService updateService;
    private readonly ApplicationLog log;
    private readonly CompatibilityScanService compatibilityService = new();
    private ScanReport? latestCompatibility;
    private CancellationTokenSource? compatibilityCancellation;
    private readonly IGameLaunchService? gameLaunchServiceOverride;
    private readonly SemaphoreSlim launchGate = new(1, 1);
    private SongsOfSyxEnvironment environment = null!;
    private ScanReport? scan;
    private ProfileEditorSession? editor;
    private ResolvedProfile? resolved;
    private DependencyGraphResult? graph;
    private OrderSuggestion? orderSuggestion;
    private IReadOnlyList<Conflict> conflicts = [];
    private string? savedProfileText;
    private string searchText = "";
    private string filter = "All";
    private string status = "Starting…";
    private bool isBusy;
    private double progress;
    private ManagerProfile? selectedProfile;
    private CancellationTokenSource? refreshCancellation;
    private (ApplyPreview Preview, ManagerProfile Profile, IReadOnlyList<Conflict> Findings)? pendingApply;

    public MainWindowViewModel(string? storageOverride = null, IGameLaunchService? gameLaunchServiceOverride = null, IUpdateReleaseClient? updateClient = null)
    {
        storage = ManagerStoragePaths.Resolve(storageOverride);
        repository = new(storage);
        updatePreferences = new(storage);
        updateService = new(updateClient);
        log = new(storage);
        this.gameLaunchServiceOverride = gameLaunchServiceOverride;
        log.Write("INFO", "application-start", $"version={BuildInfo.Version}");
    }

    public ObservableCollection<ManagerProfile> Profiles { get; } = [];
    public IReadOnlyList<ModRowViewModel> Rows { get; private set; } = [];
    public IReadOnlyList<ModRowViewModel> VisibleRows { get; private set; } = [];
    public IReadOnlyList<Conflict> Conflicts => conflicts;
    public CompatibilityAnalysisDetails? CompatibilityAnalysis => latestCompatibility?.Analysis;
    public IReadOnlyList<ProfileOrderRule> OrderRules => CurrentProfile?.OrderRules ?? [];
    public AdvancedOrderProposal? AdvancedProposal => CompatibilityAnalysis?.ProposedOrder;
    public IReadOnlyList<ConfigurationBackup> Backups => new ConfigurationBackupStore(storage.Backups).List();
    public ManagerStoragePaths StoragePaths => storage;
    public SongsOfSyxEnvironment Environment => environment;
    public ManagerProfile? CurrentProfile => editor?.Current;
    public ResolvedProfile? ResolvedProfile => resolved;
    public IReadOnlyList<ManagerProfileEntry> RemovedProfileEntries => CurrentProfile?.RemovedMods ?? [];
    public IReadOnlyList<ModInstallation> Installations => scan?.Mods ?? [];
    public string VersionText => $"release {BuildInfo.Version}";
    public string BuildId => BuildInfo.BuildId;
    public string PriorityHelp => ModPriorityOrder.UserFacingRule;
    public string LaunchExplanation => "Launch Songs of Syx through the verified direct-game route, apply this profile before launching, or open the official launcher. ChoirLauncher never changes the official mod state without a separate preview and confirmation.";
    public bool LaunchEnabled => true;
    public bool CanUndo => editor?.CanUndo ?? false;
    public bool CanRedo => editor?.CanRedo ?? false;
    public IReadOnlyList<string> LastEditSelection => editor?.CurrentSelection ?? [];
    public bool IsDirty => editor is not null && savedProfileText != ManagerProfileRepository.Serialize(editor.Current);
    public int EnabledCount => CurrentProfile?.Mods.Count(x => x.Enabled) ?? 0;
    public int TotalCount => CurrentProfile?.Mods.Count ?? 0;
    public int BlockingConflictCount => conflicts.Count(x => x.Severity == Severity.Blocking);
    public int CompatibilityIssueCount => conflicts.Count(IsCompatibilityIssue);
    public int CompatibilityNoteCount => conflicts.Count(x => !IsCompatibilityIssue(x));

    public ManagerProfile? SelectedProfile
    {
        get => selectedProfile;
        set { if (Set(ref selectedProfile, value) && value is not null) SelectProfile(value); }
    }

    public string SearchText
    {
        get => searchText;
        set { if (Set(ref searchText, value)) ApplyFilter(); }
    }

    public string Filter
    {
        get => filter;
        set { if (Set(ref filter, value)) ApplyFilter(); }
    }

    public string Status { get => status; private set => Set(ref status, value); }
    public bool IsBusy
    {
        get => isBusy;
        private set { if (Set(ref isBusy, value)) Raise(nameof(LaunchEnabled)); }
    }
    public double Progress { get => progress; private set => Set(ref progress, value); }

    public async Task InitializeAsync() => await RefreshInstallationsAsync(true);

    public SongsOfSyxEnvironment DiscoverEnvironment() => SongsOfSyxEnvironmentLocator.Locate(storage);

    public GameLocationPreference? LoadGameLocationPreference() => new GameLocationPreferencesStore(storage).Load();

    public GameLocationDetection AutoDetectGameLocation()
    {
        var detection = SongsOfSyxEnvironmentLocator.AutoDetectGameLocation();
        foreach (var diagnostic in detection.Diagnostics)
            log.Write("WARN", "game-location-auto-detect", diagnostic);
        return detection;
    }

    public LauncherUpdatePreferences LoadUpdatePreferences() => updatePreferences.Load();

    public void SaveUpdatePreferences(LauncherUpdatePreferences preferences)
    {
        updatePreferences.Save(preferences);
        log.Write("INFO", "update-preferences-saved", $"channel={preferences.Channel} startup={preferences.CheckOnStartup}");
    }

    public bool ShouldCheckForUpdatesOnStartup(DateTimeOffset now) => LauncherUpdateService.ShouldCheckOnStartup(updatePreferences.Load(), now);

    public async Task<LauncherUpdateCheckResult> CheckForUpdatesAsync(bool force, CancellationToken token = default)
    {
        var preferences = updatePreferences.Load();
        var previousStatus = Status;
        Status = force ? "Checking GitHub Releases for ChoirLauncher updates..." : "Checking for ChoirLauncher updates...";
        var result = await updateService.CheckAsync(preferences, force, DateTimeOffset.UtcNow, token);
        updatePreferences.Save(result.Preferences);
        if (force || result.ShouldNotify || result.Status == LauncherUpdateStatus.Failed)
            Status = result.Message;
        else
            Status = previousStatus;
        log.Write(result.Status == LauncherUpdateStatus.Failed ? "WARN" : "INFO", "update-check",
            $"status={result.Status} channel={result.Channel} candidate={result.Candidate?.Version ?? "none"} package={result.Candidate?.Package?.FileName ?? "none"}");
        return result;
    }

    public void SaveGameLocation(string gameRoot, string selectionSource)
    {
        new GameLocationPreferencesStore(storage).Save(gameRoot, selectionSource);
        log.Write("INFO", "game-location-saved", $"source={selectionSource} root={gameRoot}");
    }

    public LauncherGameOptions LoadLauncherOptions() => LauncherOptionsService.Load(RequireEnvironment().LauncherSettingsPath);
    public LauncherOptionsPreview CreateLauncherOptionsPreview(LauncherGameOptions proposed)
        => LauncherOptionsService.CreatePreview(RequireEnvironment().LauncherSettingsPath, proposed);
    public IReadOnlyList<GameLanguage> DiscoverGameLanguages() => GameLanguageCatalog.Discover(RequireEnvironment().GameRoot);
    public GameLauncherText LoadGameLauncherText(string languageCode) => GameLanguageCatalog.LoadText(RequireEnvironment().GameRoot, languageCode);
    public GameInstallationInfo DiscoverGameInfo() => GameInstallationInfoService.Discover(RequireEnvironment());

    public async Task<ApplyResult> ApplyLauncherOptionsAsync(LauncherOptionsPreview preview, CancellationToken token = default)
    {
        var writer = new LauncherOptionsWriter(new ProductionConfigurationWriteGuard(), new SongsOfSyxProcessInspector(RequireEnvironment().GameRoot),
            new NamedMutexApplyLockFactory(), new ConfigurationBackupStore(storage.Backups));
        var result = await writer.ApplyAsync(preview, token);
        Status = result.Success ? "Game launcher settings applied and verified." : string.Join(" ", result.Diagnostics);
        log.Write(result.Success ? "INFO" : "ERROR", "launcher-settings-apply",
            $"success={result.Success} changes={preview.Changes.Count} backup={result.BackupId ?? "none"} hash={result.FinalSha256 ?? "none"} diagnostics={string.Join(" | ", result.Diagnostics)}");
        return result;
    }

    public async Task RefreshInstallationsAsync(bool initial = false)
    {
        if (IsBusy)
        {
            Status = "Refresh skipped: launcher busy.";
            return;
        }
        using var operation = new CancellationTokenSource();
        refreshCancellation = operation;
        var token = refreshCancellation.Token;
        var automaticallyAdded = 0;
        IsBusy = true; Progress = 0.05; Status = "Discovering Songs of Syx environment…";
        try
        {
            environment = SongsOfSyxEnvironmentLocator.Locate(storage);
            foreach (var diagnostic in environment.Diagnostics)
                log.Write("WARN", "environment-discovery", diagnostic);
            if (!File.Exists(environment.LauncherSettingsPath)) throw new FileNotFoundException("Official LauncherSettings.txt was not found.", environment.LauncherSettingsPath);
            var game = SongsOfSyxGameArtifactInspector.Inspect(environment.GameJarPath);
            var targetMajor = game.Version?.Major ?? BuildInfo.TargetGameMajor;
            var targetVersion = game.Version?.Display ?? BuildInfo.TargetGameVersion;
            log.Write(game.StructurallyValid ? "INFO" : "WARN", "game-build",
                $"version={game.Version?.Display ?? "unknown"} known={game.KnownBuild} structural={game.StructurallyValid} jarHash={game.JarSha256 ?? "unavailable"} diagnostics={string.Join(" | ", game.Diagnostics)}");
            Progress = 0.15; Status = "Scanning local and Workshop mods…";
            var scanProgress = new Progress<double>(value => Progress = 0.15 + Math.Clamp(value, 0, 1) * 0.6);
            scan = await Task.Run(() => new ModScanner().Scan(new(environment.LocalModsRoot, environment.WorkshopModsRoot ?? Path.Combine(storage.Root, "missing-workshop"),
                environment.LauncherSettingsPath, environment.GameJarPath, targetMajor, targetVersion), token, scanProgress), token);
            Progress = 0.8; Status = "Resolving profiles and conflicts…";
            if (initial)
            {
                Profiles.Clear();
                var loadedProfiles = repository.LoadAll();
                DefaultProfilePolicy.Ensure(repository, loadedProfiles, scan);
                var reconciliations = ReconcileStoredProfiles();
                automaticallyAdded = reconciliations.Sum(x => x.AddedEntries.Count);
                var defaultProfile = reconciliations.Select(x => x.Profile).First(DefaultProfilePolicy.IsDefault);
                Profiles.Add(defaultProfile);
                foreach (var profile in reconciliations.Select(x => x.Profile).Where(profile => !DefaultProfilePolicy.IsDefault(profile))) Profiles.Add(profile);
                var preferred = new DesktopPreferencesStore(storage).Load().LastProfileId;
                SelectedProfile = Profiles.FirstOrDefault(x => x.ProfileId == preferred) ?? defaultProfile;
            }
            else if (editor is not null)
            {
                var wasDirty = IsDirty;
                var activeProfileId = editor.Current.ProfileId;
                var reconciliations = ReconcileStoredProfiles();
                automaticallyAdded = reconciliations.Sum(x => x.AddedEntries.Count);
                for (var index = 0; index < Profiles.Count; index++)
                {
                    if (Profiles[index].ProfileId == activeProfileId) continue;
                    var updated = reconciliations.FirstOrDefault(x => x.Profile.ProfileId == Profiles[index].ProfileId)?.Profile;
                    if (updated is not null) Profiles[index] = updated;
                }
                var storedActive = reconciliations.FirstOrDefault(x => x.Profile.ProfileId == activeProfileId);
                if (storedActive is not null)
                {
                    if (wasDirty)
                    {
                        var inMemory = ProfileInventoryReconciler.Reconcile(editor.Current, scan.Mods);
                        editor.Append(inMemory.AddedEntries, "Automatically add newly installed mods");
                    }
                    else editor = new(storedActive.Profile);
                    savedProfileText = ManagerProfileRepository.Serialize(storedActive.Profile);
                }
                Recompute();
            }
            Progress = 1;
            UpdateReadyStatus(automaticallyAdded);
            log.Write("INFO", "scan-complete", $"installations={scan.Mods.Count} enabled={EnabledCount} profile={CurrentProfile?.ProfileId} automaticallyAdded={automaticallyAdded}");
        }
        catch (OperationCanceledException) { Status = "Refresh cancelled."; log.Write("INFO", "scan-cancelled", "user cancellation"); }
        catch (Exception ex) { Status = "Refresh failed: " + ex.Message; log.Write("ERROR", "scan-failed", ex.Message); }
        finally { refreshCancellation = null; IsBusy = false; Progress = 0; }
    }

    public void CancelRefresh()
    {
        refreshCancellation?.Cancel();
        compatibilityCancellation?.Cancel();
    }

    public async Task CheckConflictsAsync(CompatibilityScanMode mode, bool force = false)
    {
        if (IsBusy || scan is null || editor is null || resolved is null) return;
        var profile = editor.Current;
        var inventory = scan with { Mods = EffectiveInstallations(), EnabledOrder = resolved.EffectiveOfficialOrder };
        var gameJar = environment.GameJarPath;
        using var operation = new CancellationTokenSource();
        compatibilityCancellation = operation;
        IsBusy = true;
        Status = "Starting compatibility scan...";
        try
        {
            var progress = new Progress<CompatibilityScanProgress>(value =>
            {
                if (compatibilityCancellation != operation || operation.IsCancellationRequested) return;
                Progress = value.Fraction;
                Status = value.FindingsSoFar is { } count ? $"{value.Stage} ({count} findings so far)" : value.Stage;
            });
            var result = await Task.Run(() => compatibilityService.Scan(inventory, gameJar, mode, force, progress, operation.Token, profile.OrderRules),
                operation.Token);
            if (operation.IsCancellationRequested || !ReferenceEquals(profile, editor.Current))
            {
                Status = operation.IsCancellationRequested ? "Compatibility scan cancelled." :
                    "The profile changed during the scan. Run it again for the current profile.";
                return;
            }

            latestCompatibility = result;
            conflicts = result.Conflicts;
            graph = result.DependencyGraph;
            RebuildRows();
            Raise(nameof(CompatibilityAnalysis));
            Status = $"{(mode == CompatibilityScanMode.Deep ? "Deep" : "Standard")} scan complete. " +
                $"{CompatibilityIssueCount} issue(s), {CompatibilityNoteCount} note(s), {BlockingConflictCount} blocking.";
            log.Write("INFO", "compatibility-scan-complete",
                $"mode={mode} force={force} enabled={EnabledCount} findings={result.Conflicts.Count} proposedMoves={result.Analysis?.ProposedOrder?.Moves.Count ?? 0}");
        }
        catch (OperationCanceledException) { Status = "Compatibility scan cancelled."; }
        catch (Exception ex)
        {
            log.Write("ERROR", "compatibility-scan-failed", ex.ToString());
            Status = "Compatibility scan failed. See the launcher log for details.";
        }
        finally
        {
            compatibilityCancellation = null;
            IsBusy = false;
            Progress = 0;
        }
    }

    public IReadOnlyList<SuggestedOrderChange> PreviewAdvancedOrder(AdvancedOrderProposal proposal)
    {
        var entries = AdvancedEntryOrder(proposal);
        if (entries is null) return [];
        var profile = RequireProfile();
        var clone = new ProfileEditorSession(profile);
        clone.ApplySuggestedEntryOrder(entries);
        var positions = clone.Current.Mods.Select((entry, index) => (entry.EntryId, index))
            .ToDictionary(x => x.EntryId, x => x.index, StringComparer.Ordinal);
        var reasons = proposal.Moves.ToDictionary(x => x.InstallationId, StringComparer.Ordinal);
        return resolved!.Entries.Select((item, index) =>
            new SuggestedOrderChange(item.Entry.EntryId, item.Installation?.Metadata.Name ?? item.Entry.LogicalModId,
                item.Installation?.LogicalModId ?? item.Entry.LogicalModId, index, positions[item.Entry.EntryId],
                item.Installation is { } mod && reasons.TryGetValue(mod.InstallationId, out var move)
                    ? move.Reason : "Shifted with the enabled order."))
            .Where(x => x.OldPosition != x.NewPosition).ToArray();
    }

    public void SetOrderRules(IReadOnlyList<ProfileOrderRule> rules)
    {
        CompatibilityScanService.ValidateOrderRules(EffectiveInstallations(), rules);
        if (editor?.SetOrderRules(rules) != true) return;
        AfterEdit();
        Status = "Profile ordering rules updated. Run Deep Scan to preview their effect.";
    }

    public bool AcceptAdvancedOrder(AdvancedOrderProposal proposal)
    {
        if (!proposal.CanApply || AdvancedEntryOrder(proposal) is not { } entries ||
            editor?.ApplySuggestedEntryOrder(entries) != true) return false;
        AfterEdit();
        Status = "Advanced order applied to the profile. Save to keep the changes.";
        return true;
    }

    private IReadOnlyList<string>? AdvancedEntryOrder(AdvancedOrderProposal proposal)
    {
        if (!ReferenceEquals(proposal, AdvancedProposal) || resolved is null) return null;
        var enabled = resolved.Entries.Where(x => x.Entry.Enabled).ToArray();
        if (enabled.Any(x => x.Status != ProfileResolutionStatus.Resolved)) return null;
        var groups = enabled.GroupBy(x => x.Installation!.InstallationId, StringComparer.Ordinal).ToArray();
        if (groups.Any(x => x.Count() != 1) || groups.Length != proposal.ProposedLowToHigh.Count) return null;
        var byId = groups.ToDictionary(x => x.Key, x => x.Single().Entry.EntryId, StringComparer.Ordinal);
        return proposal.ProposedLowToHigh.All(byId.ContainsKey) ? proposal.ProposedLowToHigh.Select(x => byId[x]).ToArray() : null;
    }

    public string ExportCompatibilityReport(string path)
    {
        var report = CreateCurrentCompatibilityReport();
        var hash = CompatibilityReportWriter.Write(path, report);
        Status = $"Compatibility report exported: {Path.GetFileName(path)}";
        log.Write("INFO", "compatibility-report-exported",
            $"profile={CurrentProfile?.ProfileId ?? "none"} format={CompatibilityReportWriter.FormatFromPath(path)} sha256={hash}");
        return hash;
    }

    public ManagerProfile CreateFromOfficial(string id, string name)
    {
        EnsureScan();
        return AddAndSelect(ProfileFactory.FromOfficialOrder(id, name, scan!, ReadOfficialSettings().EnabledMods));
    }

    public ManagerProfile CreateFromAll(string id, string name, bool preserveEnabled) { EnsureScan(); return AddAndSelect(ProfileFactory.FromAllInstalled(id, name, scan!, preserveEnabled)); }
    public ManagerProfile CreateEmpty(string id, string name) => AddAndSelect(ProfileFactory.Empty(id, name, scan?.TargetGameVersion ?? BuildInfo.TargetGameVersion));
    public ManagerProfile DuplicateCurrent(string id, string name) => AddAndSelect(ProfileFactory.Duplicate(RequireProfile(), id, name));

    public void DeleteCurrent()
    {
        var profile = RequireProfile();
        if (DefaultProfilePolicy.IsDefault(profile))
            throw new InvalidOperationException("The Default profile is permanent. Duplicate it to create a disposable profile.");
        repository.Delete(profile.ProfileId);
        Profiles.Remove(Profiles.First(x => x.ProfileId == profile.ProfileId));
        SelectedProfile = Profiles.FirstOrDefault(DefaultProfilePolicy.IsDefault) ?? Profiles.First();
    }

    public void RenameCurrent(string name)
    {
        if (DefaultProfilePolicy.IsDefault(CurrentProfile))
            throw new InvalidOperationException("The permanent Default profile cannot be renamed. Duplicate it to create a named profile.");
        if (editor?.Rename(name) == true) AfterEdit();
    }
    public void SaveCurrent()
    {
        var profile = RequireProfile();
        repository.Save(profile);
        savedProfileText = ManagerProfileRepository.Serialize(profile);
        ReplaceProfileInList(profile);
        RaiseState(); Status = $"Saved profile “{profile.DisplayName}”.";
    }

    public string ExportCurrent(string path) => repository.Export(RequireProfile(), path);
    public ManagerProfile Import(string path)
    {
        return AddImportedAsNew(LoadProfileImport(path));
    }

    public ManagerProfile LoadProfileImport(string path) => repository.Import(path);

    public ManagerProfile LoadLauncherSettingsImport(string path, string profileId, string displayName)
    {
        EnsureScan();
        return LauncherSettingsProfileImporter.ImportFile(path, profileId, displayName, scan!);
    }

    public ManagerProfile AddImportedAsNew(ManagerProfile imported)
    {
        ManagerProfileValidator.Validate(imported);
        var uniqueId = UniqueProfileId(imported.ProfileId);
        if (uniqueId != imported.ProfileId) imported = imported with { ProfileId = uniqueId };
        return AddAndSelect(imported);
    }

    public ManagerProfile ReplaceCurrentWithImport(ManagerProfile imported, string description)
    {
        ManagerProfileValidator.Validate(imported);
        if (editor?.ReplaceContents(imported, description) == true) AfterEdit();
        Status = $"Imported profile contents into '{RequireProfile().DisplayName}'. Review and save the profile.";
        return RequireProfile();
    }

    public void Toggle(IReadOnlyCollection<string> ids) { if (editor?.ToggleEnabled(ids) == true) AfterEdit(); }
    public void SetEnabled(IReadOnlyCollection<string> ids, bool enabled) { if (editor?.SetEnabled(ids, enabled, enabled ? "Enable selection" : "Disable selection") == true) AfterEdit(); }
    public void MoveToPriority(string entryId, string? text)
    {
        if (!ModPriorityOrder.TryParsePosition(text, TotalCount, out var position))
        {
            Status = $"Enter a whole-number priority from 1 to {TotalCount}.";
            return;
        }

        Reorder(() => editor?.MoveToPosition(entryId, position) == true);
    }

    public void MoveBefore(IReadOnlyCollection<string> ids, string target) =>
        Reorder(() => editor?.MoveBefore(ids, target) == true);
    public void MoveAfter(IReadOnlyCollection<string> ids, string target) =>
        Reorder(() => editor?.MoveAfter(ids, target) == true);
    public void MoveUp(IReadOnlyCollection<string> ids) => Reorder(() => editor?.MoveUp(ids) == true);
    public void MoveDown(IReadOnlyCollection<string> ids) => Reorder(() => editor?.MoveDown(ids) == true);
    public void MoveTop(IReadOnlyCollection<string> ids) => Reorder(() => editor?.MoveToTop(ids) == true);
    public void MoveBottom(IReadOnlyCollection<string> ids) => Reorder(() => editor?.MoveToBottom(ids) == true);
    public void Remove(IReadOnlyCollection<string> ids) { if (editor?.Remove(ids) == true) AfterEdit(); }
    public void RestoreRemoved(IReadOnlyCollection<string> ids) { if (editor?.RestoreRemoved(ids) == true) AfterEdit(); }
    public void Relink(string entryId, ModInstallation installation) { if (editor?.Relink(entryId, installation) == true) AfterEdit(); }
    public void SetNotes(string entryId, string? notes) { if (editor?.SetNotes(entryId, notes) == true) AfterEdit(); }
    public void Undo() { if (editor?.Undo() == true) AfterEdit(); }
    public void Redo() { if (editor?.Redo() == true) AfterEdit(); }

    public DependencyChangePlan PlanStateChange(IReadOnlyCollection<string> ids, bool enabling)
    {
        var plan = ProfileDependencyPlanner.Plan(resolved ?? throw new InvalidOperationException("Profile is not resolved."), ids, enabling);
        return new(plan.RequiredEntryIds, plan.DependentEntryIds);
    }

    public IReadOnlyList<SuggestedOrderChange> PreviewSuggestedOrder()
    {
        if (orderSuggestion is null || resolved is null) return [];
        var profile = RequireProfile();
        var clone = new ProfileEditorSession(profile);
        clone.ApplySuggestedEntryOrder(SuggestedEntryOrder());
        var proposedPositions = clone.Current.Mods.Select((entry, index) => (entry.EntryId, index))
            .ToDictionary(x => x.EntryId, x => x.index, StringComparer.Ordinal);
        var resolutionByEntry = resolved.Entries.ToDictionary(x => x.Entry.EntryId, StringComparer.Ordinal);

        return profile.Mods.Select((entry, index) =>
            {
                var resolution = resolutionByEntry[entry.EntryId];
                var logicalModId = resolution.Installation?.LogicalModId ?? entry.LogicalModId;
                var displayName = resolution.Installation?.Metadata.Name ?? entry.LogicalModId;
                return new SuggestedOrderChange(entry.EntryId, displayName, logicalModId, index,
                    proposedPositions[entry.EntryId], OrderReason(logicalModId));
            })
            .Where(x => x.OldPosition != x.NewPosition)
            .ToArray();
    }

    public IReadOnlyList<string> SkippedOrderConstraints => orderSuggestion?.SkippedConstraints ?? [];

    public void AcceptSuggestedOrder()
    {
        if (orderSuggestion is not null && editor?.ApplySuggestedEntryOrder(SuggestedEntryOrder()) == true)
            AfterEdit();
    }

    public OfficialStateComparison CompareOfficial()
    {
        return OfficialStateComparer.Compare(resolved ?? throw new InvalidOperationException("Profile is not resolved."), ReadOfficialSettings(), scan?.Mods ?? []);
    }

    public ManagerProfile ReplaceCurrentWithOfficial()
    {
        EnsureScan();
        var current = RequireProfile();
        var official = ProfileFactory.FromOfficialOrder(current.ProfileId, current.DisplayName, scan!, ReadOfficialSettings().EnabledMods);
        if (editor?.ReplaceMods(official.Mods, "Replace current profile with official state") == true) AfterEdit();
        return RequireProfile();
    }

    public int MergeNewlyDiscoveredMods()
    {
        EnsureScan();
        var reconciliation = ProfileInventoryReconciler.Reconcile(RequireProfile(), scan!.Mods);
        if (editor?.Append(reconciliation.AddedEntries, "Merge newly discovered mods") == true) AfterEdit();
        return reconciliation.AddedEntries.Count;
    }

    private LauncherSettingsDocument ReadOfficialSettings() =>
        LauncherSettingsDocument.Parse(File.ReadAllText(RequireEnvironment().LauncherSettingsPath));

    public ApplyPreview CreateApplyPreview()
    {
        var profile = RequireProfile();
        var preview = ApplyPreviewService.Create(environment.LauncherSettingsPath,
            resolved ?? throw new InvalidOperationException("Profile is not resolved."), conflicts, storage.Backups);
        pendingApply = (preview, profile, conflicts);
        return preview;
    }
    public string CreateCompatibilityWarning(ApplyPreview preview) => CompatibilityWarningFormatter.Format(preview.CompatibilityFindings, scan?.Mods ?? []);

    public async Task<ApplyResult> ApplyAsync(ApplyPreview preview, string? acknowledgement, CancellationToken token = default)
    {
        if (pendingApply is not { } pending || !ReferenceEquals(preview, pending.Preview) ||
            !ReferenceEquals(CurrentProfile, pending.Profile) || !ReferenceEquals(conflicts, pending.Findings))
            return new(false, false, false, null, null, ["The active profile or findings changed after preview. Preview again."]);
        pendingApply = null;
        var writer = CreateWriter();
        var result = await writer.ApplyAsync(preview, acknowledgement, token);
        if (result.Success && result.BackupId is not null && result.FinalSha256 is not null &&
            ReferenceEquals(CurrentProfile, pending.Profile))
        {
            var appliedUtc = DateTimeOffset.UtcNow;
            var warnings = pending.Profile.AcknowledgedWarnings;
            if (preview.RequiresCompatibilityAcknowledgement && acknowledgement == preview.ConflictSignature)
                warnings = warnings.Append(new(preview.ConflictSignature, appliedUtc,
                    $"Accepted {preview.CompatibilityFindings.Count} compatibility warning(s).")).ToArray();
            var updated = pending.Profile with
            {
                AcknowledgedWarnings = warnings,
                LastSuccessfulApplication = new(appliedUtc, result.FinalSha256, result.BackupId, BuildInfo.BuildId),
                ModifiedUtc = appliedUtc
            };
            editor = new(updated);
            resolved = resolved! with { Profile = updated };
            SaveCurrent();
        }
        Status = !result.Success
            ? string.Join(" ", result.Diagnostics)
            : ReferenceEquals(CurrentProfile, pending.Profile) || result.BackupId is null || result.FinalSha256 is null
                ? "Profile applied and verified."
                : "Profile applied and verified, but it was edited during the apply, so the apply record was not saved. Apply again to record it.";
        log.Write(result.Success ? "INFO" : "ERROR", "apply", $"success={result.Success} profile={preview.ProfileId} backup={result.BackupId ?? "none"} hash={result.FinalSha256 ?? "none"} diagnostics={string.Join(" | ", result.Diagnostics)}");
        return result;
    }

    public async Task<GameLaunchResult> LaunchAsync(GameLaunchRoute route, bool recordProfile, CancellationToken token = default)
    {
        if (!await launchGate.WaitAsync(0, token))
            return new(false, route, null, null, null, ["A Songs of Syx launch request is already in progress."]);
        try
        {
            IsBusy = true;
            Status = route == GameLaunchRoute.DirectGame ? "Verifying and launching Songs of Syx…" : "Verifying and opening the official launcher…";
            var currentEnvironment = RequireEnvironment();
            var profileAtStart = CurrentProfile;
            var service = gameLaunchServiceOverride ?? new GameLaunchService(
                new SongsOfSyxGameLaunchTargetResolver(),
                new SongsOfSyxProcessInspector(currentEnvironment.GameRoot),
                new NamedMutexApplyLockFactory(),
                new PlatformGameProcessStarter(),
                new JavaAgentLaunchCoordinator(new JavaAgentTrustStore(storage)),
                new SongsOfSyxAssetCacheInvalidator());
            var result = await Task.Run(() => service.Launch(currentEnvironment, route), token);
            if (result.Success && recordProfile && profileAtStart is not null && ReferenceEquals(CurrentProfile, profileAtStart))
            {
                var launchedUtc = DateTimeOffset.UtcNow;
                var updated = profileAtStart with { LastSuccessfulLaunchUtc = launchedUtc, ModifiedUtc = launchedUtc };
                editor = new(updated);
                resolved = resolved! with { Profile = updated };
                SaveCurrent();
            }
            Status = result.Success
                ? $"Started {result.Target?.DisplayName ?? "Songs of Syx"} (process {result.ProcessId})."
                : "Launch blocked: " + string.Join(" ", result.Diagnostics);
            log.Write(result.Success ? "INFO" : "ERROR", "game-launch",
                $"success={result.Success} route={route} process={result.ProcessId?.ToString() ?? "none"} gameVersion={result.Target?.GameVersion ?? "unknown"} knownGameBuild={result.Target?.KnownGameBuild.ToString() ?? "unknown"} knownExecutable={result.Target?.KnownExecutable.ToString() ?? "unknown"} settingsHash={result.ConfigurationSha256 ?? "none"} jarHash={result.Target?.GameJarSha256 ?? "none"} executableHash={result.Target?.ExecutableSha256 ?? "none"} diagnostics={string.Join(" | ", result.Diagnostics)}");
            return result;
        }
        finally
        {
            IsBusy = false;
            launchGate.Release();
            Raise(nameof(LaunchEnabled));
        }
    }

    public void TrustJavaAgent(JavaAgentLaunchEntry entry, string reason)
    {
        new JavaAgentTrustStore(storage).Record(entry.TrustKey, JavaAgentTrustDecision.Approved, reason);
        log.Write("WARN", "java-agent-trusted", $"mod={entry.DisplayName} relativePath={entry.JarRelativePath} sha256={entry.JarSha256} premain={entry.PremainClass}");
    }

    public async Task<ApplyResult> RestoreAsync(ConfigurationBackup backup, CancellationToken token = default)
    {
        var result = await CreateWriter().RestoreAsync(environment.LauncherSettingsPath, backup, token);
        Status = result.Success ? "Backup restored and verified." : string.Join(" ", result.Diagnostics);
        log.Write(result.Success ? "INFO" : "ERROR", "restore", $"success={result.Success} backup={backup.Metadata.BackupId} hash={result.FinalSha256 ?? "none"}");
        return result;
    }

    public void DeleteBackup(ConfigurationBackup backup) => new ConfigurationBackupStore(storage.Backups).Delete(backup);

    private OfficialConfigurationWriter CreateWriter() => new(new ProductionConfigurationWriteGuard(), new SongsOfSyxProcessInspector(environment.GameRoot), new NamedMutexApplyLockFactory(), new ConfigurationBackupStore(storage.Backups));

    private ManagerProfile AddAndSelect(ManagerProfile profile)
    {
        repository.Save(profile); Profiles.Add(profile); SelectedProfile = profile; return profile;
    }

    private string UniqueProfileId(string requestedId)
    {
        if (!Profiles.Any(x => x.ProfileId == requestedId)) return requestedId;
        var prefix = requestedId + "-imported-" + DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmss");
        var candidate = prefix;
        for (var suffix = 2; Profiles.Any(x => x.ProfileId == candidate); suffix++) candidate = prefix + "-" + suffix;
        return candidate;
    }

    private void SelectProfile(ManagerProfile profile)
    {
        var latest = repository.Load(profile.ProfileId);
        var additions = 0;
        if (scan is not null)
        {
            var reconciliation = ProfileInventoryReconciler.Reconcile(latest, scan.Mods);
            latest = reconciliation.Profile;
            additions = reconciliation.AddedEntries.Count;
            if (additions > 0) repository.Save(latest);
        }
        editor = new(latest);
        savedProfileText = ManagerProfileRepository.Serialize(latest);
        Recompute();
        if (!IsBusy) UpdateReadyStatus(additions);
    }

    private void UpdateReadyStatus(int additions)
    {
        if (scan is null) return;
        Status = $"Ready — {scan.Mods.Count} installations, {EnabledCount} enabled.";
        if (additions > 0)
            Status += $" Added {additions} new profile entr{(additions == 1 ? "y" : "ies")}.";
    }

    private IReadOnlyList<ProfileInventoryReconciliation> ReconcileStoredProfiles()
    {
        EnsureScan();
        var reconciliations = repository.LoadAll().Select(profile => ProfileInventoryReconciler.Reconcile(profile, scan!.Mods)).ToArray();
        foreach (var reconciliation in reconciliations.Where(x => x.AddedEntries.Count > 0)) repository.Save(reconciliation.Profile);
        return reconciliations;
    }

    private void Reorder(Func<bool> move)
    {
        var before = DependencyGraphResolver.InvertedRequirements(EffectiveInstallations()).Select(x => x.Explanation).ToHashSet(StringComparer.Ordinal);
        if (!move()) return;
        AfterEdit();
        var introduced = DependencyGraphResolver.InvertedRequirements(EffectiveInstallations()).Select(x => x.Explanation).Where(x => !before.Contains(x)).ToArray();
        Status = introduced.Length == 0
            ? "Mod priority updated."
            : $"Load-order warning: {introduced[0]}" + (introduced.Length > 1 ? $" ({introduced.Length - 1} more)" : "");
    }

    private void AfterEdit() { Recompute(); RaiseState(); }

    private void Recompute()
    {
        if (scan is null || editor is null) return;
        latestCompatibility = null;
        resolved = ProfileResolver.Resolve(editor.Current, scan.Mods);
        var effective = EffectiveInstallations();
        var enabled = effective.Where(x => x.Enabled).ToArray();
        graph = DependencyGraphResolver.Resolve(enabled);
        conflicts = ConflictAnalyzer.Analyze(effective, resolved.EffectiveOfficialOrder, BuildInfo.TargetGameMajor, scan.VanillaContent);
        orderSuggestion = OrderSuggester.Suggest(effective, resolved.EffectiveOfficialOrder, conflicts);
        RebuildRows();
        Raise(nameof(CompatibilityAnalysis));
    }

    private void RebuildRows()
    {
        if (resolved is null || graph is null) return;
        var severityByInstallation = conflicts.SelectMany(conflict => conflict.InvolvedMods.Select(id => (id, conflict.Severity)))
            .GroupBy(x => x.id, StringComparer.Ordinal).ToDictionary(x => x.Key, x => (Severity?)x.Min(item => item.Severity), StringComparer.Ordinal);
        var rows = new List<ModRowViewModel>(resolved.Entries.Count);
        for (var index = 0; index < resolved.Entries.Count; index++)
        {
            var item = resolved.Entries[index];
            var installationId = item.Installation?.InstallationId;
            var severity = severityByInstallation.GetValueOrDefault(installationId ?? item.Entry.InstallationIdHint ?? item.Entry.EntryId);
            var logicalModId = item.Installation?.LogicalModId ?? item.Entry.LogicalModId;
            var dependency = graph.Blockers.TryGetValue(logicalModId, out var blockers) ? string.Join("; ", blockers) : "OK";
            rows.Add(new() { EntryId = item.Entry.EntryId, Position = index, Entry = item.Entry, Resolution = item, HighestSeverity = severity, DependencyStatus = dependency, Enabled = item.Entry.Enabled });
        }
        Rows = rows;
        ApplyFilter();
        RaiseState();
    }

    private ModInstallation[] EffectiveInstallations()
    {
        if (resolved is null) return [];
        var enabledPriority = 0;
        return resolved.Entries.Where(x => x.Status == ProfileResolutionStatus.Resolved)
            .Select(x => x.Installation! with
            {
                Enabled = x.Entry.Enabled,
                Priority = x.Entry.Enabled ? enabledPriority++ : null
            })
            .ToArray();
    }

    private ScanReport CreateCurrentCompatibilityReport()
    {
        EnsureScan();
        if (latestCompatibility is not null) return latestCompatibility;
        if (resolved is null || graph is null) Recompute();
        var effective = EffectiveInstallations();
        var order = resolved?.EffectiveOfficialOrder ?? [];
        var currentGraph = graph ?? DependencyGraphResolver.Resolve(effective.Where(x => x.Enabled).ToArray());
        return scan! with
        {
            EnabledOrder = order,
            Mods = effective,
            DependencyGraph = currentGraph,
            Conflicts = conflicts,
            SuggestedOrder = OrderSuggester.Suggest(effective, order, conflicts).FolderOrder,
            ScannedAtUtc = DateTimeOffset.UtcNow,
            Analysis = new(CompatibilityScanMode.Standard, CompatibilityScanService.ScannerVersion,
                ["Priority increases from the first to the last enabled profile entry."],
                ["This report uses the current installation inventory. Run Deep Scan for supported value and production analysis."], [], null)
        };
    }

    private string OrderReason(string logicalModId)
    {
        var reasons = orderSuggestion?.ReasonsByLogicalMod.GetValueOrDefault(logicalModId) ?? [];
        return reasons.Count == 0 ? "Stable conflict-aware order" : string.Join(" ", reasons);
    }

    private IReadOnlyList<string> SuggestedEntryOrder()
    {
        if (orderSuggestion is null || resolved is null) return [];

        var entryIdsByLogicalMod = resolved.Entries
            .Where(x => x.Entry.Enabled && x.Status == ProfileResolutionStatus.Resolved)
            .GroupBy(x => x.Installation!.LogicalModId, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => new Queue<string>(group.Select(x => x.Entry.EntryId)),
                StringComparer.Ordinal);
        var orderedEntryIds = new List<string>();
        foreach (var logicalModId in orderSuggestion.LogicalOrder)
        {
            if (entryIdsByLogicalMod.TryGetValue(logicalModId, out var entryIds) && entryIds.Count > 0)
                orderedEntryIds.Add(entryIds.Dequeue());
        }
        return orderedEntryIds;
    }

    private static bool IsCompatibilityIssue(Conflict conflict) =>
        conflict.Severity is Severity.Blocking or Severity.High or Severity.Medium;

    private void ApplyFilter()
    {
        var query = SearchText.Trim();
        IEnumerable<ModRowViewModel> source = Rows;
        if (query.Length > 0) source = source.Where(x => x.Name.Contains(query, StringComparison.OrdinalIgnoreCase) || x.LogicalId.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            x.Entry.SourceId.Contains(query, StringComparison.OrdinalIgnoreCase) || x.Author.Contains(query, StringComparison.OrdinalIgnoreCase));
        source = Filter switch
        {
            "Enabled" => source.Where(x => x.Enabled),
            "Disabled" => source.Where(x => !x.Enabled),
            "Local" => source.Where(x => x.Entry.Source == ModSourceType.Local),
            "Workshop" => source.Where(x => x.Entry.Source == ModSourceType.Workshop),
            "SyxForge" => source.Where(x => x.Declaration == "SyxForge"),
            "Choir" => source.Where(x => x.Declaration == "Choir"),
            "Legacy" => source.Where(x => x.Declaration == "Legacy"),
            "Missing" => source.Where(x => x.Resolution.Status == ProfileResolutionStatus.Missing),
            "Ambiguous" => source.Where(x => x.Resolution.Status == ProfileResolutionStatus.Ambiguous),
            "Issues" => source.Where(x => x.HighestSeverity is Severity.Blocking or Severity.High or Severity.Medium),
            "Incompatible" => source.Where(x => x.Compatibility != "V71"),
            _ => source
        };
        VisibleRows = source.ToArray();
        Raise(nameof(VisibleRows));
    }

    private void ReplaceProfileInList(ManagerProfile profile)
    {
        var index = Profiles.ToList().FindIndex(x => x.ProfileId == profile.ProfileId);
        if (index >= 0) Profiles[index] = profile;
        selectedProfile = profile; Raise(nameof(SelectedProfile));
    }

    private ManagerProfile RequireProfile() => editor?.Current ?? throw new InvalidOperationException("No active profile.");
    private void EnsureScan() { if (scan is null) throw new InvalidOperationException("Installation scan is not ready."); }
    private SongsOfSyxEnvironment RequireEnvironment() => environment ??= SongsOfSyxEnvironmentLocator.Locate(storage);
    private void RaiseState()
    {
        Raise(nameof(CurrentProfile)); Raise(nameof(RemovedProfileEntries)); Raise(nameof(CanUndo)); Raise(nameof(CanRedo)); Raise(nameof(IsDirty)); Raise(nameof(EnabledCount)); Raise(nameof(TotalCount)); Raise(nameof(BlockingConflictCount)); Raise(nameof(CompatibilityIssueCount)); Raise(nameof(CompatibilityNoteCount)); Raise(nameof(Conflicts));
    }
}

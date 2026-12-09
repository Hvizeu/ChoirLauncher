using System.Globalization;
using System.IO.Compression;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ChoirLauncher.Core;
using ChoirLauncher.Desktop;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(ChoirLauncher.Desktop.Tests.TestApplication))]

namespace ChoirLauncher.Desktop.Tests;

public static class TestApplication
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UseHeadless(new AvaloniaHeadlessPlatformOptions());
}

public sealed class ModListLifecycleTests
{
    [AvaloniaFact]
    public async Task PresenterClearsNullAndRendersExactlyOneVisualWithTheNewRow()
    {
        using var fixture = new Fixture();
        var (vm, window, list) = await fixture.OpenAsync();
        try
        {
            var first = vm.Rows[0];
            var second = vm.Rows[1];
            var old = new ContentPresenter
            {
                ContentTemplate = new FuncDataTemplate<ModRowViewModel>((row, _) => new TextBlock { Text = row!.Name }),
                Content = first
            };
            old.UpdateChild();
            Assert.Throws<NullReferenceException>(() =>
            {
                old.Content = null;
                old.UpdateChild();
            });

            var presenter = new ContentPresenter { ContentTemplate = list.ItemTemplate, Content = first };
            presenter.UpdateChild();
            var view = Assert.IsAssignableFrom<Control>(presenter.Child);
            Assert.Equal($"Drop target {first.Name}", AutomationProperties.GetName(view));
            presenter.Content = null;
            presenter.UpdateChild();
            view = Assert.IsAssignableFrom<Control>(presenter.Child);
            Assert.Null(AutomationProperties.GetName(view));
            Assert.All(view.GetVisualDescendants().OfType<TextBlock>().Where(x => x.Text != "\u2630"),
                label => Assert.True(string.IsNullOrEmpty(label.Text)));
            presenter.Content = second;
            presenter.UpdateChild();
            view = Assert.IsAssignableFrom<Control>(presenter.Child);
            Assert.Equal($"Drop target {second.Name}", AutomationProperties.GetName(view));
            Assert.Same(view, Assert.Single(presenter.GetVisualChildren()));
            Assert.Contains(view.GetVisualDescendants().OfType<TextBlock>(), x => x.Text == second.Version);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task FilterSearchScrollAndProfileSwitchShowOnlyTheCurrentRows()
    {
        using var fixture = new Fixture();
        var (vm, window, list) = await fixture.OpenAsync();
        try
        {
            Assert.Equal(126, vm.TotalCount);
            Assert.Equal(58, vm.EnabledCount);
            Assert.IsType<VirtualizingStackPanel>(list.ItemsPanelRoot);
            var filter = Find<ComboBox>(window, "Filter mods");
            var search = Find<TextBox>(window, "Search mods");
            foreach (var choice in new[] { "Choir", "Workshop", "All", "Choir", "All" })
            {
                filter.SelectedItem = choice;
                Pump(window);
                VerifyRows(list);
            }
            Assert.InRange(list.GetVisualDescendants().OfType<ListBoxItem>().Count(), 1, 40);
            list.ScrollIntoView(vm.VisibleRows[^1]);
            Pump(window);
            VerifyRows(list);
            Assert.NotNull(list.ContainerFromItem(vm.VisibleRows[^1]));

            search.Text = "mod 042";
            Pump(window);
            Assert.Single(vm.VisibleRows);
            VerifyRows(list);
            search.Text = "no matching mod";
            Pump(window);
            Assert.Empty(vm.VisibleRows);
            Assert.Empty(list.GetVisualDescendants().OfType<ListBoxItem>());
            search.Text = "";
            vm.CreateFromAll("alternate", "Alternate", false);
            Pump(window);
            Assert.Equal(0, vm.EnabledCount);
            Assert.Contains("0 enabled", vm.Status);
            VerifyRows(list);
            Find<ComboBox>(window, "Active profile").SelectedItem = vm.Profiles.First();
            Pump(window);
            Assert.Equal(58, vm.EnabledCount);
            VerifyRows(list);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task PriorityEditingCommitsTheCurrentRowAndClearsAnEditorWhenRebound()
    {
        using var fixture = new Fixture();
        var (vm, window, list) = await fixture.OpenAsync();
        try
        {
            var edited = vm.VisibleRows[0];
            var editor = OpenEditor(window, edited);
            editor.Text = "80";
            editor.RaiseEvent(new KeyEventArgs { Key = Key.Enter, RoutedEvent = InputElement.KeyDownEvent });
            Pump(window);
            Assert.Equal(edited.EntryId, vm.Rows[79].EntryId);
            Assert.Equal(edited.EntryId, Assert.IsType<ModRowViewModel>(list.SelectedItem).EntryId);
            vm.Undo();
            Pump(window);
            Assert.Equal(edited.EntryId, vm.Rows[0].EntryId);
            vm.Redo();
            Pump(window);
            Assert.Equal(edited.EntryId, vm.Rows[79].EntryId);

            list.ScrollIntoView(vm.Rows[0]);
            Pump(window);
            var stale = vm.Rows[0];
            var pending = OpenEditor(window, stale);
            pending.Text = "50";
            vm.SearchText = "no matching mod";
            Pump(window);
            vm.SearchText = "";
            Pump(window);
            Assert.Equal(stale.EntryId, vm.Rows[0].EntryId);
            VerifyRows(list);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task DragScrollsWithAStationaryPointerAndDropsUsingTheRealizedRows()
    {
        using var fixture = new Fixture();
        var (vm, window, list) = await fixture.OpenAsync();
        try
        {
            var row = vm.Rows[0];
            var handle = Find<Border>(window, $"Drag {row.Name}");
            var scroll = list.GetVisualDescendants().OfType<ScrollViewer>().First();
            var viewport = scroll.GetVisualDescendants().OfType<ScrollContentPresenter>().First();
            var start = handle.TranslatePoint(new Point(handle.Bounds.Width / 2, handle.Bounds.Height / 2), window)!.Value;
            var edge = viewport.TranslatePoint(new Point(viewport.Bounds.Width / 2, viewport.Bounds.Height - 8), window)!.Value;
            IPointer? pointer = null;
            handle.AddHandler(InputElement.PointerPressedEvent, (_, e) => pointer = e.Pointer, handledEventsToo: true);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            window.MouseMove(start);
            window.MouseDown(start, MouseButton.Left, RawInputModifiers.LeftMouseButton);
            Assert.True(pointer is not null, $"No pointer event at {start}, handle={handle.Bounds}, viewport={viewport.Bounds}, window={window.Bounds}.");
            Assert.NotNull(pointer);
            Assert.Same(list, pointer.Captured);
            var offset = scroll.Offset.Y;
            window.MouseMove(edge, RawInputModifiers.LeftMouseButton);
            for (var attempt = 0; attempt < 20 && scroll.Offset.Y == offset; attempt++)
            {
                await Task.Delay(25);
                Pump(window);
            }
            Assert.True(scroll.Offset.Y > offset, $"Scroll offset did not advance from {offset}; viewport={viewport.Bounds}, max={scroll.ScrollBarMaximum}.");
            window.MouseUp(edge, MouseButton.Left);
            Pump(window);
            Assert.True(vm.Rows.ToList().FindIndex(x => x.EntryId == row.EntryId) > 0);
            vm.Undo();
            Pump(window);
            Assert.Equal(row.EntryId, vm.Rows[0].EntryId);
            VerifyRows(list);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task CompatibilityRefreshSwapsRowsSafelyAndDiscardsAnOldProfileResult()
    {
        using var fixture = new Fixture();
        var (vm, window, list) = await fixture.OpenAsync();
        try
        {
            foreach (var (mode, force) in new[] { (CompatibilityScanMode.Standard, false),
                         (CompatibilityScanMode.Deep, false), (CompatibilityScanMode.Deep, true) })
            {
                var old = vm.VisibleRows;
                var task = vm.CheckConflictsAsync(mode, force);
                vm.Filter = "Workshop";
                Pump(window);
                await task;
                Pump(window);
                Assert.NotSame(old, vm.VisibleRows);
                Assert.Equal(mode, vm.CompatibilityAnalysis?.Mode);
                if (mode == CompatibilityScanMode.Deep) Assert.NotNull(vm.AdvancedProposal);
                VerifyRows(list);
            }

            var proposal = Assert.IsType<AdvancedOrderProposal>(vm.AdvancedProposal);
            Assert.NotEmpty(vm.PreviewAdvancedOrder(proposal));
            Assert.True(vm.AcceptAdvancedOrder(proposal));
            Pump(window);
            VerifyRows(list);
            vm.Undo();
            Pump(window);

            var pending = vm.CheckConflictsAsync(CompatibilityScanMode.Deep);
            vm.CreateFromAll("switch-during-scan", "Switch During Scan", false);
            await pending;
            Pump(window);
            Assert.Equal(0, vm.EnabledCount);
            Assert.Null(vm.CompatibilityAnalysis);
            VerifyRows(list);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ProfilePreviewMatchesCopiedSettingsAndRetainsDeepFindings()
    {
        using var fixture = new Fixture();
        var (vm, window, _) = await fixture.OpenAsync();
        try
        {
            var path = vm.Environment.LauncherSettingsPath;
            var original = File.ReadAllBytes(path);
            var baseline = LauncherSettingsDocument.Parse(File.ReadAllText(path));
            var moved = vm.Rows[0];
            var before = vm.CreateApplyPreview();
            vm.MoveToPriority(moved.EntryId, "58");
            var stale = await vm.ApplyAsync(before, before.ConflictSignature);
            Assert.False(stale.Success);
            Assert.Equal(original, File.ReadAllBytes(path));
            var priority = vm.CreateApplyPreview();
            Assert.Equal("m001", priority.ProposedOrder[0]);
            Assert.Equal(58, priority.ProposedOrder.Count);
            var applied = await vm.ApplyAsync(priority, priority.ConflictSignature);
            Assert.True(applied.Success, string.Join(" ", applied.Diagnostics));
            Assert.Equal(priority.ProposedSha256, Hashing.Sha256File(path));

            await vm.CheckConflictsAsync(CompatibilityScanMode.Deep, force: true);
            var proposal = Assert.IsType<AdvancedOrderProposal>(vm.AdvancedProposal);
            Assert.True(vm.AcceptAdvancedOrder(proposal));
            var enabled = vm.CurrentProfile!.Mods.Where(x => x.Enabled).Reverse().Select(x => x.SourceId).ToArray();
            var findings = vm.Conflicts;
            var optimized = vm.CreateApplyPreview();
            Assert.Equal(enabled, optimized.ProposedOrder);
            Assert.True(Array.IndexOf(enabled, "m020") < Array.IndexOf(enabled, "m030"));
            Assert.Equal(priority.ProposedSha256, Hashing.Sha256File(path));

            var result = await vm.ApplyAsync(optimized, optimized.ConflictSignature);
            Assert.True(result.Success, string.Join(" ", result.Diagnostics));
            var written = LauncherSettingsDocument.Parse(File.ReadAllText(path));
            Assert.Equal(optimized.ProposedSha256, result.FinalSha256);
            Assert.Equal(optimized.ProposedText, File.ReadAllText(path));
            Assert.Equal(enabled, written.EnabledMods);
            Assert.Equal(baseline.UnrelatedContentSha256(), written.UnrelatedContentSha256());
            Assert.Same(findings, vm.Conflicts);
            Assert.True(vm.CompareOfficial().EffectiveStatesIdentical);
            vm.CreateFromOfficial("fresh-state", "Fresh state");
            Assert.Equal(enabled, vm.CreateApplyPreview().ProposedOrder);

            var backup = Assert.Single(vm.Backups, x => x.Metadata.BackupId == applied.BackupId);
            Assert.Equal(original, File.ReadAllBytes(backup.DataPath));
            var restore = await vm.RestoreAsync(backup);
            Assert.True(restore.Success, string.Join(" ", restore.Diagnostics));
            Assert.Equal(original, File.ReadAllBytes(path));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task DiscoveryAddsDisabledEntriesAndSavesStoredProfiles()
    {
        using var fixture = new Fixture();
        var (vm, window, _) = await fixture.OpenAsync();
        try
        {
            var repository = new ManagerProfileRepository(vm.StoragePaths);
            var profile = vm.CurrentProfile!;
            var removedFromCopy = profile.Mods.Last(x => !x.Enabled);
            var rule = new ProfileOrderRule("choir.test30", "choir.test20");
            var copy = profile with { Mods = profile.Mods.Where(x => x.EntryId != removedFromCopy.EntryId).ToArray(), OrderRules = [rule] };
            repository.Save(copy);
            var path = Assert.Single(Directory.GetFiles(vm.StoragePaths.Profiles, "*.json"));
            var hash = Hashing.Sha256File(path);
            var fresh = new MainWindowViewModel(vm.StoragePaths.Root);
            await fresh.InitializeAsync();
            Assert.Equal(126, fresh.CurrentProfile!.Mods.Count);
            Assert.False(fresh.CurrentProfile.Mods.Last().Enabled);
            Assert.False(fresh.IsDirty);
            Assert.NotEqual(hash, Hashing.Sha256File(path));
            var reconciledHash = Hashing.Sha256File(path);
            await fresh.RefreshInstallationsAsync();
            Assert.Equal(reconciledHash, Hashing.Sha256File(path));
            Assert.Equal(126, fresh.CurrentProfile!.Mods.Count);
            Assert.False(fresh.IsDirty);
            var saved = repository.Load(copy.ProfileId);
            Assert.Equal(126, saved.Mods.Count);
            Assert.Equal(copy.Mods, saved.Mods.Take(copy.Mods.Count));
            Assert.Equal(rule, Assert.Single(saved.OrderRules));
            Assert.Equal(58, saved.Mods.Count(x => x.Enabled));
        }
        finally { window.Close(); }
    }

    [Fact]
    public void LogsFailuresByWindowPhase()
    {
        using var fixture = new Fixture();
        var storage = ManagerStoragePaths.Resolve(fixture.Root);
        var log = new ApplicationLog(storage);
        var run = new DesktopRunLog(log);
        run.UnhandledException(new InvalidOperationException("Startup fixture"));
        run.WindowOpened();
        run.UnhandledException(new InvalidOperationException("Runtime fixture"));
        var result = File.ReadAllText(log.Path);
        Assert.Contains("event=desktop-startup-failed", result);
        Assert.Contains("event=desktop-runtime-failed", result);
        Assert.Contains(BuildInfo.BuildId, result);
    }

    private static TextBox OpenEditor(MainWindow window, ModRowViewModel row)
    {
        Find<Button>(window, $"Edit priority for {row.Name}").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var input = Find<TextBox>(window, $"Priority for {row.Name}");
        Assert.True(input.IsVisible);
        return input;
    }

    private static void Pump(MainWindow window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static T Find<T>(Control parent, string name) where T : Control =>
        parent.GetVisualDescendants().OfType<T>().First(x => AutomationProperties.GetName(x) == name);

    private static void VerifyRows(ListBox list)
    {
        var items = list.ItemsSource!.Cast<ModRowViewModel>().ToArray();
        foreach (var container in list.GetVisualDescendants().OfType<ListBoxItem>().Where(x => x.IsVisible))
        {
            var row = Assert.IsType<ModRowViewModel>(container.Content);
            Assert.Contains(row, items);
            var rendered = Assert.Single(container.GetVisualDescendants().OfType<Border>(),
                x => AutomationProperties.GetName(x)?.StartsWith("Drop target ", StringComparison.Ordinal) == true);
            Assert.Equal($"Drop target {row.Name}", AutomationProperties.GetName(rendered));
            var labels = rendered.GetVisualDescendants().OfType<TextBlock>().Select(x => x.Text).ToArray();
            Assert.Contains(row.Name, labels);
            Assert.Contains(row.LogicalId, labels);
            Assert.Contains(row.Version, labels);
            Assert.Equal(row.DisplayPriority.ToString(CultureInfo.InvariantCulture),
                Find<Button>(rendered, $"Edit priority for {row.Name}").Content);
            var grid = Assert.Single(rendered.GetVisualDescendants().OfType<Grid>(), x => x.ColumnDefinitions.Count == 19);
            Assert.Equal(19, grid.Children.Count);
        }
    }

    private sealed class Fixture : IDisposable
    {
        private readonly Dictionary<string, string?> original = new(StringComparer.Ordinal);
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "choir-desktop-" + Guid.NewGuid().ToString("N"));

        public Fixture()
        {
            foreach (var key in new[] { "CHOIRLAUNCHER_STORAGE_ROOT", "CHOIRLAUNCHER_SETTINGS_PATH", "CHOIRLAUNCHER_LOCAL_MODS",
                         "CHOIRLAUNCHER_WORKSHOP_MODS", "CHOIRLAUNCHER_GAME_ROOT", "CHOIRLAUNCHER_USER_DATA_ROOT",
                         "CHOIRLAUNCHER_TEST_MODE" })
                original.Add(key, Environment.GetEnvironmentVariable(key));
            Directory.CreateDirectory(Root);
        }

        public async Task<(MainWindowViewModel ViewModel, MainWindow Window, ListBox List)> OpenAsync()
        {
            var local = Path.Combine(Root, "local");
            var workshop = Path.Combine(Root, "workshop");
            var game = Path.Combine(Root, "game");
            Directory.CreateDirectory(game);
            using (var jar = ZipFile.Open(Path.Combine(game, "SongsOfSyx.jar"), ZipArchiveMode.Create))
            {
                jar.CreateEntry("META-INF/MANIFEST.MF");
                jar.CreateEntry("init/Main.class");
            }

            for (var index = 1; index <= 126; index++)
            {
                var folder = Path.Combine(index % 2 == 0 ? workshop : local, $"m{index:000}");
                var version = Path.Combine(folder, "V71");
                Directory.CreateDirectory(version);
                File.WriteAllText(Path.Combine(folder, "_Info.txt"), $"NAME: \"Mod {index:000}\",\nVERSION: \"1.0.{index}\",\nGAME_MAJOR: 71,\n");
                if (index % 10 == 0)
                {
                    var choir = Directory.CreateDirectory(Path.Combine(version, "choir"));
                    File.WriteAllText(Path.Combine(choir.FullName, "core-platform.properties"),
                        $"formatVersion=1\nmodId=choir.test{index}\nversion=2.0.{index}\n" +
                        (index == 20 ? "requires=choir.test30\n" : ""));
                }
            }

            var settings = Path.Combine(Root, "settings.txt");
            File.WriteAllText(settings, "MODS: [\n" + string.Join('\n', Enumerable.Range(1, 58).Reverse().Select(i => $"\"m{i:000}\",")) + "\n],");
            Environment.SetEnvironmentVariable("CHOIRLAUNCHER_SETTINGS_PATH", settings);
            Environment.SetEnvironmentVariable("CHOIRLAUNCHER_LOCAL_MODS", local);
            Environment.SetEnvironmentVariable("CHOIRLAUNCHER_WORKSHOP_MODS", workshop);
            Environment.SetEnvironmentVariable("CHOIRLAUNCHER_GAME_ROOT", game);
            var vm = new MainWindowViewModel(Path.Combine(Root, "store"));
            await vm.InitializeAsync();
            var window = new MainWindow(vm, false);
            window.Show();
            Pump(window);
            return (vm, window, Find<ListBox>(window, "Profile mod list"));
        }

        public void Dispose()
        {
            foreach (var (key, value) in original) Environment.SetEnvironmentVariable(key, value);
            Directory.Delete(Root, true);
        }
    }
}

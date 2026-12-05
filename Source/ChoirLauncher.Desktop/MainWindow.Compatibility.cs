using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using ChoirLauncher.Core;

namespace ChoirLauncher.Desktop;

public sealed partial class MainWindow
{
    private readonly TextBox findingSearch = new() { PlaceholderText = "Search findings or mods", MinWidth = 155 };
    private readonly ComboBox findingSeverity = new() { Width = 124 };
    private readonly ComboBox findingConfidence = new() { Width = 128 };
    private readonly ComboBox findingCategory = new() { Width = 170 };
    private readonly CheckBox scopeFindings = new() { Content = "Selected mods", IsChecked = true };
    private string[] findingCategories = [];
    private bool updatingFindingCategories;
    private Button advancedOrderButton = null!;

    private Control BuildCompatibilityPane()
    {
        findingSeverity.ItemsSource = new[] { "Severity" }.Concat(Enum.GetNames<Severity>()).ToArray();
        findingConfidence.ItemsSource = new[] { "Confidence" }.Concat(Enum.GetNames<Confidence>()).ToArray();
        findingSeverity.SelectedIndex = findingConfidence.SelectedIndex = 0;
        AutomationProperties.SetName(findingSearch, "Search compatibility findings");
        AutomationProperties.SetName(findingSeverity, "Filter findings by severity");
        AutomationProperties.SetName(findingConfidence, "Filter findings by confidence");
        AutomationProperties.SetName(findingCategory, "Filter findings by category");
        findingSearch.TextChanged += (_, _) => UpdateFindingList(SelectedRows());
        scopeFindings.IsCheckedChanged += (_, _) => UpdateFindingList(SelectedRows());
        findingSeverity.SelectionChanged += (_, _) => UpdateFindingList(SelectedRows());
        findingConfidence.SelectionChanged += (_, _) => UpdateFindingList(SelectedRows());
        findingCategory.SelectionChanged += (_, _) =>
        {
            if (!updatingFindingCategories) UpdateFindingList(SelectedRows());
        };
        advancedOrderButton = Button("Advanced Order Preview", PreviewAdvancedOrder, "Review the proposal from the current Deep Scan");
        advancedOrderButton.IsEnabled = false;
        var filters = new WrapPanel
        {
            Children =
            {
                findingSearch, findingSeverity, findingConfidence, findingCategory, scopeFindings,
                advancedOrderButton, Button("Scan Details", ShowScanDetails, "Read scan assumptions and limitations"),
                Button("Order Rules", EditOrderRules, "Edit priority preferences for this profile")
            }
        };
        return new Grid
        {
            RowDefinitions = new("Auto,Auto,*"),
            Children = { conflictContext, At(filters, 1), At(conflictList, 2) }
        };
    }

    private async void CheckConflicts(object? sender, RoutedEventArgs e)
    {
        if (vm.IsBusy) return;
        const string standard = "Standard Scan";
        const string deep = "Deep Scan";
        const string full = "Full Deep Rescan";
        var choice = await Dialogs.ChooseAsync(this, "Check Compatibility",
            "Standard checks metadata, dependencies and file collisions. Deep also compares supported configuration values and previews an advanced order. Full Deep Rescan rereads enabled installations and bypasses the parse cache.",
            standard, deep, full);
        if (choice is null) return;
        var ids = SelectedIds();
        detailsTabs.SelectedIndex = 1;
        await vm.CheckConflictsAsync(choice == standard ? CompatibilityScanMode.Standard : CompatibilityScanMode.Deep, choice == full);
        if (SelectedIds().Count == 0 && ids.Count > 0) Reselect(ids);
        UpdateUi();
    }

    private async void PreviewAdvancedOrder(object? sender, RoutedEventArgs e)
    {
        if (vm.AdvancedProposal is not { } proposal) return;
        var moves = vm.PreviewAdvancedOrder(proposal);
        var preview = new StringBuilder()
            .AppendLine($"Assessment confidence: {proposal.Confidence}")
            .AppendLine("Complete profile priority changes (low to high)")
            .AppendLine(moves.Count == 0 ? "No applicable moves." : string.Join("\n\n", moves.Select(x =>
                $"{x.DisplayName} ({x.LogicalModId})\nPriority {x.OldPosition + 1} to {x.NewPosition + 1}\n{x.Reason}")));
        AddSection("Current enabled order (low to high)", proposal.CurrentLowToHigh.Select(DisplayIdentity).ToArray());
        AddSection("Proposed enabled order (low to high)", proposal.ProposedLowToHigh.Select(DisplayIdentity).ToArray());
        AddSection("Constraint warnings", proposal.Warnings);
        AddSection("Projected improvements", proposal.Improvements);
        AddSection("Potential regressions", proposal.Regressions);
        AddSection("Unresolved issues", proposal.Unresolved);
        if (!proposal.CanApply || moves.Count == 0)
        {
            await Dialogs.ShowAsync(this, "Advanced order preview", preview.ToString());
            return;
        }

        if (await Dialogs.ChooseAsync(this, "Advanced order preview", preview.ToString(), "Apply Order", "Cancel") == "Apply Order")
        {
            var ids = SelectedIds();
            if (!vm.AcceptAdvancedOrder(proposal))
                await Dialogs.ShowAsync(this, "Order was not applied", "The profile changed after analysis. Run Deep Scan again.");
            Reselect(ids);
            UpdateUi();
        }

        void AddSection(string title, IReadOnlyList<string> entries)
        {
            if (entries.Count > 0) preview.AppendLine().AppendLine(title).AppendLine(string.Join('\n', entries));
        }
    }

    private async void EditOrderRules(object? sender, RoutedEventArgs e)
    {
        if (vm.CurrentProfile is not { } profile) return;
        var input = new TextBox
        {
            AcceptsReturn = true, Height = 180, TextWrapping = TextWrapping.Wrap,
            Text = string.Join('\n', profile.OrderRules.Select(x => $"{x.Before} before {x.After}")),
            PlaceholderText = "framework-id before patch-id"
        };
        var error = new TextBlock { Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap };
        var dialog = new Window
        {
            Title = "Profile order rules", Width = 600, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var save = Button("Use Rules", (_, _) =>
        {
            try
            {
                if (vm.CurrentProfile?.ProfileId != profile.ProfileId)
                    throw new FormatException("The active profile changed. Open the rules editor again.");
                var rules = (input.Text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(line =>
                    {
                        var tokens = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        if (tokens.Length != 3 || tokens[1] is not ("before" or "after"))
                            throw new FormatException($"Use 'mod-id before other-id' or 'mod-id after other-id'. Invalid rule: {line}");
                        return tokens[1] == "before" ? new ProfileOrderRule(tokens[0], tokens[2]) : new(tokens[2], tokens[0]);
                    }).ToArray();
                vm.SetOrderRules(rules);
                dialog.Close();
            }
            catch (FormatException ex) { error.Text = ex.Message; }
        }, "Stage these rules in the active profile");
        var cancel = Button("Cancel", (_, _) => dialog.Close(), "Close without editing order rules");
        cancel.IsCancel = true;
        dialog.Content = new StackPanel
        {
            Margin = new(16), Spacing = 9,
            Children =
            {
                new TextBlock
                {
                    Text = "Use one rule per line with logical mod IDs from the mod table. Choose Use Rules, then Save the profile to keep them. Deep Scan will explain skipped preferences.",
                    TextWrapping = TextWrapping.Wrap
                },
                input, error, new WrapPanel { Children = { save, cancel } }
            }
        };
        await dialog.ShowDialog(this);
    }

    private async void ShowScanDetails(object? sender, RoutedEventArgs e)
    {
        var analysis = vm.CompatibilityAnalysis;
        if (analysis is null)
        {
            await Dialogs.ShowAsync(this, "Scan details", "Run a compatibility scan to see its assumptions and limitations.");
            return;
        }
        await Dialogs.ShowAsync(this, "Scan details",
            $"{analysis.Mode} scan | Scanner {analysis.ScannerVersion}\n\n" +
            string.Join('\n', analysis.Assumptions) + "\n\n" + string.Join('\n', analysis.Limitations));
    }

    private void UpdateFindingList(IReadOnlyList<ModRowViewModel> rows)
    {
        var categories = vm.Conflicts.Select(x => ConflictCategoryLabel(x.Category)).Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal).Prepend("Category").ToArray();
        if (!categories.SequenceEqual(findingCategories, StringComparer.Ordinal))
        {
            var selected = findingCategory.SelectedItem as string;
            findingCategories = categories;
            updatingFindingCategories = true;
            findingCategory.ItemsSource = categories;
            findingCategory.SelectedIndex = Math.Max(0, Array.IndexOf(categories, selected));
            updatingFindingCategories = false;
        }

        if (scopeFindings.IsChecked != true) rows = [];
        IEnumerable<Conflict> source = ConflictsForRows(rows);
        if (findingSeverity.SelectedIndex > 0 && Enum.TryParse<Severity>(findingSeverity.SelectedItem as string, out var severity))
            source = source.Where(x => x.Severity == severity);
        if (findingConfidence.SelectedIndex > 0 && Enum.TryParse<Confidence>(findingConfidence.SelectedItem as string, out var confidence))
            source = source.Where(x => x.Confidence == confidence);
        if (findingCategory.SelectedIndex > 0 && findingCategory.SelectedItem is string category)
            source = source.Where(x => ConflictCategoryLabel(x.Category) == category);
        var query = findingSearch.Text?.Trim();
        if (!string.IsNullOrEmpty(query))
            source = source.Where(x => new[] { x.ConflictId, x.Category, x.Target, x.Explanation, x.RecommendedAction }
                .Concat(x.InvolvedMods).Concat(x.InvolvedMods.Select(DisplayIdentity))
                .Concat(x.Evidence).Concat(x.Configuration.Select(e => e.KeyPath))
                .Any(value => value.Contains(query, StringComparison.OrdinalIgnoreCase)));

        var filtered = source.OrderBy(x => x.Severity).ThenBy(x => x.Category, StringComparer.Ordinal)
            .ThenBy(x => x.Target, StringComparer.Ordinal).ToArray();
        conflictList.ItemsSource = filtered;
        var scope = rows.Count == 0 ? "Active profile" : rows.Count == 1 ? rows[0].Name : $"{rows.Count} selected mods";
        var mode = vm.CompatibilityAnalysis?.Mode == CompatibilityScanMode.Deep ? "Deep Scan" : "Standard Scan";
        conflictContext.Text = $"{scope} | {mode} | {filtered.Length} finding(s)";
        conflictContext.Foreground = filtered.Any(x => x.Severity is Severity.Blocking or Severity.High) ? Brushes.IndianRed
            : filtered.Any(x => x.Severity == Severity.Medium) ? Brushes.DarkOrange : Moss;
        if (advancedOrderButton is not null) advancedOrderButton.IsEnabled = vm.AdvancedProposal is not null;
    }

    private void AppendFindingDetails(StackPanel content, Conflict conflict)
    {
        if (conflict.Evidence.Count > 0 || conflict.Configuration.Count > 0 || conflict.InvolvedMods.Count > 6)
        {
            var expander = new Expander { Header = "Technical evidence" };
            expander.Expanded += (_, _) => expander.Content ??= BuildEvidence();
            content.Children.Add(expander);
        }

        StackPanel BuildEvidence()
        {
            var evidence = new StackPanel { Spacing = 5 };
            if (conflict.InvolvedMods.Count > 6)
                evidence.Children.Add(new TextBlock
                {
                    Text = string.Join(", ", conflict.InvolvedMods.Select(DisplayIdentity)),
                    TextWrapping = TextWrapping.Wrap
                });
            var details = string.Join("\n", conflict.Evidence) + "\n" +
                string.Join("\n\n", conflict.Configuration.Select(x =>
                    $"{x.VirtualPath} {x.KeyPath}\n{string.Join('\n', x.Sources.Select(y => $"{DisplayIdentity(y.Owner)}: {y.Value}"))}\n" +
                    $"Projected: {x.EffectiveValue ?? "unavailable"} ({DisplayIdentity(x.EffectiveOwner ?? "unknown or combined")}, {x.ResolutionConfidence})"));
            evidence.Children.Add(Button("Copy Evidence", async (_, _) =>
            {
                if (Clipboard is { } clipboard) await clipboard.SetTextAsync(details.Trim());
            }, "Copy the paths, values and source information"));
            if (conflict.Configuration.FirstOrDefault() is { } first)
                evidence.Children.Add(Button("Copy Virtual Path", async (_, _) =>
                {
                    if (Clipboard is { } clipboard) await clipboard.SetTextAsync(first.VirtualPath);
                }, "Copy the first evidence file path"));
            var fileSource = conflict.Configuration.SelectMany(x => x.Sources)
                .FirstOrDefault(x => vm.Installations.Any(mod => x.Owner == mod.InstallationId));
            if (fileSource is not null)
                evidence.Children.Add(Button("Open Configuration File", async (_, _) => await OpenFindingFile(fileSource),
                    "Open a contributing TXT file in its default editor"));
            foreach (var entry in conflict.Configuration)
            {
                var comparison = new WrapPanel();
                foreach (var source in entry.Sources.Take(12))
                    comparison.Children.Add(new TextBlock
                    {
                        Text = $"{DisplayIdentity(source.Owner)}\n{source.RelativePath}\n{source.Value}",
                        Width = 185, Margin = new(0, 0, 8, 8), TextWrapping = TextWrapping.Wrap
                    });
                evidence.Children.Add(new TextBlock { Text = entry.KeyPath, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
                evidence.Children.Add(comparison);
                evidence.Children.Add(new TextBlock
                {
                    Text = $"Projected value: {entry.EffectiveValue ?? "unavailable"} | {entry.ResolutionConfidence}",
                    TextWrapping = TextWrapping.Wrap
                });
            }
            if (conflict.Evidence.Count > 0)
                evidence.Children.Add(new TextBlock { Text = string.Join('\n', conflict.Evidence), TextWrapping = TextWrapping.Wrap });
            return evidence;
        }

        var related = vm.Rows.FirstOrDefault(x => RowIdentities(x).Any(conflict.InvolvedMods.Contains));
        if (related is null) return;
        var actions = new WrapPanel();
        actions.Children.Add(Button("Select Mod", (_, _) =>
        {
            if (!vm.VisibleRows.Contains(related))
            {
                vm.SearchText = "";
                vm.Filter = "All";
            }
            Reselect([related.EntryId]);
            list.ScrollIntoView(related);
            detailsTabs.SelectedIndex = 0;
        }, $"Select {related.Name} at profile priority {related.DisplayPriority}"));
        if (related.Resolution.Installation is { } installation)
            actions.Children.Add(Button("Open Mod Folder", async (_, _) => await FolderLauncher.OpenAsync(this, "Mod folder", installation.RootPath),
                $"Open the folder for {related.Name}"));
        if (related.IsWorkshop && ulong.TryParse(related.Entry.SourceId, out var workshopId))
            actions.Children.Add(Button("Workshop Page", async (_, _) =>
            {
                await Launcher.LaunchUriAsync(new Uri($"https://steamcommunity.com/sharedfiles/filedetails/?id={workshopId}"));
            }, $"Open the Workshop page for {related.Name}"));
        content.Children.Add(actions);
    }

    private async Task OpenFindingFile(ConfigurationValueEvidence source)
    {
        try
        {
            var mod = vm.Installations.FirstOrDefault(x => x.InstallationId == source.Owner);
            if (mod is null || Path.IsPathRooted(source.RelativePath) ||
                !Path.GetExtension(source.RelativePath).Equals(".txt", StringComparison.OrdinalIgnoreCase))
                return;
            var path = mod.RootPath;
            foreach (var segment in source.RelativePath.Split('/', '\\'))
            {
                if (segment is "" or "." or ".." || Path.IsPathRooted(segment))
                    throw new IOException("The configuration path changed.");
                path = Path.Combine(path, segment);
                if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("The configuration is now a symbolic link.");
            }
            var file = await StorageProvider.TryGetFileFromPathAsync(new Uri(path));
            if (file is null || !await Launcher.LaunchFileAsync(file))
                await Dialogs.ShowAsync(this, "Open configuration", "The configuration could not be opened with a default editor.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Dialogs.ShowAsync(this, "Open configuration", "The file is no longer accessible. Refresh installations and run the scan again.");
        }
    }

    private void UpdateStatus()
    {
        status.Text = vm.Status;
        ToolTip.SetTip(status, vm.Status);
        progress.IsVisible = vm.IsBusy;
        progress.Value = vm.Progress;
    }
}

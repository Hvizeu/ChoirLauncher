using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ChoirLauncher.Core;

namespace ChoirLauncher.Desktop;

public sealed partial class MainWindow
{
    private string? displayedProfileId;

    private void BindProfileSelection(SelectingItemsControl selector)
    {
        selector.Bind(SelectingItemsControl.SelectedItemProperty, new Binding(nameof(vm.SelectedProfile)) { Mode = BindingMode.OneWay });
        selector.SelectionChanged += (_, _) =>
        {
            if (selector.SelectedItem is ManagerProfile profile && !ReferenceEquals(vm.SelectedProfile, profile))
                vm.SelectedProfile = profile;
        };
    }

    private void ReplaceVisibleRows()
    {
        var nextProfileId = vm.CurrentProfile?.ProfileId;
        var selection = displayedProfileId == nextProfileId ? SelectedIds() : [];
        StopRowDrag();
        displayedProfileId = nextProfileId;
        replacingVisibleRows = true;
        try
        {
            list.ItemsSource = vm.VisibleRows;
            Reselect(selection);
        }
        finally { replacingVisibleRows = false; }

        UpdateSelectionDetails();
    }

    private sealed class ModListRow : Border
    {
        private static readonly IBrush EvenRow = new SolidColorBrush(Color.FromArgb(58, 82, 62, 42));
        private static readonly IBrush OddRow = new SolidColorBrush(Color.FromArgb(36, 58, 72, 45));

        private readonly MainWindow window;
        private readonly CheckBox enabled = new()
        {
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center
        };
        private readonly Border handle = new()
        {
            Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.SizeAll),
            Child = new TextBlock
            {
                Text = "\u2630", FontSize = 17, HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false
            }
        };
        private readonly Button priority = new()
        {
            Padding = new(1, 0), MinWidth = 0, MinHeight = 0, Background = Brushes.Transparent,
            Foreground = Parchment, VerticalAlignment = VerticalAlignment.Center
        };
        private readonly TextBox input = new()
        {
            IsVisible = false, MinWidth = 0, MinHeight = 0, Padding = new(1, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        private readonly TextBlock name = Text("", FontWeight.SemiBold);
        private readonly TextBlock logicalId = Text("");
        private readonly TextBlock source = Text("");
        private readonly TextBlock version = Text("");
        private readonly TextBlock compatibility = Text("", foreground: Moss);
        private readonly TextBlock state = Text("");
        private readonly TextBlock severity = Text("");

        private (ModRowViewModel Row, ManagerProfile Profile, IReadOnlyList<ModRowViewModel> Snapshot)? edit;

        public ModListRow(MainWindow window)
        {
            this.window = window;
            var grid = new Grid { ColumnDefinitions = window.CreateModListColumns(), Margin = new(4, 2), MinHeight = 34 };
            window.rowGrids.Add(new(grid));
            Add(grid, enabled, 0);
            Add(grid, handle, 1);
            Add(grid, new Panel { Children = { priority, input } }, 2);
            Add(grid, name, 3);
            Add(grid, logicalId, 4);
            Add(grid, source, 5);
            Add(grid, version, 6);
            Add(grid, compatibility, 7);
            Add(grid, state, 8);
            Add(grid, severity, 9);
            AddRowColumnSeparators(grid);
            Child = new Panel { Children = { grid, DropIndicator } };

            ToolTip.SetTip(handle, "Drag this handle and drop above or below another visible mod.");
            ToolTip.SetTip(priority, "Enter a position in the full profile. Enter saves and Escape cancels.");
            enabled.Click += async (_, _) =>
            {
                if (Row is not { } row || !window.vm.VisibleRows.Contains(row)) return;
                enabled.IsChecked = row.Enabled;
                window.SelectRowIfNeeded(row);
                await window.ChangeEnabledAsync(!row.Enabled);
            };
            handle.PointerPressed += (_, e) =>
            {
                if (Row is { } row) window.StartRowDrag(row, e);
            };
            priority.Click += (_, _) => BeginPriorityEdit();
            input.KeyDown += (_, e) =>
            {
                if (e.Key is not (Key.Enter or Key.Escape)) return;
                FinishPriorityEdit(e.Key == Key.Enter, true);
                e.Handled = true;
            };
            input.LostFocus += (_, _) => FinishPriorityEdit(true, false);
            DetachedFromVisualTree += (_, _) => ResetTransientState();
            ShowRow(null);
        }

        public ModRowViewModel? Row { get; private set; }
        public Border DropIndicator { get; } = new() { BorderBrush = Brushes.Gold, IsHitTestVisible = false };

        protected override void OnDataContextChanged(EventArgs e)
        {
            base.OnDataContextChanged(e);
            var row = DataContext as ModRowViewModel;
            if (ReferenceEquals(Row, row)) return;
            ResetTransientState();
            ShowRow(row);
        }

        private void ShowRow(ModRowViewModel? row)
        {
            Row = row;
            Background = row is null ? Brushes.Transparent : row.Position % 2 == 0 ? EvenRow : OddRow;
            IsHitTestVisible = row is not null;
            enabled.IsVisible = handle.IsVisible = priority.IsVisible = row is not null;
            enabled.IsChecked = row?.Enabled ?? false;
            priority.Content = row?.DisplayPriority.ToString(CultureInfo.InvariantCulture);
            name.Text = row?.Name;
            logicalId.Text = row?.LogicalId;
            source.Text = row?.Source;
            source.Foreground = row?.IsWorkshop == true ? Workshop : Parchment;
            version.Text = row?.Version;
            compatibility.Text = row?.Compatibility;
            state.Text = row?.State;
            state.Foreground = row is null ? Parchment : StateAccent(row.State);
            severity.Text = row?.SeverityText;
            severity.Foreground = ConflictAccent(row?.HighestSeverity);
            AutomationProperties.SetName(this, row is null ? null : $"Drop target {row.Name}");
            AutomationProperties.SetName(enabled, row is null ? null : $"Enable {row.Name}");
            AutomationProperties.SetName(handle, row is null ? null : $"Drag {row.Name}");
            AutomationProperties.SetName(priority, row is null ? null : $"Edit priority for {row.Name}");
            AutomationProperties.SetName(input, row is null ? null : $"Priority for {row.Name}");
        }

        private void BeginPriorityEdit()
        {
            if (Row is not { } row || window.vm.CurrentProfile is not { } profile ||
                !window.vm.VisibleRows.Contains(row)) return;
            edit = (row, profile, window.vm.VisibleRows);
            window.SelectRowIfNeeded(row);
            input.Text = row.DisplayPriority.ToString(CultureInfo.InvariantCulture);
            input.IsVisible = true;
            input.Focus();
            input.SelectAll();
            priority.IsVisible = false;
        }

        private void ResetTransientState()
        {
            edit = null; // Hiding a focused recycled editor must not commit through LostFocus.
            DropIndicator.BorderThickness = new Thickness(0);
            input.IsVisible = false;
            input.Text = null;
            priority.IsVisible = Row is not null;
        }

        private void FinishPriorityEdit(bool commit, bool restoreFocus)
        {
            if (edit is not { } pending) return;
            var value = input.Text;
            ResetTransientState();
            if (restoreFocus) priority.Focus();
            if (!commit || value == pending.Row.DisplayPriority.ToString(CultureInfo.InvariantCulture)) return;
            Dispatcher.UIThread.Post(() =>
            {
                // A reset can replace the row before its detached editor's focus-loss event runs.
                if (!ReferenceEquals(window.vm.CurrentProfile, pending.Profile) ||
                    !ReferenceEquals(window.vm.VisibleRows, pending.Snapshot)) return;
                var entryId = pending.Row.EntryId;
                window.vm.MoveToPriority(entryId, value);
                window.Reselect([entryId]);
                if (restoreFocus && window.vm.VisibleRows.FirstOrDefault(x => x.EntryId == entryId) is { } moved)
                {
                    window.list.ScrollIntoView(moved);
                    window.list.Focus();
                }
            });
        }
    }
}

using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Organizer.App.Services;
using Organizer.App.ViewModels;
using Organizer.Core.Model;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.System;

namespace Organizer.App.Views;

/// <summary>
/// Shows the items of one list, or the folders and notes of one folder of a notes list. Navigated
/// to with the <see cref="ItemList"/> or <see cref="NoteFolder"/> as parameter; the
/// <see cref="ListPageViewModel"/> lives as long as the page is on screen.
/// </summary>
public sealed partial class ListPage : Page, IFindTarget
{
    private ListPageViewModel? _viewModel;

    public ListPage()
    {
        InitializeComponent();
    }

    /// <summary>Set in <see cref="OnNavigatedTo"/>, before the bindings run; x:Bind tolerates the null before that.</summary>
    public ListPageViewModel ViewModel => _viewModel!;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is not (ItemList or NoteFolder))
        {
            throw new ArgumentException("ListPage needs an ItemList or a NoteFolder as navigation parameter.", nameof(e));
        }

        _viewModel = ActivatorUtilities.CreateInstance<ListPageViewModel>(App.Current.Services, ListScope.Of(e.Parameter));
        _viewModel.SelectionClearRequested += OnSelectionClearRequested;
        Bindings.Update();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        if (_viewModel is not null)
        {
            _viewModel.SelectionClearRequested -= OnSelectionClearRequested;
            _viewModel.Dispose();
        }
    }

    // ----- selection & keyboard -----------------------------------------------------------------

    private void RowsView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        // Group headers cannot be selected (their containers are disabled), but keep the model clean anyway.
        // Folder rows can be selected (Enter opens, Del deletes) but are not part of the item selection;
        // sub-task rows likewise (Space ticks, Enter opens the task).
        foreach (object header in RowsView.SelectedItems.Where(i => i is not (ItemRowVm or FolderRowVm or SubTaskRowVm)).ToArray())
        {
            RowsView.SelectedItems.Remove(header);
        }

        _viewModel.SetSelection(RowsView.SelectedItems.OfType<ItemRowVm>());
    }

    private void RowsView_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        // The "Unscheduled" header is a row for virtualization purposes only.
        args.ItemContainer.IsEnabled = args.Item is not TaskGroupHeaderVm;
    }

    private void RowsView_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (RowOf(e.OriginalSource, out bool onControl) is { } row && !onControl)
        {
            e.Handled = true;
            Open(row);
        }
    }

    private void RowsView_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        // Tunnelling, because ListViewItem swallows Enter itself. Only when a row has focus: combo boxes
        // and check boxes inside rows handle their own keys.
        if (FocusManager.GetFocusedElement(XamlRoot) is not ListViewItem { Content: ItemRowVm or FolderRowVm or SubTaskRowVm } container)
        {
            return;
        }

        object row = container.Content;
        switch (e.Key)
        {
            case VirtualKey.Enter:
                e.Handled = true;
                Open(row);
                break;
            case VirtualKey.Delete when row is not SubTaskRowVm:
                e.Handled = true;
                if (row is FolderRowVm folder)
                {
                    ViewModel.DeleteFolderCommand.Execute(folder);
                }
                else
                {
                    ViewModel.DeleteCommand.Execute(row);
                }

                break;
            case VirtualKey.Space when row is SubTaskRowVm sub:
                e.Handled = true;
                sub.Done = !sub.Done;
                break;
            case VirtualKey.Left when row is TaskRowVm { CanExpand: true, IsExpanded: true } open:
                e.Handled = true;
                open.IsExpanded = false;
                break;
            case VirtualKey.Right when row is TaskRowVm { CanExpand: true, IsExpanded: false } closed:
                e.Handled = true;
                closed.IsExpanded = true;
                break;
            case VirtualKey.Space when row is TaskRowVm task:
                e.Handled = true;
                if (task.CanToggleDone)
                {
                    task.Done = !task.Done;
                }

                break;
        }
    }

    /// <summary>Enter / double-click: an item opens its page, a folder row its folder, a sub-task its task.</summary>
    private void Open(object row)
    {
        if (row is FolderRowVm folder)
        {
            ViewModel.OpenFolderCommand.Execute(folder);
        }
        else
        {
            ViewModel.OpenCommand.Execute(row is SubTaskRowVm sub ? sub.Task : row);
        }
    }

    /// <summary>Ctrl+F while a list is shown filters that list (the window sends it here).</summary>
    public bool FocusFind()
    {
        FilterBox.Focus(FocusState.Keyboard);
        FilterBox.SelectAll();
        return true;
    }

    private void OnSelectionClearRequested(object? sender, EventArgs e)
    {
        RowsView.SelectedItems.Clear();
        foreach (ListView column in ColumnViews())
        {
            column.SelectedItems.Clear();
        }
    }

    /// <summary>Finds the row (item or folder) whose visual tree contains <paramref name="source"/>; reports whether an editable control (combo box, check box, button) was hit.</summary>
    private static object? RowOf(object source, out bool onControl)
    {
        onControl = false;
        DependencyObject? current = source as DependencyObject;
        while (current is not null and not ListViewItem)
        {
            if (current is ComboBox or CheckBox or ButtonBase or TextBox)
            {
                onControl = true;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return (current as ListViewItem)?.Content is ItemRowVm or FolderRowVm or SubTaskRowVm ? ((ListViewItem)current!).Content : null;
    }

    // ----- drag & drop --------------------------------------------------------------------------

    private void RowsView_DragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        // Dragging a selected row takes the whole selection along (ListView semantics); headers never drag.
        if (DragPayload.BeginItems(e.Items.OfType<ItemRowVm>().Select(r => r.Model)) is null)
        {
            e.Cancel = true;
            return;
        }

        e.Data.RequestedOperation = DataPackageOperation.Move;
    }

    private void RowsView_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        DragPayload.End();
        HideDropIndicator();
    }

    private void RowsHost_DragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        DropPlan? plan = Plan(e, out RowDrop? drop, out Rect bounds);
        DragDropUi.Describe(e, plan);
        ShowDropIndicator(plan, drop, bounds);
    }

    private void RowsHost_DragLeave(object sender, DragEventArgs e) => HideDropIndicator();

    private void RowsHost_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        HideDropIndicator();
        DragDropUi.Execute(e, Plan(e, out _, out _));
    }

    private DropPlan? Plan(DragEventArgs e, out RowDrop? drop, out Rect bounds)
    {
        drop = null;
        bounds = default;
        if (DragPayload.Current is not { IsItems: true } payload || _viewModel is null)
        {
            return null;
        }

        drop = HitTest(e.GetPosition(RowsHost), out bounds);
        return _viewModel.PlanDrop(payload, drop);
    }

    /// <summary>
    /// Turns a pointer position into a drop target: the middle of a milestone row and the whole
    /// "Unscheduled" header are "into" targets, everything else is an insertion point before or
    /// after the row under the pointer. <paramref name="bounds"/> is where the indicator goes.
    /// </summary>
    private RowDrop HitTest(Point p, out Rect bounds)
    {
        ListViewItem? hit = null;
        Rect hitRect = default;
        double lastBottom = 0;
        if (RowsView.Visibility == Visibility.Visible && RowsView.ItemsPanelRoot is { } panel)
        {
            foreach (UIElement child in panel.Children)
            {
                if (child is not ListViewItem container || container.ActualHeight <= 0)
                {
                    continue;
                }

                Point origin = container.TransformToVisual(RowsHost).TransformPoint(new Point(0, 0));
                var rect = new Rect(origin.X, origin.Y, container.ActualWidth, container.ActualHeight);
                lastBottom = Math.Max(lastBottom, rect.Bottom);
                if (p.Y >= rect.Top && p.Y < rect.Bottom)
                {
                    hit = container;
                    hitRect = rect;
                }
            }
        }

        if (hit is null)
        {
            // Above the first or below the last realized row (or an empty list).
            bool atEnd = p.Y >= lastBottom;
            bounds = new Rect(12, atEnd ? lastBottom : 0, Math.Max(0, RowsHost.ActualWidth - 24), 0);
            return new RowDrop(atEnd ? ViewModel.Rows.Count : 0);
        }

        int index = RowsView.IndexFromContainer(hit);
        object row = hit.Content;
        double relative = (p.Y - hitRect.Top) / hitRect.Height;
        if (row is TaskGroupHeaderVm || (row is TaskRowVm { IsMilestone: true } or FolderRowVm && relative is > 0.25 and < 0.75))
        {
            bounds = hitRect;
            return new RowDrop(index, row);
        }

        bool before = relative < 0.5;
        bounds = new Rect(hitRect.X, before ? hitRect.Top : hitRect.Bottom, hitRect.Width, 0);
        return new RowDrop(before ? index : index + 1);
    }

    private void ShowDropIndicator(DropPlan? plan, RowDrop? drop, Rect bounds)
    {
        if (plan is not { IsAllowed: true } || drop is null)
        {
            HideDropIndicator();
            return;
        }

        if (drop.Into is not null)
        {
            DropLine.Visibility = Visibility.Collapsed;
            DropBox.Margin = new Thickness(8, bounds.Top, 8, 0);
            DropBox.Height = bounds.Height;
            DropBox.Visibility = Visibility.Visible;
        }
        else
        {
            DropBox.Visibility = Visibility.Collapsed;
            DropLine.Margin = new Thickness(12, Math.Max(0, bounds.Top - 1), 12, 0);
            DropLine.Visibility = Visibility.Visible;
        }
    }

    private void HideDropIndicator()
    {
        DropLine.Visibility = Visibility.Collapsed;
        DropBox.Visibility = Visibility.Collapsed;
    }

    // ----- context menus ------------------------------------------------------------------------

    private void RowMenu_Opening(object sender, object e)
    {
        var menu = (MenuFlyout)sender;
        menu.Items.Clear();
        object? target = menu.Target is ListViewItem container ? container.Content : (menu.Target as FrameworkElement)?.DataContext;
        if (target is FolderRowVm folderRow)
        {
            RowsView.SelectedItem = folderRow;
            menu.Items.Add(MenuItem("Open", "", ViewModel.OpenFolderCommand, folderRow, "Enter"));
            menu.Items.Add(MenuItem("New note inside", "", ViewModel.NewNoteInCommand, folderRow));
            menu.Items.Add(MenuItem("New folder inside", "", ViewModel.NewFolderInCommand, folderRow));
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(MenuItem("Rename", "", ViewModel.RenameFolderCommand, folderRow));
            menu.Items.Add(MenuItem("Open folder in Explorer", "", ViewModel.ShowFolderInExplorerCommand, folderRow));
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(MenuItem("Delete", "", ViewModel.DeleteFolderCommand, folderRow, "Del"));
            return;
        }

        if (target is not ItemRowVm row)
        {
            menu.Hide();
            return;
        }

        // Right-clicking a row outside the selection makes it the selection, like Explorer.
        if (!ViewModel.IsSelected(row))
        {
            SelectOnly(row);
        }

        int count = ViewModel.SelectedCount;
        string suffix = count > 1 ? $" ({count})" : "";

        menu.Items.Add(MenuItem("Open", "", ViewModel.OpenCommand, row, "Enter"));
        menu.Items.Add(new MenuFlyoutSeparator());

        switch (row)
        {
            case IssueRowVm:
                menu.Items.Add(Submenu($"Status{suffix}", "", ListOptions.Statuses.Select(o => MenuItem(o.Text, null, ViewModel.SetStatusCommand, o.Value.ToString()))));
                menu.Items.Add(Submenu($"Priority{suffix}", "", ListOptions.Priorities.Select(o => MenuItem(o.Text, null, ViewModel.SetPriorityCommand, o.Value.ToString()))));
                break;

            case TaskRowVm task:
                menu.Items.Add(MenuItem(count > 1 ? $"Mark done{suffix}" : "Mark done", "", ViewModel.MarkDoneCommand, null));
                menu.Items.Add(MenuItem(count > 1 ? $"Mark not done{suffix}" : "Mark not done", "", ViewModel.MarkNotDoneCommand, null));
                MenuFlyoutSubItem milestones = Submenu($"Set milestone{suffix}", "", MilestoneItems(task));
                milestones.IsEnabled = milestones.Items.Count > 0;
                menu.Items.Add(milestones);
                menu.Items.Add(Submenu($"Priority{suffix}", "", ListOptions.Priorities.Select(o => MenuItem(o.Text, null, ViewModel.SetPriorityCommand, o.Value.ToString()))));
                break;

            case NoteRowVm note when ViewModel.IsFolder:
                // Out of the shown folder, one level up (drag onto a folder row or tree node to move elsewhere).
                menu.Items.Add(MenuItem($"{ViewModel.MoveUpText}{suffix}", "", ViewModel.MoveUpCommand, note));
                break;
        }

        if (menu.Items.Count > 2)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
        }

        if (row is IssueRowVm or TaskRowVm)
        {
            menu.Items.Add(MenuItem("Show history", "", ViewModel.ShowHistoryCommand, row));
        }

        menu.Items.Add(MenuItem("Copy link", "", ViewModel.CopyLinkCommand, row));
        menu.Items.Add(MenuItem("Open file in default editor", "", ViewModel.OpenFileCommand, row));
        menu.Items.Add(MenuItem("Show in Explorer", "", ViewModel.ShowInExplorerCommand, row));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(MenuItem($"Delete{suffix}", "", ViewModel.DeleteCommand, row, "Del"));
    }

    /// <summary>Fills the bulk "Labels" menu: every label of the project as a check item, then "Add label…".</summary>
    private void LabelsMenu_Opening(object sender, object e) =>
        FillChipMenu((MenuFlyout)sender, ViewModel.LabelOptions(), ViewModel.ToggleLabelCommand, "Add label…", ViewModel.AddLabelCommand);

    /// <summary>Fills the bulk "Tags" menu: every tag of the project as a check item, then "Add tag…".</summary>
    private void TagsMenu_Opening(object sender, object e) =>
        FillChipMenu((MenuFlyout)sender, ViewModel.TagOptions(), ViewModel.ToggleTagCommand, "Add tag…", ViewModel.AddTagCommand);

    private static void FillChipMenu(MenuFlyout menu, IReadOnlyList<ChipOption> options, System.Windows.Input.ICommand toggle, string addText, System.Windows.Input.ICommand add)
    {
        menu.Items.Clear();
        foreach (ChipOption option in options)
        {
            menu.Items.Add(new ToggleMenuFlyoutItem { Text = option.Text, IsChecked = option.All, Command = toggle, CommandParameter = option.Name });
        }

        if (options.Count > 0)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
        }

        menu.Items.Add(MenuItem(addText, "\uE710", add, null));
    }

    private void MilestoneMenu_Opening(object sender, object e)
    {
        var menu = (MenuFlyout)sender;
        menu.Items.Clear();
        foreach (MenuFlyoutItemBase item in MilestoneItems(null))
        {
            menu.Items.Add(item);
        }

        if (menu.Items.Count == 0)
        {
            menu.Items.Add(new MenuFlyoutItem { Text = "No tasks to assign", IsEnabled = false });
        }
    }

    /// <summary>"None" plus every milestone; for a row menu the items carry a <see cref="MilestoneAssignment"/>, for the bulk bar the milestone itself.</summary>
    private IEnumerable<MenuFlyoutItemBase> MilestoneItems(TaskRowVm? row)
    {
        if (row is { Model.IsMilestone: true } && RowsView.SelectedItems.Count == 1)
        {
            yield break;
        }

        yield return MenuItem("None (unscheduled)", "", row is null ? ViewModel.SetMilestoneCommand : ViewModel.SetRowMilestoneCommand, row is null ? null : new MilestoneAssignment(row, null));
        IReadOnlyList<TaskRowVm> milestones = ViewModel.Milestones;
        if (milestones.Count > 0)
        {
            yield return new MenuFlyoutSeparator();
        }

        foreach (TaskRowVm milestone in milestones)
        {
            if (ReferenceEquals(milestone, row))
            {
                continue;
            }

            MenuFlyoutItem item = MenuItem(milestone.MilestoneMenuText, "", row is null ? ViewModel.SetMilestoneCommand : ViewModel.SetRowMilestoneCommand, row is null ? milestone : new MilestoneAssignment(row, milestone));
            if (row is not null && row.ParentId == milestone.Id)
            {
                item.Icon = new FontIcon { Glyph = "" };
            }

            yield return item;
        }
    }

    // ----- board --------------------------------------------------------------------------------

    /// <summary>The ListViews of the visible board columns (the columns are items of an ItemsControl).</summary>
    private IEnumerable<ListView> ColumnViews()
    {
        if (ColumnsHost.ItemsPanelRoot is not { } panel)
        {
            yield break;
        }

        foreach (UIElement child in panel.Children)
        {
            if (FindDescendant<ListView>(child) is { } view)
            {
                yield return view;
            }
        }
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                return match;
            }

            if (FindDescendant<T>(child) is { } deeper)
            {
                return deeper;
            }
        }

        return null;
    }

    /// <summary>Makes <paramref name="row"/> the only selected row, in whichever view shows it.</summary>
    private void SelectOnly(ItemRowVm row)
    {
        if (ViewModel.ShowsKanban)
        {
            foreach (ListView column in ColumnViews())
            {
                if (column.Items.Contains(row))
                {
                    column.SelectedItem = row;
                }
                else
                {
                    column.SelectedItems.Clear();
                }
            }
        }
        else
        {
            RowsView.SelectedItem = row;
        }
    }

    /// <summary>
    /// The columns are separate ListViews sharing one selection: selecting in one clears the
    /// others unless Ctrl is held, then the selection spans columns.
    /// </summary>
    private void Column_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_viewModel is null || _syncingColumns)
        {
            return;
        }

        var view = (ListView)sender;
        bool extend = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        if (e.AddedItems.Count > 0 && !extend)
        {
            _syncingColumns = true;
            try
            {
                foreach (ListView other in ColumnViews())
                {
                    if (!ReferenceEquals(other, view))
                    {
                        other.SelectedItems.Clear();
                    }
                }
            }
            finally
            {
                _syncingColumns = false;
            }
        }

        _viewModel.SetSelection(ColumnViews().SelectMany(c => c.SelectedItems.OfType<ItemRowVm>()));
    }

    private void Board_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.BoardWidth = e.NewSize.Width;
        }
    }

    private void ColumnsMenu_Opening(object sender, object e)
    {
        var menu = (MenuFlyout)sender;
        menu.Items.Clear();
        foreach (KanbanColumnVm column in ViewModel.Columns)
        {
            menu.Items.Add(new ToggleMenuFlyoutItem { Text = column.Name, IsChecked = column.IsVisible, Command = ViewModel.ToggleColumnCommand, CommandParameter = column });
        }
    }

    private void Column_DragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        var column = (KanbanColumnVm)((FrameworkElement)sender).DataContext;
        DropPlan? plan = DragPayload.Current is { IsItems: true } payload ? ViewModel.PlanColumnDrop(payload, column) : null;
        DragDropUi.Describe(e, plan);
        column.IsDropTarget = plan is { IsAllowed: true };
    }

    private void Column_DragLeave(object sender, DragEventArgs e) =>
        ((KanbanColumnVm)((FrameworkElement)sender).DataContext).IsDropTarget = false;

    private void Column_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        var column = (KanbanColumnVm)((FrameworkElement)sender).DataContext;
        column.IsDropTarget = false;
        DropPlan? plan = DragPayload.Current is { IsItems: true } payload ? ViewModel.PlanColumnDrop(payload, column) : null;
        DragDropUi.Execute(e, plan);
    }

    private bool _syncingColumns;

    private static MenuFlyoutItem MenuItem(string text, string? glyph, System.Windows.Input.ICommand command, object? parameter, string? accelerator = null)
    {
        var item = new MenuFlyoutItem { Text = text, Command = command, CommandParameter = parameter };
        if (glyph is not null)
        {
            item.Icon = new FontIcon { Glyph = glyph };
        }

        if (accelerator is not null)
        {
            item.KeyboardAcceleratorTextOverride = accelerator;
        }

        return item;
    }

    private static MenuFlyoutSubItem Submenu(string text, string glyph, IEnumerable<MenuFlyoutItemBase> items)
    {
        var sub = new MenuFlyoutSubItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
        foreach (MenuFlyoutItemBase item in items)
        {
            sub.Items.Add(item);
        }

        return sub;
    }
}

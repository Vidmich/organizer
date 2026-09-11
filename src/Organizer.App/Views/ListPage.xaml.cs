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
/// Shows the items of one list. Navigated to with the <see cref="ItemList"/> as parameter; the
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
        if (e.Parameter is not ItemList list)
        {
            throw new ArgumentException("ListPage needs an ItemList as navigation parameter.", nameof(e));
        }

        _viewModel = ActivatorUtilities.CreateInstance<ListPageViewModel>(App.Current.Services, list);
        _viewModel.RowFocusRequested += OnRowFocusRequested;
        _viewModel.SelectionClearRequested += OnSelectionClearRequested;
        Bindings.Update();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        if (_viewModel is not null)
        {
            _viewModel.RowFocusRequested -= OnRowFocusRequested;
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
        foreach (object header in RowsView.SelectedItems.Where(i => i is not ItemRowVm).ToArray())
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
            ViewModel.OpenCommand.Execute(row);
        }
    }

    private void RowsView_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        // Tunnelling, because ListViewItem swallows Enter itself. Only when a row has focus: combo boxes
        // and check boxes inside rows handle their own keys.
        if (FocusManager.GetFocusedElement(XamlRoot) is not ListViewItem { Content: ItemRowVm row })
        {
            return;
        }

        switch (e.Key)
        {
            case VirtualKey.Enter:
                e.Handled = true;
                ViewModel.OpenCommand.Execute(row);
                break;
            case VirtualKey.Delete:
                e.Handled = true;
                ViewModel.DeleteCommand.Execute(row);
                break;
            case VirtualKey.Space when row is TaskRowVm task:
                e.Handled = true;
                task.Done = !task.Done;
                break;
        }
    }

    /// <summary>Ctrl+F while a list is shown filters that list (the window sends it here).</summary>
    public bool FocusFind()
    {
        FilterBox.Focus(FocusState.Keyboard);
        FilterBox.SelectAll();
        return true;
    }

    private void OnRowFocusRequested(object? sender, ItemRowVm row)
    {
        RowsView.SelectedItem = row;
        RowsView.ScrollIntoView(row);
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (RowsView.ContainerFromItem(row) is Control container)
            {
                container.Focus(FocusState.Programmatic);
            }
        });
    }

    private void OnSelectionClearRequested(object? sender, EventArgs e) => RowsView.SelectedItems.Clear();

    /// <summary>Finds the row whose visual tree contains <paramref name="source"/>; reports whether an editable control (combo box, check box, button) was hit.</summary>
    private static ItemRowVm? RowOf(object source, out bool onControl)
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

        return (current as ListViewItem)?.Content as ItemRowVm;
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
        if (row is TaskGroupHeaderVm || (row is TaskRowVm { IsMilestone: true } && relative is > 0.25 and < 0.75))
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
        if (target is not ItemRowVm row)
        {
            menu.Hide();
            return;
        }

        // Right-clicking a row outside the selection makes it the selection, like Explorer.
        if (!RowsView.SelectedItems.Contains(row))
        {
            RowsView.SelectedItem = row;
        }

        int count = RowsView.SelectedItems.Count;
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
        }

        if (menu.Items.Count > 2)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
        }

        menu.Items.Add(MenuItem("Copy link", "", ViewModel.CopyLinkCommand, row));
        menu.Items.Add(MenuItem("Open file in default editor", "", ViewModel.OpenFileCommand, row));
        menu.Items.Add(MenuItem("Show in Explorer", "", ViewModel.ShowInExplorerCommand, row));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(MenuItem($"Delete{suffix}", "", ViewModel.DeleteCommand, row, "Del"));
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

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

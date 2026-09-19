using System.ComponentModel;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Organizer.App.Services;
using Organizer.App.ViewModels;
using Organizer.App.Views;
using Organizer.Core.Settings;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Graphics;
using Windows.System;

namespace Organizer.App;

/// <summary>
/// Main window: custom title bar with the search box, tree pane, content frame, InfoBar area and
/// status bar. Keeps the TreeView selection in sync with <see cref="MainViewModel.SelectedNode"/>,
/// hosts the keyboard shortcuts and persists its placement.
/// </summary>
public sealed partial class MainWindow : Window
{
    private const int DefaultWidth = 1200;
    private const int DefaultHeight = 800;
    private const VirtualKey CommaKey = (VirtualKey)0xBC; // VK_OEM_COMMA

    private readonly ISettingsService _settings;
    private readonly ThemeService _theme;
    private readonly DialogService _dialogs;
    private readonly NavigationService _navigation;
    private readonly ILogger<MainWindow> _logger;
    private ListView? _treeList; // the TreeView's inner list, for drop hit-testing
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<TreeViewItem, object> _dropHooked = new();
    private DragEventArgs? _lastDrop;
    private RectInt32 _normalBounds;
    private TreeNodeViewModel? _pendingSelection;
    private readonly TaskCompletionSource _loaded = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _activatedOnce;
    private bool _closeApproved;

    public MainWindow(
        MainViewModel viewModel,
        SearchViewModel search,
        ISettingsService settings,
        ThemeService theme,
        DialogService dialogs,
        NavigationService navigation,
        ILogger<MainWindow> logger)
    {
        ViewModel = viewModel;
        Search = search;
        _settings = settings;
        _theme = theme;
        _dialogs = dialogs;
        _navigation = navigation;
        _logger = logger;

        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        if (MicaController.IsSupported())
        {
            SystemBackdrop = new MicaBackdrop();
        }

        string icon = Path.Combine(AppContext.BaseDirectory, "Assets", "Organizer.ico");
        if (File.Exists(icon))
        {
            AppWindow.SetIcon(icon);
        }

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = 640;
            presenter.PreferredMinimumHeight = 420;
        }

        RestorePlacement(_settings.Current.Window);
        _theme.Attach(this);
        _navigation.Attach(ContentFrame);

        Root.KeyboardAccelerators.Add(new KeyboardAccelerator { Key = CommaKey, Modifiers = VirtualKeyModifiers.Control }.With(SettingsAccelerator_Invoked));
        foreach (KeyboardAccelerator accelerator in Tree.KeyboardAccelerators)
        {
            // F2 / Del act on the tree only while it has focus; the list page handles its own rows.
            accelerator.ScopeOwner = Tree;
        }

        Root.Loaded += OnRootLoaded;
        ViewModel.SelectionRequested += OnSelectionRequested;

        // Drag events over the gaps between rows are raised on the TreeView; those over a row are raised
        // on the TreeViewItem and do not bubble out of it (see TreeItem_Loaded). Both arrive marked handled
        // by the built-in reorder code, hence handledEventsToo; the hovered node is resolved by position.
        Tree.AddHandler(UIElement.DragOverEvent, new DragEventHandler(Tree_DragOver), handledEventsToo: true);
        Tree.AddHandler(UIElement.DropEvent, new DragEventHandler(Tree_Drop), handledEventsToo: true);

        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        AppWindow.Changed += OnAppWindowChanged;
        AppWindow.Closing += OnClosing;
    }

    public MainViewModel ViewModel { get; }

    public SearchViewModel Search { get; }

    // ----- window lifecycle ---------------------------------------------------------------------

    private void OnRootLoaded(object sender, RoutedEventArgs e)
    {
        _dialogs.XamlRoot = Root.XamlRoot;
        UpdateTitleBarInsets();
        UpdateTitleBarPassthrough();
        RememberPlacement();
        // Keyboard shortcuts need the focus inside the XAML tree; give it to the tree until the user clicks somewhere.
        if (FocusManager.GetFocusedElement(Root.XamlRoot) is null)
        {
            Tree.Focus(FocusState.Programmatic);
        }

        _loaded.TrySetResult();
    }

    /// <summary>True while the window is on screen (possibly minimized); false before the first activation and while hidden in the tray.</summary>
    public bool IsShown => _activatedOnce && AppWindow.IsVisible;

    /// <summary>
    /// Shows the window (first activation, or back from the tray / the taskbar) in front and waits until
    /// its content is loaded, so callers can open dialogs right away.
    /// </summary>
    public Task ShowAsync()
    {
        if (!_activatedOnce)
        {
            _activatedOnce = true;
            Activate(); // shows the window at the restored placement
        }
        else
        {
            if (!AppWindow.IsVisible)
            {
                AppWindow.Show();
            }

            if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized })
            {
                NativeMethods.ShowWindow(WinRT.Interop.WindowNative.GetWindowHandle(this), NativeMethods.SW_RESTORE);
            }

            Activate();
        }

        return _loaded.Task;
    }

    /// <summary>Hides the window; the tray icon brings it back with the same placement.</summary>
    public void HideToTray()
    {
        if (!_activatedOnce || !AppWindow.IsVisible)
        {
            return;
        }

        RememberPlacement();
        AppWindow.Hide();
        _logger.LogInformation("Main window hidden to the tray");
    }

    /// <summary>Closes for real (the Closing handler lets it through); the app has shut down already.</summary>
    public void CloseNow()
    {
        _closeApproved = true;
        Close();
    }

    private static class NativeMethods
    {
        public const int SW_RESTORE = 9;

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        public static extern bool ShowWindow(nint hWnd, int nCmdShow);
    }

    private void AppTitleBar_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateTitleBarPassthrough();

    private void SearchBox_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateTitleBarPassthrough();

    /// <summary>
    /// The title bar is one drag region; the search box inside it must still get the mouse, so its
    /// bounds (in physical pixels) are registered as a pass-through region whenever they change.
    /// </summary>
    private void UpdateTitleBarPassthrough()
    {
        if (!SearchBox.IsLoaded || SearchBox.ActualWidth <= 0)
        {
            return;
        }

        double scale = Root.XamlRoot?.RasterizationScale ?? 1.0;
        Rect bounds = SearchBox.TransformToVisual(null).TransformBounds(new Rect(0, 0, SearchBox.ActualWidth, SearchBox.ActualHeight));
        var region = new RectInt32(
            (int)Math.Floor(bounds.X * scale),
            (int)Math.Floor(bounds.Y * scale),
            (int)Math.Ceiling(bounds.Width * scale),
            (int)Math.Ceiling(bounds.Height * scale));
        InputNonClientPointerSource.GetForWindowId(AppWindow.Id).SetRegionRects(NonClientRegionKind.Passthrough, [region]);
    }

    public void RememberPlacement()
    {
        WindowPlacement? placement = CapturePlacement();
        if (placement is not null)
        {
            ViewModel.SaveWindowPlacement(placement);
        }
    }

    private void UpdateTitleBarInsets()
    {
        double scale = Root.XamlRoot?.RasterizationScale ?? 1.0;
        AppWindowTitleBar titleBar = AppWindow.TitleBar;
        LeftPaddingColumn.Width = new GridLength(Math.Max(0, titleBar.LeftInset / scale));
        RightPaddingColumn.Width = new GridLength(Math.Max(0, titleBar.RightInset / scale));
    }

    private void RestorePlacement(WindowPlacement? placement)
    {
        if (placement is null)
        {
            AppWindow.Resize(new SizeInt32(DefaultWidth, DefaultHeight));
            _normalBounds = new RectInt32(AppWindow.Position.X, AppWindow.Position.Y, DefaultWidth, DefaultHeight);
            return;
        }

        var rect = new RectInt32(placement.X, placement.Y, placement.Width, placement.Height);
        RectInt32 work = DisplayArea.GetFromRect(rect, DisplayAreaFallback.Nearest).WorkArea;
        const int margin = 100;
        bool visible = rect.X + rect.Width > work.X + margin
            && rect.X < work.X + work.Width - margin
            && rect.Y >= work.Y - 8
            && rect.Y < work.Y + work.Height - margin;
        if (!visible)
        {
            rect = new RectInt32(
                work.X + 48,
                work.Y + 48,
                Math.Clamp(rect.Width, 640, Math.Max(640, work.Width - 96)),
                Math.Clamp(rect.Height, 420, Math.Max(420, work.Height - 96)));
        }

        _normalBounds = rect;
        AppWindow.MoveAndResize(rect);
        if (placement.IsMaximized && AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.Maximize();
        }
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (!args.DidPositionChange && !args.DidSizeChange && !args.DidPresenterChange)
        {
            return;
        }

        if (args.DidSizeChange)
        {
            UpdateTitleBarInsets();
            UpdateTitleBarPassthrough();
        }

        RememberPlacement();
    }

    private WindowPlacement? CapturePlacement()
    {
        if (AppWindow.Presenter is not OverlappedPresenter presenter || presenter.State == OverlappedPresenterState.Minimized)
        {
            return null;
        }

        if (presenter.State == OverlappedPresenterState.Restored)
        {
            _normalBounds = new RectInt32(AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width, AppWindow.Size.Height);
        }

        return new WindowPlacement
        {
            X = _normalBounds.X,
            Y = _normalBounds.Y,
            Width = _normalBounds.Width,
            Height = _normalBounds.Height,
            IsMaximized = presenter.State == OverlappedPresenterState.Maximized,
        };
    }

    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_closeApproved)
        {
            return;
        }

        // The close button and Alt+F4 hide the window when "minimize to tray" is on (the editor keeps
        // its unsaved changes); otherwise, and for Exit, the App shuts everything down and calls CloseNow.
        args.Cancel = true;
        if (_settings.Current.MinimizeToTray && App.Current.IsTrayAvailable)
        {
            HideToTray();
            return;
        }

        _ = App.Current.ExitAsync();
    }

    private void ExitButton_Click(object sender, RoutedEventArgs e) => _ = App.Current.ExitAsync();

    // ----- tree selection -----------------------------------------------------------------------

    private void Tree_SelectionChanged(TreeView sender, TreeViewSelectionChangedEventArgs args)
    {
        TreeNodeViewModel? node = args.AddedItems.OfType<TreeNodeViewModel>().FirstOrDefault()
            ?? (args.RemovedItems.Count > 0 ? null : sender.SelectedItem as TreeNodeViewModel);
        _logger.LogDebug("Tree selection changed: +{Added} -{Removed} → {Node}", args.AddedItems.Count, args.RemovedItems.Count, node);
        if (node is null && _pendingSelection is not null)
        {
            return; // the TreeView dropped the selection while we are still trying to select a node programmatically
        }

        if (node is null && ViewModel.SelectedNode is { } current && ViewModel.IsAttached(current))
        {
            // The TreeView dropped its selection on its own (a stale node was removed after a reload, a
            // sibling was re-inserted to reorder it, a drop landed on a row) while the view model still
            // selects a node that is in the tree: put the selection back instead of going home.
            OnSelectionRequested(this, current);
            return;
        }

        ViewModel.SelectedNode = node;
    }

    private void Tree_ItemInvoked(TreeView sender, TreeViewItemInvokedEventArgs args)
    {
        if (args.InvokedItem is not TreeNodeViewModel node)
        {
            return;
        }

        // Clicking selects the row; make sure the view model agrees even when SelectionChanged stays quiet.
        ViewModel.SelectedNode = node;
        if (node.Kind != TreeNodeKind.Project)
        {
            ViewModel.OpenCommand.Execute(node);
        }
    }

    private void OnSelectionRequested(object? sender, TreeNodeViewModel node)
    {
        _pendingSelection = node;
        TrySelect(node, attempts: 20);
    }

    /// <summary>
    /// Selects <paramref name="node"/> in the TreeView. A data-bound TreeView ignores
    /// <see cref="TreeView.SelectedItem"/> for nodes whose container is not realized yet (freshly
    /// expanded ancestors, newly added children), so retry on later dispatcher passes.
    /// </summary>
    private void TrySelect(TreeNodeViewModel node, int attempts)
    {
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (!ReferenceEquals(_pendingSelection, node))
            {
                return; // superseded by a newer request
            }

            if (!ReferenceEquals(ViewModel.SelectedNode, node))
            {
                _pendingSelection = null; // the view model moved on (node removed, selection cleared)
                return;
            }

            if (!ReferenceEquals(Tree.SelectedItem, node))
            {
                Tree.UpdateLayout();
                Tree.SelectedItem = node;
            }

            if (ReferenceEquals(Tree.SelectedItem, node) || attempts <= 1)
            {
                _pendingSelection = null;
                return;
            }

            TrySelect(node, attempts - 1);
        });
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.SelectedNode) && ViewModel.SelectedNode is null && Tree.SelectedItem is not null)
        {
            Tree.SelectedItem = null;
        }
        else if (e.PropertyName == nameof(MainViewModel.WindowTitle))
        {
            Title = ViewModel.WindowTitle; // taskbar / Alt+Tab text
        }
    }

    // ----- inline rename ------------------------------------------------------------------------

    private void RenameBox_Loaded(object sender, RoutedEventArgs e)
    {
        var box = (TextBox)sender;
        if (box.Tag is long)
        {
            return;
        }

        box.Tag = box.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (d, _) =>
        {
            if (d is TextBox t && t.Visibility == Visibility.Visible)
            {
                FocusRenameBox(t);
            }
        });

        if (box.Visibility == Visibility.Visible)
        {
            FocusRenameBox(box);
        }
    }

    /// <summary>
    /// True when the box belongs to the container that currently shows its node. After a node was
    /// moved (remove + insert, see MainViewModel.Reparent) the TreeView keeps the old container in
    /// its recycle pool, still bound to the node: its box must neither take the focus (the live one
    /// would lose it and end the edit at once) nor commit when it loses it.
    /// </summary>
    private bool IsLiveRenameBox(TextBox box)
    {
        if (box.DataContext is not TreeNodeViewModel node)
        {
            return false;
        }

        DependencyObject? current = box;
        while (current is not null and not TreeViewItem)
        {
            current = VisualTreeHelper.GetParent(current);
        }

        return current is TreeViewItem item && ReferenceEquals(Tree.ContainerFromItem(node), item);
    }

    private void RenameBox_Unloaded(object sender, RoutedEventArgs e)
    {
        var box = (TextBox)sender;
        if (box.Tag is long token)
        {
            box.UnregisterPropertyChangedCallback(UIElement.VisibilityProperty, token);
            box.Tag = null;
        }
    }

    private void FocusRenameBox(TextBox box) => DispatcherQueue.TryEnqueue(() =>
    {
        if (box.Visibility == Visibility.Visible && IsLiveRenameBox(box))
        {
            box.Focus(FocusState.Programmatic);
            box.SelectAll();
        }
    });

    private async void RenameBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        var box = (TextBox)sender;
        if (box.DataContext is not TreeNodeViewModel node)
        {
            return;
        }

        switch (e.Key)
        {
            case VirtualKey.Enter:
                e.Handled = true;
                await node.CommitEditAsync();
                Tree.Focus(FocusState.Programmatic);
                break;
            case VirtualKey.Escape:
                e.Handled = true;
                node.CancelEdit();
                Tree.Focus(FocusState.Programmatic);
                break;
        }
    }

    private async void RenameBox_LostFocus(object sender, RoutedEventArgs e)
    {
        var box = (TextBox)sender;
        if (box.DataContext is TreeNodeViewModel node && IsLiveRenameBox(box))
        {
            await node.CommitEditAsync();
        }
    }

    // ----- drag & drop --------------------------------------------------------------------------

    private void Tree_DragItemsStarting(TreeView sender, TreeViewDragItemsStartingEventArgs args)
    {
        var nodes = args.Items.OfType<TreeNodeViewModel>().ToList();
        DragPayload? payload = nodes switch
        {
            [ListNodeVm list] => DragPayload.BeginList(list.Model),
            [FolderNodeVm folder] => DragPayload.BeginFolder(folder.Model),
            _ when nodes.Count > 0 && nodes.All(n => n is ItemNodeVm) => DragPayload.BeginItems(nodes.Cast<ItemNodeVm>().Select(n => n.Model)),
            _ => null, // projects are not draggable; folders only one at a time
        };

        if (payload is null)
        {
            args.Cancel = true;
            return;
        }

        payload.IsTreeDrag = true;
        args.Data.RequestedOperation = DataPackageOperation.Move | DragDropUi.TreeNodeOperation;
    }

    private void Tree_DragItemsCompleted(TreeView sender, TreeViewDragItemsCompletedEventArgs args) => DragPayload.End();

    /// <summary>Hooks the drag events of each container (containers are recycled, so only once per instance).</summary>
    private void TreeItem_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is TreeViewItem item && !_dropHooked.TryGetValue(item, out _))
        {
            _dropHooked.Add(item, new object());
            item.AddHandler(UIElement.DragOverEvent, new DragEventHandler(Tree_DragOver), handledEventsToo: true);
            item.AddHandler(UIElement.DropEvent, new DragEventHandler(Tree_Drop), handledEventsToo: true);
        }
    }

    private void Tree_DragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        DragDropUi.Describe(e, PlanFor(e), OperationFor(DragPayload.Current));
    }

    /// <summary>Tree nodes are accepted as <see cref="DragDropUi.TreeNodeOperation"/> (see there); list rows as Move.</summary>
    private static DataPackageOperation OperationFor(DragPayload? payload) =>
        payload is { IsTreeDrag: true } ? DragDropUi.TreeNodeOperation : DataPackageOperation.Move;

    private void Tree_Drop(object sender, DragEventArgs e)
    {
        if (ReferenceEquals(e, _lastDrop))
        {
            return; // already executed by the container's handler; the event then bubbled to the tree
        }

        _lastDrop = e;
        e.Handled = true;
        DragDropUi.Execute(e, PlanFor(e), OperationFor(DragPayload.Current));
    }

    /// <summary>
    /// The plan for the node under the pointer. The drag events originate at the TreeView, not at
    /// the hovered container, so the container is found geometrically among the realized ones
    /// (the TreeView renders a flat list, one TreeViewItem per visible node).
    /// </summary>
    private DropPlan? PlanFor(DragEventArgs e)
    {
        if (DragPayload.Current is not { } payload)
        {
            return null;
        }

        _treeList ??= FindDescendant<ListView>(Tree);
        if (_treeList?.ItemsPanelRoot is not { } panel)
        {
            return null;
        }

        Point p = e.GetPosition(Tree);
        foreach (UIElement child in panel.Children)
        {
            if (child is not TreeViewItem container || container.ActualHeight <= 0)
            {
                continue;
            }

            Point origin = container.TransformToVisual(Tree).TransformPoint(new Point(0, 0));
            if (p.Y >= origin.Y && p.Y < origin.Y + container.ActualHeight)
            {
                return container.DataContext is TreeNodeViewModel node ? ViewModel.PlanTreeDrop(payload, node) : null;
            }
        }

        return null;
    }

    // ----- context menu: Move to ▸ --------------------------------------------------------------

    /// <summary>The context menu of a node opens: an item's "Move to ▸" gets one entry per other list.</summary>
    private void NodeMenu_Opening(object? sender, object e)
    {
        if (sender is not MenuFlyout flyout || flyout.Target?.DataContext is not ItemNodeVm item)
        {
            return;
        }

        MenuFlyoutSubItem? moveTo = flyout.Items.OfType<MenuFlyoutSubItem>().FirstOrDefault(s => Equals(s.Tag, "move"));
        if (moveTo is null)
        {
            return;
        }

        moveTo.Items.Clear();
        foreach (ListNodeVm list in ViewModel.AllLists.Where(l => !ReferenceEquals(l, item.List)))
        {
            moveTo.Items.Add(new MenuFlyoutItem
            {
                Text = $"{list.Project.Name} / {list.Name}",
                Icon = new FontIcon { Glyph = list.Glyph },
                Command = ViewModel.MoveItemCommand,
                CommandParameter = new MoveItemRequest(item, list),
            });
        }

        if (moveTo.Items.Count == 0)
        {
            moveTo.Items.Add(new MenuFlyoutItem { Text = "No other lists", IsEnabled = false });
        }
    }

    // ----- search box ---------------------------------------------------------------------------

    private void SearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
        {
            Search.TextTyped(sender.Text);
        }
    }

    private async void SearchBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        if (args.ChosenSuggestion is SearchResultVm result)
        {
            sender.Text = "";
            Search.Open(result);
            return;
        }

        await Search.SubmitAsync(args.QueryText);
    }

    private void SearchBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        // Escape with the list closed: clear and hand the focus back to the tree.
        if (e.Key == VirtualKey.Escape && !SearchBox.IsSuggestionListOpen)
        {
            e.Handled = true;
            SearchBox.Text = "";
            Search.TextTyped("");
            Tree.Focus(FocusState.Programmatic);
        }
    }

    /// <summary>Puts the caret into the search box with the existing text selected.</summary>
    public void FocusSearch()
    {
        SearchBox.Focus(FocusState.Keyboard);
        if (FindDescendant<TextBox>(SearchBox) is { } inner)
        {
            inner.SelectAll();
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

            if (FindDescendant<T>(child) is { } nested)
            {
                return nested;
            }
        }

        return null;
    }

    // ----- keyboard -----------------------------------------------------------------------------

    private void SearchAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        FocusSearch();
    }

    /// <summary>Ctrl+F: the open page's own filter when it has one (list pages), otherwise the global search.</summary>
    private void FindAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        if (ContentFrame.Content is IFindTarget target && target.FocusFind())
        {
            return;
        }

        FocusSearch();
    }

    private void NewItemAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        ViewModel.NewItemCommand.Execute(null);
    }

    private void NewProjectAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        ViewModel.NewProjectCommand.Execute(null);
    }

    private void RefreshAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        ViewModel.RefreshCommand.Execute(null);
    }

    private void SettingsAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        ViewModel.OpenSettingsCommand.Execute(null);
    }

    private void RenameAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (IsEditingText())
        {
            return;
        }

        args.Handled = true;
        ViewModel.RenameCommand.Execute(null);
    }

    private void DeleteAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (IsEditingText())
        {
            return;
        }

        args.Handled = true;
        ViewModel.DeleteCommand.Execute(null);
    }

    /// <summary>Ctrl+Z outside a text box: reverts the last move or reorder.</summary>
    private void UndoAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (IsEditingText())
        {
            return; // text boxes have their own undo
        }

        args.Handled = true;
        ViewModel.UndoCommand.Execute(null);
    }

    private bool IsEditingText() => FocusManager.GetFocusedElement(Root.XamlRoot) is TextBox;

    private void InfoBar_Closed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        if (sender.DataContext is InfoMessage message)
        {
            ViewModel.DismissMessage(message);
        }
    }
}

file static class KeyboardAcceleratorExtensions
{
    public static KeyboardAccelerator With(this KeyboardAccelerator accelerator, TypedEventHandler<KeyboardAccelerator, KeyboardAcceleratorInvokedEventArgs> handler)
    {
        accelerator.Invoked += handler;
        return accelerator;
    }
}

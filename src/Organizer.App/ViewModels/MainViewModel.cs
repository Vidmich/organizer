using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml.Controls;
using Organizer.App.Services;
using Organizer.Core;
using Organizer.Core.Model;
using Organizer.Core.Settings;
using Organizer.Mcp.Hosting;
using Organizer.Core.Storage;

namespace Organizer.App.ViewModels;

/// <summary>
/// State behind the main window: the navigation tree, the selection, InfoBar messages and the
/// status bar. Repository events arrive on worker threads and are marshalled through
/// <see cref="IUiDispatcher"/>; everything else runs on the UI thread.
/// </summary>
public sealed partial class MainViewModel : ObservableObject
{
    private const int PersistDelayMs = 750;
    private const int MaxMessages = 4;
    private static readonly TimeSpan AutoCloseDelay = TimeSpan.FromSeconds(6);

    private readonly IWorkspaceService _workspace;
    private readonly ISettingsService _settings;
    private readonly INavigationService _navigation;
    private readonly IDialogService _dialogs;
    private readonly IUiDispatcher _dispatcher;
    private readonly McpController _mcp;
    private readonly ILogger<MainViewModel> _logger;

    private IOrganizerRepository? _repository;
    private CancellationTokenSource? _treePersistCts;
    private CancellationTokenSource? _placementPersistCts;
    private WindowPlacement? _pendingPlacement;
    private TreeExpansion? _pendingExpansion;
    private string? _pendingSelection;
    private bool _suspendPersist;
    private bool _initialized;
    private bool _leaveCheckPending;
    private bool _suppressNavigation;
    private bool _contentFocusRequested;

    [ObservableProperty]
    public partial TreeNodeViewModel? SelectedNode { get; set; }

    [ObservableProperty]
    public partial string DataPath { get; set; } = "";

    [ObservableProperty]
    public partial string StatusText { get; set; } = "";

    /// <summary>Status bar text for the MCP server, following <see cref="McpController.Status"/>.</summary>
    [ObservableProperty]
    public partial string McpStatusText { get; set; } = "MCP: off";

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    /// <summary>Caption of the window: the open item's title (with <c>*</c> while it has unsaved changes) and the app name.</summary>
    [ObservableProperty]
    public partial string WindowTitle { get; set; } = AppTitle;

    public MainViewModel(
        IWorkspaceService workspace,
        ISettingsService settings,
        INavigationService navigation,
        IDialogService dialogs,
        IUiDispatcher dispatcher,
        McpController mcp,
        ILogger<MainViewModel> logger)
    {
        _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _navigation = navigation ?? throw new ArgumentNullException(nameof(navigation));
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _mcp = mcp ?? throw new ArgumentNullException(nameof(mcp));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public static string AppTitle => "Organizer";

    public static string Version => CoreAssembly.Version;

    public ObservableCollection<TreeNodeViewModel> Nodes { get; } = [];

    public ObservableCollection<InfoMessage> Messages { get; } = [];

    /// <summary>Asks the view to expand the ancestors of a node and select it in the TreeView.</summary>
    public event EventHandler<TreeNodeViewModel>? SelectionRequested;

    /// <summary>Every list in the tree, in tree order (used by "Move to ▸").</summary>
    public IEnumerable<ListNodeVm> AllLists => Nodes.SelectMany(p => p.Children).OfType<ListNodeVm>();

    // ----- lifecycle ---------------------------------------------------------------------------

    /// <summary>Startup after the window is shown: opens the data folder from settings and restores the tree state.</summary>
    public async Task InitializeAsync()
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        AppSettings s = _settings.Current;
        _pendingExpansion = new TreeExpansion(s.CollapsedPaths, s.ExpandedPaths);
        _pendingSelection = s.LastSelectedPath;
        UpdateMcpStatus(_mcp.Status);

        _settings.Changed += OnSettingsChanged;
        _workspace.Changed += OnWorkspaceChanged;
        _workspace.SyncFailed += OnSyncFailed;
        _mcp.StatusChanged += OnMcpStatusChanged;

        await OpenWorkspaceAsync(s.DataPath);
        await _mcp.StartAsync();
    }

    /// <summary>Flushes pending settings and closes the data folder. Called from the window's Closing handler.</summary>
    public async Task ShutdownAsync()
    {
        _treePersistCts?.Cancel();
        _placementPersistCts?.Cancel();
        await PersistTreeStateAsync();
        await PersistPlacementAsync();
        _settings.Changed -= OnSettingsChanged;
        _workspace.Changed -= OnWorkspaceChanged;
        _workspace.SyncFailed -= OnSyncFailed;
        _mcp.StatusChanged -= OnMcpStatusChanged;
        await _mcp.ShutdownAsync();
        _workspace.Close();
    }

    private async Task OpenWorkspaceAsync(string dataPath)
    {
        IsLoading = true;
        try
        {
            await _workspace.OpenAsync(dataPath);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Cannot open data folder {Path}", dataPath);
            DataPath = dataPath;
            ShowMessage(InfoBarSeverity.Error, "Cannot open the data folder", $"{dataPath}\n{ex.Message}");
        }
        finally
        {
            IsLoading = false;
        }
    }

    private void OnWorkspaceChanged(object? sender, EventArgs e) => _dispatcher.Post(() =>
    {
        if (_repository is not null)
        {
            _repository.Changed -= OnRepositoryChanged;
        }

        _repository = _workspace.Repository;
        if (_repository is not null)
        {
            _repository.Changed += OnRepositoryChanged;
        }

        DataPath = _workspace.DataPath ?? _settings.Current.DataPath;
        RebuildTree();
    });

    private void OnSyncFailed(object? sender, Exception ex) => _dispatcher.Post(() =>
        ShowMessage(InfoBarSeverity.Error, "Changes on disk could not be applied", ex.Message + " Press F5 to reload."));

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e) => _dispatcher.Post(async () =>
    {
        if (e.Contains(nameof(AppSettings.McpEnabled)) || e.Contains(nameof(AppSettings.McpPort)))
        {
            UpdateMcpStatus(_mcp.Status);
        }

        if (e.Contains(nameof(AppSettings.DataPath)) && !PathGuard.PathComparer.Equals(_workspace.DataPath, e.Current.DataPath))
        {
            _pendingSelection = null;
            _pendingExpansion = null;
            await OpenWorkspaceAsync(e.Current.DataPath);
        }
    });

    private void OnMcpStatusChanged(object? sender, McpServerStatus status) => _dispatcher.Post(() => UpdateMcpStatus(status));

    private void UpdateMcpStatus(McpServerStatus status) => McpStatusText = McpController.Describe(status, _settings.Current.McpEnabled);

    // ----- tree building ------------------------------------------------------------------------

    private void RebuildTree()
    {
        TreeExpansion expansion = _pendingExpansion ?? CurrentExpansion();
        string? selectedPath = _pendingSelection ?? SelectedNode?.Path;
        _pendingExpansion = null;
        _pendingSelection = null;

        // Replacing the nodes makes the TreeView drop its selection; that must not navigate away
        // (the page may show an item with unsaved changes), the reselection below decides.
        bool loaded = _repository is not null;
        _suspendPersist = true;
        _suppressNavigation = true;
        try
        {
            Nodes.Clear();
            if (loaded)
            {
                foreach (Project project in _repository!.Projects)
                {
                    var node = new ProjectNodeVm(this, project);
                    node.Rebuild();
                    Nodes.Add(node);
                }

                ApplyExpansion(expansion);
            }
            else
            {
                SelectedNode = null;
            }

            UpdateStatus();
        }
        finally
        {
            _suspendPersist = false;
            _suppressNavigation = false;
        }

        if (loaded)
        {
            ReselectQuietly(selectedPath is null ? null : FindNode(selectedPath));
            _ = ReapplyExpansionAsync(expansion);
        }
        else
        {
            _ = NavigateAsync(null, null);
        }
    }

    /// <summary>
    /// The TreeView recycles its containers, and a recycled container pushes its collapsed state
    /// into the new node through the two-way binding. Expand the nodes again once the containers
    /// exist (as <paramref name="expansion"/> says), then make sure the selection is shown.
    /// </summary>
    private async Task ReapplyExpansionAsync(TreeExpansion expansion)
    {
        await Task.Delay(150);
        _suspendPersist = true;
        try
        {
            ApplyExpansion(expansion);
        }
        finally
        {
            _suspendPersist = false;
        }

        if (SelectedNode is not null)
        {
            SelectionRequested?.Invoke(this, SelectedNode);
        }
    }

    /// <summary>Sets every project, list, milestone and folder node to what <paramref name="expansion"/> says (its default when nothing was recorded).</summary>
    private void ApplyExpansion(TreeExpansion expansion)
    {
        foreach (ProjectNodeVm project in Nodes.OfType<ProjectNodeVm>())
        {
            Expand(project);
            foreach (ListNodeVm list in project.Children.OfType<ListNodeVm>())
            {
                Expand(list);
                foreach (TreeNodeViewModel container in list.Containers.ToList())
                {
                    Expand(container);
                }
            }
        }

        void Expand(TreeNodeViewModel node)
        {
            bool expanded = expansion.For(node);
            if (node.IsExpanded != expanded)
            {
                node.IsExpanded = expanded;
            }
        }
    }

    private void RebuildProject(Project project)
    {
        ProjectNodeVm? node = FindProjectNode(project);
        if (node is null)
        {
            EnsureProjectNode(project);
            return;
        }

        (string? selectedPath, bool concerned) = SelectionUnder(node);
        TreeExpansion expansion = CurrentExpansion();
        _suspendPersist = true;
        _suppressNavigation = true;
        try
        {
            node.Refresh();
            node.Rebuild();
            Resort(Nodes, node, TreeOrder.Projects);
        }
        finally
        {
            _suspendPersist = false;
            _suppressNavigation = false;
        }

        ReselectAfterRebuild(selectedPath, concerned);
        _ = ReapplyExpansionAsync(expansion);
    }

    private void RebuildList(ItemList list)
    {
        ListNodeVm? node = FindListNode(list);
        if (node is null)
        {
            EnsureListNode(list);
            return;
        }

        (string? selectedPath, bool concerned) = SelectionUnder(node);
        TreeExpansion expansion = CurrentExpansion();
        _suspendPersist = true;
        _suppressNavigation = true;
        try
        {
            node.Refresh();
            node.Rebuild();
            Resort(node.Project.Children, node, TreeOrder.Lists);
        }
        finally
        {
            _suspendPersist = false;
            _suppressNavigation = false;
        }

        ReselectAfterRebuild(selectedPath, concerned);
        _ = ReapplyExpansionAsync(expansion);
    }

    /// <summary>The selected node's path and whether it is <paramref name="node"/> or one of its descendants.</summary>
    private (string? Path, bool Concerned) SelectionUnder(TreeNodeViewModel node) =>
        (SelectedNode?.Path, SelectedNode is not null && (ReferenceEquals(SelectedNode, node) || node.IsAncestorOf(SelectedNode)));

    /// <summary>After a subtree was rebuilt the selected node instance may be gone; re-resolve it by path.</summary>
    private void ReselectAfterRebuild(string? selectedPath, bool concerned)
    {
        if (concerned && selectedPath is not null)
        {
            ReselectQuietly(FindNode(selectedPath));
        }
    }

    /// <summary>
    /// Selects the node that replaces the previous selection after a rebuild. The page is only
    /// re-navigated when it does not already show the node's model; when the node is gone, an open
    /// item editor stays (it shows its own "deleted" state), only a list page falls back to the start page.
    /// </summary>
    private void ReselectQuietly(TreeNodeViewModel? node)
    {
        _suppressNavigation = true;
        try
        {
            SelectNode(node);
        }
        finally
        {
            _suppressNavigation = false;
        }

        if (node is not null)
        {
            _ = NavigateAsync(null, node);
        }
        else if (_navigation.CurrentTarget is ItemList)
        {
            _ = NavigateAsync(null, null);
        }
    }

    private ProjectNodeVm EnsureProjectNode(Project project)
    {
        ProjectNodeVm? node = FindProjectNode(project);
        if (node is null)
        {
            node = new ProjectNodeVm(this, project);
            node.Rebuild();
            InsertSorted(Nodes, node, TreeOrder.Projects);
            _ = SettleExpansionAsync(node, expanded: true);
        }

        return node;
    }

    /// <summary>
    /// Sets the expansion of a node that was just inserted. New project and list nodes start open
    /// (see <see cref="AppSettings.CollapsedPaths"/>), but setting that once is not enough: the
    /// container the TreeView realizes afterwards pushes its own (collapsed) state through the
    /// two-way binding, so the value is applied again once that has happened.
    /// </summary>
    private static async Task SettleExpansionAsync(TreeNodeViewModel node, bool expanded)
    {
        node.IsExpanded = expanded;
        await Task.Delay(150);
        node.IsExpanded = expanded;
    }

    /// <summary>Finds the node of <paramref name="list"/>, creating it (open unless <paramref name="expanded"/> says otherwise) when it is missing.</summary>
    private ListNodeVm? EnsureListNode(ItemList list, bool expanded = true)
    {
        ProjectNodeVm? project = FindProjectNode(list.Project);
        if (project is null)
        {
            return null;
        }

        ListNodeVm? node = project.FindList(list);
        if (node is null)
        {
            node = new ListNodeVm(this, project, list);
            node.Rebuild();
            InsertSorted(project.Children, node, TreeOrder.Lists);
            _ = SettleExpansionAsync(node, expanded);
        }

        return node;
    }

    private ItemNodeVm? EnsureItemNode(ItemList list, Item item)
    {
        ListNodeVm? listNode = EnsureListNode(list);
        if (listNode is null)
        {
            return null;
        }

        ItemNodeVm? node = listNode.FindItem(item);
        if (item.IsArchived)
        {
            // Archived issues stay out of the tree. One that was just archived from its own page
            // loses its node but keeps its page (RemoveNode leaves the page alone when it shows the item).
            RemoveNode(node, keepPage: true);
            return null;
        }

        TreeNodeViewModel parent = listNode.ParentFor(item);
        if (node is null)
        {
            node = new ItemNodeVm(this, listNode, parent, item);
            InsertSorted(parent.Children, node, TreeOrder.Items);
            ShowNewChild(parent);
            if (SelectedNode is null && _navigation.IsCurrent(item))
            {
                SelectNodeQuietly(node); // un-archived from its own page: the node is back, point the tree at it again
            }
        }
        else
        {
            if (!ReferenceEquals(node.Model, item))
            {
                node.Model = item;
            }
            else
            {
                node.Refresh();
            }

            if (ReferenceEquals(node.Parent, parent))
            {
                Resort(parent.Children, node, TreeOrder.Items);
            }
            else
            {
                Reparent(node, parent); // the item was moved to another milestone / note (or to the top level)
            }
        }

        // A container adopts the items already pointing at it (an item saved before its parent
        // arrived, or a task that just became a milestone); a node that stopped being a container
        // lets its children go where their links say (the list level).
        if (node.CanHoldItems)
        {
            foreach (ItemNodeVm child in listNode.Items.Where(i => !ReferenceEquals(i.Parent, node) && ReferenceEquals(listNode.ParentFor(i.Model), node)).ToList())
            {
                Reparent(child, node);
            }
        }
        else if (node.Children.Count > 0)
        {
            foreach (ItemNodeVm child in node.Children.OfType<ItemNodeVm>().ToList())
            {
                Reparent(child, listNode.ParentFor(child.Model));
            }
        }

        listNode.Refresh();
        return node;
    }

    /// <summary>Adds or updates the node of a folder (and, recursively, of the folders below it); moves it when its parent changed.</summary>
    private FolderNodeVm? EnsureFolderNode(ItemList list, NoteFolder folder)
    {
        ListNodeVm? listNode = EnsureListNode(list);
        if (listNode is null)
        {
            return null;
        }

        FolderNodeVm? node = listNode.FindFolder(folder);
        TreeNodeViewModel parent = listNode.ParentFor(folder);
        if (node is null)
        {
            node = new FolderNodeVm(this, listNode, parent, folder);
            InsertSorted(parent.Children, node, TreeOrder.Items);
            ShowNewChild(parent);
        }
        else
        {
            node.Refresh();
            if (ReferenceEquals(node.Parent, parent))
            {
                Resort(parent.Children, node, TreeOrder.Items);
            }
            else
            {
                Reparent(node, parent);
            }
        }

        foreach (NoteFolder child in folder.Folders)
        {
            EnsureFolderNode(list, child);
        }

        RefreshSubtree(node); // paths of the notes and folders below changed with a rename / move
        listNode.Refresh();
        return node;
    }

    /// <summary>
    /// Moves <paramref name="node"/> under <paramref name="parent"/> (a milestone, a folder or the
    /// list) as remove + insert, keeping a selection on it or below it without navigating (as in
    /// <see cref="MoveSibling"/>).
    /// </summary>
    private void Reparent(TreeNodeViewModel node, TreeNodeViewModel parent)
    {
        TreeNodeViewModel? selected = SelectedNode;
        bool concerned = selected is not null && (ReferenceEquals(selected, node) || node.IsAncestorOf(selected));
        _suppressNavigation = true;
        try
        {
            node.Parent?.Children.Remove(node);
            node.Parent = parent;
            InsertSorted(parent.Children, node, TreeOrder.Items);
            ShowNewChild(parent);
            if (concerned)
            {
                SelectNode(selected);
            }
        }
        finally
        {
            _suppressNavigation = false;
        }
    }

    /// <summary>A milestone or folder that just received a node is opened so the node is visible; lists are left as they are.</summary>
    private static void ShowNewChild(TreeNodeViewModel parent)
    {
        if (parent is (ItemNodeVm or FolderNodeVm) and { IsExpanded: false })
        {
            _ = SettleExpansionAsync(parent, expanded: true);
        }
    }

    /// <summary>Sorts a list's items at every level (the list's children and each container's).</summary>
    private void SortItems(ListNodeVm list)
    {
        SortAll(list.Children, TreeOrder.Items);
        foreach (TreeNodeViewModel container in list.Containers.ToList())
        {
            SortAll(container.Children, TreeOrder.Items);
        }
    }

    /// <summary>
    /// Removes a node from the tree. When it (or an ancestor) is selected the selection is cleared;
    /// with <paramref name="keepPage"/> the open item editor stays on screen in its read-only
    /// "deleted" state instead of falling back to the start page (external deletes, task 04).
    /// </summary>
    private void RemoveNode(TreeNodeViewModel? node, bool keepPage = false)
    {
        if (node is null)
        {
            return;
        }

        if (node is ItemNodeVm { Children.Count: > 0 } container)
        {
            // Deleting a milestone leaves its tasks in the list, unscheduled (their parent link now
            // points nowhere, see ItemTree.ParentOf). A deleted folder takes its contents with it.
            foreach (TreeNodeViewModel child in container.Children.ToList())
            {
                Reparent(child, container.List);
            }
        }

        if (SelectedNode is not null && (ReferenceEquals(SelectedNode, node) || node.IsAncestorOf(SelectedNode)))
        {
            _suppressNavigation = keepPage && SelectedNode is ItemNodeVm item && _navigation.IsCurrent(item.Model);
            try
            {
                SelectedNode = null;
            }
            finally
            {
                _suppressNavigation = false;
            }
        }

        ObservableCollection<TreeNodeViewModel> siblings = node.Parent?.Children ?? Nodes;
        bool parentExpanded = node.Parent?.IsExpanded ?? false;
        siblings.Remove(node);
        node.Parent?.Refresh();
        if (parentExpanded && node.Parent is ListNodeVm { IsExpanded: false, Children.Count: > 0 } list)
        {
            // Removing the last item collapsed the list (the TreeView pushes that through the two-way
            // binding); Refresh() just put the "+ New item" placeholder in, so show it.
            list.IsExpanded = true;
        }
    }

    private ProjectNodeVm? FindProjectNode(Project project) =>
        Nodes.OfType<ProjectNodeVm>().FirstOrDefault(n => ReferenceEquals(n.Model, project))
        ?? Nodes.OfType<ProjectNodeVm>().FirstOrDefault(n => n.Model.Name.Equals(project.Name, StringComparison.OrdinalIgnoreCase));

    private ListNodeVm? FindListNode(ItemList list) => FindProjectNode(list.Project)?.FindList(list);

    /// <summary>Resolves a tree path (<c>Project</c>, <c>Project/List</c>, <c>Project/List/12</c>, <c>Project/List/Recipes/Sweet</c> for a folder).</summary>
    public TreeNodeViewModel? FindNode(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        string[] parts = path.Split('/', 3);
        ProjectNodeVm? project = Nodes.OfType<ProjectNodeVm>()
            .FirstOrDefault(n => n.Model.Name.Equals(parts[0], StringComparison.OrdinalIgnoreCase));
        if (project is null || parts.Length == 1)
        {
            return project;
        }

        ListNodeVm? list = project.Children.OfType<ListNodeVm>()
            .FirstOrDefault(n => n.Model.Name.Equals(parts[1], StringComparison.OrdinalIgnoreCase));
        if (list is null || parts.Length == 2)
        {
            return list;
        }

        return int.TryParse(parts[2], out int id) ? list.FindItem(id) : list.FindFolder(parts[2]);
    }

    private static void InsertSorted(ObservableCollection<TreeNodeViewModel> siblings, TreeNodeViewModel node, Comparison<TreeNodeViewModel> order) =>
        TreeOrder.Insert(siblings, node, order);

    private void Resort(ObservableCollection<TreeNodeViewModel> siblings, TreeNodeViewModel node, Comparison<TreeNodeViewModel> order)
    {
        int oldIndex = siblings.IndexOf(node);
        if (oldIndex < 0)
        {
            return;
        }

        int newIndex = 0;
        for (int i = 0; i < siblings.Count; i++)
        {
            if (i != oldIndex && order(siblings[i], node) <= 0)
            {
                newIndex++;
            }
        }

        if (newIndex != oldIndex)
        {
            MoveSibling(siblings, oldIndex, newIndex);
        }
    }

    private void SortAll(ObservableCollection<TreeNodeViewModel> siblings, Comparison<TreeNodeViewModel> order)
    {
        var sorted = siblings.ToList();
        sorted.Sort(order);
        for (int target = 0; target < sorted.Count; target++)
        {
            int current = siblings.IndexOf(sorted[target]);
            if (current != target)
            {
                MoveSibling(siblings, current, target);
            }
        }
    }

    /// <summary>
    /// Moves a node among its siblings as remove + insert: the TreeView ignores
    /// <see cref="ObservableCollection{T}.Move"/>, and the removal makes it drop the selection, so
    /// a selected node (or descendant) is re-selected without navigating.
    /// </summary>
    private void MoveSibling(ObservableCollection<TreeNodeViewModel> siblings, int from, int to)
    {
        TreeNodeViewModel node = siblings[from];
        TreeNodeViewModel? selected = SelectedNode;
        bool concerned = selected is not null && (ReferenceEquals(selected, node) || node.IsAncestorOf(selected));
        _suppressNavigation = true;
        try
        {
            siblings.RemoveAt(from);
            siblings.Insert(to, node);
            if (concerned)
            {
                SelectNode(selected);
            }
        }
        finally
        {
            _suppressNavigation = false;
        }
    }

    /// <summary>True while <paramref name="node"/> hangs off <see cref="Nodes"/> (it may have been removed by a rebuild).</summary>
    public bool IsAttached(TreeNodeViewModel node)
    {
        TreeNodeViewModel current = node;
        while (current.Parent is { } parent)
        {
            if (!parent.Children.Contains(current))
            {
                return false;
            }

            current = parent;
        }

        return Nodes.Contains(current);
    }

    // ----- repository events --------------------------------------------------------------------

    private void OnRepositoryChanged(object? sender, RepositoryChangedEventArgs e) => _dispatcher.Post(() =>
    {
        if (!ReferenceEquals(sender, _repository))
        {
            return;
        }

        try
        {
            ApplyChange(e);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Applying repository change {Change} to the tree failed", e);
            ShowMessage(InfoBarSeverity.Warning, "The tree may be out of date", "Press F5 to reload.");
        }
    });

    private void ApplyChange(RepositoryChangedEventArgs e)
    {
        switch (e.Kind)
        {
            case ChangeKind.Reset:
                ClearUndo();
                RebuildTree();
                if (e.IsExternal)
                {
                    ShowMessage(InfoBarSeverity.Informational, "Reloaded", "The data folder was reloaded after changes on disk.");
                }

                break;

            case ChangeKind.ProjectAdded:
                EnsureProjectNode(e.Project!);
                break;

            case ChangeKind.ProjectRenamed:
                if (FindProjectNode(e.Project!) is { } renamedProject)
                {
                    RefreshSubtree(renamedProject);
                    Resort(Nodes, renamedProject, TreeOrder.Projects);
                }

                break;

            case ChangeKind.ProjectRemoved:
                RemoveNode(FindProjectNode(e.Project!));
                break;

            case ChangeKind.ListAdded:
                EnsureListNode(e.List!);
                break;

            case ChangeKind.ListRenamed:
                if (FindListNode(e.List!) is { } renamedList)
                {
                    RefreshSubtree(renamedList);
                    Resort(renamedList.Project.Children, renamedList, TreeOrder.Lists);
                }

                break;

            case ChangeKind.ListRemoved:
                RemoveNode(FindListNode(e.List!));
                break;

            case ChangeKind.ListMoved:
                RelocateListNode(e.List!, e.PreviousProject);
                break;

            case ChangeKind.ListsReordered:
                if (FindProjectNode(e.Project!) is { } reorderedProject)
                {
                    SortAll(reorderedProject.Children, TreeOrder.Lists);
                }

                break;

            case ChangeKind.ItemAdded:
            case ChangeKind.ItemChanged:
                if (e.PreviousItem is not null && !ReferenceEquals(e.PreviousItem, e.Item)
                    && FindListNode(e.List!)?.FindItem(e.PreviousItem) is { } replaced && !ReferenceEquals(replaced.Model, e.Item))
                {
                    // An external reload replaced the instance: re-point the existing node.
                    replaced.Model = e.Item!;
                }

                EnsureItemNode(e.List!, e.Item!);
                break;

            case ChangeKind.ItemRemoved:
                RemoveNode(FindListNode(e.List!)?.FindItem(e.Item!), keepPage: e.IsExternal);
                break;

            case ChangeKind.ItemMoved:
                bool wasSelected = SelectedNode is ItemNodeVm moved && ReferenceEquals(moved.Model, e.PreviousItem);
                if (e.PreviousList is not null && e.PreviousItem is not null)
                {
                    RemoveNode(FindListNode(e.PreviousList)?.FindItem(e.PreviousItem));
                }

                ItemNodeVm? target = EnsureItemNode(e.List!, e.Item!);
                if (wasSelected && target is not null)
                {
                    SelectNode(target);
                }

                break;

            case ChangeKind.ItemsReordered:
                if (FindListNode(e.List!) is { } reordered)
                {
                    SortItems(reordered);
                }

                break;

            case ChangeKind.FolderAdded:
            case ChangeKind.FolderRenamed:
            case ChangeKind.FolderMoved:
            case ChangeKind.FolderChanged:
                EnsureFolderNode(e.List!, e.Folder!);
                if (e.Kind is ChangeKind.FolderRenamed or ChangeKind.FolderMoved)
                {
                    SchedulePersistTreeState(); // the paths below the folder changed
                    if (_navigation.IsCurrent(e.Folder))
                    {
                        _navigation.Refresh();
                    }
                }

                break;

            case ChangeKind.FolderRemoved:
                RemoveNode(FindListNode(e.List!)?.FindFolder(e.Folder!));
                break;

            case ChangeKind.StructureChanged:
                if (e.List is null)
                {
                    RebuildProject(e.Project!);
                }
                else
                {
                    RebuildList(e.List);
                }

                if (e.IsExternal)
                {
                    ShowMessage(InfoBarSeverity.Informational, "Updated from disk", $"'{e.List?.Name ?? e.Project?.Name}' was reloaded after changes on disk.");
                }

                break;
        }

        UpdateStatus();
        if (e.Kind is ChangeKind.ProjectRenamed or ChangeKind.ListRenamed or ChangeKind.ListMoved)
        {
            SchedulePersistTreeState();
        }

        // List and item pages track the repository themselves (ListPageViewModel, ItemPageViewModel),
        // so no page is re-shown here.
    }

    /// <summary>
    /// A list moved to another project: its node is recreated under the new project node. The
    /// selection (list or one of its items) and the expansion follow; the page is not re-navigated
    /// because it still shows the same model instance.
    /// </summary>
    private void RelocateListNode(ItemList list, Project? previousProject)
    {
        ListNodeVm? old = previousProject is null ? null : FindProjectNode(previousProject)?.FindList(list);
        old ??= Nodes.OfType<ProjectNodeVm>().Select(p => p.FindList(list)).FirstOrDefault(n => n is not null);
        if (old is not null && ReferenceEquals(old.Project.Model, list.Project))
        {
            return; // already under the right project (rebuilt by a Reset in between)
        }

        int? selectedId = SelectedNode is ItemNodeVm { List: { } selectedList } item && ReferenceEquals(selectedList, old) ? item.Model.Id : null;
        bool listSelected = SelectedNode is not null && ReferenceEquals(SelectedNode, old);
        bool expanded = old?.IsExpanded ?? true;

        _suppressNavigation = true;
        _suspendPersist = true;
        try
        {
            RemoveNode(old);
            ListNodeVm? node = EnsureListNode(list, expanded);
            if (node is null)
            {
                return;
            }

            node.Project.IsExpanded = true;
            if (listSelected)
            {
                SelectNode(node);
            }
            else if (selectedId is { } id && node.FindItem(id) is { } itemNode)
            {
                SelectNode(itemNode);
            }
        }
        finally
        {
            _suppressNavigation = false;
            _suspendPersist = false;
        }
    }

    private static void RefreshSubtree(TreeNodeViewModel node)
    {
        node.Refresh();
        foreach (TreeNodeViewModel descendant in node.Descendants())
        {
            descendant.Refresh();
        }
    }

    private void UpdateStatus()
    {
        int projects = Nodes.Count;
        int lists = 0;
        int items = 0;
        foreach (ProjectNodeVm project in Nodes.OfType<ProjectNodeVm>())
        {
            lists += project.Children.Count;
            foreach (ListNodeVm list in project.Children.OfType<ListNodeVm>())
            {
                items += list.ItemCount;
            }
        }

        StatusText = _repository is null ? "No data folder open" : $"{Plural(projects, "project")} · {Plural(lists, "list")} · {Plural(items, "item")}";
    }

    private static string Plural(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";

    // ----- selection & navigation ----------------------------------------------------------------

    partial void OnSelectedNodeChanged(TreeNodeViewModel? oldValue, TreeNodeViewModel? newValue)
    {
        if (!_suppressNavigation)
        {
            _ = NavigateAsync(oldValue, newValue);
        }

        SchedulePersistTreeState();
    }

    /// <summary>
    /// Shows the page of <paramref name="node"/>. When the current page has unsaved changes it may
    /// ask the user first; on Cancel the selection goes back to <paramref name="previous"/>.
    /// </summary>
    private async Task NavigateAsync(TreeNodeViewModel? previous, TreeNodeViewModel? node)
    {
        try
        {
            if (!_navigation.IsCurrent(TargetOf(node)))
            {
                if (_leaveCheckPending)
                {
                    return; // the same request is already waiting for the user's answer
                }

                bool leave;
                _leaveCheckPending = true;
                try
                {
                    leave = await _navigation.ConfirmLeaveAsync();
                }
                finally
                {
                    _leaveCheckPending = false;
                }

                if (!leave)
                {
                    if (ReferenceEquals(SelectedNode, node))
                    {
                        SelectNode(previous);
                    }

                    return;
                }
            }

            if (!ReferenceEquals(SelectedNode, node))
            {
                return; // the selection moved on while the dialog was open
            }

            Navigate(node);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Navigation to {Node} failed", node);
            ShowMessage(InfoBarSeverity.Error, "Navigation failed", ex.Message);
        }
    }

    private static object? TargetOf(TreeNodeViewModel? node) => node switch
    {
        ListNodeVm list => list.Model,
        FolderNodeVm folder => folder.Model,
        ItemNodeVm item => item.Model,
        NewItemNodeVm placeholder => placeholder.List.Model, // selecting "+ New note" shows its list
        _ => null,
    };

    /// <summary>
    /// <see cref="SelectNode"/> without showing the node's page: for selection moves that only keep
    /// the tree consistent (the selected "+ New note" row disappearing), where the current page,
    /// possibly a draft being saved, must stay and must not be asked about unsaved changes.
    /// </summary>
    public void SelectNodeQuietly(TreeNodeViewModel? node)
    {
        bool was = _suppressNavigation;
        _suppressNavigation = true;
        try
        {
            SelectNode(node);
        }
        finally
        {
            _suppressNavigation = was;
        }
    }

    /// <summary>Selects <paramref name="node"/> in the view model and the TreeView (expanding its ancestors).</summary>
    public void SelectNode(TreeNodeViewModel? node)
    {
        SelectedNode = node;
        if (node is not null)
        {
            foreach (TreeNodeViewModel ancestor in node.Ancestors())
            {
                ancestor.IsExpanded = true;
            }

            SelectionRequested?.Invoke(this, node);
        }
    }

    /// <summary>Selects the node at a tree path, e.g. from an <c>organizer://</c> link. Returns false when it does not exist.</summary>
    public bool SelectPath(string path)
    {
        TreeNodeViewModel? node = FindNode(path);
        if (node is null)
        {
            return false;
        }

        SelectNode(node);
        return true;
    }

    /// <summary>
    /// Opens an <c>organizer://Project/List/12</c> link (from the preview, a protocol activation or the
    /// command line) in the tree. Returns false when <paramref name="link"/> is not such a link; a link
    /// to a node that does not exist shows a message.
    /// </summary>
    public bool OpenLink(string link)
    {
        ArgumentNullException.ThrowIfNull(link);
        const string scheme = "organizer://";
        if (!link.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string path = string.Join('/', link[scheme.Length..].Trim('/').Split('/').Select(Uri.UnescapeDataString));
        if (!SelectPath(path))
        {
            ShowMessage(InfoBarSeverity.Warning, "Item not found", $"{path} is not in the tree.");
        }

        return true;
    }

    /// <summary>
    /// Selects an item in the tree and opens its page with the focus (search results, suggestions,
    /// the list page). An archived item has no node: its page opens and the tree selection stays.
    /// </summary>
    public void OpenItem(Item item)
    {
        ArgumentNullException.ThrowIfNull(item);
        ItemList? list = item.List;
        TreeNodeViewModel? node = list is null ? null : FindNode($"{list.Project.Name}/{list.Name}/{item.Id}");
        if (node is not null)
        {
            OpenCommand.Execute(node);
        }
        else if (item.IsArchived && list is not null && list.Items.Contains(item))
        {
            _ = OpenWithoutNodeAsync(item);
        }
        else
        {
            ShowMessage(InfoBarSeverity.Warning, "Item not found", $"#{item.Id} {item.Title} is no longer in the tree.");
        }
    }

    /// <summary>Shows the page of an item that has no tree node (archived), asking about unsaved changes like a tree navigation does.</summary>
    private Task OpenWithoutNodeAsync(Item item) => RunAsync("Open", async () =>
    {
        if (_navigation.IsCurrent(item) || await _navigation.ConfirmLeaveAsync())
        {
            RequestContentFocus(item);
            _navigation.NavigateToItem(item);
        }
    });

    /// <summary>Shows the results page for <paramref name="query"/> (the tree selection stays where it is, like for settings).</summary>
    public Task ShowSearchResultsAsync(string query) => RunAsync("Search", async () =>
    {
        if (await _navigation.ConfirmLeaveAsync())
        {
            _navigation.NavigateToSearch(query);
        }
    });

    private void Navigate(TreeNodeViewModel? node)
    {
        switch (node)
        {
            case ProjectNodeVm project:
                _navigation.NavigateToProject(project.Model);
                break;
            case ListNodeVm list:
                _navigation.NavigateToList(list.Model);
                break;
            case NewItemNodeVm placeholder:
                _navigation.NavigateToList(placeholder.List.Model);
                break;
            case ItemNodeVm item:
                _navigation.NavigateToItem(item.Model);
                return; // the item page consumes a pending focus request
            case FolderNodeVm folder:
                _navigation.NavigateToFolder(folder.Model);
                break;
            default:
                _navigation.NavigateHome();
                break;
        }

        _contentFocusRequested = false;
    }

    // ----- commands ----------------------------------------------------------------------------

    [RelayCommand]
    private Task NewProject() => RunAsync("Create project", async () =>
    {
        IOrganizerRepository repo = RequireRepository();
        string? name = await _dialogs.PromptAsync("New project", "Name", primaryText: "Create", validate: text =>
            ValidateName(text, folder => repo.FindProject(folder) is null ? null : $"A project named '{folder}' already exists."));
        if (name is null)
        {
            return;
        }

        Project project = await repo.CreateProjectAsync(name);
        ProjectNodeVm node = EnsureProjectNode(project);
        node.IsExpanded = true;
        SelectNode(node);
    });

    /// <summary>
    /// Creates a list in <paramref name="project"/> right away, named after its type ("Notes", or
    /// "Notes 2" when taken) and selects it; the user renames it in the tree (F2) if they want
    /// another name. Called from the project node's "New list ▸" menu.
    /// </summary>
    public Task NewListAsync(ProjectNodeVm project, ListType type) => NewListAsync(project.Model, type);

    /// <summary>Creates a list in <paramref name="project"/> (see the node overload); used by the project page.</summary>
    public Task NewListAsync(Project project, ListType type) => RunAsync("Create list", async () =>
    {
        IOrganizerRepository repo = RequireRepository();
        ItemList list = await repo.CreateListAsync(project, repo.NextListName(project, type), type);
        ListNodeVm? node = EnsureListNode(list); // open, so the "+ New item" row shows right away
        if (node is not null)
        {
            node.Project.IsExpanded = true;
        }

        SelectNode(node);
    });

    /// <summary>Creates an item in the list of <paramref name="node"/> (or of the current selection when null).</summary>
    [RelayCommand]
    private Task NewItem(TreeNodeViewModel? node) => RunAsync("Create item", async () =>
    {
        node ??= SelectedNode;
        ListNodeVm? list = ListOf(node);
        if (list is null)
        {
            ShowMessage(InfoBarSeverity.Informational, "Select a list first", "New items are created in the selected list.");
            return;
        }

        Item template = Item.CreateFor(list.Model.Type);
        switch (node)
        {
            case ItemNodeVm selected when template.CanBeNested:
                // Like the list page: a new task starts in the selected milestone, or the selected
                // task's milestone (a sibling of it).
                template.ParentId = selected.IsMilestone ? selected.Model.Id : (selected.Parent as ItemNodeVm)?.Model.Id;
                break;
            case ItemNodeVm selected:
                template.Folder = selected.Model.Folder; // a new note lands next to the selected one
                break;
            case FolderNodeVm folder:
                template.Folder = folder.Model;
                break;
        }

        await StartDraftAsync(list.Model, template);
    });

    /// <summary>Creates an item nested under <paramref name="target"/> (a milestone): the context menu's "New task inside".</summary>
    [RelayCommand]
    private Task NewChildItem(TreeNodeViewModel? target) => RunAsync("Create item", async () =>
    {
        if (target is not ItemNodeVm { CanHoldItems: true } node)
        {
            return;
        }

        Item template = Item.CreateFor(node.List.Model.Type);
        template.ParentId = node.Model.Id;
        await StartDraftAsync(node.List.Model, template);
    });

    /// <summary>
    /// "New folder" on a notes list or a folder node (or the selection): asks for a name and creates
    /// the folder inside <paramref name="node"/>'s folder / list, then selects it.
    /// </summary>
    [RelayCommand]
    private Task NewFolder(TreeNodeViewModel? node) => RunAsync("Create folder", async () =>
    {
        node ??= SelectedNode;
        (ItemList? list, NoteFolder? parent) = FolderTargetOf(node);
        if (list is null || list.Type != ListType.Notes)
        {
            ShowMessage(InfoBarSeverity.Informational, "Select a notes list first", "Folders are created in the selected notes list or folder.");
            return;
        }

        NoteFolder? folder = await CreateFolderAsync(list, parent);
        if (folder is not null && FindListNode(list)?.FindFolder(folder) is { } created)
        {
            SelectNode(created);
        }
    });

    /// <summary>Prompts for a name and creates a folder under <paramref name="parent"/> (null = the top level of <paramref name="list"/>); null when cancelled. Used by the tree and the list page.</summary>
    public async Task<NoteFolder?> CreateFolderAsync(ItemList list, NoteFolder? parent)
    {
        ArgumentNullException.ThrowIfNull(list);
        IOrganizerRepository repo = RequireRepository();
        IList<NoteFolder> siblings = parent?.Folders ?? list.Folders;
        string where = parent is null ? $"list '{list.Name}'" : $"folder '{parent.Name}'";
        string? name = await _dialogs.PromptAsync("New folder", "Name", repo.NextFolderName(list, parent), primaryText: "Create", validate: text =>
            ValidateName(text, folder => siblings.Any(f => f.Name.Equals(folder, StringComparison.OrdinalIgnoreCase)) ? $"A folder named '{folder}' already exists in {where}." : null));
        if (name is null)
        {
            return null;
        }

        NoteFolder folder = await repo.CreateFolderAsync(list, parent, name);
        EnsureFolderNode(list, folder);
        return folder;
    }

    /// <summary>The list and folder a new folder (or note) goes into when created from <paramref name="node"/>.</summary>
    private static (ItemList? List, NoteFolder? Parent) FolderTargetOf(TreeNodeViewModel? node) => node switch
    {
        FolderNodeVm folder => (folder.List.Model, folder.Model),
        ItemNodeVm item => (item.List.Model, item.Model.Folder),
        _ => (ListOf(node)?.Model, null),
    };

    /// <summary>
    /// Opens the editor for a new item of <paramref name="template"/>'s kind in <paramref name="list"/>
    /// with a default title ("Note #3") and the caret in the body; used by the tree (Ctrl+N, the
    /// "+ New note" row) and by the list page's buttons. The item is created on the first save
    /// (<see cref="CommitDraftAsync"/>); leaving the editor untouched creates nothing. The tree
    /// selection stays where it is until then.
    /// </summary>
    public async Task StartDraftAsync(ItemList list, Item template)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(template);
        RequireRepository();
        if (!await _navigation.ConfirmLeaveAsync())
        {
            return;
        }

        template.Title = ItemPageViewModel.DefaultTitle(template, list.NextId);
        RequestContentFocus();
        _navigation.NavigateToDraft(new ItemDraft(list, template));
    }

    /// <summary>
    /// Creates a draft's item in its list (first save in the editor), adds and selects its tree node.
    /// The editor keeps showing the same instance, so only the navigation target is retargeted.
    /// </summary>
    public async Task<Item> CommitDraftAsync(ItemList list, Item draft)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(draft);
        IOrganizerRepository repo = RequireRepository();
        Item item = await repo.CreateItemAsync(list, draft);

        _suppressNavigation = true; // the page already shows the item; selecting its node must not re-navigate
        try
        {
            ItemNodeVm? node = EnsureItemNode(list, item);
            if (node is not null && !_leaveCheckPending)
            {
                // Not when the save was the answer to "Create 'Note #3'?" on the way to another node:
                // that navigation is still pending and the selection already points where the user clicked.
                SelectNode(node);
            }
        }
        finally
        {
            _suppressNavigation = false;
        }

        UpdateStatus();
        _navigation.NavigateToItem(item); // same page and instance: just replaces the draft as the current target
        return item;
    }

    [RelayCommand]
    private void Rename(TreeNodeViewModel? node) => (node ?? SelectedNode)?.BeginEdit();

    /// <summary>Applies an inline rename; called by the node when editing ends.</summary>
    public Task RenameNodeAsync(TreeNodeViewModel node, string newName) => RunAsync("Rename", async () =>
    {
        IOrganizerRepository repo = RequireRepository();
        switch (node)
        {
            case ProjectNodeVm project:
                await repo.RenameProjectAsync(project.Model, newName);
                break;
            case ListNodeVm list:
                await repo.RenameListAsync(list.Model, newName);
                break;
            case FolderNodeVm folder:
                await repo.RenameFolderAsync(folder.Model, newName);
                break;
            case ItemNodeVm item:
                item.Model.Title = newName;
                await repo.SaveItemAsync(item.Model);
                item.Refresh();
                break;
        }
    });

    [RelayCommand]
    private Task Delete(TreeNodeViewModel? node) => RunAsync("Delete", async () =>
    {
        node ??= SelectedNode;
        if (node is null || !node.CanDelete)
        {
            return;
        }

        IOrganizerRepository repo = RequireRepository();
        (string title, string message) = node switch
        {
            ProjectNodeVm p => ($"Delete project '{p.Name}'?", $"The project and its {Plural(p.Children.Count, "list")} will be moved to the Recycle Bin."),
            ListNodeVm l => ($"Delete list '{l.Name}'?", $"The list and its {Plural(l.ItemCount, "item")} will be moved to the Recycle Bin."),
            FolderNodeVm f => ($"Delete folder '{f.Name}'?", $"The folder with its {f.ContentsText} will be moved to the Recycle Bin."),
            ItemNodeVm { IsMilestone: true, Children.Count: > 0 } m => ($"Delete milestone '{m.Name}'?", $"The file will be moved to the Recycle Bin; its {Plural(m.Children.Count, "task")} become unscheduled."),
            _ => ($"Delete '{node.Name}'?", "The file will be moved to the Recycle Bin."),
        };

        if (!await _dialogs.ConfirmAsync(title, message, "Delete", destructive: true))
        {
            return;
        }

        switch (node)
        {
            case ProjectNodeVm project:
                await repo.DeleteProjectAsync(project.Model);
                break;
            case ListNodeVm list:
                await repo.DeleteListAsync(list.Model);
                break;
            case FolderNodeVm folder:
                await repo.DeleteFolderAsync(folder.Model);
                break;
            case ItemNodeVm item:
                await repo.DeleteItemAsync(item.Model);
                break;
        }

        RemoveNode(node);
        UpdateStatus();
    });

    /// <summary>
    /// Shows <paramref name="list"/>'s page, selecting its tree node; used by the item editor after a
    /// manual save to close the item.
    /// </summary>
    public void ShowList(ItemList list)
    {
        ArgumentNullException.ThrowIfNull(list);
        if (FindListNode(list) is { } node && !ReferenceEquals(SelectedNode, node))
        {
            SelectNode(node); // navigates through the selection
        }
        else
        {
            _navigation.NavigateToList(list); // no node, or its node is already selected (a draft's list)
        }
    }

    /// <summary>Shows the page of a folder (its notes and sub-folders), selecting its tree node; used by the list page's folder rows.</summary>
    public void ShowFolder(NoteFolder folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        if (FindListNode(folder.List)?.FindFolder(folder) is { } node && !ReferenceEquals(SelectedNode, node))
        {
            SelectNode(node);
        }
        else
        {
            _navigation.NavigateToFolder(folder);
        }
    }

    /// <summary>Shows where <paramref name="item"/> lives: its folder's page, or its list's.</summary>
    public void ShowLocation(Item item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.Folder is { } folder)
        {
            ShowFolder(folder);
        }
        else if (item.List is { } list)
        {
            ShowList(list);
        }
    }

    /// <summary>Confirms and deletes <paramref name="item"/>; used by the item editor's Delete button.</summary>
    public Task DeleteItemAsync(Item item) => RunAsync("Delete", async () =>
    {
        IOrganizerRepository repo = RequireRepository();
        string name = item.Title.Length == 0 ? $"#{item.Id}" : item.Title;
        if (!await _dialogs.ConfirmAsync($"Delete '{name}'?", "The file will be moved to the Recycle Bin.", "Delete", destructive: true))
        {
            return;
        }

        ItemNodeVm? node = item.List is null ? null : FindListNode(item.List)?.FindItem(item);
        await repo.DeleteItemAsync(item);
        RemoveNode(node);
        UpdateStatus();
    });

    /// <summary>
    /// Asks the next page to take keyboard focus (Enter / double-click on an item, as opposed to
    /// arrow-key navigation in the tree, which keeps the focus there).
    /// </summary>
    public void RequestContentFocus(object? target = null)
    {
        _contentFocusRequested = true;
        ContentFocusRequested?.Invoke(this, target);
    }

    /// <summary>Raised by <see cref="RequestContentFocus"/>; a page that already shows the target focuses itself.</summary>
    public event EventHandler<object?>? ContentFocusRequested;

    /// <summary>Returns and clears the pending focus request; called by the page once it is loaded.</summary>
    public bool TakeContentFocusRequest()
    {
        bool requested = _contentFocusRequested;
        _contentFocusRequested = false;
        return requested;
    }

    /// <summary>Enter / double-click: shows the node's page (projects toggle instead).</summary>
    [RelayCommand]
    private void Open(TreeNodeViewModel? node)
    {
        node ??= SelectedNode;
        switch (node)
        {
            case null:
                return;
            case ProjectNodeVm project:
                project.IsExpanded = !project.IsExpanded;
                return;
            case NewItemNodeVm:
                _ = NewItemCommand.ExecuteAsync(node);
                return;
            default:
                RequestContentFocus(TargetOf(node));
                if (!ReferenceEquals(SelectedNode, node))
                {
                    SelectNode(node);
                }
                else
                {
                    _ = NavigateAsync(node, node); // e.g. back from the settings page
                }

                return;
        }
    }

    [RelayCommand]
    private void OpenFolder(TreeNodeViewModel? node) => Run("Open folder", () =>
    {
        if (node is ItemNodeVm item && item.FilePath.Length > 0)
        {
            ShellLauncher.RevealInExplorer(item.FilePath);
        }
        else if (node is not null)
        {
            ShellLauncher.OpenFolder(node.FolderPath);
        }
    });

    // The tree's single template binds these with every node kind as parameter (the entries are hidden
    // for the other kinds), so they take the base type and check.

    [RelayCommand]
    private void OpenFile(TreeNodeViewModel? target) => Run("Open file", () =>
    {
        if (target is ItemNodeVm node && node.FilePath.Length > 0)
        {
            ShellLauncher.OpenFile(node.FilePath);
        }
    });

    [RelayCommand]
    private void CopyLink(TreeNodeViewModel? target) => Run("Copy link", () =>
    {
        if (target is ItemNodeVm node)
        {
            ShellLauncher.CopyText(node.Link);
            ShowMessage(InfoBarSeverity.Success, "Link copied", node.Link);
        }
    });

    /// <summary>Context menu "Move to ▸": same path as a drop on the list node (confirmations, undo).</summary>
    [RelayCommand]
    private Task MoveItem(MoveItemRequest? request) =>
        request is null || ReferenceEquals(request.Item.List, request.Target)
            ? Task.CompletedTask
            : DropItemsAsync([request.Item.Model], request.Target.Model);

    [RelayCommand]
    private Task Refresh() => RunAsync("Refresh", async () =>
    {
        if (!_workspace.IsOpen)
        {
            await OpenWorkspaceAsync(_settings.Current.DataPath);
            return;
        }

        IsLoading = true;
        try
        {
            await _workspace.RefreshAsync();
        }
        finally
        {
            IsLoading = false;
        }
    });

    [RelayCommand]
    private Task OpenSettings() => RunAsync("Open settings", async () =>
    {
        if (await _navigation.ConfirmLeaveAsync())
        {
            _navigation.NavigateToSettings();
        }
    });

    /// <summary>Called by the item editor so the window caption can show the open item and its dirty state.</summary>
    public void SetEditorState(string? itemTitle, bool dirty)
    {
        if (itemTitle is null)
        {
            WindowTitle = AppTitle;
            return;
        }

        string title = itemTitle.Length == 0 ? "Untitled" : itemTitle;
        WindowTitle = $"{title}{(dirty ? "*" : "")} — {AppTitle}";
    }

    [RelayCommand]
    private Task GoHome() => RunAsync("Go home", async () =>
    {
        if (SelectedNode is not null)
        {
            SelectedNode = null; // navigates (after the leave check)
        }
        else if (await _navigation.ConfirmLeaveAsync())
        {
            _navigation.NavigateHome();
        }
    });

    private static ListNodeVm? ListOf(TreeNodeViewModel? node) => node switch
    {
        ListNodeVm list => list,
        FolderNodeVm folder => folder.List,
        ItemNodeVm item => item.List,
        NewItemNodeVm placeholder => placeholder.List,
        ProjectNodeVm project => project.Children.OfType<ListNodeVm>().FirstOrDefault(),
        _ => null,
    };

    private static string? ValidateName(string text, Func<string, string?> checkFolder)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "Enter a name.";
        }

        return checkFolder(SlugHelper.ToFolderName(text));
    }

    private IOrganizerRepository RequireRepository() =>
        _repository ?? throw new InvalidOperationException("No data folder is open.");

    private async Task RunAsync(string action, Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "{Action} failed", action);
            ShowMessage(InfoBarSeverity.Error, $"{action} failed", ex.Message);
        }
    }

    private void Run(string action, Action work)
    {
        try
        {
            work();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "{Action} failed", action);
            ShowMessage(InfoBarSeverity.Error, $"{action} failed", ex.Message);
        }
    }

    // ----- messages ----------------------------------------------------------------------------

    public void ShowMessage(InfoBarSeverity severity, string title, string message)
    {
        var info = new InfoMessage(severity, title, message);
        while (Messages.Count >= MaxMessages)
        {
            Messages.RemoveAt(0);
        }

        Messages.Add(info);
        if (severity is InfoBarSeverity.Informational or InfoBarSeverity.Success)
        {
            _ = AutoCloseAsync(info);
        }
    }

    public void DismissMessage(InfoMessage message)
    {
        message.IsOpen = false;
        Messages.Remove(message);
    }

    private async Task AutoCloseAsync(InfoMessage message)
    {
        await Task.Delay(AutoCloseDelay);
        if (message.IsOpen)
        {
            DismissMessage(message);
        }
    }

    // ----- persistence of tree state and window placement -------------------------------------

    /// <summary>Called by nodes when they expand or collapse.</summary>
    /// <summary>
    /// A milestone became done or stopped being done (see <see cref="TreeNodeViewModel.DefaultExpanded"/>):
    /// the node folds up or opens accordingly, unless that would hide the selection.
    /// </summary>
    public void OnNodeDefaultExpansionChanged(TreeNodeViewModel node)
    {
        if (SelectedNode is { } selected && node.IsAncestorOf(selected))
        {
            return;
        }

        _ = SettleExpansionAsync(node, node.DefaultExpanded);
    }

    public void OnNodeExpansionChanged(TreeNodeViewModel node)
    {
        if (node.Kind != TreeNodeKind.Item || node is ItemNodeVm { CanHoldItems: true })
        {
            SchedulePersistTreeState();
        }
    }

    /// <summary>
    /// The project, list, milestone and folder nodes whose state differs from their default (see
    /// <see cref="TreeExpansion"/>). A container without children has nothing to collapse and is not recorded.
    /// </summary>
    private TreeExpansion CurrentExpansion()
    {
        var state = new TreeExpansion();
        foreach (ProjectNodeVm project in Nodes.OfType<ProjectNodeVm>())
        {
            state.Record(project);
            foreach (ListNodeVm list in project.Children.OfType<ListNodeVm>())
            {
                state.Record(list);
                foreach (TreeNodeViewModel container in list.Containers)
                {
                    state.Record(container);
                }
            }
        }

        return state;
    }

    private void SchedulePersistTreeState()
    {
        if (_suspendPersist || _repository is null)
        {
            return;
        }

        _treePersistCts?.Cancel();
        var cts = new CancellationTokenSource();
        _treePersistCts = cts;
        _ = PersistLaterAsync(cts.Token, PersistTreeStateAsync);
    }

    /// <summary>Remembers the window placement; written after a short quiet period.</summary>
    public void SaveWindowPlacement(WindowPlacement placement)
    {
        _pendingPlacement = placement;
        _placementPersistCts?.Cancel();
        var cts = new CancellationTokenSource();
        _placementPersistCts = cts;
        _ = PersistLaterAsync(cts.Token, PersistPlacementAsync);
    }

    private static async Task PersistLaterAsync(CancellationToken ct, Func<Task> persist)
    {
        try
        {
            await Task.Delay(PersistDelayMs, ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        await persist();
    }

    private async Task PersistTreeStateAsync()
    {
        if (_repository is null)
        {
            return;
        }

        string? selected = SelectedNode?.Path;
        TreeExpansion state = CurrentExpansion();
        string[] collapsed = state.Collapsed.OrderBy(p => p, StringComparer.Ordinal).ToArray();
        string[] expanded = state.Expanded.OrderBy(p => p, StringComparer.Ordinal).ToArray();
        AppSettings current = _settings.Current;
        if (selected == current.LastSelectedPath
            && collapsed.SequenceEqual(current.CollapsedPaths, StringComparer.Ordinal)
            && expanded.SequenceEqual(current.ExpandedPaths, StringComparer.Ordinal))
        {
            return;
        }

        try
        {
            await _settings.UpdateAsync(s =>
            {
                s.LastSelectedPath = selected;
                s.CollapsedPaths = collapsed;
                s.ExpandedPaths = expanded;
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not save the tree state");
        }
    }

    private async Task PersistPlacementAsync()
    {
        WindowPlacement? placement = _pendingPlacement;
        if (placement is null || placement == _settings.Current.Window)
        {
            return;
        }

        _pendingPlacement = null;
        try
        {
            await _settings.UpdateAsync(s => s.Window = placement);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not save the window placement");
        }
    }
}

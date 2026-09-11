using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml.Controls;
using Organizer.App.Services;
using Organizer.Core;
using Organizer.Core.Model;
using Organizer.Core.Settings;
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
    private readonly ILogger<MainViewModel> _logger;

    private IOrganizerRepository? _repository;
    private CancellationTokenSource? _treePersistCts;
    private CancellationTokenSource? _placementPersistCts;
    private WindowPlacement? _pendingPlacement;
    private HashSet<string>? _pendingExpanded;
    private string? _pendingSelection;
    private bool _suspendPersist;
    private bool _initialized;

    [ObservableProperty]
    public partial TreeNodeViewModel? SelectedNode { get; set; }

    [ObservableProperty]
    public partial string DataPath { get; set; } = "";

    [ObservableProperty]
    public partial string StatusText { get; set; } = "";

    /// <summary>Status bar text for the MCP server; task 10's host updates it.</summary>
    [ObservableProperty]
    public partial string McpStatusText { get; set; } = "MCP: off";

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    public MainViewModel(
        IWorkspaceService workspace,
        ISettingsService settings,
        INavigationService navigation,
        IDialogService dialogs,
        IUiDispatcher dispatcher,
        ILogger<MainViewModel> logger)
    {
        _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _navigation = navigation ?? throw new ArgumentNullException(nameof(navigation));
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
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
        _pendingExpanded = new HashSet<string>(s.ExpandedPaths, StringComparer.Ordinal);
        _pendingSelection = s.LastSelectedPath;
        UpdateMcpStatus();

        _settings.Changed += OnSettingsChanged;
        _workspace.Changed += OnWorkspaceChanged;
        _workspace.SyncFailed += OnSyncFailed;

        await OpenWorkspaceAsync(s.DataPath);
        // Task 10: start the MCP host here when settings say so.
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
            UpdateMcpStatus();
        }

        if (e.Contains(nameof(AppSettings.DataPath)) && !PathGuard.PathComparer.Equals(_workspace.DataPath, e.Current.DataPath))
        {
            _pendingSelection = null;
            _pendingExpanded = null;
            await OpenWorkspaceAsync(e.Current.DataPath);
        }
    });

    private void UpdateMcpStatus()
    {
        AppSettings s = _settings.Current;
        McpStatusText = s.McpEnabled ? $"MCP: enabled, not running (port {s.McpPort})" : "MCP: off";
    }

    // ----- tree building ------------------------------------------------------------------------

    private void RebuildTree()
    {
        _suspendPersist = true;
        try
        {
            HashSet<string> expanded = _pendingExpanded ?? CurrentExpandedPaths();
            string? selectedPath = _pendingSelection ?? SelectedNode?.Path;
            _pendingExpanded = null;
            _pendingSelection = null;

            Nodes.Clear();
            if (_repository is null)
            {
                SelectedNode = null;
                UpdateStatus();
                return;
            }

            foreach (Project project in _repository.Projects)
            {
                var node = new ProjectNodeVm(this, project);
                node.Rebuild();
                node.IsExpanded = expanded.Count == 0 || expanded.Contains(node.Path);
                foreach (TreeNodeViewModel list in node.Children)
                {
                    list.IsExpanded = expanded.Contains(list.Path);
                }

                Nodes.Add(node);
            }

            UpdateStatus();
            SelectNode(selectedPath is null ? null : FindNode(selectedPath));
        }
        finally
        {
            _suspendPersist = false;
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

        string? selectedPath = SelectedNode?.Path;
        _suspendPersist = true;
        try
        {
            node.Refresh();
            node.Rebuild();
            Resort(Nodes, node, TreeOrder.Projects);
        }
        finally
        {
            _suspendPersist = false;
        }

        ReselectAfterRebuild(node, selectedPath);
    }

    private void RebuildList(ItemList list)
    {
        ListNodeVm? node = FindListNode(list);
        if (node is null)
        {
            EnsureListNode(list);
            return;
        }

        string? selectedPath = SelectedNode?.Path;
        node.Refresh();
        node.Rebuild();
        Resort(node.Project.Children, node, TreeOrder.Lists);
        ReselectAfterRebuild(node, selectedPath);
    }

    /// <summary>After a subtree was rebuilt the selected node instance may be gone; re-resolve it by path.</summary>
    private void ReselectAfterRebuild(TreeNodeViewModel rebuilt, string? selectedPath)
    {
        if (selectedPath is null || SelectedNode is null || (!ReferenceEquals(SelectedNode, rebuilt) && !rebuilt.IsAncestorOf(SelectedNode)))
        {
            return;
        }

        if (ReferenceEquals(SelectedNode, rebuilt))
        {
            Navigate(rebuilt);
            return;
        }

        SelectNode(FindNode(selectedPath));
    }

    private ProjectNodeVm EnsureProjectNode(Project project)
    {
        ProjectNodeVm? node = FindProjectNode(project);
        if (node is null)
        {
            node = new ProjectNodeVm(this, project);
            node.Rebuild();
            InsertSorted(Nodes, node, TreeOrder.Projects);
        }

        return node;
    }

    private ListNodeVm? EnsureListNode(ItemList list)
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
        if (node is null)
        {
            node = new ItemNodeVm(this, listNode, item);
            InsertSorted(listNode.Children, node, TreeOrder.Items);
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

            Resort(listNode.Children, node, TreeOrder.Items);
        }

        listNode.Refresh();
        return node;
    }

    private void RemoveNode(TreeNodeViewModel? node)
    {
        if (node is null)
        {
            return;
        }

        if (SelectedNode is not null && (ReferenceEquals(SelectedNode, node) || node.IsAncestorOf(SelectedNode)))
        {
            SelectedNode = null;
        }

        ObservableCollection<TreeNodeViewModel> siblings = node.Parent?.Children ?? Nodes;
        siblings.Remove(node);
        node.Parent?.Refresh();
    }

    private ProjectNodeVm? FindProjectNode(Project project) =>
        Nodes.OfType<ProjectNodeVm>().FirstOrDefault(n => ReferenceEquals(n.Model, project))
        ?? Nodes.OfType<ProjectNodeVm>().FirstOrDefault(n => n.Model.Name.Equals(project.Name, StringComparison.OrdinalIgnoreCase));

    private ListNodeVm? FindListNode(ItemList list) => FindProjectNode(list.Project)?.FindList(list);

    /// <summary>Resolves a tree path (<c>Project</c>, <c>Project/List</c>, <c>Project/List/12</c>).</summary>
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

        return int.TryParse(parts[2], out int id) ? list.FindItem(id) : null;
    }

    private static void InsertSorted(ObservableCollection<TreeNodeViewModel> siblings, TreeNodeViewModel node, Comparison<TreeNodeViewModel> order)
    {
        int index = 0;
        while (index < siblings.Count && order(siblings[index], node) <= 0)
        {
            index++;
        }

        siblings.Insert(index, node);
    }

    private static void Resort(ObservableCollection<TreeNodeViewModel> siblings, TreeNodeViewModel node, Comparison<TreeNodeViewModel> order)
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
            siblings.Move(oldIndex, newIndex);
        }
    }

    private static void SortAll(ObservableCollection<TreeNodeViewModel> siblings, Comparison<TreeNodeViewModel> order)
    {
        var sorted = siblings.ToList();
        sorted.Sort(order);
        for (int target = 0; target < sorted.Count; target++)
        {
            int current = siblings.IndexOf(sorted[target]);
            if (current != target)
            {
                siblings.Move(current, target);
            }
        }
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
                RemoveNode(FindListNode(e.List!)?.FindItem(e.Item!));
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
                    SortAll(reordered.Children, TreeOrder.Items);
                }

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
        if (e.Kind is ChangeKind.ProjectRenamed or ChangeKind.ListRenamed)
        {
            SchedulePersistTreeState();
        }

        if (e.Kind is not ChangeKind.Reset and not ChangeKind.StructureChanged && Concerns(e, SelectedNode))
        {
            _navigation.Refresh();
        }
    }

    /// <summary>
    /// True when the page of <paramref name="node"/> must be re-shown: the change touched the item's own
    /// model or one of its ancestors' names. List pages track the repository themselves (see
    /// <see cref="ListPageViewModel"/>), so list nodes never need it.
    /// </summary>
    private static bool Concerns(RepositoryChangedEventArgs e, TreeNodeViewModel? node) => node switch
    {
        ItemNodeVm item => ReferenceEquals(e.Item, item.Model)
            || (e.Kind is ChangeKind.ListRenamed or ChangeKind.ProjectRenamed && (ReferenceEquals(e.List, item.List.Model) || ReferenceEquals(e.Project, item.List.Model.Project))),
        _ => false,
    };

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
            foreach (TreeNodeViewModel list in project.Children)
            {
                items += list.Children.Count;
            }
        }

        StatusText = _repository is null ? "No data folder open" : $"{Plural(projects, "project")} · {Plural(lists, "list")} · {Plural(items, "item")}";
    }

    private static string Plural(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";

    // ----- selection & navigation ----------------------------------------------------------------

    partial void OnSelectedNodeChanged(TreeNodeViewModel? value)
    {
        Navigate(value);
        SchedulePersistTreeState();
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

    private void Navigate(TreeNodeViewModel? node)
    {
        switch (node)
        {
            case ListNodeVm list:
                _navigation.NavigateToList(list.Model);
                break;
            case ItemNodeVm item:
                _navigation.NavigateToItem(item.Model);
                break;
            default:
                _navigation.NavigateHome();
                break;
        }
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

    /// <summary>Creates a list in <paramref name="project"/>; called from the project node's "New list ▸" menu.</summary>
    public Task NewListAsync(ProjectNodeVm project, ListType type) => RunAsync("Create list", async () =>
    {
        IOrganizerRepository repo = RequireRepository();
        string? name = await _dialogs.PromptAsync($"New {type} list in '{project.Name}'", "Name", type.ToString(), "Create", text =>
            ValidateName(text, folder => repo.FindList(project.Model, folder) is null ? null : $"A list named '{folder}' already exists in '{project.Name}'."));
        if (name is null)
        {
            return;
        }

        ItemList list = await repo.CreateListAsync(project.Model, name, type);
        ListNodeVm? node = EnsureListNode(list);
        project.IsExpanded = true;
        SelectNode(node);
    });

    /// <summary>Creates an item in the list of <paramref name="node"/> (or of the current selection when null).</summary>
    [RelayCommand]
    private Task NewItem(TreeNodeViewModel? node) => RunAsync("Create item", async () =>
    {
        ListNodeVm? list = ListOf(node ?? SelectedNode);
        if (list is null)
        {
            ShowMessage(InfoBarSeverity.Informational, "Select a list first", "New items are created in the selected list.");
            return;
        }

        Item? item = await CreateItemAsync(list.Model, Item.CreateFor(list.Model.Type), "item");
        if (item is null || ReferenceEquals(_navigation.CurrentTarget, list.Model))
        {
            // Cancelled, or the list page is showing: it selects the new row itself.
            return;
        }

        list.IsExpanded = true;
        SelectNode(list.FindItem(item));
    });

    /// <summary>
    /// Prompts for a title and creates <paramref name="template"/> in <paramref name="list"/>; used by the
    /// tree (Ctrl+N) and by the list page's buttons. Returns null when the dialog was cancelled.
    /// </summary>
    public async Task<Item?> CreateItemAsync(ItemList list, Item template, string noun)
    {
        IOrganizerRepository repo = RequireRepository();
        string? title = await _dialogs.PromptAsync($"New {noun} in '{list.Name}'", "Title", primaryText: "Create",
            validate: text => string.IsNullOrWhiteSpace(text) ? "Enter a title." : null);
        if (title is null)
        {
            return null;
        }

        template.Title = title.Trim();
        Item item = await repo.CreateItemAsync(list, template);
        EnsureItemNode(list, item);
        UpdateStatus();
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
            case ItemNodeVm item:
                item.Model.Title = newName;
                await repo.SaveItemAsync(item.Model);
                item.Refresh();
                break;
        }

        if (ReferenceEquals(SelectedNode, node) && node is not ListNodeVm)
        {
            // The list page follows renames itself; other pages are re-shown with the new name.
            _navigation.Refresh();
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
            ListNodeVm l => ($"Delete list '{l.Name}'?", $"The list and its {Plural(l.Children.Count, "item")} will be moved to the Recycle Bin."),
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
            case ItemNodeVm item:
                await repo.DeleteItemAsync(item.Model);
                break;
        }

        RemoveNode(node);
        UpdateStatus();
    });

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
            default:
                if (!ReferenceEquals(SelectedNode, node))
                {
                    SelectNode(node);
                }
                else
                {
                    Navigate(node);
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

    [RelayCommand]
    private void OpenFile(ItemNodeVm? node) => Run("Open file", () =>
    {
        if (node is not null && node.FilePath.Length > 0)
        {
            ShellLauncher.OpenFile(node.FilePath);
        }
    });

    [RelayCommand]
    private void CopyLink(ItemNodeVm? node) => Run("Copy link", () =>
    {
        if (node is not null)
        {
            ShellLauncher.CopyText(node.Link);
            ShowMessage(InfoBarSeverity.Success, "Link copied", node.Link);
        }
    });

    [RelayCommand]
    private Task MoveItem(MoveItemRequest? request) => RunAsync("Move item", async () =>
    {
        if (request is null || ReferenceEquals(request.Item.List, request.Target))
        {
            return;
        }

        IOrganizerRepository repo = RequireRepository();
        bool wasSelected = ReferenceEquals(SelectedNode, request.Item);
        Item moved = await repo.MoveItemAsync(request.Item.Model, request.Target.Model);
        RemoveNode(request.Item);
        ItemNodeVm? node = EnsureItemNode(request.Target.Model, moved);
        if (wasSelected && node is not null)
        {
            request.Target.IsExpanded = true;
            SelectNode(node);
        }

        UpdateStatus();
    });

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
    private void OpenSettings() => _navigation.NavigateToSettings();

    [RelayCommand]
    private void GoHome()
    {
        if (SelectedNode is null)
        {
            _navigation.NavigateHome();
        }
        else
        {
            SelectedNode = null;
        }
    }

    private static ListNodeVm? ListOf(TreeNodeViewModel? node) => node switch
    {
        ListNodeVm list => list,
        ItemNodeVm item => item.List,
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
    public void OnNodeExpansionChanged(TreeNodeViewModel node)
    {
        if (node.Kind != TreeNodeKind.Item)
        {
            SchedulePersistTreeState();
        }
    }

    private HashSet<string> CurrentExpandedPaths()
    {
        var expanded = new HashSet<string>(StringComparer.Ordinal);
        foreach (ProjectNodeVm project in Nodes.OfType<ProjectNodeVm>())
        {
            if (project.IsExpanded)
            {
                expanded.Add(project.Path);
            }

            foreach (TreeNodeViewModel list in project.Children)
            {
                if (list.IsExpanded)
                {
                    expanded.Add(list.Path);
                }
            }
        }

        return expanded;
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
        string[] expanded = CurrentExpandedPaths().OrderBy(p => p, StringComparer.Ordinal).ToArray();
        AppSettings current = _settings.Current;
        if (selected == current.LastSelectedPath && expanded.SequenceEqual(current.ExpandedPaths, StringComparer.Ordinal))
        {
            return;
        }

        try
        {
            await _settings.UpdateAsync(s =>
            {
                s.LastSelectedPath = selected;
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

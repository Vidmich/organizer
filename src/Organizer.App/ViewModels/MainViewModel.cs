using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml.Controls;
using Organizer.App.Services;
using Organizer.Core;
using Organizer.Core.Model;
using Organizer.Core.Settings;
using Organizer.Core.Storage;
using Organizer.Mcp.Hosting;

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
    private readonly ActionReporter _actions;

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

    /// <summary>"2 files could not be read" in the status bar; empty when every item file was read.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnreadable))]
    public partial string UnreadableText { get; set; } = "";

    public bool HasUnreadable => UnreadableText.Length > 0;

    /// <summary>Paths already announced in a message, so a file is announced once, not on every change.</summary>
    private readonly HashSet<string> _announcedUnreadable = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The warning about unreadable files currently shown, if any (see <c>UpdateUnreadable</c>).</summary>
    private InfoMessage? _unreadableMessage;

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
        _actions = new ActionReporter(_logger, (severity, title, message) => ShowMessage(severity, title, message));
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
        ArchivedProjectsNodeVm => ArchivedProjectsTarget.Instance,
        ArchivedProjectNodeVm archived => archived.Model,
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
            case ArchivedProjectsNodeVm:
                _navigation.NavigateToArchivedProjects();
                break;
            case ArchivedProjectNodeVm archived:
                _navigation.NavigateToArchivedProject(archived.Model);
                break;
            default:
                _navigation.NavigateHome();
                break;
        }

        _contentFocusRequested = false;
    }

    // ----- messages ----------------------------------------------------------------------------

    public InfoMessage ShowMessage(InfoBarSeverity severity, string title, string message)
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

        return info;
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
        if (_archive is not null)
        {
            state.Record(_archive);
        }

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

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Organizer.Core.History;
using Organizer.Core.Model;

namespace Organizer.Core.Storage;

/// <summary>
/// Default <see cref="IOrganizerRepository"/>. Mutations are serialized through one async gate so
/// the UI and MCP server cannot interleave writes; <see cref="Projects"/> is an immutable snapshot
/// replaced whenever the set of projects changes.
/// </summary>
public sealed class OrganizerRepository : IOrganizerRepository
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ILogger _logger;
    private Project[] _projects = [];

    public OrganizerRepository(IOrganizerStore store, ILogger<OrganizerRepository>? logger = null)
    {
        Store = store ?? throw new ArgumentNullException(nameof(store));
        _logger = logger ?? NullLogger<OrganizerRepository>.Instance;
    }

    public IOrganizerStore Store { get; }

    public IReadOnlyList<Project> Projects => Volatile.Read(ref _projects);

    public Project? DefaultProject => Projects.FirstOrDefault(p => p.IsDefault);

    public IReadOnlyList<ArchivedProject> ArchivedProjects => Store.ArchivedProjects;

    public bool IsLoaded { get; private set; }

    public event EventHandler<RepositoryChangedEventArgs>? Changed;

    // ---------------------------------------------------------------- loading & lookup

    public async Task LoadAsync(CancellationToken ct = default)
    {
        var derived = new List<RepositoryChangedEventArgs>();
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await LoadCoreAsync(ct).ConfigureAwait(false);
            await ReconcileMilestonesAsync(Projects.SelectMany(p => p.Lists), derived, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        Raise(new RepositoryChangedEventArgs(ChangeKind.Reset));
        RaiseAll(derived);
    }

    private async Task LoadCoreAsync(CancellationToken ct)
    {
        var projects = await Store.LoadAllAsync(ct).ConfigureAwait(false);
        Volatile.Write(ref _projects, [.. projects]);
        IsLoaded = true;
    }

    public Project? FindProject(string name) =>
        Projects.FirstOrDefault(p => p.Name.Equals(name?.Trim(), PathGuard.PathComparison));

    public ItemList? FindList(Project project, string name)
    {
        ArgumentNullException.ThrowIfNull(project);
        return project.Lists.FirstOrDefault(l => l.Name.Equals(name?.Trim(), PathGuard.PathComparison));
    }

    public Item? FindItem(ItemList list, int id)
    {
        ArgumentNullException.ThrowIfNull(list);
        return list.Items.FirstOrDefault(i => i.Id == id);
    }

    // ---------------------------------------------------------------- projects

    public async Task<Project> CreateProjectAsync(string name, bool standardLists = false, CancellationToken ct = default)
    {
        var derived = new List<RepositoryChangedEventArgs>();
        var project = await Locked(async () =>
        {
            var created = await Store.CreateProjectAsync(name, ct).ConfigureAwait(false);
            await ReconcileMilestonesAsync(created.Lists, derived, ct).ConfigureAwait(false); // an existing folder may hold lists
            if (standardLists)
            {
                await AddStandardListsAsync(created, ct).ConfigureAwait(false);
            }

            return created;
        }, ct).ConfigureAwait(false);
        Volatile.Write(ref _projects, Sorted([.. _projects, project]));
        Raise(new RepositoryChangedEventArgs(ChangeKind.ProjectAdded, project));
        RaiseAll(derived);
        return project;
    }

    public async Task RenameProjectAsync(Project project, string newName, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        string previous = project.Name;
        await Locked(() => Store.RenameProjectAsync(project, newName, ct), ct).ConfigureAwait(false);
        if (project.Name.Equals(previous, StringComparison.Ordinal))
        {
            return;
        }

        Volatile.Write(ref _projects, Sorted(_projects));
        Raise(new RepositoryChangedEventArgs(ChangeKind.ProjectRenamed, project) { PreviousName = previous });
    }

    public async Task DeleteProjectAsync(Project project, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        await Locked(() => Store.DeleteProjectAsync(project, ct), ct).ConfigureAwait(false);
        Volatile.Write(ref _projects, _projects.Where(p => !ReferenceEquals(p, project)).ToArray());
        Raise(new RepositoryChangedEventArgs(ChangeKind.ProjectRemoved, project));
    }

    public async Task<ArchivedProject> ArchiveProjectAsync(Project project, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        var archived = await Locked(async () =>
        {
            var result = await Store.ArchiveProjectAsync(project, ct).ConfigureAwait(false);
            Volatile.Write(ref _projects, _projects.Where(p => !ReferenceEquals(p, project)).ToArray());
            return result;
        }, ct).ConfigureAwait(false);
        Raise(new RepositoryChangedEventArgs(ChangeKind.ProjectRemoved, project));
        Raise(new RepositoryChangedEventArgs(ChangeKind.ArchivedProjectsChanged, project));
        return archived;
    }

    public async Task<Project> UnarchiveProjectAsync(ArchivedProject project, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        var derived = new List<RepositoryChangedEventArgs>();
        var loaded = await Locked(async () =>
        {
            var result = await Store.UnarchiveProjectAsync(project, ct).ConfigureAwait(false);
            Volatile.Write(ref _projects, Sorted([.. _projects, result]));
            await ReconcileMilestonesAsync(result.Lists, derived, ct).ConfigureAwait(false);
            return result;
        }, ct).ConfigureAwait(false);
        Raise(new RepositoryChangedEventArgs(ChangeKind.ProjectAdded, loaded));
        Raise(new RepositoryChangedEventArgs(ChangeKind.ArchivedProjectsChanged, loaded));
        RaiseAll(derived);
        return loaded;
    }

    // ---------------------------------------------------------------- lists

    public string NextListName(Project project, ListType type) => Store.NextListName(project, type);

    public async Task<ItemList> CreateListAsync(Project project, string name, ListType type, CancellationToken ct = default)
    {
        var list = await Locked(() => Store.CreateListAsync(project, name, type, ct), ct).ConfigureAwait(false);
        Raise(new RepositoryChangedEventArgs(ChangeKind.ListAdded, project, list));
        return list;
    }

    public async Task RenameListAsync(ItemList list, string newName, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(list);
        string previous = list.Name;
        await Locked(() => Store.RenameListAsync(list, newName, ct), ct).ConfigureAwait(false);
        if (list.Name.Equals(previous, StringComparison.Ordinal))
        {
            return;
        }

        Raise(new RepositoryChangedEventArgs(ChangeKind.ListRenamed, list.Project, list) { PreviousName = previous });
    }

    public async Task DeleteListAsync(ItemList list, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(list);
        await Locked(() => Store.DeleteListAsync(list, ct), ct).ConfigureAwait(false);
        Raise(new RepositoryChangedEventArgs(ChangeKind.ListRemoved, list.Project, list));
    }

    public async Task MoveListAsync(ItemList list, Project target, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(target);
        Project source = list.Project;
        if (ReferenceEquals(source, target))
        {
            return;
        }

        await Locked(() => Store.MoveListAsync(list, target, ct), ct).ConfigureAwait(false);
        Raise(new RepositoryChangedEventArgs(ChangeKind.ListMoved, target, list) { PreviousProject = source });
    }

    public async Task ReorderListsAsync(Project project, IReadOnlyList<ItemList> newOrder, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        await Locked(() => Store.ReorderListsAsync(project, newOrder, ct), ct).ConfigureAwait(false);
        Raise(new RepositoryChangedEventArgs(ChangeKind.ListsReordered, project));
    }

    // ---------------------------------------------------------------- items

    public async Task<Item> CreateItemAsync(ItemList list, Item template, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(list);
        var derived = new List<RepositoryChangedEventArgs>();
        var item = await Locked(async () =>
        {
            var created = await Store.CreateItemAsync(list, template, ct).ConfigureAwait(false);
            await ReconcileMilestonesAsync([list], derived, ct).ConfigureAwait(false);
            return created;
        }, ct).ConfigureAwait(false);
        Raise(new RepositoryChangedEventArgs(ChangeKind.ItemAdded, list.Project, list, item));
        RaiseAll(derived);
        return item;
    }

    public async Task SaveItemAsync(Item item, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        var derived = new List<RepositoryChangedEventArgs>();
        await Locked(async () =>
        {
            if (item is TaskItem milestone && item.List is { } owner)
            {
                MilestoneState.Apply(owner, milestone); // a milestone with tasks cannot be marked by hand
            }

            await Store.SaveItemAsync(item, ct).ConfigureAwait(false);
            await ReconcileMilestonesAsync(item.List is { } list ? [list] : [], derived, ct).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
        Raise(new RepositoryChangedEventArgs(ChangeKind.ItemChanged, item.List?.Project, item.List, item));
        RaiseAll(derived);
    }

    public Task<IReadOnlyList<HistoryEntry>> ReadHistoryAsync(Item item, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        return Locked(() => Store.ReadHistoryAsync(item, ct), ct); // not halfway through a write of the same file
    }

    public async Task RestoreVersionAsync(Item item, HistoryEntry version, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(version);
        HistoryRestore.Apply(version.ToItem(), item);
        using (HistoryContext.Use(HistoryContext.Source, HistoryKind.Restored))
        {
            await SaveItemAsync(item, ct).ConfigureAwait(false);
        }
    }

    public async Task DeleteItemAsync(Item item, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        var list = item.List;
        var derived = new List<RepositoryChangedEventArgs>();
        await Locked(async () =>
        {
            await Store.DeleteItemAsync(item, ct).ConfigureAwait(false);
            await ReconcileMilestonesAsync(list is null ? [] : [list], derived, ct).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
        Raise(new RepositoryChangedEventArgs(ChangeKind.ItemRemoved, list?.Project, list, item));
        RaiseAll(derived);
    }

    public async Task<Item> MoveItemAsync(Item item, ItemList target, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(target);
        var source = item.List;
        var derived = new List<RepositoryChangedEventArgs>();
        var moved = await Locked(async () =>
        {
            var result = await Store.MoveItemAsync(item, target, ct).ConfigureAwait(false);
            if (!ReferenceEquals(result, item))
            {
                await ReconcileMilestonesAsync(source is null ? [target] : [source, target], derived, ct).ConfigureAwait(false);
            }

            return result;
        }, ct).ConfigureAwait(false);
        if (ReferenceEquals(moved, item))
        {
            return item;
        }

        Raise(new RepositoryChangedEventArgs(ChangeKind.ItemMoved, target.Project, target, moved)
        {
            PreviousItem = item,
            PreviousList = source,
        });
        RaiseAll(derived);
        return moved;
    }

    public async Task ReorderAsync(ItemList list, IReadOnlyList<Item> newOrder, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(list);
        await Locked(() => Store.ReorderAsync(list, newOrder, ct), ct).ConfigureAwait(false);
        Raise(new RepositoryChangedEventArgs(ChangeKind.ItemsReordered, list.Project, list));
    }

    // ---------------------------------------------------------------- external changes

    // ---------------------------------------------------------------- folders

    public string NextFolderName(ItemList list, NoteFolder? parent) => Store.NextFolderName(list, parent);

    public async Task<NoteFolder> CreateFolderAsync(ItemList list, NoteFolder? parent, string name, CancellationToken ct = default)
    {
        var folder = await Locked(() => Store.CreateFolderAsync(list, parent, name, ct), ct).ConfigureAwait(false);
        Raise(new RepositoryChangedEventArgs(ChangeKind.FolderAdded, list.Project, list) { Folder = folder });
        return folder;
    }

    public async Task RenameFolderAsync(NoteFolder folder, string newName, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(folder);
        string previous = folder.Name;
        await Locked(() => Store.RenameFolderAsync(folder, newName, ct), ct).ConfigureAwait(false);
        if (!previous.Equals(folder.Name, StringComparison.Ordinal))
        {
            Raise(new RepositoryChangedEventArgs(ChangeKind.FolderRenamed, folder.List.Project, folder.List) { Folder = folder, PreviousName = previous });
        }
    }

    public async Task MoveFolderAsync(NoteFolder folder, NoteFolder? target, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(folder);
        NoteFolder? previous = folder.Parent;
        if (ReferenceEquals(previous, target))
        {
            return;
        }

        await Locked(() => Store.MoveFolderAsync(folder, target, ct), ct).ConfigureAwait(false);
        Raise(new RepositoryChangedEventArgs(ChangeKind.FolderMoved, folder.List.Project, folder.List) { Folder = folder, PreviousFolder = previous });
    }

    public async Task DeleteFolderAsync(NoteFolder folder, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(folder);
        await Locked(() => Store.DeleteFolderAsync(folder, ct), ct).ConfigureAwait(false);
        Raise(new RepositoryChangedEventArgs(ChangeKind.FolderRemoved, folder.List.Project, folder.List) { Folder = folder });
    }

    public async Task SaveFolderAsync(NoteFolder folder, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(folder);
        await Locked(() => Store.SaveFolderAsync(folder, ct), ct).ConfigureAwait(false);
        Raise(new RepositoryChangedEventArgs(ChangeKind.FolderChanged, folder.List.Project, folder.List) { Folder = folder });
    }

    public async Task SyncAsync(IReadOnlyCollection<string> changedPaths, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(changedPaths);
        var events = new List<RepositoryChangedEventArgs>();
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!IsLoaded)
            {
                return;
            }

            await new ExternalSync(this, events).RunAsync(changedPaths, ct).ConfigureAwait(false);
            CoalesceItemEvents(events);
            await ReconcileMilestonesAsync(ListsTouchedBy(events), events, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        RaiseAll(events);
    }

    /// <summary>Item changes of one list in one external batch from this many on are reported as one <see cref="ChangeKind.StructureChanged"/> (see <see cref="CoalesceItemEvents"/>).</summary>
    internal const int CoalesceThreshold = 20;

    /// <summary>
    /// A checkout, a sync tool or a script can change hundreds of files of a list at once. Each item
    /// event makes every view patch its rows and lay the list out again, so many of them cost the UI
    /// seconds; one <see cref="ChangeKind.StructureChanged"/> for the list makes each view rebuild it
    /// once (unchanged items keep their instances, as after a list reload). Smaller batches keep their
    /// item events, which views apply more precisely.
    /// </summary>
    private static void CoalesceItemEvents(List<RepositoryChangedEventArgs> events)
    {
        static bool IsItemEvent(RepositoryChangedEventArgs e) =>
            e.Kind is ChangeKind.ItemAdded or ChangeKind.ItemChanged or ChangeKind.ItemRemoved && e.List is not null;

        var crowded = events.Where(IsItemEvent)
            .GroupBy(e => e.List!)
            .Where(g => g.Count() >= CoalesceThreshold)
            .Select(g => g.Key)
            .ToHashSet();
        if (crowded.Count == 0)
        {
            return;
        }

        var reported = events.Where(e => e.Kind == ChangeKind.StructureChanged && e.List is not null).Select(e => e.List!).ToHashSet();
        var result = new List<RepositoryChangedEventArgs>(events.Count);
        foreach (RepositoryChangedEventArgs e in events)
        {
            if (IsItemEvent(e) && crowded.Contains(e.List!))
            {
                if (reported.Add(e.List!))
                {
                    result.Add(new RepositoryChangedEventArgs(ChangeKind.StructureChanged, e.List!.Project, e.List) { IsExternal = true });
                }

                continue;
            }

            result.Add(e);
        }

        events.Clear();
        events.AddRange(result);
    }

    /// <summary>The task lists an external batch may have changed: the lists of the events, every list of a reloaded project, all of them after a reset.</summary>
    private List<ItemList> ListsTouchedBy(List<RepositoryChangedEventArgs> events)
    {
        if (events.Any(e => e.Kind == ChangeKind.Reset))
        {
            return Projects.SelectMany(p => p.Lists).ToList();
        }

        return events
            .SelectMany(e => e.List is not null ? [e.List] : e.Project?.Lists ?? [])
            .Distinct()
            .ToList();
    }

    /// <summary>One batch of watcher paths applied to the model. Runs under the gate.</summary>
    private sealed class ExternalSync(OrganizerRepository repo, List<RepositoryChangedEventArgs> events)
    {
        private readonly HashSet<string> _reloadedProjects = new(PathGuard.PathComparer);
        private readonly HashSet<string> _reloadedLists = new(PathGuard.PathComparer);

        public async Task RunAsync(IReadOnlyCollection<string> paths, CancellationToken ct)
        {
            string root = repo.Store.RootPath;
            var infos = paths
                .Select(p => DataPath.Classify(root, p))
                .Where(i => i.Kind != DataPathKind.Ignored)
                .DistinctBy(i => i.Path, PathGuard.PathComparer)
                // Shallow first so a reloaded subtree swallows the events of its children; within a
                // kind, paths that exist before ones that vanished so a rename shows up as one change.
                .OrderBy(i => i.Kind)
                .ThenByDescending(i => Path.Exists(i.Path))
                .ToList();

            foreach (var info in infos)
            {
                ct.ThrowIfCancellationRequested();
                switch (info.Kind)
                {
                    case DataPathKind.ProjectFolder:
                        await SyncProjectAsync(info.Path, ct).ConfigureAwait(false);
                        break;
                    case DataPathKind.ProjectMetadata:
                        await SyncProjectAsync(info.ProjectPath!, ct).ConfigureAwait(false);
                        break;
                    case DataPathKind.ListFolder:
                    case DataPathKind.ListMetadata:
                        await SyncListAsync(info.ProjectPath!, info.ListPath!, ct).ConfigureAwait(false);
                        break;
                    case DataPathKind.ItemFile:
                        await SyncItemAsync(info, ct).ConfigureAwait(false);
                        break;
                }

                if (events.Any(e => e.Kind == ChangeKind.Reset))
                {
                    return;
                }
            }
        }

        private async Task SyncProjectAsync(string projectPath, CancellationToken ct)
        {
            if (!_reloadedProjects.Add(projectPath))
            {
                return;
            }

            var project = repo.FindProjectByPath(projectPath);
            if (project is null)
            {
                if (!repo.Store.IsActiveProject(projectPath))
                {
                    return; // a folder that is no project (see ProjectRegistry), or an archived project
                }

                var added = await repo.Store.LoadProjectAsync(projectPath, ct).ConfigureAwait(false);
                if (added is not null)
                {
                    Volatile.Write(ref repo._projects, Sorted([.. repo._projects, added]));
                    Add(ChangeKind.ProjectAdded, added);
                }

                return;
            }

            if (await repo.Store.ReloadProjectAsync(project, ct).ConfigureAwait(false))
            {
                Volatile.Write(ref repo._projects, Sorted(repo._projects));
                Add(ChangeKind.StructureChanged, project);
                return;
            }

            if (project.IsDefault)
            {
                // The store recreates the default project on a full load; nothing smaller will do.
                repo._logger.LogWarning("Default project folder disappeared; reloading everything");
                events.Clear();
                await repo.LoadCoreAsync(ct).ConfigureAwait(false);
                events.Add(new RepositoryChangedEventArgs(ChangeKind.Reset) { IsExternal = true });
                return;
            }

            await repo.Store.ForgetProjectAsync(project, ct).ConfigureAwait(false);
            Volatile.Write(ref repo._projects, repo._projects.Where(p => !ReferenceEquals(p, project)).ToArray());
            Add(ChangeKind.ProjectRemoved, project);
        }

        private async Task SyncListAsync(string projectPath, string listPath, CancellationToken ct)
        {
            if (_reloadedProjects.Contains(projectPath) || !_reloadedLists.Add(listPath))
            {
                return;
            }

            var project = repo.FindProjectByPath(projectPath);
            if (project is null)
            {
                await SyncProjectAsync(projectPath, ct).ConfigureAwait(false);
                return;
            }

            var list = FindListByPath(project, listPath);
            if (list is null)
            {
                var added = await repo.Store.LoadListAsync(project, listPath, ct).ConfigureAwait(false);
                if (added is not null)
                {
                    Add(ChangeKind.ListAdded, project, added);
                }

                return;
            }

            var reloaded = await repo.Store.ReloadListAsync(list, ct).ConfigureAwait(false);
            if (reloaded is null)
            {
                Add(ChangeKind.ListRemoved, project, list);
            }
            else if (ReferenceEquals(reloaded, list))
            {
                Add(ChangeKind.StructureChanged, project, list);
            }
            else
            {
                Add(ChangeKind.ListRemoved, project, list);
                Add(ChangeKind.ListAdded, project, reloaded);
            }
        }

        private async Task SyncItemAsync(DataPathInfo info, CancellationToken ct)
        {
            if (_reloadedProjects.Contains(info.ProjectPath!) || _reloadedLists.Contains(info.ListPath!))
            {
                return;
            }

            var project = repo.FindProjectByPath(info.ProjectPath!);
            var list = project is null ? null : FindListByPath(project, info.ListPath!);
            if (project is null || list is null)
            {
                await SyncListAsync(info.ProjectPath!, info.ListPath!, ct).ConfigureAwait(false);
                return;
            }

            string directory = Path.GetDirectoryName(info.Path) ?? "";
            if (!directory.Equals(list.Path, PathGuard.PathComparison) && list.FolderAt(directory) is null)
            {
                // A file in a folder the model does not know yet (created together with the file): reload the whole list.
                await SyncListAsync(info.ProjectPath!, info.ListPath!, ct).ConfigureAwait(false);
                return;
            }

            bool wasUnreadable = repo.Store.UnreadableFiles.Any(f => f.Path.Equals(info.Path, PathGuard.PathComparison));
            var result = await repo.Store.ReloadItemAsync(list, info.Path, ct).ConfigureAwait(false);
            switch (result.Kind)
            {
                case ItemReloadKind.Unchanged when wasUnreadable:
                    Add(ChangeKind.UnreadableFilesChanged, project, list, result.Item); // readable again, nothing else changed
                    break;
                case ItemReloadKind.Added:
                    Add(ChangeKind.ItemAdded, project, list, result.Item);
                    break;
                case ItemReloadKind.Changed:
                    events.Add(new RepositoryChangedEventArgs(ChangeKind.ItemChanged, project, list, result.Item)
                    {
                        PreviousItem = result.Previous,
                        IsExternal = true,
                    });
                    break;
                case ItemReloadKind.Removed:
                    Add(ChangeKind.ItemRemoved, project, list, result.Previous);
                    break;
                case ItemReloadKind.Unreadable:
                    repo._logger.LogWarning("Ignoring unreadable item file {File}", info.Path);
                    Add(ChangeKind.UnreadableFilesChanged, project, list, result.Item);
                    break;
            }
        }

        private void Add(ChangeKind kind, Project? project, ItemList? list = null, Item? item = null) =>
            events.Add(new RepositoryChangedEventArgs(kind, project, list, item) { IsExternal = true });

        private static ItemList? FindListByPath(Project project, string path) =>
            project.Lists.FirstOrDefault(l => l.Path.Equals(path, PathGuard.PathComparison));
    }

    private Project? FindProjectByPath(string path) =>
        Projects.FirstOrDefault(p => p.Path.Equals(path, PathGuard.PathComparison));

    // ---------------------------------------------------------------- helpers

    private async Task Locked(Func<Task> action, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await action().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<T> Locked<T>(Func<Task<T>> action, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await action().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Writes every milestone of the task lists among <paramref name="lists"/> whose Done no longer
    /// matches its tasks (see <see cref="MilestoneState"/>) and queues an <see cref="ChangeKind.ItemChanged"/>
    /// for each. Runs under the gate, after the change that may have upset the milestones.
    /// </summary>
    /// <summary>The lists a new project gets in the app and through the MCP server: one of each kind, named after it.</summary>
    public static IReadOnlyList<ListType> StandardLists { get; } = [ListType.Issues, ListType.Tasks, ListType.Notes];

    /// <summary>
    /// Gives <paramref name="project"/> each of the <see cref="StandardLists"/> it has no list of yet
    /// (a taken-over folder may hold some). Named "Issues", "Tasks", "Notes" ("Notes 2" when a folder
    /// has the name). A failure is logged: the project is created already and stays.
    /// </summary>
    private async Task AddStandardListsAsync(Project project, CancellationToken ct)
    {
        foreach (ListType type in StandardLists)
        {
            if (project.Lists.Any(l => l.Type == type))
            {
                continue;
            }

            try
            {
                await Store.CreateListAsync(project, Store.NextListName(project, type), type, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                _logger.LogWarning(ex, "Could not create the {Type} list of the new project {Project}", type, project.Name);
            }
        }
    }

    private async Task ReconcileMilestonesAsync(IEnumerable<ItemList> lists, List<RepositoryChangedEventArgs> events, CancellationToken ct)
    {
        foreach (ItemList list in lists.Where(l => l.Type == ListType.Tasks).Distinct())
        {
            foreach (TaskItem milestone in MilestoneState.Reconcile(list))
            {
                await Store.SaveItemAsync(milestone, ct).ConfigureAwait(false);
                events.Add(new RepositoryChangedEventArgs(ChangeKind.ItemChanged, list.Project, list, milestone) { IsDerived = true });
            }
        }
    }

    private void RaiseAll(List<RepositoryChangedEventArgs> events)
    {
        foreach (var e in events)
        {
            Raise(e);
        }
    }

    private static Project[] Sorted(IEnumerable<Project> projects) =>
        projects
            .OrderByDescending(p => p.IsDefault)
            .ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();

    private void Raise(RepositoryChangedEventArgs args)
    {
        var handlers = Changed;
        if (handlers is null)
        {
            return;
        }

        try
        {
            handlers(this, args);
        }
        catch (Exception ex)
        {
            // A misbehaving subscriber must not undo a change that is already on disk.
            _logger.LogError(ex, "Repository Changed handler threw for {Change}", args);
        }
    }
}

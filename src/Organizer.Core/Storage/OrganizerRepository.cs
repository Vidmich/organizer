using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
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

    public bool IsLoaded { get; private set; }

    public event EventHandler<RepositoryChangedEventArgs>? Changed;

    // ---------------------------------------------------------------- loading & lookup

    public async Task LoadAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var projects = await Store.LoadAllAsync(ct).ConfigureAwait(false);
            Volatile.Write(ref _projects, [.. projects]);
            IsLoaded = true;
        }
        finally
        {
            _gate.Release();
        }

        Raise(new RepositoryChangedEventArgs(ChangeKind.Reset));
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

    public async Task<Project> CreateProjectAsync(string name, CancellationToken ct = default)
    {
        var project = await Locked(() => Store.CreateProjectAsync(name, ct), ct).ConfigureAwait(false);
        Volatile.Write(ref _projects, Sorted([.. _projects, project]));
        Raise(new RepositoryChangedEventArgs(ChangeKind.ProjectAdded, project));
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

    // ---------------------------------------------------------------- lists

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

    // ---------------------------------------------------------------- items

    public async Task<Item> CreateItemAsync(ItemList list, Item template, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(list);
        var item = await Locked(() => Store.CreateItemAsync(list, template, ct), ct).ConfigureAwait(false);
        Raise(new RepositoryChangedEventArgs(ChangeKind.ItemAdded, list.Project, list, item));
        return item;
    }

    public async Task SaveItemAsync(Item item, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        await Locked(() => Store.SaveItemAsync(item, ct), ct).ConfigureAwait(false);
        Raise(new RepositoryChangedEventArgs(ChangeKind.ItemChanged, item.List?.Project, item.List, item));
    }

    public async Task DeleteItemAsync(Item item, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        var list = item.List;
        await Locked(() => Store.DeleteItemAsync(item, ct), ct).ConfigureAwait(false);
        Raise(new RepositoryChangedEventArgs(ChangeKind.ItemRemoved, list?.Project, list, item));
    }

    public async Task<Item> MoveItemAsync(Item item, ItemList target, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(target);
        var source = item.List;
        var moved = await Locked(() => Store.MoveItemAsync(item, target, ct), ct).ConfigureAwait(false);
        if (ReferenceEquals(moved, item))
        {
            return item;
        }

        Raise(new RepositoryChangedEventArgs(ChangeKind.ItemMoved, target.Project, target, moved)
        {
            PreviousItem = item,
            PreviousList = source,
        });
        return moved;
    }

    public async Task ReorderAsync(ItemList list, IReadOnlyList<Item> newOrder, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(list);
        await Locked(() => Store.ReorderAsync(list, newOrder, ct), ct).ConfigureAwait(false);
        Raise(new RepositoryChangedEventArgs(ChangeKind.ItemsReordered, list.Project, list));
    }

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

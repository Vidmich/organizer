using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Organizer.Core.History;
using Organizer.Core.Markdown;
using Organizer.Core.Model;

namespace Organizer.Core.Storage;

/// <summary>
/// <see cref="IOrganizerStore"/> over the folder layout from task 02:
/// <c>&lt;root&gt;/&lt;project&gt;/&lt;list&gt;/NNNN-slug.md</c> with <c>_project.md</c> / <c>_list.md</c> metadata.
/// A notes list may hold sub-folders (<see cref="NoteFolder"/>, any depth, <c>_folder.md</c> metadata)
/// whose note files belong to the list like the ones at its top level.
/// <para>
/// All file writes are atomic (temp file + move) and recorded in <see cref="SelfWrites"/>.
/// Id allocation is serialized per list. Deletes go through <see cref="IFileDeleter"/>
/// (Recycle Bin by default).
/// </para>
/// </summary>
public sealed partial class FileOrganizerStore : IOrganizerStore
{
    /// <summary>Name of the notes list created together with a brand-new default project.</summary>
    public const string DefaultListName = "Notes";

    private readonly ItemMapper _mapper;
    private readonly IFileDeleter _deleter;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _listLocks = new(PathGuard.PathComparer);
    private readonly ConcurrentDictionary<string, string> _unreadable = new(PathGuard.PathComparer);

    public FileOrganizerStore(
        string rootPath,
        ItemMapper? mapper = null,
        SelfWriteTracker? selfWrites = null,
        IFileDeleter? deleter = null,
        TimeProvider? timeProvider = null,
        ILogger<FileOrganizerStore>? logger = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);

        RootPath = PathGuard.Normalize(rootPath);
        _mapper = mapper ?? ItemMapper.Default;
        SelfWrites = selfWrites ?? new SelfWriteTracker(timeProvider);
        _deleter = deleter ?? RecycleBinFileDeleter.Instance;
        _time = timeProvider ?? TimeProvider.System;
        _logger = logger ?? NullLogger<FileOrganizerStore>.Instance;
    }

    public string RootPath { get; }

    public SelfWriteTracker SelfWrites { get; }

    public IReadOnlyList<UnreadableFile> UnreadableFiles
    {
        get
        {
            foreach (string gone in _unreadable.Keys.Where(p => !File.Exists(p)).ToList())
            {
                _unreadable.TryRemove(gone, out _); // deleted, or its folder renamed or removed
            }

            return _unreadable
                .Select(kv => new UnreadableFile(kv.Key, kv.Value))
                .OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    // ---------------------------------------------------------------- loading

    public async Task<IReadOnlyList<Project>> LoadAllAsync(CancellationToken ct = default)
    {
        _unreadable.Clear();
        Directory.CreateDirectory(RootPath);
        await EnsureDefaultProjectAsync(ct).ConfigureAwait(false);

        // Only the projects the registry names are loaded; one listing of the root tells which of
        // their folders still exist (and their casing). Archived projects are not touched.
        ProjectRegistry registry = ProjectRegistry.Load(RootPath, _logger);
        var folders = Directory.EnumerateDirectories(RootPath)
            .Select(Path.GetFileName)
            .OfType<string>()
            .Where(n => !n.StartsWith('.'))
            .ToDictionary(n => n, n => n, PathGuard.PathComparer);
        registry.SetActive(folders[Project.DefaultName]); // never archived, always loaded

        foreach (ArchivedProject archived in registry.Archived.Where(a => !folders.ContainsKey(a.Name)))
        {
            _logger.LogWarning("Archived project folder {Folder} is gone; dropping it from {File}", archived.Path, ProjectRegistry.FileName);
            registry.Remove(archived.Name);
        }

        var projects = new List<Project>();
        foreach (string name in registry.ActiveNames)
        {
            ct.ThrowIfCancellationRequested();
            if (!folders.TryGetValue(name, out string? actual))
            {
                _logger.LogWarning("Project folder {Folder} is gone; dropping it from {File}", Path.Combine(RootPath, name), ProjectRegistry.FileName);
                registry.Remove(name);
                continue;
            }

            if (!actual.Equals(name, StringComparison.Ordinal))
            {
                registry.Rename(name, actual); // renamed by hand in casing only
            }

            var project = await LoadProjectAsync(Path.Combine(RootPath, actual), ct).ConfigureAwait(false);
            if (project is not null)
            {
                projects.Add(project);
            }
        }

        _registry = registry;
        await SaveRegistryQuietlyAsync(ct).ConfigureAwait(false);
        projects.Sort(CompareProjects);
        return projects;
    }

    public async Task<Project?> LoadProjectAsync(string projectPath, CancellationToken ct = default)
    {
        projectPath = PathGuard.EnsureUnder(RootPath, PathGuard.Normalize(projectPath));
        if (!Directory.Exists(projectPath))
        {
            return null;
        }

        string name = Path.GetFileName(projectPath);
        var project = new Project(name, projectPath);

        // Files unchanged since the index was written come from it; the rest are read.
        var index = ProjectIndex.Load(projectPath, _logger);
        string metaPath = Path.Combine(projectPath, Project.MetadataFileName);
        var meta = ReadProjectMetadata(metaPath, index);
        if (meta is not null)
        {
            project.IsDefault = meta.IsDefault;
            project.Description = meta.Description;
            project.Created = meta.Created;
        }

        project.IsDefault |= name.Equals(Project.DefaultName, PathGuard.PathComparison);

        foreach (string dir in Directory.EnumerateDirectories(projectPath))
        {
            ct.ThrowIfCancellationRequested();
            if (IsIgnoredFolder(dir))
            {
                continue;
            }

            await LoadListAsync(project, dir, index, ct).ConfigureAwait(false);
        }

        SortLists(project);
        if (index.Changed)
        {
            await index.SaveAsync(ct).ConfigureAwait(false);
        }

        return project;
    }

    public Task<ItemList?> LoadListAsync(Project project, string listPath, CancellationToken ct = default) =>
        LoadListAsync(project, listPath, index: null, ct);

    /// <summary>Loads a list, taking unchanged items from <paramref name="index"/> when one is given (a project load).</summary>
    private async Task<ItemList?> LoadListAsync(Project project, string listPath, ProjectIndex? index, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(project);
        listPath = PathGuard.EnsureUnder(project.Path, PathGuard.Normalize(listPath));
        if (!Directory.Exists(listPath))
        {
            return null;
        }

        string name = Path.GetFileName(listPath);
        var meta = ReadListMetadata(listPath, index);
        var list = new ItemList(project, name, meta.Type, listPath)
        {
            NextId = meta.NextId,
            Order = meta.Order,
            Created = meta.Created,
        };

        if (list.Type == ListType.Notes)
        {
            foreach (string dir in Directory.EnumerateDirectories(listPath))
            {
                ct.ThrowIfCancellationRequested();
                if (!IsIgnoredFolder(dir))
                {
                    await LoadFolderAsync(list, null, dir, index, ct).ConfigureAwait(false);
                }
            }
        }

        // Collected first and published once, sorted: adding one by one would copy the list's
        // snapshot (see SnapshotList) for every item.
        var items = new List<Item>();
        foreach (FileInfo file in ItemFiles(list))
        {
            ct.ThrowIfCancellationRequested();
            if (LoadItem(list, file, index) is { } item)
            {
                items.Add(item);
            }
        }

        list.Items.ReplaceAll(items.OrderBy(i => i.Order).ThenBy(i => i.Id));

        // nextId in _list.md can lag behind files copied in from elsewhere; never hand out a used id.
        list.NextId = Math.Max(list.NextId, MaxItemId(list) + 1);

        var existing = project.Lists.FirstOrDefault(l => l.Path.Equals(listPath, PathGuard.PathComparison));
        if (existing is not null)
        {
            project.Lists.Remove(existing);
        }

        project.Lists.Add(list);
        SortLists(project);
        return list;
    }

    public Task<Item?> LoadItemAsync(ItemList list, string filePath, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(list);
        filePath = PathGuard.EnsureUnder(list.Path, PathGuard.Normalize(filePath));
        var file = new FileInfo(filePath);
        return Task.FromResult(file.Exists ? LoadItem(list, file, index: null) : null);
    }

    /// <summary>
    /// Reads one item file (synchronously: the loads run on a worker and small files are read
    /// faster that way than through overlapped I/O). With an <paramref name="index"/>, an item whose
    /// file is unchanged comes from there and a freshly read one is recorded.
    /// </summary>
    private Item? LoadItem(ItemList list, FileInfo file, ProjectIndex? index)
    {
        string filePath = file.FullName;
        string directory = Path.GetDirectoryName(filePath) ?? "";
        NoteFolder? folder = null;
        if (!directory.Equals(list.Path, PathGuard.PathComparison))
        {
            folder = list.FolderAt(directory);
            if (folder is null)
            {
                _logger.LogWarning("Skipping item file {File}: its folder is not part of list '{List}'", filePath, list);
                return null;
            }
        }

        Item? item = index?.TryGet(file, list.Type);
        if (item is null)
        {
            try
            {
                string text = File.ReadAllText(filePath);
                MarkdownDocument doc = FrontMatterSerializer.Parse(text);
                if (doc.QuotedLines.Count > 0)
                {
                    _logger.LogWarning("Read unquoted value(s) on line(s) {Lines} of {File} as text; the next save writes them quoted", string.Join(", ", doc.QuotedLines), filePath);
                }

                item = _mapper.ToItem(doc, list.Type, filePath);
                FillMissingTimes(item, doc, file);
                index?.Record(file, item);
            }
            catch (Exception ex) when (ex is FrontMatterSerializer.FrontMatterFormatException or IOException or UnauthorizedAccessException)
            {
                _logger.LogError(ex, "Skipping unreadable item file {File}", filePath);
                _unreadable[filePath] = ex.Message;
                return null;
            }
        }

        _unreadable.TryRemove(filePath, out _);
        item.FilePath = filePath;
        item.List = list;
        item.Folder = folder;
        return item;
    }

    /// <summary>
    /// Creates the <see cref="NoteFolder"/> for a directory (metadata, sub-folders recursively) and
    /// hooks it into <paramref name="parent"/> or the list's top level. Items are not loaded here;
    /// see <see cref="ItemFiles"/>.
    /// </summary>
    private async Task<NoteFolder> LoadFolderAsync(ItemList list, NoteFolder? parent, string dirPath, ProjectIndex? index, CancellationToken ct)
    {
        var folder = new NoteFolder(list, parent, Path.GetFileName(dirPath), dirPath);
        ReadFolderMetadataInto(folder, index);
        IList<NoteFolder> level = parent?.Folders ?? list.Folders;
        level.Add(folder);
        SortFolders(level);

        foreach (string dir in Directory.EnumerateDirectories(dirPath))
        {
            ct.ThrowIfCancellationRequested();
            if (!IsIgnoredFolder(dir))
            {
                await LoadFolderAsync(list, folder, dir, index, ct).ConfigureAwait(false);
            }
        }

        return folder;
    }

    /// <summary>
    /// Every item file of the list: the ones at the top level, then the ones in each folder. The
    /// directory listing already carries each file's time and length, which the index compares.
    /// </summary>
    private static IEnumerable<FileInfo> ItemFiles(ItemList list) =>
        ItemFileInfosIn(list.Path).Concat(list.AllFolders().SelectMany(f => ItemFileInfosIn(f.Path)));

    private static IEnumerable<FileInfo> ItemFileInfosIn(string directory) =>
        Directory.Exists(directory)
            ? new DirectoryInfo(directory).EnumerateFiles("*.md").Where(f => SlugHelper.TryParseItemFileName(f.Name, out _, out _))
            : [];

    /// <summary>The <c>NNNN-slug.md</c> files directly in <paramref name="directory"/>.</summary>
    private static IEnumerable<string> ItemFilesIn(string directory) =>
        Directory.Exists(directory)
            ? Directory.EnumerateFiles(directory, "*.md").Where(f => SlugHelper.TryParseItemFileName(f, out _, out _))
            : [];

    /// <summary>Item files in <paramref name="directory"/> and every sub-directory that is not a dot-folder.</summary>
    private static IEnumerable<string> ItemFilesUnder(string directory)
    {
        foreach (string file in ItemFilesIn(directory))
        {
            yield return file;
        }

        if (!Directory.Exists(directory))
        {
            yield break;
        }

        foreach (string dir in Directory.EnumerateDirectories(directory))
        {
            if (IsIgnoredFolder(dir))
            {
                continue;
            }

            foreach (string file in ItemFilesUnder(dir))
            {
                yield return file;
            }
        }
    }

    // ---------------------------------------------------------------- projects

    public async Task<Project> CreateProjectAsync(string name, CancellationToken ct = default)
    {
        string folder = ToFolderName(name);
        string path = PathGuard.Combine(RootPath, folder);
        ProjectRegistry registry = Registry;
        if (registry.IsArchived(folder))
        {
            throw new InvalidOperationException($"An archived project named '{folder}' already exists; unarchive it instead.");
        }

        if (Directory.Exists(path))
        {
            if (registry.IsActive(folder))
            {
                throw new InvalidOperationException($"A project named '{folder}' already exists.");
            }

            return await AdoptProjectFolderAsync(registry, path, ct).ConfigureAwait(false);
        }

        var project = new Project(folder, path)
        {
            Created = Now(),
            IsDefault = folder.Equals(Project.DefaultName, PathGuard.PathComparison),
        };

        SelfWrites.Mark(path);
        Directory.CreateDirectory(path);
        await WriteProjectMetadataAsync(project, new ProjectMetadata { IsDefault = project.IsDefault, Created = project.Created }, ct)
            .ConfigureAwait(false);
        registry.SetActive(folder);
        await registry.SaveAsync(ct).ConfigureAwait(false);
        return project;
    }

    /// <summary>
    /// A project is created with the name of a folder that is there but not in the registry (copied in
    /// by hand): the folder becomes the project, with what it holds. It gets a <c>_project.md</c>
    /// when it has none.
    /// </summary>
    private async Task<Project> AdoptProjectFolderAsync(ProjectRegistry registry, string path, CancellationToken ct)
    {
        string actual = ActualPath(path) ?? path;
        string folder = Path.GetFileName(actual);
        if (!File.Exists(Path.Combine(actual, Project.MetadataFileName)))
        {
            var stub = new Project(folder, actual) { Created = Now() };
            await WriteProjectMetadataAsync(stub, new ProjectMetadata { Created = stub.Created }, ct).ConfigureAwait(false);
        }

        Project project = await LoadProjectAsync(actual, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"The folder '{folder}' could not be read.");
        registry.SetActive(folder);
        await registry.SaveAsync(ct).ConfigureAwait(false);
        _logger.LogInformation("Created project {Project} from the existing folder {Folder}", folder, actual);
        return project;
    }

    public Task RenameProjectAsync(Project project, string newName, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (project.IsDefault)
        {
            throw new InvalidOperationException($"The '{Project.DefaultName}' project cannot be renamed.");
        }

        string folder = ToFolderName(newName);
        if (folder.Equals(project.Name, StringComparison.Ordinal))
        {
            return Task.CompletedTask;
        }

        string newPath = PathGuard.Combine(RootPath, folder);
        bool caseOnly = folder.Equals(project.Name, PathGuard.PathComparison);
        if (!caseOnly && Registry.IsArchived(folder))
        {
            throw new InvalidOperationException($"An archived project named '{folder}' already exists.");
        }

        if (!caseOnly && Directory.Exists(newPath))
        {
            throw new InvalidOperationException(Registry.IsActive(folder)
                ? $"A project named '{folder}' already exists."
                : $"A folder named '{folder}' already exists in the data folder.");
        }

        MoveDirectory(project.Path, newPath);
        Registry.Rename(project.Name, folder);
        project.Name = folder;
        Rebase(project, newPath);
        return Registry.SaveAsync(ct);
    }

    public Task DeleteProjectAsync(Project project, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (project.IsDefault)
        {
            throw new InvalidOperationException($"The '{Project.DefaultName}' project cannot be deleted.");
        }

        PathGuard.EnsureUnder(RootPath, project.Path);
        SelfWrites.Mark(project.Path);
        if (Directory.Exists(project.Path))
        {
            _deleter.DeleteDirectory(project.Path);
        }

        foreach (var list in project.Lists)
        {
            _listLocks.TryRemove(list.Path, out _);
        }

        Registry.Remove(project.Name);
        return Registry.SaveAsync(ct);
    }

    // ---------------------------------------------------------------- lists

    public string NextListName(Project project, ListType type)
    {
        ArgumentNullException.ThrowIfNull(project);
        string baseName = type.ToString();
        for (int n = 1; ; n++)
        {
            string candidate = n == 1 ? baseName : $"{baseName} {n}";
            bool taken = project.Lists.Any(l => l.Name.Equals(candidate, PathGuard.PathComparison))
                || Path.Exists(PathGuard.Combine(project.Path, candidate)); // a folder, or a file in the way
            if (!taken)
            {
                return candidate;
            }
        }
    }

    public async Task<ItemList> CreateListAsync(Project project, string name, ListType type, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        string folder = ToFolderName(name);
        string path = PathGuard.Combine(project.Path, folder);
        if (Directory.Exists(path) || project.Lists.Any(l => l.Name.Equals(folder, PathGuard.PathComparison)))
        {
            throw new InvalidOperationException($"A list named '{folder}' already exists in project '{project.Name}'.");
        }

        var list = new ItemList(project, folder, type, path)
        {
            Created = Now(),
            Order = ManualOrder.Next(project.Lists.Select(l => l.Order)),
        };

        SelfWrites.Mark(path);
        Directory.CreateDirectory(path);
        await WriteListMetadataAsync(list, MetadataFor(list), ct).ConfigureAwait(false);
        project.Lists.Add(list);
        return list;
    }

    public Task RenameListAsync(ItemList list, string newName, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(list);
        string folder = ToFolderName(newName);
        if (folder.Equals(list.Name, StringComparison.Ordinal))
        {
            return Task.CompletedTask;
        }

        string newPath = PathGuard.Combine(list.Project.Path, folder);
        bool caseOnly = folder.Equals(list.Name, PathGuard.PathComparison);
        if (!caseOnly && (Directory.Exists(newPath) || list.Project.Lists.Any(l => l.Name.Equals(folder, PathGuard.PathComparison))))
        {
            throw new InvalidOperationException($"A list named '{folder}' already exists in project '{list.Project.Name}'.");
        }

        MoveDirectory(list.Path, newPath);
        _listLocks.TryRemove(list.Path, out _);
        list.Name = folder;
        Rebase(list, newPath);
        return Task.CompletedTask;
    }

    public Task DeleteListAsync(ItemList list, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(list);
        PathGuard.EnsureUnder(RootPath, list.Path);
        SelfWrites.Mark(list.Path);
        if (Directory.Exists(list.Path))
        {
            _deleter.DeleteDirectory(list.Path);
        }

        RemoveList(list);
        return Task.CompletedTask;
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

        string newPath = PathGuard.Combine(target.Path, list.Name);
        if (Directory.Exists(newPath) || target.Lists.Any(l => l.Name.Equals(list.Name, PathGuard.PathComparison)))
        {
            throw new InvalidOperationException($"A list named '{list.Name}' already exists in project '{target.Name}'.");
        }

        MoveDirectory(list.Path, newPath);
        _listLocks.TryRemove(list.Path, out _);
        source.Lists.Remove(list);
        list.Project = target;
        Rebase(list, newPath);
        list.Order = ManualOrder.Next(target.Lists.Select(l => l.Order));
        target.Lists.Add(list);
        await WriteListOrderAsync(list, ct).ConfigureAwait(false);
    }

    public async Task ReorderListsAsync(Project project, IReadOnlyList<ItemList> newOrder, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(newOrder);

        var ordered = new List<ItemList>(project.Lists.Count);
        foreach (var list in newOrder)
        {
            if (!ReferenceEquals(list.Project, project) || !project.Lists.Contains(list))
            {
                throw new ArgumentException($"List '{list}' does not belong to project '{project}'.", nameof(newOrder));
            }

            if (!ordered.Contains(list))
            {
                ordered.Add(list);
            }
        }

        foreach (var list in project.Lists)
        {
            if (!ordered.Contains(list))
            {
                ordered.Add(list);
            }
        }

        int[] orders = ManualOrder.Assign(ordered.Select(l => l.Order).ToArray());
        for (int i = 0; i < ordered.Count; i++)
        {
            if (ordered[i].Order != orders[i])
            {
                ordered[i].Order = orders[i];
                await WriteListOrderAsync(ordered[i], ct).ConfigureAwait(false);
            }
        }

        project.Lists.ReplaceAll(ordered);
    }

    /// <summary>Rewrites <c>_list.md</c> with the list's current order, keeping description and unknown fields.</summary>
    private async Task WriteListOrderAsync(ItemList list, CancellationToken ct)
    {
        var meta = ReadListMetadata(list.Path, index: null);
        meta.Type = list.Type;
        meta.NextId = Math.Max(meta.NextId, list.NextId);
        meta.Order = list.Order;
        if (meta.Created == default)
        {
            meta.Created = list.Created;
        }

        await WriteListMetadataAsync(list, meta, ct).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------- items

    public async Task<Item> CreateItemAsync(ItemList list, Item template, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(template);

        var item = template.ListType == list.Type && template.List is null && template.FilePath.Length == 0
            ? template
            : ItemConverter.Convert(template, list.Type);
        if (item.Folder is { } folder && !ReferenceEquals(folder.List, list))
        {
            item.Folder = null; // a folder of another list: the item goes to the top level
        }

        DateTimeOffset now = Now();
        item.Created = now;
        item.Updated = now;
        await AddItemAsync(list, item, ct).ConfigureAwait(false);
        await RecordHistoryAsync(list, null, item, HistoryKind.Created, HistoryContext.Source, ct: ct).ConfigureAwait(false);
        return item;
    }

    public async Task SaveItemAsync(Item item, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        var list = item.List ?? throw new InvalidOperationException("Item is not attached to a list.");
        if (item.FilePath.Length == 0)
        {
            throw new InvalidOperationException("Item has not been created yet; use CreateItemAsync.");
        }

        // A stale instance (replaced after an external change, see ReloadItemAsync) can still be
        // saved: it takes over the current file and becomes the list's item again.
        var current = list.Items.Contains(item) ? null : list.Items.FirstOrDefault(i => i.Id == item.Id);
        if (current is not null)
        {
            item.FilePath = current.FilePath;
        }

        Item? before = KeepsHistory(list) ? ReadSavedVersion(list, item.FilePath) : null;
        item.Updated = Now();
        await WriteItemAsync(item, list, ct).ConfigureAwait(false);

        if (current is not null)
        {
            list.Items[list.Items.IndexOf(current)] = item;
            current.List = null;
        }

        await RecordHistoryAsync(list, before, item, HistoryContext.EditKind, HistoryContext.Source, ct: ct).ConfigureAwait(false);
    }

    public Task DeleteItemAsync(Item item, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.FilePath.Length > 0)
        {
            PathGuard.EnsureUnder(RootPath, item.FilePath);
            SelfWrites.Mark(item.FilePath);
            if (File.Exists(item.FilePath))
            {
                _deleter.DeleteFile(item.FilePath);
            }
        }

        if (item.List is { } list)
        {
            DeleteHistory(list, item.Id);
        }

        Detach(item);
        return Task.CompletedTask;
    }

    public async Task<Item> MoveItemAsync(Item item, ItemList target, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(target);
        if (ReferenceEquals(item.List, target))
        {
            return item;
        }

        ItemList? from = item.List;
        var moved = ItemConverter.Convert(item, target.Type);
        moved.Updated = Now();
        await AddItemAsync(target, moved, ct).ConfigureAwait(false);
        if (from is not null)
        {
            await MoveHistoryAsync(item, from, moved, target, ct).ConfigureAwait(false);
        }

        // The content now lives in the target list, so the old file is removed permanently
        // rather than cluttering the Recycle Bin.
        if (item.FilePath.Length > 0 && File.Exists(item.FilePath))
        {
            SelfWrites.Mark(item.FilePath);
            File.Delete(item.FilePath);
        }

        Detach(item);
        return moved;
    }

    public async Task ReorderAsync(ItemList list, IReadOnlyList<Item> newOrder, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(newOrder);

        var ordered = new List<Item>(list.Items.Count);
        foreach (var item in newOrder)
        {
            if (!ReferenceEquals(item.List, list))
            {
                throw new ArgumentException($"Item #{item.Id} does not belong to list '{list}'.", nameof(newOrder));
            }

            if (!ordered.Contains(item))
            {
                ordered.Add(item);
            }
        }

        // Items omitted from the new order keep their relative position after the given ones.
        foreach (var item in list.Items)
        {
            if (!ordered.Contains(item))
            {
                ordered.Add(item);
            }
        }

        int[] orders = ManualOrder.Assign(ordered.Select(i => i.Order).ToArray());
        for (int i = 0; i < ordered.Count; i++)
        {
            var item = ordered[i];
            if (item.Order == orders[i])
            {
                continue;
            }

            // A pure reorder is not a content edit, so `updated` is left alone.
            item.Order = orders[i];
            await WriteItemAsync(item, list, ct).ConfigureAwait(false);
        }

        list.Items.ReplaceAll(ordered);
    }

    // ---------------------------------------------------------------- item helpers

    /// <summary>Allocates an id under the list lock, writes the file, bumps <c>nextId</c>, appends to the list.</summary>
    private async Task AddItemAsync(ItemList list, Item item, CancellationToken ct)
    {
        var gate = _listLocks.GetOrAdd(list.Path, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(list.Path);
            var meta = ReadListMetadata(list.Path, index: null);

            int id = Math.Max(Math.Max(meta.NextId, list.NextId), Math.Max(MaxItemId(list), MaxItemIdOnDisk(list.Path)) + 1);
            item.Id = id;
            item.Order = ManualOrder.Next(list.Items.Select(i => i.Order));
            item.List = list;
            item.FilePath = "";

            await WriteItemAsync(item, list, ct).ConfigureAwait(false);

            meta.NextId = id + 1;
            meta.Type = list.Type;
            await WriteListMetadataAsync(list, meta, ct).ConfigureAwait(false);
            list.NextId = id + 1;
            list.Items.Add(item);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Writes the item to its canonical path (in its folder, see <see cref="Item.Folder"/>), moving
    /// the existing file first if the slug or the folder changed.
    /// </summary>
    private async Task WriteItemAsync(Item item, ItemList list, CancellationToken ct)
    {
        if (item.Folder is { } folder && (!ReferenceEquals(folder.List, list) || !list.AllFolders().Contains(folder)))
        {
            item.Folder = null; // the folder is gone (or belongs elsewhere): the file goes to the top level
        }

        string target = PathGuard.Combine(item.Folder?.Path ?? list.Path, item.FileName);
        string old = item.FilePath;

        if (old.Length > 0 && !old.Equals(target, StringComparison.Ordinal))
        {
            if (File.Exists(target) && !old.Equals(target, PathGuard.PathComparison))
            {
                throw new IOException($"Cannot rename '{old}' to '{target}': the target file already exists.");
            }

            if (File.Exists(old))
            {
                SelfWrites.Mark(old);
                SelfWrites.Mark(target);
                File.Move(old, target, overwrite: true);
            }
        }

        string text = FrontMatterSerializer.Write(_mapper.ToDocument(item));
        await WriteTextAsync(target, text, ct).ConfigureAwait(false);
        item.FilePath = target;
    }

    private static void Detach(Item item)
    {
        item.List?.Items.Remove(item);
        item.List = null;
        item.FilePath = "";
    }

    private static int MaxItemId(ItemList list) => list.Items.Count == 0 ? 0 : list.Items.Max(i => i.Id);

    /// <summary>The highest item id among the files of the list folder, sub-folders included (ids are unique per list).</summary>
    private static int MaxItemIdOnDisk(string listPath)
    {
        int max = 0;
        foreach (string file in ItemFilesUnder(listPath))
        {
            if (SlugHelper.TryParseItemFileName(file, out int id, out _) && id > max)
            {
                max = id;
            }
        }

        return max;
    }

    // ---------------------------------------------------------------- file system helpers

    private async Task WriteTextAsync(string path, string text, CancellationToken ct)
    {
        PathGuard.EnsureUnder(RootPath, path);
        SelfWrites.Mark(path);
        await AtomicFile.WriteAllTextAsync(path, text, ct).ConfigureAwait(false);
        SelfWrites.Mark(path);
    }

    private void MoveDirectory(string from, string to)
    {
        PathGuard.EnsureUnder(RootPath, from);
        PathGuard.EnsureUnder(RootPath, to);
        SelfWrites.Mark(from);
        SelfWrites.Mark(to);
        Directory.Move(from, to);
    }

    private static void Rebase(Project project, string newPath)
    {
        project.Path = newPath;
        foreach (var list in project.Lists)
        {
            Rebase(list, Path.Combine(newPath, Path.GetFileName(list.Path)));
        }
    }

    private static void Rebase(ItemList list, string newPath)
    {
        list.Path = newPath;
        foreach (var item in list.Items)
        {
            if (item.Folder is null && item.FilePath.Length > 0)
            {
                item.FilePath = Path.Combine(newPath, Path.GetFileName(item.FilePath));
            }
        }

        foreach (NoteFolder folder in list.Folders)
        {
            Rebase(folder, Path.Combine(newPath, folder.Name));
        }
    }

    /// <summary>Points a folder, its items and its sub-folders at a new directory (rename or move of the folder or of something above it).</summary>
    private static void Rebase(NoteFolder folder, string newPath)
    {
        folder.Path = newPath;
        foreach (Item item in folder.Items)
        {
            if (item.FilePath.Length > 0)
            {
                item.FilePath = Path.Combine(newPath, Path.GetFileName(item.FilePath));
            }
        }

        foreach (NoteFolder child in folder.Folders)
        {
            Rebase(child, Path.Combine(newPath, child.Name));
        }
    }

    private static string ToFolderName(string name) => SlugHelper.ToFolderName(PathGuard.ValidateName(name));

    private static bool IsIgnoredFolder(string path) => Path.GetFileName(path).StartsWith('.');

    /// <summary>Current local time truncated to whole seconds, which is the precision the file format stores.</summary>
    private DateTimeOffset Now()
    {
        DateTimeOffset now = _time.GetLocalNow();
        return new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, now.Minute, now.Second, now.Offset);
    }

    private static int CompareProjects(Project a, Project b)
    {
        if (a.IsDefault != b.IsDefault)
        {
            return a.IsDefault ? -1 : 1;
        }

        return string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
    }

    private static void SortLists(Project project)
    {
        var sorted = project.Lists
            .OrderBy(l => l.Order)
            .ThenBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        project.Lists.ReplaceAll(sorted);
    }

    private static void SortItems(ItemList list)
    {
        list.Items.ReplaceAll(list.Items.OrderBy(i => i.Order).ThenBy(i => i.Id).ToList());
    }
}

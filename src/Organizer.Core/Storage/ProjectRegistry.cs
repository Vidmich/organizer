using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Organizer.Core.Model;

namespace Organizer.Core.Storage;

/// <summary>
/// The list of projects, <c>&lt;data&gt;/.organizer.json</c>: which folders of the data folder are
/// projects and which of them are archived (and since when). A start loads the active projects named
/// here and lists the archived ones from this file alone, without touching their folders; a folder
/// that is not named here (copied in by hand) is ignored until a project of that name is created.
/// <para>
/// A missing file is rebuilt from the folders that hold a <c>_project.md</c>, all active; an
/// unreadable one is kept as <c>.organizer.json.bak</c> and rebuilt the same way. Entries whose
/// folder is gone are dropped. The dot-name keeps the file out of the loaders and the watcher.
/// Changes come from the store under the repository's gate; reads (the UI listing the archived
/// projects) may come from any thread, so the entries are guarded by a lock.
/// </para>
/// </summary>
public sealed class ProjectRegistry
{
    public const string FileName = ".organizer.json";
    public const string BackupSuffix = ".bak";

    /// <summary>Bumped when the format changes; a file of a newer version is treated as unreadable.</summary>
    public const int CurrentVersion = 1;

    private readonly string _rootPath;
    private readonly ILogger _logger;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, RegistryEntry> _entries = new(PathGuard.PathComparer);
    private bool _changed;

    private ProjectRegistry(string rootPath, ILogger logger)
    {
        _rootPath = rootPath;
        _logger = logger;
    }

    /// <summary>True when the entries differ from the file: <see cref="SaveAsync"/> is due.</summary>
    public bool Changed
    {
        get
        {
            lock (_lock)
            {
                return _changed;
            }
        }
    }

    /// <summary>Names of the active projects, by name.</summary>
    public IReadOnlyList<string> ActiveNames
    {
        get
        {
            lock (_lock)
            {
                return _entries.Values.Where(e => !e.Archived).Select(e => e.Name).Order(StringComparer.OrdinalIgnoreCase).ToList();
            }
        }
    }

    /// <summary>The archived projects, most recently archived first.</summary>
    public IReadOnlyList<ArchivedProject> Archived
    {
        get
        {
            lock (_lock)
            {
                return _entries.Values
                    .Where(e => e.Archived)
                    .Select(e => new ArchivedProject(e.Name, Path.Combine(_rootPath, e.Name), e.ArchivedAt ?? default))
                    .OrderByDescending(p => p.ArchivedAt)
                    .ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ToList();
            }
        }
    }

    /// <summary>
    /// Reads the file in <paramref name="rootPath"/>; when it is missing or unreadable, builds the
    /// registry from the project folders there (and marks it <see cref="Changed"/>).
    /// </summary>
    public static ProjectRegistry Load(string rootPath, ILogger logger)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        ArgumentNullException.ThrowIfNull(logger);
        var registry = new ProjectRegistry(rootPath, logger);
        string path = Path.Combine(rootPath, FileName);
        if (File.Exists(path))
        {
            try
            {
                using FileStream stream = File.OpenRead(path);
                ProjectRegistryFile file = JsonSerializer.Deserialize(stream, ProjectRegistryJsonContext.Default.ProjectRegistryFile)
                    ?? throw new JsonException("The file is empty.");
                if (file.Version > CurrentVersion)
                {
                    throw new JsonException($"Version {file.Version} is newer than this app understands ({CurrentVersion}).");
                }

                foreach (RegistryEntry entry in file.Projects)
                {
                    string name = entry.Name.Trim();
                    if (name.Length > 0 && !name.StartsWith('.') && name.IndexOfAny(['/', '\\']) < 0)
                    {
                        registry._entries[name] = new RegistryEntry { Name = name, Archived = entry.Archived, ArchivedAt = entry.Archived ? entry.ArchivedAt : null };
                    }
                }

                return registry;
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
            {
                logger.LogWarning(ex, "Unreadable {File}; keeping it as {Backup} and rebuilding it from the project folders", path, FileName + BackupSuffix);
                registry._entries.Clear();
                TryBackUp(path, logger);
            }
        }
        else
        {
            logger.LogInformation("No {File} in {Root}; building it from the project folders", FileName, rootPath);
        }

        registry.RebuildFromFolders();
        return registry;
    }

    /// <summary>True when <paramref name="name"/> is an active project.</summary>
    public bool IsActive(string name)
    {
        lock (_lock)
        {
            return _entries.TryGetValue(name, out RegistryEntry? entry) && !entry.Archived;
        }
    }

    /// <summary>True when <paramref name="name"/> is an archived project.</summary>
    public bool IsArchived(string name)
    {
        lock (_lock)
        {
            return _entries.TryGetValue(name, out RegistryEntry? entry) && entry.Archived;
        }
    }

    /// <summary>Adds <paramref name="name"/> as an active project, or makes it active again.</summary>
    public void SetActive(string name)
    {
        lock (_lock)
        {
            if (_entries.TryGetValue(name, out RegistryEntry? entry) && !entry.Archived && entry.Name.Equals(name, StringComparison.Ordinal))
            {
                return;
            }

            _entries.Remove(name); // a different casing is replaced, not kept beside
            _entries[name] = new RegistryEntry { Name = name };
            _changed = true;
        }
    }

    public void Archive(string name, DateTimeOffset at)
    {
        lock (_lock)
        {
            _entries.Remove(name);
            _entries[name] = new RegistryEntry { Name = name, Archived = true, ArchivedAt = at };
            _changed = true;
        }
    }

    public void Remove(string name)
    {
        lock (_lock)
        {
            _changed |= _entries.Remove(name);
        }
    }

    /// <summary>A project's folder was renamed (or its casing corrected): the entry follows, keeping its state.</summary>
    public void Rename(string oldName, string newName)
    {
        lock (_lock)
        {
            _entries.Remove(oldName, out RegistryEntry? entry);
            _entries.Remove(newName);
            _entries[newName] = new RegistryEntry { Name = newName, Archived = entry?.Archived ?? false, ArchivedAt = entry?.ArchivedAt };
            _changed = true;
        }
    }

    /// <summary>Writes the file (atomically) when it changed; a failure is logged and thrown.</summary>
    public async Task SaveAsync(CancellationToken ct = default)
    {
        ProjectRegistryFile file;
        lock (_lock)
        {
            if (!_changed)
            {
                return;
            }

            file = new ProjectRegistryFile
            {
                Version = CurrentVersion,
                Projects = _entries.Values
                    .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(e => new RegistryEntry { Name = e.Name, Archived = e.Archived, ArchivedAt = e.ArchivedAt })
                    .ToList(),
            };
            _changed = false;
        }

        string path = Path.Combine(_rootPath, FileName);
        try
        {
            await AtomicFile.WriteAllTextAsync(path, JsonSerializer.Serialize(file, ProjectRegistryJsonContext.Default.ProjectRegistryFile), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            lock (_lock)
            {
                _changed = true;
            }

            _logger.LogWarning(ex, "Could not write {File}", path);
            throw;
        }
    }

    /// <summary>Every folder of the root that holds a <c>_project.md</c>, as an active project.</summary>
    private void RebuildFromFolders()
    {
        if (Directory.Exists(_rootPath))
        {
            foreach (string dir in Directory.EnumerateDirectories(_rootPath))
            {
                string name = Path.GetFileName(dir);
                if (!name.StartsWith('.') && File.Exists(Path.Combine(dir, Project.MetadataFileName)))
                {
                    _entries[name] = new RegistryEntry { Name = name };
                }
            }
        }

        _changed = true;
    }

    private static void TryBackUp(string path, ILogger logger)
    {
        try
        {
            File.Move(path, path + BackupSuffix, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not keep {File} as a backup", path);
        }
    }
}

/// <summary>The on-disk shape of <see cref="ProjectRegistry"/>.</summary>
public sealed class ProjectRegistryFile
{
    public int Version { get; set; }

    public List<RegistryEntry> Projects { get; set; } = [];
}

/// <summary>One project of a <see cref="ProjectRegistryFile"/>: its folder name, and when it was archived.</summary>
public sealed class RegistryEntry
{
    /// <summary>The project's folder name, directly under the data folder.</summary>
    public string Name { get; set; } = "";

    public bool Archived { get; set; }

    /// <summary>When the project was archived; null while it is active.</summary>
    public DateTimeOffset? ArchivedAt { get; set; }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
    WriteIndented = true)]
[JsonSerializable(typeof(ProjectRegistryFile))]
internal sealed partial class ProjectRegistryJsonContext : JsonSerializerContext
{
}

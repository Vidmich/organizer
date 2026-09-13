using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Organizer.Core.Model;

namespace Organizer.Core.Storage;

/// <summary>
/// The per-project cache, <c>&lt;project&gt;/.index.json</c>: every item of the project and the
/// project, list and folder metadata, each with the last-write time and length of its file. Loading
/// a project takes an entry from here when its file is unchanged and reads the file only otherwise,
/// so a start-up reads one file per project plus the files that changed since the last one. The
/// dot-name keeps the file out of the loaders and the watcher; it is rewritten after a load that
/// found differences and never touched in between (saves change the files' times, which is what
/// the next load compares).
/// <para>
/// An item or folder with unknown front-matter keys (<see cref="Item.ExtraFields"/>) is never
/// indexed: those values only round-trip through the file. A missing or unreadable index just means
/// every file is read.
/// </para>
/// </summary>
public sealed class ProjectIndex
{
    public const string FileName = ".index.json";

    /// <summary>Bumped when the entry format changes; an index of another version is ignored.</summary>
    public const int CurrentVersion = 1;

    private readonly string _projectPath;
    private readonly ILogger _logger;
    private readonly Dictionary<string, IndexedItem> _entries = new(PathGuard.PathComparer);
    private readonly Dictionary<string, IndexedMetadata> _metadata = new(PathGuard.PathComparer);
    private readonly HashSet<string> _seen = new(PathGuard.PathComparer);
    private bool _changed;

    private ProjectIndex(string projectPath, ILogger logger)
    {
        _projectPath = projectPath;
        _logger = logger;
    }

    /// <summary>Number of items the index holds.</summary>
    public int Count => _entries.Count;

    /// <summary>True when what was taken and recorded since <see cref="Load"/> differs from the file: <see cref="SaveAsync"/> is due.</summary>
    public bool Changed => _changed || _entries.Keys.Any(k => !_seen.Contains(k)) || _metadata.Keys.Any(k => !_seen.Contains(k));

    /// <summary>Reads <c>&lt;project&gt;/.index.json</c>; an absent, unreadable or outdated file gives an empty index.</summary>
    public static ProjectIndex Load(string projectPath, ILogger logger)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectPath);
        ArgumentNullException.ThrowIfNull(logger);
        var index = new ProjectIndex(projectPath, logger);
        string path = Path.Combine(projectPath, FileName);
        if (!File.Exists(path))
        {
            return index;
        }

        try
        {
            using FileStream stream = File.OpenRead(path);
            ProjectIndexFile? file = JsonSerializer.Deserialize(stream, ProjectIndexJsonContext.Default.ProjectIndexFile);
            if (file is null || file.Version != CurrentVersion)
            {
                logger.LogInformation("Ignoring {File}: version {Version} is not {Current}", path, file?.Version, CurrentVersion);
                index._changed = true;
                return index;
            }

            foreach (IndexedItem entry in file.Items)
            {
                if (entry.Path.Length > 0)
                {
                    index._entries[entry.Path] = entry;
                }
            }

            foreach (IndexedMetadata entry in file.Metadata)
            {
                if (entry.Path.Length > 0)
                {
                    index._metadata[entry.Path] = entry;
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Ignoring unreadable {File}; every file of the project is read", path);
            index._entries.Clear();
            index._metadata.Clear();
            index._changed = true;
        }

        return index;
    }

    /// <summary>
    /// The item for <paramref name="file"/> when the index holds it with the same last-write time
    /// and length, and of <paramref name="type"/>; null when the file has to be read. The item comes
    /// without <see cref="Item.List"/>, <see cref="Item.Folder"/> and <see cref="Item.FilePath"/>.
    /// </summary>
    public Item? TryGet(FileInfo file, ListType type)
    {
        ArgumentNullException.ThrowIfNull(file);
        string key = KeyOf(file.FullName);
        if (!_entries.TryGetValue(key, out IndexedItem? entry))
        {
            return null;
        }

        if (entry.Modified != file.LastWriteTimeUtc.Ticks || entry.Length != file.Length || entry.Kind != EnumNames.ToName(type))
        {
            return null;
        }

        _seen.Add(key);
        return ToItem(entry, type);
    }

    /// <summary>Records an item that was read from <paramref name="file"/> (or forgets it when it has extra fields).</summary>
    public void Record(FileInfo file, Item item)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(item);
        string key = KeyOf(file.FullName);
        _seen.Add(key);
        if (item.ExtraFields.Count > 0)
        {
            _changed |= _entries.Remove(key);
            return;
        }

        _entries[key] = ToEntry(key, file, item);
        _changed = true;
    }

    /// <summary>
    /// The metadata of <paramref name="file"/> (<c>_project.md</c>, <c>_list.md</c> or <c>_folder.md</c>)
    /// when the index holds it unchanged; null when the file has to be read.
    /// </summary>
    public IndexedMetadata? TryGetMetadata(FileInfo file, MetadataKind kind)
    {
        ArgumentNullException.ThrowIfNull(file);
        string key = KeyOf(file.FullName);
        if (!_metadata.TryGetValue(key, out IndexedMetadata? entry)
            || entry.Modified != file.LastWriteTimeUtc.Ticks || entry.Length != file.Length || entry.Kind != EnumNames.ToName(kind))
        {
            return null;
        }

        _seen.Add(key);
        return entry;
    }

    /// <summary>Records metadata read from <paramref name="file"/>; <paramref name="entry"/> null forgets the file (it carries extra fields).</summary>
    public void RecordMetadata(FileInfo file, MetadataKind kind, IndexedMetadata? entry)
    {
        ArgumentNullException.ThrowIfNull(file);
        string key = KeyOf(file.FullName);
        _seen.Add(key);
        if (entry is null)
        {
            _changed |= _metadata.Remove(key);
            return;
        }

        entry.Path = key;
        entry.Modified = file.LastWriteTimeUtc.Ticks;
        entry.Length = file.Length;
        entry.Kind = EnumNames.ToName(kind);
        _metadata[key] = entry;
        _changed = true;
    }

    /// <summary>Drops the entries no load has seen and writes the file (atomically).</summary>
    public async Task SaveAsync(CancellationToken ct = default)
    {
        foreach (string stale in _entries.Keys.Where(k => !_seen.Contains(k)).ToList())
        {
            _entries.Remove(stale);
        }

        foreach (string stale in _metadata.Keys.Where(k => !_seen.Contains(k)).ToList())
        {
            _metadata.Remove(stale);
        }

        var file = new ProjectIndexFile
        {
            Version = CurrentVersion,
            Items = _entries.Values.OrderBy(e => e.Path, StringComparer.Ordinal).ToList(),
            Metadata = _metadata.Values.OrderBy(e => e.Path, StringComparer.Ordinal).ToList(),
        };
        string path = Path.Combine(_projectPath, FileName);
        try
        {
            await AtomicFile.WriteAllTextAsync(path, JsonSerializer.Serialize(file, ProjectIndexJsonContext.Default.ProjectIndexFile), ct).ConfigureAwait(false);
            _changed = false;
            _logger.LogDebug("Wrote {File} ({Count} items, {Metadata} metadata files)", path, _entries.Count, _metadata.Count);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not write {File}; the next start reads the item files", path);
        }
    }

    /// <summary>The file's path relative to the project folder, with forward slashes.</summary>
    private string KeyOf(string fullPath) => Path.GetRelativePath(_projectPath, fullPath).Replace('\\', '/');

    private static IndexedItem ToEntry(string key, FileInfo file, Item item)
    {
        var entry = new IndexedItem
        {
            Path = key,
            Modified = file.LastWriteTimeUtc.Ticks,
            Length = file.Length,
            Kind = EnumNames.ToName(item.ListType),
            Id = item.Id,
            Title = item.Title,
            Body = item.Body,
            LineEnding = item.LineEnding,
            Order = item.Order,
            Tags = item.Tags.ToList(),
        };
        (entry.Created, entry.CreatedOffset) = IndexedTime.From(item.Created);
        (entry.Updated, entry.UpdatedOffset) = IndexedTime.From(item.Updated);
        switch (item)
        {
            case Issue issue:
                entry.Status = EnumNames.ToName(issue.Status);
                entry.Priority = EnumNames.ToName(issue.Priority);
                entry.Labels = issue.Labels.ToList();
                break;
            case TaskItem task:
                entry.Done = task.Done;
                entry.Due = task.Due?.DayNumber;
                entry.Priority = EnumNames.ToName(task.Priority);
                entry.Parent = task.ParentId;
                entry.Milestone = task.IsMilestone;
                break;
        }

        return entry;
    }

    /// <summary>Mirrors <see cref="Markdown.ItemMapper.ToItem"/> for the fields the index holds.</summary>
    private static Item ToItem(IndexedItem entry, ListType type)
    {
        Item item = Item.CreateFor(type);
        item.Id = entry.Id;
        item.Title = entry.Title;
        item.Body = entry.Body;
        item.LineEnding = entry.LineEnding;
        item.Order = entry.Order;
        item.Tags = entry.Tags.ToList();
        item.Created = IndexedTime.To(entry.Created, entry.CreatedOffset);
        item.Updated = IndexedTime.To(entry.Updated, entry.UpdatedOffset);
        switch (item)
        {
            case Issue issue:
                issue.Status = EnumNames.TryParse(entry.Status, out IssueStatus status) ? status : IssueStatus.Open;
                issue.Priority = EnumNames.TryParse(entry.Priority, out Priority priority) ? priority : Priority.Medium;
                issue.Labels = entry.Labels?.ToList() ?? [];
                break;
            case TaskItem task:
                task.Done = entry.Done ?? false;
                task.Due = entry.Due is { } day ? DateOnly.FromDayNumber(day) : null;
                task.Priority = EnumNames.TryParse(entry.Priority, out Priority taskPriority) ? taskPriority : Priority.Medium;
                task.ParentId = entry.Parent;
                task.IsMilestone = entry.Milestone ?? false;
                break;
        }

        return item;
    }
}

/// <summary>
/// Times in the index are ticks plus the offset in minutes, dates their day number and enums their
/// names: only numbers, strings and bools, so reading the file needs none of the serializer's
/// converters (whose first use costs more than reading the whole index).
/// </summary>
internal static class IndexedTime
{
    public static (long Ticks, int OffsetMinutes) From(DateTimeOffset time) => (time.Ticks, (int)time.Offset.TotalMinutes);

    public static DateTimeOffset To(long ticks, int offsetMinutes)
    {
        try
        {
            return new DateTimeOffset(ticks, TimeSpan.FromMinutes(offsetMinutes));
        }
        catch (ArgumentOutOfRangeException)
        {
            return default;
        }
    }
}

/// <summary>The on-disk shape of <see cref="ProjectIndex"/>.</summary>
public sealed class ProjectIndexFile
{
    public int Version { get; set; }

    public List<IndexedItem> Items { get; set; } = [];

    public List<IndexedMetadata> Metadata { get; set; } = [];
}

/// <summary>Which metadata file an <see cref="IndexedMetadata"/> entry stands for.</summary>
public enum MetadataKind
{
    Project,
    List,
    Folder,
}

/// <summary>The front matter and description of a <c>_project.md</c>, <c>_list.md</c> or <c>_folder.md</c>.</summary>
public sealed class IndexedMetadata
{
    /// <summary>Path relative to the project folder, forward slashes.</summary>
    public string Path { get; set; } = "";

    public long Modified { get; set; }

    public long Length { get; set; }

    /// <summary>The <see cref="MetadataKind"/>'s name.</summary>
    public string Kind { get; set; } = "";

    public string Description { get; set; } = "";

    /// <summary>Ticks; see <see cref="IndexedTime"/>.</summary>
    public long Created { get; set; }

    public int CreatedOffset { get; set; }

    // project

    public bool? IsDefault { get; set; }

    // list

    /// <summary>The list type's name.</summary>
    public string? Type { get; set; }

    public int? NextId { get; set; }

    public int? Order { get; set; }
}

/// <summary>One item of a <see cref="ProjectIndexFile"/>: the file it came from and every field of the item.</summary>
public sealed class IndexedItem
{
    /// <summary>Path relative to the project folder, forward slashes.</summary>
    public string Path { get; set; } = "";

    /// <summary><see cref="FileSystemInfo.LastWriteTimeUtc"/> of the file, in ticks.</summary>
    public long Modified { get; set; }

    public long Length { get; set; }

    /// <summary>The list type's name (<see cref="EnumNames"/>).</summary>
    public string Kind { get; set; } = "";

    public int Id { get; set; }

    public string Title { get; set; } = "";

    public string Body { get; set; } = "";

    public string LineEnding { get; set; } = "\n";

    public int Order { get; set; }

    public List<string> Tags { get; set; } = [];

    /// <summary>Ticks; see <see cref="IndexedTime"/>.</summary>
    public long Created { get; set; }

    public int CreatedOffset { get; set; }

    public long Updated { get; set; }

    public int UpdatedOffset { get; set; }

    // issues

    public string? Status { get; set; }

    public List<string>? Labels { get; set; }

    // issues and tasks

    public string? Priority { get; set; }

    // tasks

    public bool? Done { get; set; }

    /// <summary><see cref="DateOnly.DayNumber"/>.</summary>
    public int? Due { get; set; }

    public int? Parent { get; set; }

    public bool? Milestone { get; set; }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    WriteIndented = false)]
[JsonSerializable(typeof(ProjectIndexFile))]
internal sealed partial class ProjectIndexJsonContext : JsonSerializerContext
{
}

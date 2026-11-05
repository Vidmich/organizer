using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Organizer.Core.Model;

namespace Organizer.Core.Markdown;

/// <summary>Front-matter key names. Kept in one place so readers and writers agree.</summary>
public static class FrontMatterKeys
{
    // items
    public const string Id = "id";
    public const string Title = "title";
    public const string Status = "status";
    public const string Priority = "priority";
    public const string Labels = "labels";
    public const string Done = "done";
    public const string Due = "due";
    public const string Parent = "parent";
    public const string Milestone = "milestone";
    public const string Tags = "tags";
    public const string Order = "order";
    public const string Created = "created";
    public const string Updated = "updated";

    // _list.md
    public const string Type = "type";
    public const string NextId = "nextId";

    // _project.md
    public const string IsDefault = "isDefault";
}

/// <summary>
/// Converts between <see cref="MarkdownDocument"/> and the domain model. Tolerant on read
/// (missing/invalid values fall back to defaults and are logged), canonical on write
/// (fixed key order, unknown keys appended in their original order).
/// </summary>
public sealed class ItemMapper
{
    private static readonly HashSet<string> ItemKeys = new(StringComparer.Ordinal)
    {
        FrontMatterKeys.Id, FrontMatterKeys.Title, FrontMatterKeys.Status, FrontMatterKeys.Priority,
        FrontMatterKeys.Labels, FrontMatterKeys.Done, FrontMatterKeys.Due, FrontMatterKeys.Parent,
        FrontMatterKeys.Milestone, FrontMatterKeys.Tags, FrontMatterKeys.Order,
        FrontMatterKeys.Created, FrontMatterKeys.Updated,
    };

    private static readonly HashSet<string> ListKeys = new(StringComparer.Ordinal)
    {
        FrontMatterKeys.Type, FrontMatterKeys.NextId, FrontMatterKeys.Order, FrontMatterKeys.Created,
    };

    private static readonly HashSet<string> ProjectKeys = new(StringComparer.Ordinal)
    {
        FrontMatterKeys.IsDefault, FrontMatterKeys.Created,
    };

    private static readonly HashSet<string> FolderKeys = new(StringComparer.Ordinal)
    {
        FrontMatterKeys.Created,
    };

    private readonly ILogger _logger;

    public ItemMapper(ILogger<ItemMapper>? logger = null)
    {
        _logger = logger ?? NullLogger<ItemMapper>.Instance;
    }

    /// <summary>A shared instance that does not log.</summary>
    public static ItemMapper Default { get; } = new();

    // ---------------------------------------------------------------- items

    /// <summary>
    /// Builds an item from a parsed document. <paramref name="fileName"/> (or full path) is used
    /// to infer id/title when the front matter lacks them and to warn about id mismatches.
    /// </summary>
    public Item ToItem(MarkdownDocument doc, ListType type, string? fileName = null)
    {
        ArgumentNullException.ThrowIfNull(doc);

        var item = Item.CreateFor(type);
        item.Body = doc.Body;
        item.LineEnding = doc.LineEnding;
        item.FilePath = fileName is not null && Path.IsPathRooted(fileName) ? fileName : "";

        int fileId = 0;
        string fileSlug = "";
        bool fileHasId = fileName is not null && SlugHelper.TryParseItemFileName(fileName, out fileId, out fileSlug);

        string where = fileName ?? "<memory>";

        // id
        int? id = GetInt(doc, FrontMatterKeys.Id, where);
        if (id is null)
        {
            item.Id = fileId;
        }
        else
        {
            item.Id = id.Value;
            if (fileHasId && fileId != id.Value)
            {
                _logger.LogWarning(
                    "{File}: front matter id {Id} differs from file name id {FileId}; using front matter",
                    where, id.Value, fileId);
            }
        }

        // title
        string? title = doc.GetString(FrontMatterKeys.Title);
        if (string.IsNullOrWhiteSpace(title))
        {
            title = FrontMatterSerializer.FirstHeading(doc.Body)
                ?? SlugHelper.SlugToTitle(fileSlug.Length > 0 ? fileSlug : Path.GetFileNameWithoutExtension(fileName ?? ""));
        }

        item.Title = title ?? "";

        item.Order = GetInt(doc, FrontMatterKeys.Order, where) ?? 0;
        item.Tags = GetStringList(doc, FrontMatterKeys.Tags);
        item.Created = GetDateTime(doc, FrontMatterKeys.Created, where) ?? default;
        item.Updated = GetDateTime(doc, FrontMatterKeys.Updated, where) ?? item.Created;

        switch (item)
        {
            case Issue issue:
                issue.Status = GetEnum(doc, FrontMatterKeys.Status, IssueStatus.Open, where); // files from before "planned" existed
                issue.Priority = GetEnum(doc, FrontMatterKeys.Priority, Priority.Medium, where);
                issue.Labels = GetStringList(doc, FrontMatterKeys.Labels);
                break;

            case TaskItem task:
                task.Done = GetBool(doc, FrontMatterKeys.Done, where) ?? false;
                task.Due = GetDate(doc, FrontMatterKeys.Due, where);
                task.Priority = GetEnum(doc, FrontMatterKeys.Priority, Priority.Medium, where);
                task.ParentId = GetInt(doc, FrontMatterKeys.Parent, where);
                task.IsMilestone = GetBool(doc, FrontMatterKeys.Milestone, where) ?? false;
                break;
        }

        foreach (var kv in doc.FrontMatter)
        {
            if (!ItemKeys.Contains(kv.Key))
            {
                item.ExtraFields[kv.Key] = kv.Value;
            }
        }

        return item;
    }

    /// <summary>Builds the canonical document for an item. Type-specific keys are only written for that type.</summary>
    public MarkdownDocument ToDocument(Item item)
    {
        ArgumentNullException.ThrowIfNull(item);

        var doc = new MarkdownDocument
        {
            Body = item.Body,
            LineEnding = item.LineEnding,
            HasFrontMatter = true,
        };
        var fm = doc.FrontMatter;

        fm[FrontMatterKeys.Id] = item.Id;
        fm[FrontMatterKeys.Title] = item.Title;

        switch (item)
        {
            case Issue issue:
                fm[FrontMatterKeys.Status] = issue.Status;
                fm[FrontMatterKeys.Priority] = issue.Priority;
                fm[FrontMatterKeys.Labels] = issue.Labels.ToList();
                break;

            case TaskItem task:
                fm[FrontMatterKeys.Done] = task.Done;
                if (task.Due is { } due)
                {
                    fm[FrontMatterKeys.Due] = due;
                }

                fm[FrontMatterKeys.Priority] = task.Priority;
                if (task.ParentId is { } parent)
                {
                    fm[FrontMatterKeys.Parent] = parent;
                }

                if (task.IsMilestone)
                {
                    fm[FrontMatterKeys.Milestone] = true;
                }

                break;
        }

        fm[FrontMatterKeys.Tags] = item.Tags.ToList();
        fm[FrontMatterKeys.Order] = item.Order;
        fm[FrontMatterKeys.Created] = item.Created;
        fm[FrontMatterKeys.Updated] = item.Updated;

        foreach (var kv in item.ExtraFields)
        {
            if (!ItemKeys.Contains(kv.Key))
            {
                fm[kv.Key] = kv.Value;
            }
        }

        return doc;
    }

    // ---------------------------------------------------------------- _list.md

    /// <summary>
    /// Reads list metadata. When <c>type</c> is missing, <paramref name="folderName"/> is matched
    /// against the list type names (<c>Issues</c>, <c>Tasks</c>, <c>Notes</c>); otherwise Notes.
    /// </summary>
    public ListMetadata ToListMetadata(MarkdownDocument doc, string? folderName = null)
    {
        ArgumentNullException.ThrowIfNull(doc);

        var meta = new ListMetadata { Description = doc.Body };
        string where = folderName ?? "<memory>";

        string? typeText = doc.GetString(FrontMatterKeys.Type);
        if (EnumNames.TryParse(typeText, out ListType type))
        {
            meta.Type = type;
        }
        else
        {
            if (typeText is not null)
            {
                _logger.LogWarning("{Where}: unknown list type '{Type}'", where, typeText);
            }

            meta.Type = InferListType(folderName);
        }

        meta.NextId = GetInt(doc, FrontMatterKeys.NextId, where) ?? 1;
        meta.Order = GetInt(doc, FrontMatterKeys.Order, where) ?? 0;
        meta.Created = GetDateTime(doc, FrontMatterKeys.Created, where) ?? default;

        foreach (var kv in doc.FrontMatter)
        {
            if (!ListKeys.Contains(kv.Key))
            {
                meta.ExtraFields[kv.Key] = kv.Value;
            }
        }

        return meta;
    }

    public MarkdownDocument ToDocument(ListMetadata meta)
    {
        ArgumentNullException.ThrowIfNull(meta);

        var doc = new MarkdownDocument { Body = meta.Description, HasFrontMatter = true };
        doc.FrontMatter[FrontMatterKeys.Type] = meta.Type;
        doc.FrontMatter[FrontMatterKeys.NextId] = meta.NextId;
        doc.FrontMatter[FrontMatterKeys.Order] = meta.Order;
        doc.FrontMatter[FrontMatterKeys.Created] = meta.Created;
        foreach (var kv in meta.ExtraFields)
        {
            if (!ListKeys.Contains(kv.Key))
            {
                doc.FrontMatter[kv.Key] = kv.Value;
            }
        }

        return doc;
    }

    /// <summary>Guesses a list type from its folder name (<c>Bugs</c> → Issues, <c>Todo</c> → Tasks, else Notes).</summary>
    public static ListType InferListType(string? folderName)
    {
        if (string.IsNullOrWhiteSpace(folderName))
        {
            return ListType.Notes;
        }

        string n = Path.GetFileName(folderName.TrimEnd('\\', '/')).ToLowerInvariant();
        if (n.Contains("issue") || n.Contains("bug"))
        {
            return ListType.Issues;
        }

        if (n.Contains("task") || n.Contains("milestone") || n.Contains("todo"))
        {
            return ListType.Tasks;
        }

        return ListType.Notes;
    }

    // ---------------------------------------------------------------- _folder.md

    public FolderMetadata ToFolderMetadata(MarkdownDocument doc, string? folderName = null)
    {
        ArgumentNullException.ThrowIfNull(doc);

        string where = folderName ?? "<memory>";
        var meta = new FolderMetadata
        {
            Description = doc.Body,
            Created = GetDateTime(doc, FrontMatterKeys.Created, where) ?? default,
        };

        foreach (var kv in doc.FrontMatter)
        {
            if (!FolderKeys.Contains(kv.Key))
            {
                meta.ExtraFields[kv.Key] = kv.Value;
            }
        }

        return meta;
    }

    public MarkdownDocument ToDocument(FolderMetadata meta)
    {
        ArgumentNullException.ThrowIfNull(meta);

        var doc = new MarkdownDocument { Body = meta.Description, HasFrontMatter = true };
        doc.FrontMatter[FrontMatterKeys.Created] = meta.Created;
        foreach (var kv in meta.ExtraFields)
        {
            if (!FolderKeys.Contains(kv.Key))
            {
                doc.FrontMatter[kv.Key] = kv.Value;
            }
        }

        return doc;
    }

    // ---------------------------------------------------------------- _project.md

    public ProjectMetadata ToProjectMetadata(MarkdownDocument doc, string? folderName = null)
    {
        ArgumentNullException.ThrowIfNull(doc);

        string where = folderName ?? "<memory>";
        var meta = new ProjectMetadata
        {
            Description = doc.Body,
            IsDefault = GetBool(doc, FrontMatterKeys.IsDefault, where) ?? false,
            Created = GetDateTime(doc, FrontMatterKeys.Created, where) ?? default,
        };

        foreach (var kv in doc.FrontMatter)
        {
            if (!ProjectKeys.Contains(kv.Key))
            {
                meta.ExtraFields[kv.Key] = kv.Value;
            }
        }

        return meta;
    }

    public MarkdownDocument ToDocument(ProjectMetadata meta)
    {
        ArgumentNullException.ThrowIfNull(meta);

        var doc = new MarkdownDocument { Body = meta.Description, HasFrontMatter = true };
        if (meta.IsDefault)
        {
            doc.FrontMatter[FrontMatterKeys.IsDefault] = true;
        }

        doc.FrontMatter[FrontMatterKeys.Created] = meta.Created;
        foreach (var kv in meta.ExtraFields)
        {
            if (!ProjectKeys.Contains(kv.Key))
            {
                doc.FrontMatter[kv.Key] = kv.Value;
            }
        }

        return doc;
    }

    // ---------------------------------------------------------------- value readers

    private int? GetInt(MarkdownDocument doc, string key, string where)
    {
        if (!doc.FrontMatter.TryGetValue(key, out object? raw) || raw is null)
        {
            return null;
        }

        switch (raw)
        {
            case int i:
                return i;
            case long l when l is >= int.MinValue and <= int.MaxValue:
                return (int)l;
        }

        string s = raw.ToString()?.Trim() ?? "";
        if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
        {
            return value;
        }

        Warn(where, key, s, "integer");
        return null;
    }

    private bool? GetBool(MarkdownDocument doc, string key, string where)
    {
        if (!doc.FrontMatter.TryGetValue(key, out object? raw) || raw is null)
        {
            return null;
        }

        if (raw is bool b)
        {
            return b;
        }

        switch (raw.ToString()?.Trim().ToLowerInvariant())
        {
            case "true" or "yes" or "on" or "y" or "1":
                return true;
            case "false" or "no" or "off" or "n" or "0":
                return false;
            default:
                Warn(where, key, raw.ToString(), "boolean");
                return null;
        }
    }

    private DateOnly? GetDate(MarkdownDocument doc, string key, string where)
    {
        if (!doc.FrontMatter.TryGetValue(key, out object? raw) || raw is null)
        {
            return null;
        }

        switch (raw)
        {
            case DateOnly d:
                return d;
            case DateTimeOffset dto:
                return DateOnly.FromDateTime(dto.Date);
            case DateTime dt:
                return DateOnly.FromDateTime(dt);
        }

        string s = raw.ToString()?.Trim() ?? "";
        if (DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly date))
        {
            return date;
        }

        if (DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset full))
        {
            return DateOnly.FromDateTime(full.Date);
        }

        Warn(where, key, s, "date (yyyy-MM-dd)");
        return null;
    }

    private DateTimeOffset? GetDateTime(MarkdownDocument doc, string key, string where)
    {
        if (!doc.FrontMatter.TryGetValue(key, out object? raw) || raw is null)
        {
            return null;
        }

        switch (raw)
        {
            case DateTimeOffset dto:
                return dto;
            case DateTime dt:
                return new DateTimeOffset(dt);
            case DateOnly d:
                return new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        }

        string s = raw.ToString()?.Trim() ?? "";
        if (DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset value))
        {
            return value;
        }

        Warn(where, key, s, "date/time");
        return null;
    }

    private TEnum GetEnum<TEnum>(MarkdownDocument doc, string key, TEnum fallback, string where)
        where TEnum : struct, Enum
    {
        if (!doc.FrontMatter.TryGetValue(key, out object? raw) || raw is null)
        {
            return fallback;
        }

        if (raw is TEnum typed)
        {
            return typed;
        }

        if (EnumNames.TryParse(raw.ToString(), out TEnum value))
        {
            return value;
        }

        Warn(where, key, raw.ToString(), typeof(TEnum).Name);
        return fallback;
    }

    private static List<string> GetStringList(MarkdownDocument doc, string key)
    {
        if (!doc.FrontMatter.TryGetValue(key, out object? raw) || raw is null)
        {
            return [];
        }

        return raw switch
        {
            string s => s.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
            System.Collections.IEnumerable seq => seq.Cast<object?>()
                .Select(o => o?.ToString() ?? "")
                .Where(s => s.Length > 0)
                .ToList(),
            _ => [raw.ToString() ?? ""],
        };
    }

    private void Warn(string where, string key, string? value, string expected) =>
        _logger.LogWarning("{File}: '{Key}: {Value}' is not a valid {Expected}; using default", where, key, value, expected);
}

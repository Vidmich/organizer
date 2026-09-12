namespace Organizer.Core.Model;

/// <summary>Contents of a list's <c>_list.md</c>.</summary>
public sealed class ListMetadata
{
    public ListType Type { get; set; } = ListType.Notes;

    public int NextId { get; set; } = 1;

    public int Order { get; set; }

    public DateTimeOffset Created { get; set; }

    /// <summary>Optional description (the Markdown body of <c>_list.md</c>).</summary>
    public string Description { get; set; } = "";

    public IDictionary<string, object?> ExtraFields { get; } = new OrderedDictionary<string, object?>(StringComparer.Ordinal);
}

/// <summary>Contents of a note folder's <c>_folder.md</c>.</summary>
public sealed class FolderMetadata
{
    public DateTimeOffset Created { get; set; }

    /// <summary>Optional description (the Markdown body of <c>_folder.md</c>).</summary>
    public string Description { get; set; } = "";

    public IDictionary<string, object?> ExtraFields { get; } = new OrderedDictionary<string, object?>(StringComparer.Ordinal);
}

/// <summary>Contents of a project's <c>_project.md</c>.</summary>
public sealed class ProjectMetadata
{
    public bool IsDefault { get; set; }

    public DateTimeOffset Created { get; set; }

    /// <summary>Optional description (the Markdown body of <c>_project.md</c>).</summary>
    public string Description { get; set; } = "";

    public IDictionary<string, object?> ExtraFields { get; } = new OrderedDictionary<string, object?>(StringComparer.Ordinal);
}

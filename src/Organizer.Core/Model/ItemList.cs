namespace Organizer.Core.Model;

/// <summary>A typed list of items inside a project. Maps to a sub-folder of the project folder.</summary>
public sealed class ItemList
{
    /// <summary>File name of the per-list metadata file (type, nextId, order).</summary>
    public const string MetadataFileName = "_list.md";

    public ItemList(Project project, string name, ListType type, string path)
    {
        Project = project;
        Name = name;
        Type = type;
        Path = path;
    }

    /// <summary>Owning project; re-pointed by the store when the list is moved to another project.</summary>
    public Project Project { get; set; }

    /// <summary>Display name; equals the folder name.</summary>
    public string Name { get; set; }

    public ListType Type { get; }

    /// <summary>Absolute path of the list folder.</summary>
    public string Path { get; set; }

    /// <summary>Next id to assign when creating an item. Persisted in <c>_list.md</c>.</summary>
    public int NextId { get; set; } = 1;

    /// <summary>Position of the list inside its project.</summary>
    public int Order { get; set; }

    public DateTimeOffset Created { get; set; }

    public IList<Item> Items { get; } = new List<Item>();

    public override string ToString() => $"{Project.Name}/{Name}";
}

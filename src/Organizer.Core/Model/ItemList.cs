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

    /// <summary>Every item of the list, at the top level or inside a folder (see <see cref="Item.Folder"/>).</summary>
    public IList<Item> Items { get; } = new SnapshotList<Item>();

    /// <summary>The folders at the top level of the list, by name (notes lists only; see <see cref="NoteFolder"/>).</summary>
    public IList<NoteFolder> Folders { get; } = new SnapshotList<NoteFolder>();

    /// <summary>Every folder of the list, depth first.</summary>
    public IEnumerable<NoteFolder> AllFolders()
    {
        foreach (NoteFolder folder in Folders)
        {
            yield return folder;
            foreach (NoteFolder child in folder.Descendants())
            {
                yield return child;
            }
        }
    }

    /// <summary>The folder at a path inside the list (<c>Recipes/Sweet</c>, case-insensitive), or null.</summary>
    public NoteFolder? FindFolder(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return null;
        }

        NoteFolder? current = null;
        foreach (string segment in relativePath.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries))
        {
            IList<NoteFolder> level = current?.Folders ?? Folders;
            current = level.FirstOrDefault(f => f.Name.Equals(segment.Trim(), StringComparison.OrdinalIgnoreCase));
            if (current is null)
            {
                return null;
            }
        }

        return current;
    }

    /// <summary>The folder whose directory is <paramref name="directoryPath"/>, or null (the list folder itself or unknown).</summary>
    public NoteFolder? FolderAt(string directoryPath) =>
        AllFolders().FirstOrDefault(f => f.Path.Equals(directoryPath, StringComparison.OrdinalIgnoreCase));

    public override string ToString() => $"{Project.Name}/{Name}";
}

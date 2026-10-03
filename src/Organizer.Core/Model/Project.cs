namespace Organizer.Core.Model;

/// <summary>Top-level container. Maps to a folder directly under the data root.</summary>
public sealed class Project
{
    /// <summary>Name of the default project that always exists and cannot be renamed or deleted.</summary>
    public const string DefaultName = "No project";

    /// <summary>File name of the optional per-project metadata file.</summary>
    public const string MetadataFileName = "_project.md";

    public Project(string name, string path)
    {
        Name = name;
        Path = path;
    }

    /// <summary>Display name; equals the folder name.</summary>
    public string Name { get; set; }

    /// <summary>Absolute path of the project folder.</summary>
    public string Path { get; set; }

    /// <summary>True for the built-in <see cref="DefaultName"/> project.</summary>
    public bool IsDefault { get; set; }

    /// <summary>Optional free-text description from <c>_project.md</c>.</summary>
    public string Description { get; set; } = "";

    public DateTimeOffset Created { get; set; }

    public IList<ItemList> Lists { get; } = new SnapshotList<ItemList>();

    public override string ToString() => Name;
}

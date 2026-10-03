namespace Organizer.Core.Model;

/// <summary>
/// A sub-folder of a notes list: a directory inside the list folder (nested to any depth) that holds
/// note files and other folders, like a file-system folder holds files. Its optional
/// <c>_folder.md</c> carries a description and the creation time. Only notes lists have folders;
/// note ids stay unique per list whatever folder the file sits in.
/// </summary>
public sealed class NoteFolder
{
    /// <summary>File name of the per-folder metadata file (created, description).</summary>
    public const string MetadataFileName = "_folder.md";

    public NoteFolder(ItemList list, NoteFolder? parent, string name, string path)
    {
        List = list ?? throw new ArgumentNullException(nameof(list));
        Parent = parent;
        Name = name;
        Path = path;
    }

    /// <summary>The list the folder belongs to (folders never leave their list).</summary>
    public ItemList List { get; }

    /// <summary>The folder this one sits in; null at the top level of the list.</summary>
    public NoteFolder? Parent { get; set; }

    /// <summary>Display name; equals the directory name.</summary>
    public string Name { get; set; }

    /// <summary>Absolute path of the directory.</summary>
    public string Path { get; set; }

    /// <summary>Optional description (the Markdown body of <c>_folder.md</c>).</summary>
    public string Description { get; set; } = "";

    public DateTimeOffset Created { get; set; }

    /// <summary>Front-matter keys of <c>_folder.md</c> this app doesn't understand. Preserved on save.</summary>
    public IDictionary<string, object?> ExtraFields { get; } = new OrderedDictionary<string, object?>(StringComparer.Ordinal);

    /// <summary>The folders directly inside this one, by name.</summary>
    public IList<NoteFolder> Folders { get; } = new SnapshotList<NoteFolder>();

    /// <summary>The items directly inside this folder, in list order.</summary>
    public IEnumerable<Item> Items => List.Items.Where(i => ReferenceEquals(i.Folder, this));

    /// <summary>Path inside the list, <c>Recipes/Sweet</c>; the folder's identity for links and settings.</summary>
    public string RelativePath => Parent is null ? Name : $"{Parent.RelativePath}/{Name}";

    /// <summary>0 for a folder at the top level of the list.</summary>
    public int Depth => Parent is null ? 0 : Parent.Depth + 1;

    /// <summary>The parent, grandparent, ... nearest first.</summary>
    public IEnumerable<NoteFolder> Ancestors()
    {
        for (NoteFolder? f = Parent; f is not null; f = f.Parent)
        {
            yield return f;
        }
    }

    /// <summary>Every folder below this one, depth first.</summary>
    public IEnumerable<NoteFolder> Descendants()
    {
        foreach (NoteFolder child in Folders)
        {
            yield return child;
            foreach (NoteFolder grandChild in child.Descendants())
            {
                yield return grandChild;
            }
        }
    }

    /// <summary>Every item in this folder or in a folder below it.</summary>
    public IEnumerable<Item> AllItems() => List.Items.Where(i => i.Folder is { } f && f.IsOrIsUnder(this));

    /// <summary>True when this folder is <paramref name="ancestor"/> or sits somewhere below it.</summary>
    public bool IsOrIsUnder(NoteFolder ancestor) => ReferenceEquals(this, ancestor) || Ancestors().Contains(ancestor);

    public override string ToString() => $"{List}/{RelativePath}";
}

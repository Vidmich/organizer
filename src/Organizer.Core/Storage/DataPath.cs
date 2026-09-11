using Organizer.Core.Model;

namespace Organizer.Core.Storage;

/// <summary>What a path inside the data folder refers to.</summary>
public enum DataPathKind
{
    /// <summary>Not part of the model: temp files, dot-folders, stray files, anything nested too deep.</summary>
    Ignored,
    ProjectFolder,
    /// <summary><c>&lt;project&gt;/_project.md</c></summary>
    ProjectMetadata,
    ListFolder,
    /// <summary><c>&lt;project&gt;/&lt;list&gt;/_list.md</c></summary>
    ListMetadata,
    /// <summary><c>&lt;project&gt;/&lt;list&gt;/NNNN-slug.md</c></summary>
    ItemFile,
}

/// <summary>
/// A classified path: <see cref="ProjectPath"/> and <see cref="ListPath"/> are the enclosing
/// folders (the folder itself for folder kinds); null when not applicable.
/// </summary>
public readonly record struct DataPathInfo(DataPathKind Kind, string Path, string? ProjectPath, string? ListPath)
{
    public static DataPathInfo Ignored(string path) => new(DataPathKind.Ignored, path, null, null);
}

/// <summary>Maps file system paths onto the <c>root/project/list/item.md</c> layout.</summary>
public static class DataPath
{
    /// <summary>
    /// Classifies <paramref name="path"/> relative to <paramref name="root"/>. Purely name-based
    /// except that an existing directory is never mistaken for a file, so it also works for paths
    /// that no longer exist (delete events).
    /// </summary>
    public static DataPathInfo Classify(string root, string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        root = PathGuard.Normalize(root);
        path = PathGuard.Normalize(path);
        if (!PathGuard.IsUnder(root, path) || path.Length <= root.Length)
        {
            return DataPathInfo.Ignored(path);
        }

        string[] segments = path[(root.Length + 1)..].Split(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar);
        if (segments.Length is 0 or > 3 || segments.Any(s => s.Length == 0 || s.StartsWith('.')))
        {
            return DataPathInfo.Ignored(path);
        }

        string name = segments[^1];
        if (name.EndsWith(AtomicFile.TempExtension, StringComparison.OrdinalIgnoreCase))
        {
            return DataPathInfo.Ignored(path);
        }

        bool isFolder = Directory.Exists(path) || !IsMarkdown(name);
        string projectPath = System.IO.Path.Combine(root, segments[0]);
        switch (segments.Length)
        {
            case 1:
                return isFolder ? new(DataPathKind.ProjectFolder, path, path, null) : DataPathInfo.Ignored(path);

            case 2:
                if (isFolder)
                {
                    return new(DataPathKind.ListFolder, path, projectPath, path);
                }

                return name.Equals(Project.MetadataFileName, StringComparison.OrdinalIgnoreCase)
                    ? new(DataPathKind.ProjectMetadata, path, projectPath, null)
                    : DataPathInfo.Ignored(path);

            default:
                if (isFolder)
                {
                    return DataPathInfo.Ignored(path);
                }

                string listPath = System.IO.Path.Combine(projectPath, segments[1]);
                if (name.Equals(ItemList.MetadataFileName, StringComparison.OrdinalIgnoreCase))
                {
                    return new(DataPathKind.ListMetadata, path, projectPath, listPath);
                }

                return SlugHelper.TryParseItemFileName(name, out _, out _)
                    ? new(DataPathKind.ItemFile, path, projectPath, listPath)
                    : DataPathInfo.Ignored(path);
        }
    }

    private static bool IsMarkdown(string name) => name.EndsWith(".md", StringComparison.OrdinalIgnoreCase);
}

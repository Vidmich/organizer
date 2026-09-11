namespace Organizer.Core.Storage;

/// <summary>
/// Validates user-supplied names before they become path segments and checks that resolved
/// paths stay inside the data root. Rejects rather than sanitizes: anything that could escape a
/// folder (<c>..</c>, separators, rooted paths) or that Windows cannot store is an error.
/// Cosmetic clean-up (trailing dots, reserved device names) is <see cref="SlugHelper.ToFolderName"/>'s job.
/// </summary>
public static class PathGuard
{
    /// <summary>Case-insensitive comparer for paths on Windows file systems.</summary>
    public static StringComparer PathComparer { get; } = StringComparer.OrdinalIgnoreCase;

    /// <summary>Case-insensitive comparison for paths on Windows file systems.</summary>
    public static StringComparison PathComparison => StringComparison.OrdinalIgnoreCase;

    private static readonly char[] InvalidChars = Path.GetInvalidFileNameChars();

    /// <summary>
    /// Ensures <paramref name="name"/> can be used as a single folder or file name segment.
    /// Returns the trimmed name.
    /// </summary>
    /// <exception cref="ArgumentException">The name is empty, <c>.</c>/<c>..</c>, rooted, contains a
    /// directory separator or a character that is invalid in a Windows file name.</exception>
    public static string ValidateName(string? name, string paramName = "name")
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Name must not be empty.", paramName);
        }

        string trimmed = name.Trim();
        if (trimmed is "." or "..")
        {
            throw new ArgumentException($"'{trimmed}' is not a valid name.", paramName);
        }

        if (Path.IsPathRooted(trimmed) || trimmed.Contains(Path.DirectorySeparatorChar) || trimmed.Contains(Path.AltDirectorySeparatorChar))
        {
            throw new ArgumentException($"'{trimmed}' must not contain path separators or be an absolute path.", paramName);
        }

        int bad = trimmed.IndexOfAny(InvalidChars);
        if (bad >= 0)
        {
            char c = trimmed[bad];
            string shown = char.IsControl(c) ? $"U+{(int)c:X4}" : c.ToString();
            throw new ArgumentException($"'{trimmed}' contains a character that is not allowed in a file name: {shown}", paramName);
        }

        return trimmed;
    }

    /// <summary>True when <paramref name="path"/> is <paramref name="root"/> itself or lies beneath it.</summary>
    public static bool IsUnder(string root, string path)
    {
        string r = Normalize(root);
        string p = Normalize(path);
        return p.Equals(r, PathComparison) || p.StartsWith(r + Path.DirectorySeparatorChar, PathComparison);
    }

    /// <summary>Throws if <paramref name="path"/> is not inside <paramref name="root"/>.</summary>
    public static string EnsureUnder(string root, string path)
    {
        if (!IsUnder(root, path))
        {
            throw new ArgumentException($"'{path}' is outside the data folder '{root}'.", nameof(path));
        }

        return path;
    }

    /// <summary>
    /// Joins validated segments onto <paramref name="root"/> and verifies the result is still under it.
    /// </summary>
    public static string Combine(string root, params string[] segments)
    {
        string path = root;
        foreach (string segment in segments)
        {
            path = Path.Combine(path, ValidateName(segment, nameof(segments)));
        }

        return EnsureUnder(root, Path.GetFullPath(path));
    }

    /// <summary>Full path without a trailing separator, for comparisons.</summary>
    public static string Normalize(string path) =>
        Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
}

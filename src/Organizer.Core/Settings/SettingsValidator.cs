using Organizer.Core.Storage;

namespace Organizer.Core.Settings;

/// <summary>A rejected setting: the <see cref="AppSettings"/> property name and a user-readable reason.</summary>
public sealed record SettingsError(string Property, string Message)
{
    public override string ToString() => $"{Property}: {Message}";
}

/// <summary>Thrown by <see cref="ISettingsService.SaveAsync"/> when the current settings are invalid; nothing was written.</summary>
public sealed class SettingsValidationException : Exception
{
    public SettingsValidationException(IReadOnlyList<SettingsError> errors)
        : base(errors.Count == 0 ? "Settings are invalid." : string.Join(" ", errors.Select(e => e.Message)))
    {
        Errors = errors;
    }

    public IReadOnlyList<SettingsError> Errors { get; }
}

/// <summary>
/// Validation rules shared by the service (strict on save, lenient fallback on load) and the
/// settings page (inline errors). Each rule returns a message or null when the value is valid.
/// </summary>
public static class SettingsValidator
{
    public const int MinPort = 1024;
    public const int MaxPort = 65535;

    private static readonly char[] InvalidPathChars = Path.GetInvalidPathChars();

    public static string? ValidatePort(int port) =>
        port is >= MinPort and <= MaxPort ? null : $"Port must be between {MinPort} and {MaxPort}.";

    public static string? ValidateTheme(AppTheme theme) =>
        Enum.IsDefined(theme) ? null : $"'{theme}' is not a known theme.";

    public static string? ValidateWindow(WindowPlacement? window) =>
        window is null || (window.Width > 0 && window.Height > 0) ? null : "Window size must be positive.";

    /// <summary>
    /// Checks that <paramref name="path"/> is an absolute path and returns its canonical form
    /// (environment variables expanded, <c>..</c> resolved, no trailing separator). Does not touch the disk.
    /// </summary>
    public static bool TryNormalizeDataPath(string? path, out string normalized, out string? error)
    {
        normalized = "";
        string text = (path ?? "").Trim();
        if (text.Length == 0)
        {
            error = "Data folder must not be empty.";
            return false;
        }

        text = Environment.ExpandEnvironmentVariables(text);
        if (text.IndexOfAny(InvalidPathChars) >= 0)
        {
            error = "Data folder contains characters that are not allowed in a path.";
            return false;
        }

        if (!Path.IsPathFullyQualified(text))
        {
            error = "Data folder must be an absolute path.";
            return false;
        }

        string full = Path.GetFullPath(text);
        normalized = Path.GetPathRoot(full) == full ? full : PathGuard.Normalize(full);
        error = null;
        return true;
    }

    /// <summary>Creates the data folder if missing. Returns an error when the path is a file or cannot be created.</summary>
    public static string? EnsureDataFolder(string normalizedPath)
    {
        if (File.Exists(normalizedPath))
        {
            return $"'{normalizedPath}' is a file, not a folder.";
        }

        try
        {
            Directory.CreateDirectory(normalizedPath);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return $"Cannot create data folder '{normalizedPath}': {ex.Message}";
        }
    }

    /// <summary>
    /// Validates every property. With <paramref name="ensureDataFolder"/> the data folder is also
    /// created when missing. Does not modify <paramref name="settings"/>.
    /// </summary>
    public static IReadOnlyList<SettingsError> Validate(AppSettings settings, bool ensureDataFolder)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var errors = new List<SettingsError>();
        Add(errors, nameof(AppSettings.Theme), ValidateTheme(settings.Theme));
        Add(errors, nameof(AppSettings.McpPort), ValidatePort(settings.McpPort));
        Add(errors, nameof(AppSettings.Window), ValidateWindow(settings.Window));

        if (!TryNormalizeDataPath(settings.DataPath, out string dataPath, out string? pathError))
        {
            Add(errors, nameof(AppSettings.DataPath), pathError);
        }
        else if (ensureDataFolder)
        {
            Add(errors, nameof(AppSettings.DataPath), EnsureDataFolder(dataPath));
        }

        return errors;
    }

    private static void Add(List<SettingsError> errors, string property, string? message)
    {
        if (message is not null)
        {
            errors.Add(new SettingsError(property, message));
        }
    }
}

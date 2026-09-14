using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Organizer.Core.Model;
using Organizer.Core.Storage;

namespace Organizer.Core.Settings;

/// <summary>
/// JSON-file backed <see cref="ISettingsService"/>. Default location
/// <c>%LOCALAPPDATA%\Organizer\settings.json</c>; writes are atomic. Loads and saves are
/// serialized; <see cref="Changed"/> is raised outside the lock.
/// </summary>
public sealed class SettingsService : ISettingsService, IDisposable
{
    public const string FileName = "settings.json";
    public const string BackupSuffix = ".bak";

    /// <summary><c>%LOCALAPPDATA%\Organizer\settings.json</c>.</summary>
    public static string DefaultFilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Organizer", FileName);

    private readonly ILogger _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>What was last read from or written to disk; the baseline for change detection on save.</summary>
    private AppSettings _persisted = new();

    public SettingsService(string? filePath = null, ILogger<SettingsService>? logger = null)
    {
        FilePath = Path.GetFullPath(string.IsNullOrWhiteSpace(filePath) ? DefaultFilePath : filePath);
        _logger = logger ?? NullLogger<SettingsService>.Instance;
    }

    public string FilePath { get; }

    /// <summary><see cref="FilePath"/> + <c>.bak</c>: where a corrupt file is moved.</summary>
    public string BackupFilePath => FilePath + BackupSuffix;

    public AppSettings Current { get; } = new();

    public event EventHandler<SettingsChangedEventArgs>? Changed;

    public async Task LoadAsync(CancellationToken ct = default)
    {
        SettingsChangedEventArgs? args;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            AppSettings loaded = await ReadAsync(ct).ConfigureAwait(false);
            AppSettings previous = Current.Clone();
            Current.CopyFrom(loaded);
            _persisted = loaded.Clone();
            args = MakeArgs(previous, loaded);
        }
        finally
        {
            _gate.Release();
        }

        Raise(args);
    }

    public Task SaveAsync(CancellationToken ct = default) => SaveCoreAsync(null, ct);

    public Task UpdateAsync(Action<AppSettings> apply, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(apply);
        return SaveCoreAsync(apply, ct);
    }

    public void Dispose() => _gate.Dispose();

    private async Task SaveCoreAsync(Action<AppSettings>? apply, CancellationToken ct)
    {
        SettingsChangedEventArgs? args;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            apply?.Invoke(Current);

            AppSettings snapshot = Current.Clone();
            if (SettingsValidator.TryNormalizeDataPath(snapshot.DataPath, out string dataPath, out _))
            {
                snapshot.DataPath = dataPath;
            }

            IReadOnlyList<SettingsError> errors = SettingsValidator.Validate(snapshot, ensureDataFolder: true);
            if (errors.Count > 0)
            {
                throw new SettingsValidationException(errors);
            }

            Current.DataPath = snapshot.DataPath;
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            string json = JsonSerializer.Serialize(snapshot, SettingsJsonContext.Default.AppSettings);
            await AtomicFile.WriteAllTextAsync(FilePath, json + Environment.NewLine, ct).ConfigureAwait(false);

            AppSettings previous = _persisted;
            _persisted = snapshot;
            args = MakeArgs(previous, snapshot);
        }
        finally
        {
            _gate.Release();
        }

        Raise(args);
    }

    private static SettingsChangedEventArgs? MakeArgs(AppSettings previous, AppSettings current)
    {
        IReadOnlyList<string> changed = current.ChangedPropertiesSince(previous);
        return changed.Count == 0 ? null : new SettingsChangedEventArgs(changed, previous.Clone(), current.Clone());
    }

    private void Raise(SettingsChangedEventArgs? args)
    {
        if (args is not null)
        {
            Changed?.Invoke(this, args);
        }
    }

    // ----- reading -----------------------------------------------------------------------------

    private async Task<AppSettings> ReadAsync(CancellationToken ct)
    {
        if (!File.Exists(FilePath))
        {
            _logger.LogDebug("No settings file at {File}; using defaults", FilePath);
            return new AppSettings();
        }

        SettingsDocument? doc;
        try
        {
            string json = await File.ReadAllTextAsync(FilePath, AtomicFile.Encoding, ct).ConfigureAwait(false);
            doc = JsonSerializer.Deserialize(json, SettingsJsonContext.Default.SettingsDocument);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Settings file {File} is corrupt; moving it to {Backup} and using defaults", FilePath, BackupFilePath);
            Backup();
            return new AppSettings();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Cannot read settings file {File}; using defaults", FilePath);
            return new AppSettings();
        }

        if (doc is null)
        {
            _logger.LogWarning("Settings file {File} is empty; moving it to {Backup} and using defaults", FilePath, BackupFilePath);
            Backup();
            return new AppSettings();
        }

        return FromDocument(doc);
    }

    /// <summary>Maps the lenient document onto settings, replacing each invalid value with its default.</summary>
    private AppSettings FromDocument(SettingsDocument doc)
    {
        var settings = new AppSettings();

        if (doc.Theme is not null)
        {
            if (EnumNames.TryParse(doc.Theme, out AppTheme theme))
            {
                settings.Theme = theme;
            }
            else
            {
                Fallback(nameof(AppSettings.Theme), doc.Theme, $"'{doc.Theme}' is not a known theme.");
            }
        }

        if (!string.IsNullOrWhiteSpace(doc.DataPath))
        {
            if (SettingsValidator.TryNormalizeDataPath(doc.DataPath, out string dataPath, out string? pathError))
            {
                settings.DataPath = dataPath;
            }
            else
            {
                Fallback(nameof(AppSettings.DataPath), doc.DataPath, pathError!);
            }
        }

        settings.McpEnabled = doc.McpEnabled ?? settings.McpEnabled;

        if (doc.McpPort is int port)
        {
            string? portError = SettingsValidator.ValidatePort(port);
            if (portError is null)
            {
                settings.McpPort = port;
            }
            else
            {
                Fallback(nameof(AppSettings.McpPort), port, portError);
            }
        }

        if (doc.McpDisabledTools is not null)
        {
            settings.McpDisabledTools = doc.McpDisabledTools
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .Select(t => t!.Trim())
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .ToArray();
        }

        settings.StartMinimized = doc.StartMinimized ?? settings.StartMinimized;
        settings.MinimizeToTray = doc.MinimizeToTray ?? settings.MinimizeToTray;
        settings.Autosave = doc.Autosave ?? settings.Autosave;
        settings.SpellCheck = doc.SpellCheck ?? settings.SpellCheck;

        if (doc.Window is not null)
        {
            string? windowError = SettingsValidator.ValidateWindow(doc.Window);
            if (windowError is null)
            {
                settings.Window = doc.Window;
            }
            else
            {
                Fallback(nameof(AppSettings.Window), doc.Window, windowError);
            }
        }

        settings.LastSelectedPath = string.IsNullOrWhiteSpace(doc.LastSelectedPath) ? null : doc.LastSelectedPath;
        if (doc.CollapsedPaths is not null)
        {
            settings.CollapsedPaths = Paths(doc.CollapsedPaths);
        }

        if (doc.ExpandedPaths is not null)
        {
            settings.ExpandedPaths = Paths(doc.ExpandedPaths);
        }

        static string[] Paths(IEnumerable<string?> paths) => paths
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p!)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        if (doc.IssueView is not null)
        {
            if (EnumNames.TryParse(doc.IssueView, out IssueView view))
            {
                settings.IssueView = view;
            }
            else
            {
                Fallback(nameof(AppSettings.IssueView), doc.IssueView, $"'{doc.IssueView}' is not a known issue view.");
            }
        }

        if (doc.KanbanHiddenColumns is not null)
        {
            var hidden = new List<IssueStatus>();
            foreach (string? name in doc.KanbanHiddenColumns)
            {
                if (EnumNames.TryParse(name, out IssueStatus status))
                {
                    if (!hidden.Contains(status))
                    {
                        hidden.Add(status);
                    }
                }
                else if (!string.IsNullOrWhiteSpace(name))
                {
                    Fallback(nameof(AppSettings.KanbanHiddenColumns), name, $"'{name}' is not an issue status.");
                }
            }

            settings.KanbanHiddenColumns = hidden.Order().ToArray();
        }

        return settings;
    }

    private void Fallback(string property, object value, string reason) =>
        _logger.LogWarning("Ignoring invalid setting {Property} = {Value} ({Reason}); using the default", property, value, reason);

    private void Backup()
    {
        try
        {
            File.Move(FilePath, BackupFilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Cannot move corrupt settings file {File} to {Backup}", FilePath, BackupFilePath);
        }
    }
}

namespace Organizer.Core.Settings;

/// <summary>Raised after settings were loaded or saved with different values than before.</summary>
public sealed class SettingsChangedEventArgs : EventArgs
{
    public SettingsChangedEventArgs(IReadOnlyList<string> properties, AppSettings previous, AppSettings current)
    {
        Properties = properties;
        Previous = previous;
        Current = current;
    }

    /// <summary><see cref="AppSettings"/> property names whose values changed, e.g. <c>nameof(AppSettings.Theme)</c>.</summary>
    public IReadOnlyList<string> Properties { get; }

    /// <summary>Snapshot of the values before the change.</summary>
    public AppSettings Previous { get; }

    /// <summary>Snapshot of the values after the change (a copy, not the live instance).</summary>
    public AppSettings Current { get; }

    public bool Contains(string propertyName) => Properties.Contains(propertyName, StringComparer.Ordinal);

    public override string ToString() => string.Join(", ", Properties);
}

/// <summary>
/// Owns the live <see cref="AppSettings"/> instance and persists it as JSON. Consumers edit
/// <see cref="Current"/> (or call <see cref="UpdateAsync"/>) and then <see cref="SaveAsync"/>;
/// <see cref="Changed"/> tells subscribers which properties took effect.
/// </summary>
public interface ISettingsService
{
    /// <summary>Location of <c>settings.json</c>.</summary>
    string FilePath { get; }

    /// <summary>The live settings. The instance never changes; <see cref="LoadAsync"/> updates it in place.</summary>
    AppSettings Current { get; }

    /// <summary>
    /// Reads the file into <see cref="Current"/>. A missing file yields defaults; a corrupt file is
    /// renamed to <c>settings.json.bak</c> and yields defaults; individual invalid values fall back
    /// to their defaults. Raises <see cref="Changed"/> for properties that differ from the values
    /// <see cref="Current"/> held before the call.
    /// </summary>
    Task LoadAsync(CancellationToken ct = default);

    /// <summary>
    /// Validates <see cref="Current"/> (creating the data folder when missing), normalizes
    /// <see cref="AppSettings.DataPath"/>, writes the file and raises <see cref="Changed"/> for
    /// properties that differ from the last loaded/saved state.
    /// </summary>
    /// <exception cref="SettingsValidationException">A value is invalid; the file is left untouched.</exception>
    Task SaveAsync(CancellationToken ct = default);

    /// <summary>Applies <paramref name="apply"/> to <see cref="Current"/> and saves, serialized with other saves.</summary>
    Task UpdateAsync(Action<AppSettings> apply, CancellationToken ct = default);

    /// <summary>Raised on the thread that completed the load/save, after the file was written.</summary>
    event EventHandler<SettingsChangedEventArgs>? Changed;
}

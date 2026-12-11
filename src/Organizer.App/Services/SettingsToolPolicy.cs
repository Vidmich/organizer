using Organizer.Core.Settings;
using Organizer.Mcp.Hosting;

namespace Organizer.App.Services;

/// <summary>
/// <see cref="IMcpToolPolicy"/> over the settings: a tool is exposed unless its name is in
/// <see cref="AppSettings.McpDisabledTools"/>. Reads the live settings on every call, so a change
/// on the settings page applies to the next request without restarting the server, and raises
/// <see cref="Changed"/> when the switched-off tools change so clients are told.
/// </summary>
public sealed class SettingsToolPolicy : IMcpToolPolicy
{
    private readonly ISettingsService _settings;

    public SettingsToolPolicy(ISettingsService settings)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _settings.Changed += OnSettingsChanged;
    }

    public event EventHandler? Changed;

    public bool IsEnabled(string toolName) => !_settings.Current.McpDisabledTools.Contains(toolName, StringComparer.Ordinal);

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (e.Properties.Contains(nameof(AppSettings.McpDisabledTools)))
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}

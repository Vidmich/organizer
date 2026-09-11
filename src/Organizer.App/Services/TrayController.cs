using Microsoft.Extensions.Logging;
using Organizer.Core.Settings;
using Organizer.Mcp.Hosting;

namespace Organizer.App.Services;

/// <summary>
/// The tray icon of the app: tooltip with the MCP status, menu with Open / New item / MCP toggle /
/// Settings / Exit. The window-related entries are raised as events for the <see cref="App"/>; the
/// MCP toggle flips the setting itself. Lives on the UI thread from <see cref="Start"/> to <see cref="Dispose"/>.
/// </summary>
public sealed class TrayController : IDisposable
{
    private readonly ISettingsService _settings;
    private readonly McpController _mcp;
    private readonly IUiDispatcher _dispatcher;
    private readonly ILogger<TrayController> _logger;
    private TrayIcon? _icon;

    public TrayController(ISettingsService settings, McpController mcp, IUiDispatcher dispatcher, ILogger<TrayController> logger)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _mcp = mcp ?? throw new ArgumentNullException(nameof(mcp));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Left click on the icon or the "Open" entry.</summary>
    public event EventHandler? OpenRequested;

    /// <summary>"New item…": show the window and create an item in the current list.</summary>
    public event EventHandler? NewItemRequested;

    public event EventHandler? SettingsRequested;

    public event EventHandler? ExitRequested;

    /// <summary>True while the icon is in the notification area (false when the shell refused it).</summary>
    public bool IsAvailable => _icon is not null;

    /// <summary>Adds the icon. Failures are logged; the app then runs without a tray icon.</summary>
    public void Start()
    {
        if (_icon is not null)
        {
            return;
        }

        try
        {
            _icon = new TrayIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Organizer.ico"), Tooltip());
            _icon.Selected += (_, _) => OpenRequested?.Invoke(this, EventArgs.Empty);
            _icon.ContextMenuRequested += (_, _) => ShowMenu();
            _mcp.StatusChanged += OnMcpStatusChanged;
            _settings.Changed += OnSettingsChanged;
            _logger.LogInformation("Tray icon added");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "The tray icon could not be created");
            _icon = null;
        }
    }

    private string Tooltip() => $"{ViewModels.MainViewModel.AppTitle} — {_mcp.StatusText}";

    private void ShowMenu()
    {
        if (_icon is null)
        {
            return;
        }

        bool mcpOn = _settings.Current.McpEnabled;
        TrayMenuItem[] items =
        [
            new("Open", () => OpenRequested?.Invoke(this, EventArgs.Empty), IsDefault: true),
            new("New item…", () => NewItemRequested?.Invoke(this, EventArgs.Empty)),
            TrayMenuItem.Separator,
            new($"MCP server: {(mcpOn ? "On" : "Off")}", () => _ = ToggleMcpAsync(!mcpOn), IsChecked: mcpOn),
            new("Settings", () => SettingsRequested?.Invoke(this, EventArgs.Empty)),
            TrayMenuItem.Separator,
            new("Exit", () => ExitRequested?.Invoke(this, EventArgs.Empty)),
        ];
        _icon.ShowMenu(items);
    }

    private async Task ToggleMcpAsync(bool enabled)
    {
        try
        {
            await _settings.UpdateAsync(s => s.McpEnabled = enabled);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Toggling the MCP server from the tray failed");
        }
    }

    private void OnMcpStatusChanged(object? sender, McpServerStatus status) => RefreshTooltip();

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (e.Contains(nameof(AppSettings.McpEnabled)) || e.Contains(nameof(AppSettings.McpPort)))
        {
            RefreshTooltip();
        }
    }

    private void RefreshTooltip() => _dispatcher.Post(() =>
    {
        if (_icon is not null)
        {
            _icon.Tooltip = Tooltip();
        }
    });

    /// <summary>Removes the icon.</summary>
    public void Dispose()
    {
        if (_icon is null)
        {
            return;
        }

        _mcp.StatusChanged -= OnMcpStatusChanged;
        _settings.Changed -= OnSettingsChanged;
        _icon.Dispose();
        _icon = null;
    }
}

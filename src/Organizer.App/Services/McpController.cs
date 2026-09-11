using Microsoft.Extensions.Logging;
using Organizer.Core.Settings;
using Organizer.Mcp.Hosting;

namespace Organizer.App.Services;

/// <summary>
/// Keeps the MCP server in line with <see cref="AppSettings.McpEnabled"/> and
/// <see cref="AppSettings.McpPort"/>: starts it on launch and when enabled, stops it when
/// disabled, restarts it when the port changes while running. Consumers show <see cref="Status"/>.
/// </summary>
public sealed class McpController : IDisposable
{
    private readonly IMcpServerHost _host;
    private readonly ISettingsService _settings;
    private readonly ILogger<McpController> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _appliedPort;
    private bool _started;

    public McpController(IMcpServerHost host, ISettingsService settings, ILogger<McpController> logger)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _host.StatusChanged += OnHostStatusChanged;
    }

    public McpServerStatus Status => _host.Status;

    /// <summary>"MCP: listening on :8765", "MCP: off", … for the status bar and the tray tooltip.</summary>
    public string StatusText => Describe(_host.Status, _settings.Current.McpEnabled);

    public static string Describe(McpServerStatus status, bool enabled) => status.State switch
    {
        McpServerState.Running => $"MCP: listening on :{status.Port}",
        McpServerState.Starting => $"MCP: starting on :{status.Port}",
        McpServerState.Error => "MCP: error",
        _ => enabled ? "MCP: stopped" : "MCP: off",
    };

    /// <summary>Raised on an arbitrary thread whenever the server status changes.</summary>
    public event EventHandler<McpServerStatus>? StatusChanged;

    /// <summary>Applies the current settings and follows every later change. Called once at startup.</summary>
    public Task StartAsync(CancellationToken ct = default)
    {
        if (!_started)
        {
            _started = true;
            _settings.Changed += OnSettingsChanged;
        }

        return ApplyAsync(ct);
    }

    /// <summary>Stops the server (app exit).</summary>
    public async Task ShutdownAsync(CancellationToken ct = default)
    {
        _settings.Changed -= OnSettingsChanged;
        _started = false;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _host.StopAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Starts, stops or restarts the server so that it matches the settings.</summary>
    public async Task ApplyAsync(CancellationToken ct = default)
    {
        AppSettings s = _settings.Current;
        bool enabled = s.McpEnabled;
        int port = s.McpPort;

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            bool running = _host.Status.State is McpServerState.Running or McpServerState.Starting;
            if (!enabled)
            {
                if (running || _host.Status.State == McpServerState.Error)
                {
                    await _host.StopAsync(ct).ConfigureAwait(false);
                }

                return;
            }

            if (running && port == _appliedPort)
            {
                return;
            }

            if (running)
            {
                _logger.LogInformation("Restarting the MCP server on port {Port} (was {Old})", port, _appliedPort);
                await _host.StopAsync(ct).ConfigureAwait(false);
            }

            _appliedPort = port;
            await _host.StartAsync(port, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Applying the MCP settings failed");
        }
        finally
        {
            _gate.Release();
        }
    }

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (e.Contains(nameof(AppSettings.McpEnabled)) || e.Contains(nameof(AppSettings.McpPort)))
        {
            _ = ApplyAsync();
        }
    }

    private void OnHostStatusChanged(object? sender, McpServerStatus status)
    {
        _logger.LogInformation("MCP server: {State} on port {Port}{Error}", status.State, status.Port, status.Error is null ? "" : " - " + status.Error);
        StatusChanged?.Invoke(this, status);
    }

    public void Dispose()
    {
        _settings.Changed -= OnSettingsChanged;
        _host.StatusChanged -= OnHostStatusChanged;
        _gate.Dispose();
    }
}

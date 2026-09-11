using Organizer.Mcp.Hosting;

namespace Organizer.App.Services;

/// <summary>
/// Stand-in until task 10 provides the real host: reports an error instead of listening, so the
/// settings page and status bar already show the wiring. Task 10 replaces the DI registration.
/// </summary>
public sealed class PlaceholderMcpServerHost : IMcpServerHost
{
    private McpServerStatus _status = McpServerStatus.Stopped(Organizer.Core.Settings.AppSettings.DefaultMcpPort);

    public McpServerStatus Status => _status;

    public event EventHandler<McpServerStatus>? StatusChanged;

    public Task StartAsync(int port, CancellationToken ct = default)
    {
        Set(new McpServerStatus(McpServerState.Error, port, "The MCP server is not built yet (task 10)."));
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct = default)
    {
        Set(McpServerStatus.Stopped(_status.Port));
        return Task.CompletedTask;
    }

    private void Set(McpServerStatus status)
    {
        if (status != _status)
        {
            _status = status;
            StatusChanged?.Invoke(this, status);
        }
    }
}

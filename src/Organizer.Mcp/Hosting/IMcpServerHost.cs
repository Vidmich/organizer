namespace Organizer.Mcp.Hosting;

/// <summary>Lifecycle state of the in-process MCP server.</summary>
public enum McpServerState
{
    Stopped,
    Starting,
    Running,

    /// <summary>The last start failed (typically: port in use); see <see cref="McpServerStatus.Error"/>.</summary>
    Error,
}

/// <summary>Snapshot of the server state. <see cref="Port"/> is the configured port also while stopped or failed.</summary>
public sealed record McpServerStatus(McpServerState State, int Port, string? Error = null)
{
    public static McpServerStatus Stopped(int port) => new(McpServerState.Stopped, port);

    /// <summary>The Streamable HTTP endpoint clients connect to.</summary>
    public string Url => McpEndpoint.UrlFor(Port);

    public bool IsRunning => State == McpServerState.Running;
}

/// <summary>
/// Runs the MCP server on a loopback port from inside the app. The concrete host (task 10) is
/// built on ASP.NET Core; the app only drives it from settings and shows <see cref="Status"/>.
/// </summary>
public interface IMcpServerHost
{
    McpServerStatus Status { get; }

    /// <summary>Raised on an arbitrary thread whenever <see cref="Status"/> changes.</summary>
    event EventHandler<McpServerStatus>? StatusChanged;

    /// <summary>Starts listening on <paramref name="port"/>. A failure ends in <see cref="McpServerState.Error"/> instead of throwing.</summary>
    Task StartAsync(int port, CancellationToken ct = default);

    /// <summary>Stops the listener; a no-op when not running.</summary>
    Task StopAsync(CancellationToken ct = default);
}

/// <summary>Where the server listens and how clients are told about it.</summary>
public static class McpEndpoint
{
    public const string Path = "/mcp";

    public static string UrlFor(int port) => $"http://localhost:{port}{Path}";

    /// <summary>Snippet for the <c>mcpServers</c> section of Claude Desktop / Claude Code style client configurations.</summary>
    public static string ClientConfigJson(int port) =>
        "{\n" +
        "  \"mcpServers\": {\n" +
        $"    \"{McpAssembly.ServerName}\": {{\n" +
        "      \"type\": \"http\",\n" +
        $"      \"url\": \"{UrlFor(port)}\"\n" +
        "    }\n" +
        "  }\n" +
        "}\n";
}

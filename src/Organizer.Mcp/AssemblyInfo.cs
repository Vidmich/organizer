namespace Organizer.Mcp;

/// <summary>Marker type for the MCP assembly (used for DI registration and tool discovery).</summary>
public static class McpAssembly
{
    /// <summary>Server name reported to MCP clients.</summary>
    public const string ServerName = "organizer";

    /// <summary>Server version reported to MCP clients (major.minor.patch of this assembly).</summary>
    public static string Version =>
        typeof(McpAssembly).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
}

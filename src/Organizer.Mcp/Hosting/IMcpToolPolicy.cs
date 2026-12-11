namespace Organizer.Mcp.Hosting;

/// <summary>
/// Decides which tools the server exposes. Consulted on every <c>tools/list</c> and
/// <c>tools/call</c>, so a change (the settings page) takes effect without a restart; a disabled
/// tool is left out of the list and refused when called anyway.
/// </summary>
public interface IMcpToolPolicy
{
    bool IsEnabled(string toolName);

    /// <summary>
    /// Raised when tools were switched on or off, so the server can tell connected clients to
    /// fetch the tool list again (<c>notifications/tools/list_changed</c>). A fixed policy never raises it.
    /// </summary>
    event EventHandler? Changed
    {
        add { }
        remove { }
    }
}

/// <summary><see cref="IMcpToolPolicy"/> over a fixed set of disabled tool names (tests, command-line hosts); everything else is enabled.</summary>
public sealed class FixedToolPolicy : IMcpToolPolicy
{
    private readonly HashSet<string> _disabled;

    public FixedToolPolicy(IEnumerable<string>? disabled = null)
    {
        _disabled = new HashSet<string>(disabled ?? [], StringComparer.Ordinal);
    }

    /// <summary>Everything enabled.</summary>
    public static FixedToolPolicy All { get; } = new();

    public bool IsEnabled(string toolName) => !_disabled.Contains(toolName);
}

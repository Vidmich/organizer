namespace Organizer.Core;

/// <summary>Marker type for the Core assembly (used for DI registration and version lookup).</summary>
public static class CoreAssembly
{
    /// <summary>Informational version of the Core assembly.</summary>
    public static string Version =>
        typeof(CoreAssembly).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
}

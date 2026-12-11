using System.Text.Json;
using System.Text.Json.Serialization;
using ModelContextProtocol;
using Organizer.Mcp.Hosting;
using Organizer.Mcp.Tools;

namespace Organizer.Mcp;

/// <summary>
/// Source-generated JSON contracts for everything the tools take and return, so the server works
/// without reflection: the published app is trimmed and runs with
/// <see cref="JsonSerializer.IsReflectionEnabledByDefault"/> off, and the tests run the same way
/// so a type missing here fails a test instead of a trimmed build.
/// </summary>
[JsonSourceGenerationOptions(
    JsonSerializerDefaults.Web,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    NumberHandling = JsonNumberHandling.AllowReadingFromString)]
[JsonSerializable(typeof(ProjectInfo))]
[JsonSerializable(typeof(IReadOnlyList<ProjectInfo>))]
[JsonSerializable(typeof(ListInfo))]
[JsonSerializable(typeof(IReadOnlyList<ListInfo>))]
[JsonSerializable(typeof(ItemInfo))]
[JsonSerializable(typeof(ItemPage))]
[JsonSerializable(typeof(HistoryPage))]
[JsonSerializable(typeof(FolderInfo))]
[JsonSerializable(typeof(IReadOnlyList<FolderInfo>))]
[JsonSerializable(typeof(OkResult))]
[JsonSerializable(typeof(IReadOnlyList<SearchHitInfo>))]
[JsonSerializable(typeof(McpServerHost.HealthReport))]
// tool parameters
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(int?))]
[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(bool?))]
internal sealed partial class McpJsonContext : JsonSerializerContext
{
}

internal static class McpJson
{
    /// <summary>The MCP defaults (protocol types, web casing) plus <see cref="McpJsonContext"/> in front.</summary>
    public static JsonSerializerOptions Options { get; } = Create();

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions(McpJsonUtilities.DefaultOptions)
        {
            // The SDK's defaults write nulls since 2.4.1; the tools leave empty fields out (no "body": null in
            // a summary), which keeps replies small. The context's own setting does not apply in a chain.
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };
        options.TypeInfoResolverChain.Insert(0, McpJsonContext.Default);
        options.MakeReadOnly();
        return options;
    }
}

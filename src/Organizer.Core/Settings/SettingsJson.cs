using System.Text.Json;
using System.Text.Json.Serialization;

namespace Organizer.Core.Settings;

/// <summary>
/// Lenient on-disk shape of <c>settings.json</c>: every property optional, enums as free text, so a
/// hand-edited file with one bad value loses only that value. Type mismatches (a string where a
/// number is expected) still fail the whole read and count as a corrupt file.
/// </summary>
internal sealed class SettingsDocument
{
    public string? Theme { get; set; }

    public string? DataPath { get; set; }

    public bool? McpEnabled { get; set; }

    public int? McpPort { get; set; }

    public List<string?>? McpDisabledTools { get; set; }

    public bool? StartMinimized { get; set; }

    public bool? MinimizeToTray { get; set; }

    public bool? Autosave { get; set; }

    public bool? SpellCheck { get; set; }

    public WindowPlacement? Window { get; set; }

    public string? LastSelectedPath { get; set; }

    public List<string?>? CollapsedPaths { get; set; }

    public List<string?>? ExpandedPaths { get; set; }

    public string? IssueView { get; set; }

    public List<string?>? KanbanHiddenColumns { get; set; }
}

/// <summary>Source-generated serializer: indented, camelCase, enums as names, comments and trailing commas tolerated.</summary>
[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    UseStringEnumConverter = true,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true)]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(SettingsDocument))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext
{
}

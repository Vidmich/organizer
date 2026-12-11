using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Organizer.Mcp.Tools;

namespace Organizer.Mcp.Tests;

/// <summary>Every tool declares an output schema, and what it sends as structured content fits it, on both protocol generations.</summary>
public sealed class OutputSchemaTests
{
    /// <summary>One call of every tool, in an order that works on a fresh project (creates before reads, deletes last).</summary>
    private static readonly (string Tool, object Args)[] Calls =
    [
        ("list_projects", new { }),
        ("create_project", new { name = "S" }),
        ("get_project", new { project = "S" }),
        ("rename_project", new { project = "S", newName = "Schema" }),
        ("list_issue_lists", new { project = "Schema" }),
        ("create_issue_list", new { project = "Schema", name = "Bugs" }),
        ("rename_issue_list", new { project = "Schema", list = "Bugs", newName = "Bugs2" }),
        ("list_task_lists", new { project = "Schema" }),
        ("create_task_list", new { project = "Schema", name = "Todo" }),
        ("rename_task_list", new { project = "Schema", list = "Todo", newName = "Todo2" }),
        ("list_note_lists", new { project = "Schema" }),
        ("create_note_list", new { project = "Schema", name = "Ideas" }),
        ("rename_note_list", new { project = "Schema", list = "Ideas", newName = "Ideas2" }),
        ("create_issue", new { project = "Schema", list = "Issues", title = "Crash", labels = new[] { "bug" } }),
        ("create_issue", new { project = "Schema", list = "Issues", title = "Slow" }),
        ("list_issues", new { project = "Schema" }),
        ("search_issues", new { project = "Schema", text = "crash" }),
        ("get_issue", new { project = "Schema", list = "Issues", id = 1 }),
        ("update_issue", new { project = "Schema", list = "Issues", id = 1, body = "Steps" }),
        ("set_issue_status", new { project = "Schema", list = "Issues", id = 1, status = "resolved" }),
        ("get_issue_history", new { project = "Schema", list = "Issues", id = 1, includeBodies = true }),
        ("create_milestone", new { project = "Schema", list = "Tasks", title = "Release" }),
        ("list_milestones", new { project = "Schema", list = "Tasks" }),
        ("get_milestone", new { project = "Schema", list = "Tasks", id = 1 }),
        ("update_milestone", new { project = "Schema", list = "Tasks", id = 1, due = "2026-12-24" }),
        ("create_task", new { project = "Schema", list = "Tasks", title = "Docs", milestone = 1 }),
        ("list_tasks", new { project = "Schema", list = "Tasks" }),
        ("get_task", new { project = "Schema", list = "Tasks", id = 2 }),
        ("update_task", new { project = "Schema", list = "Tasks", id = 2, done = true }),
        ("get_task_history", new { project = "Schema", list = "Tasks", id = 2 }),
        ("create_note_folder", new { project = "Schema", list = "Notes", path = "Recipes" }),
        ("list_note_folders", new { project = "Schema", list = "Notes" }),
        ("update_note_folder", new { project = "Schema", list = "Notes", path = "Recipes", description = "Food" }),
        ("create_note", new { project = "Schema", list = "Notes", title = "Soup", folder = "Recipes" }),
        ("list_notes", new { project = "Schema", list = "Notes", recursive = true }),
        ("get_note", new { project = "Schema", list = "Notes", id = 1 }),
        ("update_note", new { project = "Schema", list = "Notes", id = 1, body = "Water" }),
        ("search", new { query = "crash" }),
        ("move_item", new { project = "Schema", list = "Issues", id = 2, targetProject = "Schema", targetList = "Bugs2" }),
        ("delete_note", new { project = "Schema", list = "Notes", id = 1 }),
        ("delete_note_folder", new { project = "Schema", list = "Notes", path = "Recipes", confirm = true }),
        ("delete_task", new { project = "Schema", list = "Tasks", id = 2 }),
        ("delete_milestone", new { project = "Schema", list = "Tasks", id = 1 }),
        ("delete_issue", new { project = "Schema", list = "Issues", id = 1 }),
        ("delete_note_list", new { project = "Schema", list = "Ideas2", confirm = true }),
        ("delete_task_list", new { project = "Schema", list = "Todo2", confirm = true }),
        ("delete_issue_list", new { project = "Schema", list = "Bugs2", confirm = true }),
        ("delete_project", new { project = "Schema", confirm = true }),
    ];

    [Fact]
    public void Every_tool_is_called_by_the_test()
    {
        Calls.Select(c => c.Tool).Distinct().Should().BeEquivalentTo(McpToolCatalog.AllNames, "a new tool must be added to the schema check");
    }

    [Theory]
    [InlineData(null)]          // 2026-07-28: structured content may be any JSON value
    [InlineData("2025-11-25")]  // an array result comes wrapped in { "result": [...] }
    public async Task Structured_results_fit_the_declared_output_schemas(string? protocolVersion)
    {
        await using var server = await McpTestHost.StartAsync();
        await using var client = await server.ConnectAsync(protocolVersion);
        Dictionary<string, JsonElement> schemas = (await client.ListToolsAsync())
            .ToDictionary(t => t.Name, t => t.ProtocolTool.OutputSchema ?? throw new InvalidOperationException($"{t.Name} declares no output schema"));

        var errors = new List<string>();
        foreach ((string tool, object args) in Calls)
        {
            CallToolResult result = await client.CallToolAsync(tool, McpTestHost.ToArguments(args));
            if (result.IsError == true)
            {
                errors.Add($"{tool}: failed: {string.Join(" ", result.Content.OfType<TextContentBlock>().Select(c => c.Text))}");
                continue;
            }

            if (result.StructuredContent is not { } structured)
            {
                errors.Add($"{tool}: no structured content");
                continue;
            }

            SchemaCheck.Validate(schemas[tool], schemas[tool], JsonNode.Parse(structured.GetRawText()), tool, errors);
        }

        errors.Should().BeEmpty();
    }

    [Fact]
    public void A_property_that_may_be_null_is_not_required()
    {
        JsonElement schema = JsonDocument.Parse("""
            {"type":"object","properties":{"a":{"type":"string"},"b":{"type":["string","null"]},
             "c":{"type":"array","items":{"type":"object","properties":{"d":{"type":["integer","null"]},"e":{"type":"integer"}},"required":["d","e"]}}},
             "required":["a","b","c"]}
            """).RootElement;

        string adjusted = Organizer.Mcp.Hosting.OutputSchemas.AllowOmittedNulls(schema).GetRawText();

        adjusted.Should().Contain("\"required\":[\"a\",\"c\"]").And.Contain("\"required\":[\"e\"]");
    }

    /// <summary>The part of JSON Schema the SDK's inferred schemas use: type (with null), properties, required, items, $ref.</summary>
    private static class SchemaCheck
    {
        public static void Validate(JsonElement root, JsonElement schema, JsonNode? value, string path, List<string> errors)
        {
            if (schema.TryGetProperty("$ref", out JsonElement reference))
            {
                schema = Resolve(root, reference.GetString()!);
            }

            if (schema.TryGetProperty("type", out JsonElement type))
            {
                string actual = KindOf(value);
                string[] allowed = type.ValueKind == JsonValueKind.Array ? type.EnumerateArray().Select(t => t.GetString()!).ToArray() : [type.GetString()!];
                if (!allowed.Contains(actual) && !(actual == "integer" && allowed.Contains("number")))
                {
                    errors.Add($"{path}: is {actual}, schema allows {string.Join("|", allowed)}");
                    return;
                }
            }

            if (value is JsonObject obj)
            {
                if (schema.TryGetProperty("required", out JsonElement required))
                {
                    foreach (string name in required.EnumerateArray().Select(r => r.GetString()!))
                    {
                        if (!obj.ContainsKey(name))
                        {
                            errors.Add($"{path}: required '{name}' is missing");
                        }
                    }
                }

                if (schema.TryGetProperty("properties", out JsonElement properties))
                {
                    foreach ((string name, JsonNode? child) in obj)
                    {
                        if (properties.TryGetProperty(name, out JsonElement childSchema))
                        {
                            Validate(root, childSchema, child, $"{path}.{name}", errors);
                        }
                    }
                }
            }
            else if (value is JsonArray array && schema.TryGetProperty("items", out JsonElement items))
            {
                for (int i = 0; i < array.Count; i++)
                {
                    Validate(root, items, array[i], $"{path}[{i}]", errors);
                }
            }
        }

        private static JsonElement Resolve(JsonElement root, string reference)
        {
            JsonElement current = root;
            foreach (string part in reference.TrimStart('#').Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                current = current.ValueKind == JsonValueKind.Array ? current[int.Parse(part, System.Globalization.CultureInfo.InvariantCulture)] : current.GetProperty(part.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal));
            }

            return current;
        }

        private static string KindOf(JsonNode? value) => value?.GetValueKind() switch
        {
            null or JsonValueKind.Null => "null",
            JsonValueKind.Object => "object",
            JsonValueKind.Array => "array",
            JsonValueKind.String => "string",
            JsonValueKind.True or JsonValueKind.False => "boolean",
            JsonValueKind.Number => value.ToJsonString().Contains('.', StringComparison.Ordinal) || value.ToJsonString().Contains('e', StringComparison.OrdinalIgnoreCase) ? "number" : "integer",
            _ => "unknown",
        };
    }
}

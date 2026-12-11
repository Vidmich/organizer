using System.Text.Json;
using System.Text.Json.Nodes;

namespace Organizer.Mcp.Hosting;

/// <summary>
/// Adjusts the output schemas the SDK infers from the tools' return types to what the tools
/// actually send. The tools leave empty fields out (<c>WhenWritingNull</c>, see
/// <see cref="McpJson"/>), but a record's constructor parameters all come out as
/// <c>required</c>, nullable ones included (a project's <c>description</c>, a list's
/// <c>openCount</c>). A property that may be null may therefore also be absent: it is dropped
/// from <c>required</c>, everywhere in the schema.
/// </summary>
internal static class OutputSchemas
{
    public static JsonElement AllowOmittedNulls(JsonElement schema)
    {
        JsonNode? node = JsonNode.Parse(schema.GetRawText());
        Adjust(node);
        return JsonDocument.Parse(node?.ToJsonString() ?? "{}").RootElement.Clone();
    }

    private static void Adjust(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject schema:
                if (schema["properties"] is JsonObject properties && schema["required"] is JsonArray required)
                {
                    foreach (JsonNode? name in required.ToArray())
                    {
                        if (name?.GetValue<string>() is { } property && properties[property] is JsonObject propertySchema && MayBeNull(propertySchema))
                        {
                            required.Remove(name);
                        }
                    }
                }

                foreach (KeyValuePair<string, JsonNode?> entry in schema.ToArray())
                {
                    Adjust(entry.Value);
                }

                break;
            case JsonArray array:
                foreach (JsonNode? item in array.ToArray())
                {
                    Adjust(item);
                }

                break;
        }
    }

    private static bool MayBeNull(JsonObject schema) => schema["type"] switch
    {
        JsonValue value => value.GetValueKind() == JsonValueKind.String && value.GetValue<string>() == "null",
        JsonArray types => types.Any(t => t?.GetValueKind() == JsonValueKind.String && t.GetValue<string>() == "null"),
        _ => false,
    };
}

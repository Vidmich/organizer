using System.ComponentModel;
using System.Text.Json.Nodes;
using ModelContextProtocol.Extensions.Apps;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Organizer.Mcp.Apps;

/// <summary>
/// The MCP Apps (<c>io.modelcontextprotocol/ui</c>) pages of the server: HTML that a client which
/// supports the extension shows next to a tool's result. <c>get_issue</c>, <c>get_task</c> and
/// <c>get_milestone</c> point to the item card (see <see cref="ItemCardUri"/>); clients without
/// the extension ignore the pointer and keep the JSON result. The pages are embedded in this
/// assembly and self-contained (no external scripts, styles or connections), so the host's
/// default, closed content security policy applies.
/// </summary>
[McpServerResourceType]
public sealed class OrganizerApps
{
    /// <summary>The item card: title, number, status or done, priority, labels, tags and body, with a status / done switch.</summary>
    public const string ItemCardUri = "ui://organizer/item-card.html";

    private static readonly Lazy<string> ItemCardHtml = new(() => Load("item-card.html"));

    [McpServerResource(UriTemplate = ItemCardUri, Name = "item_card", Title = "Item card", MimeType = McpApps.HtmlMimeType)]
    [Description("Interactive card for an issue, task or milestone, shown by MCP Apps hosts next to get_issue, get_task and get_milestone.")]
    public static TextResourceContents ItemCard() => new()
    {
        Uri = ItemCardUri,
        MimeType = McpApps.HtmlMimeType,
        Text = ItemCardHtml.Value,
        Meta = new JsonObject { ["ui"] = new JsonObject { ["prefersBorder"] = true } },
    };

    private static string Load(string name)
    {
        using Stream stream = typeof(OrganizerApps).Assembly.GetManifestResourceStream($"Organizer.Mcp.Apps.{name}")
            ?? throw new InvalidOperationException($"The app page '{name}' is not embedded in the assembly.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}

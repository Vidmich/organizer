using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Organizer.Core.Model;
using Organizer.Mcp.Hosting;
using Organizer.Mcp.Tools;

namespace Organizer.Mcp.Resources;

/// <summary>Item files as MCP resources: <c>organizer://{project}/{list}/{id}</c> reads the Markdown file of an item.</summary>
[McpServerResourceType]
public sealed class OrganizerResources
{
    /// <summary>URI template of the item resource.</summary>
    public const string ItemUriTemplate = "organizer://{project}/{list}/{id}";

    private readonly IRepositoryAccessor _repositories;

    public OrganizerResources(IRepositoryAccessor repositories)
    {
        _repositories = repositories ?? throw new ArgumentNullException(nameof(repositories));
    }

    public static string ItemUri(Item item)
    {
        ItemList list = item.List ?? throw new InvalidOperationException("Item is not attached to a list.");
        return $"organizer://{Uri.EscapeDataString(list.Project.Name)}/{Uri.EscapeDataString(list.Name)}/{item.Id}";
    }

    [McpServerResource(UriTemplate = ItemUriTemplate, Name = "item", Title = "Item file", MimeType = "text/markdown")]
    [Description("The Markdown file of one item (YAML front matter followed by the body), addressed by project name, list name and item id.")]
    public async Task<TextResourceContents> ReadItem(
        [Description("Name of the project.")] string project,
        [Description("Name of the list.")] string list,
        [Description("Id of the item within the list.")] int id,
        CancellationToken ct)
    {
        var repository = _repositories.Current is { IsLoaded: true } r ? r : throw new McpException("No data folder is open.");
        Item item = OrganizerTools.ItemOf(repository, Uri.UnescapeDataString(project), Uri.UnescapeDataString(list), id);
        string text;
        try
        {
            text = await File.ReadAllTextAsync(item.FilePath, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new McpException($"The file of item #{id} could not be read: {ex.Message}", ex);
        }

        return new TextResourceContents { Uri = ItemUri(item), MimeType = "text/markdown", Text = text };
    }
}

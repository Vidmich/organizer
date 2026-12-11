using ModelContextProtocol.Client;
using ModelContextProtocol.Extensions.Apps;
using ModelContextProtocol.Protocol;
using Organizer.Mcp.Apps;

namespace Organizer.Mcp.Tests;

/// <summary>MCP Apps: the item tools point to the item card, which is served as an app resource.</summary>
public sealed class McpAppsTests
{
    [Fact]
    public async Task The_item_tools_point_to_the_item_card()
    {
        await using var server = await McpTestHost.StartAsync();
        await using var client = await server.ConnectAsync();

        IList<McpClientTool> tools = await client.ListToolsAsync();

        foreach (string name in new[] { "get_issue", "get_task", "get_milestone" })
        {
            tools.Single(t => t.Name == name).ProtocolTool.Meta!["ui"]!["resourceUri"]!.GetValue<string>()
                .Should().Be(OrganizerApps.ItemCardUri, $"{name} shows its item as a card");
        }

        tools.Single(t => t.Name == "list_issues").ProtocolTool.Meta?["ui"].Should().BeNull("only the item tools have a page so far");
    }

    [Fact]
    public async Task The_item_card_is_a_self_contained_app_page()
    {
        await using var server = await McpTestHost.StartAsync();
        await using var client = await server.ConnectAsync();

        ReadResourceResult read = await client.ReadResourceAsync(OrganizerApps.ItemCardUri);

        TextResourceContents page = read.Contents.Should().ContainSingle().Which.Should().BeOfType<TextResourceContents>().Subject;
        page.MimeType.Should().Be(McpApps.HtmlMimeType);
        page.Meta!["ui"]!["prefersBorder"]!.GetValue<bool>().Should().BeTrue();
        page.Text.Should().StartWith("<!DOCTYPE html>")
            .And.Contain("\"ui/initialize\"").And.Contain("\"ui/notifications/tool-result\"").And.Contain("\"set_issue_status\"");
        page.Text.Should().NotContainAny(["http://", "https://"], "the page loads nothing from outside: the host's closed default policy applies");

        (await client.ListResourcesAsync()).Select(r => r.Uri).Should().Contain(OrganizerApps.ItemCardUri);
    }
}

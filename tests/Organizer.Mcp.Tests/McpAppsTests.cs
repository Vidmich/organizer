using ModelContextProtocol.Client;
using ModelContextProtocol.Extensions.Apps;
using ModelContextProtocol.Protocol;
using Organizer.Mcp.Apps;

namespace Organizer.Mcp.Tests;

/// <summary>MCP Apps: tools point to their pages, which are served as self-contained app resources.</summary>
public sealed class McpAppsTests
{
    private static readonly (string Tool, string Page)[] Pointers =
    [
        ("get_issue", OrganizerApps.ItemCardUri),
        ("get_task", OrganizerApps.ItemCardUri),
        ("get_milestone", OrganizerApps.ItemCardUri),
        ("list_issues", OrganizerApps.IssueBoardUri),
        ("list_tasks", OrganizerApps.TaskListUri),
        ("get_issue_history", OrganizerApps.ItemHistoryUri),
        ("get_task_history", OrganizerApps.ItemHistoryUri),
    ];

    [Fact]
    public async Task The_tools_point_to_their_pages()
    {
        await using var server = await McpTestHost.StartAsync();
        await using var client = await server.ConnectAsync();

        IList<McpClientTool> tools = await client.ListToolsAsync();

        foreach ((string tool, string page) in Pointers)
        {
            tools.Single(t => t.Name == tool).ProtocolTool.Meta!["ui"]!["resourceUri"]!.GetValue<string>().Should().Be(page, $"{tool} has a page");
        }

        tools.Where(t => !Pointers.Any(p => p.Tool == t.Name)).Should().OnlyContain(t => t.ProtocolTool.Meta == null || t.ProtocolTool.Meta["ui"] == null);
    }

    [Theory]
    [InlineData(OrganizerApps.ItemCardUri, "set_issue_status")]
    [InlineData(OrganizerApps.IssueBoardUri, "set_issue_status")]
    [InlineData(OrganizerApps.TaskListUri, "update_task")]
    [InlineData(OrganizerApps.ItemHistoryUri, "includeBodies")]
    public async Task Each_page_is_a_self_contained_app_page(string uri, string uses)
    {
        await using var server = await McpTestHost.StartAsync();
        await using var client = await server.ConnectAsync();

        ReadResourceResult read = await client.ReadResourceAsync(uri);

        TextResourceContents page = read.Contents.Should().ContainSingle().Which.Should().BeOfType<TextResourceContents>().Subject;
        page.MimeType.Should().Be(McpApps.HtmlMimeType);
        page.Meta!["ui"]!["prefersBorder"]!.GetValue<bool>().Should().BeTrue();
        page.Text.Should().StartWith("<!DOCTYPE html>")
            .And.Contain("\"ui/initialize\"", "the shared script is inlined")
            .And.Contain("--color-background-primary", "the shared style is inlined")
            .And.NotContain("/*@include", "every include is resolved")
            .And.Contain(uses);
        page.Text.Should().NotContainAny(["http://", "https://"], "a page loads nothing from outside: the host's closed default policy applies");
        (await client.ListResourcesAsync()).Select(r => r.Uri).Should().Contain(uri);
    }
}

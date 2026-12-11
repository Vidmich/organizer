using System.Net.Sockets;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Organizer.Core.Storage;
using Organizer.Mcp.Hosting;
using Organizer.Mcp.Tools;

namespace Organizer.Mcp.Tests;

public class McpServerHostTests
{
    [Fact]
    public async Task Start_listens_and_stop_closes_the_port()
    {
        await using var server = await McpTestHost.StartAsync();
        server.Host.Status.State.Should().Be(McpServerState.Running);
        server.Host.Status.Port.Should().Be(server.Port);
        server.Host.Status.Url.Should().Be($"http://localhost:{server.Port}/mcp");

        await using (var client = await server.ConnectAsync())
        {
            client.ServerInfo.Should().NotBeNull();
            client.ServerInfo!.Name.Should().Be("organizer");
            client.ServerInfo.Version.Should().Be(McpAssembly.Version);
        }

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        await server.Host.StopAsync();
        stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(3));
        server.Host.Status.State.Should().Be(McpServerState.Stopped);

        using var probe = new TcpClient();
        Func<Task> connect = () => probe.ConnectAsync("127.0.0.1", server.Port);
        await connect.Should().ThrowAsync<SocketException>();
    }

    [Fact]
    public async Task Status_changes_are_raised_in_order()
    {
        var host = new McpServerHost(new FixedRepositoryAccessor(null));
        var states = new List<McpServerState>();
        host.StatusChanged += (_, s) => states.Add(s.State);

        int port = McpTestHost.FreePort();
        await host.StartAsync(port);
        await host.StopAsync();
        await host.StopAsync();
        await host.DisposeAsync();

        states.Should().Equal(McpServerState.Starting, McpServerState.Running, McpServerState.Stopped);
    }

    [Fact]
    public async Task Port_in_use_ends_in_error_without_throwing()
    {
        await using var server = await McpTestHost.StartAsync();
        var second = new McpServerHost(new FixedRepositoryAccessor(server.Repository));

        await second.StartAsync(server.Port);

        second.Status.State.Should().Be(McpServerState.Error);
        second.Status.Port.Should().Be(server.Port);
        second.Status.Error.Should().Be($"Port {server.Port} is already in use.");
        server.Host.Status.IsRunning.Should().BeTrue("the first server keeps running");

        await second.StopAsync();
        second.Status.State.Should().Be(McpServerState.Stopped);
        await second.DisposeAsync();
    }

    [Fact]
    public async Task Restart_on_another_port_moves_the_listener()
    {
        await using var server = await McpTestHost.StartAsync();
        int newPort = McpTestHost.FreePort();

        await server.Host.StopAsync();
        await server.Host.StartAsync(newPort);

        server.Host.Status.Should().Be(new McpServerStatus(McpServerState.Running, newPort));
        await using var client = await McpTestHost.ConnectAsync(newPort);
        (await client.ListToolsAsync()).Should().NotBeEmpty();
        await server.Host.StopAsync();
    }

    [Fact]
    public async Task Start_while_running_on_the_same_port_is_a_no_op()
    {
        await using var server = await McpTestHost.StartAsync();
        int changes = 0;
        server.Host.StatusChanged += (_, _) => changes++;

        await server.Host.StartAsync(server.Port);

        changes.Should().Be(0);
        server.Host.Status.IsRunning.Should().BeTrue();
    }

    [Fact]
    public async Task Health_reports_version_data_path_and_project_count()
    {
        await using var server = await McpTestHost.StartAsync();
        using var http = new HttpClient();

        using HttpResponseMessage response = await http.GetAsync(server.HealthUrl);

        response.EnsureSuccessStatusCode();
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/json");
        using JsonDocument json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        json.RootElement.GetProperty("status").GetString().Should().Be("ok");
        json.RootElement.GetProperty("version").GetString().Should().Be(McpAssembly.Version);
        json.RootElement.GetProperty("dataPath").GetString().Should().Be(server.Repository.Store.RootPath);
        json.RootElement.GetProperty("projects").GetInt32().Should().Be(1);
    }

    [Theory]
    [InlineData(null, "2026-07-28")]
    [InlineData("2025-11-25", "2025-11-25")]
    [InlineData("2025-06-18", "2025-06-18")]
    public async Task Clients_of_the_stateless_and_the_handshake_protocols_are_served(string? asked, string expected)
    {
        await using var server = await McpTestHost.StartAsync();

        await using var client = await server.ConnectAsync(asked);

        client.NegotiatedProtocolVersion.Should().Be(expected);
        client.ServerInfo!.Name.Should().Be("organizer");
        (await McpTestHost.CallAsync(client, "list_projects")).GetArrayLength().Should().Be(1);
        (await client.ListToolsAsync()).Select(t => t.Name).Should().Equal(
            McpToolCatalog.AllNames, "tools come in the settings tree's order, the same on every call");
    }

    [Fact]
    public async Task A_2026_client_gets_discovery_and_caching_hints()
    {
        await using var server = await McpTestHost.StartAsync();

        JsonElement discover = await RawCallAsync(server, "server/discover");
        discover.GetProperty("supportedVersions").EnumerateArray().Select(v => v.GetString()).Should().Contain("2026-07-28");
        discover.GetProperty("_meta").GetProperty("io.modelcontextprotocol/serverInfo").GetProperty("name").GetString().Should().Be("organizer");
        discover.GetProperty("capabilities").GetProperty("tools").GetProperty("listChanged").GetBoolean().Should().BeTrue("clients may listen for tools switched on or off");

        JsonElement tools = await RawCallAsync(server, "tools/list");
        tools.GetProperty("ttlMs").GetInt64().Should().Be((long)McpServerHost.ToolListTimeToLive.TotalMilliseconds);
        tools.GetProperty("cacheScope").GetString().Should().Be("public");
        tools.GetProperty("tools")[0].GetProperty("name").GetString().Should().Be("list_projects");

        JsonElement templates = await RawCallAsync(server, "resources/templates/list");
        templates.GetProperty("ttlMs").GetInt64().Should().Be((long)McpServerHost.ResourceTemplatesTimeToLive.TotalMilliseconds);
        templates.GetProperty("cacheScope").GetString().Should().Be("public");
    }

    /// <summary>One stateless 2026-07-28 request, as a client without an SDK sends it: version and capabilities in <c>_meta</c>, no handshake.</summary>
    private static async Task<JsonElement> RawCallAsync(McpTestHost server, string method)
    {
        string body = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"" + method + "\",\"params\":{\"_meta\":{"
            + "\"io.modelcontextprotocol/protocolVersion\":\"2026-07-28\",\"io.modelcontextprotocol/clientCapabilities\":{},"
            + "\"io.modelcontextprotocol/clientInfo\":{\"name\":\"raw\",\"version\":\"1\"}}}}";
        using var http = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, server.McpUrl) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        request.Headers.Add("MCP-Protocol-Version", "2026-07-28");
        request.Headers.Add("Mcp-Method", method);
        using HttpResponseMessage response = await http.SendAsync(request);
        string text = await response.Content.ReadAsStringAsync();
        string json = text.Split('\n').Where(l => l.StartsWith("data:", StringComparison.Ordinal)).Select(l => l[5..].Trim()).DefaultIfEmpty(text).First();
        return JsonDocument.Parse(json).RootElement.GetProperty("result").Clone();
    }

    [Fact]
    public async Task Disabled_tools_are_neither_listed_nor_callable()
    {
        using var folder = new TempDataFolder();
        var repository = new OrganizerRepository(folder.NewStore());
        await repository.LoadAsync();
        var disabled = new HashSet<string> { "delete_project", "set_issue_status" };
        var policy = new TogglePolicy(disabled);
        var host = new McpServerHost(new FixedRepositoryAccessor(repository), policy: policy);
        int port = McpTestHost.FreePort();
        await host.StartAsync(port);
        try
        {
            await using var client = await McpTestHost.ConnectAsync(port);
            IList<McpClientTool> tools = await client.ListToolsAsync();
            tools.Select(t => t.Name).Should().NotContain("delete_project").And.NotContain("set_issue_status").And.Contain("create_project");

            CallToolResult refused = await client.CallToolAsync("delete_project", new Dictionary<string, object?> { ["project"] = "X", ["confirm"] = true });
            refused.IsError.Should().BeTrue();
            string.Join("", refused.Content.OfType<TextContentBlock>().Select(c => c.Text)).Should().Contain("switched off in Organizer");

            disabled.Remove("delete_project"); // the policy is consulted per call: no restart needed
            (await client.ListToolsAsync()).Select(t => t.Name).Should().Contain("delete_project");
            (await McpTestHost.CallForErrorAsync(client, "delete_project", new { project = "X", confirm = true })).Should().Be("Project 'X' not found.");
        }
        finally
        {
            await host.DisposeAsync();
        }
    }

    [Fact]
    public async Task Tools_report_no_open_folder_when_there_is_no_repository()
    {
        var accessor = new FixedRepositoryAccessor(null);
        var host = new McpServerHost(accessor);
        int port = McpTestHost.FreePort();
        await host.StartAsync(port);
        try
        {
            await using var client = await McpTestHost.ConnectAsync(port);
            string error = await McpTestHost.CallForErrorAsync(client, "list_projects");
            error.Should().Be("No data folder is open.");
        }
        finally
        {
            await host.DisposeAsync();
        }
    }

    [Fact]
    public async Task Clients_listening_for_tool_list_changes_are_told_when_tools_are_switched()
    {
        using var folder = new TempDataFolder();
        var repository = new OrganizerRepository(folder.NewStore());
        await repository.LoadAsync();
        var policy = new TogglePolicy([]);
        await using var host = new McpServerHost(new FixedRepositoryAccessor(repository), policy: policy);
        int port = McpTestHost.FreePort();
        await host.StartAsync(port);

        // A 2026-07-28 client opts in on one long-lived subscriptions/listen request.
        string body = "{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"subscriptions/listen\",\"params\":{\"notifications\":{\"toolsListChanged\":true},"
            + "\"_meta\":{\"io.modelcontextprotocol/protocolVersion\":\"2026-07-28\",\"io.modelcontextprotocol/clientCapabilities\":{}}}}";
        using var http = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, McpEndpoint.UrlFor(port)) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        request.Headers.Add("MCP-Protocol-Version", "2026-07-28");
        request.Headers.Add("Mcp-Method", "subscriptions/listen");
        using HttpResponseMessage response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync());
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        async Task<JsonElement> NextMessageAsync()
        {
            while (await reader.ReadLineAsync(timeout.Token) is { } line)
            {
                if (line.StartsWith("data:", StringComparison.Ordinal) && line.Length > 5)
                {
                    return JsonDocument.Parse(line[5..]).RootElement.Clone();
                }
            }

            throw new EndOfStreamException("The listen stream ended.");
        }

        JsonElement ack = await NextMessageAsync();
        ack.GetProperty("method").GetString().Should().Be("notifications/subscriptions/acknowledged");
        ack.GetProperty("params").GetProperty("notifications").GetProperty("toolsListChanged").GetBoolean().Should().BeTrue();

        policy.Disable("delete_project"); // as when the user switches a tool off in the settings

        JsonElement changed = await NextMessageAsync();
        changed.GetProperty("method").GetString().Should().Be("notifications/tools/list_changed");
        changed.GetProperty("params").GetProperty("_meta").GetProperty("io.modelcontextprotocol/subscriptionId").ToString().Should().Be("7");
    }

    /// <summary>A policy over a live set, so a test can flip tools while the server runs.</summary>
    private sealed class TogglePolicy(HashSet<string> disabled) : IMcpToolPolicy
    {
        public event EventHandler? Changed;

        public bool IsEnabled(string toolName) => !disabled.Contains(toolName);

        public void Disable(string toolName)
        {
            disabled.Add(toolName);
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}

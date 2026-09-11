using System.Net.Sockets;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Organizer.Mcp.Hosting;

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
            client.ServerInfo.Name.Should().Be("organizer");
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

    [Fact]
    public async Task Initialize_handshake_clients_are_served_too()
    {
        await using var server = await McpTestHost.StartAsync();

        await using var client = await server.ConnectAsync("2025-06-18");

        client.ServerInfo.Name.Should().Be("organizer");
        JsonElement projects = await McpTestHost.CallAsync(client, "list_projects");
        projects.GetArrayLength().Should().Be(1);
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
}

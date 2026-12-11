using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Organizer.Core.Storage;
using Organizer.Mcp.Hosting;

namespace Organizer.Mcp.Tests;

/// <summary>
/// A running <see cref="McpServerHost"/> over a fresh temp data folder on a free port, plus
/// helpers to connect a client and call tools.
/// </summary>
public sealed class McpTestHost : IAsyncDisposable
{
    private McpTestHost(TempDataFolder folder, OrganizerRepository repository, McpServerHost host, int port)
    {
        Folder = folder;
        Repository = repository;
        Host = host;
        Port = port;
    }

    public TempDataFolder Folder { get; }

    public OrganizerRepository Repository { get; }

    public McpServerHost Host { get; }

    public int Port { get; }

    public string McpUrl => McpEndpoint.UrlFor(Port);

    public string HealthUrl => $"http://localhost:{Port}{McpServerHost.HealthPath}";

    public static async Task<McpTestHost> StartAsync()
    {
        var folder = new TempDataFolder();
        var repository = new OrganizerRepository(folder.NewStore());
        await repository.LoadAsync();
        var host = new McpServerHost(new FixedRepositoryAccessor(repository));
        int port = FreePort();
        await host.StartAsync(port);
        if (!host.Status.IsRunning)
        {
            await host.DisposeAsync();
            folder.Dispose();
            throw new InvalidOperationException($"Test server did not start: {host.Status.Error}");
        }

        return new McpTestHost(folder, repository, host, port);
    }

    /// <summary>A loopback port nobody listens on right now.</summary>
    public static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }

    public Task<McpClient> ConnectAsync(string? protocolVersion = null) => ConnectAsync(Port, protocolVersion);

    /// <summary>A client that can be asked questions (elicitation); <paramref name="answer"/> plays the user.</summary>
    public Task<McpClient> ConnectAsync(Func<ElicitRequestParams?, ElicitResult> answer, string? protocolVersion = null) =>
        ConnectAsync(Port, protocolVersion, answer);

    public static Task<McpClient> ConnectAsync(int port, string? protocolVersion = null, Func<ElicitRequestParams?, ElicitResult>? answer = null)
    {
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(McpEndpoint.UrlFor(port)),
            TransportMode = HttpTransportMode.StreamableHttp,
            Name = "tests",
        });
        var options = new McpClientOptions { ClientInfo = new Implementation { Name = "organizer-tests", Version = "1.0" } };
        if (protocolVersion is not null)
        {
            options.ProtocolVersion = protocolVersion;
        }

        if (answer is not null)
        {
            options.Handlers = new McpClientHandlers { ElicitationHandler = (request, _) => ValueTask.FromResult(answer(request)) };
        }

        return McpClient.CreateAsync(transport, options);
    }

    /// <summary>Calls a tool and returns its JSON result; throws <see cref="ToolErrorException"/> when the tool reported an error.</summary>
    public static async Task<JsonElement> CallAsync(McpClient client, string tool, object? args = null)
    {
        CallToolResult result = await client.CallToolAsync(tool, ToArguments(args));
        string text = string.Join("\n", result.Content.OfType<TextContentBlock>().Select(c => c.Text));
        if (result.IsError == true)
        {
            throw new ToolErrorException(tool, text);
        }

        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    /// <summary>
    /// Calls a tool that is expected to fail and returns the tool's own message, i.e. the text
    /// after the SDK's "An error occurred invoking 'tool': " prefix.
    /// </summary>
    public static async Task<string> CallForErrorAsync(McpClient client, string tool, object? args = null)
    {
        CallToolResult result = await client.CallToolAsync(tool, ToArguments(args));
        result.IsError.Should().BeTrue($"{tool} should have failed");
        string text = string.Join("\n", result.Content.OfType<TextContentBlock>().Select(c => c.Text));
        string prefix = $"An error occurred invoking '{tool}': ";
        text.Should().StartWith(prefix);
        return text[prefix.Length..];
    }

    /// <summary>
    /// The test process runs with reflection-based JSON off (like the trimmed app), so anonymous
    /// argument objects are turned into <see cref="JsonElement"/>s here with an explicit
    /// reflection resolver; the client then sends them as-is.
    /// </summary>
    private static readonly JsonSerializerOptions ArgumentJson = new(JsonSerializerDefaults.Web)
    {
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
    };

    internal static IReadOnlyDictionary<string, object?>? ToArguments(object? args)
    {
        if (args is null)
        {
            return null;
        }

        if (args is IReadOnlyDictionary<string, object?> dictionary)
        {
            return dictionary;
        }

        var result = new Dictionary<string, object?>();
        foreach (var property in args.GetType().GetProperties())
        {
            object? value = property.GetValue(args);
            result[property.Name] = value is null ? null : JsonSerializer.SerializeToElement(value, value.GetType(), ArgumentJson);
        }

        return result;
    }

    public async ValueTask DisposeAsync()
    {
        await Host.DisposeAsync();
        Folder.Dispose();
    }
}

public sealed class ToolErrorException(string tool, string message) : Exception($"{tool}: {message}")
{
    public string Tool { get; } = tool;

    public string ToolMessage { get; } = message;
}

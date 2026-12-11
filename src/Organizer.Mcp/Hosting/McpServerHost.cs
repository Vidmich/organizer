using System.Net.Sockets;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Extensions.Apps;
using ModelContextProtocol.Extensions.Skills;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Organizer.Core.History;
using Organizer.Core.Settings;
using Organizer.Mcp.Apps;
using Organizer.Mcp.Resources;
using Organizer.Mcp.Skills;
using Organizer.Mcp.Tools;

namespace Organizer.Mcp.Hosting;

/// <summary>
/// The in-process MCP server: a slim ASP.NET Core host bound to the loopback interface that serves
/// the Streamable HTTP endpoint (<see cref="McpEndpoint.Path"/>) and <c>GET /health</c>. Start and
/// stop are serialized; a failed start (typically: port in use) ends in
/// <see cref="McpServerState.Error"/> instead of throwing. Logs go to the caller's
/// <see cref="ILoggerFactory"/>, so the app's log file gets them.
/// </summary>
public sealed class McpServerHost : IMcpServerHost, IAsyncDisposable
{
    /// <summary>How long a stop waits for in-flight requests before connections are aborted.</summary>
    public static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(1);

    /// <summary>Path of the health endpoint.</summary>
    public const string HealthPath = "/health";


    private readonly IRepositoryAccessor _repositories;
    private readonly IMcpToolPolicy _policy;
    private readonly ILoggerFactory _loggers;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ToolListChanges _toolChanges = new();
    private WebApplication? _app;
    private McpServerStatus _status = McpServerStatus.Stopped(AppSettings.DefaultMcpPort);

    public McpServerHost(IRepositoryAccessor repositories, ILoggerFactory? loggers = null, IMcpToolPolicy? policy = null)
    {
        _repositories = repositories ?? throw new ArgumentNullException(nameof(repositories));
        _policy = policy ?? FixedToolPolicy.All;
        _loggers = loggers ?? NullLoggerFactory.Instance;
        _logger = _loggers.CreateLogger<McpServerHost>();
        _policy.Changed += OnPolicyChanged;
    }

    /// <summary>Version reported to clients and by <c>/health</c>.</summary>
    public static string Version => McpAssembly.Version;

    public McpServerStatus Status => Volatile.Read(ref _status);

    public event EventHandler<McpServerStatus>? StatusChanged;

    public async Task StartAsync(int port, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_app is not null)
            {
                if (Status.IsRunning && Status.Port == port)
                {
                    return;
                }

                await StopCoreAsync(ct).ConfigureAwait(false);
            }

            Set(new McpServerStatus(McpServerState.Starting, port));
            if (port is < 1 or > 65535)
            {
                Set(new McpServerStatus(McpServerState.Error, port, $"Port {port} is not valid; use 1024-65535."));
                return;
            }

            WebApplication app;
            try
            {
                app = Build(port);
                await app.StartAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                string message;
                if (IsAddressInUse(ex))
                {
                    message = $"Port {port} is already in use.";
                    _logger.LogWarning("The MCP server could not start: {Message}", message);
                }
                else
                {
                    message = ex.Message;
                    _logger.LogError(ex, "The MCP server could not start on port {Port}", port);
                }

                Set(new McpServerStatus(McpServerState.Error, port, message));
                return;
            }

            _app = app;
            Set(new McpServerStatus(McpServerState.Running, port));
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await StopCoreAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        _policy.Changed -= OnPolicyChanged;
        await StopAsync().ConfigureAwait(false);
        _gate.Dispose();
    }

    /// <summary>Tools were switched on or off: listening clients are told to fetch the list again (see <see cref="ToolListChanges"/>).</summary>
    private void OnPolicyChanged(object? sender, EventArgs e) => _toolChanges.Publish();

    private async Task StopCoreAsync(CancellationToken ct)
    {
        WebApplication? app = _app;
        _app = null;
        if (app is not null)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(StopTimeout);
            try
            {
                await app.StopAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                _logger.LogWarning("The MCP server did not stop within {Timeout}; open connections were aborted", StopTimeout);
            }
            finally
            {
                await app.DisposeAsync().ConfigureAwait(false);
            }
        }

        if (Status.State != McpServerState.Stopped)
        {
            Set(McpServerStatus.Stopped(Status.Port));
        }
    }

    private WebApplication Build(int port)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            ApplicationName = "Organizer.Mcp",
            EnvironmentName = Environments.Production,
            ContentRootPath = AppContext.BaseDirectory,
        });

        // Log through the app's factory; framework and SDK chatter stays out unless it is a warning
        // (the tools log every change themselves).
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new ForwardingLoggerProvider(_loggers));
        builder.Logging.SetMinimumLevel(LogLevel.Trace);
        builder.Logging.AddFilter("Microsoft", LogLevel.Warning);
        builder.Logging.AddFilter("System", LogLevel.Warning);
        builder.Logging.AddFilter("ModelContextProtocol", LogLevel.Warning);

        // No console: nothing should hook Ctrl+C or process exit, and a stop must not wait 30 s for drains.
        builder.Services.Replace(ServiceDescriptor.Singleton<IHostLifetime, NoopHostLifetime>());
        builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = StopTimeout);

        // Loopback only (both 127.0.0.1 and ::1, so "localhost" resolves either way).
        builder.WebHost.ConfigureKestrel(k => k.ListenLocalhost(port));

        builder.Services.AddSingleton(_repositories);
        builder.Services
            .AddMcpServer(o =>
            {
                o.ServerInfo = new Implementation { Name = McpAssembly.ServerName, Title = "Organizer", Version = Version };
                o.ServerInstructions = ServerInstructions;
                o.Handlers.SubscriptionsListenHandler = _toolChanges.ListenAsync;
            })
            .WithHttpTransport(o => o.SessionMode = HttpServerSessionMode.Stateless)
            .WithTools<OrganizerTools>(McpJson.Options)
            .WithResources<OrganizerResources>()
            .WithResources<OrganizerApps>()
            .WithMcpApps()
            .WithSkillPackages(OrganizerSkills.Packages)
            .WithRequestFilters(filters => filters
                // Tools switched off in the settings are neither listed nor callable (IMcpToolPolicy).
                // In the settings tree's order (a fixed order lets clients cache the list and keeps their prompt cache warm).
                .AddListToolsFilter(next => async (request, ct) =>
                {
                    ListToolsResult result = await next(request, ct).ConfigureAwait(false);
                    result.Tools = result.Tools
                        .Where(t => _policy.IsEnabled(t.Name))
                        .OrderBy(t => McpToolCatalog.IndexOf(t.Name))
                        .ThenBy(t => t.Name, StringComparer.Ordinal)
                        .ToList();
                    foreach (Tool tool in result.Tools)
                    {
                        if (tool.OutputSchema is { } schema)
                        {
                            tool.OutputSchema = OutputSchemas.AllowOmittedNulls(schema); // empty fields are left out
                        }
                    }

                    result.TimeToLive = ToolListTimeToLive;
                    result.CacheScope = CacheScope.Public;
                    return result;
                })
                .AddListResourceTemplatesFilter(next => async (request, ct) =>
                {
                    ListResourceTemplatesResult result = await next(request, ct).ConfigureAwait(false);
                    result.TimeToLive = ResourceTemplatesTimeToLive; // fixed for the server's lifetime
                    result.CacheScope = CacheScope.Public;
                    return result;
                })
                .AddCallToolFilter(next => async (request, ct) =>
                {
                    string name = request.Params?.Name ?? "";
                    if (!_policy.IsEnabled(name))
                    {
                        _logger.LogWarning("MCP call to disabled tool {Tool} refused", name);
                        throw new McpException($"Tool '{name}' is switched off in Organizer (Settings ▸ MCP server ▸ Tools).");
                    }

                    using (HistoryContext.Use(HistorySource.Mcp)) // the history tells these changes apart from the app's
                    {
                        return await next(request, ct).ConfigureAwait(false);
                    }
                }));

        WebApplication app = builder.Build();
        app.MapMcp(McpEndpoint.Path);
        // A RequestDelegate, not a minimal-API lambda: parameter binding by reflection is trimmed away.
        app.MapGet(HealthPath, context =>
        {
            var repository = context.RequestServices.GetRequiredService<IRepositoryAccessor>().Current;
            var report = new HealthReport(
                "ok",
                Version,
                repository?.Store.RootPath,
                repository is { IsLoaded: true } ? repository.Projects.Count : 0);
            context.Response.ContentType = "application/json";
            return context.Response.WriteAsync(JsonSerializer.Serialize(report, McpJsonContext.Default.HealthReport), context.RequestAborted);
        });
        return app;
    }

    private void Set(McpServerStatus status)
    {
        if (status == Status)
        {
            return;
        }

        Volatile.Write(ref _status, status);
        StatusChanged?.Invoke(this, status);
    }

    private static bool IsAddressInUse(Exception ex)
    {
        for (Exception? e = ex; e is not null; e = e.InnerException)
        {
            if (e is AddressInUseException || e is SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse })
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// How long a client may keep the tool list (2026-07-28 caching hints). Short, because switching
    /// a tool on or off in the settings changes it; a switched-off tool is refused when called anyway.
    /// </summary>
    internal static readonly TimeSpan ToolListTimeToLive = TimeSpan.FromMinutes(1);

    /// <summary>The resource templates never change while the server runs.</summary>
    internal static readonly TimeSpan ResourceTemplatesTimeToLive = TimeSpan.FromHours(1);
    private const string ServerInstructions =
        "Organizer keeps projects, each with lists of type issues, tasks or notes, each list holding numbered items. " +
        "Address projects and lists by name and items by their id within a list (the default project is 'No project'). " +
        "Call list_projects first to see what exists. Each kind has its own tools: list_/search_/get_/create_/update_/delete_issue (+ set_issue_status), " +
        "list_/get_/create_/update_/delete_milestone and _task (tasks may belong to a milestone), list_/get_/create_/update_/delete_note (a note list is like a file-system folder: notes are its files and list_/create_/update_/delete_note_folder manage its sub-folders, addressed by path such as 'Recipes/Sweet'), " +
        "and list_/create_/rename_/delete_issue_list, _task_list, _note_list for the lists themselves. " +
        "get_issue_history and get_task_history (tasks and milestones) show who changed an item when and how. " +
        "The server also offers skills (skills/list) with workflows for keeping items in sync while working on them, triage, milestone planning and release notes. " +
        "search looks across everything; move_item moves any item to another list. Item bodies are Markdown.";

    /// <summary>Body of <c>GET /health</c>.</summary>
    internal sealed record HealthReport(string Status, string Version, string? DataPath, int Projects);

    /// <summary>Creates loggers on another factory, so the web host logs where the app logs.</summary>
    private sealed class ForwardingLoggerProvider(ILoggerFactory target) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => target.CreateLogger(categoryName);

        public void Dispose()
        {
        }
    }

    /// <summary>Host lifetime that neither waits for nor listens to anything (replaces the console lifetime).</summary>
    private sealed class NoopHostLifetime : IHostLifetime
    {
        public Task WaitForStartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Organizer.Mcp.Hosting;

/// <summary>
/// Tells 2026-07-28 clients that the tool list changed (tools switched on or off in the settings).
/// Such a client opens one long-lived <c>subscriptions/listen</c> request asking for
/// <c>toolsListChanged</c>; its response stream gets the acknowledgement and then a
/// <c>notifications/tools/list_changed</c>, tagged with the listen request's id, after every
/// <see cref="Publish"/>. The stateless server has no other channel to a client, so this is the
/// SDK's own listen handler done over the request's stream (the built-in one cannot fan out
/// without sessions). Clients of the 2025 handshake protocol cannot listen and see the change at
/// their next <c>tools/list</c>.
/// </summary>
internal sealed class ToolListChanges
{
    private readonly Lock _lock = new();
    private readonly List<Channel<bool>> _listeners = [];

    /// <summary>Clients listening right now.</summary>
    public int ListenerCount
    {
        get
        {
            lock (_lock)
            {
                return _listeners.Count;
            }
        }
    }

    /// <summary>The visible tools changed: every listener gets a notification.</summary>
    public void Publish()
    {
        lock (_lock)
        {
            foreach (Channel<bool> listener in _listeners)
            {
                listener.Writer.TryWrite(true);
            }
        }
    }

    /// <summary>The <c>subscriptions/listen</c> handler: holds the request open until the client cancels it.</summary>
    public async ValueTask<EmptyResult> ListenAsync(RequestContext<SubscriptionsListenRequestParams> context, CancellationToken ct)
    {
        bool tools = context.Params?.Notifications?.ToolsListChanged == true;
        JsonNode? id = JsonSerializer.SerializeToNode(context.JsonRpcRequest.Id, McpJsonUtilities.DefaultOptions.GetTypeInfo(typeof(RequestId)));

        // Only what this server honours is granted: tool list changes (prompts, resources: no).
        var granted = new JsonObject();
        if (tools)
        {
            granted["toolsListChanged"] = true;
        }

        var channel = Channel.CreateUnbounded<bool>(new UnboundedChannelOptions { SingleReader = true });
        if (tools)
        {
            lock (_lock)
            {
                _listeners.Add(channel);
            }
        }

        try
        {
            // Registered before the acknowledgement: a switch right after it is not missed.
            await SendAsync(context, NotificationMethods.SubscriptionsAcknowledgedNotification, new JsonObject { ["notifications"] = granted }, id, ct).ConfigureAwait(false);

            while (await channel.Reader.WaitToReadAsync(ct).ConfigureAwait(false))
            {
                while (channel.Reader.TryRead(out _))
                {
                    // several switches in a row: one notification
                }

                await SendAsync(context, NotificationMethods.ToolListChangedNotification, new JsonObject(), id, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // the client closed the stream
        }
        finally
        {
            lock (_lock)
            {
                _listeners.Remove(channel);
            }
        }

        return new EmptyResult();
    }

    private static Task SendAsync(RequestContext<SubscriptionsListenRequestParams> context, string method, JsonObject parameters, JsonNode? id, CancellationToken ct)
    {
        parameters["_meta"] = new JsonObject { ["io.modelcontextprotocol/subscriptionId"] = id?.DeepClone() };
        return context.Server.SendMessageAsync(new JsonRpcNotification { Method = method, Params = parameters }, ct);
    }
}

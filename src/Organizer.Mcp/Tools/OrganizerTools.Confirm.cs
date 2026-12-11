using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Organizer.Mcp.Tools;

/// <summary>
/// Deletions are confirmed by the user, not by the model. With a 2026-07-28 client that can put a
/// question to the user (elicitation over a multi round-trip request), every delete tool first
/// returns "input required" with the question; the client asks the user and repeats the call with
/// the answer, and nothing is deleted on "no". The server keeps nothing between the two calls: the
/// request state names the question, so an answer to an older question (the project grew in the
/// meantime) is not taken. Clients that cannot ask keep the old rule: deleting a project, a list
/// or a folder needs <c>confirm: true</c>.
/// </summary>
public sealed partial class OrganizerTools
{
    /// <summary>The note on every delete tool's description.</summary>
    internal const string ConfirmNote =
        " When the client can ask the user, Organizer asks them to confirm and deletes nothing if they decline.";

    /// <summary>Key of the confirmation in the input requests and responses.</summary>
    internal const string ConfirmInputKey = "confirm_delete";

    private static readonly JsonTypeInfo<ElicitResult> ElicitResultInfo =
        (JsonTypeInfo<ElicitResult>)McpJsonUtilities.DefaultOptions.GetTypeInfo(typeof(ElicitResult));

    /// <summary>
    /// Returns null to go ahead, or the reason nothing was deleted. Asks the user
    /// <paramref name="question"/> when the client can (throws <see cref="InputRequiredException"/>
    /// on the first call). Otherwise <paramref name="needsConfirm"/> (when set) is the error for a
    /// call without <c>confirm: true</c>.
    /// </summary>
    private string? ConfirmDeletion(RequestContext<CallToolRequestParams>? context, string question, bool confirm, string? needsConfirm)
    {
        McpServer? server = context?.Server;
        if (server is null || !server.IsMrtrSupported || server.ClientCapabilities?.Elicitation is null)
        {
            if (needsConfirm is not null && !confirm)
            {
                throw new McpException(needsConfirm);
            }

            return null;
        }

        string state = StateOf(question);
        CallToolRequestParams? call = context!.Params;
        if (call?.RequestState == state && call.InputResponses is { } responses && responses.TryGetValue(ConfirmInputKey, out InputResponse? response))
        {
            ElicitResult? answer = response.Deserialize(ElicitResultInfo);
            if (answer?.IsAccepted == true)
            {
                return null;
            }

            _logger.LogInformation("MCP delete declined by the user ({Action}): {Question}", answer?.Action, question);
            return answer?.Action == "decline"
                ? "Not deleted: the user declined."
                : "Not deleted: the user dismissed the question.";
        }

        throw new InputRequiredException(
            new Dictionary<string, InputRequest>
            {
                [ConfirmInputKey] = InputRequest.ForElicitation(new ElicitRequestParams
                {
                    Message = question,
                    RequestedSchema = new ElicitRequestParams.RequestSchema(),
                }),
            },
            state);
    }

    /// <summary>Names the question in the request state, so the answer on the retry belongs to it.</summary>
    private static string StateOf(string question) =>
        "delete:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(question)))[..16];

    /// <summary>"1 item", "3 items".</summary>
    private static string Plural(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";
}

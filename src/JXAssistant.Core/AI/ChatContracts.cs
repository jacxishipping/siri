using System.Text.Json;
using JXAssistant.Core.Commands;

namespace JXAssistant.Core.AI;

public enum ChatRole { System, User, Assistant }
public sealed record ChatMessage(ChatRole Role, string Content);
public sealed record ChatRequest(AiConfiguration Configuration, IReadOnlyList<ChatMessage> Messages, CommandCapability ProposalCapabilities = CommandCapability.None, bool ProposeTaskPlan = false);
public abstract record ChatUpdate;
public sealed record TextDelta(string Text) : ChatUpdate;
public sealed record ToolProposalUpdate(ToolCallProposal Proposal) : ChatUpdate;
public sealed record ChatCompleted(string FinishReason) : ChatUpdate;

public interface IChatProvider
{
    IAsyncEnumerable<ChatUpdate> StreamAsync(ChatRequest request, CancellationToken cancellationToken = default);
}

public enum AiFailure
{
    ConsentRequired, MissingCredential, Authentication, RateLimited, ProviderUnavailable, InvalidRequest,
    Connection, Timeout, InvalidResponse, TruncatedResponse, ResponseLimit, RedirectBlocked, ToolBlocked, CredentialUnavailable
}

public sealed class AiException(AiFailure failure) : Exception(MessageFor(failure))
{
    public AiFailure Failure { get; } = failure;
    public static string MessageFor(AiFailure failure) => failure switch
    {
        AiFailure.ConsentRequired => "Enable sending to this endpoint and save configuration before sending a message.",
        AiFailure.MissingCredential => "This provider requires an API key. Save one for the current endpoint.",
        AiFailure.CredentialUnavailable => "The saved credential could not be unlocked for this Windows user and endpoint. Remove it or save a replacement key.",
        AiFailure.Authentication => "The provider rejected authentication. Check the saved key and account permissions.",
        AiFailure.RateLimited => "The provider rate-limited the request. Wait before sending again.",
        AiFailure.ProviderUnavailable => "The provider is unavailable. Check its status and try again later.",
        AiFailure.InvalidRequest => "The provider rejected the request. Check the model, token parameter and optional temperature setting.",
        AiFailure.Connection => "The connection failed. Check the endpoint and connection. The request was not automatically replayed.",
        AiFailure.Timeout => "The request exceeded its deadline. Any partial answer is incomplete; partial or ambiguous requests are never automatically retried.",
        AiFailure.InvalidResponse => "The provider returned an unsupported or malformed response. Check protocol compatibility.",
        AiFailure.TruncatedResponse => "The connection ended before the response completed. Any partial answer is incomplete.",
        AiFailure.ResponseLimit => "The response exceeded a safety limit and was stopped. Any partial answer is incomplete.",
        AiFailure.RedirectBlocked => "The endpoint requested a redirect. Redirects are blocked to protect credentials; configure the final trusted endpoint directly.",
        AiFailure.ToolBlocked => "The model proposed an unavailable or invalid action; nothing was executed. Review session permissions and request a supported action.",
        _ => "The AI request did not complete. No successful action is claimed."
    };
}

public sealed record ToolCallProposal(string Id, string Name, string Arguments)
{
    public bool IsValidFor(IReadOnlySet<string> availableTools)
    {
        if (string.IsNullOrEmpty(Id) || Id.Length > 128 || Id.Any(char.IsControl)
            || string.IsNullOrEmpty(Name) || Name.Length > 64 || Name.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not '_' and not '-' and not '.')
            || Arguments is null || Arguments.Length > CommandSuggestions.MaximumArgumentCharacters || !availableTools.Contains(Name)) return false;
        try
        {
            using var json = JsonDocument.Parse(Arguments, new JsonDocumentOptions { MaxDepth = 16 });
            return json.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException) { return false; }
    }
}

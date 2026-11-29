using System.Text.Json;
using JXAssistant.Core.AI;

namespace JXAssistant.Infrastructure.AI;

internal interface IChatResponseDecoder
{
    string? FinishReason { get; }
    int CharacterCount { get; }
    int ToolCount { get; }
    bool IsRefusal { get; }
    bool Terminated { get; }
    void MarkDone();
    IEnumerable<ChatUpdate> Apply(JsonElement root, bool streaming);
    IEnumerable<ToolCallProposal> GetProposals();
}

internal abstract class StructuredChatDecoder : IChatResponseDecoder
{
    private readonly List<ToolCallProposal> proposals = [];
    public string? FinishReason { get; protected set; }
    public int CharacterCount { get; private set; }
    public int ToolCount => proposals.Count;
    public bool IsRefusal => FinishReason == "refusal";
    public bool Terminated { get; protected set; }
    public void MarkDone() => throw new AiException(AiFailure.InvalidResponse);
    public abstract IEnumerable<ChatUpdate> Apply(JsonElement root, bool streaming);

    protected TextDelta AddText(string text)
    {
        if (FinishReason is not null || Terminated) throw new AiException(AiFailure.InvalidResponse);
        CharacterCount += text.Length;
        if (CharacterCount > 131072) throw new AiException(AiFailure.ResponseLimit);
        return new(text);
    }
    protected void AddProposal(ToolCallProposal proposal)
    {
        if (proposals.Count >= 8) throw new AiException(AiFailure.ResponseLimit);
        if (!proposal.IsValidFor(new HashSet<string>(StringComparer.Ordinal) { proposal.Name }) || proposals.Any(previous => previous.Id == proposal.Id))
            throw new AiException(AiFailure.InvalidResponse);
        proposals.Add(proposal);
    }
    public IEnumerable<ToolCallProposal> GetProposals()
    {
        if ((ToolCount > 0) != (FinishReason == "tool_calls")) throw new AiException(AiFailure.InvalidResponse);
        return proposals;
    }
}

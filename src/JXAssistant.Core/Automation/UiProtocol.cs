using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace JXAssistant.Core.Automation;

public enum UiWorkerOperation { FindWindows, Inspect, Prepare, Execute }
public sealed record UiCall(Guid Nonce, UiWorkerOperation Operation, int OwnerProcessId, string ProcessFilter = "", UiWindow? Window = null, UiPlan? Plan = null, UiPreparedStep? Step = null);
public sealed record UiStepState(string BeforeValueHash, string BeforeCheckNameHash);
public sealed record UiReply(Guid Nonce, bool Success, UiFailure? Failure = null, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] ImmutableArray<UiWindow> Windows = default, UiTree? Tree = null, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] ImmutableArray<UiStepState> Prepared = default, UiOutcome? Outcome = null);
public static class UiProtocol
{
    public const int MaximumRequest = 262144, MaximumResponse = 524288;
    public static JsonSerializerOptions Json { get; } = Create();
    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions { MaxDepth = 20, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true };
        options.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false));
        options.MakeReadOnly(populateMissingResolver: true); return options;
    }
}

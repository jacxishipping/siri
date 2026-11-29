using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using JXAssistant.Core.AI;
using JXAssistant.Core.Commands;
using JXAssistant.Core.Memory;

namespace JXAssistant.App.ViewModels;

public sealed class ConversationEntry(string sender, string content, string state) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public string Sender { get; } = sender;
    public string Content { get; private set; } = content;
    public string State { get; private set; } = state;
    public void Append(string text) { Content += text; PropertyChanged?.Invoke(this, new(nameof(Content))); }
    public void SetState(string state) { State = state; PropertyChanged?.Invoke(this, new(nameof(State))); }
}

public sealed partial class ConversationViewModel : INotifyPropertyChanged, IDisposable
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public ObservableCollection<ConversationEntry> Messages { get; } = [];
    public AiConfiguration ActiveConfiguration { get; private set; } = new();
    private readonly ConversationContext context = new();
    private readonly IAiConfigurationStore configurationStore;
    private readonly ICredentialVault vault;
    private readonly IChatProvider provider;
    private readonly CommandPermissions commandPermissions;
    private readonly IPersonalStore? personal;
    public ConversationViewModel(IAiConfigurationStore configurationStore, ICredentialVault vault, IChatProvider provider, CommandPermissions? commandPermissions = null, IPersonalStore? personal = null, TimeProvider? contextClock = null)
    {
        this.configurationStore = configurationStore; this.vault = vault; this.provider = provider; this.personal = personal;
        this.commandPermissions = commandPermissions ?? new();
        this.commandPermissions.Changed += CommandPermissionsChanged;
        personalContextClock = contextClock ?? TimeProvider.System;
        InitializePersonalContext();
    }
    private CancellationTokenSource? requestCancellation;
    private TaskCompletionSource idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool disposed;
    private bool busy;
    private bool sending;
    private bool configurationExpanded = true;
    private string draft = "";
    private string status = "Configure a provider to begin. No connection is made until you send a message.";
    private string keyStatus = "No saved credential for this endpoint.";
    private int protocolIndex;
    private string baseUrl = "http://127.0.0.1:1234/v1/";
    private string model = "";
    private string anthropicWorkspaceId = "";
    private bool enabled;
    private bool streaming = true;
    private bool includeTemperature;
    private double temperature = 0.7;
    private double maxOutputTokens = 1024;
    private double maxContextCharacters = 24000;
    private double timeoutSeconds = 90;
    private double maxRetries;
    public Task WhenIdle => IsBusy ? idle.Task : Task.CompletedTask;
    public bool IsBusy => busy;
    public bool IsIdle => !busy;
    public bool IsSending { get => sending; private set => Set(ref sending, value); }
    public bool CanSend => !busy && !disposed && Enabled && ActiveConfiguration.Enabled && !string.IsNullOrWhiteSpace(ActiveConfiguration.Model) && MatchesSavedConfiguration();
    public bool ConfigurationExpanded { get => configurationExpanded; set => Set(ref configurationExpanded, value); }
    public string Draft { get => draft; set => Set(ref draft, value); }
    public string Status { get => status; private set => Set(ref status, value); }
    public string KeyStatus { get => keyStatus; private set => Set(ref keyStatus, value); }
    public int ProtocolIndex
    {
        get => protocolIndex;
        set { if (Set(ref protocolIndex, value)) { Enabled = false; Changed(nameof(IsAnthropic)); Changed(nameof(ProtocolGuide)); } }
    }
    public bool IsAnthropic => ProtocolIndex == (int)AiProtocol.Anthropic;
    public string AnthropicWorkspaceId { get => anthropicWorkspaceId; set { if (Set(ref anthropicWorkspaceId, value)) Enabled = false; } }
    public string ProtocolGuide => (AiProtocol)ProtocolIndex switch
    {
        AiProtocol.OpenAi => "OpenAI Chat Completions uses max_completion_tokens. Base URL: https://api.openai.com/v1/. An API key is required.",
        AiProtocol.Anthropic => "Anthropic Messages is pinned to 2023-06-01. Base URL: https://api.anthropic.com/v1/. An API key is required; some keys also require a workspace identifier.",
        AiProtocol.Gemini => "Gemini generateContent uses an API-key header, never a query-string key. Base URL: https://generativelanguage.googleapis.com/v1beta/. Enter the exact model ID.",
        _ => "OpenAI-compatible/local uses max_tokens. A local model server must already be running; JX does not install or start one."
    };
    public string BaseUrl { get => baseUrl; set { if (Set(ref baseUrl, value)) Enabled = false; } }
    public string Model { get => model; set => Set(ref model, value); }
    public bool Enabled { get => enabled; set => Set(ref enabled, value); }
    public bool Streaming { get => streaming; set => Set(ref streaming, value); }
    public bool IncludeTemperature { get => includeTemperature; set => Set(ref includeTemperature, value); }
    public double Temperature { get => temperature; set => Set(ref temperature, value); }
    public double MaxOutputTokens { get => maxOutputTokens; set => Set(ref maxOutputTokens, value); }
    public double MaxContextCharacters { get => maxContextCharacters; set => Set(ref maxContextCharacters, value); }
    public double TimeoutSeconds { get => timeoutSeconds; set => Set(ref timeoutSeconds, value); }
    public double MaxRetries { get => maxRetries; set => Set(ref maxRetries, value); }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (!Begin()) return;
        try
        {
            var loaded = await configurationStore.LoadAsync(cancellationToken);
            ActiveConfiguration = loaded.Configuration;
            Populate(ActiveConfiguration);
            await RefreshKeyStatusAsync(cancellationToken);
            ConfigurationExpanded = !ActiveConfiguration.Enabled || string.IsNullOrWhiteSpace(ActiveConfiguration.Model);
            Status = loaded.RecoveryNotice ?? (CanUseSavedConfiguration()
                ? "Ready. Send uses the saved endpoint and model. Local history is off by default; review Memory & history for current settings."
                : "Configure a model, explicitly allow sending to its endpoint, and save. No network request has been made.");
        }
        catch (Exception exception) when (exception is not OutOfMemoryException) { Status = SafeError(exception); }
        finally { End(); }
    }

    public async Task SaveConfigurationAsync(string newCredential, CancellationToken cancellationToken = default)
    {
        if (!Begin()) return;
        try
        {
            RevokeCommandSuggestions(true); DiscardPersonalContextReview();
            var configuration = EditedConfiguration();
            configuration.Validate(configuration.Enabled);
            var changed = configuration.CredentialScope != ActiveConfiguration.CredentialScope || configuration.Model != ActiveConfiguration.Model;
            if (!string.IsNullOrEmpty(newCredential)) await vault.SetAsync(configuration.CredentialScope, newCredential, cancellationToken);
            await configurationStore.SaveAsync(configuration, cancellationToken);
            ActiveConfiguration = configuration;
            if (changed) { context.Clear(); Messages.Clear(); }
            await RefreshKeyStatusAsync(cancellationToken);
            Status = "Configuration saved locally. No network request was made."
                + (changed ? " Previous conversation context was cleared because the endpoint, protocol or model changed." : "")
                + (!configuration.Enabled ? " Sending is disabled." : " Send explicitly submits messages to the saved endpoint; provider charges may apply.");
            ConfigurationExpanded = !configuration.Enabled;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException) { Status = SafeError(exception); }
        finally { End(); }
    }

    public async Task DeleteCredentialAsync(CancellationToken cancellationToken = default)
    {
        if (!Begin()) return;
        try
        {
            RevokeCommandSuggestions(true); DiscardPersonalContextReview();
            await vault.DeleteAsync(ActiveConfiguration.CredentialScope, cancellationToken);
            await RefreshKeyStatusAsync(cancellationToken);
            Status = "The saved key for the saved endpoint was removed. Other endpoint credentials were not changed. No network request was made.";
        }
        catch (Exception exception) when (exception is not OutOfMemoryException) { Status = SafeError(exception); }
        finally { End(); }
    }

    public Task SendAsync(CancellationToken cancellationToken = default) => SendCoreAsync(null, cancellationToken);
    public Task SendWithPersonalContextAsync(PersonalContextReview review, CancellationToken cancellationToken = default)
    { ArgumentNullException.ThrowIfNull(review); return SendCoreAsync(review, cancellationToken); }
    private async Task SendCoreAsync(PersonalContextReview? personalReview, CancellationToken cancellationToken)
    {
        if (!Begin()) return;
        ConversationEntry? answer = null;
        var pending = new StringBuilder();
        var prompt = Draft;
        var complete = false;
        try
        {
            if (!Enabled) throw new AiException(AiFailure.ConsentRequired);
            if (!MatchesSavedConfiguration())
            { Status = "Provider configuration has unsaved changes. Review endpoint consent and save before sending; nothing was sent."; return; }
            ActiveConfiguration.Validate(true);
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            requestCancellation = cancellation;
            Status = personalReview is null ? "Preparing the provider request. Stop cancels pending work." : "Validating the reviewed saved context before sending. Stop cancels pending work.";
            var savedContext = await ConsumePersonalReviewAsync(personalReview, prompt, cancellation.Token);
            var requestConfiguration = personalReview?.Configuration ?? ActiveConfiguration;
            RevokeCommandSuggestions();
            var permission = commandPermissions.Snapshot;
            var capabilities = savedContext is null && OfferCommandSuggestions ? AvailableProposalCapabilities : CommandCapability.None;
            var epoch = suggestionEpoch;
            var proposeTaskPlan = savedContext is null && OfferCommandSuggestions && DraftOrderedTaskPlan;
            var messages = personalReview?.Messages ?? context.Build(prompt, ActiveConfiguration.MaxContextCharacters, capabilities, proposeTaskPlan: proposeTaskPlan);
            var historyTicket = personal?.BeginHistory();
            cancellation.Token.ThrowIfCancellationRequested();
            IsSending = true;
            Draft = "";
            Messages.Add(new("You", prompt, "Sent"));
            answer = new("JX", "", "Receiving");
            Messages.Add(answer);
            Status = "Receiving from the saved provider. Stop cancels the request; it cannot undo provider processing or charges.";
            var lastFlush = Stopwatch.GetTimestamp();
            string? finish = null;
            var proposals = new List<ToolCallProposal>();
            if (savedContext is not null && (PersonalContextSource?.IsContextCurrent(savedContext) != true || !Enabled
                || requestConfiguration != ActiveConfiguration || !MatchesSavedConfiguration()))
                throw new PersonalDataException("Saved context or destination changed before handoff. Nothing was sent.");
            cancellation.Token.ThrowIfCancellationRequested();
            await foreach (var update in provider.StreamAsync(new(requestConfiguration, messages, capabilities, proposeTaskPlan), cancellation.Token))
            {
                cancellation.Token.ThrowIfCancellationRequested();
                if (finish is not null) throw new AiException(AiFailure.InvalidResponse);
                switch (update)
                {
                    case TextDelta delta:
                        if (answer.Content.Length + pending.Length + delta.Text.Length > 131072) throw new AiException(AiFailure.ResponseLimit);
                        pending.Append(delta.Text);
                        if (answer.Content.Length == 0 || pending.Length >= 1024 || Stopwatch.GetElapsedTime(lastFlush).TotalMilliseconds >= 50)
                        { answer.Append(pending.ToString()); pending.Clear(); lastFlush = Stopwatch.GetTimestamp(); }
                        break;
                    case ToolProposalUpdate proposal:
                        if (proposals.Count >= CommandSuggestions.MaximumProposals) throw new AiException(AiFailure.ResponseLimit);
                        proposals.Add(proposal.Proposal);
                        break;
                    case ChatCompleted completed: finish = completed.FinishReason; break;
                    default: throw new AiException(AiFailure.InvalidResponse);
                }
            }
            if (pending.Length > 0) { answer.Append(pending.ToString()); pending.Clear(); }
            if (finish is null) throw new AiException(AiFailure.TruncatedResponse);
            if (proposals.Count > 0 || finish == "tool_calls")
            {
                if (capabilities == CommandCapability.None)
                {
                    answer.SetState("Action blocked; nothing executed");
                    Status = AiException.MessageFor(AiFailure.ToolBlocked);
                }
                else
                {
                    if (finish != "tool_calls" || epoch != suggestionEpoch || !OfferCommandSuggestions
                        || permission.Version != commandPermissions.Snapshot.Version) throw new AiException(AiFailure.ToolBlocked);
                    if (proposeTaskPlan)
                    {
                        if (!DraftOrderedTaskPlan) throw new AiException(AiFailure.ToolBlocked);
                        PublishTaskPlan(TaskPlans.Parse(proposals, capabilities), prompt, permission.Version);
                        answer.SetState("Ordered plan proposal only; nothing executed");
                        Status = "An ordered task plan is ready for whole-plan inspection and separate native approval of every step. Nothing executed; results stay local.";
                    }
                    else
                    {
                        var drafts = CommandSuggestions.ParseBatch(proposals, capabilities);
                        PublishCommandSuggestions(drafts, prompt, permission.Version);
                        answer.SetState("Proposal only; nothing executed");
                        Status = "Windows action drafts are ready for separate review. Nothing executed. Action results and local Windows data are not sent to the provider.";
                    }
                }
            }
            else if (finish == "length")
            {
                answer.SetState("Incomplete: output limit reached");
                Status = "The provider reached its output limit. This answer is incomplete and was not added to future conversation context.";
            }
            else if (finish is "paused" or "context_limit")
            {
                answer.SetState(finish == "paused" ? "Incomplete: provider paused" : "Incomplete: provider context limit");
                Status = "The provider paused or reached its context limit. This turn was not added to future context; no continuation or retry was sent automatically.";
            }
            else if (finish is "content_filter" or "refusal")
            {
                answer.SetState("Provider declined");
                Status = "The provider declined this response. No action was performed.";
            }
            else if (finish == "stop" && answer.Content.Length > 0)
            {
                if (savedContext is null) context.AppendCompleted(prompt, answer.Content);
                answer.SetState("Complete");
                Status = savedContext is null ? "Response complete. No Windows action was executed."
                    : "Response complete using the reviewed saved context once. This turn and reply are not carried into later requests. No Windows action was executed.";
                try
                {
                    var saved = personal is not null && await personal.RecordTurnAsync(historyTicket, prompt, answer.Content, cancellation.Token);
                    Status += saved ? " This completed turn was protected and saved to opted-in local history."
                        : " This turn was not saved to local history; consent must be on before a request starts and remain on until saving.";
                }
                catch (Exception persistenceError) when (persistenceError is not OutOfMemoryException)
                { Status += " Local history saving did not complete. The AI response is still complete; review Memory & history and storage access."; }
            }
            else throw new AiException(AiFailure.InvalidResponse);
            complete = true;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            if (answer is not null)
            {
                if (pending.Length > 0) answer.Append(pending.ToString());
                answer.SetState("Incomplete");
            }
            Status = SafeError(exception);
        }
        finally
        {
            requestCancellation = null;
            FinishPersonalContextSend(personalReview);
            IsSending = false;
            if (!complete && string.IsNullOrEmpty(Draft)) Draft = prompt;
            PruneTranscript();
            End();
        }
    }

    public void Cancel()
    {
        DiscardPersonalContextReview();
        RevokeCommandSuggestions();
        if (requestCancellation is null) { Status = "Pending AI action drafts revoked. Nothing was executed by chat."; return; }
        requestCancellation.Cancel();
        Status = "Stopping the request. Partial output will be marked incomplete.";
    }

    public void ClearConversation()
    {
        if (busy || disposed) return;
        ClearPersonalContext(); RevokeCommandSuggestions(); context.Clear(); Messages.Clear(); Draft = "";
        Status = "Conversation cleared from this session. This does not delete opted-in local history; use Memory & history to delete saved records. Provider-held data is not erased.";
    }

    private void PruneTranscript()
    {
        while (Messages.Count > 2 && (Messages.Count > 80 || Messages.Sum(message => message.Content.Length) > 262144))
        { Messages.RemoveAt(0); Messages.RemoveAt(0); }
    }
    private AiConfiguration EditedConfiguration() => new()
    {
        Protocol = (AiProtocol)ProtocolIndex, BaseUrl = BaseUrl.Trim(), Model = Model.Trim(), Enabled = Enabled, AnthropicWorkspaceId = AnthropicWorkspaceId.Trim(),
        Streaming = Streaming, IncludeTemperature = IncludeTemperature, Temperature = Temperature,
        MaxOutputTokens = Whole(MaxOutputTokens), MaxContextCharacters = Whole(MaxContextCharacters),
        TimeoutSeconds = Whole(TimeoutSeconds), MaxRetries = Whole(MaxRetries)
    };
    private bool MatchesSavedConfiguration()
    {
        try { return EditedConfiguration() == ActiveConfiguration; }
        catch (ArgumentException) { return false; }
    }
    private bool CanUseSavedConfiguration() => ActiveConfiguration.Enabled && !string.IsNullOrWhiteSpace(ActiveConfiguration.Model);
    private async Task RefreshKeyStatusAsync(CancellationToken cancellationToken)
        => KeyStatus = await vault.HasAsync(ActiveConfiguration.CredentialScope, cancellationToken)
            ? "A protected credential is saved for the saved endpoint. Leave the key field empty to keep it."
            : "No saved credential for the saved endpoint. Local providers may not require one.";
    private void Populate(AiConfiguration configuration)
    {
        ProtocolIndex = (int)configuration.Protocol; BaseUrl = configuration.BaseUrl; Model = configuration.Model; AnthropicWorkspaceId = configuration.AnthropicWorkspaceId;
        Streaming = configuration.Streaming; IncludeTemperature = configuration.IncludeTemperature; Temperature = configuration.Temperature;
        MaxOutputTokens = configuration.MaxOutputTokens; MaxContextCharacters = configuration.MaxContextCharacters;
        TimeoutSeconds = configuration.TimeoutSeconds; MaxRetries = configuration.MaxRetries; Enabled = configuration.Enabled;
    }
    private bool Begin()
    {
        if (busy || disposed) return false;
        busy = true; idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
        NotifyBusy(); return true;
    }
    private void End() { busy = false; idle.TrySetResult(); NotifyBusy(); }
    private void NotifyBusy() { Changed(nameof(IsBusy)); Changed(nameof(IsIdle)); Changed(nameof(CanSend)); Changed(nameof(CanStop)); NotifyPersonalContext(); }
    private static int Whole(double value)
    {
        if (!double.IsFinite(value) || value != Math.Truncate(value) || value < 0 || value > 100000)
            throw new ArgumentException("Numeric limits must be whole numbers in their displayed ranges.");
        return (int)value;
    }
    private static string SafeError(Exception exception) => exception switch
    {
        AiException ai => ai.Message,
        PersonalDataException personalError => personalError.Message,
        OperationCanceledException => "Canceled. Partial output is incomplete and was not added to future context. The canceled request was not automatically retried.",
        ArgumentException => "Check the provider URL, model and numeric limits. Use HTTPS or a literal loopback HTTP address; enable endpoint consent before sending. Keys must have no spaces or line breaks.",
        UnauthorizedAccessException => "Windows denied access to local configuration or credentials. Check folder permissions; no elevation was requested.",
        IOException => "Local configuration or credentials could not be read or saved. Check file access and disk space.",
        _ => "The conversation operation failed. No completion or Windows action is claimed. Review configuration and retry explicitly."
    };
    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        if (name is nameof(Draft) or nameof(ProtocolIndex) or nameof(BaseUrl) or nameof(Model) or nameof(AnthropicWorkspaceId) or nameof(Enabled)
            or nameof(Streaming) or nameof(IncludeTemperature) or nameof(Temperature) or nameof(MaxOutputTokens)
            or nameof(MaxContextCharacters) or nameof(TimeoutSeconds) or nameof(MaxRetries)) DiscardPersonalContextReview();
        if (name is nameof(ProtocolIndex) or nameof(BaseUrl) or nameof(Model) or nameof(AnthropicWorkspaceId) or nameof(Enabled)
            or nameof(Streaming) or nameof(IncludeTemperature) or nameof(Temperature) or nameof(MaxOutputTokens)
            or nameof(MaxContextCharacters) or nameof(TimeoutSeconds) or nameof(MaxRetries)) RevokeCommandSuggestions(true);
        Changed(name); Changed(nameof(CanSend)); Changed(nameof(CanStop)); Changed(nameof(CanReviewPersonalContext)); return true;
    }
    private void Changed(string? name) => PropertyChanged?.Invoke(this, new(name));
    public void Dispose() { if (disposed) return; disposed = true; if (PersonalContextSource is { } source) source.ContextInvalidated -= QueuePersonalContextInvalidation; ClearPersonalContext(); commandPermissions.Changed -= CommandPermissionsChanged; RevokeCommandSuggestions(true); Changed(nameof(CanSend)); }
}

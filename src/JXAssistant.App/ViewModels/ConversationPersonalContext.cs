using System.Collections.ObjectModel;
using JXAssistant.Core.AI;
using JXAssistant.Core.Memory;

namespace JXAssistant.App.ViewModels;

public sealed class PersonalContextReview
{
    internal PersonalContextReview(PersonalContextSnapshot snapshot, AiConfiguration configuration, string prompt,
        IReadOnlyList<ChatMessage> messages, long epoch, long timestamp)
    {
        Snapshot = snapshot; Configuration = configuration; Prompt = prompt;
        Messages = Array.AsReadOnly(messages.ToArray()); Epoch = epoch; Timestamp = timestamp;
        Disclosure = $"Destination: {configuration.BaseUrl}\nProtocol: {configuration.Protocol}\nModel: {configuration.Model}\n\n"
            + "This sends the exact saved-record source labels, titles, revisions, times and text shown below, together with your request and any retained ordinary session context. Windows action drafts are disabled for this request. "
            + "Neither this augmented turn nor its reply is automatically carried into later AI requests. Automatic spoken readback is skipped; explicit Read reply still requires its separate consent. If local history was separately enabled before sending, the original question and resulting answer may be saved; the answer may reveal saved information. "
            + "Provider processing, charges and retained copies cannot be undone by Stop, deletion or turning memory off. Cancel sends nothing.\n\nExact current user message:\n"
            + messages[^1].Content;
    }
    internal PersonalContextSnapshot Snapshot { get; }
    internal AiConfiguration Configuration { get; }
    internal string Prompt { get; }
    internal IReadOnlyList<ChatMessage> Messages { get; }
    internal long Epoch { get; }
    internal long Timestamp { get; }
    public string Disclosure { get; }
}

public sealed partial class ConversationViewModel
{
    private readonly TimeProvider personalContextClock;
    private IProgress<long>? personalContextChanges;
    private long personalSelectionVersion;
    private long personalSearchVersion;
    private PersonalContextReview? pendingPersonalReview;
    private PersonalContextSnapshot? activePersonalContext;
    private long personalReviewEpoch;
    private bool allowPersonalContext;
    private string personalQuery = "";
    private int personalKindIndex = 1;
    private string personalContextStatus = "Off. Saved records are never searched or included automatically.";
    private IPersonalContextSource? PersonalContextSource => personal as IPersonalContextSource;
    public ObservableCollection<PersonalMatch> PersonalContextMatches { get; } = [];
    public ObservableCollection<PersonalItem> SelectedPersonalContext { get; } = [];
    public bool PersonalContextAvailable => personal is { IsReady: true } && PersonalContextSource is not null;
    public bool AllowPersonalContext
    {
        get => allowPersonalContext;
        set
        {
            if (!Set(ref allowPersonalContext, value)) return;
            ClearPersonalContext();
            PersonalContextStatus = value ? "Enabled for explicit local search and selection only. No saved record is included until you review and approve this request." : "Off. Saved context withdrawn; nothing will be included automatically.";
            if (!value && activePersonalContext is not null) requestCancellation?.Cancel();
            NotifyPersonalContext();
        }
    }
    public int PersonalContextKindIndex
    {
        get => personalKindIndex;
        set { if (value is < 0 or > 1 || !Set(ref personalKindIndex, value)) return; DiscardPersonalContextReview(); PersonalContextMatches.Clear(); NotifyPersonalContext(); }
    }
    public PersonalKind PersonalContextKind => (PersonalKind)PersonalContextKindIndex;
    public string PersonalContextQuery { get => personalQuery; set { if (Set(ref personalQuery, value)) DiscardPersonalContextReview(); } }
    public string PersonalContextStatus { get => personalContextStatus; private set => Set(ref personalContextStatus, value); }
    public bool CanSearchPersonalContext => IsIdle && !disposed && AllowPersonalContext && PersonalContextAvailable && personal!.Options.Allows(PersonalContextKind);
    public bool CanReviewPersonalContext => CanSend && AllowPersonalContext && PersonalContextAvailable && SelectedPersonalContext.Count > 0;
    public string PersonalContextSelectionState => $"{SelectedPersonalContext.Count} selected; review is required for each request. Saved-context turns are not reused in later requests.";
    private void InitializePersonalContext()
    {
        SelectedPersonalContext.CollectionChanged += (_, _) => { DiscardPersonalContextReview(); NotifyPersonalContext(); };
        personalSelectionVersion = PersonalContextSource?.ContextVersion ?? 0;
        personalContextChanges = new Progress<long>(version =>
        {
            if (disposed) return;
            var invalidActive = activePersonalContext is not null && PersonalContextSource?.IsContextCurrent(activePersonalContext) != true;
            if (invalidActive) requestCancellation?.Cancel();
            if (version <= personalSelectionVersion) { NotifyPersonalContext(); return; }
            personalSelectionVersion = PersonalContextSource?.ContextVersion ?? version;
            ClearPersonalContext();
            PersonalContextStatus = invalidActive
                ? "Saved data or its permission changed. The active request is stopping; data already sent to the provider cannot be recalled."
                : "Saved data or its review changed. Search and select current records again; no automatic send or recall.";
        });
        if (PersonalContextSource is { } source) source.ContextInvalidated += QueuePersonalContextInvalidation;
    }
    private void QueuePersonalContextInvalidation() => personalContextChanges?.Report(PersonalContextSource?.ContextVersion ?? long.MaxValue);
    private void NotifyPersonalContext()
    {
        Changed(nameof(PersonalContextAvailable)); Changed(nameof(CanSearchPersonalContext));
        Changed(nameof(CanReviewPersonalContext)); Changed(nameof(PersonalContextSelectionState));
    }
    public void DiscardPersonalContextReview()
    {
        personalReviewEpoch++;
        var previous = pendingPersonalReview; pendingPersonalReview = null;
        if (previous is not null) PersonalContextSource?.RevokeContext(previous.Snapshot);
    }
    public void CancelPersonalContextPreview(bool unavailable = false)
    {
        if (disposed) return;
        DiscardPersonalContextReview();
        PersonalContextStatus = unavailable ? "The native saved-context disclosure could not be shown or completed. Nothing was sent; review again explicitly."
            : "Saved-context preview canceled. Nothing was sent; a fresh exact review is required before sharing any saved record.";
    }
    public void ClearPersonalContext()
    {
        DiscardPersonalContextReview(); SelectedPersonalContext.Clear(); PersonalContextMatches.Clear(); NotifyPersonalContext();
    }
    public async Task SearchPersonalContextAsync(CancellationToken token = default)
    {
        if (!CanSearchPersonalContext || !Begin()) return;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token); requestCancellation = cancellation;
        try
        {
            DiscardPersonalContextReview(); PersonalContextMatches.Clear();
            PersonalContextStatus = "Searching approved local records. Stop cancels this work; nothing is sent.";
            var epoch = personalReviewEpoch; var kind = PersonalContextKind; var query = PersonalContextQuery;
            var sourceVersion = PersonalContextSource!.ContextVersion;
            var matches = await personal!.SearchAsync(kind, query, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (!AllowPersonalContext || epoch != personalReviewEpoch || kind != PersonalContextKind || !personal.Options.Allows(kind) || sourceVersion != PersonalContextSource.ContextVersion) return;
            personalSearchVersion = sourceVersion; if (SelectedPersonalContext.Count == 0) personalSelectionVersion = sourceVersion;
            foreach (var match in matches) PersonalContextMatches.Add(match);
            PersonalContextStatus = $"{matches.Count} local match(es). Nothing was sent. Select specific records, then review the exact provider request.";
        }
        catch (Exception error) when (error is not OutOfMemoryException) { PersonalContextStatus = PersonalContextError(error); }
        finally { requestCancellation = null; End(); }
    }
    public async Task AddPersonalContextAsync(PersonalMatch match, CancellationToken token = default)
    {
        if (!CanSearchPersonalContext || !Begin()) return;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token); requestCancellation = cancellation;
        try
        {
            DiscardPersonalContextReview(); var epoch = personalReviewEpoch;
            PersonalContextStatus = "Reading the selected approved local record. Stop cancels; nothing is sent.";
            var sourceVersion = PersonalContextSource!.ContextVersion;
            if (sourceVersion != personalSearchVersion || !PersonalContextMatches.Contains(match)) throw new PersonalDataException("Search and select a current local result.");
            var item = await personal!.ReadAsync(match.Id, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (!AllowPersonalContext || epoch != personalReviewEpoch || item is null || item.Kind != match.Kind || item.Revision != match.Revision
                || item.Kind != PersonalContextKind || !personal.Options.Allows(item.Kind) || sourceVersion != PersonalContextSource.ContextVersion
                || (SelectedPersonalContext.Count > 0 && sourceVersion != personalSelectionVersion))
                throw new PersonalDataException("The saved record or permission changed. Search again; nothing was added or sent.");
            _ = PersonalContextSnapshot.Create(SelectedPersonalContext.Append(item));
            personalSelectionVersion = sourceVersion; SelectedPersonalContext.Add(item);
            PersonalContextStatus = "Selected for a possible request, not approved or sent. Review saved context and send shows the exact request before approval.";
        }
        catch (Exception error) when (error is not OutOfMemoryException) { PersonalContextStatus = PersonalContextError(error); }
        finally { requestCancellation = null; End(); }
    }
    public void RemovePersonalContext(Guid id)
    {
        if (!IsIdle) return;
        var item = SelectedPersonalContext.FirstOrDefault(candidate => candidate.Id == id);
        if (item is not null) SelectedPersonalContext.Remove(item);
    }
    public async Task<PersonalContextReview?> PreparePersonalContextReviewAsync(CancellationToken token = default)
    {
        if (!CanReviewPersonalContext || !Begin()) return null;
        PersonalContextSnapshot? preparedSnapshot = null;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token); requestCancellation = cancellation;
        try
        {
            DiscardPersonalContextReview();
            PersonalContextStatus = "Preparing the exact saved-context disclosure. Stop cancels; nothing is sent before approval.";
            var epoch = personalReviewEpoch; var prompt = Draft; var configuration = ActiveConfiguration;
            configuration.Validate(true);
            if (personalSelectionVersion != PersonalContextSource!.ContextVersion) throw new PersonalDataException("Saved records changed. Search and select current records again.");
            var references = SelectedPersonalContext.Select(item => new PersonalContextReference(item.Id, item.Revision)).ToArray();
            var snapshot = await PersonalContextSource.PrepareContextAsync(references, cancellation.Token);
            preparedSnapshot = snapshot;
            cancellation.Token.ThrowIfCancellationRequested();
            if (epoch != personalReviewEpoch || !AllowPersonalContext || prompt != Draft || configuration != ActiveConfiguration || !MatchesSavedConfiguration()
                || personalSelectionVersion != PersonalContextSource.ContextVersion
                || !SelectedPersonalContext.Select(item => new PersonalContextReference(item.Id, item.Revision)).SequenceEqual(references))
            { PersonalContextSource.RevokeContext(snapshot); throw new PersonalDataException("The request or saved selection changed. Review the current request again; nothing was sent."); }
            var messages = context.Build(prompt, configuration.MaxContextCharacters, savedContext: snapshot);
            var review = new PersonalContextReview(snapshot, configuration, prompt, messages, epoch, personalContextClock.GetTimestamp());
            pendingPersonalReview = review;
            PersonalContextStatus = "Preview ready. Only its exact approval can send this saved context once; it expires within two minutes.";
            return review;
        }
        catch (Exception error) when (error is not OutOfMemoryException) { if (preparedSnapshot is not null) PersonalContextSource?.RevokeContext(preparedSnapshot); PersonalContextStatus = PersonalContextError(error); return null; }
        finally { requestCancellation = null; End(); }
    }
    private bool PersonalReviewMatches(PersonalContextReview review, string prompt)
    {
        var age = personalContextClock.GetElapsedTime(review.Timestamp, personalContextClock.GetTimestamp());
        return !disposed && AllowPersonalContext && review.Epoch == personalReviewEpoch && age >= TimeSpan.Zero && age < TimeSpan.FromMinutes(2)
            && review.Prompt == prompt && review.Prompt == Draft && review.Configuration == ActiveConfiguration && Enabled && MatchesSavedConfiguration()
            && SelectedPersonalContext.Select(item => new PersonalContextReference(item.Id, item.Revision))
                .SequenceEqual(review.Snapshot.Records.Select(item => new PersonalContextReference(item.Id, item.Revision)))
            && PersonalContextSource?.IsContextCurrent(review.Snapshot) == true;
    }
    private async Task<PersonalContextSnapshot?> ConsumePersonalReviewAsync(PersonalContextReview? review, string prompt, CancellationToken token)
    {
        if (review is null)
        {
            if (SelectedPersonalContext.Count != 0) throw new PersonalDataException("Saved records are selected. Use Review saved context and send, or remove them before ordinary Send.");
            DiscardPersonalContextReview(); return null;
        }
        if (!ReferenceEquals(review, pendingPersonalReview) || !PersonalReviewMatches(review, prompt))
            throw new PersonalDataException("Saved-context approval is missing, changed, expired or already used. Review the exact current request again; nothing was sent.");
        pendingPersonalReview = null; activePersonalContext = review.Snapshot;
        await PersonalContextSource!.ValidateContextAsync(review.Snapshot, token);
        token.ThrowIfCancellationRequested();
        if (!PersonalReviewMatches(review, prompt)) throw new PersonalDataException("The saved context, request, destination or permission changed during validation. Nothing was sent.");
        return review.Snapshot;
    }
    private void FinishPersonalContextSend(PersonalContextReview? review)
    {
        activePersonalContext = null;
        if (review is not null) { PersonalContextSource?.RevokeContext(review.Snapshot); ClearPersonalContext(); }
    }
    private static string PersonalContextError(Exception error) => error switch
    {
        PersonalDataException personalError => personalError.Message,
        OperationCanceledException => "Saved-context preparation canceled. Nothing was sent automatically.",
        _ => "Saved context could not be read or reviewed. Nothing was sent; review local privacy settings, record limits and storage."
    };
}

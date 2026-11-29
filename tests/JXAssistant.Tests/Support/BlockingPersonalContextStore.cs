using JXAssistant.Core.Memory;
using JXAssistant.Infrastructure.Memory;

namespace JXAssistant.Tests.Support;

internal sealed class BlockingPersonalContextStore(SqlitePersonalStore inner) : IPersonalStore, IPersonalContextSource
{
    public bool BlockSearch { get; set; }
    public bool BlockPrepare { get; set; }
    public bool BlockValidate { get; set; }
    public int Searches { get; private set; }
    public int Reads { get; private set; }
    public PersonalContextSnapshot? LastSnapshot { get; private set; }
    public TaskCompletionSource SearchStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource PrepareStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource ValidationStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Continue { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public event Action? ContextInvalidated { add => inner.ContextInvalidated += value; remove => inner.ContextInvalidated -= value; }
    public long ContextVersion => inner.ContextVersion;
    public PersonalOptions Options => inner.Options;
    public bool IsReady => inner.IsReady;
    public Task InitializeAsync(CancellationToken cancellationToken = default) => inner.InitializeAsync(cancellationToken);
    public HistoryTicket? BeginHistory() => inner.BeginHistory();
    public Task<bool> RecordTurnAsync(HistoryTicket? ticket, string prompt, string answer, CancellationToken cancellationToken = default) => inner.RecordTurnAsync(ticket, prompt, answer, cancellationToken);
    public Task SetOptionsAsync(PersonalOptions options, CancellationToken cancellationToken = default) => inner.SetOptionsAsync(options, cancellationToken);
    public async Task<IReadOnlyList<PersonalMatch>> SearchAsync(PersonalKind kind, string query, CancellationToken cancellationToken = default)
    {
        Searches++; SearchStarted.TrySetResult(); if (BlockSearch) await Continue.Task.WaitAsync(cancellationToken);
        return await inner.SearchAsync(kind, query, cancellationToken);
    }
    public Task<PersonalItem?> ReadAsync(Guid id, CancellationToken cancellationToken = default) { Reads++; return inner.ReadAsync(id, cancellationToken); }
    public Task<PersonalItem> SaveMemoryAsync(Guid? id, long expectedRevision, string title, string text, CancellationToken cancellationToken = default) => inner.SaveMemoryAsync(id, expectedRevision, title, text, cancellationToken);
    public Task DeleteAsync(Guid id, CancellationToken cancellationToken = default) => inner.DeleteAsync(id, cancellationToken);
    public Task ClearAsync(PersonalKind kind, CancellationToken cancellationToken = default) => inner.ClearAsync(kind, cancellationToken);
    public Task PruneAsync(CancellationToken cancellationToken = default) => inner.PruneAsync(cancellationToken);
    public Task<byte[]> ExportAsync(PersonalKind kind, CancellationToken cancellationToken = default) => inner.ExportAsync(kind, cancellationToken);
    public bool IsContextCurrent(PersonalContextSnapshot snapshot) => inner.IsContextCurrent(snapshot);
    public void RevokeContext(PersonalContextSnapshot snapshot) => inner.RevokeContext(snapshot);
    public async Task<PersonalContextSnapshot> PrepareContextAsync(IReadOnlyList<PersonalContextReference> records, CancellationToken cancellationToken = default)
    {
        PrepareStarted.TrySetResult(); if (BlockPrepare) await Continue.Task.WaitAsync(cancellationToken);
        return LastSnapshot = await inner.PrepareContextAsync(records, cancellationToken);
    }
    public async Task ValidateContextAsync(PersonalContextSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        ValidationStarted.TrySetResult(); if (BlockValidate) await Continue.Task.WaitAsync(cancellationToken);
        await inner.ValidateContextAsync(snapshot, cancellationToken);
    }
}

using System.Security.Cryptography;
using JXAssistant.Core.Memory;

namespace JXAssistant.App.ViewModels;

public sealed partial class PersonalViewModel
{
    public bool CanImport => IsIdle && IsReady && store is IPersonalImportStore && importReader is not null;
    public Task<byte[]> ReadImportFileAsync(string path, CancellationToken cancellationToken)
        => importReader?.ReadAsync(path, cancellationToken) ?? throw new PersonalDataException("The local import reader is unavailable. Nothing was imported.");
    public Task ImportAsync(Func<CancellationToken, Task<byte[]?>> source,
        Func<PersonalImportReview, CancellationToken, Task<bool>> approve, CancellationToken cancellationToken = default) => RunAsync(async revision =>
    {
        if (store is not IPersonalImportStore importer) throw new PersonalDataException("This personal store cannot import records.");
        byte[]? bytes = null; PersonalImportReview? review = null;
        try
        {
            bytes = await source(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (revision != version) return;
            if (bytes is null) { Status = "Import file selection cancelled. No import was prepared or committed."; return; }
            review = await importer.PrepareImportAsync(bytes, cancellationToken);
            CryptographicOperations.ZeroMemory(bytes);
            if (revision != version) return;
            var approved = await approve(review, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (revision != version) return;
            if (!approved || review.AddCount == 0)
            {
                Status = review.AddCount == 0 ? "No new eligible records: all entries are expired, exact duplicates or the export is empty. Nothing was imported."
                    : "Import review cancelled. No import commit was requested.";
                return;
            }
            var added = await importer.CommitImportAsync(review, cancellationToken);
            ClearDisplayed();
            if (revision == version) Status = $"Imported {added} protected local records with Imported provenance; skipped {review.DuplicateCount} duplicates and {review.ExpiredCount} expired entries. Existing records and the source file were not overwritten. Nothing was sent to AI or added to this conversation.";
        }
        finally
        {
            if (review is not null) importer.RevokeImport(review);
            if (bytes is not null) CryptographicOperations.ZeroMemory(bytes);
        }
    });
}

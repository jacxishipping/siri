namespace JXAssistant.Core.Voice;

public sealed record WakeWordOptions(string Phrase, int Sensitivity = 50)
{
    public string[] Words()
    {
        if (Phrase is null || Phrase.Length is < 2 or > 48 || Sensitivity is < 0 or > 100
            || Phrase.Any(character => !char.IsAsciiLetter(character) && character != ' '))
            throw new VoiceException(VoiceFailure.InputLimit);
        var words = Phrase.ToUpperInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .SelectMany(word => word == "JX" ? new[] { "J", "X" } : new[] { word }).ToArray();
        if (words.Length is < 1 or > 6 || words.Sum(word => word.Length) < 2)
            throw new VoiceException(VoiceFailure.InputLimit);
        return words;
    }
}

public sealed record WakeWordModelReview(string Directory, string ModelId, string Fingerprint,
    WakeWordOptions Options, string Phonemes);

public interface ILocalWakeWordSession : IDisposable
{
    bool AcceptPcm16(ReadOnlySpan<byte> pcm, CancellationToken cancellationToken);
}

public interface ILocalWakeWordProvider
{
    Task<WakeWordModelReview> InspectAsync(string directory, WakeWordOptions options, CancellationToken cancellationToken);
    Task<ILocalWakeWordSession> CreateAsync(WakeWordModelReview reviewedModel, CancellationToken cancellationToken);
}

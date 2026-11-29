namespace JXAssistant.Core.Voice;

public sealed record WakeWordInput(string MicrophoneId, WakeWordModelReview Model,
    bool MicrophoneConsent, bool WakeWordConsent, bool ModelTermsConsent)
{
    public void Validate()
    {
        if (!MicrophoneConsent || !WakeWordConsent || !ModelTermsConsent) throw new VoiceException(VoiceFailure.PermissionDenied);
        if (string.IsNullOrWhiteSpace(MicrophoneId) || MicrophoneId.Length>2048 || MicrophoneId.Any(char.IsControl))
            throw new VoiceException(VoiceFailure.DeviceUnavailable);
        if (Model is null || Model.Options is null) throw new VoiceException(VoiceFailure.WakeModelUnavailable);
        Model.Options.Words();
    }
}
public sealed record WakeWordDetection(string MicrophoneId, string Phrase, long ElapsedMilliseconds);
public interface IWakeWordCaptureService
{
    Task<WakeWordModelReview> InspectWakeWordModelAsync(string directory, WakeWordOptions options, CancellationToken cancellationToken);
    Task<WakeWordDetection> WaitForWakeWordAsync(WakeWordInput input, IProgress<VoiceUpdate> progress, CancellationToken cancellationToken);
}

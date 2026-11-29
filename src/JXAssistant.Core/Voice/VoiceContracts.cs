namespace JXAssistant.Core.Voice;

public sealed record VoiceChoice(string Id, string Name);
public sealed record VoiceInventory(IReadOnlyList<VoiceChoice> Microphones, IReadOnlyList<VoiceChoice> Recognizers,
    IReadOnlyList<VoiceChoice> Voices, string Notice, bool DeviceNotificationsAvailable = false);
public sealed record VoiceDeviceChange(string DeviceId, bool Available, long Sequence);
public enum VoiceStage { Idle, Inspecting, Starting, Capturing, Recognizing, Speaking, Calibrating, WakeListening }
public sealed record VoiceUpdate(VoiceStage Stage, string PartialText = "", bool ConfirmedSpeech = false,
    VoiceProcessing Processing = VoiceProcessing.Unspecified, VoiceEndpointReason Endpoint = VoiceEndpointReason.None);
public enum VoiceFailure { PermissionDenied, DeviceUnavailable, RecognitionUnavailable, SpeechUnavailable, NoSpeech, InputLimit, Busy, Failed, AudioOverrun, ProcessingUnavailable, WakeModelUnavailable, WakePhraseUnsupported }
public sealed class VoiceException(VoiceFailure failure) : Exception("The voice operation did not complete.")
{
    public VoiceFailure Failure { get; } = failure;
}
public sealed record VoiceInput(string MicrophoneId, string RecognizerId, bool MicrophoneConsent,
    VoiceCaptureMode Mode = VoiceCaptureMode.PushToTalk, VoiceEndpointOptions? Endpoint = null)
{
    public void Validate()
    {
        if (!MicrophoneConsent) throw new VoiceException(VoiceFailure.PermissionDenied);
        if (!Enum.IsDefined(Mode) || (Mode == VoiceCaptureMode.PushToTalk && Endpoint is not null)) throw new VoiceException(VoiceFailure.InputLimit);
        if (Mode == VoiceCaptureMode.AutomaticEndpoint) (Endpoint ?? new()).Validate();
        if (string.IsNullOrWhiteSpace(MicrophoneId) || MicrophoneId.Length > 2048 || MicrophoneId.Any(char.IsControl))
            throw new VoiceException(VoiceFailure.DeviceUnavailable);
        if (string.IsNullOrWhiteSpace(RecognizerId) || RecognizerId.Length > 2048 || RecognizerId.Any(char.IsControl))
            throw new VoiceException(VoiceFailure.RecognitionUnavailable);
    }
}
public sealed record VoiceOutput(string VoiceId, string Text, int Rate, bool SpeechConsent)
{
    public void Validate()
    {
        if (!SpeechConsent) throw new VoiceException(VoiceFailure.PermissionDenied);
        if (string.IsNullOrWhiteSpace(VoiceId) || VoiceId.Length > 2048 || VoiceId.Any(char.IsControl))
            throw new VoiceException(VoiceFailure.SpeechUnavailable);
        if (string.IsNullOrWhiteSpace(Text) || Text.Length > 4000 || Rate is < -5 or > 5)
            throw new VoiceException(VoiceFailure.InputLimit);
    }
}
public interface IVoiceService
{
    event Action<VoiceDeviceChange>? DeviceChanged;
    Task<VoiceInventory> InspectAsync(CancellationToken cancellationToken = default);
    Task<string> TranscribeAsync(VoiceInput input, Task release, IProgress<VoiceUpdate> progress, CancellationToken cancellationToken);
    Task SpeakAsync(VoiceOutput output, CancellationToken cancellationToken);
}
